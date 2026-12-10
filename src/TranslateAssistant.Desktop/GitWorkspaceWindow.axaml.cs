using TranslateAssistant.Core.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed record GitFileRow(string Path, string Status, string Label)
{
    public string StatusLabel => Status switch
    {
        "A" => Ui.Text("新增"),
        "D" => Ui.Text("删除"),
        "M" => Ui.Text("修改"),
        _ => Status
    };

    public IBrush BadgeForeground => Status switch
    {
        "A" => App.Brush("ReaderSuccess"),
        "D" => App.Brush("ReaderError"),
        _ => App.Brush("ReaderAccent")
    };

    public IBrush BadgeBackground => Status switch
    {
        "A" => App.Brush("ReaderSuccessFill"),
        "D" => App.Brush("ReaderErrorFill"),
        _ => App.Brush("ReaderSelected")
    };

    internal static GitFileRow From(GitProjectChange item)
    {
        string stem = System.IO.Path.GetFileNameWithoutExtension(item.Path);
        string folder = item.Path.Split('/')[0];
        string shortId = stem.Length >= 8 ? stem[..8] : stem;
        string label = folder switch
        {
            "ocr" when int.TryParse(stem, out int page) => Ui.Format($"第 {page} 页 · OCR"),
            "sentences" => Ui.Format($"句子校订 / 译文 · {shortId}"),
            "notes" => Ui.Format($"文本批注 · {shortId}"),
            "ink" => Ui.Format($"画笔批注 · {shortId}"),
            "layout" => Ui.Format($"句子重组 · {shortId}"),
            "chats" => Ui.Format($"AI 对话 · {shortId}"),
            "terms" => Ui.Format($"作品术语 · {shortId}"),
            _ => Ui.Text("工程清单")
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
    private IReadOnlyList<GitProjectCommit> allCommits = [];
    private CancellationTokenSource? operation;
    private bool localScope = true;
    private bool changingSelection;
    private bool closed;
    private string? displayedRemote;
    private string? displayedBranch;
    private GitProjectCommit? selectedCommit;
    private string currentDiff = "";

    public GitWorkspaceWindow() => InitializeComponent();

    internal GitWorkspaceWindow(DocumentSession owner, Func<string, string, bool, string, CancellationToken, Task<string>> sync,
        Func<GitLocalAction, string, CancellationToken, Task<string>> edit) : this()
    {
        this.owner = owner;
        string cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
        BlenderShortcutBar.Populate(GitShortcutHints,
        [
            new($"{cmd}+Enter", Ui.Text("提交本地改动")),
            new("", Ui.Text("点击提交/文件预览 Diff"), BlenderHintKind.MouseLeft),
            new("Esc", Ui.Text("关闭"))
        ]);
        this.sync = sync;
        this.edit = edit;
        GitDocument.Text = owner.State.OriginalName;
        Remote.Text = owner.State.GitSync?.Remote;
        Branch.Text = owner.State.GitSync?.Branch ?? "translateassistant";
        localScope = owner.ProjectPath is not null;
        GitStatus.Text = localScope ? Ui.Text("正在加载本地仓库…") : Ui.Text("填写远程地址后可从本地缓存或远程获取提交历史。");
        RenderDiff(Ui.Text("选择一项改动查看差异。"));
        Message.TextChanged += (_, _) => UpdateControls();
        Remote.TextChanged += (_, _) => UpdateControls();
        Branch.TextChanged += (_, _) => UpdateControls();
        AddHandler(KeyDownEvent, CommitShortcut, RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => RenderDiff(currentDiff);
        Opened += async (_, _) =>
        {
            if (localScope)
                await RefreshLocalView();
            else if (RemoteAddress.Length > 0 && BranchName.Length > 0)
                await LoadRemoteCachedAsync();
        };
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
    private string Note => Message.Text?.Trim() ?? "";
    private bool ViewingCurrentBranch => history is not null && (localScope
        ? local is not null && displayedRemote == local.RepositoryPath
        : displayedRemote == RemoteAddress && displayedBranch == BranchName);

    private async void CommitShortcut(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && localScope && Message.IsKeyboardFocusWithin && e.Key == Key.Enter &&
            e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control) &&
            CommitLocal.IsEnabled)
        {
            e.Handled = true;
            await EditAsync(GitLocalAction.Commit, Note);
        }
    }

    private void UpdateControls()
    {
        bool active = operation is not null;
        bool valid = RemoteAddress.Length > 0 && BranchName.Length > 0;
        bool hasLocal = localScope && local is not null;
        bool browsesAnotherBranch = hasLocal && displayedBranch is not null && displayedBranch != local!.Branch;
        bool hasCommit = view?.Commits.Count > 0;

        LocalScopeButton.Classes.Set("active", localScope);
        RemoteScopeButton.Classes.Set("active", !localScope);
        LocalScopeButton.IsEnabled = RemoteScopeButton.IsEnabled = !active;

        RefreshLocalButton.IsVisible = CommitLocal.IsVisible = LocalActions.IsVisible = localScope;
        RefreshLocalButton.IsEnabled = !active && owner.ProjectPath is not null;
        Fetch.IsVisible = Pull.IsVisible = Push.IsVisible = RemoteFields.IsVisible = !localScope;
        Fetch.IsEnabled = Pull.IsEnabled = Push.IsEnabled = !active && valid;
        Message.IsEnabled = Remote.IsEnabled = Branch.IsEnabled = PdfLinkButton.IsEnabled = !active;
        CommitBoxTitle.Text = localScope ? Ui.Text("提交说明") : Ui.Text("同步提交说明");
        CommitLocal.IsEnabled = !active && hasLocal && Note.Length > 0;

        BranchesLabel.Text = localScope ? Ui.Text("本地分支") : Ui.Text("远程分支");
        CurrentBranchLabel.Text = localScope
            ? (hasLocal ? Ui.Format($"分支 · {local!.Branch}") : Ui.Text("未保存工程"))
            : (string.IsNullOrEmpty(BranchName) ? Ui.Text("远程未配置") : Ui.Format($"远程 · {BranchName}"));
        NewBranch.IsVisible = localScope;
        NewBranch.IsEnabled = !active && hasLocal && Branches.Items.Count > 0;
        SwitchBranch.IsEnabled = MergeBranch.IsEnabled = !active && browsesAnotherBranch && hasCommit;
        RestoreCommit.IsVisible = hasLocal && !browsesAnotherBranch && selectedCommit is not null;
        RestoreCommit.IsEnabled = !active;
        Branches.IsEnabled = !active && (localScope ? hasLocal : displayedRemote == RemoteAddress);
        Commits.IsEnabled = Files.IsEnabled = LocalChangesButton.IsEnabled = !active && ViewingCurrentBranch;
        LocalChangesButton.Classes.Set("active", selectedCommit is null && ViewingCurrentBranch);
        Cancel.IsVisible = GitBusyBar.IsVisible = active;
        UpdateCacheBadge();
    }

    private void UpdateCacheBadge()
    {
        if (history is null)
        {
            CacheBadge.IsVisible = false;
            return;
        }
        CacheBadge.IsVisible = true;
        if (localScope)
            CacheBadgeText.Text = Ui.Text("本地直读");
        else if (history.UsedCache)
            CacheBadgeText.Text = history.LastFetchedAt is { } at ? Ui.Format($"本地缓存 · {at:MM-dd HH:mm}") : Ui.Text("本地缓存");
        else
            CacheBadgeText.Text = history.LastFetchedAt is { } at ? Ui.Format($"已同步 · {at:HH:mm}") : Ui.Text("已获取最新");
    }

    private async void LocalScopeClicked(object? sender, RoutedEventArgs e)
    {
        if (localScope || operation is not null)
            return;
        localScope = true;
        ClearHistory();
        UpdateControls();
        await RefreshLocalView();
    }

    private async void RemoteScopeClicked(object? sender, RoutedEventArgs e)
    {
        if (!localScope || operation is not null)
            return;
        localScope = false;
        ClearHistory();
        UpdateControls();
        if (RemoteAddress.Length > 0 && BranchName.Length > 0)
            await LoadRemoteCachedAsync();
        else
            GitStatus.Text = Ui.Text("填写远程地址和分支后，点击「获取远程」同步历史（后续打开会自动使用本地缓存）。");
    }

    private async void RefreshLocalClicked(object? sender, RoutedEventArgs e) => await RefreshLocalView();

    private Task RefreshLocalView() => WithOperation(async token =>
    {
        if (owner.ProjectPath is null)
        {
            GitStatus.Text = Ui.Text("先保存 .taproj 工程，即可使用本地 Git 版本管理。");
            return;
        }
        await RefreshLocalAsync(token);
        int localCount = view?.LocalChanges.Count ?? 0;
        GitStatus.Text = Ui.Format($"本地仓库就绪 · 分支 {local!.Branch} · {view?.Commits.Count ?? 0} 条提交 · {localCount} 项未提交改动");
    }, Ui.Text("正在读取本地仓库…"));

    private Task LoadRemoteCachedAsync() => WithOperation(async token =>
    {
        await RefreshAsync(RemoteAddress, BranchName, token, refreshRemote: false);
        string source = history?.UsedCache == true ? Ui.Text("已从本地缓存秒开") : Ui.Text("已获取远程历史");
        GitStatus.Text = Ui.Format($"{source} · {Branches.ItemCount} 个分支 · {view?.Commits.Count ?? 0} 条提交");
    }, Ui.Text("正在加载远程缓存…"));

    private async Task RefreshLocalAsync(CancellationToken token)
    {
        local = await owner.GetLocalGitAsync(token);
        await RefreshAsync(local.RepositoryPath, local.Branch, token, refreshRemote: false);
    }

    private void ClearHistory()
    {
        changingSelection = true;
        history?.Dispose();
        history = null;
        view = null;
        allCommits = [];
        displayedRemote = displayedBranch = null;
        Branches.ItemsSource = null;
        Commits.ItemsSource = null;
        CommitCountLabel.Text = Ui.Text("0 条");
        LocalChangesBadge.Text = "0";
        LocalChangesSubtext.Text = Ui.Text("查看当前工作区差异");
        LogEmpty.IsVisible = true;
        LogEmpty.Text = localScope ? Ui.Text("填写提交说明后即可提交当前工程。") : Ui.Text("点击「获取远程」后查看分支与提交历史。");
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
        var input = new TextBox { Watermark = Ui.Text("分支名"), MaxLength = 150 };
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" } };
        var create = new Button { Content = Ui.Text("创建"), Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Format($"从 {local?.Branch} 新建分支"), input, cancel, create);
        cancel.Click += (_, _) => dialog.Close();
        create.Click += (_, _) => dialog.Close(input.Text?.Trim());
        if (await dialog.ShowDialog<string?>(this) is { Length: > 0 } name)
            await EditAsync(GitLocalAction.CreateBranch, name);
    }

    private async void RestoreClicked(object? sender, RoutedEventArgs e)
    {
        if (selectedCommit is not { } commit)
            return;
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" } };
        var restore = new Button { Content = Ui.Text("恢复并提交"), Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Text("恢复工程版本"), new TextBlock
        {
            Text = Ui.Format($"恢复到 {commit.Id[..9]} · {commit.Subject}。当前改动和已有提交会保留在历史中。"),
            TextWrapping = TextWrapping.Wrap
        }, cancel, restore);
        cancel.Click += (_, _) => dialog.Close(false);
        restore.Click += (_, _) => dialog.Close(true);
        if (await dialog.ShowDialog<bool>(this))
            await EditAsync(GitLocalAction.RestoreCommit, commit.Id);
    }

    private async void PdfLinkClicked(object? sender, RoutedEventArgs e)
    {
        var input = new TextBox { Text = owner.State.GitPdfUrl, Watermark = "https://…", MaxLength = 4096 };
        var form = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = Ui.Text("链接会写入 Git 工程清单，仓库读者都能看到。清空即可移除链接。"), TextWrapping = TextWrapping.Wrap },
                input
            }
        };
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" } };
        var save = new Button { Content = Ui.Text("应用"), Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Text("PDF 下载链接"), form, cancel, save);
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) => dialog.Close(input.Text ?? "");
        if (await dialog.ShowDialog<string?>(this) is not { } url)
            return;
        await WithOperation(async token =>
        {
            owner.SetGitPdfUrl(url);
            if (localScope && owner.ProjectPath is not null)
                await RefreshLocalAsync(token);
            else if (ViewingCurrentBranch)
                await RefreshAsync(RemoteAddress, BranchName, token, refreshRemote: false);
            GitStatus.Text = Ui.Text("PDF 链接已更新。提交后可随工程同步。");
        }, Ui.Text("正在更新 PDF 链接…"));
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
    }, Ui.Text("正在处理本地 Git 操作…"), action.ToString());

    private async void FetchClicked(object? sender, RoutedEventArgs e) => await WithOperation(async token =>
    {
        await RefreshAsync(RemoteAddress, BranchName, token, refreshRemote: true);
        GitStatus.Text = Ui.Format($"已增量获取远程 · {Branches.ItemCount} 个分支 · {view?.Commits.Count ?? 0} 条提交");
    }, Ui.Text("正在增量获取远程分支与提交…"), Ui.Text("获取远程历史"));

    private async void BranchSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (changingSelection || Branches.SelectedItem is not string branch || history is not { } active)
            return;
        if (!localScope)
            Branch.Text = branch;
        await WithOperation(async token =>
        {
            GitProjectBranchView found = await active.BrowseBranchAsync(branch, token, refreshRemote: false);
            if (closed)
                return;
            ShowBranch(branch, found);
            GitStatus.Text = Ui.Format($"已切换视图至 {branch} · {found.Commits.Count} 条提交");
        }, Ui.Format($"正在读取 {branch}…"));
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
                CommitMessage.Text = message.TrimEnd();
            }
        }, Ui.Text("正在读取提交详情…"));
    }

    private void CommitSearchChanged(object? sender, TextChangedEventArgs e) => ApplyCommitFilter();

    private void ApplyCommitFilter()
    {
        string query = CommitSearch.Text?.Trim() ?? "";
        IReadOnlyList<GitProjectCommit> filtered = query.Length == 0
            ? allCommits
            : [.. allCommits.Where(item =>
                item.Subject.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Author.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.Id.StartsWith(query, StringComparison.OrdinalIgnoreCase) ||
                item.Refs.Contains(query, StringComparison.OrdinalIgnoreCase))];
        changingSelection = true;
        Commits.ItemsSource = filtered;
        CommitCountLabel.Text = query.Length == 0 ? Ui.Format($"{allCommits.Count} 条") : Ui.Format($"{filtered.Count}/{allCommits.Count} 条");
        changingSelection = false;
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
                RenderDiff(string.IsNullOrEmpty(diff) ? Ui.Text("这项改动没有可预览的文本差异。") : diff);
        }, Ui.Text("正在读取文件差异…"));
    }

    private async void PullClicked(object? sender, RoutedEventArgs e) => await SyncAsync(false);
    private async void PushClicked(object? sender, RoutedEventArgs e) => await SyncAsync(true);
    private void CancelClicked(object? sender, RoutedEventArgs e) => operation?.Cancel();

    private Task SyncAsync(bool push) => WithOperation(async token =>
    {
        string remote = RemoteAddress;
        string branch = BranchName;
        string status = await sync(remote, branch, push, Note.Length == 0 ? Ui.Text("保存同步前的工程改动") : Note, token);
        if (closed)
            return;
        try
        {
            await RefreshAsync(remote, branch, token, refreshRemote: true);
            if (push)
                Message.Text = "";
            GitStatus.Text = status;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException)
        {
            App.Log.Write("Git", "刷新同步历史", "失败", $"工程 {owner.DiagnosticId}", LogLevel.Warning, error);
            GitStatus.Text = Ui.Format($"{status} 历史刷新失败。{error.Message}");
        }
    }, push ? Ui.Text("正在合并本地与远程改动并推送…") : Ui.Text("正在拉取并合并远程工程…"), push ? Ui.Text("合并并推送") : Ui.Text("拉取并合并"));

    private async Task RefreshAsync(string remote, string branch, CancellationToken token, bool refreshRemote)
    {
        GitProjectHistory candidate = await owner.OpenGitHistoryAsync(remote, token, refreshRemote);
        try
        {
            GitProjectBranchView found = await candidate.BrowseBranchAsync(branch, token, refreshRemote);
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
        allCommits = found.Commits;
        LocalChangesBadge.Text = found.LocalChanges.Count.ToString(CultureInfo.InvariantCulture);
        LocalChangesSubtext.Text = found.LocalChanges.Count == 0 ? Ui.Text("工作区干净，暂无未提交改动") : Ui.Format($"共 {found.LocalChanges.Count} 项改动待提交");
        LogEmpty.IsVisible = found.Commits.Count == 0;
        LogEmpty.Text = localScope ? Ui.Text("暂无提交记录。在左下角填写说明即可创建首次提交。") : Ui.Text("此分支还没有提交。首次推送会创建分支。");
        changingSelection = false;
        ApplyCommitFilter();
        ShowChanges(found.LocalChanges, null);
    }

    private void ShowChanges(IReadOnlyList<GitProjectChange> changes, GitProjectCommit? commit)
    {
        bool prior = changingSelection;
        changingSelection = true;
        selectedCommit = commit;
        CommitMessagePanel.IsVisible = commit is not null;
        CommitMessage.Text = null;
        ChangeHeading.Text = commit is null ? Ui.Text("当前未提交改动") : Ui.Format($"提交 {commit.Id[..9]}");
        ChangeSummary.Text = commit is null
            ? Ui.Format($"{changes.Count} 个文件")
            : Ui.Format($"{commit.Author} · {commit.Time:yyyy-MM-dd HH:mm} · {changes.Count} 个文件");
        ToolTip.SetTip(ChangeSummary, ChangeSummary.Text);
        GitFileRow[] rows = changes.Select(GitFileRow.From).ToArray();
        Files.ItemsSource = rows;
        Files.SelectedItem = null;
        RenderDiff(changes.Count > 0 ? Ui.Text("点击上方任一文件以查看行级差异。") : Ui.Text("当前没有改动文件。"));
        changingSelection = prior;
    }

    private void RenderDiff(string text)
    {
        currentDiff = text;
        DiffLines.Children.Clear();
        int displayed = 0;
        var mono = new FontFamily("monospace, $Default");
        foreach (string line in text.Split('\n'))
        {
            if (displayed++ > 1600)
            {
                DiffLines.Children.Add(new TextBlock { Text = Ui.Text("… 仅显示前 1600 行 …"), Foreground = App.Brush("ReaderMuted"), FontSize = 11 });
                break;
            }
            if (line.StartsWith("diff --git ", StringComparison.Ordinal) || line.StartsWith("index ", StringComparison.Ordinal) ||
                line.StartsWith("--- ", StringComparison.Ordinal) || line.StartsWith("+++ ", StringComparison.Ordinal))
                continue;

            bool added = line.StartsWith('+');
            bool removed = line.StartsWith('-');
            bool hunk = line.StartsWith("@@", StringComparison.Ordinal);
            IBrush? bg = added ? App.Brush("ReaderSuccessFill") : removed ? App.Brush("ReaderErrorFill") : hunk ? App.Brush("ReaderSelected") : null;
            IBrush fg = added ? App.Brush("ReaderSuccess") : removed ? App.Brush("ReaderError") : hunk ? App.Brush("ReaderAccent") : App.Brush("ReaderInk");
            var block = new SelectableTextBlock
            {
                Text = ReadableJson(line),
                FontFamily = mono,
                FontSize = 12,
                Foreground = fg,
                LineHeight = 18
            };
            if (bg is not null)
            {
                DiffLines.Children.Add(new Border
                {
                    Background = bg,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(5, 1),
                    Child = block
                });
            }
            else
            {
                block.Padding = new Thickness(5, 1);
                DiffLines.Children.Add(block);
            }
        }
        DiffScroll.Offset = new Vector(0, 0);
    }

    private static string ReadableJson(string line) => EscapedUnicode().Replace(line, match =>
    {
        char value = (char)int.Parse(match.Groups[1].ValueSpan, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return char.IsControl(value) ? match.Value : match.Value[..^6] + value;
    });

    [GeneratedRegex(@"(?<!\\)(?:\\\\)*\\u([0-9a-fA-F]{4})")]
    private static partial Regex EscapedUnicode();

    private async Task WithOperation(Func<CancellationToken, Task> action, string status, string operationName = "读取工作区")
    {
        if (closed || operation is not null)
            return;
        using var trace = App.Log.Begin("Git", operationName, $"工程 {owner.DiagnosticId}");
        string? previous = GitStatus.Text;
        using var task = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        task.CancelAfter(TimeSpan.FromMinutes(3));
        operation = task;
        UpdateControls();
        GitStatus.Text = status;
        try
        {
            await action(task.Token);
            trace.Complete();
            if (!closed && GitStatus.Text == status)
                GitStatus.Text = previous;
        }
        catch (GitProjectConflictException error) when (!closed)
        {
            trace.Warn($"冲突 {error.Files.Count} 处 · 合并已中止", error);
            GitStatus.Text = $"{error.Message}\n{string.Join(" · ", error.Files.Take(8).Select(file => GitFileRow.From(new(file, "")).Label))}";
        }
        catch (OperationCanceledException)
        {
            if (!closed)
                GitStatus.Text = Ui.Text("操作已停止或超时。");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
            ArgumentException or JsonException or UnauthorizedAccessException)
        {
            trace.Fail(error);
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
