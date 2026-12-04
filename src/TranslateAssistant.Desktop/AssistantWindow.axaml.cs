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
    private readonly string apiKey = "";
    private readonly Func<AssistantConversation, CancellationToken, Task<AssistantImage[]>> capture = null!;
    private IReadOnlyList<AssistantConversation> history = [];
    private AssistantConversation current = null!;
    private CancellationTokenSource? request;
    private bool selectingHistory;
    private bool closed;

    public AssistantWindow() => InitializeComponent();

    public AssistantWindow(DocumentSession owner, AssistantConversation startingPoint, string apiKey, string? unavailable,
        Func<AssistantConversation, CancellationToken, Task<AssistantImage[]>> capture) : this()
    {
        this.owner = owner;
        this.startingPoint = startingPoint;
        this.apiKey = apiKey;
        this.unavailable = unavailable;
        this.capture = capture;
        current = startingPoint;
        Title = Heading.Text = startingPoint.Task == AssistantTask.OcrReview ? "辅助判断" : "辅助翻译";
        RefreshHistory(preferLatest: true);
        ShowConversation();
    }

    private void RefreshHistory(bool preferLatest = false)
    {
        history = owner.GetAssistantConversations(startingPoint.Task);
        if (preferLatest)
        {
            AssistantConversation? latest = history.FirstOrDefault(chat => chat.SentenceId == startingPoint.SentenceId && chat.Source == startingPoint.Source &&
                chat.Paddle == startingPoint.Paddle && chat.Surya == startingPoint.Surya &&
                chat.TargetLanguage == startingPoint.TargetLanguage && chat.Instructions == startingPoint.Instructions);
            if (latest is not null)
                current = latest;
        }

        selectingHistory = true;
        History.ItemsSource = new[] { "新对话" }.Concat(history.Select(chat =>
            $"{chat.UpdatedAt.ToLocalTime():MM-dd HH:mm} · {Compact(chat.Source)}")).ToArray();
        History.SelectedIndex = history.ToList().FindIndex(item => item.Id == current.Id) + 1;
        selectingHistory = false;

        static string Compact(string text) => text.Length <= 22 ? text : text[..22] + "…";
    }

    private void HistoryChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (selectingHistory || History.SelectedIndex < 0)
            return;
        current = History.SelectedIndex == 0 ? startingPoint with { Id = Guid.NewGuid() } : history[History.SelectedIndex - 1];
        Question.Text = null;
        ShowConversation();
    }

    private void ShowConversation()
    {
        bool review = current.Task == AssistantTask.OcrReview;
        SourceText.Text = review ? $"PaddleOCR：{DisplayReading(current.Paddle)}\nSurya：{DisplayReading(current.Surya)}" :
            $"译为{current.TargetLanguage}\n{current.Source}";
        ChatTurns.Children.Clear();
        foreach (AssistantTurn turn in current.Turns)
        {
            ChatTurns.Children.Add(new Border
            {
                Background = Brush.Parse("#F1ECFA"), CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 8),
                HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 450,
                Child = new SelectableTextBlock { Text = turn.Question, TextWrapping = TextWrapping.Wrap }
            });
            var response = new StackPanel { Spacing = 8 };
            response.Children.Add(new SelectableTextBlock { Text = turn.Reply.Answer, TextWrapping = TextWrapping.Wrap });
            foreach (AssistantOption option in turn.Reply.Options)
                response.Children.Add(MakeOption(option, review ? "填入原文" : "填入译文"));
            ChatTurns.Children.Add(response);
        }
        Status.Text = GetAvailability() ?? (current.Turns.Count == 0
            ? review ? "发送时会将对应的选区图片及两份 OCR 结果发给 DeepSeek。" : "发送时会将选定的原文发给 DeepSeek。"
            : "对话记录随工程保存。");
        SetControls();
        Dispatcher.UIThread.Post(() => ChatScroll.ScrollToEnd(), DispatcherPriority.Loaded);

        static string DisplayReading(string text) => string.IsNullOrWhiteSpace(text) ? "未识别到文字" : text;
    }

    private Border MakeOption(AssistantOption option, string label)
    {
        var apply = new Button
        {
            Content = label, Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Right,
            IsVisible = current.SentenceId == startingPoint.SentenceId
        };
        apply.Click += (_, _) => Close(option.Text);
        return new Border
        {
            BorderBrush = Brush.Parse("#E7E2EE"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9), Padding = new Thickness(10),
            Child = new StackPanel
            {
                Spacing = 7,
                Children =
                {
                    new SelectableTextBlock { Text = option.Text, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold },
                    new SelectableTextBlock { Text = option.Explanation, TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#63596D") },
                    apply
                }
            }
        };
    }

    private string? GetAvailability() => string.IsNullOrWhiteSpace(apiKey)
        ? "请在设置 → DeepSeek 辅助中填写 API 密钥。" : current.Turns.Count == 0 ? unavailable : null;

    private void SetControls()
    {
        bool busy = request is not null;
        History.IsEnabled = Question.IsEnabled = !busy;
        Send.IsEnabled = !busy && GetAvailability() is null;
        Send.Content = current.Turns.Count > 0 ? "发送追问" :
            current.Task == AssistantTask.OcrReview ? "开始判断" : "开始翻译";
        CancelRequest.IsVisible = busy;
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
            if (current.Turns.Count > 0)
            {
                Question.Focus();
                return;
            }
            question = current.Task == AssistantTask.OcrReview ? "请判断哪种读法符合图像，并解释。" : "请给出两种译法及各自的解释。";
        }

        AssistantConversation sent = current;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        request = job;
        SetControls();
        Status.Text = "正在等待 DeepSeek 回复…";
        try
        {
            AssistantImage[] images = sent.Task == AssistantTask.OcrReview ? await capture(sent, job.Token) : [];
            AssistantReply reply = await client.ReplyAsync(apiKey, sent, question, images, job.Token);
            if (closed || owner.TryAppendAssistantTurn(sent, new AssistantTurn(question, reply), job.Token) is not { } saved)
                return;
            current = saved;
            Question.Text = null;
            RefreshHistory();
            ShowConversation();
        }
        catch (OperationCanceledException) when (job.IsCancellationRequested)
        {
            if (!closed)
                Status.Text = "请求已停止。";
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or ArgumentException)
        {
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
