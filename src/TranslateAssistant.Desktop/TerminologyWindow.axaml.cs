using Avalonia;
using Avalonia.Controls;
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
    private static readonly string[] SortLabels = [Ui.Text("默认优先级"), Ui.Text("出现频次 ↓"), Ui.Text("首次页码 ↑"), Ui.Text("源词 A–Z")];

    private readonly DocumentSession owner = null!;
    private readonly AnalysisLanguage sourceLanguage;
    private readonly string targetLanguageCode = "zh";
    private readonly Action<int>? navigateToPage;
    private readonly Action? onChanged;

    private string statusFilter = "all";
    private string kindFilter = "all";
    private string? selectedTermId;
    private TermConcept[] currentFiltered = [];
    private bool suppressDetailEvents;
    private bool detailDirty;
    private KeyModifiers heldModifiers = KeyModifiers.None;

    public TerminologyWindow() => InitializeComponent();

    internal TerminologyWindow(
        DocumentSession owner,
        AnalysisLanguage sourceLanguage,
        string targetLanguageCode,
        Action<int>? navigateToPage = null,
        Action? onChanged = null) : this()
    {
        this.owner = owner;
        this.sourceLanguage = sourceLanguage;
        this.targetLanguageCode = targetLanguageCode;
        this.navigateToPage = navigateToPage;
        this.onChanged = onChanged;

        ProjectHeader.Text = Ui.Format($"{owner.State.OriginalName} · 项目术语库（第 {CurrentPage + 1} 页 / 共 {owner.Document.PageCount} 页）");
        LanguagePairBadge.Text = $"{sourceLanguage.DisplayName()} → {AnalysisLanguages.FromCode(targetLanguageCode).DisplayName()}";

        string[] kindLabels = AllKinds.Select(TermDisplay.KindLabel).ToArray();
        DetailKindPicker.ItemsSource = kindLabels;
        QuickKindPicker.ItemsSource = kindLabels;
        QuickKindPicker.SelectedIndex = Math.Max(0, Array.IndexOf(AllKinds, TermKind.Person));

        SortPicker.ItemsSource = SortLabels;
        SortPicker.SelectedIndex = 0;

        AddHandler(KeyDownEvent, HandleWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, HandleWindowKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(GotFocusEvent, (_, _) => RefreshShortcutBar(), handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            heldModifiers = KeyModifiers.None;
            RefreshShortcutBar();
        };

        UpdateSpoilerBanner();
        RefreshList();
        RefreshShortcutBar();
    }

    private bool SpoilerSafe => SpoilerSafeToggle.IsChecked != false;
    private int CurrentPage => owner.State.CurrentPage;
    private int? VisibleMaxPage => SpoilerSafe ? CurrentPage : null;
    private bool IsTypingInField =>
        QuickSourceBox.IsKeyboardFocusWithin ||
        QuickTranslationBox.IsKeyboardFocusWithin ||
        SearchBox.IsKeyboardFocusWithin ||
        DetailSurface.IsKeyboardFocusWithin ||
        DetailLemma.IsKeyboardFocusWithin ||
        DetailTranslation.IsKeyboardFocusWithin ||
        DetailAliases.IsKeyboardFocusWithin ||
        DetailDefinition.IsKeyboardFocusWithin;

    private void UpdateSpoilerBanner()
    {
        if (SpoilerSafe)
        {
            SpoilerHeadline.Text = Ui.Format($"防剧透模式 · 第 1–{CurrentPage + 1} 页");
            SpoilerHeadline.Foreground = App.Brush("ReaderSuccess");
            SpoilerDescription.Text = Ui.Text("仅展示当前阅读页及之前的术语证据，避免暴露后续章节。");
            ScanButton.Content = Ui.Format($"扫描第 1–{CurrentPage + 1} 页");
        }
        else
        {
            SpoilerHeadline.Text = Ui.Format($"全书范围 · 共 {owner.Document.PageCount} 页");
            SpoilerHeadline.Foreground = App.Brush("AnalysisOrange");
            SpoilerDescription.Text = Ui.Text("已解除防剧透限制：可能显示后续章节中的人物与剧情证据。");
            ScanButton.Content = Ui.Text("扫描全书范围");
        }
    }

    private void SpoilerToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (owner is null)
            return;
        UpdateSpoilerBanner();
        RefreshList();
        StatusBarText.Text = SpoilerSafe
            ? Ui.Format($"已切换为防剧透模式（限定第 1–{CurrentPage + 1} 页）。")
            : Ui.Text("已切换为全书范围（可能包含后续页剧透）。");
    }

    private void StatusFilterClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag })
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
        RefreshList();
    }

    private void ClearSearchClicked(object? sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        SearchBox.Focus();
    }

    private void SortChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (owner is not null)
            RefreshList();
    }

    private void QuickAddKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        CreateQuickTerm();
    }

    private void QuickAddClicked(object? sender, RoutedEventArgs e) => CreateQuickTerm();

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
        TermKind kind = AllKinds[Math.Clamp(QuickKindPicker.SelectedIndex, 0, AllKinds.Length - 1)];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermStatus initialStatus = string.IsNullOrEmpty(translation) ? TermStatus.Candidate : TermStatus.Accepted;
        bool autoKiwi = sourceLanguage == AnalysisLanguage.Korean && initialStatus == TermStatus.Accepted;
        var concept = new TermConcept(
            Id: "term-" + Guid.NewGuid().ToString("N")[..8],
            Kind: kind,
            Status: initialStatus,
            PrimaryForm: new TermForm(sourceLanguage.Code(), surface, surface),
            Labels: string.IsNullOrEmpty(translation) ? [] : [new TermLabel(targetLanguageCode, translation)],
            Occurrences: [],
            Evidence: [new TermEvidence("User", Ui.Text("在术语工作台快速添加"))],
            Reviews: [new TermReview(initialStatus, now, Ui.Text("快速新建"))],
            Rule: new GlossaryRule(SyncToKiwiUserDict: autoKiwi),
            Definition: "",
            CreatedAt: now,
            UpdatedAt: now);

        owner.UpsertTerm(concept);
        QuickSourceBox.Text = "";
        QuickTranslationBox.Text = "";
        selectedTermId = concept.Id;
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = string.IsNullOrEmpty(translation)
            ? Ui.Format($"已添加待审术语「{surface}」，可在右侧补充译名。")
            : Ui.Format($"已添加并确认术语「{surface} → {translation}」，将立即用于翻译辅助与语言分析。");
    }

    private async void ScanClicked(object? sender, RoutedEventArgs e)
    {
        using var trace = App.Log.Begin("术语", "扫描候选", $"工程 {owner.DiagnosticId} · 当前第 {CurrentPage + 1} 页");
        ScanButton.IsEnabled = false;
        StatusBarText.Text = Ui.Text("正在扫描当前可见范围的候选术语…");
        try
        {
            TermScopeMode scope = SpoilerSafe ? TermScopeMode.CurrentPageAndPrevious : TermScopeMode.EntireProject;
            int added = await Task.Run(() =>
            {
                AgentProjectSnapshot snapshot = owner.CreateAgentSnapshot();
                IReadOnlyList<TermConcept> existing = owner.GetTerms();
                IReadOnlyList<TermConcept> discovered = TerminologyScanner.ScanVisibleSentences(
                    snapshot.Sentences, CurrentPage, scope, sourceLanguage, targetLanguageCode, existing);
                return owner.UpsertTerms(discovered);
            });
            RefreshList();
            onChanged?.Invoke();
            trace.Complete($"新增或更新 {added} 条");
            StatusBarText.Text = added > 0
                ? Ui.Format($"扫描完成，新增或更新 {added} 条候选术语（人工确认后生效）。")
                : Ui.Text("扫描完成，当前范围没有新的高频或专名候选。");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            StatusBarText.Text = Ui.Text("扫描失败：") + error.Message;
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    private void BatchConfirmClicked(object? sender, RoutedEventArgs e)
    {
        TermConcept[] ready =
        [
            .. currentFiltered.Where(t => t.Status == TermStatus.Candidate &&
                !string.IsNullOrWhiteSpace(t.PreferredTranslation(targetLanguageCode)))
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
                Title = Ui.Text("导入术语库 JSON"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Ui.Text("JSON 术语库")) { Patterns = ["*.json"] }]
            });
            if (files.Count == 0)
                return;
            await using Stream stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            int count = owner.ImportTerminologyJson(ms.ToArray());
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
                Title = Ui.Text("导出术语库 JSON"),
                SuggestedFileName = Path.GetFileNameWithoutExtension(owner.State.OriginalName) + "-terminology",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType(Ui.Text("JSON 术语库")) { Patterns = ["*.json"] }],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            byte[] bytes = owner.ExportTerminologyJson();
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

    private void RefreshList()
    {
        IReadOnlyList<TermConcept> visible = owner.GetTerms(VisibleMaxPage);
        int lockedCount = visible.Count(t => t.Status == TermStatus.Locked);
        int acceptedCount = visible.Count(t => t.Status == TermStatus.Accepted);
        int candidateCount = visible.Count(t => t.Status == TermStatus.Candidate);
        int kiwiCount = visible.Count(t => t.IsConfirmed && t.Rule.SyncToKiwiUserDict);

        KpiLocked.Text = Ui.Format($"🔒 锁定 {lockedCount}");
        KpiAccepted.Text = Ui.Format($"✓ 确认 {acceptedCount}");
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
            !string.IsNullOrWhiteSpace(t.PreferredTranslation(targetLanguageCode)));
        BatchConfirmButton.IsVisible = batchable > 0;
        BatchConfirmButton.Content = Ui.Format($"批量确认 ({batchable})");

        CandidateList.Children.Clear();
        EmptyListHint.IsVisible = currentFiltered.Length == 0;
        if (currentFiltered.Length == 0)
        {
            EmptyListTitle.Text = query.Length > 0 ? Ui.Text("没有匹配的术语") : Ui.Text("当前筛选下暂无术语");
            EmptyListBody.Text = query.Length > 0
                ? Ui.Format($"未找到包含「{query}」的术语，可清空搜索词或在上方直接快速新建。")
                : Ui.Text("可在上方输入源词和译名快速添加，或点击右上角「扫描当前范围」自动提取候选。");
        }

        TermConcept? selected = currentFiltered.FirstOrDefault(t => t.Id == selectedTermId)
            ?? currentFiltered.FirstOrDefault();
        selectedTermId = selected?.Id;

        foreach (TermConcept term in currentFiltered)
            CandidateList.Children.Add(BuildRow(term, term.Id == selectedTermId));

        RenderDetail(selected);
        RefreshShortcutBar();
    }

    private IEnumerable<TermConcept> SortTerms(IEnumerable<TermConcept> source) => SortPicker.SelectedIndex switch
    {
        1 => source.OrderByDescending(t => t.VisibleOccurrences(VisibleMaxPage).Length)
            .ThenBy(t => t.PrimaryForm.Surface, StringComparer.OrdinalIgnoreCase),
        2 => source.OrderBy(t => t.VisibleOccurrences(VisibleMaxPage).FirstOrDefault()?.Page ?? int.MaxValue)
            .ThenBy(t => t.PrimaryForm.Surface, StringComparer.OrdinalIgnoreCase),
        3 => source.OrderBy(t => t.PrimaryForm.Surface, StringComparer.OrdinalIgnoreCase),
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
        "Person" => term.Kind == TermKind.Person,
        "Place" => term.Kind == TermKind.Place,
        "Organization" => term.Kind == TermKind.Organization,
        "World" => term.Kind == TermKind.WorldConcept,
        "Species" => term.Kind is TermKind.Species or TermKind.Ability,
        "Item" => term.Kind is TermKind.Item or TermKind.RoleTitle,
        "Expr" => term.Kind is TermKind.FixedExpression or TermKind.ControlledVocabulary,
        _ => true
    };

    private bool MatchesQuery(TermConcept term, string query)
    {
        if (query.Length == 0)
            return true;
        return term.PrimaryForm.Surface.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (term.PrimaryForm.Lemma?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
            || term.PrimaryForm.SafeAliases.Any(a => a.Contains(query, StringComparison.OrdinalIgnoreCase))
            || term.Labels.Any(l => l.PreferredLabel.Contains(query, StringComparison.OrdinalIgnoreCase))
            || term.Definition.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private Control BuildRow(TermConcept term, bool selected)
    {
        TermOccurrence[] occs = term.VisibleOccurrences(VisibleMaxPage);
        string lemma = term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface;
        string pageInfo = occs.Length > 0 ? Ui.Format($"第 {occs[0].Page + 1} 页 · {occs.Length} 处") : Ui.Text("手动词条");
        string? translation = term.PreferredTranslation(targetLanguageCode);
        (IBrush fg, IBrush bg) = StatusColors(term.Status);

        var topLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        topLine.Children.Add(new TextBlock
        {
            Text = term.PrimaryForm.Surface,
            FontSize = 14.5,
            FontWeight = FontWeight.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        topLine.Children.Add(new TextBlock
        {
            Text = "→",
            Foreground = App.Brush("ReaderMuted"),
            VerticalAlignment = VerticalAlignment.Center
        });
        topLine.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(translation) ? Ui.Text("待填写译名") : translation,
            FontSize = 14,
            FontWeight = string.IsNullOrWhiteSpace(translation) ? FontWeight.Normal : FontWeight.SemiBold,
            Foreground = string.IsNullOrWhiteSpace(translation) ? App.Brush("ReaderMuted") : App.Brush("ReaderAccent"),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var metaLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        metaLine.Children.Add(new Border
        {
            Background = App.Brush("ReaderInset"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(6, 1),
            Child = new TextBlock { Text = TermDisplay.KindLabel(term.Kind), FontSize = 10.5, Foreground = App.Brush("ReaderSecondaryInk") }
        });
        if (!string.Equals(lemma, term.PrimaryForm.Surface, StringComparison.Ordinal))
        {
            metaLine.Children.Add(new TextBlock { Text = Ui.Format($"词元 {lemma}"), Classes = { "termMeta" }, VerticalAlignment = VerticalAlignment.Center });
        }
        metaLine.Children.Add(new TextBlock { Text = pageInfo, Classes = { "termMeta" }, VerticalAlignment = VerticalAlignment.Center });
        if (term.IsConfirmed && term.Rule.SyncToKiwiUserDict)
        {
            metaLine.Children.Add(new Border
            {
                Background = App.Brush("AnalysisTealFill"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 1),
                Child = new TextBlock { Text = "Kiwi", FontSize = 10, FontWeight = FontWeight.SemiBold, Foreground = App.Brush("AnalysisTeal") }
            });
        }

        var leftCol = new StackPanel { Spacing = 5, Children = { topLine, metaLine } };

        // Status pill + 1-click inline triage actions
        var rightCol = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        if (term.Status != TermStatus.Accepted && term.Status != TermStatus.Locked)
        {
            var acceptBtn = MakeQuickButton("✓", Ui.Text("一键确认术语"), App.Brush("ReaderSuccess"), () => QuickSetStatus(term, TermStatus.Accepted, Ui.Format($"已确认「{term.PrimaryForm.Surface}」。")));
            rightCol.Children.Add(acceptBtn);
        }
        if (term.Status != TermStatus.Locked)
        {
            var lockBtn = MakeQuickButton("🔒", Ui.Text("一键锁定译名"), App.Brush("ReaderAccent"), () => QuickSetStatus(term, TermStatus.Locked, Ui.Format($"已锁定「{term.PrimaryForm.Surface}」。")));
            rightCol.Children.Add(lockBtn);
        }
        if (term.Status != TermStatus.Rejected)
        {
            var rejectBtn = MakeQuickButton("✕", Ui.Text("排除为普通词"), App.Brush("ReaderError"), () => QuickSetStatus(term, TermStatus.Rejected, Ui.Format($"已排除「{term.PrimaryForm.Surface}」。")));
            rightCol.Children.Add(rejectBtn);
        }
        rightCol.Children.Add(new Border
        {
            Classes = { "termPill" },
            Background = bg,
            Margin = new Thickness(4, 0, 0, 0),
            Child = new TextBlock { Text = TermDisplay.StatusLabel(term.Status), Foreground = fg, FontSize = 11, FontWeight = FontWeight.SemiBold }
        });

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        Grid.SetColumn(rightCol, 1);
        grid.Children.Add(leftCol);
        grid.Children.Add(rightCol);

        var card = new Border { Classes = { "termCard" }, Child = grid, Cursor = new Cursor(StandardCursorType.Hand) };
        card.Classes.Set("selected", selected);
        card.PointerPressed += (_, _) =>
        {
            if (selectedTermId != term.Id)
            {
                selectedTermId = term.Id;
                RefreshList();
            }
        };
        return card;
    }

    private static Button MakeQuickButton(string glyph, string tip, IBrush fg, Action action)
    {
        var button = new Button { Classes = { "termQuickBtn" }, Content = glyph, Foreground = fg };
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
        DateTimeOffset now = DateTimeOffset.UtcNow;
        TermLabel[] labels = [.. term.Labels.Select(l => string.Equals(l.Language, targetLanguageCode, StringComparison.OrdinalIgnoreCase)
            ? l with { IsLocked = status == TermStatus.Locked } : l)];
        TermConcept updated = term with
        {
            Status = status,
            Labels = labels,
            Reviews = [.. term.Reviews, new TermReview(status, now, Ui.Text("快捷操作"))],
            UpdatedAt = now
        };
        owner.UpsertTerm(updated);
        selectedTermId = updated.Id;
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = message;
    }

    private void RenderDetail(TermConcept? term)
    {
        detailDirty = false;
        DirtyDot.IsVisible = false;
        if (term is null)
        {
            DetailTitle.Text = Ui.Text("选择一个术语");
            DetailSubhead.Text = Ui.Text("在中间列表中点击词条即可编辑与审核");
            DetailStatusPill.IsVisible = false;
            DetailBody.IsVisible = false;
            DetailActions.IsVisible = false;
            return;
        }

        suppressDetailEvents = true;
        DetailTitle.Text = term.PrimaryForm.Surface;
        string posLabel = AnalysisPosTags.FormatTag(term.PrimaryForm.NativePos ?? term.PrimaryForm.Upos, PosDisplayMode.Bilingual);
        DetailSubhead.Text = $"{term.Id}" + (string.IsNullOrEmpty(posLabel) ? "" : $" · {posLabel}");

        (IBrush fg, IBrush bg) = StatusColors(term.Status);
        DetailStatusPill.IsVisible = true;
        DetailStatusPill.Background = bg;
        DetailStatusText.Text = TermDisplay.StatusLabel(term.Status);
        DetailStatusText.Foreground = fg;

        DetailSurface.Text = term.PrimaryForm.Surface;
        DetailLemma.Text = term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface;
        DetailKindPicker.SelectedIndex = Math.Max(0, Array.IndexOf(AllKinds, term.Kind));
        DetailTranslation.Text = term.PreferredTranslation(targetLanguageCode) ?? "";
        DetailAliases.Text = string.Join(", ", term.PrimaryForm.SafeAliases);
        DetailDefinition.Text = term.Definition;
        DetailKiwiSync.IsChecked = term.Rule.SyncToKiwiUserDict;

        DetailOccurrences.Children.Clear();
        TermOccurrence[] visibleOccs = term.VisibleOccurrences(VisibleMaxPage);
        if (visibleOccs.Length == 0)
        {
            DetailOccurrences.Children.Add(new TextBlock { Text = Ui.Text("当前可见范围内暂无已定位例句。"), Classes = { "termMeta" } });
        }
        else
        {
            foreach (TermOccurrence occ in visibleOccs.Take(8))
            {
                var stack = new StackPanel { Spacing = 4 };
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                header.Children.Add(new TextBlock
                {
                    Text = Ui.Format($"第 {occ.Page + 1} 页"),
                    FontSize = 11.5,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = App.Brush("ReaderAccent"),
                    VerticalAlignment = VerticalAlignment.Center
                });
                if (navigateToPage is not null)
                {
                    int targetPage = occ.Page;
                    var jump = new Button { Content = Ui.Text("跳转定位 ↗"), Classes = { "tonal" }, FontSize = 10.5, Padding = new Thickness(9, 2) };
                    jump.Click += (_, _) => navigateToPage(targetPage);
                    Grid.SetColumn(jump, 1);
                    header.Children.Add(jump);
                }
                stack.Children.Add(header);
                stack.Children.Add(new SelectableTextBlock { Text = occ.Excerpt, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrWhiteSpace(occ.TranslationExcerpt))
                    stack.Children.Add(new TextBlock { Text = Ui.Text("译：") + occ.TranslationExcerpt, Classes = { "termMeta" }, TextWrapping = TextWrapping.Wrap });
                DetailOccurrences.Children.Add(new Border
                {
                    Classes = { "mdTonalCard" },
                    Padding = new Thickness(11, 8),
                    Child = stack
                });
            }
        }

        DetailEvidence.Children.Clear();
        foreach (TermEvidence ev in term.Evidence)
        {
            DetailEvidence.Children.Add(new Border
            {
                Classes = { "mdTonalCard" },
                Padding = new Thickness(11, 8),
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
        suppressDetailEvents = false;
    }

    private void DetailFieldChanged(object? sender, RoutedEventArgs e)
    {
        if (suppressDetailEvents)
            return;
        detailDirty = true;
        DirtyDot.IsVisible = true;
        StatusBarText.Text = Ui.Text("字段已修改，按 Ctrl+S 保存，或点击下方审核按钮直接保存生效。");
    }

    private void DetailTranslationKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        e.Handled = true;
        ApplyReview(TermStatus.Accepted, Ui.Text("已保存译名并确认该术语。"));
    }

    private TermConcept? BuildEditedConcept(TermStatus? nextStatus = null, string? reviewNote = null)
    {
        if (selectedTermId is null)
            return null;
        TermConcept? prior = owner.GetTerms().FirstOrDefault(t => t.Id == selectedTermId);
        if (prior is null)
            return null;

        string surface = string.IsNullOrWhiteSpace(DetailSurface.Text) ? prior.PrimaryForm.Surface : DetailSurface.Text.Trim();
        string lemma = string.IsNullOrWhiteSpace(DetailLemma.Text) ? surface : DetailLemma.Text.Trim();
        TermKind kind = AllKinds[Math.Clamp(DetailKindPicker.SelectedIndex, 0, AllKinds.Length - 1)];
        string translation = DetailTranslation.Text?.Trim() ?? "";
        string[] aliases = (DetailAliases.Text ?? "")
            .Split([',', '，', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        TermStatus status = nextStatus ?? prior.Status;

        List<TermLabel> labels = [.. prior.Labels.Where(l => !string.Equals(l.Language, targetLanguageCode, StringComparison.OrdinalIgnoreCase))];
        if (!string.IsNullOrWhiteSpace(translation))
            labels.Insert(0, new TermLabel(targetLanguageCode, translation, IsLocked: status == TermStatus.Locked));

        TermReview[] reviews = nextStatus is { } changed
            ? [.. prior.Reviews, new TermReview(changed, DateTimeOffset.UtcNow, reviewNote)]
            : prior.Reviews;

        return prior with
        {
            Kind = kind,
            Status = status,
            PrimaryForm = prior.PrimaryForm with { Surface = surface, Lemma = lemma, Aliases = aliases },
            Labels = [.. labels],
            Definition = DetailDefinition.Text?.Trim() ?? "",
            Rule = prior.Rule with { SyncToKiwiUserDict = DetailKiwiSync.IsChecked == true },
            Reviews = reviews,
            UpdatedAt = DateTimeOffset.UtcNow
        };
    }

    private void ApplyReview(TermStatus? nextStatus, string message)
    {
        if (BuildEditedConcept(nextStatus, message) is not { } updated)
            return;
        owner.UpsertTerm(updated);
        detailDirty = false;
        DirtyDot.IsVisible = false;
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = message;
    }

    private void SaveDetailClicked(object? sender, RoutedEventArgs e) => ApplyReview(null, Ui.Text("已保存术语字段修改。"));
    private void AcceptClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Accepted, Ui.Text("已确认该术语，将在辅助翻译、Pi Agent 与语言分析中生效。"));
    private void LockClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Locked, Ui.Text("已锁定译名，AI 翻译与语言分析将严格优先采用。"));
    private void NeedsContextClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.NeedsContext, Ui.Text("已标为「需上下文」，留待后续章节再审。"));
    private void RejectClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Rejected, Ui.Text("已排除为普通词，后续扫描不再重复提示。"));

    private void HandleWindowKeyDown(object? sender, KeyEventArgs e)
    {
        heldModifiers = e.KeyModifiers;
        RefreshShortcutBar();

        bool cmd = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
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
            case Key.A:
                e.Handled = true;
                AcceptClicked(this, new RoutedEventArgs());
                break;
            case Key.L:
                e.Handled = true;
                LockClicked(this, new RoutedEventArgs());
                break;
            case Key.X:
                e.Handled = true;
                RejectClicked(this, new RoutedEventArgs());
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
        selectedTermId = currentFiltered[nextIndex].Id;
        RefreshList();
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
        if (QuickSourceBox.IsKeyboardFocusWithin || QuickTranslationBox.IsKeyboardFocusWithin)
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

        TermModeText.Text = Ui.Text("术语审阅");
        BlenderShortcutBar.Populate(TermShortcutHints,
        [
            new("↑ / ↓", Ui.Text("切换词条")),
            new("A", Ui.Text("确认")),
            new("L", Ui.Text("锁定")),
            new("X", Ui.Text("排除")),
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
        TermConcept[] others = [.. owner.GetTerms(VisibleMaxPage).Where(t => t.Id != selectedTermId)];
        if (others.Length == 0)
        {
            StatusBarText.Text = Ui.Text("当前没有其他可合并的概念。");
            return;
        }
        var picker = new ComboBox
        {
            ItemsSource = others.Select(t => $"{t.PrimaryForm.Surface} ({t.Id})").ToArray(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" } };
        var ok = new Button { Content = Ui.Text("合并到目标概念"), Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Text("合并术语概念（合并为别名）"), picker, cancel, ok);
        cancel.Click += (_, _) => dialog.Close(-1);
        ok.Click += (_, _) => dialog.Close(picker.SelectedIndex);
        int chosen = await dialog.ShowDialog<int>(this);
        if (chosen < 0 || chosen >= others.Length)
            return;
        TermConcept target = others[chosen];
        if (owner.MergeTerms(target.Id, selectedTermId) is { } merged)
        {
            selectedTermId = merged.Id;
            RefreshList();
            onChanged?.Invoke();
            StatusBarText.Text = Ui.Format($"已合并至概念「{merged.PrimaryForm.Surface}」。");
        }
    }

    private void DeleteTermClicked(object? sender, RoutedEventArgs e)
    {
        if (selectedTermId is null)
            return;
        if (owner.DeleteTerm(selectedTermId))
        {
            selectedTermId = null;
            RefreshList();
            onChanged?.Invoke();
            StatusBarText.Text = Ui.Text("已删除该术语记录。");
        }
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
