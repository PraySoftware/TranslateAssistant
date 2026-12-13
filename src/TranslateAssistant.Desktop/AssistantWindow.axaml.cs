using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class AssistantWindow : Window
{
    private readonly DeepSeekClient client = new();
    private readonly DocumentSession owner = null!;
    private readonly AssistantConversation startingPoint = null!;
    private readonly string? unavailable;
    private readonly Func<AiProvider[]> providers = () => [];
    private readonly AssistantThinkingEffort thinkingEffort;
    private readonly Func<AssistantConversation, CancellationToken, Task<AssistantImage[]>> capture = null!;
    private readonly bool canApply;
    private IReadOnlyList<AssistantConversation> history = [];
    private AssistantConversation current = null!;
    private CancellationTokenSource? request;
    private bool selectingHistory;
    private bool updatingGlossaryUi;
    private bool initialAttempted;
    private bool closed;

    public AssistantWindow() => InitializeComponent();

    public AssistantWindow(DocumentSession owner, AssistantConversation startingPoint, Func<AiProvider[]> providers, string? unavailable,
        Func<AssistantConversation, CancellationToken, Task<AssistantImage[]>> capture, AssistantThinkingEffort thinkingEffort,
        bool canApply = true) : this()
    {
        this.owner = owner;
        this.startingPoint = startingPoint;
        this.providers = providers;
        this.unavailable = unavailable;
        this.capture = capture;
        this.thinkingEffort = thinkingEffort;
        this.canApply = canApply;
        current = startingPoint;
        Title = Heading.Text = startingPoint.Task switch
        {
            AssistantTask.OcrReview => Ui.Text("辅助判断"), AssistantTask.Translation => Ui.Text("辅助翻译"),
            AssistantTask.Polish => Typesetting.WordLanguage.Text("Polish Writing"), _ => Ui.Text("AI 对话")
        };
        RefreshHistory(preferLatest: canApply && startingPoint.Turns.Count == 0);
        string cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
        BlenderShortcutBar.Populate(AssistantShortcutHints,
        [
            new($"{cmd}+Enter", Ui.Text("发送")),
            new("Esc", Ui.Text("关闭"))
        ]);
        ShowConversation();
        Activated += (_, _) => { if (!closed && request == null) SetControls(); };
    }

    internal async Task<string?> ShowFromActionAsync(Window parent)
    {
        Task firstReply = StartIfNewAsync();
        try
        {
            return await ShowDialog<string?>(parent);
        }
        finally
        {
            request?.Cancel();
            await firstReply;
        }
    }

    private void RefreshHistory(bool preferLatest = false)
    {
        history = owner.GetAssistantConversations(startingPoint.Task);
        if (preferLatest)
        {
            AssistantConversation? latest = history.FirstOrDefault(chat => chat.SentenceId == startingPoint.SentenceId && chat.Source == startingPoint.Source &&
                chat.Paddle == startingPoint.Paddle && chat.Surya == startingPoint.Surya &&
                chat.TargetLanguage == startingPoint.TargetLanguage && chat.Instructions == startingPoint.Instructions &&
                chat.Context.SequenceEqual(startingPoint.Context));
            if (latest is not null)
                current = latest;
        }

        selectingHistory = true;
        History.IsVisible = history.Count > 0;
        History.ItemsSource = new[] { Ui.Text("新对话") }.Concat(history.Select(chat =>
            $"{chat.UpdatedAt.ToLocalTime():MM-dd HH:mm} · {Compact(chat.Source.Length > 0 ? chat.Source : chat.Turns.FirstOrDefault()?.Question ?? "")}")).ToArray();
        History.SelectedIndex = history.ToList().FindIndex(item => item.Id == current.Id) + 1;
        selectingHistory = false;

        static string Compact(string text) => text.Length <= 22 ? text : text[..22] + "…";
    }

    private async void HistoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (selectingHistory || History.SelectedIndex < 0)
            return;
        current = History.SelectedIndex == 0 ? startingPoint with { Id = Guid.NewGuid() } : history[History.SelectedIndex - 1];
        initialAttempted = false;
        Question.Text = null;
        ShowConversation();
        await StartIfNewAsync();
    }

    private Task StartIfNewAsync() => current.Task != AssistantTask.Chat && current.Turns.Count == 0 ? SendAsync() : Task.CompletedTask;

    private void ShowConversation()
    {
        bool review = current.Task == AssistantTask.OcrReview;
        SourceLabel.Text = current.Task == AssistantTask.Polish ? Ui.Text("原文") : review ? Ui.Text("OCR 比对") : current.Task == AssistantTask.Chat ? Ui.Text("AI 对话") : Ui.Format($"原文 · 译为{current.TargetLanguage}");
        SourceText.Text = review ? $"PaddleOCR：{DisplayReading(current.Paddle)}\nSurya：{DisplayReading(current.Surya)}" :
            current.Source;
        RefreshGlossaryControls();
        ContextDetails.IsVisible = current.Context.Count > 0;
        ContextDetails.Header = Ui.Format($"参考上下文 · {current.Context.Count} 句");
        ContextText.Text = string.Join("\n", current.Context.Select(line => Ui.Format($"第 {line.Page + 1} 页 · {line.Text}")));
        ChatTurns.Children.Clear();
        foreach (AssistantTurn turn in current.Turns)
        {
            ChatTurns.Children.Add(new Border
            {
                Classes = { "assistantQuestion" },
                HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 450,
                Child = new SelectableTextBlock { Text = turn.Question, TextWrapping = TextWrapping.Wrap }
            });
            var response = new StackPanel { Spacing = 8 };
            if (turn.ProviderLabel is { } label)
                response.Children.Add(new TextBlock { Text = label, Foreground = App.Brush("ReaderMuted"), FontSize = 12, TextWrapping = TextWrapping.Wrap });
            response.Children.Add(new SelectableTextBlock { Text = turn.Reply.Answer, TextWrapping = TextWrapping.Wrap });
            foreach (AssistantOption option in turn.Reply.Options)
                response.Children.Add(MakeOption(option, startingPoint.SentenceId.StartsWith("word:", StringComparison.Ordinal)
                    ? Typesetting.WordLanguage.Text("Replace Selection") : review ? Ui.Text("填入原文") : Ui.Text("填入译文")));
            ChatTurns.Children.Add(response);
        }
        Status.Text = GetAvailability() ?? (current.Turns.Count == 0
            ? current.Task == AssistantTask.Chat ? Ui.Text("AI 对话仅保留在当前会话中，不随工程文件保存。") :
                review ? Ui.Text("发送时会将对应的选区图片及两份 OCR 结果发给 AI 服务。") : Ui.Text("发送时会将选定的原文发给 AI 服务。")
            : Ui.Text("AI 对话仅保留在当前会话中，不随工程文件保存。"));
        SetControls();
        Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Loaded);

        static string DisplayReading(string text) => string.IsNullOrWhiteSpace(text) ? Ui.Text("未识别到文字") : text;
    }

    private Border MakeOption(AssistantOption option, string label)
    {
        var apply = new Button
        {
            Content = label, Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = canApply && current.SentenceId == startingPoint.SentenceId
        };
        apply.Click += (_, _) => Close(option.Text);
        return new Border
        {
            Classes = { "assistantOption" },
            Child = new StackPanel
            {
                Spacing = 7,
                Children =
                {
                    new SelectableTextBlock { Text = option.Text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                    new SelectableTextBlock { Text = option.Explanation, Classes = { "assistantExplanation" }, TextWrapping = TextWrapping.Wrap },
                    apply
                }
            }
        };
    }

    private string? GetAvailability() => providers().Length == 0
        ? Ui.Text("请先在设置中配置 AI 服务。") : current.Turns.Count == 0 ? unavailable : null;

    private void RefreshGlossaryControls()
    {
        IReadOnlyList<AssistantGlossaryTerm> available = current.Glossary.Count > 0
            ? current.Glossary
            : owner.GetActiveAssistantGlossary(current.TargetLanguage, current.Source);
        updatingGlossaryUi = true;
        GlossaryToggle.IsVisible = current.Task is not (AssistantTask.OcrReview or AssistantTask.Polish);
        GlossaryToggle.IsChecked = current.UseGlossary;
        GlossaryToggle.Content = available.Count > 0 ? Ui.Format($"使用术语表（{available.Count}）") : Ui.Text("使用术语表（暂无已确认术语）");
        GlossaryDetails.IsVisible = GlossaryToggle.IsVisible && current.UseGlossary && available.Count > 0;
        GlossaryDetails.Header = Ui.Format($"生效项目术语 · {available.Count} 条");
        GlossaryText.Text = string.Join("\n", available.Select(term =>
            $"{term.Source} → {(string.IsNullOrWhiteSpace(term.Translation) ? Ui.Text("（待定）") : term.Translation)} [{term.Kind}]{(term.Locked ? " · " + Ui.Text("已锁定") : "")}"));
        updatingGlossaryUi = false;
    }

    private void GlossaryToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (updatingGlossaryUi || owner is null)
            return;
        bool use = GlossaryToggle.IsChecked == true;
        IReadOnlyList<AssistantGlossaryTerm> glossary = use
            ? owner.GetActiveAssistantGlossary(current.TargetLanguage, current.Source)
            : [];
        current = current with { UseGlossary = use, Glossary = glossary };
        RefreshGlossaryControls();
        Status.Text = use
            ? (glossary.Count > 0 ? Ui.Format($"已启用项目术语表（{glossary.Count} 条已确认术语）。") : Ui.Text("已启用术语表，但当前目标语言暂无可用术语。"))
            : Ui.Text("已停用本次对话的术语表注入。");
    }

    private void SetControls()
    {
        bool busy = request is not null;
        bool available = GetAvailability() is null;
        bool hasReplies = current.Turns.Count > 0;
        History.IsEnabled = Question.IsEnabled = GlossaryToggle.IsEnabled = !busy;
        bool chat = current.Task == AssistantTask.Chat;
        Composer.IsVisible = !busy && available && (chat || hasReplies || initialAttempted);
        Question.IsVisible = chat || hasReplies;
        Send.IsEnabled = !busy && available;
        Send.Content = hasReplies ? Ui.Text("发送追问") : chat ? Ui.Text("发送") : Ui.Text("重试");
        CancelRequest.IsVisible = RequestProgress.IsVisible = busy;
    }

    private async void SendClicked(object? sender, RoutedEventArgs e) => await SendAsync();
    private void CancelRequestClicked(object? sender, RoutedEventArgs e) => request?.Cancel();

    private async Task SendAsync()
    {
        if (closed || request is not null || GetAvailability() is not null)
            return;
        string question = Question.Text?.Trim() ?? "";
        if (question.Length == 0)
        {
            if (current.Task == AssistantTask.Chat || current.Turns.Count > 0)
            {
                Question.Focus();
                return;
            }
            question = current.Task == AssistantTask.Polish ? "请给出两种润色方案并说明修改理由。" :
                current.Task == AssistantTask.OcrReview ? "请判断哪种读法符合图像，并解释。" : "请给出两种译法及各自的解释。";
        }

        AssistantConversation sent = current;
        if (sent.UseGlossary && sent.Task != AssistantTask.OcrReview)
        {
            IReadOnlyList<AssistantGlossaryTerm> liveGlossary = owner.GetActiveAssistantGlossary(
                sent.TargetLanguage, sent.Source);
            sent = sent with { Glossary = liveGlossary };
            current = sent;
        }
        using var trace = App.Log.Begin("AI", sent.Task switch
        {
            AssistantTask.OcrReview => "辅助判断",
            AssistantTask.Translation => "辅助翻译",
            AssistantTask.Polish => "润色文字",
            _ => "AI 对话"
        }, $"工程 {owner.DiagnosticId} · 第 {sent.Turns.Count + 1} 轮 · {thinkingEffort}");
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        request = job;
        initialAttempted = true;
        SetControls();
        Status.Text = sent.Task is AssistantTask.Chat or AssistantTask.Polish || sent.Turns.Count > 0 ? Ui.Text("正在等待回复…") :
            sent.Task == AssistantTask.OcrReview ? Ui.Text("正在核对选区和 OCR 结果…") : Ui.Text("正在生成译文候选…");
        try
        {
            AssistantImage[] images = sent.Task == AssistantTask.OcrReview ? await capture(sent, job.Token) : [];
            var result = await client.ReplyAsync(providers(), sent, question, images, thinkingEffort, job.Token, MainWindow.ReportProviderFailure);
            var reply = result.Value;
            if (closed || owner.TryAppendAssistantTurn(sent, new AssistantTurn(question, reply) { ProviderLabel = result.Provider.ToString() }, job.Token) is not { } saved)
                return;
            current = saved;
            trace.Complete($"{result.Provider} · 选区图片 {images.Length} 张 · 候选 {reply.Options.Count} 条");
            Question.Text = null;
            RefreshHistory();
            ShowConversation();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!closed)
                Status.Text = Ui.Text("请求已停止。");
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
            trace.Fail(error);
            if (!closed)
                Status.Text = error.Message;
        }
        finally
        {
            request = null;
            if (!closed)
                SetControls();
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Enter && e.KeyModifiers == (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control))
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
}
