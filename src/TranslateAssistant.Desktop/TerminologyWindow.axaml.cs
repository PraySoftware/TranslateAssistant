using Avalonia;
using Avalonia.Controls;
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

    private readonly DocumentSession owner = null!;
    private readonly AnalysisLanguage sourceLanguage;
    private readonly string targetLanguageCode = "zh";
    private readonly Action<int>? navigateToPage;
    private readonly Action? onChanged;

    private string statusFilter = "all";
    private string kindFilter = "all";
    private string? selectedTermId;
    private bool suppressDetailEvents;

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

        ProjectHeader.Text = $"{owner.State.OriginalName} · 项目术语库";
        LanguagePairBadge.Text = $"{sourceLanguage.DisplayName()} → {AnalysisLanguages.FromCode(targetLanguageCode).DisplayName()}";
        DetailKindPicker.ItemsSource = AllKinds.Select(TermDisplay.KindLabel).ToArray();
        UpdateSpoilerBanner();
        RefreshList();
    }

    private bool SpoilerSafe => SpoilerSafeToggle.IsChecked != false;
    private int CurrentPage => owner.State.CurrentPage;
    private int? VisibleMaxPage => SpoilerSafe ? CurrentPage : null;

    private void UpdateSpoilerBanner()
    {
        if (SpoilerSafe)
        {
            SpoilerHeadline.Text = $"防剧透模式 · 第 1–{CurrentPage + 1} 页";
            SpoilerHeadline.Foreground = App.Brush("ReaderSuccess");
            SpoilerDescription.Text = "仅展示当前页及之前出现的术语证据，不暴露后续章节内容。";
            ScanButton.Content = $"扫描第 1–{CurrentPage + 1} 页";
        }
        else
        {
            SpoilerHeadline.Text = $"全书范围 · 共 {owner.Document.PageCount} 页";
            SpoilerHeadline.Foreground = App.Brush("AnalysisOrange");
            SpoilerDescription.Text = "已解除防剧透限制：可能显示后续页中的人物、地点和剧情证据。";
            ScanButton.Content = "扫描全书范围";
        }
    }

    private void SpoilerToggleChanged(object? sender, RoutedEventArgs e)
    {
        if (owner is null)
            return;
        UpdateSpoilerBanner();
        RefreshList();
        StatusBarText.Text = SpoilerSafe
            ? $"已切换为防剧透模式（限定第 1–{CurrentPage + 1} 页）。"
            : "已切换为全书范围（可能包含后续页剧透）。";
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
        KindAllButton.Classes.Set("active", tag == "all");
        KindPersonButton.Classes.Set("active", tag == "Person");
        KindPlaceOrgButton.Classes.Set("active", tag == "PlaceOrg");
        KindWorldButton.Classes.Set("active", tag == "World");
        KindExprButton.Classes.Set("active", tag == "Expr");
        RefreshList();
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e) => RefreshList();

    private async void ScanClicked(object? sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false;
        StatusBarText.Text = "正在扫描当前可见范围的候选术语…";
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
            StatusBarText.Text = added > 0
                ? $"扫描完成，新增或更新 {added} 条候选术语（均需人工审核后生效）。"
                : "扫描完成，当前范围没有新的高频或专名候选。";
        }
        catch (Exception error)
        {
            StatusBarText.Text = "扫描失败：" + error.Message;
        }
        finally
        {
            ScanButton.IsEnabled = true;
        }
    }

    private async void NewTermClicked(object? sender, RoutedEventArgs e)
    {
        var sourceBox = new TextBox { Watermark = "源语词形 / lemma，例如：에린 或 빛", MaxLength = 120 };
        var transBox = new TextBox { Watermark = "项目译名（可留空稍后填写）", MaxLength = 120 };
        var form = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = "手动创建的术语会加入当前工程术语库（不会自动改写已有译文）。", TextWrapping = TextWrapping.Wrap },
                sourceBox,
                transBox
            }
        };
        var cancel = new Button { Content = "取消", Classes = { "secondary" } };
        var ok = new Button { Content = "创建", Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog("新建作品术语", form, cancel, ok);
        cancel.Click += (_, _) => dialog.Close(false);
        ok.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this) || string.IsNullOrWhiteSpace(sourceBox.Text))
            return;

        string surface = sourceBox.Text.Trim();
        string translation = transBox.Text?.Trim() ?? "";
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var concept = new TermConcept(
            Id: "term-" + Guid.NewGuid().ToString("N")[..8],
            Kind: TermKind.WorldConcept,
            Status: string.IsNullOrEmpty(translation) ? TermStatus.Candidate : TermStatus.Accepted,
            PrimaryForm: new TermForm(sourceLanguage.Code(), surface, surface),
            Labels: string.IsNullOrEmpty(translation) ? [] : [new TermLabel(targetLanguageCode, translation)],
            Occurrences: [],
            Evidence: [new TermEvidence("User", "由译者手动添加到项目术语库")],
            Reviews: [new TermReview(string.IsNullOrEmpty(translation) ? TermStatus.Candidate : TermStatus.Accepted, now, "手动创建")],
            Rule: new GlossaryRule(),
            Definition: "",
            CreatedAt: now,
            UpdatedAt: now);
        owner.UpsertTerm(concept);
        selectedTermId = concept.Id;
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = $"已创建术语「{surface}」。";
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "导入术语库 JSON",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON 术语库") { Patterns = ["*.json"] }]
            });
            if (files.Count == 0)
                return;
            await using Stream stream = await files[0].OpenReadAsync();
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            int count = owner.ImportTerminologyJson(ms.ToArray());
            RefreshList();
            onChanged?.Invoke();
            StatusBarText.Text = $"已导入 {count} 条术语记录。";
        }
        catch (Exception error)
        {
            StatusBarText.Text = "导入失败：" + error.Message;
        }
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "导出术语库 JSON",
                SuggestedFileName = Path.GetFileNameWithoutExtension(owner.State.OriginalName) + "-terminology",
                DefaultExtension = "json",
                FileTypeChoices = [new FilePickerFileType("JSON 术语库") { Patterns = ["*.json"] }],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            byte[] bytes = owner.ExportTerminologyJson();
            await using Stream stream = await file.OpenWriteAsync();
            await stream.WriteAsync(bytes);
            StatusBarText.Text = $"已导出术语库到 {file.Name}。";
        }
        catch (Exception error)
        {
            StatusBarText.Text = "导出失败：" + error.Message;
        }
    }

    private void RefreshList()
    {
        IReadOnlyList<TermConcept> visible = owner.GetTerms(VisibleMaxPage);
        CountAll.Text = visible.Count.ToString();
        CountCandidate.Text = visible.Count(t => t.Status == TermStatus.Candidate).ToString();
        CountConfirmed.Text = visible.Count(t => t.IsConfirmed).ToString();
        CountNeedsContext.Text = visible.Count(t => t.Status == TermStatus.NeedsContext).ToString();
        CountRejected.Text = visible.Count(t => t.Status == TermStatus.Rejected).ToString();

        string query = SearchBox.Text?.Trim() ?? "";
        var filtered = visible.Where(term => MatchesStatus(term) && MatchesKind(term) && MatchesQuery(term, query)).ToArray();

        CandidateList.Children.Clear();
        EmptyListHint.IsVisible = filtered.Length == 0;

        foreach (TermConcept term in filtered)
        {
            bool isSelected = term.Id == selectedTermId;
            CandidateList.Children.Add(BuildRow(term, isSelected));
        }

        TermConcept? selected = filtered.FirstOrDefault(t => t.Id == selectedTermId)
            ?? visible.FirstOrDefault(t => t.Id == selectedTermId)
            ?? filtered.FirstOrDefault();
        selectedTermId = selected?.Id;
        RenderDetail(selected);
    }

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
        "PlaceOrg" => term.Kind is TermKind.Place or TermKind.Organization,
        "World" => term.Kind is TermKind.WorldConcept or TermKind.Species or TermKind.Ability,
        "Expr" => term.Kind is TermKind.RoleTitle or TermKind.Item or TermKind.FixedExpression or TermKind.ControlledVocabulary,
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
        string pageInfo = occs.Length > 0 ? $"第 {occs[0].Page + 1} 页 · {occs.Length} 处" : "未统计出现位置";
        string translation = term.PreferredTranslation(targetLanguageCode) ?? "—";
        (IBrush fg, IBrush bg) = StatusColors(term.Status);

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("1.3*,1*,0.8*,Auto"), ColumnSpacing = 10 };
        var left = new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = term.PrimaryForm.Surface, FontSize = 15, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = $"lemma: {lemma} · {pageInfo}", Classes = { "termMeta" }, TextTrimming = TextTrimming.CharacterEllipsis }
            }
        };
        var transBlock = new TextBlock { Text = translation, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var kindBlock = new TextBlock
        {
            Text = TermDisplay.KindLabel(term.Kind),
            Foreground = App.Brush("AnalysisBlue"),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        var statusBadge = new Border
        {
            Classes = { "termPill" },
            Background = bg,
            BorderBrush = fg,
            Child = new TextBlock { Text = TermDisplay.StatusLabel(term.Status), Foreground = fg, FontSize = 11, FontWeight = FontWeight.SemiBold }
        };

        Grid.SetColumn(transBlock, 1);
        Grid.SetColumn(kindBlock, 2);
        Grid.SetColumn(statusBadge, 3);
        grid.Children.Add(left);
        grid.Children.Add(transBlock);
        grid.Children.Add(kindBlock);
        grid.Children.Add(statusBadge);

        var card = new Border { Classes = { "termCard" }, Child = grid, Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand) };
        card.Classes.Set("selected", selected);
        card.PointerPressed += (_, _) =>
        {
            selectedTermId = term.Id;
            RefreshList();
        };
        return card;
    }

    private void RenderDetail(TermConcept? term)
    {
        if (term is null)
        {
            DetailTitle.Text = "选择一个术语";
            DetailSubhead.Text = "在左侧列表中点击术语以审核与编辑";
            DetailStatusPill.IsVisible = false;
            DetailBody.IsVisible = false;
            DetailActions.IsVisible = false;
            return;
        }

        suppressDetailEvents = true;
        DetailTitle.Text = term.PrimaryForm.Surface;
        string posLabel = AnalysisPosTags.FormatTag(term.PrimaryForm.NativePos ?? term.PrimaryForm.Upos, PosDisplayMode.Bilingual);
        DetailSubhead.Text = $"ID: {term.Id} · lemma {term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface}" +
            (string.IsNullOrEmpty(posLabel) ? "" : $" · {posLabel}");

        (IBrush fg, IBrush bg) = StatusColors(term.Status);
        DetailStatusPill.IsVisible = true;
        DetailStatusPill.Background = bg;
        DetailStatusPill.BorderBrush = fg;
        DetailStatusText.Text = TermDisplay.StatusLabel(term.Status);
        DetailStatusText.Foreground = fg;

        DetailKindPicker.SelectedIndex = Math.Max(0, Array.IndexOf(AllKinds, term.Kind));
        DetailTranslation.Text = term.PreferredTranslation(targetLanguageCode) ?? "";
        DetailAliases.Text = string.Join(", ", term.PrimaryForm.SafeAliases);
        DetailDefinition.Text = term.Definition;
        DetailKiwiSync.IsChecked = term.Rule.SyncToKiwiUserDict;

        DetailOccurrences.Children.Clear();
        TermOccurrence[] visibleOccs = term.VisibleOccurrences(VisibleMaxPage);
        if (visibleOccs.Length == 0)
        {
            DetailOccurrences.Children.Add(new TextBlock { Text = "当前可见范围内暂无已定位例句。", Classes = { "termMeta" } });
        }
        else
        {
            foreach (TermOccurrence occ in visibleOccs.Take(8))
            {
                var stack = new StackPanel { Spacing = 3 };
                var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                header.Children.Add(new TextBlock { Text = $"第 {occ.Page + 1} 页", FontSize = 11, FontWeight = FontWeight.SemiBold, Foreground = App.Brush("ReaderAccent") });
                if (navigateToPage is not null)
                {
                    int targetPage = occ.Page;
                    var jump = new Button { Content = "跳转定位 ↗", Classes = { "quiet" }, FontSize = 10.5, Padding = new Thickness(6, 1) };
                    jump.Click += (_, _) => navigateToPage(targetPage);
                    Grid.SetColumn(jump, 1);
                    header.Children.Add(jump);
                }
                stack.Children.Add(header);
                stack.Children.Add(new SelectableTextBlock { Text = occ.Excerpt, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                if (!string.IsNullOrWhiteSpace(occ.TranslationExcerpt))
                    stack.Children.Add(new TextBlock { Text = "译：" + occ.TranslationExcerpt, Classes = { "termMeta" }, TextWrapping = TextWrapping.Wrap });
                DetailOccurrences.Children.Add(new Border
                {
                    Background = App.Brush("ReaderInset"),
                    BorderBrush = App.Brush("ReaderDivider"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(9, 6),
                    Child = stack
                });
            }
        }

        DetailEvidence.Children.Clear();
        foreach (TermEvidence ev in term.Evidence)
        {
            DetailEvidence.Children.Add(new Border
            {
                Background = App.Brush("ReaderInset"),
                BorderBrush = App.Brush("ReaderDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 6),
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
        StatusBarText.Text = "字段已编辑，点击「保存字段修改」或下方审核按钮以保存。";
    }

    private TermConcept? BuildEditedConcept(TermStatus? nextStatus = null, string? reviewNote = null)
    {
        if (selectedTermId is null)
            return null;
        TermConcept? prior = owner.GetTerms().FirstOrDefault(t => t.Id == selectedTermId);
        if (prior is null)
            return null;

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
            PrimaryForm = prior.PrimaryForm with { Aliases = aliases },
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
        RefreshList();
        onChanged?.Invoke();
        StatusBarText.Text = message;
    }

    private void SaveDetailClicked(object? sender, RoutedEventArgs e) => ApplyReview(null, "已保存术语字段修改。");
    private void AcceptClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Accepted, "已确认该术语，将在语言分析与对齐中提供参考。");
    private void LockClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Locked, "已锁定译名，将在分析与对齐中优先引用。");
    private void NeedsContextClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.NeedsContext, "已标为「需上下文」，留待后续章节再审。");
    private void RejectClicked(object? sender, RoutedEventArgs e) => ApplyReview(TermStatus.Rejected, "已排除为普通词，后续扫描将不再重复提示。");

    private async void MergeConceptClicked(object? sender, RoutedEventArgs e)
    {
        if (selectedTermId is null)
            return;
        TermConcept[] others = [.. owner.GetTerms(VisibleMaxPage).Where(t => t.Id != selectedTermId)];
        if (others.Length == 0)
        {
            StatusBarText.Text = "当前没有其他可合并的概念。";
            return;
        }
        var picker = new ComboBox
        {
            ItemsSource = others.Select(t => $"{t.PrimaryForm.Surface} ({t.Id})").ToArray(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var cancel = new Button { Content = "取消", Classes = { "secondary" } };
        var ok = new Button { Content = "合并到目标概念", Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog("合并术语概念（合并为别名）", picker, cancel, ok);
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
            StatusBarText.Text = $"已合并至概念「{merged.PrimaryForm.Surface}」。";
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
            StatusBarText.Text = "已删除该术语记录。";
        }
    }

    private static (IBrush Foreground, IBrush Background) StatusColors(TermStatus status) => status switch
    {
        TermStatus.Accepted => (App.Brush("ReaderSuccess"), App.Brush("ReaderSuccessFill")),
        TermStatus.Locked => (App.Brush("ReaderAccent"), App.Brush("ReaderSelected")),
        TermStatus.NeedsContext => (App.Brush("AnalysisOrange"), App.Brush("AnalysisOrangeFill")),
        TermStatus.Rejected or TermStatus.Deprecated => (App.Brush("ReaderError"), App.Brush("ReaderErrorFill")),
        _ => (App.Brush("AnalysisAmber"), App.Brush("AnalysisAmberFill"))
    };
}
