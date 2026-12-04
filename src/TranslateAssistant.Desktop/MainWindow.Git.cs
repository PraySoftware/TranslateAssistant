using Avalonia.Interactivity;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void GitSyncClicked(object? sender, RoutedEventArgs e) => await ShowGitSync();

    private async Task ShowGitSync()
    {
        if (session is not { } owner || busyWithFile || closing || runningOcr is not null)
            return;
        var window = new GitWorkspaceWindow(owner, SynchronizeAsync);
        await window.ShowDialog(this);

        async Task<string> SynchronizeAsync(string remote, string branch, bool push, CancellationToken token)
        {
            if (busyWithFile || closing || runningOcr is not null || !ReferenceEquals(session, owner))
                throw new InvalidOperationException("请在工程空闲后再同步。");
            if (sentenceDrafts.Count > 0)
                throw new InvalidOperationException("请先确认已编辑的原文或译文。");
            busyWithFile = true;
            SetControls();
            try
            {
                await owner.SyncGitAsync(remote, branch, push, token);
                ClearSelection();
                ResetMergeSelection();
                PublishSentenceLayoutChange(push ? "工程已合并并推送" : "远程工程已合并");
                ListAnnotations(CurrentAnnotations);
                string status = StatusText.Text ?? "";
                if (owner.ProjectPath is not { } path)
                    return status + "。保存工程后可保留同步结果和仓库连接。";
                await owner.SaveAsync(path, token);
                return status + "。本地工程已保存。";
            }
            finally
            {
                busyWithFile = false;
                SetControls();
            }
        }
    }
}
