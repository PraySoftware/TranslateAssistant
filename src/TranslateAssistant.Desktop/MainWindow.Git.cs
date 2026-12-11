using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void GitSyncClicked(object? sender, RoutedEventArgs e) => await ShowGitSync();

    private async Task ShowGitSync()
    {
        if (session is not { } owner || busyWithFile || closing || runningOcr is not null || IsSaving)
            return;
        var window = new GitWorkspaceWindow(owner, SynchronizeAsync, EditLocalAsync);
        ConnectProjectUndo(window);
        await window.ShowDialog(this);
        SetControls();

        Task<string> SynchronizeAsync(string remote, string branch, bool push, string message, CancellationToken token) =>
            ApplyOperation(async () =>
            {
                await owner.SyncGitAsync(remote, branch, push, message, token);
                return new(push ? Ui.Text("工程已合并并推送") : Ui.Text("远程工程已合并"), true);
            });

        Task<string> EditLocalAsync(GitLocalAction action, string value, CancellationToken token) =>
            ApplyOperation(() => owner.EditLocalGitAsync(action, value, token));

        async Task<string> ApplyOperation(Func<Task<GitLocalResult>> apply)
        {
            if (busyWithFile || closing || runningOcr is not null || !ReferenceEquals(session, owner))
                throw new InvalidOperationException(Ui.Text("请在工程空闲后再操作 Git。"));
            busyWithFile = true;
            SetControls();
            try
            {
                GitLocalResult result = await apply();
                if (result.ProjectChanged)
                {
                    CloseAssistantWindows();
                    ClearSelection();
                    ResetMergeSelection();
                    PublishSentenceLayoutChange(result.Message);
                    ListAnnotations(CurrentAnnotations);
                }
                if (owner.ProjectPath is not { } path)
                    return result.Message + Ui.Text("。保存工程后可保留同步结果和仓库连接。");
                if (owner.IsDirty)
                    await owner.SaveAsync(path);
                // Git only sees confirmed text. Keep unconfirmed drafts in the editors and say so,
                // instead of refusing to commit until every sentence is confirmed.
                string message = sentenceDrafts.Count > 0 ? result.Message + Ui.Text("。还有原文或译文待确认。") : result.Message;
                StatusText.Text = message;
                return message;
            }
            finally
            {
                busyWithFile = false;
                SetControls();
            }
        }
    }
}
