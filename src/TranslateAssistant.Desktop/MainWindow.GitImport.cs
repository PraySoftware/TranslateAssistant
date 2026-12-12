using TranslateAssistant.Core.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void ImportGitClicked(object? sender, RoutedEventArgs e)
    {
        if (busyWithFile || closing)
            return;
        try { await ImportGitProject(); }
        catch (Exception error)
        {
            App.Log.Write("Git", "导入工程", "失败", level: LogLevel.Error, error: error);
            StatusText.Text = Ui.Format($"Git 导入失败。{error.Message}");
        }
    }

    private async Task ImportGitProject()
    {
        var remote = new TextBox { PlaceholderText = Ui.Text("HTTPS、SSH 或本机仓库路径"), MaxLength = 2048 };
        var branch = new TextBox { Text = "translateassistant", MaxLength = 150 };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var source = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap };
        var fetch = new Button { Content = Ui.Text("读取工程"), Classes = { "primary" } };
        var localPdf = new Button { Content = Ui.Text("选择本机 PDF…"), IsVisible = false };
        var download = new Button { Content = Ui.Text("下载 PDF 并导入…"), IsVisible = false, Classes = { "primary" } };
        var cancel = new Button { Content = Ui.Text("取消") };
        var form = new StackPanel
        {
            Spacing = 8, Children =
            {
                new TextBlock { Text = Ui.Text("Git 仓库") }, remote, new TextBlock { Text = Ui.Text("分支") }, branch,
                status, new ScrollViewer { Content = source, MaxHeight = 90, HorizontalScrollBarVisibility =
                    Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }
            }
        };
        var dialog = MakeDialog(Ui.Text("从 Git 导入工程"), form, cancel, fetch, localPdf, download);
        dialog.Width = 540;
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        cancel.Click += (_, _) => dialog.Close();
        GitProjectImport? project = null;
        bool busy = false;
        void ResetProject()
        {
            project?.Dispose();
            project = null;
            localPdf.IsVisible = download.IsVisible = false;
            status.Text = source.Text = null;
            fetch.IsEnabled = !busy && !string.IsNullOrWhiteSpace(remote.Text) && !string.IsNullOrWhiteSpace(branch.Text);
        }

        ResetProject();
        remote.TextChanged += (_, _) => ResetProject();
        branch.TextChanged += (_, _) => ResetProject();
        fetch.Click += async (_, _) =>
        {
            if (busy)
                return;
            busy = true;
            ResetProject();
            remote.IsEnabled = branch.IsEnabled = false;
            status.Text = Ui.Text("正在获取工程分支…");
            using var trace = App.Log.Begin("Git", "读取导入清单");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            try
            {
                var fetched = await GitProjectImport.ReadAsync(remote.Text!.Trim(), branch.Text!.Trim(), timeout.Token);
                if (lifetime.IsCancellationRequested)
                {
                    fetched.Dispose();
                    return;
                }
                project = fetched;
                trace.Complete($"{project.PageCount} 页 · 附有 PDF 链接 {project.PdfUrl is not null}");
                status.Text = Ui.Format($"{project.PageCount} 页 · 请选择 PDF 来源");
                source.Text = project.PdfUrl ?? Ui.Text("该分支未附加 PDF 链接，请选择本机原始 PDF。");
                localPdf.IsVisible = true;
                download.IsVisible = project.PdfUrl is not null;
            }
            catch (Exception error)
            {
                if (!lifetime.IsCancellationRequested)
                {
                    trace.Fail(error);
                    status.Text = error is OperationCanceledException ? Ui.Text("读取 Git 工程超时。") : error.Message;
                }
            }
            finally
            {
                busy = false;
                remote.IsEnabled = branch.IsEnabled = true;
                fetch.IsEnabled = true;
            }
        };
        localPdf.Click += (_, _) => dialog.Close(GitImportChoice.Local);
        download.Click += (_, _) => dialog.Close(GitImportChoice.Download);
        try
        {
            GitImportChoice choice = await dialog.ShowDialog<GitImportChoice>(this);
            if (project is null || choice == GitImportChoice.Cancel)
                return;

            IStorageFile? input = null;
            if (choice == GitImportChoice.Local)
            {
                var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = Ui.Text("选择工程使用的原始 PDF"), AllowMultiple = false, FileTypeFilter = [PdfFileType]
                });
                if (files.Count == 0)
                    return;
                input = files[0];
            }
            using (input)
            {
                using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = Ui.Text("保存导入的工程"), SuggestedFileName = Path.GetFileNameWithoutExtension(input?.Name ?? project.SuggestedName),
                    DefaultExtension = "taproj", FileTypeChoices = [ProjectFileType], ShowOverwritePrompt = true
                });
                if (file is null)
                    return;
                string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的工程保存位置。"));
                if (Directory.Exists(path + ".git"))
                    throw new IOException(Ui.Text("此路径已有本地 Git 历史。请选择新的工程文件名。"));
                await OpenDocument(async () =>
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(20));
                    StatusText.Text = input is null ? Ui.Text("正在下载并校验 PDF…") : Ui.Text("正在校验本机 PDF…");
                    await using Stream? stream = input is null ? null : await input.OpenReadAsync();
                    DocumentSession imported = stream is null
                        ? await project.DownloadAndOpenAsync(timeout.Token)
                        : await project.OpenAsync(stream, input!.Name, timeout.Token);
                    try
                    {
                        StatusText.Text = Ui.Text("正在保存工程和 Git 历史…");
                        imported.SetView(0, 1, settings.FitPageOnOpen, settings.PageOcrDpi);
                        await imported.SaveAsync(path, timeout.Token);
                        await project.InstallHistoryAsync(imported, timeout.Token);
                        return imported;
                    }
                    catch
                    {
                        imported.Dispose();
                        throw;
                    }
                });
            }
        }
        finally { project?.Dispose(); }
    }

    private enum GitImportChoice { Cancel, Local, Download }
}
