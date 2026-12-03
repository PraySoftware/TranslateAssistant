using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private static readonly IBrush OutlineText = new SolidColorBrush(Color.Parse("#332941"));
    private static readonly IBrush OutlineRule = new SolidColorBrush(Color.Parse("#E9E3F0"));
    private static readonly IBrush OutlineActive = new SolidColorBrush(Color.Parse("#F1EAFB"));
    private static readonly IBrush OutlineDifference = new SolidColorBrush(Color.Parse("#A62639"));
    private static readonly IBrush OutlineDifferenceBackground = new SolidColorBrush(Color.Parse("#FFF2F4"));

    private SentenceOutline? sentenceOutline;
    private readonly Dictionary<string, OcrComparison> comparedSentences = new(StringComparer.Ordinal);
    private bool outlineDirty = true;
    private string? selectedSentenceId;
    private bool sentenceExpanded;
    private TextBox? sentenceInput;
    private TextBox? translationInput;
    private bool refreshOutlineAfterEdit;

    private bool IsEditingSentence => sentenceInput?.IsKeyboardFocusWithin == true || translationInput?.IsKeyboardFocusWithin == true;

    private SentenceOutline? CurrentOutline()
    {
        if (!outlineDirty)
            return sentenceOutline;
        sentenceOutline = session is { } owner ? SentenceOutline.Create(owner.State.Ocr) : null;
        comparedSentences.Clear();
        outlineDirty = false;
        return sentenceOutline;
    }

    private OcrComparison ComparisonFor(SentenceOutlineEntry entry)
    {
        if (!comparedSentences.TryGetValue(entry.Id, out OcrComparison? comparison))
        {
            comparison = OcrComparison.Compare(entry, session!.State.Ocr);
            comparedSentences.Add(entry.Id, comparison);
        }
        return comparison;
    }

    private void RefreshSentenceOutline(string? reveal = null)
    {
        refreshOutlineAfterEdit = false;
        sentenceInput = translationInput = null;
        var index = CurrentOutline();
        SentenceOutlineEntry? selected = index?.Entries.FirstOrDefault(entry => entry.Id == selectedSentenceId);
        if (selectedSentenceId is not null && selected is null)
            ClearSentenceSelection();

        int page = CurrentPage;
        if (selected is not null)
            highlight = selected.Locations.FirstOrDefault(location => location.Page == page)?.Regions ?? [];
        IReadOnlyList<PageQuad> red = index?.Entries.Where(entry => entry.Locations.Any(location => location.Page == page) &&
                ComparisonFor(entry).Agreement == OcrAgreement.Different)
            .SelectMany(entry => entry.Locations.Where(location => location.Page == page).SelectMany(location => location.Regions))
            .Distinct().ToArray() ?? [];
        PageCanvas.ShowDisagreements(red);
        PageCanvas.ShowOverlays(CurrentAnnotations, highlight);

        int ownerPage = selected?.Page ?? page;
        IReadOnlyList<SentenceOutlineEntry> entries = index?.GetPage(ownerPage) ?? [];
        OutlineTitle.Text = $"第 {ownerPage + 1} 页 · {entries.Count} 句";
        OutlineReturn.IsVisible = ownerPage != page;
        OutlineList.Children.Clear();
        if (entries.Count == 0)
        {
            OutlineList.Children.Add(new TextBlock
            {
                Text = index?.Entries.Any(entry => entry.Locations.Any(location => location.Page == ownerPage)) == true
                    ? "本页的续句列在前页大纲。点击页面文字可查看。" : "识别后，这里会按阅读顺序列出本页句子。",
                TextWrapping = TextWrapping.Wrap, Foreground = MutedText, Margin = new Thickness(1, 7, 0, 0)
            });
            return;
        }

        Control? target = null;
        foreach (SentenceOutlineEntry entry in entries)
        {
            bool active = entry.Id == selectedSentenceId;
            Control row = MakeOutlineRow(entry, active, active && sentenceExpanded);
            OutlineList.Children.Add(row);
            if (entry.Id == reveal)
                target = row;
        }
        if (target is not null)
        {
            Control control = target;
            Dispatcher.UIThread.Post(() => control.BringIntoView(), DispatcherPriority.Loaded);
        }
    }

    private Control MakeOutlineRow(SentenceOutlineEntry entry, bool active, bool expanded)
    {
        DocumentSession owner = session!;
        OcrComparison comparison = ComparisonFor(entry);
        SentenceEdit? edit = owner.GetSentenceEdit(entry);
        bool different = comparison.Agreement == OcrAgreement.Different;
        string source = edit?.OriginalText ?? entry.Text;
        var summary = new TextBlock
        {
            Text = string.IsNullOrEmpty(source) ? "原句已清空" : source,
            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = different ? OutlineDifference : OutlineText, FontSize = 13
        };
        var description = new StackPanel { Spacing = 3, Children = { summary } };
        if (different || entry.Locations.Count > 1)
        {
            string label = different ? "识别有差异" : "跨页句子";
            if (different && entry.Locations.Count > 1)
                label += " · 跨页";
            description.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = different ? OutlineDifference : MutedText });
        }
        var locate = new Button
        {
            Content = description, Classes = { "quiet" }, Padding = new Thickness(9, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        locate.Click += async (_, _) => await NavigateSentence(entry, entry.Page, expand: true);
        var toggle = new Button
        {
            Classes = { "quiet" }, Content = expanded ? "收起" : "展开", FontSize = 11,
            Padding = new Thickness(6, 5), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 2, 0)
        };
        toggle.Click += async (_, _) =>
        {
            if (expanded && selectedSentenceId == entry.Id)
            {
                sentenceExpanded = false;
                RefreshSentenceOutline();
            }
            else
                await NavigateSentence(entry, entry.Page, expand: true);
        };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(toggle, 1);
        heading.Children.Add(locate);
        heading.Children.Add(toggle);

        var contents = new StackPanel { Children = { heading } };
        if (expanded)
            contents.Children.Add(MakeSentenceEditor(owner, entry, comparison, edit, summary));
        return new Border
        {
            Child = contents, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
            BorderBrush = different ? OutlineDifference : active ? OutlineActive : OutlineRule,
            Background = different ? OutlineDifferenceBackground : active ? OutlineActive : Brushes.White
        };
    }

    private Control MakeSentenceEditor(DocumentSession owner, SentenceOutlineEntry entry, OcrComparison comparison,
        SentenceEdit? edit, TextBlock summary)
    {
        var original = MakeEditor(edit?.OriginalText ?? entry.Text, "输入校订后的原句");
        var translation = MakeEditor(edit?.Translation, "输入翻译文本");
        sentenceInput = original;
        translationInput = translation;
        var copy = new Button { Content = "复制原句", Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(5, 4) };
        copy.Click += async (_, _) => await CopyText(original.Text);
        var originalHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        originalHeader.Children.Add(new TextBlock { Text = "原句", Foreground = MutedText, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(copy, 1);
        originalHeader.Children.Add(copy);
        var editor = new StackPanel { Spacing = 6, Margin = new Thickness(9, 0, 9, 10) };
        if (comparison.Agreement == OcrAgreement.Different)
        {
            editor.Children.Add(EngineReading("PaddleOCR", comparison.PaddleText));
            editor.Children.Add(EngineReading("Surya", comparison.SuryaText));
        }
        if (entry.Locations.Count > 1)
        {
            var locations = new WrapPanel();
            foreach (SentenceLocation location in entry.Locations)
            {
                var link = new Button { Content = $"定位到第 {location.Page + 1} 页", Classes = { "quiet" }, FontSize = 11,
                    Padding = new Thickness(5, 4) };
                link.Click += async (_, _) => await NavigateSentence(entry, location.Page, expand: true);
                locations.Children.Add(link);
            }
            editor.Children.Add(locations);
        }
        editor.Children.Add(originalHeader);
        editor.Children.Add(original);
        editor.Children.Add(new TextBlock { Text = "译文", Foreground = MutedText });
        editor.Children.Add(translation);

        original.TextChanging += (_, _) => PersistEdit();
        translation.TextChanging += (_, _) => PersistEdit();
        original.LostFocus += (_, _) => RefreshAfterEditorLosesFocus();
        translation.LostFocus += (_, _) => RefreshAfterEditorLosesFocus();
        return editor;

        void PersistEdit()
        {
            if (!ReferenceEquals(session, owner))
                return;
            owner.SetSentenceEdit(entry, original.Text ?? string.Empty, translation.Text);
            summary.Text = string.IsNullOrEmpty(original.Text) ? "原句已清空" : original.Text;
            SetControls();
        }
    }

    private void RefreshOutlineDuringRecognition()
    {
        if (IsEditingSentence)
            refreshOutlineAfterEdit = true;
        else
            RefreshSentenceOutline();
    }

    private void RefreshAfterEditorLosesFocus()
    {
        if (!refreshOutlineAfterEdit)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (refreshOutlineAfterEdit && !IsEditingSentence)
                RefreshSentenceOutline();
        }, DispatcherPriority.Background);
    }

    private static TextBox MakeEditor(string? text, string watermark) => new()
    {
        Text = text, Watermark = watermark, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 52, MaxHeight = 140, Padding = new Thickness(7, 5), FontSize = 13,
        VerticalContentAlignment = VerticalAlignment.Top
    };

    private static TextBlock EngineReading(string engine, string reading) => new()
    {
        Text = $"{engine}  {(!string.IsNullOrWhiteSpace(reading) ? reading : "未识别到文字")}",
        TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = OutlineDifference
    };

    private async Task NavigateSentence(SentenceOutlineEntry entry, int page, bool expand)
    {
        DocumentSession? owner = session;
        if (CurrentPage != page)
            await GoTo(page);
        if (!ReferenceEquals(session, owner) || CurrentPage != page)
            return;

        SelectSentence(entry, expand);
        if (entry.Locations.FirstOrDefault(location => location.Page == page)?.Regions.FirstOrDefault().Bounds is { } bounds)
            RevealPagePoint(new PagePoint((bounds.X + bounds.Right) / 2, (bounds.Y + bounds.Bottom) / 2));
    }

    private void SelectSentence(SentenceOutlineEntry entry, bool expand)
    {
        selectedSentenceId = entry.Id;
        sentenceExpanded = expand;
        inspectorShown = true;
        InspectorTabs.SelectedIndex = 0;
        SetResult(null);
        SetControls();
        RefreshSentenceOutline(entry.Id);
    }

    private void ClearSentenceSelection()
    {
        selectedSentenceId = null;
        sentenceExpanded = false;
        highlight = [];
    }

    private void ReturnToOutlineClicked(object? sender, RoutedEventArgs e)
    {
        ClearSelection();
        RefreshSentenceOutline();
        OutlineScroll.Offset = default;
    }
}
