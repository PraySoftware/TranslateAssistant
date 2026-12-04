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
using Avalonia.VisualTree;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class PiAgentWindow : Window
{
    private static readonly bool Mac = OperatingSystem.IsMacOS();
    private readonly PiProjectAgent agent = new();
    private readonly DocumentSession owner = null!;
    private readonly Func<string> apiKey = null!;
    private readonly Func<Task> configure = null!;
    private readonly Action openHistory = null!;
    private readonly Action conversationChanged = null!;
    private readonly Action<AgentProjectSnapshot, IReadOnlyList<AgentProjectEdit>> apply = null!;
    private readonly ConcurrentQueue<(CancellationTokenSource Job, AgentActivity Activity)> incoming = new();
    private readonly List<ProposalChoice> choices = [];
    private AssistantConversation conversation = null!;
    private CancellationTokenSource? request;
    private AgentProjectSnapshot? baseline;
    private TurnCard? currentTurn;
    private bool closed;
    private bool scrollQueued;
    private int drainPosted;

    public PiAgentWindow() => InitializeComponent();

    internal PiAgentWindow(DocumentSession owner, AssistantConversation conversation, Func<string> apiKey,
        Func<Task> configure, Action openHistory, Action conversationChanged,
        Action<AgentProjectSnapshot, IReadOnlyList<AgentProjectEdit>> apply) : this()
    {
        this.owner = owner;
        this.conversation = conversation;
        this.apiKey = apiKey;
        this.configure = configure;
        this.openHistory = openHistory;
        this.conversationChanged = conversationChanged;
        this.apply = apply;
        Title = $"Pi Agent · {owner.State.OriginalName}";
        foreach (AssistantTurn saved in conversation.Turns)
        {
            var turn = AddTurn(saved.Question, saved.Attachments);
            turn.Answer.Children.Add(RenderAnswer(saved.Reply.Answer));
        }
        InitializeRunControls();
        Draft.TextChanged += (_, _) => UpdateComposer();
        AddHandler(KeyDownEvent, SendShortcut, RoutingStrategies.Tunnel);
        Activated += (_, _) => UpdateComposer();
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

    private async void ConfigureClicked(object? sender, RoutedEventArgs e)
    {
        await configure();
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
        request?.Cancel();
        base.OnClosed(e);
    }

    private void UpdateComposer()
    {
        if (closed)
            return;
        bool busy = request is not null;
        bool missingKey = string.IsNullOrWhiteSpace(apiKey());
        string scope = $"第 {owner.State.CurrentPage + 1} 页 / 共 {owner.Document.PageCount} 页";
        ProjectContext.Text = $"{owner.State.OriginalName}  ·  {scope}";
        RunControls.IsEnabled = !busy && !addingAttachments;
        ScopePicker.IsEnabled = AccessPicker.SelectedIndex != (int)AgentAccess.Conversation;
        bool imageConflict = ModelPicker.SelectedIndex == 1 && attachments.Any(item => item.Data is not null);
        AttachmentMessage.Text = imageConflict ? "V4 Pro 仅支持文本。切换 Flash 或移除图像附件。" : attachmentNotice;
        AttachmentMessage.IsVisible = !string.IsNullOrEmpty(AttachmentMessage.Text);
        AttachmentChips.IsEnabled = !busy && !addingAttachments;
        SendHint.Text = Mac ? "⌘+Enter 发送" : "Ctrl+Enter 发送";
        SendHint.IsVisible = !busy;
        Welcome.IsVisible = ConversationTurns.Children.Count == 0;
        ConversationTurns.IsVisible = !Welcome.IsVisible;
        Draft.IsEnabled = !busy;
        SendButton.IsVisible = !busy;
        SendButton.IsEnabled = !busy && !addingAttachments && !imageConflict && !missingKey && choices.Count == 0 && !string.IsNullOrWhiteSpace(Draft.Text);
        StopButton.IsVisible = busy;
        StopButton.IsEnabled = request?.IsCancellationRequested == false;
        StopButton.Content = StopButton.IsEnabled ? "停止" : "正在停止…";
        ComposerNotice.IsVisible = !busy && (missingKey || choices.Count > 0);
        ConfigureButton.IsVisible = missingKey && choices.Count == 0;
        ComposerMessage.Text = choices.Count > 0 ? "本轮有待确认的修改，处理后可继续对话。" :
            "填写 DeepSeek API 密钥后即可发送任务。";
    }

    private async Task SendAsync()
    {
        if (closed || !SendButton.IsEnabled || request is not null || choices.Count > 0 || Draft.Text?.Trim() is not { Length: > 0 } prompt ||
            apiKey() is not { } key || string.IsNullOrWhiteSpace(key))
            return;

        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        request = job;
        AgentRunOptions options = ReadRunOptions();
        AgentAttachment[] inputs = [.. attachments];
        string[] filenames = inputs.Select(item => item.Name).ToArray();
        var turn = currentTurn = AddTurn(prompt, filenames);
        var clock = Stopwatch.StartNew();
        Draft.Text = "";
        UpdateComposer();
        turn.SetStatus("读取工程大纲…", Muted);
        QueueScroll();
        try
        {
            var snapshot = await Task.Run(() => owner.CreateAgentSnapshot(job.Token,
                readProject: options.Access != AgentAccess.Conversation, currentPageOnly: options.Scope == AgentScope.CurrentPage), job.Token);
            job.Token.ThrowIfCancellationRequested();
            if (closed)
                return;
            turn.SetStatus($"第 {snapshot.CurrentPage} 页 · 等待回复", Muted);
            var reply = await agent.AskAsync(snapshot, conversation, prompt, key, options, inputs, activity => Enqueue(job, activity), job.Token);
            DrainActivities();
            if (closed)
                return;
            job.Token.ThrowIfCancellationRequested();
            var savedTurn = new AssistantTurn(prompt, new(reply.Answer, []))
            {
                Attachments = filenames.Length > 0 ? filenames : null,
                Access = options.Access,
                AgentScopePage = options.Access != AgentAccess.Conversation && options.Scope == AgentScope.CurrentPage
                    ? snapshot.CurrentPage : null
            };
            AssistantConversation saved = owner.TryAppendAssistantTurn(conversation, savedTurn, job.Token)
                ?? throw new InvalidOperationException("对话已在其他窗口更新。请从历史记录重新打开后继续。");
            conversation = saved;
            attachments.Clear();
            attachmentNotice = null;
            RenderAttachments();
            turn.Finish(clock.Elapsed);
            turn.Answer.Children.Clear();
            turn.Answer.Children.Add(RenderAnswer(reply.Answer));
            if (reply.Edits.Count > 0)
            {
                turn.SetStatus($"待确认 {reply.Edits.Count} 项", Accent);
                ShowReview(snapshot, reply.Edits);
            }
            else
                turn.SetStatus("已完成", Success);
            conversationChanged();
            if (NearBottom)
                QueueScroll();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!closed)
                FinishInterrupted(turn, prompt, "已停止", null, clock.Elapsed);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or JsonException)
        {
            if (!closed)
                FinishInterrupted(turn, prompt, "任务未完成", error.Message, clock.Elapsed);
        }
        finally
        {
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
            turn.Answer.Children.Add(new TextBlock { Text = error, TextWrapping = TextWrapping.Wrap, Foreground = Error });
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

    private bool NearBottom => ConversationScroll.Extent.Height - ConversationScroll.Viewport.Height - ConversationScroll.Offset.Y < 80;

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
        var turn = new TurnCard(this, filenames is { Count: > 0 }
            ? prompt + "\n附件 · " + string.Join("、", filenames) : prompt);
        ConversationTurns.Children.Add(turn.Root);
        return turn;
    }

    private void ShowReview(AgentProjectSnapshot snapshot, IReadOnlyList<AgentProjectEdit> edits)
    {
        baseline = snapshot;
        choices.Clear();
        Proposals.Children.Clear();
        var byId = snapshot.Sentences.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        foreach (AgentProjectEdit edit in edits)
        {
            AgentSentence? entry = byId.GetValueOrDefault(edit.Id);
            (string kind, string? before) = edit.Kind switch
            {
                "original" => ("原文校订", entry?.Original),
                "translation" => ("译文", entry?.Translation),
                _ => ("标签", entry is { Tags.Count: > 0 } ? string.Join("、", entry.Tags) : null)
            };
            var check = new CheckBox { IsChecked = true, Content = entry is null ? kind : $"第 {entry.Page} 页 · {kind}",
                FontWeight = FontWeight.SemiBold, Padding = new Thickness(3, 1), MinHeight = 27 };
            AutomationProperties.SetName(check, entry is null ? kind : $"{check.Content} · {entry.Original}");
            var body = new StackPanel { Spacing = 5, Children = { check } };
            if (entry is not null && edit.Kind != "original")
                body.Children.Add(new TextBlock { Text = entry.Original, TextWrapping = TextWrapping.Wrap, MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Muted });
            if (!string.IsNullOrWhiteSpace(before))
                body.Children.Add(ReviewValue("当前", before, proposed: false));
            body.Children.Add(ReviewValue(edit.Kind == "tag" ? "新增" : "建议", edit.Text, proposed: true));
            choices.Add(new(edit, check));
            check.IsCheckedChanged += (_, _) =>
            {
                ApplyError.IsVisible = false;
                UpdateReviewSelection();
            };
            Proposals.Children.Add(new Border { Classes = { "piProposal" }, Child = body });
        }
        ApplyError.IsVisible = false;
        ReviewPanel.IsVisible = choices.Count > 0;
        ReviewToggle.IsVisible = ReviewPanel.IsVisible;
        ReviewToggleText.Text = $"待确认 {choices.Count}";
        UpdateReviewSelection();
    }

    private Border ReviewValue(string label, string value, bool proposed)
    {
        var labelBlock = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeight.SemiBold,
            Foreground = proposed ? Accent : Muted };
        return new Border
        {
            Background = proposed ? BrushResource("ReaderSelected") : BrushResource("ReaderInset"),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 5),
            Child = new StackPanel { Spacing = 3, Children =
            {
                labelBlock, new SelectableTextBlock { Text = value, FontSize = 13, TextWrapping = TextWrapping.Wrap }
            } }
        };
    }

    private void ToggleReviewClicked(object? sender, RoutedEventArgs e)
    {
        if (choices.Count > 0)
            ReviewPanel.IsVisible = !ReviewPanel.IsVisible;
    }

    private void SelectAllClicked(object? sender, RoutedEventArgs e)
    {
        bool select = choices.Any(choice => choice.Select.IsChecked != true);
        foreach (ProposalChoice choice in choices)
            choice.Select.IsChecked = select;
    }

    private void UpdateReviewSelection()
    {
        int count = choices.Count(choice => choice.Select.IsChecked == true);
        SelectionSummary.Text = $"已选 {count} / {choices.Count} 项";
        SelectAllButton.Content = count == choices.Count ? "取消全选" : "全选";
        ApplyButton.Content = count > 0 ? $"应用所选 {count} 项" : "应用所选";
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
            ClearReview(skipped > 0 ? $"已应用 {selected.Length} 项 · 跳过 {skipped} 项" : $"已应用 {selected.Length} 项", Success);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            ApplyError.Text = error.Message;
            ApplyError.IsVisible = true;
        }
    }

    private void DiscardClicked(object? sender, RoutedEventArgs e) =>
        ClearReview($"已放弃 {choices.Count} 项待确认修改", Muted);

    private void ClearReview(string status, IBrush brush)
    {
        currentTurn?.SetStatus(status, brush);
        choices.Clear();
        baseline = null;
        Proposals.Children.Clear();
        ReviewPanel.IsVisible = ReviewToggle.IsVisible = false;
        UpdateComposer();
        Draft.Focus();
    }

    private IBrush BrushResource(string key) =>
        this.TryFindResource(key, out object? value) && value is IBrush brush ? brush : Brushes.Gray;
    private IBrush Muted => BrushResource("ReaderMuted");
    private IBrush Accent => BrushResource("ReaderAccent");
    private IBrush Success => BrushResource("ReaderSuccess");
    private IBrush Error => BrushResource("ReaderError");

    private sealed record ProposalChoice(AgentProjectEdit Edit, CheckBox Select);

    private static readonly Regex InlineFormat = new(@"\*\*([^*\r\n]+)\*\*|`([^`\r\n]+)`", RegexOptions.CultureInvariant);

    private static Control RenderAnswer(string value)
    {
        var answer = new StackPanel { Spacing = 5 };
        var paragraph = new List<string>();
        foreach (string line in value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Append(""))
        {
            if (line.StartsWith("### ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal) ||
                line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                answer.Children.Add(FormattedLine(line.TrimStart('#').TrimStart(), heading: true));
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                FlushParagraph();
                var detail = FormattedLine(line[2..]);
                var list = new Grid { ColumnDefinitions = new ColumnDefinitions("15,*"),
                    Children = { new TextBlock { Text = "•", VerticalAlignment = VerticalAlignment.Top }, detail } };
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
            var block = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontSize = heading ? 15 : 13,
                FontWeight = heading ? FontWeight.SemiBold : FontWeight.Normal, LineHeight = 21 };
            var inlines = new InlineCollection();
            int previous = 0;
            foreach (Match match in InlineFormat.Matches(text))
            {
                if (match.Index > previous)
                    inlines.Add(new Run(text[previous..match.Index]));
                if (match.Groups[1].Success)
                    inlines.Add(new Run(match.Groups[1].Value) { FontWeight = FontWeight.SemiBold });
                else
                    inlines.Add(new Run(match.Groups[2].Value) { FontFamily = new FontFamily("monospace") });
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
        private readonly StackPanel steps = new() { Spacing = 3 };
        private readonly Border activity;
        private readonly Button activityToggle;
        private readonly TextBlock activityTitle = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock activityArrow = new() { Text = "⌃", FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        private readonly ScrollViewer activityBody;
        private readonly Dictionary<string, TextBlock> toolStates = new(StringComparer.Ordinal);
        private readonly HashSet<string> finished = new(StringComparer.Ordinal);
        private readonly StringBuilder text = new();
        private readonly SelectableTextBlock live = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 21, IsVisible = false };

        public TurnCard(PiAgentWindow window, string prompt)
        {
            this.window = window;
            var bubble = new Border
            {
                Background = window.BrushResource("ReaderSelected"), CornerRadius = new CornerRadius(11),
                Padding = new Thickness(12, 9), HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 480,
                Child = new SelectableTextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap, LineHeight = 20 }
            };
            var assistant = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9, Children =
            {
                new TextBlock { Text = "Pi Agent", FontSize = 13, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                status
            } };
            var toggleContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
                Children = { activityTitle, activityArrow } };
            Grid.SetColumn(activityArrow, 1);
            activityToggle = new Button
            {
                Content = toggleContent, Classes = { "quiet" }, Padding = new Thickness(10, 7),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            activityBody = new ScrollViewer
            {
                MaxHeight = 142, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Padding = new Thickness(10, 0, 10, 7), Content = steps
            };
            activity = new Border
            {
                IsVisible = false, CornerRadius = new CornerRadius(7), ClipToBounds = true,
                BorderThickness = new Thickness(1), BorderBrush = window.BrushResource("ReaderDivider"),
                Background = window.BrushResource("ReaderInset"),
                Child = new StackPanel { Children = { activityToggle, activityBody } }
            };
            activityToggle.Click += (_, _) =>
            {
                activityBody.IsVisible = !activityBody.IsVisible;
                activityArrow.Text = activityBody.IsVisible ? "⌃" : "⌄";
                UpdateActivityAutomation();
            };
            Answer.Children.Add(live);
            var reply = new StackPanel { Spacing = 7, Children = { assistant, activity, Answer } };
            Root = new StackPanel { Spacing = 10, Children = { bubble, reply } };
        }

        public StackPanel Root { get; }
        public StackPanel Answer { get; } = new() { Spacing = 5 };

        public void SetStatus(string value, IBrush brush)
        {
            status.IsVisible = true;
            status.Foreground = brush;
            status.Text = value;
        }

        public void Accept(AgentActivity update)
        {
            switch (update.Kind)
            {
                case AgentActivityKind.ReplyStarted:
                    text.Clear();
                    SetStatus("正在回复…", window.Muted);
                    break;
                case AgentActivityKind.ReplyDelta:
                    text.Append(update.Text);
                    break;
                case AgentActivityKind.ToolStarted when update.ToolId is { } id && !toolStates.ContainsKey(id):
                    var toolStatus = new TextBlock { Text = "进行中", Foreground = window.Accent, FontSize = 11,
                        VerticalAlignment = VerticalAlignment.Center };
                    string tool = ToolLabel(update.Tool, update.Page);
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
                        Margin = new Thickness(0, 1), Children =
                        {
                            new TextBlock { Text = tool, TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                            toolStatus
                        } };
                    Grid.SetColumn(toolStatus, 1);
                    toolStates.Add(id, toolStatus);
                    steps.Children.Add(row);
                    activity.IsVisible = true;
                    SetStatus(tool, window.Accent);
                    UpdateActivityHeader();
                    break;
                case AgentActivityKind.ToolFinished when update.ToolId is { } id &&
                    toolStates.TryGetValue(id, out var target) && finished.Add(id):
                    target.Text = update.Failed ? "出错" : "完成";
                    target.Foreground = update.Failed ? window.Error : window.Success;
                    UpdateActivityHeader();
                    break;
            }
        }

        public void FlushText()
        {
            live.IsVisible = text.Length > 0;
            live.Text = text.ToString();
        }

        public void Finish(TimeSpan elapsed, bool interrupted = false)
        {
            foreach (var (id, item) in toolStates)
            {
                if (!finished.Contains(id))
                {
                    item.Text = interrupted ? "已中断" : "已结束";
                    item.Foreground = window.Muted;
                }
            }
            if (activity.IsVisible)
                SetActivityTitle($"本轮活动 · {toolStates.Count} 步 · {Math.Max(1, (int)elapsed.TotalSeconds)} 秒");
        }

        private void UpdateActivityHeader() => SetActivityTitle($"本轮活动 · {finished.Count}/{toolStates.Count} 步已结束");

        private void SetActivityTitle(string title)
        {
            activityTitle.Text = title;
            UpdateActivityAutomation();
        }

        private void UpdateActivityAutomation() => AutomationProperties.SetName(activityToggle,
            $"{(activityBody.IsVisible ? "收起" : "展开")}{activityTitle.Text}");

        private static string ToolLabel(string? tool, int? page) => tool switch
        {
            "list_sentences" when page is { } number => $"读取第 {number} 页大纲",
            "list_sentences" => "读取页面大纲",
            "search_sentences" => "搜索工程",
            "stage_original" => "起草原文校订",
            "stage_translation" => "起草译文",
            "stage_tag" => "添加建议标签",
            _ => "处理工程数据"
        };
    }
}
