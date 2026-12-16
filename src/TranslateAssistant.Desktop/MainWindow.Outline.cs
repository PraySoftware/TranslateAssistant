using TranslateAssistant.Core.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private static IBrush OutlineDifference => App.Brush("ReaderError");
    private static IBrush CharacterDifferenceBackground => App.Brush("ReaderErrorFill");

    private SentenceOutline? sentenceOutline;
    private SentenceOutline? unfilteredSentenceOutline;
    private readonly Dictionary<string, OcrComparison> comparedSentences = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Id, PageQuad Anchor), SentenceDraft> sentenceDrafts = [];
    private bool outlineDirty = true;
    private bool updatingProgress;
    private bool progressPending;
    private string? selectedSentenceId;
    private bool sentenceExpanded;
    private TextBox? sentenceInput;
    private TextBox? translationInput;
    private Button? sentenceConfirmButton;
    private Button? translationConfirmButton;
    private Func<Task>? confirmAndNext;
    private Button? assistantReviewButton;
    private Button? assistantTranslationButton;
    private bool refreshOutlineAfterEdit;
    private (int Page, Guid Selection)? backgroundBoxedOutline;

    private bool IsEditingSentence => sentenceInput?.IsKeyboardFocusWithin == true || translationInput?.IsKeyboardFocusWithin == true;

    private SentenceOutline? CurrentOutline()
    {
        if (!outlineDirty)
            return sentenceOutline;
        sentenceOutline = session?.CreateSentenceOutline();
        unfilteredSentenceOutline = null;
        comparedSentences.Clear();
        outlineDirty = false;
        RefreshTranslationProgress();
        return sentenceOutline;
    }

    private async void RefreshTranslationProgress()
    {
        // OCR 或连续确认可能在全书统计期间再次改动大纲。只排队一次，并丢弃过期结果。
        progressPending = true;
        if (updatingProgress)
            return;
        updatingProgress = true;
        try
        {
            while (progressPending && session is { } owner && !closing)
            {
                progressPending = false;
                try
                {
                    var (translated, total) = await Task.Run(owner.GetTranslationProgress, owner.Lifetime);
                    if (progressPending || session != owner || closing)
                        continue;
                    TranslationProgressBar.IsVisible = TranslationProgressText.IsVisible = total > 0;
                    TranslationProgressBar.Value = TranslationProgressFormatter.Ratio(translated, total);
                    TranslationProgressText.Text = total == 0 ? null :
                        Ui.Format($"已译 {translated}/{total} · {TranslationProgressFormatter.Percent(translated, total)}%");
                }
                catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
                catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
            }
        }
        finally { updatingProgress = false; }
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

    private void RefreshSentenceOutline(string? reveal = null, bool animateEditor = false)
    {
        refreshOutlineAfterEdit = false;
        sentenceInput = translationInput = tagInput = null;
        sentenceConfirmButton = translationConfirmButton = null;
        confirmAndNext = null;
        assistantReviewButton = assistantTranslationButton = null;
        var index = CurrentOutline();
        RefreshSourceOutline();
        UpdateSentenceLayoutControls();
        RefreshOutlineFilters();
        SentenceOutlineEntry? selected = index?.Entries.FirstOrDefault(entry => entry.Id == selectedSentenceId);
        if (selectedSentenceId is not null && selected is null)
            ClearSentenceSelection();

        int page = CurrentPage;
        RefreshAssistantContextControls(index, page);
        if (selected is not null)
            highlight = selected.Locations.FirstOrDefault(location => location.Page == page)?.Regions ?? [];
        IReadOnlyList<OcrHighlight> red = index?.Entries.Where(entry => entry.Locations.Any(location => location.Page == page))
            .Where(entry => session!.GetSentenceEdit(entry)?.OriginalConfirmed != true)
            .SelectMany(entry => ComparisonFor(entry).DifferenceHighlights(page))
            .Distinct().ToArray() ?? [];
        PageCanvas.ShowDisagreements(red);
        PageQuad[] multiRegions = mergeSentenceIds.Count == 0 || index is null ? [] :
            [.. index.Entries.Where(entry => mergeSentenceIds.Contains(entry.Id))
                .SelectMany(entry => entry.Locations)
                .Where(location => location.Page == page)
                .SelectMany(location => location.Regions)];
        PageCanvas.ShowMultiSelected(multiRegions);
        PageCanvas.ShowOverlays(CurrentAnnotations, highlight);
        RefreshReaderLayers();

        int ownerPage = selected?.Page ?? page;
        bool pageScope = outlineFilter.Scope == OutlineScope.Page;
        IReadOnlyList<SentenceOutlineEntry> entries = pageScope ? index?.GetPage(ownerPage) ?? [] : FilteredOutlineEntries(index);
        OutlineTitle.Text = session is null ? Ui.Text("本页大纲") : pageScope ? Ui.Format($"第 {ownerPage + 1} 页") :
            outlineFilter.Scope == OutlineScope.Deleted ? Ui.Text("已删除条目") : Ui.Text("全书");
        OutlineCount.Text = session is null ? null : Ui.Format($"{entries.Count} 句");
        OutlineReturn.IsVisible = pageScope && ownerPage != page;
        OutlineList.Children.Clear();
        if (entries.Count == 0)
        {
            OutlineList.Children.Add(new TextBlock
            {
                Text = session is null ? Ui.Text("打开 PDF 或工程后可查看句子。") :
                    !pageScope ? (outlineFilter.Scope == OutlineScope.Deleted ? Ui.Text("没有已删除的条目。") : Ui.Text("没有符合筛选的句子。")) :
                    index?.Entries.Any(entry => entry.Locations.Any(location => location.Page == ownerPage)) == true
                        ? Ui.Text("本页的续句列在前页大纲。点击页面文字可查看。") : Ui.Text("识别本页后可查看句子。"),
                TextWrapping = TextWrapping.Wrap, Foreground = MutedText, Margin = new Thickness(8, 11, 8, 0)
            });
            return;
        }

        Control? target = null;
        foreach (SentenceOutlineEntry entry in entries)
        {
            bool active = entry.Id == selectedSentenceId;
            Control row = outlineFilter.Scope == OutlineScope.Deleted ? MakeDeletedOutlineRow(session!, entry) :
                !pageScope && savedOutlineEntries.Contains(entry.Id) ? MakeSavedOutlineRow(session!, entry) :
                MakeOutlineRow(entry, active, animateEditor);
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

    private Control MakeOutlineRow(SentenceOutlineEntry entry, bool active, bool animateEditor)
    {
        bool expanded = active && sentenceExpanded;
        DocumentSession owner = session!;
        SentenceEdit? edit = owner.GetSentenceEdit(entry);
        bool confirmed = edit?.OriginalConfirmed == true;
        OcrComparison? comparison = expanded || (outlineFilter.Scope == OutlineScope.Page && !confirmed)
            ? ComparisonFor(entry) : null;
        bool different = !confirmed && comparison?.Agreement == OcrAgreement.Different;
        string source = edit?.OriginalText ?? entry.Text;
        var summary = new TextBlock
        {
            Classes = { "outlineSummary" },
            TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13, LineHeight = 19
        };
        WriteSummary(summary, source, entry, comparison, confirmed);
        var description = new StackPanel { Spacing = 2, Children = { summary } };
        var metadata = new List<string>();
        if (outlineFilter.Scope != OutlineScope.Page)
            metadata.Add(Ui.Format($"第 {entry.Page + 1} 页"));
        if (confirmed || different)
            metadata.Add(confirmed ? Ui.Text("原文已确认") : Ui.Text("识别有差异"));
        if (entry.Locations.Count > 1)
            metadata.Add(Ui.Text("跨页句子"));
        if (assistantContextIds.Contains(entry.Id))
            metadata.Add(Ui.Text("AI 上下文"));
        if (mergeSentenceIds.Contains(entry.Id))
            metadata.Add(Ui.Text("已多选"));
        string? aiDraft = string.IsNullOrWhiteSpace(edit?.Translation) && !string.IsNullOrWhiteSpace(edit?.TranslationDraft)
            ? edit.TranslationDraft : null;
        if (metadata.Count != 0 || aiDraft is not null)
        {
            var details = new DockPanel();
            if (aiDraft is not null)
                details.Children.Add(new Border
                {
                    Background = App.Brush("MdTonalContainer"), CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(6, 2), Margin = new Thickness(0, 0, 6, 0),
                    Child = new TextBlock { Text = Ui.Text("AI 草稿"), FontSize = 11, Foreground = App.Brush("MdOnTonalContainer") }
                });
            details.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", metadata), Classes = { "outlineMeta" },
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
            });
            description.Children.Add(details);
        }
        if (!expanded && edit?.Tags is { Count: > 0 } tags)
            description.Children.Add(ShowOutlineTags(tags));
        var locate = new Button
        {
            Content = description, Classes = { "quiet", "outlineLocate" }, Padding = new Thickness(9, 9, 3, 9),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        locate.Click += async (_, _) =>
        {
            if (selectingSentenceMerge || HasCommandModifier(heldModifiers))
                ToggleMergeSentence(entry, seedWithActive: true);
            else if (selectingAssistantContext)
                ToggleAssistantContext(entry);
            else
            {
                ResetMergeSelection();
                await NavigateSentence(entry, entry.Page, expand: true);
            }
        };
        AutomationProperties.SetName(locate, string.IsNullOrEmpty(source) ? Ui.Text("原文已清空") : source);
        string toggleLabel = expanded ? Ui.Text("收起句子") : Ui.Text("展开句子");
        var toggle = new Button
        {
            Classes = { "quiet", "outlineToggle" }, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(1, 4, 3, 0),
            Content = new PathIcon { Data = (Geometry)Resources[expanded ? "CollapseIcon" : "ExpandIcon"]!, Width = 13, Height = 13 }
        };
        AutomationProperties.SetName(toggle, toggleLabel);
        ToolTip.SetTip(toggle, toggleLabel);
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

        var contents = new StackPanel { Children = { new Border { Classes = { "outlineHeading" }, Child = heading } } };
        if (expanded)
        {
            var editor = MakeSentenceEditor(owner, entry, comparison!, edit, aiDraft);
            contents.Children.Add(editor);
            if (animateEditor)
                MaterialMotion.SlideReveal(editor, dx: 0, dy: 6, durationMs: 150);
        }
        var row = new Border { Classes = { "outlineRow" }, Child = contents, ContextMenu = CreateSentenceMenu(owner, entry) };
        row.Classes.Set("active", active);
        row.Classes.Set("assistantContext", assistantContextIds.Contains(entry.Id) || mergeSentenceIds.Contains(entry.Id));
        return row;
    }

    private Control MakeSentenceEditor(DocumentSession owner, SentenceOutlineEntry entry, OcrComparison comparison,
        SentenceEdit? edit, string? aiDraft)
    {
        var key = (entry.Id, entry.Locations[0].Regions[0]);
        SentenceDraft? draft = sentenceDrafts.GetValueOrDefault(key);
        string confirmedOriginal = edit?.OriginalText ?? entry.Text;
        string confirmedTranslation = edit?.Translation ?? string.Empty;
        string savedTranslation = aiDraft ?? confirmedTranslation;
        bool originalConfirmed = edit?.OriginalConfirmed == true;
        var original = MakeEditor(draft?.Original ?? confirmedOriginal, Ui.Text("输入校订后的原文"));
        var translation = MakeEditor(draft?.Translation ?? savedTranslation, Ui.Text("输入翻译文本"));
        ResetTextUndo(original);
        ResetTextUndo(translation);
        sentenceInput = original;
        translationInput = translation;
        var confirmOriginal = sentenceConfirmButton = MakeConfirmation(Ui.Text("确认原文"));
        var confirmTranslation = translationConfirmButton = MakeConfirmation(Ui.Text("确认译文"));
        var copy = new Button { Content = Ui.Text("复制"), Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(6, 4) };
        ToolTip.SetTip(copy, Ui.Text("复制原文"));
        copy.Click += async (_, _) => await CopyText(original.Text);
        var editor = new StackPanel { Spacing = 10 };
        if (entry.Locations.Count > 1)
        {
            var locations = new WrapPanel();
            foreach (SentenceLocation location in entry.Locations)
            {
                var link = new Button { Content = Ui.Format($"定位到第 {location.Page + 1} 页"), Classes = { "secondary" }, FontSize = 11,
                    Padding = new Thickness(7, 4), Margin = new Thickness(0, 0, 4, 0) };
                link.Click += async (_, _) => await NavigateSentence(entry, location.Page, expand: true);
                locations.Children.Add(link);
            }
            editor.Children.Add(locations);
        }
        bool compared = comparison.Agreement != OcrAgreement.Unchecked;
        bool showPaddle = settings.KoreanOcr || compared || !string.IsNullOrWhiteSpace(comparison.PaddleText);
        bool showSurya = settings.KoreanOcr || compared || (comparison.ShowUncomparedSurya && !string.IsNullOrWhiteSpace(comparison.SuryaText));
        string missing = compared ? Ui.Text("该条目未匹配到文字") : Ui.Text("尚无比对结果");
        if (showPaddle || showSurya)
        {
            (IReadOnlyList<OcrTextDifference> Paddle, IReadOnlyList<OcrTextDifference> Surya) characters =
                originalConfirmed ? ([], []) : comparison.GetCharacterDifferences();
            var readings = new StackPanel();
            bool paddleSpacing = false;
            bool suryaSpacing = false;
            if (showPaddle)
                readings.Children.Add(EngineReading("PaddleOCR", comparison.PaddleText, characters.Paddle,
                    missing, FillOriginal, out paddleSpacing));
            if (showPaddle && showSurya)
                readings.Children.Add(new Border { Classes = { "outlineReadingRule" } });
            if (showSurya)
                readings.Children.Add(EngineReading("Surya", comparison.SuryaText, characters.Surya,
                    missing, FillOriginal, out suryaSpacing));
            var comparisonPanel = new StackPanel
            {
                Spacing = 4,
                Children =
                {
                    new TextBlock { Text = Ui.Text("点击结果填入原文"), Classes = { "outlineMeta" } },
                    new Border { Classes = { "outlineReadings" }, Child = readings }
                }
            };
            if (paddleSpacing || suryaSpacing)
                comparisonPanel.Children.Add(new TextBlock { Text = Ui.Text("· 表示有差异的空格"), Classes = { "outlineMeta" } });
            editor.Children.Add(comparisonPanel);
        }
        editor.Children.Add(EditorField(Ui.Text("原文"), original,
            MakeAssistantAction(owner, entry, comparison, original, translation, AssistantTask.OcrReview), copy, confirmOriginal));
        var assist = MakeAssistantAction(owner, entry, comparison, original, translation, AssistantTask.Translation);
        if (aiDraft is not null)
        {
            var discard = new Button
            {
                Content = Ui.Text("丢弃草稿"), Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(6, 4)
            };
            discard.Click += (_, _) =>
            {
                if (!ReferenceEquals(session, owner))
                    return;
                owner.SetTranslationDraft(entry, null);
                SetControls();
                RefreshSentenceOutline(entry.Id);
            };
            editor.Children.Add(EditorField(Ui.Text("译文"), translation, discard, assist, confirmTranslation));
        }
        else
            editor.Children.Add(EditorField(Ui.Text("译文"), translation, assist, confirmTranslation));
        editor.Children.Add(MakeOutlineReviewActions(owner, entry, edit));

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
            App.Log.Write("校对", "确认原文", "完成", $"工程 {owner.DiagnosticId} · 第 {entry.Page + 1} 页");
            InvalidatePageNavigator();
            originalConfirmed = true;
            StatusText.Text = Ui.Text("原文已确认");
            UpdateDraft();
            SetControls();
            RefreshSentenceOutline(entry.Id);
        };
        confirmTranslation.Click += async (_, _) => await SaveTranslation(settings.AutoAdvanceAfterConfirmTranslation);
        confirmAndNext = () => SaveTranslation(advance: true);
        UpdateDraft();
        return new Border { Classes = { "outlineEditor" }, Child = editor };

        async Task SaveTranslation(bool advance)
        {
            if (!ReferenceEquals(session, owner))
                return;
            if (confirmTranslation.IsEnabled)
            {
                savedTranslation = confirmedTranslation = translation.Text ?? string.Empty;
                owner.GroupSentenceConfirmations(() =>
                {
                    owner.ConfirmSentenceTranslation(entry, confirmedTranslation);
                    owner.SetTranslationDraft(entry, null);
                });
                ResetTextUndo(translation);
                App.Log.Write("校对", "确认译文", "完成", $"工程 {owner.DiagnosticId} · 第 {entry.Page + 1} 页");
                InvalidatePageNavigator();
                RefreshTranslationProgress();
                StatusText.Text = Ui.Text("译文已确认");
                UpdateDraft();
                SetControls();
            }
            if (advance && !string.IsNullOrWhiteSpace(confirmedTranslation))
            {
                if (owner.FindNextUntranslatedSentence(CurrentPage, entry.Id) is { } next)
                {
                    await NavigateSentence(next, next.Page, expand: true, focusTranslation: true);
                    return;
                }
                StatusText.Text = Ui.Text("本页及后续页面已无待译句子");
            }
            if (aiDraft is not null)
                RefreshSentenceOutline(entry.Id);
        }

        void FillOriginal(string engine, string text)
        {
            if (!ReferenceEquals(session, owner))
                return;
            original.Text = text;
            original.Focus();
            original.CaretIndex = text.Length;
            StatusText.Text = Ui.Format($"已填入 {engine} 结果");
        }

        void UpdateDraft()
        {
            if (!ReferenceEquals(session, owner))
                return;
            string originalText = original.Text ?? string.Empty;
            string translationText = translation.Text ?? string.Empty;
            string? pendingOriginal = originalText == confirmedOriginal ? null : originalText;
            // A saved AI draft needs confirmation, but isn't an unsaved local edit.
            string? pendingTranslation = translationText == savedTranslation ? null : translationText;
            confirmOriginal.IsEnabled = pendingOriginal is not null || !originalConfirmed;
            confirmTranslation.IsEnabled = translationText != confirmedTranslation;
            if (pendingOriginal is null && pendingTranslation is null)
                sentenceDrafts.Remove(key);
            else
                sentenceDrafts[key] = new SentenceDraft(pendingOriginal, pendingTranslation);
            QueueShortcutHints();
        }
    }

    private Button MakeConfirmation(string label)
    {
        var button = new Button { Content = label, Classes = { "primary" }, FontSize = 11, Padding = new Thickness(8, 4) };
        ToolTip.SetTip(button, $"{label} · {ConfirmShortcut(label).Keys}");
        return button;
    }

    private static StackPanel EditorField(string label, TextBox input, params Button[] buttons)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        header.Children.Add(new TextBlock { Text = label, Classes = { "outlineField" }, FontWeight = FontWeight.SemiBold,
            FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        AutomationProperties.SetName(input, label);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, ItemSpacing = 4 };
        foreach (Button button in buttons)
            actions.Children.Add(button);
        Grid.SetColumn(actions, 1);
        header.Children.Add(actions);
        return new StackPanel { Spacing = 4, Children = { header, input } };
    }

    private sealed record SentenceDraft(string? Original, string? Translation);

    private bool HasPendingOriginal(SentenceOutlineEntry entry) =>
        sentenceDrafts.GetValueOrDefault((entry.Id, entry.Locations[0].Regions[0]))?.Original is not null;

    private void RefreshOutlineDuringRecognition()
    {
        if (IsEditingSentence || IsEditingTag)
            refreshOutlineAfterEdit = true;
        else
            RefreshSentenceOutline();
    }

    private void RevealBoxedOutline(int page, Guid selection)
    {
        if (closing || CurrentPage != page)
            return;
        if (IsEditingSentence || IsEditingTag)
        {
            refreshOutlineAfterEdit = true;
            return;
        }
        var entry = CurrentOutline()?.GetPage(page).FirstOrDefault(item => item.SelectionId == selection);
        if (entry is null)
        {
            string detail = Ui.Format($"第 {page + 1} 页 · 已应用识别结果，但大纲没有显示选区 {selection:N}");
            ocrDiagnostics.Write("框选 OCR", detail);
            App.Log.Write("OCR", "定位框选条目", "大纲缺少条目", $"工程 {session?.DiagnosticId} · {detail}", LogLevel.Warning);
            return;
        }

        outlineFilter = PageOutlineFilter;
        selectedSentenceId = entry.Id;
        sentenceExpanded = false;
        RefreshSentenceOutline(entry.Id);
    }

    private void RestoreBackgroundBoxedOutline()
    {
        if (backgroundBoxedOutline is not { } boxed)
            return;
        backgroundBoxedOutline = null;
        RevealBoxedOutline(boxed.Page, boxed.Selection);
    }

    private void RefreshAfterEditorLosesFocus()
    {
        if (!refreshOutlineAfterEdit)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            if (refreshOutlineAfterEdit && !IsEditingSentence && !IsEditingTag)
                RefreshSentenceOutline();
        }, DispatcherPriority.Background);
    }

    private static TextBox MakeEditor(string? text, string watermark) => new()
    {
        Classes = { "outlineInput" },
        Text = text, PlaceholderText = watermark, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        MinHeight = 50, MaxHeight = 140, Padding = new Thickness(8, 6), FontSize = 13,
        VerticalContentAlignment = VerticalAlignment.Top
    };

    private static Button EngineReading(string engine, string reading, IReadOnlyList<OcrTextDifference> differences,
        string missing, Action<string, string> fillOriginal, out bool showsSpacing)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("58,*"), ColumnSpacing = 5 };
        row.Children.Add(new TextBlock { Text = engine, Classes = { "outlineEngine" }, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 1, 0, 0) });
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, LineHeight = 17,
            Classes = { "outlineField" } };
        bool hasReading = !string.IsNullOrWhiteSpace(reading);
        showsSpacing = WriteDifferences(block, hasReading ? reading : missing, hasReading ? differences : [], highlightBackground: true);
        Grid.SetColumn(block, 1);
        row.Children.Add(block);
        var button = new Button
        {
            Content = row, IsEnabled = hasReading, Classes = { "quiet", "outlineReading" },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        string label = Ui.Format($"将 {engine} 结果填入原文");
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, label);
        button.Click += (_, _) => fillOriginal(engine, reading);
        return button;
    }

    private static void WriteSummary(TextBlock block, string text, SentenceOutlineEntry entry, OcrComparison? comparison, bool confirmed)
    {
        IReadOnlyList<OcrTextDifference> differences = [];
        if (comparison is not null && !confirmed && text == entry.Text)
        {
            if (text == comparison.PaddleText)
                differences = comparison.PaddleDifferences;
            else if (text == comparison.SuryaText)
                differences = comparison.SuryaDifferences;
        }
        WriteDifferences(block, text.Length == 0 ? Ui.Text("原文已清空") : text, differences);
    }

    private static bool WriteDifferences(TextBlock block, string text, IReadOnlyList<OcrTextDifference> differences,
        bool highlightBackground = false)
    {
        block.Text = null;
        InlineCollection inlines = block.Inlines!;
        inlines.Clear();
        if (differences.Count == 0)
        {
            block.Text = text;
            return false;
        }

        int start = 0;
        bool showsSpacing = false;
        foreach (OcrTextDifference difference in differences)
        {
            if (difference.Start > start)
                inlines.Add(new Run(text[start..difference.Start]));
            string changed = text.Substring(difference.Start, difference.Length);
            if (highlightBackground && changed.Any(char.IsWhiteSpace))
            {
                showsSpacing = true;
                changed = new string(changed.Select(character => char.IsWhiteSpace(character) ? '·' : character).ToArray());
            }
            inlines.Add(new Run(changed)
            {
                Foreground = OutlineDifference,
                Background = highlightBackground ? CharacterDifferenceBackground : null
            });
            start = difference.Start + difference.Length;
        }
        if (start < text.Length)
            inlines.Add(new Run(text[start..]));
        return showsSpacing;
    }

    private async Task NavigateSentence(SentenceOutlineEntry entry, int page, bool expand, bool focusTranslation = false)
    {
        DocumentSession? owner = session;
        if (CurrentPage != page)
            await GoTo(page);
        if (!ReferenceEquals(session, owner) || CurrentPage != page)
            return;

        SelectSentence(entry, expand);
        if (entry.Locations.FirstOrDefault(location => location.Page == page)?.Regions.FirstOrDefault().Bounds is { } bounds)
            RevealPagePoint(new PagePoint((bounds.X + bounds.Right) / 2, (bounds.Y + bounds.Bottom) / 2));
        if (focusTranslation && translationInput is { } input)
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(translationInput, input))
                    return;
                input.Focus();
                input.CaretIndex = input.Text?.Length ?? 0;
                input.BringIntoView();
            }, DispatcherPriority.Loaded);
    }

    private void SelectSentence(SentenceOutlineEntry entry, bool expand)
    {
        if (!MatchesOutlineFilter(session?.GetSentenceEdit(entry)))
            outlineFilter = PageOutlineFilter;
        bool animateEditor = expand && (!sentenceExpanded || selectedSentenceId != entry.Id);
        selectedSentenceId = entry.Id;
        sentenceExpanded = expand;
        inspectorShown = true;
        InspectorTabs.SelectedIndex = 0;
        SetResult(null);
        SetControls();
        RefreshSentenceOutline(entry.Id, animateEditor);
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
