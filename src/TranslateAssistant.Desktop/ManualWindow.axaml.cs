using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace TranslateAssistant.Desktop;

public sealed record ManualChapter(string Id, string Title, string Summary, string Keywords,
    ManualSection[] Sections, string? Illustration = null, string? Caption = null)
{
    internal string SearchText { get; } = string.Join(' ', new[] { Title, Summary, Keywords }
        .Concat(Sections.SelectMany(section => section.Lines.Prepend(section.Heading))));
}

public sealed record ManualSection(string Heading, string[] Lines);

public sealed partial class ManualWindow : Window
{
    private const string ResourceDirectory = "avares://TranslateAssistant.Desktop/Assets/Manual/";
    private static readonly Lazy<ManualChapter[]> Chapters = new(() =>
    {
        using Stream content = AssetLoader.Open(new Uri(ResourceDirectory + "zh-CN.json"));
        return JsonSerializer.Deserialize<ManualChapter[]>(content, JsonSerializerOptions.Web) ?? [];
    });
    private readonly ManualChapter[] localizedChapters = Chapters.Value.Select(chapter => new ManualChapter(
        chapter.Id, Ui.Text(chapter.Title), Ui.Text(chapter.Summary), Ui.Text(chapter.Keywords),
        chapter.Sections.Select(section => new ManualSection(Ui.Text(section.Heading), section.Lines.Select(Ui.Text).ToArray())).ToArray(),
        chapter.Illustration, chapter.Caption is { } caption ? Ui.Text(caption) : null)).ToArray();
    private Bitmap? figure;

    public ManualWindow() : this("start") { }

    internal ManualWindow(string chapter)
    {
        InitializeComponent();
        SearchBox.TextChanged += (_, _) => FilterChapters();
        FilterChapters(chapter);
    }

    private void FilterChapters(string? initialChapter = null)
    {
        string query = SearchBox.Text?.Trim() ?? "";
        string[] terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var matches = localizedChapters
            .Where(chapter => terms.All(term => chapter.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(chapter => chapter.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        ChapterList.ItemsSource = matches;
        ChapterList.SelectedItem = matches.FirstOrDefault(chapter => chapter.Id == initialChapter) ?? matches.FirstOrDefault();
        if (matches.Length == 0)
            ShowChapter(null);
    }

    private void ChapterChanged(object? sender, SelectionChangedEventArgs e) =>
        ShowChapter(ChapterList.SelectedItem as ManualChapter);

    private void ShowChapter(ManualChapter? chapter)
    {
        ChapterTitle.Text = chapter?.Title ?? Ui.Text("没有找到相关章节");
        Summary.Text = chapter?.Summary ?? Ui.Text("试试搜索「选上下文」「框选 OCR」或「Git」。");
        Sections.ItemsSource = chapter?.Sections;
        ContentScroll.Offset = default;

        Illustration.Source = null;
        figure?.Dispose();
        figure = null;
        IllustrationPanel.IsVisible = chapter?.Illustration is not null;
        if (chapter?.Illustration is { } file)
        {
            using Stream image = AssetLoader.Open(new Uri(ResourceDirectory + file));
            Illustration.Source = figure = new Bitmap(image);
            Caption.Text = chapter.Caption;
            AutomationProperties.SetName(Illustration, chapter.Caption);
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Illustration.Source = null;
        figure?.Dispose();
        base.OnClosed(e);
    }
}
