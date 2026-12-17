using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Desktop;

public sealed partial class TerminologyWindow : Window
{
    private static readonly TermKind[] AllKinds = Enum.GetValues<TermKind>();
    private readonly string[] SortLabels = [Ui.Text("默认优先级"), Ui.Text("出现频次 ↓"), Ui.Text("首次页码 ↑"), Ui.Text("源词 A–Z")];

    private readonly DocumentSession owner = null!;
    private static readonly AnalysisLanguage[] Languages = Enum.GetValues<AnalysisLanguage>();
    private readonly Dictionary<string, TextBox> translations = new();
    private string[] customKinds = [];
    private AnalysisLanguage SourceLanguage => Languages[SourcePicker.SelectedIndex];
    private string TargetCode => Languages[TargetPicker.SelectedIndex].Code();
    private CancellationTokenSource? scan;
    private readonly Func<AssistantThinkingEffort> getEffort = null!;
    private readonly Func<AiProvider[]> getProviders = null!;
    private readonly Func<CjkNlpSegmenter> createSegmenter = null!;
    private readonly Action<int, string?>? navigateToLocation;
    private readonly Action? onChanged;

    private string statusFilter = "all";
    private string kindFilter = "all";
    private string? selectedTermId;
    private readonly HashSet<string> checkedTerms = new(StringComparer.Ordinal);
    private string? rangeAnchor;
    private string? editingId;
    private TermConcept[] currentFiltered = [];
    private bool suppressSelectionChanged;
    private bool suppressDetailEvents;
    private bool detailDirty;
    private KeyModifiers heldModifiers = KeyModifiers.None;

    public TerminologyWindow() => InitializeComponent();

    internal TerminologyWindow(
        DocumentSession owner,
        AnalysisLanguage sourceLanguage,
        string targetLanguageCode,
        Func<CjkNlpSegmenter> createSegmenter,
        Func<AiProvider[]> getProviders,
        Func<AssistantThinkingEffort> getEffort,
        Action<int, string?>? navigateToLocation = null,
        Action? onChanged = null) : this()
    {
        this.owner = owner;
        this.createSegmenter = createSegmenter;
        this.getProviders = getProviders;
        this.getEffort = getEffort;
        Closing += (_, _) => CommitPendingEditsIfNeeded();
        Closed += (_, _) => scan?.Cancel();
        this.navigateToLocation = navigateToLocation;
        this.onChanged = onChanged;

        ProjectHeader.Text = Ui.Format($"{owner.State.OriginalName} · 项目术语库（第 {CurrentPage + 1} 页 / 共 {owner.Document.PageCount} 页）");
        string[] languages = Languages.Select(lang => Ui.Text(lang.DisplayName())).ToArray();
        SourcePicker.ItemsSource = TargetPicker.ItemsSource = DetailSourcePicker.ItemsSource = languages;
        SourcePicker.SelectedIndex = Array.IndexOf(Languages, sourceLanguage);
        var target = AnalysisLanguages.FromCode(targetLanguageCode);
        TargetPicker.SelectedIndex = Array.IndexOf(Languages, target == sourceLanguage
            ? DefaultTarget(sourceLanguage) : target);
        foreach (var language in Languages)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*"), ColumnSpacing = 6 };
            row.Children.Add(new TextBlock
            {
                Text = Ui.Text(language.DisplayName()), Classes = { "termMeta" }, VerticalAlignment = VerticalAlignment.Center
            });
            var box = new TextBox { Classes = { "outlineInput" }, Padding = new Thickness(9, 6),
                PlaceholderText = Ui.Text("输入确认译名…") };
            Avalonia.Automation.AutomationProperties.SetName(box, Ui.Text(language.DisplayName()));
            box.TextChanging += DetailFieldChanged;
            box.KeyDown += DetailTranslationKeyDown;
            translations.Add(language.Code(), box);
            Grid.SetColumn(box, 1);
            row.Children.Add(box);
            TranslationRows.Children.Add(row);
        }
        ScanPages.Text = AllPages;

        SortPicker.ItemsSource = SortLabels;
        SortPicker.SelectedIndex = 0;
        CandidateList.ItemTemplate = new FuncDataTemplate<TermConcept>((term, _) => term is null ? null : BuildRow(term));

        AddHandler(KeyDownEvent, HandleWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, HandleWindowKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => RefreshShortcutBar(), handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            heldModifiers = KeyModifiers.None;
            RefreshShortcutBar();
        };

        RefreshList();
        RefreshShortcutBar();
    }

    private int CurrentPage => owner.State.CurrentPage;
    private string AllPages => owner.Document.PageCount == 1 ? "1" : $"1-{owner.Document.PageCount}";
    private bool IsTypingInField =>
        FocusManager?.GetFocusedElement() is TextBox or ComboBox;

    private static AnalysisLanguage DefaultTarget(AnalysisLanguage source) =>
        source == AnalysisLanguage.Chinese ? AnalysisLanguage.English : AnalysisLanguage.Chinese;

    private void QuickGridResized(object? sender, SizeChangedEventArgs e)
    {
        bool narrow = e.NewSize.Width < 380;
        Grid.SetColumnSpan(QuickSourceBox, narrow ? 3 : 2);
        Grid.SetColumnSpan(QuickTranslationBox, narrow ? 2 : 1);
        Grid.SetColumn(QuickKindPicker, narrow ? 0 : 2);
        Grid.SetRow(QuickKindPicker, narrow ? 2 : 0);
        QuickKindPicker.Margin = new Thickness(0, narrow ? 6 : 0, 0, 0);
        Grid.SetRow(QuickAddButton, narrow ? 2 : 1);
        Grid.SetColumn(QuickAddButton, narrow ? 1 : 2);
        Grid.SetColumnSpan(QuickAddButton, narrow ? 2 : 1);
    }

    private void SourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SourcePicker.SelectedIndex < 0)
            return;
        ScanButton.Content = Ui.Format($"扫描术语 · {Ui.Text(SourceLanguage.DisplayName())}");
        if (TargetPicker.SelectedIndex == SourcePicker.SelectedIndex)
            TargetPicker.SelectedIndex = Array.IndexOf(Languages, DefaultTarget(SourceLanguage));
    }

    private void TargetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TargetPicker.SelectedIndex < 0 || SortPicker.SelectedIndex < 0)
            return;
        RefreshList(preserveEdits: true);
    }

    private void DetailSourceChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressDetailEvents)
            return;
        UpdateTranslationRows();
        DetailFieldChanged(sender, e);
    }

    private void UpdateTranslationRows()
    {
        if (DetailSourcePicker.SelectedIndex < 0)
            return;
        string source = Languages[DetailSourcePicker.SelectedIndex].Code();
        foreach (var (code, box) in translations)
            ((Grid)box.Parent!).IsVisible = code != source || !string.IsNullOrWhiteSpace(box.Text);
        DetailKiwiSync.IsVisible = source == "ko";
    }

    private void UpdateKinds(IReadOnlyList<TermConcept> terms)
    {
        string[] names = [.. terms.Select(t => t.CustomKind).OfType<string>()
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)];
        if (QuickKindPicker.ItemsSource is not null && customKinds.SequenceEqual(names))
            return;

        int previous = QuickKindPicker.SelectedIndex;
        string? previousCustom = SelectedCustom(QuickKindPicker, QuickCustomKind);
        customKinds = names;
        string[] labels = [.. AllKinds.Select(k => Ui.Text(TermDisplay.KindLabel(k))), .. names, Ui.Text("自定义…")];
        suppressDetailEvents = true;
        DetailKindPicker.ItemsSource = QuickKindPicker.ItemsSource = labels;
        QuickKindPicker.SelectedIndex = previous < AllKinds.Length ? Math.Max(0, previous) : CustomIndex(previousCustom);
        suppressDetailEvents = false;

        while (KindChipsPanel.Children.Last() is Button { Tag: string tag } && tag.StartsWith("custom:"))
            KindChipsPanel.Children.RemoveAt(KindChipsPanel.Children.Count - 1);
        if (kindFilter.StartsWith("custom:") && !names.Contains(kindFilter[7..]))
            kindFilter = "all";
        KindAllChip.Classes.Set("active", kindFilter == "all");
        foreach (string name in names)
        {
            var chip = new Button { Classes = { "mdChip" }, Tag = "custom:" + name,
                Content = new TextBlock { Text = name, MaxWidth = 162, TextTrimming = TextTrimming.CharacterEllipsis } };
            ToolTip.SetTip(chip, name);
            chip.Classes.Set("active", kindFilter == "custom:" + name);
            chip.Click += KindFilterClicked;
            KindChipsPanel.Children.Add(chip);
        }
    }

    private int CustomIndex(string? name)
    {
        int index = Array.FindIndex(customKinds, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        return AllKinds.Length + (index < 0 ? customKinds.Length : index);
    }

    private string? SelectedCustom(ComboBox picker, TextBox custom)
    {
        int index = picker.SelectedIndex - AllKinds.Length;
        return index < 0 ? null : index < customKinds.Length ? customKinds[index] : custom.Text?.Trim() ?? "";
    }

    private bool ReadKind(ComboBox picker, TextBox custom, out TermKind kind, out string? name)
    {
        name = SelectedCustom(picker, custom);
        kind = name is null ? AllKinds[Math.Max(0, picker.SelectedIndex)] : TermKind.Other;
        if (!string.IsNullOrEmpty(name))
        {
            string entered = name;
            name = customKinds.FirstOrDefault(n => n.Equals(entered, StringComparison.OrdinalIgnoreCase)) ?? entered;
        }
        if (name != "")
            return true;
        StatusBarText.Text = Ui.Text("请输入自定义类型名称。");
        custom.Focus();
        return false;
    }

    private void KindChanged(object? sender, SelectionChangedEventArgs e)
    {
        bool quick = sender == QuickKindPicker;
        var picker = quick ? QuickKindPicker : DetailKindPicker;
        var custom = quick ? QuickCustomKind : DetailCustomKind;
        custom.IsVisible = picker.SelectedIndex == AllKinds.Length + customKinds.Length;
        if (!quick)
            DetailFieldChanged(sender, e);
    }

    private void AllPagesClicked(object? sender, RoutedEventArgs e) => ScanPages.Text = AllPages;
    private void CurrentPageClicked(object? sender, RoutedEventArgs e) => ScanPages.Text = (CurrentPage + 1).ToString();
    private void ScanPagesKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ScanButton.IsEnabled)
        {
            e.Handled = true;
            ScanClicked(sender, e);
        }
    }

    private void StatusFilterClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;
        if (!CommitPendingEditsIfNeeded())
            return;
        statusFilter = tag;
        StatusAllButton.Classes.Set("active", tag == "all");
        StatusCandidateButton.Classes.Set("active", tag == "candidate");
        StatusConfirmedButton.Classes.Set("active", tag == "confirmed");
        StatusNeedsContextButton.Classes.Set("active", tag == "needs_context");
        StatusRejectedButton.Classes.Set("active", tag == "rejected");
        RefreshList();
    }

    private void KindFilterClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
            return;
        if (!CommitPendingEditsIfNeeded())
            return;
        kindFilter = tag;
        foreach (Control child in KindChipsPanel.Children)
        {
            if (child is Button chip)
                chip.Classes.Set("active", chip.Tag as string == tag);
        }
        RefreshList();
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        ClearSearchButton.IsVisible = !string.IsNullOrEmpty(SearchBox.Text);
        RefreshList(preserveEdits: true);
    }

    private void ClearSearchClicked(object? sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void SortChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (owner is not null)
            RefreshList(preserveEdits: true);
    }

    private void QuickAddKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        CreateQuickTerm();
    }

    private void QuickAddClicked(object? sender, RoutedEventArgs e) => CreateQuickTerm();

    internal void PrefillQuickTerm(string surface)
    {
        string trimmed = surface.Trim();
        if (trimmed.Length == 0)
            return;
        QuickSourceBox.Text = trimmed.Length > 120 ? trimmed[..120] : trimmed;
        QuickTranslationBox.Focus();
        QuickTranslationBox.SelectAll();
        StatusBarText.Text = Ui.Format($"已填入源词「{QuickSourceBox.Text}」，输入译名后按 Enter 添加。");
    }

    private void CreateQuickTerm()
    {
        string surface = QuickSourceBox.Text?.Trim() ?? "";
        if (surface.Length == 0)
        {
            QuickSourceBox.Focus();
            StatusBarText.Text = Ui.Text("请先输入要添加的源词或词元。");
            return;
        }
        string translation = QuickTranslationBox.Text?.Trim() ?? "";
        if (!ReadKind(QuickKindPicker, QuickCustomKind, out var kind, out var customKind))
            return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermStatus initialStatus = string.IsNullOrEmpty(translation) ? TermStatus.Candidate : TermStatus.Accepted;
        bool autoKiwi = SourceLanguage == AnalysisLanguage.Korean && initialStatus == TermStatus.Accepted;
        var concept = new TermConcept(
            Id: "term-" + Guid.NewGuid().ToString("N")[..8],
            Kind: kind,
            Status: initialStatus,
            PrimaryForm: new TermForm(SourceLanguage.Code(), surface, surface),
            Labels: string.IsNullOrEmpty(translation) ? [] : [new TermLabel(TargetCode, translation)],
            Occurrences: [],
            Evidence: [new TermEvidence("User", Ui.Text("在术语工作台快速添加"))],
            Reviews: [new TermReview(initialStatus, now, Ui.Text("快速新建"))],
            Rule: new GlossaryRule(SyncToKiwiUserDict: autoKiwi),
            Definition: "",
            CreatedAt: now,
            UpdatedAt: now) { CustomKind = customKind };

        owner.UpsertTerm(concept);
        QuickSourceBox.Text = "";
        QuickTranslationBox.Text = "";
        SearchBox.Text = "";
        statusFilter = "all";
        foreach (var button in new[] { StatusAllButton, StatusCandidateButton, StatusConfirmedButton, StatusNeedsContextButton, StatusRejectedButton })
            button.Classes.Set("active", button == StatusAllButton);
        kindFilter = "all";
        foreach (var button in KindChipsPanel.Children.OfType<Button>())
            button.Classes.Set("active", button == KindAllChip);
        selectedTermId = concept.Id;
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = string.IsNullOrEmpty(translation)
            ? Ui.Format($"已添加待审术语「{surface}」。")
            : Ui.Format($"已确认「{surface} → {translation}」。");
    }

    private void CancelScanClicked(object? sender, RoutedEventArgs e)
    {
        CancelScan.IsEnabled = false;
        ScanStage.Text = Ui.Text("正在取消扫描…");
        scan?.Cancel();
    }

    internal void ShowScanProgress(TermScanProgress value)
    {
        ScanNotice.IsVisible = false;
        ScanStage.Text = value.Stage switch
        {
            TermScanStage.Match => Ui.Text("全文补查"),
            TermScanStage.Analyze => Ui.Text("分析原文"),
            TermScanStage.Reconcile => Ui.Text("归并候选词"),
            TermScanStage.Review => Ui.Text("AI 初审"),
            TermScanStage.Recheck => Ui.Text("AI 争议复核"),
            _ => Ui.Text("整理术语")
        };
        ScanDetail.Text = value.Stage switch
        {
            TermScanStage.Analyze or TermScanStage.Match when value.Total > 0 => Ui.Format($"第 {value.Page} 页 · 已分析 {value.Completed} / {value.Total} 句"),
            TermScanStage.Review or TermScanStage.Recheck =>
                Ui.Format($"第 {value.Batch} / {value.Batches} 批 · 本批 {value.BatchSize} 词 · 已完成 {value.Completed} / {value.Total} 词")
                + (value.CacheHits > 0 ? Ui.Format($" · 缓存命中 {value.CacheHits} 批") : ""),
            _ => ""
        };
        ScanBar.IsIndeterminate = value.Completed == 0;
        ScanBar.Value = value.Total == 0 ? 0 : 100d * value.Completed / value.Total;
        ScanPercent.Text = value.Total == 0 ? "" : $"{(int)ScanBar.Value}%";
    }

    private async void ScanClicked(object? sender, RoutedEventArgs e)
    {
        if (scan != null) return;
        var pages = TerminologyScanner.ParsePages(ScanPages.Text, owner.Document.PageCount);
        StatusBarText.Text = "";
        ScanMessage.IsVisible = true;
        if (pages is null)
        {
            ScanMessage.Text = Ui.Format($"请输入 1 到 {owner.Document.PageCount} 之间的页码，起始页不能大于结束页。");
            ScanMessage.Foreground = App.Brush("ReaderError");
            ScanPages.Focus();
            return;
        }
        var language = SourceLanguage;
        TermReviewService? review = null;
        if (AdvancedReview.IsChecked == true)
        {
            var providers = getProviders();
            if (providers.Length == 0)
            {
                ScanMessage.Text = Ui.Text("请先配置可用的 AI 服务。");
                return;
            }
            string? suggestTarget = SuggestTranslations.IsChecked == true ? TargetCode : null;
            review = new TermReviewService(providers, getEffort(), TermReviewCache.Default(), suggestTarget);
        }
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        scan = operation;
        bool wasScanVisible = ScanPanel.IsVisible;
        ScanPanel.IsVisible = CancelScan.IsEnabled = true;
        if (!wasScanVisible)
            MaterialMotion.SlideReveal(ScanPanel, dx: 0, dy: -8, durationMs: 155);
        ScanMessage.IsVisible = EmptyListHint.IsVisible = ScanNotice.IsVisible = false;
        ScanStage.Text = Ui.Text("读取原文");
        ScanDetail.Text = Ui.Format($"正在扫描 {pages.Count} 页…");
        ScanPercent.Text = "";
        ScanBar.IsIndeterminate = true;
        ScanBar.Value = 0;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        var timer = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        void UpdateTime() => ScanElapsed.Text = Ui.Format($"已用时 {elapsed.Elapsed.ToString(@"hh\:mm\:ss")}");
        timer.Tick += (_, _) => UpdateTime();
        UpdateTime();
        timer.Start();
        ScanButton.IsVisible = false;
        using var trace = App.Log.Begin("术语", "扫描候选", $"工程 {owner.DiagnosticId} · {language.Code()} · {pages.Count} 页");
        ScanButton.IsEnabled = SourcePicker.IsEnabled = ScanRangeControls.IsEnabled = false;
        ScanMessage.Foreground = App.Brush("ReaderMuted");
        ScanMessage.Text = "";
        try
        {
            var existing = owner.GetTerms();
            using var segmenter = createSegmenter();
            segmenter.UserWords = owner.GetKiwiUserWords();
            var progress = new Progress<string>(message =>
            {
                if (scan != operation || operation.IsCancellationRequested) return;
                ScanNotice.Text = message;
                ScanNotice.IsVisible = true;
            });
            var stages = new Progress<TermScanProgress>(value =>
            {
                if (scan == operation && !operation.IsCancellationRequested)
                    ShowScanProgress(value);
            });
            var discovered = await Task.Run(() => TerminologyScanner.ScanSentencesAsync(
                owner.CreateAgentSnapshot(operation.Token).Sentences,
                pages, language, existing, segmenter, operation.Token, progress, review, stages, fullCorpus: true));
            operation.Token.ThrowIfCancellationRequested();
            int added = owner.ApplyTermScan(existing, discovered, reconcileDuplicates: language == AnalysisLanguage.Korean);
            RefreshList(preserveEdits: true);
            ScanMessage.Text = Ui.Format($"已扫描 {pages.Count} 页，新增或更新 {added} 条。");
            if (review?.Failure is { } failure)
                ScanMessage.Text += "\n" + Ui.Text("AI 判断失败，已使用本地结果。") + failure;
            else if (review != null)
            {
                ScanMessage.Text += "\n" + Ui.Format($"复核 {review.Rechecked} 词 · 缓存命中 {review.CacheHits} 批");
                if (review.RecheckFailed)
                    ScanMessage.Text += "\n" + Ui.Text("部分复核失败，未复核的词保留首轮结果。");
            }
            onChanged?.Invoke();
            trace.Complete($"新增或更新 {added} 条 · AI {review != null} · 回退 {review?.Failure != null}");
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ScanMessage.Text = Ui.Text("已取消扫描");
            trace.Complete("已取消扫描");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            ScanMessage.Text = Ui.Text("扫描失败：") + error.Message;
        }
        finally
        {
            scan = null;
            timer.Stop();
            ScanBar.IsIndeterminate = ScanPanel.IsVisible = false;
            ScanMessage.IsVisible = true;
            EmptyListHint.IsVisible = currentFiltered.Length == 0;
            ScanButton.IsVisible = true;
            ScanButton.IsEnabled = SourcePicker.IsEnabled = ScanRangeControls.IsEnabled = true;
        }
    }

    private void BatchConfirmClicked(object? sender, RoutedEventArgs e)
    {
        TermConcept[] ready =
        [
            .. currentFiltered.Where(t => t.Status == TermStatus.Candidate &&
                t.Labels.Any(l => !string.IsNullOrWhiteSpace(l.PreferredLabel)))
        ];
        if (ready.Length == 0)
            return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermConcept[] updated =
        [
            .. ready.Select(t => t with
            {
                Status = TermStatus.Accepted,
                Reviews = [.. t.Reviews, new TermReview(TermStatus.Accepted, now, Ui.Text("批量确认"))],
                UpdatedAt = now
            })
        ];
        owner.UpsertTerms(updated);
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = Ui.Format($"已批量确认 {updated.Length} 条带译名的候选术语。");
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Ui.Text("导入术语库"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Ui.Text("术语库文件")) { Patterns = ["*.json", "*.csv", "*.tsv"] },
                    new FilePickerFileType(Ui.Text("JSON 术语库")) { Patterns = ["*.json"] },
                    new FilePickerFileType(Ui.Text("CSV 表格")) { Patterns = ["*.csv"] },
                    new FilePickerFileType(Ui.Text("TSV 制表符表格")) { Patterns = ["*.tsv"] }
                ]
            });
            if (files.Count == 0)
                return;
            await using Stream stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            byte[] payload = ms.ToArray();
            string ext = Path.GetExtension(files[0].Name).ToLowerInvariant();
            int count = ext switch
            {
                ".csv" => owner.ImportTerminologyDelimited(payload, ',', SourceLanguage.Code(), TargetCode),
                ".tsv" => owner.ImportTerminologyDelimited(payload, '\t', SourceLanguage.Code(), TargetCode),
                _ => owner.ImportTerminologyJson(payload)
            };
            RefreshList();
            onChanged?.Invoke();
            StatusBarText.Text = Ui.Format($"已导入 {count} 条术语记录。");
        }
        catch (Exception error)
        {
            StatusBarText.Text = Ui.Text("导入失败：") + error.Message;
        }
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Ui.Text("导出术语库"),
                SuggestedFileName = Path.GetFileNameWithoutExtension(owner.State.OriginalName) + "-terminology",
                DefaultExtension = "json",
                FileTypeChoices =
                [
                    new FilePickerFileType(Ui.Text("JSON 术语库")) { Patterns = ["*.json"] },
                    new FilePickerFileType(Ui.Text("CSV 表格")) { Patterns = ["*.csv"] },
                    new FilePickerFileType(Ui.Text("TSV 制表符表格")) { Patterns = ["*.tsv"] }
                ],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            string ext = Path.GetExtension(file.Name).ToLowerInvariant();
            byte[] bytes = ext switch
            {
                ".csv" => owner.ExportTerminologyDelimited(','),
                ".tsv" => owner.ExportTerminologyDelimited('\t'),
                _ => owner.ExportTerminologyJson()
            };
            await using Stream stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            StatusBarText.Text = Ui.Format($"已导出术语库到 {file.Name}。");
        }
        catch (Exception error)
        {
            StatusBarText.Text = Ui.Text("导出失败：") + error.Message;
        }
    }

    internal void RefreshAfterProjectUndo(ProjectUndoKind kind)
    {
        if (kind == ProjectUndoKind.Terminology)
        {
            if (!detailDirty)
                RefreshList();
            StatusBarText.Text = Ui.Text("已撤销术语修改");
        }
    }

    private void RefreshList(bool preserveEdits = false, int? fallbackIndex = null, bool scrollToSelected = false)
    {
        IReadOnlyList<TermConcept> visible = owner.GetTerms();
        UpdateKinds(visible);
        int lockedCount = visible.Count(t => t.Status == TermStatus.Locked);
        int acceptedCount = visible.Count(t => t.Status == TermStatus.Accepted);
        int candidateCount = visible.Count(t => t.Status == TermStatus.Candidate);
        int kiwiCount = visible.Count(t => t.IsConfirmed && t.Rule.SyncToKiwiUserDict);

        KpiLocked.Text = Ui.Format($"已锁定 {lockedCount}");
        KpiAccepted.Text = Ui.Format($"已确认 {acceptedCount}");
        KpiCandidate.Text = Ui.Format($"待审 {candidateCount}");
        KpiKiwiPill.IsVisible = kiwiCount > 0;
        KpiKiwi.Text = Ui.Format($"Kiwi 词典 {kiwiCount}");

        CountAll.Text = visible.Count.ToString();
        CountCandidate.Text = candidateCount.ToString();
        CountConfirmed.Text = (lockedCount + acceptedCount).ToString();
        CountNeedsContext.Text = visible.Count(t => t.Status == TermStatus.NeedsContext).ToString();
        CountRejected.Text = visible.Count(t => t.Status == TermStatus.Rejected).ToString();

        string query = SearchBox.Text?.Trim() ?? "";
        IEnumerable<TermConcept> matches = visible.Where(term => MatchesStatus(term) && MatchesKind(term) && MatchesQuery(term, query));
        currentFiltered = SortTerms(matches).ToArray();

        int batchable = currentFiltered.Count(t => t.Status == TermStatus.Candidate &&
            t.Labels.Any(l => !string.IsNullOrWhiteSpace(l.PreferredLabel)));
        checkedTerms.IntersectWith(currentFiltered.Select(t => t.Id));
        SelectAllTerms.IsEnabled = currentFiltered.Length > 0;
        SelectAllTerms.IsChecked = checkedTerms.Count == 0 ? false :
            checkedTerms.Count == currentFiltered.Length ? true : null;
        ToolTip.SetTip(SelectAllTerms, checkedTerms.Count > 0 ? Ui.Text("取消全选") : Ui.Text("全选"));

        bool hasChecked = checkedTerms.Count > 0;
        bool wasBatchBarVisible = BatchActionBar.IsVisible;
        BatchActionBar.IsVisible = hasChecked;
        if (hasChecked && !wasBatchBarVisible)
            MaterialMotion.SlideReveal(BatchActionBar, dx: 0, dy: -6, durationMs: 140);
        BatchSelectionCount.Text = Ui.Format($"已选 {checkedTerms.Count} 项");
        BatchMergeButton.IsVisible = checkedTerms.Count >= 2;
        BatchDeleteButton.IsVisible = hasChecked;
        BatchDeleteButton.Content = Ui.Format($"删除所选 ({checkedTerms.Count})");
        BatchConfirmButton.IsVisible = !hasChecked && batchable > 0;
        BatchConfirmButton.Content = Ui.Format($"批量确认 ({batchable})");

        EmptyListHint.IsVisible = scan == null && currentFiltered.Length == 0;
        if (currentFiltered.Length == 0)
            EmptyListHint.Text = query.Length > 0 ? Ui.Text("没有匹配的术语") : Ui.Text("当前筛选下暂无术语");

        TermConcept? selected = currentFiltered.FirstOrDefault(t => t.Id == selectedTermId);
        if (selected is null && currentFiltered.Length > 0)
        {
            int index = fallbackIndex is { } idx
                ? Math.Clamp(idx, 0, currentFiltered.Length - 1)
                : 0;
            selected = currentFiltered[index];
        }
        selectedTermId = selected?.Id;

        suppressSelectionChanged = true;
        CandidateList.ItemsSource = null;
        CandidateList.ItemsSource = currentFiltered;
        CandidateList.SelectedItem = selected;
        suppressSelectionChanged = false;

        if (scrollToSelected && selected is not null)
            CandidateList.ScrollIntoView(selected);

        if (!preserveEdits || !detailDirty || selected?.Id != editingId)
            RenderDetail(selected);
        RefreshShortcutBar();
    }

    private void CandidateSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (suppressSelectionChanged || e.Source != CandidateList)
            return;
        if (CandidateList.SelectedItem is not TermConcept term)
            return;
        if (selectedTermId == term.Id && checkedTerms.Count == 0)
            return;
        if (selectedTermId != term.Id && !CommitPendingEditsIfNeeded())
        {
            suppressSelectionChanged = true;
            CandidateList.SelectedItem = currentFiltered.FirstOrDefault(t => t.Id == selectedTermId);
            suppressSelectionChanged = false;
            return;
        }
        rangeAnchor = term.Id;
        bool hadChecked = checkedTerms.Count > 0;
        checkedTerms.Clear();
        selectedTermId = term.Id;
        if (hadChecked)
            RefreshList(preserveEdits: true);
        else
        {
            RenderDetail(term);
            RefreshShortcutBar();
        }
    }

    private IEnumerable<TermConcept> SortTerms(IEnumerable<TermConcept> source) => SortPicker.SelectedIndex switch
    {
        1 => source.OrderByDescending(t => t.Frequency)
            .ThenBy(t => t.CanonicalName, StringComparer.OrdinalIgnoreCase),
        2 => source.OrderBy(t => t.Occurrences.FirstOrDefault()?.Page ?? int.MaxValue)
            .ThenBy(t => t.CanonicalName, StringComparer.OrdinalIgnoreCase),
        3 => source.OrderBy(t => t.CanonicalName, StringComparer.OrdinalIgnoreCase),
        _ => source
    };

    private bool MatchesStatus(TermConcept term) => statusFilter switch
    {
        "candidate" => term.Status == TermStatus.Candidate,
        "confirmed" => term.IsConfirmed,
        "needs_context" => term.Status == TermStatus.NeedsContext,
        "rejected" => term.Status == TermStatus.Rejected,
        _ => true
    };

    private bool MatchesKind(TermConcept term) => kindFilter switch
    {
        _ when kindFilter.StartsWith("custom:") => string.Equals(term.CustomKind, kindFilter[7..], StringComparison.OrdinalIgnoreCase),
        "Person" => term.Kind == TermKind.Person,
        "Place" => term.Kind == TermKind.Place,
        "Organization" => term.Kind == TermKind.Organization,
        "World" => term.Kind == TermKind.WorldConcept,
        "Species" => term.Kind is TermKind.Species or TermKind.Ability,
        "Item" => term.Kind is TermKind.Item or TermKind.RoleTitle,
        "Expr" => term.Kind is TermKind.FixedExpression or TermKind.ControlledVocabulary,
        _ => true
    };

    internal static bool MatchesQuery(TermConcept term, string query)
    {
        if (query.Length == 0)
            return true;
        return term.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || term.PrimaryForm.SafeVariants.Any(v => v.Contains(query, StringComparison.OrdinalIgnoreCase))
            || term.Labels.Any(l => l.SafeAlternatives.Any(a => a.Contains(query, StringComparison.OrdinalIgnoreCase)))
            || term.Category.Contains(query, StringComparison.OrdinalIgnoreCase)
            || term.PrimaryForm.Surface.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (term.PrimaryForm.Lemma?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
            || term.PrimaryForm.SafeAliases.Any(a => a.Contains(query, StringComparison.OrdinalIgnoreCase))
            || term.Labels.Any(l => l.PreferredLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            || term.Definition.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private static Border Score(double value, string label)
    {
        var (ink, fill) = value switch
        {
            >= .8 => ("ReaderSuccess", "ReaderSuccessFill"),
            >= .6 => ("AnalysisAmber", "AnalysisAmberFill"),
            _ => ("ReaderError", "ReaderErrorFill")
        };
        var badge = new Border
        {
            Background = App.Brush(fill), CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = $"{label} {value:P0}".Trim(), FontWeight = FontWeight.SemiBold,
                Foreground = App.Brush(ink), FontSize = 11 }
        };
        ToolTip.SetTip(badge, Ui.Format($"置信度 {value:P0}"));
        return badge;
    }

    private Border BuildRow(TermConcept term)
    {
        TermOccurrence[] occs = term.Occurrences;
        string pageInfo = occs.Length > 0 ? Ui.Format($"第 {occs[0].Page + 1} 页 · {term.Frequency} 处 · {term.ContextSampleCount} 条例句") : Ui.Text("手动词条");
        string? translation = term.PreferredTranslation(TargetCode);
        (IBrush fg, IBrush bg) = StatusColors(term.Status);

        var topLine = new WrapPanel { ItemSpacing = 6, LineSpacing = 2 };
        topLine.Children.Add(new TextBlock
        {
            Text = term.CanonicalName, TextTrimming = TextTrimming.CharacterEllipsis,
            FontSize = 13.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (term.Confidence is double confidence)
            topLine.Children.Add(Score(confidence, ""));
        topLine.Children.Add(new TextBlock
        {
            Text = "→",
            Foreground = App.Brush("ReaderMuted"),
            VerticalAlignment = VerticalAlignment.Center
        });
        topLine.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(translation) ? Ui.Text("待填写译名") : translation,
            FontSize = 13.5,
            FontWeight = string.IsNullOrWhiteSpace(translation) ? FontWeight.Normal : FontWeight.SemiBold,
            Foreground = string.IsNullOrWhiteSpace(translation) ? App.Brush("ReaderMuted") : App.Brush("ReaderAccent"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var metaLine = new WrapPanel { ItemSpacing = 6, LineSpacing = 2 };
        metaLine.Children.Add(new Border
        {
            Background = App.Brush("ReaderInset"),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(5, 1),
            Child = new TextBlock { Text = term.CustomKind ?? Ui.Text(term.Category), TextWrapping = TextWrapping.Wrap, FontSize = 10.5, Foreground = App.Brush("ReaderSecondaryInk") }
        });
        metaLine.Children.Add(new TextBlock { Text = pageInfo, Classes = { "termMeta" }, VerticalAlignment = VerticalAlignment.Center });
        if (term.IsConfirmed && term.Rule.SyncToKiwiUserDict)
        {
            metaLine.Children.Add(new Border
            {
                Background = App.Brush("AnalysisTealFill"),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(5, 1),
                Child = new TextBlock { Text = "Kiwi", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = App.Brush("AnalysisTeal") }
            });
        }

        var leftCol = new StackPanel { Spacing = 3, Children = { topLine } };
        string otherLabels = string.Join("  ·  ", term.Labels
            .Where(l => !l.Language.Equals(TargetCode, StringComparison.OrdinalIgnoreCase))
            .Select(l => $"{l.Language.ToUpperInvariant()} {l.PreferredLabel}"));
        if (otherLabels.Length > 0)
            leftCol.Children.Add(new TextBlock { Text = otherLabels, Classes = { "termMeta" }, TextWrapping = TextWrapping.Wrap });
        leftCol.Children.Add(metaLine);

        // Inline triage icons (revealed on hover/selection) + always-visible status pill
        var quickActions = new StackPanel
        {
            Classes = { "termQuickActions" },
            Orientation = Orientation.Horizontal,
            Spacing = 2,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (term.Status != TermStatus.Accepted && term.Status != TermStatus.Locked)
            quickActions.Children.Add(MakeQuickButton("ConfirmIcon", Ui.Text("确认术语"), App.Brush("ReaderSuccess"), () => QuickSetStatus(term, TermStatus.Accepted, Ui.Format($"已确认「{term.CanonicalName}」。"))));
        if (term.Status != TermStatus.Locked)
            quickActions.Children.Add(MakeQuickButton("LockIcon", Ui.Text("锁定译名"), App.Brush("ReaderAccent"), () => QuickSetStatus(term, TermStatus.Locked, Ui.Format($"已锁定「{term.CanonicalName}」。"))));
        if (term.Status != TermStatus.Rejected)
            quickActions.Children.Add(MakeQuickButton("DismissIcon", Ui.Text("排除为普通词"), App.Brush("ReaderError"), () => QuickSetStatus(term, TermStatus.Rejected, Ui.Format($"已排除「{term.CanonicalName}」。"))));
        quickActions.Children.Add(MakeQuickButton("DeleteIcon", Ui.Text("从列表删除，重新扫描时可再次提取"),
            App.Brush("ReaderMuted"), () => DeleteTerm(term.Id)));

        var rightCol = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        rightCol.Children.Add(quickActions);
        rightCol.Children.Add(new Border
        {
            Classes = { "termPill" },
            Background = bg,
            Margin = new Thickness(2, 0, 0, 0),
            Child = new TextBlock { Text = Ui.Text(TermDisplay.StatusLabel(term.Status)), Foreground = fg, FontSize = 11, FontWeight = FontWeight.SemiBold }
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto"), ColumnSpacing = 8 };
        grid.SizeChanged += (_, e) =>
        {
            bool narrow = e.NewSize.Width < 360;
            Grid.SetColumnSpan(leftCol, narrow ? 2 : 1);
            Grid.SetColumn(rightCol, narrow ? 0 : 1);
            Grid.SetColumnSpan(rightCol, narrow ? 2 : 1);
            Grid.SetRow(rightCol, narrow ? 1 : 0);
        };
        Grid.SetColumn(rightCol, 1);
        grid.Children.Add(leftCol);
        grid.Children.Add(rightCol);

        var check = new CheckBox { IsChecked = checkedTerms.Contains(term.Id), MinWidth = 24,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        Avalonia.Automation.AutomationProperties.SetName(check, term.CanonicalName);
        check.Click += (_, _) => ToggleTerm(term.Id, heldModifiers);

        var contentDock = new DockPanel { Margin = new Thickness(8, 8, 12, 8), Children = { check, grid } };
        var accentBar = new Border { Classes = { "termAccentBar" }, Width = 3 };
        var outerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        outerGrid.Children.Add(accentBar);
        Grid.SetColumn(contentDock, 1);
        outerGrid.Children.Add(contentDock);

        var row = new Border { Classes = { "termRow" }, Child = outerGrid, Cursor = new Cursor(StandardCursorType.Hand) };
        row.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                return;
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0)
            {
                e.Handled = true;
                ToggleTerm(term.Id, e.KeyModifiers);
            }
        };
        return row;
    }

    private void ToggleTerm(string id, KeyModifiers modifiers)
    {
        int start = Array.FindIndex(currentFiltered, t => t.Id == rangeAnchor);
        int end = Array.FindIndex(currentFiltered, t => t.Id == id);
        if (modifiers.HasFlag(KeyModifiers.Shift) && start >= 0 && end >= 0)
        {
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++)
                checkedTerms.Add(currentFiltered[i].Id);
        }
        else
        {
            if (checkedTerms.Count == 0 && start >= 0 && start != end &&
                (modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
                checkedTerms.Add(currentFiltered[start].Id);
            if (!checkedTerms.Remove(id))
                checkedTerms.Add(id);
            rangeAnchor = checkedTerms.Count == 0 ? null : id;
        }
        RefreshList(preserveEdits: true);
    }

    private void SelectAllTermsClicked(object? sender, RoutedEventArgs e) => SetAllChecked(checkedTerms.Count == 0);

    private void SetAllChecked(bool all)
    {
        rangeAnchor = null;
        checkedTerms.Clear();
        if (all)
            checkedTerms.UnionWith(currentFiltered.Select(t => t.Id));
        RefreshList(preserveEdits: true);
    }

    private void BatchDeleteClicked(object? sender, RoutedEventArgs e) => DeleteTerms(checkedTerms);
    private void BatchAcceptClicked(object? sender, RoutedEventArgs e) => BatchSetStatus(TermStatus.Accepted, Ui.Text("批量确认"));
    private void BatchLockClicked(object? sender, RoutedEventArgs e) => BatchSetStatus(TermStatus.Locked, Ui.Text("批量锁定"));
    private void BatchRejectClicked(object? sender, RoutedEventArgs e) => BatchSetStatus(TermStatus.Rejected, Ui.Text("批量排除"));

    private void BatchSetStatus(TermStatus status, string note)
    {
        if (checkedTerms.Count == 0)
            return;
        if (!CommitPendingEditsIfNeeded())
            return;
        TermConcept[] targets = [.. currentFiltered.Where(t => checkedTerms.Contains(t.Id))];
        if (targets.Length == 0)
            return;
        int firstIndex = Array.FindIndex(currentFiltered, t => checkedTerms.Contains(t.Id));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermConcept[] updated =
        [
            .. targets.Select(t => t with
            {
                Status = status,
                Labels = [.. t.Labels.Select(l => l with { IsLocked = status == TermStatus.Locked })],
                Reviews = [.. t.Reviews, new TermReview(status, now, note)],
                UpdatedAt = now
            })
        ];
        owner.UpsertTerms(updated);
        checkedTerms.Clear();
        rangeAnchor = null;
        RefreshList(fallbackIndex: firstIndex >= 0 ? firstIndex : null, scrollToSelected: true);
        onChanged?.Invoke();
        StatusBarText.Text = Ui.Format($"已批量更新 {updated.Length} 条术语状态为「{Ui.Text(TermDisplay.StatusLabel(status))}」。");
    }

    private void BatchMergeClicked(object? sender, RoutedEventArgs e)
    {
        if (checkedTerms.Count < 2)
            return;
        if (!CommitPendingEditsIfNeeded())
            return;
        TermConcept[] targets = [.. currentFiltered.Where(t => checkedTerms.Contains(t.Id))];
        if (targets.Length < 2)
            return;
        TermConcept keep = targets.FirstOrDefault(t => t.Id == selectedTermId) ?? targets[0];
        TermConcept? merged = keep;
        int count = 0;
        foreach (TermConcept other in targets)
        {
            if (other.Id == keep.Id)
                continue;
            if (owner.MergeTerms(keep.Id, other.Id) is { } next)
            {
                merged = next;
                count++;
            }
        }
        if (count == 0 || merged is null)
            return;
        checkedTerms.Clear();
        rangeAnchor = null;
        selectedTermId = merged.Id;
        RefreshList(scrollToSelected: true);
        onChanged?.Invoke();
        StatusBarText.Text = Ui.Format($"已将 {count} 条术语合并至「{merged.CanonicalName}」。");
    }

    private Button MakeQuickButton(string icon, string tip, IBrush fg, Action action)
    {
        var button = new Button
        {
            Classes = { "termQuickBtn" },
            Content = new PathIcon { Data = (Geometry)Resources[icon]!, Width = 13, Height = 13, Foreground = fg }
        };
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        ToolTip.SetTip(button, tip);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            action();
        };
        return button;
    }

    private void QuickSetStatus(TermConcept term, TermStatus status, string message)
    {
        if (term.Id != editingId && !CommitPendingEditsIfNeeded())
            return;
        int previousIndex = Array.FindIndex(currentFiltered, t => t.Id == term.Id);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermLabel[] labels = [.. term.Labels.Select(l => l with { IsLocked = status == TermStatus.Locked })];
        TermConcept updated = term with
        {
            Status = status,
            Labels = labels,
            Reviews = [.. term.Reviews, new TermReview(status, now, Ui.Text("快捷操作"))],
            UpdatedAt = now
        };
        owner.UpsertTerm(updated);
        selectedTermId = updated.Id;
        RefreshList(fallbackIndex: previousIndex >= 0 ? previousIndex : null, scrollToSelected: true);
        onChanged?.Invoke();
        StatusBarText.Text = message;
    }

    private void RenderDetail(TermConcept? term)
    {
        bool changedTerm = !string.Equals(editingId, term?.Id, StringComparison.Ordinal);
        DetailScores.Children.Clear();
        editingId = term?.Id;
        detailDirty = false;
        DirtyDot.IsVisible = false;
        if (term is null)
        {
            DetailTitle.Text = Ui.Text("选择一个术语");
            DetailSubhead.Text = "";
            DetailStatusPill.IsVisible = false;
            DetailBody.IsVisible = false;
            DetailActions.IsVisible = false;
            return;
        }

        suppressDetailEvents = true;
        DetailTitle.Text = term.CanonicalName;
        if (term.Confidence is { } score)
            DetailScores.Children.Add(Score(score, Ui.Text("置信度")));
        if (term.Evidence.FirstOrDefault(e => e.Assessment != null)?.Assessment is { } assessment)
        {
            DetailScores.Children.Add(Score(assessment.Validity, Ui.Text("术语有效性")));
            DetailScores.Children.Add(Score(assessment.Identity, Ui.Text("实体归属")));
            DetailScores.Children.Add(Score(assessment.Matching, Ui.Text("匹配可靠性")));
            DetailScores.Children.Add(new TextBlock { Text = Ui.Text(assessment.SemanticRole),
                Classes = { "termMeta" }, VerticalAlignment = VerticalAlignment.Center });
        }
        string posLabel = AnalysisPosTags.FormatTag(term.PrimaryForm.NativePos ?? term.PrimaryForm.Upos, PosDisplayMode.Bilingual);
        DetailSubhead.Text = $"{term.Id}" + (string.IsNullOrEmpty(posLabel) ? "" : $" · {posLabel}");

        (IBrush fg, IBrush bg) = StatusColors(term.Status);
        DetailStatusPill.IsVisible = true;
        DetailStatusPill.Background = bg;
        DetailStatusText.Text = Ui.Text(TermDisplay.StatusLabel(term.Status));
        DetailStatusText.Foreground = fg;

        DetailSurface.Text = term.PrimaryForm.Surface;
        DetailLemma.Text = term.CanonicalName;
        DetailKindPicker.SelectedIndex = string.IsNullOrWhiteSpace(term.CustomKind)
            ? Math.Max(0, Array.IndexOf(AllKinds, term.Kind)) : CustomIndex(term.CustomKind);
        DetailCustomKind.Text = "";
        DetailSourcePicker.SelectedIndex = Array.IndexOf(Languages, AnalysisLanguages.FromCode(term.PrimaryForm.Language));
        foreach (var (language, box) in translations)
            box.Text = term.PreferredTranslation(language) ?? "";
        UpdateTranslationRows();
        DetailAliases.Text = string.Join(", ", term.PrimaryForm.SafeAliases);
        DetailDefinition.Text = term.Definition;
        DetailKiwiSync.IsChecked = term.Rule.SyncToKiwiUserDict;

        DetailOccurrences.Children.Clear();
        TermOccurrence[] visibleOccs = [.. term.Occurrences.Where(o => o.Excerpt.Length != 0)];
        if (visibleOccs.Length == 0)
        {
            DetailOccurrences.Children.Add(new TextBlock { Text = Ui.Text("暂无已定位例句。"), Classes = { "termMeta" } });
        }
        else
        {
            foreach (TermOccurrence occ in visibleOccs)
            {
                var stack = new StackPanel { Spacing = 3 };
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                header.Children.Add(new TextBlock
                {
                    Text = Ui.Format($"第 {occ.Page + 1} 页"),
                    FontSize = 11,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = App.Brush("ReaderAccent"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (navigateToLocation is not null)
                {
                    int targetPage = occ.Page;
                    string? targetSentence = occ.SentenceId;
                    var jump = new Button { Content = Ui.Text("跳转定位 ↗"), Classes = { "quiet" }, FontSize = 11, Padding = new Thickness(6, 1) };
                    jump.Click += (_, _) => navigateToLocation(targetPage, targetSentence);
                    Grid.SetColumn(jump, 1);
                    header.Children.Add(jump);
                }
                stack.Children.Add(header);
                stack.Children.Add(BuildHighlightedExcerpt(occ, term.CanonicalName));
                if (!string.IsNullOrWhiteSpace(occ.TranslationExcerpt))
                    stack.Children.Add(new TextBlock { Text = Ui.Text("译：") + occ.TranslationExcerpt, Classes = { "termMeta" }, TextWrapping = TextWrapping.Wrap });
                DetailOccurrences.Children.Add(new Border
                {
                    BorderBrush = App.Brush("ReaderAccent"),
                    BorderThickness = new Thickness(2.5, 0, 0, 0),
                    Background = App.Brush("ReaderInset"),
                    Padding = new Thickness(9, 6),
                    CornerRadius = new CornerRadius(0, 6, 6, 0),
                    Child = stack
                });
            }
        }

        DetailEvidence.Children.Clear();
        foreach (TermEvidence ev in term.Evidence)
        {
            DetailEvidence.Children.Add(new Border
            {
                BorderBrush = App.Brush("ReaderDivider"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 4, 0, 6),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = ev.Source, FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = App.Brush("AnalysisBlue") },
                        new TextBlock { Text = ev.Summary, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = ev.Detail ?? "", Classes = { "termMeta" }, IsVisible = !string.IsNullOrWhiteSpace(ev.Detail), TextWrapping = TextWrapping.Wrap }
                    }
                }
            });
        }

        DetailBody.IsVisible = true;
        DetailActions.IsVisible = true;
        if (changedTerm)
        {
            DetailScroll.Offset = new Vector(0, 0);
            MaterialMotion.Reveal(DetailBody, 120);
        }
        suppressDetailEvents = false;
    }

    internal static SelectableTextBlock BuildHighlightedExcerpt(TermOccurrence occ, string fallbackTerm)
    {
        var block = new SelectableTextBlock { FontSize = 12, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        string excerpt = occ.Excerpt;
        if (string.IsNullOrEmpty(excerpt))
            return block;

        int matchStart = -1;
        int matchLength = 0;
        if (occ.Start is int start && start >= 0 && start < excerpt.Length)
        {
            string token = !string.IsNullOrWhiteSpace(occ.Surface) ? occ.Surface : fallbackTerm;
            if (!string.IsNullOrEmpty(token))
            {
                matchStart = start;
                matchLength = Math.Min(token.Length, excerpt.Length - start);
            }
        }
        if (matchStart < 0)
        {
            string needle = !string.IsNullOrWhiteSpace(occ.Surface) ? occ.Surface : fallbackTerm;
            if (!string.IsNullOrEmpty(needle))
            {
                int found = excerpt.IndexOf(needle, StringComparison.OrdinalIgnoreCase);
                if (found >= 0)
                {
                    matchStart = found;
                    matchLength = needle.Length;
                }
            }
        }

        if (matchStart >= 0 && matchLength > 0 && block.Inlines is { } inlines)
        {
            if (matchStart > 0)
                inlines.Add(new Run(excerpt[..matchStart]));
            inlines.Add(new Run(excerpt.Substring(matchStart, matchLength))
            {
                FontWeight = FontWeight.SemiBold,
                Foreground = App.Brush("ReaderAccent")
            });
            int tail = matchStart + matchLength;
            if (tail < excerpt.Length)
                inlines.Add(new Run(excerpt[tail..]));
        }
        else
        {
            block.Text = excerpt;
        }
        return block;
    }

    private bool CommitPendingEditsIfNeeded()
    {
        if (!detailDirty || editingId is null || owner is null)
            return true;
        string? priorId = editingId;
        if (BuildEditedConcept(null, null, priorId) is not { } updated)
            return false;
        owner.UpsertTerm(updated);
        detailDirty = false;
        DirtyDot.IsVisible = false;
        onChanged?.Invoke();
        StatusBarText.Text = Ui.Text("已自动保存术语修改。");
        return true;
    }

    private void DetailFieldChanged(object? sender, RoutedEventArgs e)
    {
        if (suppressDetailEvents)
            return;
        detailDirty = true;
        DirtyDot.IsVisible = true;
        StatusBarText.Text = Ui.Text("未保存");
    }

    private void DetailTranslationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        string? priorId = selectedTermId;
        ApplyReview(TermStatus.Accepted, Ui.Text("已确认"));
        if (selectedTermId is not null && selectedTermId != priorId && translations.TryGetValue(TargetCode, out var box) && box.IsVisible)
        {
            box.Focus();
            box.SelectAll();
        }
    }

    private TermConcept? BuildEditedConcept(TermStatus? nextStatus = null, string? reviewNote = null, string? targetTermId = null)
    {
        string? id = targetTermId ?? selectedTermId;
        if (id is null)
            return null;
        TermConcept? prior = owner.GetTerms().FirstOrDefault(t => t.Id == id);
        if (prior is null)
            return null;

        string surface = string.IsNullOrWhiteSpace(DetailSurface.Text) ? prior.PrimaryForm.Surface : DetailSurface.Text.Trim();
        string lemma = string.IsNullOrWhiteSpace(DetailLemma.Text) ? surface : DetailLemma.Text.Trim();
        if (!ReadKind(DetailKindPicker, DetailCustomKind, out var kind, out var customKind))
            return null;
        var source = Languages[DetailSourcePicker.SelectedIndex];
        string language = source == AnalysisLanguages.FromCode(prior.PrimaryForm.Language)
            ? prior.PrimaryForm.Language : source.Code();
        string[] aliases = (DetailAliases.Text ?? "")
            .Split([',', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        TermStatus status = nextStatus ?? prior.Status;

        var labels = prior.EditLabels(translations.ToDictionary(pair => pair.Key, pair => pair.Value.Text ?? ""), status);

        TermReview[] reviews = nextStatus is { } changed
            ? [.. prior.Reviews, new TermReview(changed, DateTimeOffset.UtcNow, reviewNote)]
            : prior.Reviews;

        return prior with
        {
            Kind = kind,
            CustomKind = customKind,
            Status = status,
            PrimaryForm = prior.PrimaryForm with { Language = language, Surface = surface, Lemma = lemma, Aliases = aliases },
            Labels = labels,
            Definition = DetailDefinition.Text?.Trim() ?? "",
            Rule = prior.Rule with { SyncToKiwiUserDict = language == "ko" && DetailKiwiSync.IsChecked == true },
            Reviews = reviews,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private void ApplyReview(TermStatus? nextStatus, string message)
    {
        int previousIndex = Array.FindIndex(currentFiltered, t => t.Id == selectedTermId);
        if (BuildEditedConcept(nextStatus, message) is not { } updated)
            return;
        owner.UpsertTerm(updated);
        detailDirty = false;
        DirtyDot.IsVisible = false;
        RefreshList(fallbackIndex: previousIndex >= 0 ? previousIndex : null, scrollToSelected: nextStatus is not null);
        onChanged?.Invoke();
        StatusBarText.Text = message;
    }

    private void SaveDetailClicked(object? sender, RoutedEventArgs e) => ApplyReview(null, Ui.Text("已保存术语字段修改。"));
    private void AcceptClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Accepted, Ui.Text("已确认"));
    private void LockClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Locked, Ui.Text("已锁定"));
    private void NeedsContextClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.NeedsContext, Ui.Text("需上下文"));
    private void RejectClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Rejected, Ui.Text("已排除"));

    private void HandleWindowKeyDown(object? sender, KeyEventArgs e)
    {
        heldModifiers = e.KeyModifiers;
        RefreshShortcutBar();

        bool cmd = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (cmd && e.Key == Key.F)
        {
            e.Handled = true;
            SearchBox.Focus();
            SearchBox.SelectAll();
            return;
        }
        if (!IsTypingInField && cmd && e.Key == Key.A)
        {
            e.Handled = true;
            SetAllChecked(true);
            return;
        }
        if (cmd && e.Key == Key.S)
        {
            e.Handled = true;
            if (selectedTermId is not null)
                ApplyReview(null, Ui.Text("已保存术语字段修改。"));
            return;
        }
        if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (ScanButton.IsEnabled)
                ScanClicked(this, new RoutedEventArgs());
            return;
        }
        if (e.Key == Key.Escape)
        {
            if (IsTypingInField)
            {
                e.Handled = true;
                Focus();
                RefreshShortcutBar();
                return;
            }
            e.Handled = true;
            if (checkedTerms.Count > 0)
                SetAllChecked(false);
            else
                Close();
            return;
        }

        if (IsTypingInField || cmd || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            return;

        switch (e.Key)
        {
            case Key.OemQuestion or Key.Divide:
                e.Handled = true;
                SearchBox.Focus();
                SearchBox.SelectAll();
                break;
            case Key.N:
                e.Handled = true;
                QuickSourceBox.Focus();
                break;
            case Key.Down or Key.J:
                e.Handled = true;
                MoveSelection(1);
                break;
            case Key.Up or Key.K:
                e.Handled = true;
                MoveSelection(-1);
                break;
            case Key.E or Key.A:
                e.Handled = true;
                AcceptClicked(this, new RoutedEventArgs());
                break;
            case Key.L:
                e.Handled = true;
                LockClicked(this, new RoutedEventArgs());
                break;
            case Key.W:
                e.Handled = true;
                NeedsContextClicked(this, new RoutedEventArgs());
                break;
            case Key.I:
                e.Handled = true;
                RejectClicked(this, new RoutedEventArgs());
                break;
            case Key.X or Key.Delete when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                if (checkedTerms.Count > 0)
                    DeleteTerms(checkedTerms);
                else
                    DeleteTerm(selectedTermId);
                break;
        }
    }

    private void HandleWindowKeyUp(object? sender, KeyEventArgs e)
    {
        heldModifiers = e.KeyModifiers;
        RefreshShortcutBar();
    }

    private void MoveSelection(int delta)
    {
        if (currentFiltered.Length == 0)
            return;
        int currentIndex = Array.FindIndex(currentFiltered, t => t.Id == selectedTermId);
        int nextIndex = currentIndex < 0
            ? 0
            : Math.Clamp(currentIndex + delta, 0, currentFiltered.Length - 1);
        if (currentFiltered[nextIndex].Id == selectedTermId)
            return;
        if (!CommitPendingEditsIfNeeded())
            return;
        selectedTermId = currentFiltered[nextIndex].Id;
        RefreshList(scrollToSelected: true);
    }

    private void RefreshShortcutBar()
    {
        string cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
        bool cmdHeld = (heldModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        if (cmdHeld)
        {
            TermModeText.Text = Ui.Format($"{cmd} 快捷键");
            BlenderShortcutBar.Populate(TermShortcutHints,
            [
                new($"{cmd}+S", Ui.Text("保存修改"), BlenderHintKind.Key, Lit: true),
                new("F5", Ui.Text("扫描术语"))
            ]);
            return;
        }
        if (ScanPages.IsKeyboardFocusWithin)
        {
            TermModeText.Text = Ui.Text("扫描页码");
            BlenderShortcutBar.Populate(TermShortcutHints,
                [new("Enter", Ui.Text("扫描术语")), new("Esc", Ui.Text("退出输入"))]);
            return;
        }
        if (QuickSourceBox.IsKeyboardFocusWithin || QuickTranslationBox.IsKeyboardFocusWithin || QuickCustomKind.IsKeyboardFocusWithin)
        {
            TermModeText.Text = Ui.Text("快速新建");
            BlenderShortcutBar.Populate(TermShortcutHints,
            [
                new("Enter", Ui.Text("立即添加")),
                new("Tab", Ui.Text("切换下一项")),
                new("Esc", Ui.Text("退出输入"))
            ]);
            return;
        }
        if (IsTypingInField)
        {
            TermModeText.Text = detailDirty ? Ui.Text("编辑术语 · 未保存") : Ui.Text("编辑术语");
            BlenderShortcutBar.Populate(TermShortcutHints,
            [
                new($"{cmd}+S", Ui.Text("保存字段")),
                new("Enter", Ui.Text("译名框内回车确认")),
                new("Esc", Ui.Text("返回列表"))
            ]);
            return;
        }

        if (checkedTerms.Count > 0)
        {
            TermModeText.Text = Ui.Text("已多选");
            BlenderShortcutBar.Populate(TermShortcutHints,
                [new("X / Del", Ui.Text("删除所选")), new($"{cmd}+A", Ui.Text("全选")), new("Esc", Ui.Text("清空多选"))]);
            return;
        }
        TermModeText.Text = Ui.Text("术语审阅");
        BlenderShortcutBar.Populate(TermShortcutHints,
        [
            new("↑ / ↓", Ui.Text("切换词条")),
            new("E", Ui.Text("确认")),
            new("L", Ui.Text("锁定")),
            new("W", Ui.Text("稍后再审")),
            new("I", Ui.Text("排除")),
            new("X", Ui.Text("删除")),
            new("/", Ui.Text("搜索")),
            new("N", Ui.Text("快速新建")),
            new("F5", Ui.Text("扫描")),
            new("Esc", Ui.Text("关闭"))
        ]);
    }

    private async void MergeConceptClicked(object? sender, RoutedEventArgs e)
    {
        if (selectedTermId is null)
            return;
        TermConcept[] others = [.. owner.GetTerms().Where(t => t.Id != selectedTermId)];
        if (others.Length == 0)
        {
            StatusBarText.Text = Ui.Text("当前没有其他可合并的概念。");
            return;
        }
        string sourceId = selectedTermId;
        var search = new TextBox { PlaceholderText = Ui.Text("搜索原文、译名、别名或条目 ID"), Classes = { "mdSearch" } };
        var picker = new ListBox { Height = 260 };
        var empty = new TextBlock { Text = Ui.Text("没有匹配的术语"), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var body = new StackPanel { Spacing = 10, Children = { search, new Grid { Children = { picker, empty } } } };
        var cancel = new Button { Content = Ui.Text("取消") };
        var ok = new Button { Content = Ui.Text("合并到目标概念"), Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Text("合并术语概念（合并为别名）"), body, cancel, ok);
        dialog.Width = 520;
        TermConcept[] filtered = [];
        void Filter()
        {
            string query = search.Text?.Trim() ?? "";
            filtered = others.Where(t => MatchesQuery(t, query))
                .OrderByDescending(t => t.CanonicalName.Equals(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            picker.ItemsSource = filtered.Select(t => string.Join("  ·  ",
                new[] { t.CanonicalName, t.PreferredTranslation(TargetCode), Ui.Text(t.Category), t.Id }
                    .Where(x => !string.IsNullOrWhiteSpace(x)))).ToArray();
            empty.IsVisible = filtered.Length == 0;
            picker.SelectedIndex = filtered.Length > 0 ? 0 : -1;
            ok.IsEnabled = filtered.Length > 0;
        }
        search.TextChanged += (_, _) => Filter();
        picker.SelectionChanged += (_, _) => ok.IsEnabled = picker.SelectedIndex >= 0;
        dialog.Opened += (_, _) => search.Focus();
        Filter();
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) =>
        {
            if (filtered.ElementAtOrDefault(picker.SelectedIndex) is { } target && MatchesQuery(target, search.Text?.Trim() ?? ""))
                dialog.Close(target.Id);
        };
        if (await dialog.ShowDialog<string?>(this) is not { } targetId)
            return;
        if (owner.MergeTerms(targetId, sourceId) is { } merged)
        {
            selectedTermId = merged.Id;
            RefreshList();
            onChanged?.Invoke();
            StatusBarText.Text = Ui.Format($"已合并至概念「{merged.CanonicalName}」。");
        }
    }

    private void DeleteTermClicked(object? sender, RoutedEventArgs e) => DeleteTerm(selectedTermId);

    private void DeleteTerm(string? id)
    {
        if (id is not null)
            DeleteTerms([id]);
    }

    private void DeleteTerms(IReadOnlyCollection<string> ids)
    {
        if (owner.DeleteTerms(ids) == 0)
            return;

        rangeAnchor = null;
        if (selectedTermId is not null && ids.Contains(selectedTermId))
        {
            int index = Array.FindIndex(currentFiltered, term => term.Id == selectedTermId);
            selectedTermId = currentFiltered.Skip(index + 1).FirstOrDefault(t => !ids.Contains(t.Id))?.Id
                ?? currentFiltered.LastOrDefault(t => !ids.Contains(t.Id))?.Id;
        }
        RefreshList(preserveEdits: true);
        onChanged?.Invoke();
        StatusBarText.Text = Ui.Text("已删除该术语记录。");
    }

    private static (IBrush Foreground, IBrush Background) StatusColors(TermStatus status) => status switch
    {
        TermStatus.Accepted => (App.Brush("ReaderSuccess"), App.Brush("ReaderSuccessFill")),
        TermStatus.Locked => (App.Brush("MdOnTonalContainer"), App.Brush("MdTonalContainer")),
        TermStatus.NeedsContext => (App.Brush("AnalysisOrange"), App.Brush("AnalysisOrangeFill")),
        TermStatus.Rejected or TermStatus.Deprecated => (App.Brush("ReaderError"), App.Brush("ReaderErrorFill")),
        _ => (App.Brush("AnalysisAmber"), App.Brush("AnalysisAmberFill"))
    };
}
