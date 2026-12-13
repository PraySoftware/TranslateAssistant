using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly HashSet<Window> assistantWindows = [];
    private Window? assistantHistory;

    private void AssistantHubClicked(object? sender, RoutedEventArgs e) => OpenAssistantHub();

    private void OpenAssistantHub()
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        if (assistantHistory is { } existing)
        {
            existing.Activate();
            return;
        }
        var title = new TextBlock { Text = Ui.Text("对话历史"), FontSize = 20, FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center };
        var chat = new Button { Content = Ui.Text("新 AI 对话"), Classes = { "secondary" } };
        var agent = new Button { Content = "Pi Agent", Classes = { "primary" } };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(chat, 1);
        Grid.SetColumn(agent, 2);
        header.Children.Add(title);
        header.Children.Add(chat);
        header.Children.Add(agent);
        var search = new TextBox { Classes = { "outlineInput" }, PlaceholderText = Ui.Text("搜索对话标题或首条消息") };
        var list = new StackPanel { Spacing = 4 };
        var scroll = new ScrollViewer { Content = list };
        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto,*"), RowSpacing = 10, Margin = new Thickness(17),
            Children = { header, search, scroll } };
        Grid.SetRow(search, 1);
        Grid.SetRow(scroll, 2);
        var window = new Window { Classes = { "material" }, Title = Ui.Text("AI 对话与历史"), Width = 595, Height = 565, MinWidth = 405, MinHeight = 365,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = root };
        assistantHistory = window;
        chat.Click += (_, _) => OpenChat(owner, null);
        agent.Click += (_, _) => OpenPiAgent(owner, null);
        search.TextChanged += (_, _) => Refresh();
        window.Activated += (_, _) => Refresh();
        window.Closed += (_, _) => assistantHistory = null;
        Refresh();
        ShowAssistantWindow(window);

        void Refresh()
        {
            list.Children.Clear();
            string query = search.Text?.Trim() ?? "";
            foreach (AssistantConversation conversation in owner.GetAssistantConversations())
            {
                string heading = conversation.Source.Length == 0 ? conversation.Turns.FirstOrDefault()?.Question ?? "" : conversation.Source;
                string type = conversation.Task switch
                {
                    AssistantTask.OcrReview => Ui.Text("辅助判断"), AssistantTask.Translation => Ui.Text("辅助翻译"),
                    AssistantTask.Polish => Typesetting.WordLanguage.Text("Polish Writing"),
                    AssistantTask.Agent => "Pi Agent", _ => Ui.Text("AI 对话")
                };
                if (!heading.Contains(query, StringComparison.CurrentCultureIgnoreCase) &&
                    !type.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                    continue;
                var row = new Button { Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(9, 8),
                    Content = new StackPanel { Spacing = 3, Children =
                    {
                        new TextBlock { Text = heading, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 13 },
                        new TextBlock { Text = $"{type} · {conversation.UpdatedAt.ToLocalTime():g}", Foreground = MutedText, FontSize = 11 }
                    } } };
                row.Click += (_, _) =>
                {
                    if (conversation.Task == AssistantTask.Agent)
                        OpenPiAgent(owner, conversation);
                    else
                        OpenChat(owner, conversation);
                };
                list.Children.Add(row);
            }
            if (list.Children.Count == 0)
                list.Children.Add(new TextBlock { Text = query.Length == 0 ? Ui.Text("当前工程还没有对话。") : Ui.Text("没有匹配的对话。"),
                    Foreground = MutedText, Margin = new Thickness(8) });
        }
    }

    private void OpenChat(DocumentSession owner, AssistantConversation? conversation)
    {
        if (!ReferenceEquals(session, owner) || busyWithFile || closing)
            return;
        var start = conversation ?? AssistantConversation.Start("", AssistantTask.Chat, "", "", "",
            settings.AssistantTargetLanguage, AssistantDefaults.ChatInstructions, []) with
        {
            Context = ChosenAssistantContext(owner),
            Glossary = owner.GetActiveAssistantGlossary(settings.AssistantTargetLanguage),
            UseGlossary = settings.UseGlossaryInTranslation
        };
        ShowAssistantWindow(new AssistantWindow(owner, start, ActiveProviders, null,
            (chat, token) => CaptureAssistantImages(owner.Document, chat.ImageLocations, token),
            settings.ThinkingEffortFor(start.Task), canApply: false));
    }

    private AssistantContextLine[] ChosenAssistantContext(DocumentSession owner) =>
        assistantContextIds.Count == 0 ? [] : CurrentOutline()?.Entries
            .Where(candidate => assistantContextIds.Contains(candidate.Id))
            .Select(candidate => new AssistantContextLine(candidate.Page,
                (owner.GetSentenceEdit(candidate)?.OriginalText ?? candidate.Text).Trim()))
            .Where(line => line.Text.Length > 0).ToArray() ?? [];

    private void ShowAssistantWindow(Window window)
    {
        window.ShowInTaskbar = true;
        assistantWindows.Add(window);
        ConnectProjectUndo(window);
        window.Closed += (_, _) => assistantWindows.Remove(window);
        window.Show(this);
    }

    private void CloseAssistantWindows()
    {
        qaWindow?.Close();
        FindReplaceBar.IsVisible = false;
        searchHits = [];
        searchIndex = -1;
        searchOwner = null;
        foreach (Window window in assistantWindows.ToArray())
            window.Close();
    }
}
