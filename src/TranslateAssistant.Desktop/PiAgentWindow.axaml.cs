using Avalonia.Input.Platform;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class PiAgentWindow : Window
{
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    private readonly PiProjectAgent agent = new();
    private readonly DocumentSession owner = null!;
    private readonly Func<AiProvider[]> providers = null!;
    private readonly Func<Task> configure = null!;
    private readonly Action openHistory = null!;
    private readonly Action conversationChanged = null!;
    private readonly Action<AgentProjectSnapshot, IReadOnlyList<AgentProjectEdit>> apply = null!;
    private readonly ConcurrentQueue<(CancellationTokenSource Job, AgentActivity Activity)> incoming = new();
    private readonly List<ProposalChoice> choices = [];
    private readonly DispatcherTimer elapsedTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private AssistantConversation conversation = null!;
    private CancellationTokenSource? request;
    private Stopwatch? activeClock;
    private AgentProjectSnapshot? baseline;
    private TurnCard? currentTurn;
    private string reviewFilter = "all";
    private bool closed;
    private bool scrollQueued;
    private int drainPosted;

    public PiAgentWindow() => InitializeComponent();

    internal PiAgentWindow(DocumentSession owner, AssistantConversation conversation, Func<AiProvider[]> providers,
        Func<Task> configure, Action openHistory, Action conversationChanged,
        Action<AgentProjectSnapshot, IReadOnlyList<AgentProjectEdit>> apply, bool initialUseGlossary = true) : this()
    {
        this.owner = owner;
        this.conversation = conversation;
        this.providers = providers;
        this.configure = configure;
        this.openHistory = openHistory;
        this.conversationChanged = conversationChanged;
        this.apply = apply;
        GlossaryChip.IsChecked = initialUseGlossary;
        string cmd = Mac ? "⌘" : "Ctrl";
        BlenderShortcutBar.Populate(PiShortcutHints,
        [
            new($"{cmd}+Enter", Ui.Text("发送任务")),
            new("Enter", Ui.Text("换行")),
            new("Esc", Ui.Text("关闭"))
        ]);
        Title = $"Pi Agent · {owner.State.OriginalName}";
        elapsedTimer.Tick += (_, _) =>
        {
            if (activeClock is { } clock && request is not null)
                LiveTimer.Text = $"{(int)clock.Elapsed.TotalSeconds}s";
        };
        foreach (AssistantTurn saved in conversation.Turns)
        {
            var turn = AddTurn(saved.Question, saved.Attachments);
            turn.SetFinalAnswer(saved.Reply.Answer);
            turn.SetStatus(saved.ProviderLabel ?? Ui.Text("历史记录"), Muted);
        }
        InitializeRunControls();
        ScopePicker.SelectionChanged += (_, _) => UpdateComposer();
        Draft.TextChanged += (_, _) => UpdateComposer();
        AddHandler(KeyDownEvent, SendShortcut, RoutingStrategies.Tunnel);
        Activated += (_, _) => { RefreshModels(); UpdateComposer(); };
        Opened += (_, _) =>
        {
            UpdateComposer();
            QueueScroll();
            Draft.Focus();
        };
        ToolTip.SetTip(ProjectContext, owner.ProjectPath is { } path ? Path.GetFileName(path) : owner.State.OriginalName);
    }

    private void PromptClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string prompt } || request is not null)
            return;
        Draft.Text = prompt;
        Draft.CaretIndex = prompt.Length;
        Draft.Focus();
    }

    private void NewThreadClicked(object? sender, RoutedEventArgs e)
    {
        if (request is not null || choices.Count > 0)
            return;
        conversation = AssistantConversation.Start("", AssistantTask.Agent, "", "", "",
            conversation.TargetLanguage, "Pi Agent", []);
        ConversationTurns.Children.Clear();
        currentTurn = null;
        attachments.Clear();
        attachmentNotice = null;
        RenderAttachments();
        UpdateComposer();
        Draft.Focus();
    }

    private async void ConfigureClicked(object? sender, RoutedEventArgs e)
    {
        await configure();
        RefreshModels();
        if (!closed)
        {
            Activate();
            UpdateComposer();
            Draft.Focus();
        }
    }

    private void HistoryClicked(object? sender, RoutedEventArgs e) => openHistory();
    private async void SendClicked(object? sender, RoutedEventArgs e) => await SendAsync();

    private void StopClicked(object? sender, RoutedEventArgs e)
    {
        request?.Cancel();
        UpdateComposer();
    }

    private async void SendShortcut(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && Draft.IsKeyboardFocusWithin && e.Key == Key.Enter &&
            e.KeyModifiers == (Mac ? KeyModifiers.Meta : KeyModifiers.Control))
        {
            e.Handled = true;
            await SendAsync();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        elapsedTimer.Stop();
        request?.Cancel();
        base.OnClosed(e);
    }

    private void GlossaryChipClicked(object? sender, RoutedEventArgs e) => UpdateComposer();

    private void UpdateComposer()
    {
        if (closed)
            return;
        bool busy = request is not null;
        var available = OrderedProviders();
        bool missingKey = available.Length == 0;
        string pageInfo = Ui.Format($"第 {owner.State.CurrentPage + 1} 页 / 共 {owner.Document.PageCount} 页");
        ProjectContext.Text = $"{owner.State.OriginalName}  ·  {pageInfo}";
        string accessText = AccessPicker.SelectedItem as string ?? Ui.Text("审核后修改");
        string scopeText = AccessPicker.SelectedIndex == (int)AgentAccess.Conversation
            ? Ui.Text("不读取工程") : ScopePicker.SelectedItem as string ?? Ui.Text("当前页");
        int glossaryCount = owner.GetActiveAssistantGlossary(conversation.TargetLanguage).Count;
        bool useGlossary = GlossaryChip.IsChecked == true;
        GlossaryChip.Content = useGlossary
            ? (glossaryCount > 0 ? Ui.Format($"术语表 · {glossaryCount}") : Ui.Text("术语表 · 开"))
            : Ui.Text("术语表 · 关");
        ScopeBadge.Text = $"{scopeText} · {accessText}" + (useGlossary && glossaryCount > 0 ? Ui.Format($" · 术语 {glossaryCount}") : "");
        NewThreadButton.IsEnabled = !busy && choices.Count == 0 && ConversationTurns.Children.Count > 0;
        RunControls.IsEnabled = !busy && !addingAttachments;
        EffortPicker.IsEnabled = available.FirstOrDefault()?.Kind == ProviderKind.DeepSeek;
        ScopePicker.IsEnabled = AccessPicker.SelectedIndex != (int)AgentAccess.Conversation;
        bool imageConflict = !missingKey && !available.Any(p => p.CanReadImages) && attachments.Any(item => item.Data is not null);
        AttachmentMessage.Text = imageConflict ? Ui.Text("没有可用的图像模型。") : attachmentNotice;
        AttachmentMessage.IsVisible = !string.IsNullOrEmpty(AttachmentMessage.Text);
        AttachmentChips.IsEnabled = !busy && !addingAttachments;
        SendHint.Text = Mac ? Ui.Text("⌘+Enter 发送") : Ui.Text("Ctrl+Enter 发送");
        SendHint.IsVisible = !busy;
        LiveTimer.IsVisible = busy;
        Welcome.IsVisible = ConversationTurns.Children.Count == 0;
        ConversationTurns.IsVisible = !Welcome.IsVisible;
        Draft.IsEnabled = !busy;
        SendButton.IsVisible = !busy;
        SendButton.IsEnabled = !busy && !addingAttachments && !imageConflict && !missingKey && choices.Count == 0 && !string.IsNullOrWhiteSpace(Draft.Text);
        StopButton.IsVisible = busy;
        StopButton.IsEnabled = request?.IsCancellationRequested == false;
        StopButton.Content = StopButton.IsEnabled ? Ui.Text("停止") : Ui.Text("正在停止…");
        ComposerNotice.IsVisible = !busy && (missingKey || choices.Count > 0);
        ConfigureButton.IsVisible = missingKey && choices.Count == 0;
        ComposerMessage.Text = choices.Count > 0 ? Ui.Text("本轮有待确认的修改，请在右侧审核面板应用或放弃后继续对话。") :
            Ui.Text("请先在设置中配置 AI 服务。");
    }

    private async Task SendAsync()
    {
        if (closed || !SendButton.IsEnabled || request is not null || choices.Count > 0 || Draft.Text?.Trim() is not { Length: > 0 } prompt ||
            OrderedProviders() is not { Length: > 0 } available)
            return;

        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        request = job;
        AgentRunOptions options = ReadRunOptions(available[0].Model);
        AgentAttachment[] inputs = [.. attachments];
        using var trace = App.Log.Begin("AI", "Pi Agent", $"工程 {owner.DiagnosticId} · {options.Model} · {options.Effort} · " +
            $"{options.Access} · {options.Scope} · 附件 {inputs.Length} 份");
        string[] filenames = inputs.Select(item => item.Name).ToArray();
        var turn = currentTurn = AddTurn(prompt, filenames);
        var clock = activeClock = Stopwatch.StartNew();
        LiveTimer.Text = "0s";
        elapsedTimer.Start();
        Draft.Text = "";
        UpdateComposer();
        turn.SetStatus(Ui.Text("读取工程快照…"), Muted);
        QueueScroll();
        try
        {
            var snapshot = await Task.Run(() => owner.CreateAgentSnapshot(job.Token,
                readProject: options.Access != AgentAccess.Conversation, currentPageOnly: options.Scope == AgentScope.CurrentPage), job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (closed)
                return;
            turn.SetStatus(options.Access == AgentAccess.Conversation ? Ui.Text("等待回复…") : Ui.Format($"第 {snapshot.CurrentPage} 页 · 思考与调用工具…"), Muted);
            IReadOnlyList<AssistantGlossaryTerm> glossary = GlossaryChip.IsChecked == true
                ? owner.GetActiveAssistantGlossary(conversation.TargetLanguage, maxCount: 120)
                : [];
            var result = await ProviderChain.RunAsync(available, inputs.Any(a => a.Data != null), p =>
            {
                Enqueue(job, new AgentActivity(AgentActivityKind.ProviderChanged, Text: p.ToString()));
                return agent.AskAsync(snapshot, conversation, prompt, p, options with { Model = p.Model }, inputs,
                    activity => Enqueue(job, activity), job.Token, glossary);
            }, job.Token, MainWindow.ReportProviderFailure);
            var reply = result.Value;
            DrainActivities();
            if (closed)
                return;
            job.Token.ThrowIfCancellationRequested();
            var savedTurn = new AssistantTurn(prompt, new(reply.Answer, []))
            {
                ProviderLabel = result.Provider.ToString(),
                Attachments = filenames.Length > 0 ? filenames : null,
                Access = options.Access,
                AgentScopePage = options.Access != AgentAccess.Conversation && options.Scope == AgentScope.CurrentPage
                    ? snapshot.CurrentPage : null
            };
            AssistantConversation saved = owner.TryAppendAssistantTurn(conversation, savedTurn, job.Token)
                ?? throw new InvalidOperationException(Ui.Text("对话已在其他窗口更新。请从历史记录重新打开后继续。"));
            conversation = saved;
            trace.Complete($"{result.Provider} · 提出修改 {reply.Edits.Count} 项");
            attachments.Clear();
            attachmentNotice = null;
            RenderAttachments();
            turn.Finish(clock.Elapsed);
            turn.SetFinalAnswer(reply.Answer);
            if (reply.Edits.Count > 0)
            {
                turn.SetStatus(result.Provider + " · " + Ui.Format($"待确认 {reply.Edits.Count} 项修改 · {Math.Max(1, (int)clock.Elapsed.TotalSeconds)}s"), Accent);
                ShowReview(snapshot, reply.Edits);
            }
            else
                turn.SetStatus(result.Provider + " · " + Ui.Format($"已完成 · {Math.Max(1, (int)clock.Elapsed.TotalSeconds)}s"), Success);
            conversationChanged();
            if (NearBottom)
                QueueScroll();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!closed)
                FinishInterrupted(turn, prompt, Ui.Text("已停止"), null, clock.Elapsed);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or JsonException)
        {
            trace.Fail(error);
            if (!closed)
                FinishInterrupted(turn, prompt, Ui.Text("任务未完成"), error.Message, clock.Elapsed);
        }
        finally
        {
            elapsedTimer.Stop();
            activeClock = null;
            request = null;
            if (!closed)
            {
                UpdateComposer();
                if (choices.Count == 0)
                    Draft.Focus();
            }
        }
    }

    private void FinishInterrupted(TurnCard turn, string prompt, string status, string? error, TimeSpan elapsed)
    {
        DrainActivities();
        turn.Finish(elapsed, interrupted: true);
        turn.SetStatus(status, error is null ? Muted : Error);
        if (error is not null)
        {
            turn.Answer.Children.Add(new Border
            {
                Background = App.Brush("ReaderErrorFill"),
                BorderBrush = Error,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(10, 8),
                Child = new SelectableTextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Error, FontSize = 12 }
            });
        }
        Draft.Text = prompt;
        Draft.CaretIndex = prompt.Length;
        if (NearBottom)
            QueueScroll();
    }

    private void Enqueue(CancellationTokenSource job, AgentActivity activity)
    {
        incoming.Enqueue((job, activity));
        if (Interlocked.Exchange(ref drainPosted, 1) == 0)
            Dispatcher.UIThread.Post(DrainActivities, DispatcherPriority.Background);
    }

    private void DrainActivities()
    {
        Interlocked.Exchange(ref drainPosted, 0);
        bool follow = NearBottom;
        bool updated = false;
        while (incoming.TryDequeue(out var update))
        {
            if (closed || !ReferenceEquals(update.Job, request) || currentTurn is null)
                continue;
            currentTurn.Accept(update.Activity);
            updated = true;
        }
        if (updated && currentTurn is { } turn)
        {
            turn.FlushText();
            if (follow)
                QueueScroll();
        }
    }

    private bool NearBottom => ConversationScroll.Extent.Height - ConversationScroll.Viewport.Height - ConversationScroll.Offset.Y < 96;

    private void QueueScroll()
    {
        if (scrollQueued)
            return;
        scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            scrollQueued = false;
            if (!closed)
                ConversationScroll.ScrollToEnd();
        }, DispatcherPriority.Loaded);
    }

    private TurnCard AddTurn(string prompt, IReadOnlyList<string>? filenames = null)
    {
        var turn = new TurnCard(this, prompt, filenames);
        ConversationTurns.Children.Add(turn.Root);
        return turn;
    }

    private void SetReviewDrawerVisible(bool visible)
    {
        bool opening = visible && !ReviewPanel.IsVisible;
        ReviewPanel.IsVisible = visible;
        ReviewSplitter.IsVisible = visible;
        WorkspaceGrid.ColumnDefinitions[1].Width = visible ? new GridLength(4) : new GridLength(0);
        WorkspaceGrid.ColumnDefinitions[2].Width = visible ? new GridLength(368) : new GridLength(0);
        if (opening)
            MaterialMotion.SlideReveal(ReviewPanel, dx: 16, dy: 0, durationMs: 180);
    }

    private void ShowReview(AgentProjectSnapshot snapshot, IReadOnlyList<AgentProjectEdit> edits)
    {
        baseline = snapshot;
        choices.Clear();
        reviewFilter = "all";
        UpdateFilterButtons();
        Proposals.Children.Clear();
        var byId = snapshot.Sentences.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        foreach (AgentProjectEdit edit in edits)
        {
            AgentSentence? entry = byId.GetValueOrDefault(edit.Id);
            (string kind, string? before) = edit.Kind switch
            {
                "original" => (Ui.Text("原文校订"), entry?.Original),
                "translation" => (Ui.Text("译文"), entry?.Translation),
                _ => (Ui.Text("标签"), entry is { Tags.Count: > 0 } ? string.Join("、", entry.Tags) : null)
            };
            var check = new CheckBox
            {
                IsChecked = true,
                Content = entry is null ? kind : Ui.Format($"第 {entry.Page} 页 · {kind}"),
                FontWeight = FontWeight.SemiBold,
                Padding = new Thickness(4, 1),
                MinHeight = 26
            };
            AutomationProperties.SetName(check, entry is null ? kind : $"{check.Content} · {entry.Original}");
            var kindPill = new Border
            {
                Background = edit.Kind == "original" ? App.Brush("AnalysisOrangeFill")
                    : edit.Kind == "translation" ? App.Brush("AnalysisBlueFill")
                    : App.Brush("ReaderSelected"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(6, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = kind,
                    FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = edit.Kind == "original" ? App.Brush("AnalysisOrange")
                        : edit.Kind == "translation" ? App.Brush("AnalysisBlue")
                        : Accent
                }
            };
            var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { check, kindPill } };
            Grid.SetColumn(kindPill, 1);
            var body = new StackPanel { Spacing = 6, Children = { header } };
            if (entry is not null && edit.Kind != "original")
            {
                body.Children.Add(new TextBlock
                {
                    Text = entry.Original,
                    TextWrapping = TextWrapping.Wrap,
                    MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    Foreground = Muted,
                    FontSize = 12
                });
            }
            if (!string.IsNullOrWhiteSpace(before))
                body.Children.Add(DiffBlock(Ui.Text("− 当前"), before, added: false));
            body.Children.Add(DiffBlock(edit.Kind == "tag" ? Ui.Text("+ 新增标签") : Ui.Text("+ 建议修改"), edit.Text, added: true));
            var card = new Border { Classes = { "piProposal" }, Child = body };
            choices.Add(new(edit, check, card));
            check.IsCheckedChanged += (_, _) =>
            {
                ApplyError.IsVisible = false;
                UpdateReviewSelection();
            };
            Proposals.Children.Add(card);
        }
        ApplyError.IsVisible = false;
        SetReviewDrawerVisible(choices.Count > 0);
        ReviewToggle.IsVisible = choices.Count > 0;
        ReviewToggleText.Text = Ui.Format($"待确认 {choices.Count}");
        UpdateReviewSelection();
    }

    private void ReviewFilterClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string filter })
            return;
        reviewFilter = filter;
        UpdateFilterButtons();
        foreach (ProposalChoice choice in choices)
            choice.Card.IsVisible = reviewFilter == "all" || choice.Edit.Kind == reviewFilter;
    }

    private void UpdateFilterButtons()
    {
        FilterAll.Classes.Set("active", reviewFilter == "all");
        FilterOriginal.Classes.Set("active", reviewFilter == "original");
        FilterTranslation.Classes.Set("active", reviewFilter == "translation");
        FilterTag.Classes.Set("active", reviewFilter == "tag");
    }

    private Border DiffBlock(string label, string value, bool added)
    {
        IBrush fg = added ? Success : Error;
        IBrush bg = added ? App.Brush("ReaderSuccessFill") : App.Brush("ReaderErrorFill");
        var labelBlock = new TextBlock { Text = label, FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = fg };
        return new Border
        {
            Background = bg,
            BorderBrush = fg,
            BorderThickness = new Thickness(2, 0, 0, 0),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 5),
            Child = new StackPanel
            {
                Spacing = 2,
                Children = { labelBlock, new SelectableTextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 } }
            }
        };
    }

    private void ToggleReviewClicked(object? sender, RoutedEventArgs e)
    {
        if (choices.Count > 0)
            SetReviewDrawerVisible(!ReviewPanel.IsVisible);
    }

    private void SelectAllClicked(object? sender, RoutedEventArgs e)
    {
        var visible = choices.Where(choice => choice.Card.IsVisible).ToArray();
        bool select = visible.Any(choice => choice.Select.IsChecked != true);
        foreach (ProposalChoice choice in visible)
            choice.Select.IsChecked = select;
    }

    private void UpdateReviewSelection()
    {
        int count = choices.Count(choice => choice.Select.IsChecked == true);
        SelectionSummary.Text = $"{count} / {choices.Count}";
        SelectAllButton.Content = count == choices.Count ? Ui.Text("取消全选") : Ui.Text("全选");
        ApplyButton.Content = count > 0 ? Ui.Format($"应用所选 {count} 项") : Ui.Text("应用所选");
        ApplyButton.IsEnabled = count > 0;
    }

    private void ApplyClicked(object? sender, RoutedEventArgs e)
    {
        AgentProjectEdit[] selected = [.. choices.Where(choice => choice.Select.IsChecked == true).Select(choice => choice.Edit)];
        if (baseline is null || selected.Length == 0)
            return;
        try
        {
            apply(baseline, selected);
            int skipped = choices.Count - selected.Length;
            ClearReview(skipped > 0 ? Ui.Format($"已应用 {selected.Length} 项 · 跳过 {skipped} 项") : Ui.Format($"已应用 {selected.Length} 项"), Success);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            ApplyError.Text = error.Message;
            ApplyError.IsVisible = true;
        }
    }

    private void DiscardClicked(object? sender, RoutedEventArgs e) =>
        ClearReview(Ui.Format($"已放弃 {choices.Count} 项待确认修改"), Muted);

    private void ClearReview(string status, IBrush brush)
    {
        currentTurn?.SetStatus(status, brush);
        choices.Clear();
        baseline = null;
        Proposals.Children.Clear();
        SetReviewDrawerVisible(false);
        ReviewToggle.IsVisible = false;
        UpdateComposer();
        Draft.Focus();
    }

    private async Task CopyReplyAsync(string text, Button button)
    {
        if (Clipboard is not { } clipboard || string.IsNullOrEmpty(text))
            return;
        try
        {
            await clipboard.SetTextAsync(text);
            button.Content = Ui.Text("已复制");
            await Task.Delay(1400);
            if (!closed)
                button.Content = Ui.Text("复制");
        }
        catch { }
    }

    private IBrush Muted => App.Brush("ReaderMuted");
    private IBrush Accent => App.Brush("ReaderAccent");
    private IBrush Success => App.Brush("ReaderSuccess");
    private IBrush Error => App.Brush("ReaderError");

    private sealed record ProposalChoice(AgentProjectEdit Edit, CheckBox Select, Border Card);

    private static readonly Regex InlineFormat = new(@"\*\*([^*\r\n]+)\*\*|`([^`\r\n]+)`", RegexOptions.CultureInvariant);
    private static readonly Regex NumberedList = new(@"^(\d+)\.\s+(.*)$", RegexOptions.CultureInvariant);

    private static Control RenderAnswer(string value)
    {
        var answer = new StackPanel { Spacing = 6 };
        var paragraph = new List<string>();
        var codeBlock = new List<string>();
        bool inCode = false;

        foreach (string line in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Append(""))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph();
                if (!inCode)
                {
                    inCode = true;
                    codeBlock.Clear();
                }
                else
                {
                    inCode = false;
                    answer.Children.Add(new Border
                    {
                        Background = App.Brush("ReaderInset"),
                        BorderBrush = App.Brush("ReaderDivider"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(11, 8),
                        Child = new SelectableTextBlock
                        {
                            Text = string.Join("\n", codeBlock),
                            FontFamily = new FontFamily("monospace, $Default"),
                            FontSize = 12,
                            TextWrapping = TextWrapping.Wrap,
                            LineHeight = 19
                        }
                    });
                    codeBlock.Clear();
                }
                continue;
            }
            if (inCode)
            {
                codeBlock.Add(line);
                continue;
            }
            if (line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal) ||
                line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                answer.Children.Add(FormattedLine(line.TrimStart('#').TrimStart(), heading: true));
            }
            else if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                FlushParagraph();
                answer.Children.Add(new Border
                {
                    BorderBrush = App.Brush("ReaderAccent"),
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(10, 2, 0, 2),
                    Child = FormattedLine(line[2..])
                });
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                var detail = FormattedLine(line[2..]);
                var list = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("16,*"),
                    Children = { new TextBlock { Text = "•", Foreground = App.Brush("ReaderMuted"), VerticalAlignment = VerticalAlignment.Top }, detail }
                };
                Grid.SetColumn(detail, 1);
                answer.Children.Add(list);
            }
            else if (NumberedList.Match(line) is { Success: true } numbered)
            {
                FlushParagraph();
                var detail = FormattedLine(numbered.Groups[2].Value);
                var list = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("22,*"),
                    Children = { new TextBlock { Text = numbered.Groups[1].Value + ".", Foreground = App.Brush("ReaderMuted"), VerticalAlignment = VerticalAlignment.Top }, detail }
                };
                Grid.SetColumn(detail, 1);
                answer.Children.Add(list);
            }
            else if (string.IsNullOrWhiteSpace(line))
                FlushParagraph();
            else
                paragraph.Add(line);
        }
        return answer;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
                return;
            answer.Children.Add(FormattedLine(string.Join("\n", paragraph)));
            paragraph.Clear();
        }

        static SelectableTextBlock FormattedLine(string text, bool heading = false)
        {
            var block = new SelectableTextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = heading ? 15 : 13.5,
                FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal,
                LineHeight = heading ? 22 : 21.5
            };
            var inlines = new InlineCollection();
            int previous = 0;
            foreach (Match match in InlineFormat.Matches(text))
            {
                if (match.Index > previous)
                    inlines.Add(new Run(text[previous..match.Index]));
                if (match.Groups[1].Success)
                    inlines.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeight.SemiBold });
                else
                    inlines.Add(new Run(match.Groups[2].Value) { FontFamily = new FontFamily("monospace, $Default"), Foreground = App.Brush("ReaderAccent") });
                previous = match.Index + match.Length;
            }
            if (previous < text.Length)
                inlines.Add(new Run(text[previous..]));
            block.Inlines = inlines;
            return block;
        }
    }

    private sealed class TurnCard
    {
        private readonly PiAgentWindow window;
        private readonly TextBlock status = new() { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
        private readonly Button copyButton = new() { Content = Ui.Text("复制"), Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(7, 2), IsVisible = false };
        private readonly StackPanel steps = new() { Spacing = 4 };
        private readonly Border thinkingCard;
        private readonly Button thinkingToggle;
        private readonly TextBlock thinkingTitle = new() { Text = Ui.Text("思考过程"), FontSize = 11.5, Foreground = App.Brush("ReaderMuted"), VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock thinkingArrow = new() { Text = "⌄", FontSize = 12, Foreground = App.Brush("ReaderMuted"), VerticalAlignment = VerticalAlignment.Center };
        private readonly ScrollViewer thinkingBody;
        private readonly SelectableTextBlock thinkingText = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = App.Brush("ReaderMuted"), LineHeight = 18 };
        private readonly StringBuilder thinkingBuffer = new();
        private readonly Border activity;
        private readonly Button activityToggle;
        private readonly TextBlock activityTitle = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock activityArrow = new() { Text = "⌃", FontSize = 12, Foreground = App.Brush("ReaderMuted"), VerticalAlignment = VerticalAlignment.Center };
        private readonly ScrollViewer activityBody;
        private readonly Dictionary<string, (TextBlock State, TextBlock Detail, Stopwatch Clock)> toolStates = new(StringComparer.Ordinal);
        private readonly HashSet<string> finished = new(StringComparer.Ordinal);
        private readonly StringBuilder text = new();
        private readonly SelectableTextBlock live = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 21.5, IsVisible = false };
        private string? finalAnswerText;

        public TurnCard(PiAgentWindow window, string prompt, IReadOnlyList<string>? filenames)
        {
            this.window = window;
            var promptStack = new StackPanel { Spacing = 6 };
            promptStack.Children.Add(new SelectableTextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, LineHeight = 21 });
            if (filenames is { Count: > 0 })
            {
                var chips = new WrapPanel();
                foreach (string name in filenames)
                {
                    chips.Children.Add(new Border
                    {
                        Background = App.Brush("ReaderSurface"),
                        BorderBrush = App.Brush("ReaderDivider"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(6, 2),
                        Margin = new Thickness(0, 0, 5, 3),
                        Child = new TextBlock { Text = name, FontSize = 11, Foreground = App.Brush("ReaderMuted") }
                    });
                }
                promptStack.Children.Add(chips);
            }
            var bubble = new Border
            {
                Background = App.Brush("ReaderSelected"),
                BorderBrush = App.Brush("ReaderDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14, 14, 4, 14),
                Padding = new Thickness(14, 10),
                HorizontalAlignment = HorizontalAlignment.Right,
                MaxWidth = 560,
                Child = promptStack
            };

            copyButton.Click += async (_, _) =>
            {
                if (finalAnswerText is { Length: > 0 } content)
                    await window.CopyReplyAsync(content, copyButton);
            };
            var headerLeft = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = "Pi Agent", FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    status
                }
            };
            var assistantHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { headerLeft, copyButton } };
            Grid.SetColumn(copyButton, 1);

            var thinkingHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { thinkingTitle, thinkingArrow } };
            Grid.SetColumn(thinkingArrow, 1);
            thinkingToggle = new Button
            {
                Content = thinkingHeader,
                Classes = { "quiet" },
                Padding = new Thickness(10, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            thinkingBody = new ScrollViewer
            {
                MaxHeight = 140,
                IsVisible = false,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Padding = new Thickness(10, 0, 10, 8),
                Content = thinkingText
            };
            thinkingCard = new Border
            {
                IsVisible = false,
                CornerRadius = new CornerRadius(9),
                ClipToBounds = true,
                BorderThickness = new Thickness(1),
                BorderBrush = App.Brush("ReaderDivider"),
                Background = App.Brush("ReaderInset"),
                Child = new StackPanel { Children = { thinkingToggle, thinkingBody } }
            };
            thinkingToggle.Click += (_, _) =>
            {
                thinkingBody.IsVisible = !thinkingBody.IsVisible;
                thinkingArrow.Text = thinkingBody.IsVisible ? "⌃" : "⌄";
            };

            var toggleContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, Children = { activityTitle, activityArrow } };
            Grid.SetColumn(activityArrow, 1);
            activityToggle = new Button
            {
                Content = toggleContent,
                Classes = { "quiet" },
                Padding = new Thickness(10, 7),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            activityBody = new ScrollViewer
            {
                MaxHeight = 180,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Padding = new Thickness(10, 0, 10, 8),
                Content = steps
            };
            activity = new Border
            {
                IsVisible = false,
                CornerRadius = new CornerRadius(10),
                ClipToBounds = true,
                BorderThickness = new Thickness(1),
                BorderBrush = App.Brush("ReaderDivider"),
                Background = App.Brush("ReaderSurface"),
                Child = new StackPanel { Children = { activityToggle, activityBody } }
            };
            activityToggle.Click += (_, _) =>
            {
                activityBody.IsVisible = !activityBody.IsVisible;
                activityArrow.Text = activityBody.IsVisible ? "⌃" : "⌄";
                UpdateActivityAutomation();
            };

            Answer.Children.Add(live);
            var reply = new StackPanel { Spacing = 8, Children = { assistantHeader, thinkingCard, activity, Answer } };
            Root = new StackPanel { Spacing = 12, Children = { bubble, reply } };
        }

        public StackPanel Root { get; }
        public StackPanel Answer { get; } = new() { Spacing = 6 };

        public void SetStatus(string value, IBrush brush)
        {
            status.IsVisible = true;
            status.Foreground = brush;
            status.Text = value;
        }

        public void SetFinalAnswer(string answer)
        {
            finalAnswerText = answer;
            copyButton.IsVisible = !string.IsNullOrWhiteSpace(answer);
            Answer.Children.Clear();
            Answer.Children.Add(RenderAnswer(answer));
        }

        public void Accept(AgentActivity update)
        {
            switch (update.Kind)
            {
                case AgentActivityKind.ProviderChanged:
                    text.Clear();
                    thinkingBuffer.Clear();
                    thinkingCard.IsVisible = activity.IsVisible = false;
                    steps.Children.Clear();
                    toolStates.Clear();
                    finished.Clear();
                    SetStatus(update.Text ?? "", window.Muted);
                    break;
                case AgentActivityKind.ReplyStarted:
                    text.Clear();
                    SetStatus(Ui.Text("正在生成回复…"), window.Muted);
                    break;
                case AgentActivityKind.ThinkingDelta:
                    thinkingBuffer.Append(update.Text);
                    thinkingCard.IsVisible = true;
                    thinkingTitle.Text = Ui.Format($"思考过程 · {thinkingBuffer.Length} 字");
                    SetStatus(Ui.Text("正在思考…"), window.Muted);
                    break;
                case AgentActivityKind.ReplyDelta:
                    text.Append(update.Text);
                    break;
                case AgentActivityKind.ToolStarted when update.ToolId is { } id && !toolStates.ContainsKey(id):
                    var toolStatus = new TextBlock { Text = Ui.Text("运行中"), Foreground = window.Accent, FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    string toolLabel = ToolLabel(update.Tool, update.Page);
                    var detailText = new TextBlock
                    {
                        Text = update.Detail ?? "",
                        Foreground = window.Muted,
                        FontSize = 11,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        IsVisible = !string.IsNullOrWhiteSpace(update.Detail)
                    };
                    var leftStack = new StackPanel
                    {
                        Spacing = 1,
                        Children =
                        {
                            new TextBlock { Text = "▸ " + toolLabel, TextWrapping = TextWrapping.Wrap, FontSize = 12, FontWeight = FontWeight.Medium },
                            detailText
                        }
                    };
                    var row = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        ColumnSpacing = 8,
                        Margin = new Thickness(0, 2),
                        Children = { leftStack, toolStatus }
                    };
                    Grid.SetColumn(toolStatus, 1);
                    toolStates.Add(id, (toolStatus, detailText, Stopwatch.StartNew()));
                    steps.Children.Add(row);
                    activity.IsVisible = true;
                    SetStatus(toolLabel, window.Accent);
                    UpdateActivityHeader();
                    break;
                case AgentActivityKind.ToolFinished when update.ToolId is { } id &&
                    toolStates.TryGetValue(id, out var target) && finished.Add(id):
                    target.Clock.Stop();
                    string ms = target.Clock.ElapsedMilliseconds < 1000
                        ? $"{target.Clock.ElapsedMilliseconds}ms"
                        : $"{target.Clock.Elapsed.TotalSeconds:F1}s";
                    target.State.Text = update.Failed ? Ui.Format($"失败 · {ms}") : $"{Ui.Text("已完成")} · {ms}";
                    target.State.Foreground = update.Failed ? window.Error : window.Success;
                    if (!string.IsNullOrWhiteSpace(update.Detail))
                    {
                        target.Detail.Text = string.IsNullOrWhiteSpace(target.Detail.Text)
                            ? update.Detail
                            : $"{target.Detail.Text}  →  {update.Detail}";
                        target.Detail.IsVisible = true;
                        if (update.Failed)
                            target.Detail.Foreground = window.Error;
                    }
                    UpdateActivityHeader();
                    break;
            }
        }

        public void FlushText()
        {
            if (thinkingBuffer.Length > 0)
                thinkingText.Text = thinkingBuffer.ToString();
            live.IsVisible = text.Length > 0;
            live.Text = text.ToString();
        }

        public void Finish(TimeSpan elapsed, bool interrupted = false)
        {
            foreach (var (id, item) in toolStates)
            {
                if (!finished.Contains(id))
                {
                    item.Clock.Stop();
                    item.State.Text = interrupted ? Ui.Text("已中断") : Ui.Text("已结束");
                    item.State.Foreground = window.Muted;
                }
            }
            if (activity.IsVisible)
            {
                int failedCount = toolStates.Values.Count(item => item.State.Foreground == window.Error);
                string suffix = failedCount > 0 ? Ui.Format($" · {failedCount} 项失败") : "";
                SetActivityTitle(Ui.Format($"已执行 {toolStates.Count} 项工具{suffix} · {Math.Max(1, (int)elapsed.TotalSeconds)}s"));
            }
        }

        private void UpdateActivityHeader() => SetActivityTitle(Ui.Format($"工具执行 · {finished.Count}/{toolStates.Count} 步"));

        private void SetActivityTitle(string title)
        {
            activityTitle.Text = title;
            UpdateActivityAutomation();
        }

        private void UpdateActivityAutomation() => AutomationProperties.SetName(activityToggle,
            $"{(activityBody.IsVisible ? Ui.Text("收起") : Ui.Text("展开"))}{activityTitle.Text}");

        private static string ToolLabel(string? tool, int? page) => tool switch
        {
            "get_project_overview" => Ui.Text("查看工程概览"),
            "list_sentences" when page is { } number => Ui.Format($"读取第 {number} 页大纲"),
            "list_sentences" => Ui.Text("读取页面大纲"),
            "get_sentence" => Ui.Text("读取句子详情与上下文"),
            "search_sentences" => Ui.Text("搜索工程"),
            "list_glossary" => Ui.Text("查询项目术语表"),
            "stage_original" => Ui.Text("暂存原文校订"),
            "stage_translation" => Ui.Text("暂存译文"),
            "stage_tag" => Ui.Text("暂存标签"),
            "stage_batch" => Ui.Text("批量暂存修改"),
            "list_staged_edits" => Ui.Text("查看已暂存修改"),
            "unstage_edit" => Ui.Text("撤回暂存修改"),
            _ => Ui.Text("处理工程数据")
        };
    }
}
