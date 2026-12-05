using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed record GitFileRow(string Path, string Status, string Label)
{
    internal static GitFileRow From(GitProjectChange item)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(item.Path);
        string folder = item.Path.Split('/')[0];
        string label = folder switch
        {
            "ocr" when int.TryParse(stem, out int page) => $"第 {page} 页 · OCR",
            "sentences" => $"句子校订 / 译文 · {stem[..8]}",
            "notes" => $"文本批注 · {stem[..8]}",
            "ink" => $"画笔批注 · {stem[..8]}",
            "layout" => $"句子重组 · {stem[..8]}",
            "chats" => $"AI 对话 · {stem[..8]}",
            _ => "工程清单"
        };
        return new(item.Path, item.Status, label);
    }
}

public sealed partial class GitWorkspaceWindow : Window
{
    private readonly DocumentSession owner = null!;
    private readonly Func<string, string, bool, string, CancellationToken, Task<string>> sync = null!;
    private readonly Func<GitLocalAction, string, CancellationToken, Task<string>> edit = null!;
    private GitLocalInfo? local;
    private GitProjectHistory? history;
    private GitProjectBranchView? view;
    private CancellationTokenSource? operation;
    private bool changingSelection;
    private bool closed;
    private string? displayedRemote;
    private string? displayedBranch;
    private GitProjectCommit? selectedCommit;

    public GitWorkspaceWindow() => InitializeComponent();

    internal GitWorkspaceWindow(DocumentSession owner, Func<string, string, bool, string, CancellationToken, Task<string>> sync,
        Func<GitLocalAction, string, CancellationToken, Task<string>> edit) : this()
    {
        this.owner = owner;
        this.sync = sync;
        this.edit = edit;
        GitDocument.Text = owner.State.OriginalName;
        Remote.Text = owner.State.GitSync?.Remote;
        Branch.Text = owner.State.GitSync?.Branch ?? "translateassistant";
        GitStatus.Text = "填写远程地址后可获取分支、提交和文件差异。";
        DiffText.Text = "选择一项改动查看差异。";
        Message.TextChanged += (_, _) => UpdateControls();
        Scope.SelectedIndex = owner.ProjectPath is null ? 1 : 0;
        Opened += async (_, _) =>
        {
            if (LocalScope)
                await RefreshLocalView();
        };
        Remote.TextChanged += (_, _) => UpdateControls();
        Branch.TextChanged += (_, _) => UpdateControls();
        ActualThemeVariantChanged += (_, _) => RenderDiff(currentDiff);
        UpdateControls();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        if (operation is { } active)
            active.Cancel();
        else
            history?.Dispose();
        base.OnClosed(e);
    }

    private string RemoteAddress => Remote.Text?.Trim() ?? "";
    private string BranchName => Branch.Text?.Trim() ?? "";
    private bool LocalScope => Scope.SelectedIndex == 0;
    private string Note => Message.Text?.Trim() ?? "";
    private bool ViewingCurrentBranch => history is not null && (LocalScope
        ? local is not null && displayedRemote == local.RepositoryPath
        : displayedRemote == RemoteAddress && displayedBranch == BranchName);

    private void UpdateControls()
    {
        bool active = operation is not null;
        bool localMode = LocalScope;
        bool valid = RemoteAddress.Length > 0 && BranchName.Length > 0;
        bool hasLocal = localMode && local is not null;
        bool browsesAnotherBranch = hasLocal && displayedBranch is not null && displayedBranch != local!.Branch;
        bool hasCommit = view?.Commits.Count > 0;
        Scope.IsEnabled = !active;
        CommitLocal.IsVisible = LocalActions.IsVisible = localMode;
        Fetch.IsVisible = Pull.IsVisible = Push.IsVisible = RemoteFields.IsVisible = !localMode;
        Fetch.IsEnabled = Pull.IsEnabled = Push.IsEnabled = !active && valid;
        Message.IsEnabled = Remote.IsEnabled = Branch.IsEnabled = PdfLinkButton.IsEnabled = !active;
        CommitLocal.IsEnabled = !active && hasLocal && Note.Length > 0;
        BranchesLabel.Text = localMode ? "本地分支" : "远程分支";
        CurrentBranchLabel.Text = hasLocal ? $"当前分支 · {local!.Branch}" : "保存工程后可使用本地 Git。";
        NewBranch.IsEnabled = !active && hasLocal && Branches.Items.Count > 0;
        SwitchBranch.IsEnabled = MergeBranch.IsEnabled = !active && browsesAnotherBranch && hasCommit;
        RestoreCommit.IsVisible = hasLocal && !browsesAnotherBranch && selectedCommit is not null;
        RestoreCommit.IsEnabled = !active;
        Branches.IsEnabled = !active && (localMode ? hasLocal : displayedRemote == RemoteAddress);
        Commits.IsEnabled = Files.IsEnabled = LocalChangesButton.IsEnabled = !active && ViewingCurrentBranch;
        Cancel.IsVisible = active;
    }

    private async void ScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (owner is null || !IsVisible || operation is not null)
            return;
        ClearHistory();
        UpdateControls();
        if (LocalScope)
            await RefreshLocalView();
        else
            GitStatus.Text = "填写远程地址后可获取分支、提交和文件差异。";
    }

    private Task RefreshLocalView() => WithOperation(async token =>
    {
        if (owner.ProjectPath is null)
        {
            GitStatus.Text = "先保存工程，即可使用本地 Git。";
            return;
        }
        await RefreshLocalAsync(token);
        GitStatus.Text = $"本地 · {local!.Branch}";
    }, "正在读取本地仓库…");

    private async Task RefreshLocalAsync(CancellationToken token)
    {
        local = await owner.GetLocalGitAsync(token);
        await RefreshAsync(local.RepositoryPath, local.Branch, token);
    }

    private void ClearHistory()
    {
        changingSelection = true;
        history?.Dispose();
        history = null;
        view = null;
        displayedRemote = displayedBranch = null;
        Branches.ItemsSource = null;
        Commits.ItemsSource = null;
        LogEmpty.IsVisible = true;
        LogEmpty.Text = "获取历史后，在这里查看提交。";
        ShowChanges([], null);
        changingSelection = false;
    }

    private async void CommitLocalClicked(object? sender, RoutedEventArgs e) =>
        await EditAsync(GitLocalAction.Commit, Note);

    private async void SwitchBranchClicked(object? sender, RoutedEventArgs e)
    {
        if (displayedBranch is { } branch)
            await EditAsync(GitLocalAction.SwitchBranch, branch);
    }

    private async void MergeBranchClicked(object? sender, RoutedEventArgs e)
    {
        if (displayedBranch is { } branch)
            await EditAsync(GitLocalAction.MergeBranch, branch);
    }

    private async void NewBranchClicked(object? sender, RoutedEventArgs e)
    {
        var input = new TextBox { Watermark = "分支名", MaxLength = 150 };
        var cancel = new Button { Content = "取消", Classes = { "secondary" } };
        var create = new Button { Content = "创建", Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog($"从 {local?.Branch} 新建分支", input, cancel, create);
        cancel.Click += (_, _) => dialog.Close();
        create.Click += (_, _) => dialog.Close(input.Text?.Trim());
        if (await dialog.ShowDialog<string?>(this) is { Length: > 0 } name)
            await EditAsync(GitLocalAction.CreateBranch, name);
    }

    private async void RestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (selectedCommit is not { } commit)
            return;
        var cancel = new Button { Content = "取消", Classes = { "secondary" } };
        var restore = new Button { Content = "恢复并提交", Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog("恢复工程版本", new TextBlock
        {
            Text = $"恢复到 {commit.Id[..9]} · {commit.Subject}。当前改动和已有提交会保留在历史中。",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        }, cancel, restore);
        cancel.Click += (_, _) => dialog.Close(false);
        restore.Click += (_, _) => dialog.Close(true);
        if (await dialog.ShowDialog<bool>(this))
            await EditAsync(GitLocalAction.RestoreCommit, commit.Id);
    }

    private async void PdfLinkClicked(object? sender, RoutedEventArgs e)
    {
        var input = new TextBox
        {
            Text = owner.State.GitPdfUrl, Watermark = "https://…", MaxLength = 4096
        };
        var form = new StackPanel { Spacing = 8, Children =
        {
            new TextBlock
            {
                Text = "链接会写入 Git 工程清单，仓库读者都能看到。清空即可移除链接。",
                TextWrapping = Avalonia.Media.TextWrapping.Wrap
            },
            input
        }};
        var cancel = new Button { Content = "取消", Classes = { "secondary" } };
        var save = new Button { Content = "应用", Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog("PDF 下载链接", form, cancel, save);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) => dialog.Close(input.Text ?? "");
        if (await dialog.ShowDialog<string?>(this) is not { } url)
            return;
        await WithOperation(async token =>
        {
            owner.SetGitPdfUrl(url);
            if (LocalScope && owner.ProjectPath is not null)
                await RefreshLocalAsync(token);
            else if (ViewingCurrentBranch)
                await RefreshAsync(RemoteAddress, BranchName, token);
            GitStatus.Text = "PDF 链接已更新。提交后可随工程同步。";
        }, "正在更新 PDF 链接…");
    }

    private Task EditAsync(GitLocalAction action, string value) => WithOperation(async token =>
    {
        string result = await edit(action, value, token);
        if (closed)
            return;
        if (action == GitLocalAction.Commit)
            Message.Text = "";
        GitStatus.Text = result;
        await RefreshLocalAsync(token);
    }, "正在处理本地 Git 操作…");

    private async void FetchClicked(object? sender, RoutedEventArgs e) => await WithOperation(async token =>
    {
        await RefreshAsync(RemoteAddress, BranchName, token);
        GitStatus.Text = $"已获取 {Branches.ItemCount} 个分支 · {view?.Commits.Count ?? 0} 条提交";
    }, "正在获取远程分支、提交记录和本地改动…");

    private async void BranchSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || Branches.SelectedItem is not string branch || history is not { } active)
            return;
        if (!LocalScope)
            Branch.Text = branch;
        await WithOperation(async token =>
        {
            GitProjectBranchView found = await active.BrowseBranchAsync(branch, token);
            if (closed)
                return;
            ShowBranch(branch, found);
            GitStatus.Text = $"已获取 {branch} · {found.Commits.Count} 条提交";
        }, $"正在读取 {branch}…");
    }

    private async void CommitSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || history is not { } active || Commits.SelectedItem is not GitProjectCommit commit)
            return;
        await WithOperation(async token =>
        {
            var changes = await active.ReadCommitChangesAsync(commit.Id, token);
            string message = await active.ReadCommitMessageAsync(commit.Id, token);
            if (!closed)
            {
                ShowChanges(changes, commit);
                CommitMessage.Text = message;
            }
        }, "正在读取提交文件…");
    }

    private void LocalClicked(object? sender, RoutedEventArgs e)
    {
        if (view is not { } loaded)
            return;
        changingSelection = true;
        Commits.SelectedItem = null;
        changingSelection = false;
        ShowChanges(loaded.LocalChanges, null);
        UpdateControls();
    }

    private async void FileSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || history is not { } active || Files.SelectedItem is not GitFileRow file)
            return;
        string? commit = selectedCommit?.Id;
        await WithOperation(async token =>
        {
            string diff = await active.ReadDiffAsync(commit, file.Path, token);
            if (!closed)
                RenderDiff(string.IsNullOrEmpty(diff) ? "这项改动没有可预览的文本差异。" : diff);
        }, "正在比较文件…");
    }

    private async void PullClicked(object? sender, RoutedEventArgs e) => await SyncAsync(false);
    private async void PushClicked(object? sender, RoutedEventArgs e) => await SyncAsync(true);
    private void CancelClicked(object? sender, RoutedEventArgs e) => operation?.Cancel();

    private Task SyncAsync(bool push) => WithOperation(async token =>
    {
        string remote = RemoteAddress;
        string branch = BranchName;
        string status = await sync(remote, branch, push, Note.Length == 0 ? "保存同步前的工程改动" : Note, token);
        if (closed)
            return;
        try
        {
            await RefreshAsync(remote, branch, token);
            if (push)
                Message.Text = "";
            GitStatus.Text = status;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException)
        {
            GitStatus.Text = $"{status} 历史刷新失败。{error.Message}";
        }
    }, push ? "正在合并本地和远程改动，并推送到工程分支…" : "正在拉取并合并远程工程…");

    private async Task RefreshAsync(string remote, string branch, CancellationToken token)
    {
        GitProjectHistory candidate = await owner.OpenGitHistoryAsync(remote, token);
        try
        {
            GitProjectBranchView found = await candidate.BrowseBranchAsync(branch, token);
            if (closed)
                return;
            changingSelection = true;
            history?.Dispose();
            history = candidate;
            displayedRemote = remote;
            Branches.ItemsSource = candidate.Branches;
            Branches.SelectedItem = candidate.Branches.FirstOrDefault(item => item == branch);
            ShowBranch(branch, found);
        }
        finally
        {
            if (history != candidate)
                candidate.Dispose();
            changingSelection = false;
        }
    }

    private void ShowBranch(string branch, GitProjectBranchView found)
    {
        changingSelection = true;
        displayedBranch = branch;
        view = found;
        Commits.ItemsSource = found.Commits;
        Commits.SelectedItem = null;
        LogEmpty.IsVisible = found.Commits.Count == 0;
        LogEmpty.Text = LocalScope ? "填写提交说明后即可提交当前工程。" : "此分支还没有提交。首次推送会创建分支。";
        ShowChanges(found.LocalChanges, null);
        changingSelection = false;
    }

    private void ShowChanges(IReadOnlyList<GitProjectChange> changes, GitProjectCommit? commit)
    {
        bool prior = changingSelection;
        changingSelection = true;
        selectedCommit = commit;
        CommitMessagePanel.IsVisible = commit is not null;
        CommitMessage.Text = null;
        ChangeHeading.Text = commit is null ? "本地改动" : "提交改动";
        ChangeSummary.Text = commit is null ? $"{changes.Count} 个文件" : $"{commit.Id[..9]} · {changes.Count} 个文件 · {commit.Subject}";
        ToolTip.SetTip(ChangeSummary, ChangeSummary.Text);
        Files.ItemsSource = changes.Select(GitFileRow.From).ToArray();
        Files.SelectedItem = null;
        RenderDiff(changes.Count > 0 ? "选择文件后可查看增删内容。" : "没有改动文件。");
        changingSelection = prior;
    }

    private string currentDiff = "";

    private void RenderDiff(string text)
    {
        currentDiff = text;
        DiffText.Inlines?.Clear();
        int displayed = 0;
        foreach (string line in text.Split('\n'))
        {
            if (displayed++ > 1600)
            {
                DiffText.Inlines?.Add(new Run("… 仅显示前 1600 行 …"));
                break;
            }
            if (line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal) ||
                line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal))
                continue;
            var run = new Run(ReadableJson(line) + "\n");
            string? resource = line.StartsWith('+') ? "ReaderSuccess" : line.StartsWith('-') ? "ReaderError"
                : line.StartsWith("@@", StringComparison.Ordinal) ? "ReaderAccent" : null;
            if (resource is not null)
                run.Foreground = App.Brush(resource);
            DiffText.Inlines?.Add(run);
        }
        DiffScroll.Offset = new Avalonia.Vector(0, 0);
    }

    // The sync format escapes Unicode so older projects merge byte-for-byte.
    // Decode printable characters only in the preview, preserving escaped backslashes.
    private static string ReadableJson(string line) => EscapedUnicode().Replace(line, match =>
    {
        char value = (char)int.Parse(match.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return char.IsControl(value) ? match.Value : match.Value[..^6] + value;
    });

    [GeneratedRegex(@"(?<!\\)(?:\\\\)*\\u([0-9a-fA-F]{4})")]
    private static partial Regex EscapedUnicode();

    private async Task WithOperation(Func<CancellationToken, Task> action, string status)
    {
        if (closed || operation is not null)
            return;
        string? previous = GitStatus.Text;
        using var task = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        task.CancelAfter(TimeSpan.FromMinutes(3));
        operation = task;
        UpdateControls();
        GitStatus.Text = status;
        try
        {
            await action(task.Token);
            if (!closed && GitStatus.Text == status)
                GitStatus.Text = previous;
        }
        catch (GitProjectConflictException error) when (!closed)
        {
            GitStatus.Text = $"{error.Message}\n{string.Join(" · ", error.Files.Take(8).Select(file => GitFileRow.From(new(file, "")).Label))}";
        }
        catch (OperationCanceledException)
        {
            if (!closed)
                GitStatus.Text = "操作已停止或超时。";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            ArgumentException or JsonException or UnauthorizedAccessException)
        {
            if (!closed)
                GitStatus.Text = error.Message;
        }
        finally
        {
            operation = null;
            if (closed)
                history?.Dispose();
            else
                UpdateControls();
        }
    }
}
