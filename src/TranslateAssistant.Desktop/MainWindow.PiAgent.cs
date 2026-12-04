using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private void OpenPiAgent(DocumentSession owner, AssistantConversation? existing)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        var agent = new PiProjectAgent();
        AssistantConversation conversation = existing ?? AssistantConversation.Start("", AssistantTask.Agent, "", "", "",
            settings.AssistantTargetLanguage, "Pi Agent", []);
        var question = new TextBox { Classes = { "outlineInput" }, Watermark = "例如：找出本页未翻译的句子，给出译文并标记需复查的条目",
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 55, MaxHeight = 150, MaxLength = 8000 };
        var send = new Button { Content = "发送", Classes = { "primary" }, VerticalAlignment = VerticalAlignment.Top };
        var apply = new Button { Content = "应用拟议修改", Classes = { "primary" }, IsVisible = false };
        var stop = new Button { Content = "停止", Classes = { "quiet" }, IsVisible = false };
        var status = new TextBlock { Foreground = MutedText, TextWrapping = TextWrapping.Wrap };
        var turns = new StackPanel { Spacing = 12 };
        var changes = new StackPanel { Spacing = 5 };
        var body = new StackPanel { Spacing = 13, Children = { turns, changes } };
        var scroll = new ScrollViewer { Content = body };
        var composer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(send, 1);
        composer.Children.Add(question);
        composer.Children.Add(send);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { apply, stop } };
        var footer = new StackPanel { Spacing = 7, Children = { status, buttons, composer } };
        var heading = new StackPanel { Spacing = 4, Children =
        {
            new TextBlock { Text = "Pi Agent", FontWeight = FontWeight.SemiBold, FontSize = 21 },
            new TextBlock { Text = "读取当前工程内容，暂存校订、译文和标签供你确认。", Foreground = MutedText, TextWrapping = TextWrapping.Wrap }
        } };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto"), RowSpacing = 12, Margin = new Thickness(18),
            Children = { heading, scroll, footer } };
        Grid.SetRow(scroll, 1);
        Grid.SetRow(footer, 2);
        var window = new Window { Title = "Pi Agent", Width = 700, Height = 660, MinWidth = 450, MinHeight = 420,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = root };
        CancellationTokenSource? request = null;
        bool isClosed = false;
        AgentProjectReply? pending = null;
        AgentProjectSnapshot? basis = null;
        window.Closed += (_, _) => { isClosed = true; request?.Cancel(); };
        stop.Click += (_, _) => request?.Cancel();
        RenderHistory();

        send.Click += async (_, _) =>
        {
            if (!ReferenceEquals(session, owner) || request is not null || question.Text?.Trim() is not { Length: > 0 } prompt)
                return;
            if (pending?.Edits.Count > 0)
            {
                status.Text = "请先应用或清除上一轮的拟议修改。";
                return;
            }
            using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
            request = job;
            send.IsEnabled = question.IsEnabled = false;
            stop.IsVisible = true;
            status.Text = "正在读取工程大纲…";
            try
            {
                basis = await Task.Run(() => owner.CreateAgentSnapshot(job.Token), job.Token);
                status.Text = "Pi Agent 正在处理…";
                var reply = await agent.AskAsync(basis, conversation, prompt, AssistantApiKey, step => Dispatcher.UIThread.Post(() =>
                {
                    if (!isClosed && ReferenceEquals(request, job))
                        status.Text = step switch
                        {
                            "list_sentences" => "正在读取页面大纲…", "search_sentences" => "正在搜索工程…",
                            "stage_original" => "正在暂存原文校订…", "stage_translation" => "正在暂存译文…",
                            "stage_tag" => "正在暂存标签…", _ => "正在处理…"
                        };
                }), job.Token);
                if (isClosed || owner.TryAppendAssistantTurn(conversation, new(prompt, new(reply.Answer, [])), job.Token) is not { } saved)
                    return;
                conversation = saved;
                pending = reply;
                question.Text = "";
                RenderHistory();
                ShowProposals();
                status.Text = reply.Edits.Count > 0 ? $"已暂存 {reply.Edits.Count} 项修改" : "对话记录随工程保存";
                SetControls();
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested)
            {
                if (!isClosed) status.Text = "已停止。";
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or JsonException)
            {
                if (!isClosed) status.Text = error.Message;
            }
            finally
            {
                request = null;
                if (!isClosed)
                {
                    send.IsEnabled = question.IsEnabled = true;
                    stop.IsVisible = false;
                }
            }
        };

        apply.Click += (_, _) =>
        {
            if (busyWithFile || closing || !ReferenceEquals(session, owner) || basis is null || pending is not { Edits.Count: > 0 })
                return;
            if (pending.Edits.Any(edit => HasPendingSentenceDraft(edit.Id)))
            {
                status.Text = "请先确认这些条目中编辑过的原文或译文。";
                return;
            }
            try
            {
                owner.ApplyAgentEdits(basis, pending.Edits);
                PublishSentenceLayoutChange($"已应用 {pending.Edits.Count} 项 AI 修改");
                status.Text = StatusText.Text;
                pending = null;
                ShowProposals();
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException) { status.Text = error.Message; }
        };
        ShowAssistantWindow(window);

        void RenderHistory()
        {
            turns.Children.Clear();
            foreach (AssistantTurn turn in conversation.Turns)
            {
                turns.Children.Add(new Border { Background = AnnotationIconBackground, CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 7), Child = new SelectableTextBlock { Text = turn.Question, TextWrapping = TextWrapping.Wrap } });
                turns.Children.Add(new SelectableTextBlock { Text = turn.Reply.Answer, TextWrapping = TextWrapping.Wrap });
            }
            Dispatcher.UIThread.Post(() => scroll.ScrollToEnd(), DispatcherPriority.Loaded);
        }

        void ShowProposals()
        {
            changes.Children.Clear();
            apply.IsVisible = pending is { Edits.Count: > 0 };
            if (!apply.IsVisible || pending is null || basis is null)
                return;
            var byId = basis.Sentences.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            foreach (AgentProjectEdit edit in pending.Edits)
            {
                AgentSentence? entry = byId.GetValueOrDefault(edit.Id);
                string kind = edit.Kind switch { "original" => "原文", "translation" => "译文", _ => "标签" };
                var item = new StackPanel { Spacing = 3, Children =
                {
                    new TextBlock { Text = $"第 {entry?.Page} 页 · {kind}", FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = entry?.Original, Foreground = MutedText, TextWrapping = TextWrapping.Wrap },
                    new SelectableTextBlock { Text = edit.Text, TextWrapping = TextWrapping.Wrap }
                } };
                changes.Children.Add(new Border { Padding = new Thickness(8), CornerRadius = new CornerRadius(6),
                    Background = AnnotationBackground, Child = item });
            }
            var discard = new Button { Content = "清除拟议修改", Classes = { "quiet" } };
            discard.Click += (_, _) => { pending = null; ShowProposals(); status.Text = "已清除拟议修改。"; };
            changes.Children.Add(discard);
            Dispatcher.UIThread.Post(() => scroll.ScrollToEnd(), DispatcherPriority.Loaded);
        }
    }
}
