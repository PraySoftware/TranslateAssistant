using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void GitSyncClicked(object? sender, RoutedEventArgs e) => await ShowGitSync();

    private async Task ShowGitSync()
    {
        if (session is not { } owner || busyWithFile || closing || runningOcr is not null)
            return;
        if (sentenceDrafts.Count > 0)
        {
            StatusText.Text = "请先确认已编辑的原文或译文";
            return;
        }
        var remote = new TextBox { Classes = { "outlineInput" }, Watermark = "HTTPS、SSH 或本机仓库路径",
            Text = owner.State.GitSync?.Remote, MaxLength = 2048 };
        var branch = new TextBox { Classes = { "outlineInput" }, Text = owner.State.GitSync?.Branch ?? "translateassistant",
            MaxLength = 150 };
        var status = new TextBlock { Foreground = MutedText, TextWrapping = TextWrapping.Wrap,
            Text = "远程分支存放 OCR、校订、译文、批注和 AI 对话。协作者使用相同 PDF，可从本地 PDF 拉取。" };
        var progress = new ProgressBar { IsIndeterminate = true, IsVisible = false, Height = 3 };
        var content = new StackPanel { Spacing = 7, Children =
        {
            new TextBlock { Text = "远程仓库" }, remote, new TextBlock { Text = "工程分支" }, branch, status, progress
        } };
        var pull = new Button { Content = "拉取并合并", Classes = { "secondary" } };
        var push = new Button { Content = "合并并推送", Classes = { "primary" } };
        var close = new Button { Content = "关闭" };
        var dialog = MakeDialog("Git 同步", content, close, pull, push);
        dialog.Width = 525;
        CancellationTokenSource? request = null;
        dialog.Closing += (_, args) =>
        {
            if (request is { } active)
            {
                args.Cancel = true;
                active.Cancel();
            }
        };
        close.Click += (_, _) => dialog.Close();
        pull.Click += async (_, _) => await Sync(pushChanges: false);
        push.Click += async (_, _) => await Sync(pushChanges: true);
        await dialog.ShowDialog(this);

        async Task Sync(bool pushChanges)
        {
            if (request is not null)
                return;
            using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
            job.CancelAfter(TimeSpan.FromMinutes(4));
            request = job;
            busyWithFile = true;
            SetControls();
            pull.IsEnabled = push.IsEnabled = remote.IsEnabled = branch.IsEnabled = false;
            close.Content = "取消";
            progress.IsVisible = true;
            status.Text = pushChanges ? "正在读取远程分支并合并工程…" : "正在拉取工程数据…";
            try
            {
                await owner.SyncGitAsync(remote.Text?.Trim() ?? "", branch.Text?.Trim() ?? "", pushChanges, job.Token);
                ClearSelection();
                ResetMergeSelection();
                PublishSentenceLayoutChange(pushChanges ? "工程已合并并推送" : "远程工程已合并");
                ListAnnotations(CurrentAnnotations);
                status.Text = StatusText.Text;
                if (owner.ProjectPath is { } path)
                {
                    await owner.SaveAsync(path, job.Token);
                    status.Text += "。本地工程已保存。";
                }
                else
                    status.Text += "。使用「保存工程」可保留同步后的内容和仓库连接。";
            }
            catch (GitProjectConflictException error)
            {
                status.Text = $"{error.Message}\n{string.Join("\n", error.Files.Take(4))}";
            }
            catch (OperationCanceledException)
            {
                status.Text = "同步已停止。";
            }
            catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                ArgumentException or JsonException or UnauthorizedAccessException)
            {
                status.Text = error.Message;
            }
            finally
            {
                request = null;
                busyWithFile = false;
                progress.IsVisible = false;
                close.Content = "关闭";
                pull.IsEnabled = push.IsEnabled = remote.IsEnabled = branch.IsEnabled = true;
                SetControls();
            }
        }
    }
}
