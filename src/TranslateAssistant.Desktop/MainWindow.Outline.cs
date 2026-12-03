using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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

    private SentenceOutline? sentenceOutline;
    private readonly Dictionary<string, OcrComparison> comparedSentences = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, PageQuad Anchor), SentenceDraft> sentenceDrafts = [];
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
            highlight = ComparisonFor(selected).Agreement == OcrAgreement.Different
                ? [] : selected.Locations.FirstOrDefault(location => location.Page == page)?.Regions ?? [];
        IReadOnlyList<PageQuad> red = index?.Entries.Where(entry => entry.Locations.Any(location => location.Page == page))
            .SelectMany(entry => ComparisonFor(entry).DifferenceRegions(page))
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
            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = OutlineText, FontSize = 13
        };
        WriteSummary(summary, source, entry, comparison);
        var description = new StackPanel { Spacing = 3, Children = { summary } };
        if (different || entry.Locations.Count > 1)
        {
            string label = different ? "识别有差异" : "跨页句子";
            if (different && entry.Locations.Count > 1)
                label += " · 跨页";
            description.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = MutedText });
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
            BorderBrush = active ? OutlineActive : OutlineRule,
            Background = active ? OutlineActive : Brushes.White
        };
    }

    private Control MakeSentenceEditor(DocumentSession owner, SentenceOutlineEntry entry, OcrComparison comparison,
        SentenceEdit? edit, TextBlock summary)
    {
        var key = (entry.Id, entry.Locations[0].Regions[0]);
        SentenceDraft? draft = sentenceDrafts.GetValueOrDefault(key);
        string confirmedOriginal = edit?.OriginalText ?? entry.Text;
        string confirmedTranslation = edit?.Translation ?? string.Empty;
        var original = MakeEditor(draft?.Original ?? confirmedOriginal, "输入校订后的原文");
        var translation = MakeEditor(draft?.Translation ?? confirmedTranslation, "输入翻译文本");
        sentenceInput = original;
        translationInput = translation;
        var confirmOriginal = MakeConfirmation("确认原文");
        var confirmTranslation = MakeConfirmation("确认译文");
        var copy = new Button { Content = "复制", Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(5, 4) };
        copy.Click += async (_, _) => await CopyText(original.Text);
        var editor = new StackPanel { Spacing = 6, Margin = new Thickness(9, 0, 9, 10) };
        if (comparison.Agreement == OcrAgreement.Different)
        {
            editor.Children.Add(EngineReading("PaddleOCR", comparison.PaddleText, comparison.PaddleDifferences));
            editor.Children.Add(EngineReading("Surya", comparison.SuryaText, comparison.SuryaDifferences));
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
        editor.Children.Add(EditorHeader("原文", copy, confirmOriginal));
        editor.Children.Add(original);
        editor.Children.Add(EditorHeader("译文", confirmTranslation));
        editor.Children.Add(translation);

        original.TextChanging += (_, _) => UpdateDraft();
        translation.TextChanging += (_, _) => UpdateDraft();
        original.LostFocus += (_, _) => RefreshAfterEditorLosesFocus();
        translation.LostFocus += (_, _) => RefreshAfterEditorLosesFocus();
        confirmOriginal.Click += (_, _) =>
        {
            if (!ReferenceEquals(session, owner))
                return;
            confirmedOriginal = original.Text ?? string.Empty;
            owner.ConfirmSentenceOriginal(entry, confirmedOriginal);
            WriteSummary(summary, confirmedOriginal, entry, comparison);
            StatusText.Text = "原文已确认";
            UpdateDraft();
            SetControls();
        };
        confirmTranslation.Click += (_, _) =>
        {
            if (!ReferenceEquals(session, owner))
                return;
            confirmedTranslation = translation.Text ?? string.Empty;
            owner.ConfirmSentenceTranslation(entry, confirmedTranslation);
            StatusText.Text = "译文已确认";
            UpdateDraft();
            SetControls();
        };
        UpdateDraft();
        return editor;

        void UpdateDraft()
        {
            if (!ReferenceEquals(session, owner))
                return;
            string originalText = original.Text ?? string.Empty;
            string translationText = translation.Text ?? string.Empty;
            string? pendingOriginal = originalText == confirmedOriginal ? null : originalText;
            string? pendingTranslation = translationText == confirmedTranslation ? null : translationText;
            confirmOriginal.IsEnabled = pendingOriginal is not null;
            confirmTranslation.IsEnabled = pendingTranslation is not null;
            if (pendingOriginal is null && pendingTranslation is null)
                sentenceDrafts.Remove(key);
            else
                sentenceDrafts[key] = new SentenceDraft(pendingOriginal, pendingTranslation);
        }
    }

    private static Button MakeConfirmation(string label)
    {
        var button = new Button { Content = label, Classes = { "primary" }, FontSize = 11, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(button, "确认后可随工程保存");
        return button;
    }

    private static Grid EditorHeader(string label, params Button[] buttons)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(new TextBlock { Text = label, Foreground = MutedText, VerticalAlignment = VerticalAlignment.Center });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (Button button in buttons)
            actions.Children.Add(button);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        return header;
    }

    private sealed record SentenceDraft(string? Original, string? Translation);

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

    private static TextBlock EngineReading(string engine, string reading, IReadOnlyList<OcrTextDifference> differences)
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedText };
        WriteDifferences(block, $"{engine}  ", string.IsNullOrWhiteSpace(reading) ? "未识别到文字" : reading, differences);
        return block;
    }

    private static void WriteSummary(TextBlock block, string text, SentenceOutlineEntry entry, OcrComparison comparison)
    {
        IReadOnlyList<OcrTextDifference> differences = [];
        if (text == entry.Text)
        {
            if (text == comparison.PaddleText)
                differences = comparison.PaddleDifferences;
            else if (text == comparison.SuryaText)
                differences = comparison.SuryaDifferences;
        }
        WriteDifferences(block, string.Empty, text.Length == 0 ? "原文已清空" : text, differences);
    }

    private static void WriteDifferences(TextBlock block, string prefix, string text, IReadOnlyList<OcrTextDifference> differences)
    {
        block.Text = null;
        InlineCollection inlines = block.Inlines!;
        inlines.Clear();
        if (differences.Count == 0)
        {
            block.Text = prefix + text;
            return;
        }

        if (prefix.Length > 0)
            inlines.Add(new Run(prefix));
        int start = 0;
        foreach (OcrTextDifference difference in differences)
        {
            if (difference.Start > start)
                inlines.Add(new Run(text[start..difference.Start]));
            inlines.Add(new Run(text.Substring(difference.Start, difference.Length))
            {
                Foreground = OutlineDifference
            });
            start = difference.Start + difference.Length;
        }
        if (start < text.Length)
            inlines.Add(new Run(text[start..]));
    }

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
