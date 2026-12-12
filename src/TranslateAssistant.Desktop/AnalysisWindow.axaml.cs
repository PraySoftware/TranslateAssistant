using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Desktop;

public sealed partial class AnalysisWindow : Window
{
    private static readonly AnalysisLanguage[] Languages =
    [
        AnalysisLanguage.Chinese, AnalysisLanguage.Japanese, AnalysisLanguage.English, AnalysisLanguage.Korean
    ];

    private readonly DocumentSession owner = null!;
    private readonly string sentenceId = "";
    private readonly Func<string> apiKey = () => "";
    private readonly Action<string>? openDictionary;
    private readonly Action<AnalysisLanguage, string>? openTerminology;
    private readonly ICjkNlpSegmenter? cjkNlp;
    private readonly LexiconPackProvider dictionaries = null!;
    private readonly AnalysisCache cache = AnalysisCache.Default();
    private PosDisplayMode posDisplayMode = PosDisplayMode.Bilingual;
    private AnalysisDocument? document;
    private string? selectedConstituentId;
    private readonly HashSet<string> selectedTokenIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> selectedTargetTokenIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> lockedSenses = new(StringComparer.Ordinal);
    private string? lastSourceText;
    private const int TokenRenderLimit = 240;
    private bool showAllSourceTokens;
    private bool showAllTargetTokens;
    private double uiScale = 1;
    private AnalysisDocument? previousDocument;
    private AnalysisSyntaxTree? alternativeTree;
    private bool showingAlternative;
    private bool generatingAlternative;
    private CancellationTokenSource? alternativeJob;
    private AnalysisCoordinator? currentCoordinator;
    private string? selectedAlignmentId;
    private string? selectedAlternativeId;
    private CancellationTokenSource? job;
    private int generation;
    private int sentencePage;
    private bool sentenceConfirmed;
    private string? targetText;
    private string[] contextBefore = [];
    private string[] contextAfter = [];
    private bool suppressSelection;
    private bool useGlossary = true;
    private bool contextOpen;
    private bool started;
    private bool closed;

    public AnalysisWindow() => InitializeComponent();

    public AnalysisWindow(DocumentSession owner, string sentenceId, AnalysisLanguage initialLanguage,
        AnalysisLanguage initialTargetLanguage, Func<string> apiKey, LexiconPackProvider dictionaries,
        Action<string>? openDictionary = null, ICjkNlpSegmenter? cjkNlp = null,
        Action<AnalysisLanguage, string>? openTerminology = null, bool initialUseGlossary = true) : this()
    {
        this.owner = owner;
        this.sentenceId = sentenceId;
        this.apiKey = apiKey;
        this.dictionaries = dictionaries;
        this.openDictionary = openDictionary;
        this.openTerminology = openTerminology;
        this.cjkNlp = cjkNlp;
        useGlossary = initialUseGlossary;
        suppressSelection = true;
        LanguageChoice.ItemsSource = new[] { Ui.Text("中文"), Ui.Text("日文"), Ui.Text("英文"), Ui.Text("韩文") };
        LanguageChoice.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, initialLanguage));
        TargetLanguageChoice.ItemsSource = new[] { Ui.Text("中文"), Ui.Text("日文"), Ui.Text("英文"), Ui.Text("韩文") };
        TargetLanguageChoice.SelectedIndex = Math.Max(0, Array.IndexOf(Languages, initialTargetLanguage));
        PosDisplayChoice.ItemsSource = new[] { Ui.Text("词性：双语"), Ui.Text("词性：中文"), Ui.Text("词性：缩写") };
        PosDisplayChoice.SelectedIndex = 0;
        GlossaryToggle.IsChecked = useGlossary;
        UpdateGlossaryChip();
        PopulateLegendTags();
        string cmd = OperatingSystem.IsMacOS() ? "⌘" : "Ctrl";
        BlenderShortcutBar.Populate(AnalysisShortcutHints,
        [
            new("", Ui.Text("点击词块联动"), BlenderHintKind.MouseLeft),
            new($"{cmd}+/+/-", Ui.Text("缩放")),
            new($"{cmd}+0", Ui.Text("重置")),
            new("Esc", Ui.Text("关闭"))
        ]);
        suppressSelection = false;
        ScaleHost.LayoutTransform = new ScaleTransform(uiScale, uiScale);
        Loaded += OnLoaded;
        Closed += OnClosed;
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) &&
                e.Key is Key.OemPlus or Key.Add or Key.OemMinus or Key.Subtract or Key.D0 or Key.NumPad0)
            {
                e.Handled = true;
                if (e.Key is Key.D0 or Key.NumPad0)
                    SetScale(1);
                else if (e.Key is Key.OemPlus or Key.Add)
                    SetScale(uiScale + .1);
                else
                    SetScale(uiScale - .1);
                return;
            }
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            Close();
        };
    }

    private void SetScale(double value)
    {
        uiScale = Math.Clamp(Math.Round(value, 2), .8, 1.4);
        ScaleHost.LayoutTransform = new ScaleTransform(uiScale, uiScale);
        StatusText.Text = Ui.Format($"界面缩放 {uiScale:P0}。按 Ctrl+0 恢复。");
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (started)
            return;
        started = true;
        _ = AnalyzeAsync();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        closed = true;
        job?.Cancel();
        alternativeJob?.Cancel();
        (cjkNlp as IDisposable)?.Dispose();
    }

    private AnalysisConstituent[] ActiveConstituents =>
        showingAlternative && alternativeTree is not null ? alternativeTree.Constituents : document?.Constituents ?? [];

    private AnalysisDependency[] ActiveDependencies =>
        showingAlternative && alternativeTree is not null ? alternativeTree.Dependencies : document?.Dependencies ?? [];

    private AnalysisLanguage SelectedLanguage =>
        Languages[Math.Clamp(LanguageChoice.SelectedIndex, 0, Languages.Length - 1)];

    private AnalysisLanguage SelectedTargetLanguage =>
        Languages[Math.Clamp(TargetLanguageChoice.SelectedIndex, 0, Languages.Length - 1)];

    private void AnalyzeClicked(object? sender, RoutedEventArgs e) => _ = AnalyzeAsync(refresh: document is not null);

    private async void AlternativeClicked(object? sender, RoutedEventArgs e) =>
        await ToggleAlternativeAsync();

    private async Task ToggleAlternativeAsync()
    {
        if (document is null || closed)
            return;
        if (alternativeTree is not null)
        {
            showingAlternative = !showingAlternative;
            Views.SelectedItem = AnalysisDefaultView();
            RenderTree();
            RenderDependencies();
            RenderInspector();
            UpdateAlternativeButton();
            StatusText.Text = showingAlternative
                ? Ui.Text("正在显示备选树；主分析没有被改写。")
                : Ui.Text("已恢复主句法树。");
            return;
        }
        if (generatingAlternative || currentCoordinator is null)
            return;
        generatingAlternative = true;
        alternativeJob = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        UpdateAlternativeButton();
        StatusText.Text = Ui.Text("正在生成第二棵候选句法树…");
        try
        {
            AnalysisSyntaxTree? tree = await currentCoordinator.GenerateAlternativeTreeAsync(document,
                alternativeJob.Token);
            if (tree is null)
            {
                StatusText.Text = Ui.Text("模型没有给出可靠的第二棵句法树。");
                return;
            }
            alternativeTree = tree;
            showingAlternative = true;
            Views.SelectedItem = SyntaxView;
            RenderTree();
            RenderDependencies();
            RenderInspector();
            StatusText.Text = Ui.Format($"已生成备选树：{tree.Label}。主分析没有被改写。");
        }
        catch (OperationCanceledException) when (closed || alternativeJob.IsCancellationRequested)
        {
            StatusText.Text = Ui.Text("已取消生成备选树。");
        }
        catch (Exception error)
        {
            ShowError(Ui.Text("生成备选树失败：") + error.Message);
        }
        finally
        {
            generatingAlternative = false;
            alternativeJob?.Dispose();
            alternativeJob = null;
            UpdateAlternativeButton();
        }
    }

    private void UpdateAlternativeButton()
    {
        bool hasTokens = document is { Tokens.Length: > 0 };
        AlternativeButton.IsVisible = hasTokens;
        AlternativeButton.IsEnabled = hasTokens && !generatingAlternative && currentCoordinator is not null;
        AlternativeButton.Content = alternativeTree is null
            ? Ui.Text("生成备选树")
            : showingAlternative ? Ui.Text("恢复主树") : Ui.Text("查看备选树");
    }

    private void CancelClicked(object? sender, RoutedEventArgs e)
    {
        StatusText.Text = Ui.Text("正在停止…");
        job?.Cancel();
    }

    private void ContextToggleClicked(object? sender, RoutedEventArgs e)
    {
        contextOpen = !contextOpen;
        ContextList.IsVisible = contextOpen;
        ContextToggle.Content = contextOpen ? Ui.Text("▾ 收起上下文") : Ui.Text("▸ 查看上下文");
    }

    private void LegendToggleClicked(object? sender, RoutedEventArgs e)
    {
        LegendCard.IsVisible = !LegendCard.IsVisible;
        LegendToggle.Content = LegendCard.IsVisible ? Ui.Text("收起图例") : Ui.Text("图例");
    }

    private void PosDisplayChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (PosDisplayChoice is null || suppressSelection)
            return;
        posDisplayMode = PosDisplayChoice.SelectedIndex switch
        {
            1 => PosDisplayMode.Chinese,
            2 => PosDisplayMode.Abbreviation,
            _ => PosDisplayMode.Bilingual
        };
        if (document is not null)
        {
            RenderMorphology();
            RenderInspector();
        }
    }

    private void GlossaryToggleClicked(object? sender, RoutedEventArgs e)
    {
        useGlossary = GlossaryToggle.IsChecked == true;
        UpdateGlossaryChip();
        if (document is not null && job is null)
            StatusText.Text = useGlossary
                ? Ui.Text("已启用项目术语表，点击「重新分析」即可生效。")
                : Ui.Text("已停用项目术语表，点击「重新分析」即可生效。");
    }

    private void UpdateGlossaryChip()
    {
        if (owner is null)
            return;
        int zeroBasedPage = sentencePage > 0 ? sentencePage - 1 : owner.State.CurrentPage;
        int count = owner.GetActiveAnalysisTermHints(zeroBasedPage, SelectedTargetLanguage.Code(), spoilerSafe: true).Count;
        GlossaryToggle.Content = useGlossary
            ? (count > 0 ? Ui.Format($"术语表 · {count}") : Ui.Text("术语表 · 开"))
            : Ui.Text("术语表 · 关");
    }

    private void TerminologyClicked(object? sender, RoutedEventArgs e)
    {
        if (document is not null)
        {
            // Discover non-authoritative candidates from current analysis without auto-accepting them.
            IReadOnlyList<TermConcept> extracted = TerminologyScanner.ExtractFromAnalysis(
                document, Math.Max(0, sentencePage - 1), sentenceId, SelectedTargetLanguage.Code());
            IReadOnlyList<TermConcept> existing = owner.GetTerms();
            var existingKeys = existing.Select(t => t.PrimaryForm.Lemma ?? t.PrimaryForm.Surface)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            TermConcept[] fresh = [.. extracted.Where(item => !existingKeys.Contains(item.PrimaryForm.Lemma ?? item.PrimaryForm.Surface))];
            if (fresh.Length > 0)
                owner.UpsertTerms(fresh);
        }
        openTerminology?.Invoke(SelectedLanguage, SelectedTargetLanguage.Code());
    }

    private void PopulateLegendTags()
    {
        LegendTags.Children.Clear();
        foreach ((string label, string upos) in new[]
                 {
                     (Ui.Text("名词"), "NOUN"), (Ui.Text("动词"), "VERB"), (Ui.Text("形容词"), "ADJ"), (Ui.Text("副词"), "ADV"),
                     (Ui.Text("代词"), "PRON"), (Ui.Text("助词/介词"), "ADP"), (Ui.Text("连词"), "CCONJ"), (Ui.Text("标点"), "PUNCT")
                 })
            LegendTags.Children.Add(TagLabel(label, PosClass(upos)));
    }

    private void LanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LanguageChoice is null || suppressSelection || document is null)
            return;
        StatusText.Text = Ui.Format($"源语言已改为{SelectedLanguage.DisplayName()}，点击「重新分析」。");
    }

    private void TargetLanguageChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (TargetLanguageChoice is null || suppressSelection || document is null)
            return;
        StatusText.Text = Ui.Format($"目标语言已改为{SelectedTargetLanguage.DisplayName()}，点击「重新分析」。");
    }

    private async Task AnalyzeAsync(bool refresh = false)
    {
        if (closed || job is not null)
            return;
        string key = apiKey();
        if (string.IsNullOrWhiteSpace(key))
        {
            ShowError(Ui.Text("请先在设置 → DeepSeek 辅助中填写 API 密钥。"));
            return;
        }

        AgentProjectSnapshot snapshot;
        try
        {
            snapshot = owner.CreateAgentSnapshot();
        }
        catch (Exception error)
        {
            ShowError(Ui.Text("无法读取当前工程：") + error.Message);
            return;
        }

        int index = -1;
        for (int i = 0; i < snapshot.Sentences.Count; i++)
            if (snapshot.Sentences[i].Id == sentenceId)
            {
                index = i;
                break;
            }
        if (index < 0)
        {
            ShowError(Ui.Text("这句话已经变化或被删除，请从主窗口重新打开语言分析。"));
            return;
        }

        AgentSentence sentence = snapshot.Sentences[index];
        string source = sentence.Original;
        if (string.IsNullOrWhiteSpace(source))
        {
            ShowError(Ui.Text("这句没有可分析的原文。"));
            return;
        }

        sentencePage = sentence.Page;
        sentenceConfirmed = sentence.Confirmed;
        targetText = string.IsNullOrWhiteSpace(sentence.Translation) ? null : sentence.Translation;
        contextBefore = Context(snapshot, index, -1);
        contextAfter = Context(snapshot, index, 1);
        if (lastSourceText is not null && lastSourceText != source)
            lockedSenses.Clear();
        lastSourceText = source;
        int zeroBasedPage = Math.Max(0, sentencePage - 1);
        IReadOnlyList<AnalysisTermHint> projectTerms = useGlossary
            ? owner.GetActiveAnalysisTermHints(zeroBasedPage, SelectedTargetLanguage.Code(), spoilerSafe: true)
            : [];
        IReadOnlyList<string> kiwiWords = useGlossary
            ? owner.GetKiwiUserWords(zeroBasedPage, spoilerSafe: true)
            : [];
        UpdateGlossaryChip();
        if (cjkNlp is CjkNlpSegmenter localSegmenter)
            localSegmenter.UserWords = kiwiWords;
        var request = new AnalysisRequest(sentenceId, SelectedLanguage, SelectedTargetLanguage.Code(), source,
            targetText, contextBefore, contextAfter,
            lockedSenses.Count == 0 ? null : new Dictionary<string, string>(lockedSenses, StringComparer.Ordinal),
            previousDocument)
        {
            Refresh = refresh,
            ProjectTerms = projectTerms,
            KiwiUserWords = kiwiWords
        };

        int current = ++generation;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        job?.Cancel();
        alternativeJob?.Cancel();
        alternativeTree = null;
        showingAlternative = false;
        currentCoordinator = null;
        job = cancellation;
        SetBusy(true);
        ErrorText.IsVisible = false;
        CacheStatus.Text = "";
        StageStatusText.Text = "";
        StatusText.Text = Ui.Text("正在准备语言分析…");
        RenderContext();
        using var trace = App.Log.Begin("语言分析", "分析句子", $"工程 {owner.DiagnosticId} · 第 {sentencePage} 页 · {request.Language}");

        try
        {
            var model = new DeepSeekAnalysisModel(key);
            var dictionary = new SqliteAnalysisDictionarySource(async (language, progress, token) =>
                await dictionaries.EnsureAsync(language, progress, token));
            var coordinator = new AnalysisCoordinator(model, dictionary, cache, cjkNlp);
            currentCoordinator = coordinator;
            var progress = new Progress<AnalysisProgress>(item =>
            {
                if (current == generation && !closed)
                    StatusText.Text = item.Message;
            });
            AnalysisOutcome outcome = await coordinator.AnalyzeAsync(request, progress, cancellation.Token);
            if (current != generation || closed)
                return;

            AgentProjectSnapshot latest;
            try
            {
                latest = owner.CreateAgentSnapshot();
            }
            catch (Exception error)
            {
                trace.Fail(error, "校验当前句子");
                ShowError(Ui.Text("分析完成，但无法校验当前句子：") + error.Message);
                return;
            }
            int latestIndex = -1;
            for (int i = 0; i < latest.Sentences.Count; i++)
                if (latest.Sentences[i].Id == sentenceId)
                {
                    latestIndex = i;
                    break;
                }
            if (latestIndex < 0 || latest.Sentences[latestIndex].Original != request.SourceText ||
                (string.IsNullOrWhiteSpace(latest.Sentences[latestIndex].Translation) ? null :
                    latest.Sentences[latestIndex].Translation) != request.TargetText ||
                !Context(latest, latestIndex, -1).SequenceEqual(contextBefore) ||
                !Context(latest, latestIndex, 1).SequenceEqual(contextAfter))
            {
                trace.Warn("原文、译文或上下文已变化，结果已丢弃");
                StatusText.Text = Ui.Text("原文、译文或上下文已变化，本次结果已丢弃，请重新分析。");
                return;
            }
            Apply(outcome, latest.Sentences[latestIndex]);
            string[] syntaxIssues = [.. outcome.Document.Diagnostics.Where(item =>
                item.Code is "syntax_empty" or "syntax_rejected" or "syntax_failed" or "syntax_coverage")
                .Select(item => item.Code).Distinct()];
            if (syntaxIssues.Length > 0)
                trace.Warn($"成分树分析未完整完成（{string.Join(", ", syntaxIssues)}）");
            else
                trace.Complete();
        }
        catch (OperationCanceledException)
        {
            if (current == generation && !closed)
                StatusText.Text = Ui.Text("分析已停止。");
        }
        catch (AnalysisException error)
        {
            trace.Fail(error);
            if (current == generation && !closed)
                ShowError(error.Message);
        }
        catch (Exception error)
        {
            trace.Fail(error);
            if (current == generation && !closed)
                ShowError(Ui.Text("语言分析失败：") + error.Message);
        }
        finally
        {
            cancellation.Dispose();
            if (ReferenceEquals(job, cancellation))
                job = null;
            if (current == generation && !closed)
                SetBusy(false);
        }
    }

    private void Apply(AnalysisOutcome outcome, AgentSentence sentence)
    {
        bool firstResult = document is null;
        document = outcome.Document;
        previousDocument = document;
        alternativeTree = null;
        showingAlternative = false;
        UpdateAlternativeButton();
        showAllSourceTokens = false;
        showAllTargetTokens = false;
        sentencePage = sentence.Page;
        sentenceConfirmed = sentence.Confirmed;
        selectedTokenIds.Clear();
        selectedTargetTokenIds.Clear();
        selectedAlignmentId = null;
        selectedAlternativeId = null;
        selectedConstituentId = null;
        SentenceMeta.Text = Ui.Format($"第 {sentencePage + 1} 页 · {(sentenceConfirmed ? Ui.Text("原文已确认") : Ui.Text("OCR 原文"))}");
        TargetLabel.Text = targetText is null ? Ui.Text("译文（未确认，不参与分析）") : Ui.Text("译文（已确认）");
        RenderTargetTokens();
        CacheStatus.Text = outcome.FromCache ? Ui.Text("缓存结果") : "";
        StatusText.Text = document.Diagnostics.Any(item => item.Code == "lock_conflict")
            ? Ui.Text("分析完成，但有锁定义项无法重定位，请查看检查器。")
            : document.StageStatus.Values.Any(status => status is AnalysisStageStatus.Partial or AnalysisStageStatus.Error)
                ? Ui.Text("分析部分完成。")
                : outcome.FromCache ? Ui.Text("已读取缓存的分析结果。") : Ui.Text("分析完成。");
        StageStatusText.Text = FormatStages(document);
        ViewStatus.Text = Ui.Format($"{document.Tokens.Length} 词块 · {ActiveConstituents.Length} 成分 · ") +
            Ui.Format($"{ActiveDependencies.Length} 依存 · {document.TranslationAlignments.Length} 对齐") +
            (showingAlternative ? Ui.Text(" · 备选树") : "");
        ErrorText.IsVisible = false;
        RenderContext();
        RenderOcrSuggestions();
        RenderSource();
        RenderTree();
        RenderMorphology();
        RenderDependencies();
        RenderSemantics();
        RenderRhetoric();
        RenderAlignment();
        if (firstResult && Views.SelectedItem == SyntaxView && ActiveConstituents.Length == 0)
            Views.SelectedItem = AnalysisDefaultView();
        AnalysisToken? first = document.Tokens.FirstOrDefault(token => token.Upos != "PUNCT") ??
            document.Tokens.FirstOrDefault();
        if (first is not null)
            selectedTokenIds.Add(first.Id);
        RenderSelection();
        RenderInspector();
        AnalyzeButton.Content = Ui.Text("重新分析");
        SetBusy(false);
    }

    private void SetBusy(bool busy)
    {
        Progress.IsVisible = busy;
        CancelButton.IsVisible = busy;
        AnalyzeButton.IsEnabled = !busy;
        LanguageChoice.IsEnabled = !busy;
        TargetLanguageChoice.IsEnabled = !busy;
        if (busy)
            AnalyzeButton.Content = Ui.Text("分析中…");
        else if (document is not null)
            AnalyzeButton.Content = Ui.Text("重新分析");
        else
            AnalyzeButton.Content = Ui.Text("开始分析");
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
        StatusText.Text = Ui.Text("分析未完成。");
        SetBusy(false);
    }

    private void RenderContext()
    {
        ContextList.Children.Clear();
        var lines = contextBefore.Select((text, i) => Ui.Format($"上文 {i + 1}：{text}"))
            .Concat(contextAfter.Select((text, i) => Ui.Format($"下文 {i + 1}：{text}"))).ToArray();
        ContextToggle.IsVisible = lines.Length > 0;
        ContextToggle.Content = contextOpen ? Ui.Text("▾ 收起上下文") : Ui.Text("▸ 查看上下文");
        ContextList.IsVisible = contextOpen && lines.Length > 0;
        foreach (string line in lines)
            ContextList.Children.Add(new TextBlock
            {
                Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 11,
                Classes = { "analysisMuted" }
            });
    }

    private void RenderSource()
    {
        SourceTokens.Children.Clear();
        if (document is null)
            return;
        int cursor = 0;
        bool truncated = !showAllSourceTokens && document.Tokens.Length > TokenRenderLimit;
        IEnumerable<AnalysisToken> visibleTokens = truncated
            ? document.Tokens.Take(TokenRenderLimit) : document.Tokens;
        foreach (AnalysisToken token in visibleTokens)
        {
            if (token.Span.Start > cursor)
                SourceTokens.Children.Add(new TextBlock
                {
                    Text = VisibleWhitespace(document.SourceText[cursor..token.Span.Start]),
                    TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 15
                });
            var chip = new Button
            {
                Content = new TextBlock
                {
                    Text = token.Surface,
                    Foreground = PosBrush(token.Upos),
                    Classes = { "tokenText", PosClass(token.Upos) }
                },
                Background = PosFillBrush(token.Upos),
                BorderBrush = PosBrush(token.Upos),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(3, 1),
                Classes = { "analysisToken" },
                Tag = token.Id
            };
            chip.Classes.Add(PosClass(token.Upos));
            if (selectedTokenIds.Contains(token.Id))
            {
                chip.Classes.Add("selected");
                chip.BorderBrush = App.Brush("ReaderAccent");
                chip.BorderThickness = new Thickness(2);
            }
            ToolTip.SetTip(chip, $"{token.Lemma} · {PosLabel(token.Upos)}");
            chip.Click += (_, _) => SelectToken(token.Id);
            SourceTokens.Children.Add(chip);
            cursor = token.Span.End;
        }
        if (!truncated && cursor < document.SourceText.Length)
            SourceTokens.Children.Add(new TextBlock
            {
                Text = VisibleWhitespace(document.SourceText[cursor..]), TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center, FontSize = 15
            });
        if (truncated)
        {
            int hidden = document.Tokens.Length - TokenRenderLimit;
            var more = new Button
            {
                Content = Ui.Format($"显示其余 {hidden} 个词块（长句分页）"),
                Classes = { "analysisAction" },
                Margin = new Thickness(0, 4, 0, 0)
            };
            more.Click += (_, _) =>
            {
                showAllSourceTokens = true;
                RenderSource();
            };
            SourceTokens.Children.Add(more);
        }
    }

    private static string VisibleWhitespace(string text) => text.Replace(' ', '\u00A0');

    private void RenderTargetTokens()
    {
        TargetTokens.Children.Clear();
        if (document is null || document.TargetTokens.Length == 0)
        {
            TargetText.Text = targetText ?? "—";
            TargetText.IsVisible = true;
            AlignmentHint.Text = targetText is null ? Ui.Text("仅使用已确认译文") : "";
            return;
        }

        TargetText.IsVisible = false;
        AlignmentHint.Text = document.TranslationAlignments.Length > 0
            ? Ui.Format($"{document.TranslationAlignments.Length} 条对齐") : Ui.Text("已分词");
        string source = document.TargetText ?? "";
        int cursor = 0;
        bool truncated = !showAllTargetTokens && document.TargetTokens.Length > TokenRenderLimit;
        IEnumerable<AnalysisToken> visibleTokens = truncated
            ? document.TargetTokens.Take(TokenRenderLimit) : document.TargetTokens;
        foreach (AnalysisToken token in visibleTokens)
        {
            if (token.Span.Start > cursor)
                TargetTokens.Children.Add(new TextBlock
                {
                    Text = VisibleWhitespace(source[cursor..token.Span.Start]), FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center
                });
            var chip = new Button
            {
                Content = token.Surface, Classes = { "analysisToken", "target" }, Tag = token.Id
            };
            if (selectedTargetTokenIds.Contains(token.Id))
                chip.Classes.Add("selected");
            ToolTip.SetTip(chip, token.Upos == "X" ? token.Lemma : $"{token.Lemma} · {token.Upos}");
            chip.Click += (_, _) => SelectTargetToken(token.Id);
            TargetTokens.Children.Add(chip);
            cursor = token.Span.End;
        }
        if (!truncated && cursor < source.Length)
            TargetTokens.Children.Add(new TextBlock
            {
                Text = VisibleWhitespace(source[cursor..]), FontSize = 15,
                VerticalAlignment = VerticalAlignment.Center
            });
        if (truncated)
        {
            int hidden = document.TargetTokens.Length - TokenRenderLimit;
            var more = new Button
            {
                Content = Ui.Format($"显示其余 {hidden} 个译文词块"),
                Classes = { "analysisAction" },
                Margin = new Thickness(0, 4, 0, 0)
            };
            more.Click += (_, _) =>
            {
                showAllTargetTokens = true;
                RenderTargetTokens();
            };
            TargetTokens.Children.Add(more);
        }
    }

    private void RenderOcrSuggestions()
    {
        OcrSuggestionList.Children.Clear();
        if (document is null || document.OcrSuggestions.Length == 0)
        {
            OcrSuggestionCard.IsVisible = false;
            return;
        }
        OcrSuggestionCard.IsVisible = true;
        OcrSuggestionList.Children.Add(new TextBlock
        {
            Text = Ui.Text("OCR 疑似异常建议（仅提示，不自动修改原文）"),
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = App.Brush("AnalysisAmber")
        });
        foreach (AnalysisOcrSuggestion suggestion in document.OcrSuggestions)
        {
            OcrSuggestionList.Children.Add(new TextBlock
            {
                Text = Ui.Format($"「{suggestion.Original}」 → 建议「{suggestion.Suggested}」"),
                FontSize = 12,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrWhiteSpace(suggestion.Reason))
                OcrSuggestionList.Children.Add(new TextBlock
                {
                    Text = suggestion.Reason,
                    FontSize = 11,
                    Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });
        }
    }

    private void RenderMorphology()
    {
        MorphologyList.Children.Clear();
        if (document is null)
            return;

        if (!string.IsNullOrWhiteSpace(document.LocalNlpVersion))
        {
            string scoreHint = document.LocalNlpScore is { } score
                ? Ui.Format($" · Kiwi 原始分 {score:F2}（非校准概率）")
                : "";
            MorphologyList.Children.Add(new Border
            {
                Background = App.Brush("ReaderInset"),
                BorderBrush = App.Brush("ReaderDivider"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 6),
                Child = new TextBlock
                {
                    Text = Ui.Format($"四层词法分析 · 来源：{document.LocalNlpVersion}{scoreHint}"),
                    FontSize = 11,
                    Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        if (document.GrammarPatterns.Length > 0)
        {
            MorphologyList.Children.Add(new TextBlock { Text = Ui.Text("语法构式与词汇重组"), Classes = { "analysisSection" } });
            foreach (AnalysisGrammarPattern pattern in document.GrammarPatterns)
            {
                var stack = new StackPanel { Spacing = 3 };
                var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                head.Children.Add(TagLabel(pattern.Category, "colorIndigo"));
                head.Children.Add(new TextBlock
                {
                    Text = pattern.Pattern,
                    FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center
                });
                stack.Children.Add(head);
                stack.Children.Add(new TextBlock
                {
                    Text = pattern.Description,
                    FontSize = 11.5,
                    Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });
                var card = BuildCard(stack, pattern.TokenIds.Any(id => selectedTokenIds.Contains(id)));
                card.PointerPressed += (_, e) =>
                {
                    SelectTokens(pattern.TokenIds);
                    e.Handled = true;
                };
                MorphologyList.Children.Add(card);
            }
        }

        MorphologyList.Children.Add(new TextBlock { Text = Ui.Text("表面语节 → 词素 → 词汇层"), Classes = { "analysisSection" } });
        foreach (AnalysisToken token in document.Tokens)
        {
            var content = new StackPanel { Spacing = 5 };
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            head.Children.Add(new TextBlock
            {
                Text = token.Surface,
                FontSize = 15,
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            string formattedPos = AnalysisPosTags.FormatTokenPos(token, posDisplayMode);
            var pos = TagLabel(formattedPos, PosClass(token.Upos));
            ToolTip.SetTip(pos, token.Xpos is { Length: > 0 } ? $"{token.Xpos} / UPOS: {token.Upos}" : token.Upos);
            Grid.SetColumn(pos, 1);
            head.Children.Add(pos);
            content.Children.Add(head);

            content.Children.Add(new TextBlock
            {
                Text = Ui.Format($"词汇原形 (Lemma)：{token.Lemma}") + (token.Xpos is { Length: > 0 } xpos ? Ui.Format($"  ·  原生标签：{xpos}") : ""),
                FontSize = 11.5,
                Classes = { "analysisMuted" },
                TextWrapping = TextWrapping.Wrap
            });

            if (Features(token) is { Length: > 0 } features)
                content.Children.Add(new TextBlock
                {
                    Text = features,
                    FontSize = 11,
                    Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });

            AnalysisMorpheme[] tokenMorphemes = [.. document.Morphemes.Where(item => item.ParentTokenId == token.Id)];
            if (tokenMorphemes.Length > 0)
            {
                var table = new StackPanel { Spacing = 3, Margin = new Thickness(0, 2, 0, 0) };
                foreach (AnalysisMorpheme morpheme in tokenMorphemes)
                {
                    var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), ColumnSpacing = 8 };
                    row.Children.Add(new TextBlock
                    {
                        Text = morpheme.Form,
                        FontWeight = FontWeight.SemiBold,
                        FontSize = 12,
                        Foreground = App.Brush("AnalysisGreen")
                    });
                    var tagText = new TextBlock
                    {
                        Text = AnalysisPosTags.FormatTag(morpheme.Kind, posDisplayMode),
                        FontSize = 11.5,
                        Foreground = App.Brush("AnalysisBlue")
                    };
                    Grid.SetColumn(tagText, 1);
                    row.Children.Add(tagText);
                    var meaningText = new TextBlock
                    {
                        Text = !string.IsNullOrWhiteSpace(morpheme.Meaning)
                            ? morpheme.Meaning
                            : AnalysisPosTags.Lookup(morpheme.Kind)?.ChineseName ?? MappingLabel(morpheme.Mapping),
                        FontSize = 11,
                        Classes = { "analysisMuted" },
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    Grid.SetColumn(meaningText, 2);
                    row.Children.Add(meaningText);
                    if (!string.IsNullOrWhiteSpace(morpheme.LexicalForm))
                    {
                        var lexText = new TextBlock
                        {
                            Text = morpheme.LexicalForm,
                            FontSize = 11,
                            Foreground = App.Brush("ReaderSecondaryInk")
                        };
                        Grid.SetColumn(lexText, 3);
                        row.Children.Add(lexText);
                    }
                    table.Children.Add(row);
                }
                content.Children.Add(new Border
                {
                    Background = App.Brush("ReaderInset"),
                    BorderBrush = App.Brush("ReaderDivider"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(8, 5),
                    Child = table
                });
            }

            var card = new Border { Classes = { "analysisCard" }, Child = content };
            if (selectedTokenIds.Contains(token.Id))
                card.Classes.Add("selected");
            card.PointerPressed += (_, e) =>
            {
                SelectToken(token.Id);
                e.Handled = true;
            };
            MorphologyList.Children.Add(card);
        }
    }

    private TabItem AnalysisDefaultView() => ActiveConstituents.Length > 0 ? SyntaxView :
        ActiveDependencies.Length > 0 ? DependencyView : MorphologyView;

    private void RenderTree()
    {
        SyntaxCanvas.Children.Clear();
        AnalysisConstituent[] constituents = ActiveConstituents;
        if (constituents.Length == 0)
        {
            SyntaxCanvas.IsVisible = false;
            AnalysisDiagnostic? failure = document?.Diagnostics.FirstOrDefault(item => item.Code is "syntax_rejected" or "syntax_failed");
            string message = document is null ? "" : failure is not null ? Ui.Text(failure.Message) : Ui.Text("模型没有给出成分树。");
            SyntaxMessage.Text = document is null ? "" : message + " " + (ActiveDependencies.Length > 0
                ? Ui.Text("可查看依存关系，或生成备选树。")
                : Ui.Text("可查看词法结果，或生成备选树。"));
            return;
        }

        var byId = constituents.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var childIds = constituents.SelectMany(item => item.ChildIds).ToHashSet(StringComparer.Ordinal);
        var roots = constituents.Where(item => !childIds.Contains(item.Id)).ToArray();
        const double nodeWidth = 190;
        const double nodeHeight = 64;
        const double horizontalGap = 18;
        const double verticalGap = 56;
        var positions = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
        double cursor = 0;
        double maxDepth = 0;

        (double Left, double Right) Place(AnalysisConstituent node, int depth)
        {
            maxDepth = Math.Max(maxDepth, depth);
            double x;
            if (node.ChildIds.Length == 0)
            {
                x = cursor;
                cursor += nodeWidth + horizontalGap;
            }
            else
            {
                var spans = new List<(double Left, double Right)>();
                foreach (string childId in node.ChildIds)
                    if (byId.TryGetValue(childId, out AnalysisConstituent? child))
                        spans.Add(Place(child, depth + 1));
                x = spans.Count == 0
                    ? cursor
                    : ((spans.Min(item => item.Left) + spans.Max(item => item.Right)) / 2) - (nodeWidth / 2);
            }
            positions[node.Id] = (x, depth * (nodeHeight + verticalGap));
            return (x, x + nodeWidth);
        }

        foreach (AnalysisConstituent root in roots)
        {
            Place(root, 0);
            cursor += horizontalGap * 2;
        }
        if (positions.Count == 0)
        {
            SyntaxCanvas.IsVisible = false;
            return;
        }

        foreach (AnalysisConstituent parent in constituents)
        {
            if (!positions.TryGetValue(parent.Id, out var parentPoint))
                continue;
            foreach (string childId in parent.ChildIds)
            {
                if (!byId.TryGetValue(childId, out AnalysisConstituent? child) ||
                    !positions.TryGetValue(child.Id, out var childPoint))
                    continue;
                SyntaxCanvas.Children.Add(new Avalonia.Controls.Shapes.Line
                {
                    StartPoint = new Point(parentPoint.X + (nodeWidth / 2), parentPoint.Y + nodeHeight),
                    EndPoint = new Point(childPoint.X + (nodeWidth / 2), childPoint.Y),
                    Stroke = App.Brush("ReaderDivider"),
                    StrokeThickness = 1.5
                });
            }
        }

        foreach (AnalysisConstituent constituent in constituents)
        {
            if (!positions.TryGetValue(constituent.Id, out var point))
                continue;
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock
            {
                Text = $"{constituent.Category} · {constituent.Function}", FontWeight = FontWeight.SemiBold,
                FontSize = 12, TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock
            {
                Text = Snippet(constituent.TokenIds), FontSize = 10, TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "analysisMuted" }
            });
            var card = BuildCard(content, constituent.Id == selectedConstituentId);
            card.Width = nodeWidth;
            card.Height = nodeHeight;
            card.Padding = new Thickness(8, 6);
            Canvas.SetLeft(card, point.X);
            Canvas.SetTop(card, point.Y);
            card.PointerPressed += (_, e) =>
            {
                SelectConstituent(constituent);
                e.Handled = true;
            };
            SyntaxCanvas.Children.Add(card);
        }

        SyntaxCanvas.Width = Math.Max(SyntaxCanvas.Bounds.Width, cursor + 20);
        SyntaxCanvas.Height = (maxDepth + 1) * (nodeHeight + verticalGap) + 20;
        SyntaxCanvas.IsVisible = true;
        string[] warnings = document?.Diagnostics.Where(item => item.Code == "syntax_coverage")
            .Select(item => item.Message).ToArray() ?? [];
        SyntaxMessage.Text = (showingAlternative && alternativeTree is not null
            ? Ui.Format($"备选树：{alternativeTree.Label}")
            : warnings.Length == 0 ? "" : string.Join(" ", warnings)) +
            (cursor > 760 ? Ui.Text("  树较宽，可横向滚动查看完整结构。") : "");
    }

    private void RenderDependencies()
    {
        DependencyList.Children.Clear();
        if (document is null)
        {
            DependencyMessage.Text = "";
            return;
        }
        AnalysisDependency[] activeDependencies = ActiveDependencies;
        if (activeDependencies.Length == 0)
        {
            DependencyMessage.Text = Ui.Text("模型没有给出可靠的依存关系；可以查看句法树。");
            return;
        }

        var byId = document.Tokens.ToDictionary(token => token.Id, StringComparer.Ordinal);
        var dependents = activeDependencies.Select(item => item.DependentId).ToHashSet(StringComparer.Ordinal);
        string[] roots = [.. byId.Keys.Where(id => !dependents.Contains(id))];
        DependencyMessage.Text = showingAlternative
            ? Ui.Format($"备选树 · {activeDependencies.Length} 条依存关系；主分析未被改写。")
            : Ui.Format($"{activeDependencies.Length} 条依存关系；箭头方向为头词 → 从属词，点击行定位词块。");
        foreach (string rootId in roots)
        {
            if (!byId.TryGetValue(rootId, out AnalysisToken? root))
                continue;
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(TagLabel(Ui.Text("根"), "colorGray"));
            content.Children.Add(new TextBlock
            {
                Text = $"{root.Surface} · {root.Lemma}", FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            var card = BuildCard(content, selectedTokenIds.Contains(root.Id));
            card.PointerPressed += (_, e) =>
            {
                SelectTokens([root.Id]);
                e.Handled = true;
            };
            DependencyList.Children.Add(card);
        }
        foreach (AnalysisDependency dependency in activeDependencies)
        {
            if (!byId.TryGetValue(dependency.HeadId, out AnalysisToken? head) ||
                !byId.TryGetValue(dependency.DependentId, out AnalysisToken? dependent))
                continue;
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(new TextBlock
            {
                Text = $"{head.Surface} → {dependent.Surface}", FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(TagLabel(dependency.Relation, DependencyKind(dependency.Relation)));
            if (dependency.Explanation is { Length: > 0 } explanation)
                content.Children.Add(new TextBlock
                {
                    Text = explanation, FontSize = 11, Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap
                });
            bool selected = selectedTokenIds.Contains(head.Id) && selectedTokenIds.Contains(dependent.Id);
            var card = BuildCard(content, selected);
            card.PointerPressed += (_, e) =>
            {
                SelectTokens([head.Id, dependent.Id]);
                e.Handled = true;
            };
            DependencyList.Children.Add(card);
        }
        string[] warnings = [.. document.Diagnostics
            .Where(item => item.Code is "dependency_coverage" or "dependency_rejected")
            .Select(item => item.Message)];
        if (warnings.Length > 0)
            DependencyMessage.Text += " " + string.Join(" ", warnings);
    }

    private void RenderSemantics()
    {
        SemanticsList.Children.Clear();
        if (document is null)
            return;
        foreach (AnalysisSemanticFrame frame in document.SemanticFrames)
        {
            var content = new StackPanel { Spacing = 5 };
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
            head.Children.Add(new TextBlock
            {
                Text = Snippet(frame.PredicateTokenIds), FontWeight = FontWeight.SemiBold, FontSize = 15,
                TextWrapping = TextWrapping.Wrap
            });
            var id = new TextBlock
            {
                Text = frame.Id, FontSize = 10, Classes = { "analysisMuted" }, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(id, 1);
            head.Children.Add(id);
            content.Children.Add(head);
            if (frame.Description is { Length: > 0 } description)
                content.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            foreach (AnalysisParticipant participant in frame.Participants)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
                row.Children.Add(TagLabel(participant.Role, RoleKind(participant.Role)));
                var value = new TextBlock
                {
                    Text = participant.Implicit ? Ui.Text("（省略）") + (participant.Description is { Length: > 0 } d ? " · " + d : "")
                        : Snippet(participant.TokenIds),
                    TextWrapping = TextWrapping.Wrap, FontSize = 12
                };
                Grid.SetColumn(value, 1);
                row.Children.Add(value);
                content.Children.Add(row);
            }
            string[] frameTokens = [.. frame.PredicateTokenIds,
                .. frame.Participants.SelectMany(participant => participant.TokenIds)];
            bool selected = frameTokens.Any(id => selectedTokenIds.Contains(id));
            var card = BuildCard(content, selected);
            card.PointerPressed += (_, e) =>
            {
                if (frameTokens.Length > 0)
                    SelectTokens(frameTokens);
                e.Handled = true;
            };
            SemanticsList.Children.Add(card);
        }

        if (document.SemanticRelations.Length > 0)
        {
            SemanticsList.Children.Add(new TextBlock { Text = Ui.Text("框架关系"), Classes = { "analysisSection" } });
            foreach (AnalysisSemanticRelation relation in document.SemanticRelations)
            {
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(TagLabel(relation.Type, "colorIndigo"));
                content.Children.Add(new TextBlock
                {
                    Text = $"{relation.FromFrameId} → {relation.ToFrameId}", FontWeight = FontWeight.SemiBold
                });
                if (relation.Description is { Length: > 0 } description)
                    content.Children.Add(new TextBlock
                    {
                        Text = description, FontSize = 11, Classes = { "analysisMuted" },
                        TextWrapping = TextWrapping.Wrap
                    });
                var card = BuildCard(content, false);
                card.PointerPressed += (_, e) =>
                {
                    if (relation.EvidenceTokenIds.Length > 0)
                        SelectTokens(relation.EvidenceTokenIds);
                    e.Handled = true;
                };
                SemanticsList.Children.Add(card);
            }
        }
        if (document.SemanticFrames.Length == 0 && document.SemanticRelations.Length == 0)
            AddViewMuted(SemanticsList, Ui.Text("模型没有给出可靠的语义框架。"));
    }

    private void RenderRhetoric()
    {
        RhetoricList.Children.Clear();
        if (document is null)
        {
            RhetoricMessage.Text = "";
            return;
        }
        if (document.RhetoricalDevices.Length == 0)
        {
            RhetoricMessage.Text = Ui.Text("这句话没有发现需要特别提示的修辞手段。");
            return;
        }
        RhetoricMessage.Text = Ui.Format($"{document.RhetoricalDevices.Length} 处修辞；点击证据定位原文。");
        foreach (AnalysisRhetoricalDevice device in document.RhetoricalDevices)
        {
            var content = new StackPanel { Spacing = 5 };
            content.Children.Add(TagLabel(device.Type, RhetoricKind(device.Type)));
            content.Children.Add(new TextBlock
            {
                Text = Snippet(device.EvidenceTokenIds), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
            });
            if (device.Description is { Length: > 0 } description)
                content.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            if (device.TranslationImpact is { Length: > 0 } impact)
                content.Children.Add(new TextBlock
                {
                    Text = Ui.Text("翻译影响：") + impact, FontSize = 11, Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });
            var card = BuildCard(content, device.EvidenceTokenIds.Any(id => selectedTokenIds.Contains(id)));
            card.PointerPressed += (_, e) =>
            {
                SelectTokens(device.EvidenceTokenIds);
                e.Handled = true;
            };
            RhetoricList.Children.Add(card);
        }
    }

    private void RenderAlignment()
    {
        AlignmentList.Children.Clear();
        if (document is null)
        {
            AlignmentMessage.Text = "";
            return;
        }
        if (targetText is null)
        {
            AlignmentMessage.Text = Ui.Text("只使用已确认译文；先在主窗口确认译文，再重新分析。");
            return;
        }
        if (document.TranslationAlignments.Length == 0)
        {
            AlignmentMessage.Text = Ui.Text("模型没有给出可靠的原译文对齐；可查看原文、译文和词法证据。");
            return;
        }

        AlignmentMessage.Text = Ui.Format($"{document.TranslationAlignments.Length} 条对齐；原文和译文都可点击定位。");
        foreach (AnalysisAlignment alignment in document.TranslationAlignments)
        {
            var content = new StackPanel { Spacing = 4 };
            var line = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), ColumnSpacing = 6 };
            string emptySourceLabel = alignment.Type == AnalysisAlignmentType.PunctuationAdjustment ? Ui.Text("（标点调整）") : Ui.Text("（增译）");
            string emptyTargetLabel = alignment.Type == AnalysisAlignmentType.PunctuationAdjustment ? Ui.Text("（标点调整）") : Ui.Text("（省译）");
            line.Children.Add(new TextBlock
            {
                Text = Snippet(alignment.SourceTokenIds) is { Length: > 0 } source ? source : emptySourceLabel,
                TextWrapping = TextWrapping.Wrap, FontSize = 12
            });
            var arrow = new TextBlock
            {
                Text = "→", VerticalAlignment = VerticalAlignment.Center, Classes = { "analysisMuted" }
            };
            Grid.SetColumn(arrow, 1);
            line.Children.Add(arrow);
            var target = new TextBlock
            {
                Text = TargetSnippet(alignment.TargetTokenIds) is { Length: > 0 } text ? text : emptyTargetLabel,
                TextWrapping = TextWrapping.Wrap, FontSize = 12
            };
            Grid.SetColumn(target, 2);
            line.Children.Add(target);
            content.Children.Add(line);
            var badges = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 5, LineSpacing = 3 };
            badges.Children.Add(TagLabel(AlignmentLabel(alignment.Type), AlignmentKind(alignment.Type)));
            if (!string.IsNullOrWhiteSpace(alignment.TermLabel))
                badges.Children.Add(TagLabel(Ui.Text("术语 · ") + alignment.TermLabel, "colorIndigo"));
            content.Children.Add(badges);
            if (alignment.Description is { Length: > 0 } description)
                content.Children.Add(new TextBlock
                {
                    Text = description, FontSize = 11, Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });
            bool selected = alignment.Id == selectedAlignmentId ||
                alignment.SourceTokenIds.Any(id => selectedTokenIds.Contains(id)) ||
                alignment.TargetTokenIds.Any(id => selectedTargetTokenIds.Contains(id));
            var card = BuildCard(content, selected);
            card.PointerPressed += (_, e) =>
            {
                SelectTokens(alignment.SourceTokenIds, alignment.TargetTokenIds, alignment.Id);
                e.Handled = true;
            };
            AlignmentList.Children.Add(card);
        }
    }

    private void AddViewMuted(StackPanel parent, string text) =>
        parent.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "analysisMuted" }
        });

    private void SelectTokens(IEnumerable<string> sourceIds, IEnumerable<string>? targetIds = null,
        string? alignmentId = null)
    {
        selectedTokenIds.Clear();
        selectedTokenIds.UnionWith(sourceIds);
        selectedTargetTokenIds.Clear();
        if (targetIds is not null)
            selectedTargetTokenIds.UnionWith(targetIds);
        selectedConstituentId = null;
        selectedAlignmentId = alignmentId;
        RenderSelection();
        RenderInspector();
    }

    private string TargetSnippet(IReadOnlyList<string> tokenIds)
    {
        if (document?.TargetText is not { } text || tokenIds.Count == 0)
            return "";
        var ids = tokenIds.ToHashSet(StringComparer.Ordinal);
        var tokens = document.TargetTokens.Where(token => ids.Contains(token.Id)).ToArray();
        if (tokens.Length == 0)
            return "";
        int start = tokens.Min(token => token.Span.Start);
        int end = tokens.Max(token => token.Span.End);
        string snippet = text[start..end].Replace('\n', ' ').Replace('\r', ' ');
        return snippet.Length <= 80 ? snippet : snippet[..80] + "…";
    }

    private static string AlignmentLabel(string type) => AnalysisPosTags.FormatAlignmentType(type);

    private void ToggleLock(string tokenId, string senseId)
    {
        if (lockedSenses.TryGetValue(tokenId, out string? existing) && existing == senseId)
        {
            lockedSenses.Remove(tokenId);
            StatusText.Text = Ui.Text("已取消该义项锁定；重新分析后会采用模型结果。");
        }
        else
        {
            lockedSenses[tokenId] = senseId;
            StatusText.Text = Ui.Text("已锁定义项；重新分析时会保留，无法重定位时显示冲突。");
        }
        previousDocument = null;
        RenderInspector();
    }

    private void SelectToken(string tokenId)
    {        if (document is null || document.Tokens.All(token => token.Id != tokenId))
            return;
        selectedTokenIds.Clear();
        selectedTokenIds.Add(tokenId);
        selectedTargetTokenIds.Clear();
        selectedAlignmentId = null;
        selectedConstituentId = null;
        RenderSelection();
        RenderInspector();
    }

    private void SelectTargetToken(string tokenId)
    {
        if (document is null || document.TargetTokens.All(token => token.Id != tokenId))
            return;
        selectedTargetTokenIds.Clear();
        selectedTargetTokenIds.Add(tokenId);
        selectedTokenIds.Clear();
        selectedAlignmentId = null;
        selectedConstituentId = null;
        RenderSelection();
        RenderInspector();
    }

    private void SelectConstituent(AnalysisConstituent constituent)
    {
        selectedTokenIds.Clear();
        selectedTokenIds.UnionWith(constituent.TokenIds);
        selectedTargetTokenIds.Clear();
        selectedAlignmentId = null;
        selectedConstituentId = constituent.Id;
        RenderSelection();
        RenderInspector();
    }

    private void RenderSelection()
    {
        if (document is null)
            return;
        RenderSource();
        RenderTargetTokens();
        RenderMorphology();
        RenderDependencies();
        RenderSemantics();
        RenderRhetoric();
        RenderAlignment();
        RenderTree();
    }

    private void SetInspectorHeader(string title, string subtitle, string? badge = null, string? badgeKind = null,
        AnalysisWordMeaning? meaning = null)
    {
        InspectorHeader.Children.Clear();
        if (meaning is not null)
        {
            var (label, color) = meaning.Source switch
            {
                MeaningSource.Locked => (Ui.Text("已锁定义项"), "colorIndigo"),
                MeaningSource.Selected => (Ui.Text("词典命中"), "colorGreen"),
                MeaningSource.Candidate => (Ui.Text("词典候选"), "colorGray"),
                MeaningSource.Ambiguous => (Ui.Text("歧义"), "colorAmber"),
                MeaningSource.Phrase => (Ui.Text("词组"), "colorTeal"),
                MeaningSource.Morpheme => (Ui.Text("词素义"), "colorGray"),
                _ => (Ui.Text("语境义"), "colorBlue")
            };
            var firstRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8,
                Margin = new Thickness(0, 0, 0, 4) };
            var text = new TextBlock
            {
                Text = meaning.Text, FontSize = 18, FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.Wrap, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(text, meaning.Text);
            var source = TagLabel(label, color);
            source.VerticalAlignment = VerticalAlignment.Top;
            source.Margin = new Thickness(0, 3, 0, 0);
            Grid.SetColumn(source, 1);
            firstRow.Children.Add(text);
            firstRow.Children.Add(source);
            InspectorHeader.Children.Add(firstRow);
        }
        var top = new WrapPanel { ItemSpacing = 8, LineSpacing = 3 };
        top.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = meaning is null ? 19 : 15,
            FontWeight = FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(badge))
        {
            var tag = TagLabel(badge, badgeKind ?? "colorGray");
            tag.VerticalAlignment = VerticalAlignment.Center;
            if (tag is Border { Child: TextBlock labelText })
                labelText.TextWrapping = TextWrapping.Wrap;
            top.Children.Add(tag);
        }
        InspectorHeader.Children.Add(top);
        if (!string.IsNullOrWhiteSpace(subtitle))
            InspectorHeader.Children.Add(new TextBlock
            {
                Text = subtitle,
                FontSize = 11.5,
                Classes = { "analysisMuted" },
                TextWrapping = TextWrapping.Wrap
            });
    }

    private void RenderInspector()
    {
        Inspector.Children.Clear();
        InspectorHeader.Children.Clear();
        if (document is null)
        {
            SetInspectorHeader(Ui.Text("检查器"), Ui.Text("点击「开始分析」查看分词、词义与词典证据。"));
            return;
        }
        AnalysisToken? selectedTarget = document.TargetTokens.FirstOrDefault(token =>
            selectedTargetTokenIds.Contains(token.Id));
        if (selectedTarget is not null)
        {
            SetInspectorHeader(
                selectedTarget.Surface,
                selectedTarget.Upos == "X"
                    ? Ui.Text("译文词块")
                    : Ui.Format($"译文词块 · 原形 {selectedTarget.Lemma} · {AnalysisPosTags.FormatTag(selectedTarget.Upos, posDisplayMode)}"),
                Ui.Text("译文"), "colorBlue");
            AnalysisAlignment[] targetAlignments = [.. document.TranslationAlignments
                .Where(item => item.TargetTokenIds.Contains(selectedTarget.Id))];
            AddSection(Ui.Text("对齐"));
            if (targetAlignments.Length == 0)
                AddMuted(Ui.Text("没有包含这个译文词块的对齐。"));
            foreach (AnalysisAlignment alignment in targetAlignments)
            {
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(TagLabel(AlignmentLabel(alignment.Type), AlignmentKind(alignment.Type)));
                content.Children.Add(new TextBlock
                {
                    Text = $"{Snippet(alignment.SourceTokenIds)} → {TargetSnippet(alignment.TargetTokenIds)}",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12
                });
                if (alignment.Description is { Length: > 0 } description)
                    content.Children.Add(new TextBlock
                    {
                        Text = description, FontSize = 11, Classes = { "analysisMuted" },
                        TextWrapping = TextWrapping.Wrap
                    });
                var card = AddCard(content, alignment.Id == selectedAlignmentId);
                card.PointerPressed += (_, e) =>
                {
                    SelectTokens(alignment.SourceTokenIds, alignment.TargetTokenIds, alignment.Id);
                    e.Handled = true;
                };
            }
            AddExpander(Ui.Text("阶段状态"), FormatStages(document), false);
            return;
        }
        if (selectedConstituentId is { } constituentId &&
            ActiveConstituents.FirstOrDefault(item => item.Id == constituentId) is { } constituent)
        {
            SetInspectorHeader(constituent.Category, constituent.Function, Ui.Text("句法成分"), "colorIndigo");
            AddSection(Ui.Text("包含词块"));
            AddCard(new TextBlock { Text = Snippet(constituent.TokenIds), TextWrapping = TextWrapping.Wrap });
            if (constituent.Description is { Length: > 0 } description)
            {
                AddSection(Ui.Text("说明"));
                AddMuted(description);
            }
            AddSection(Ui.Text("提示"));
            AddMuted(Ui.Text("点击原文词块可查看词典候选与语境义。"));
            return;
        }

        AnalysisToken? selected = document.Tokens.FirstOrDefault(token => selectedTokenIds.Contains(token.Id));
        if (selected is null)
        {
            SetInspectorHeader(Ui.Text("检查器"), Ui.Text("点击原文词块或句法节点查看证据。"));
            return;
        }

        AnalysisMorpheme[] morphemes = [.. document.Morphemes.Where(item => item.ParentTokenId == selected.Id)];
        AnalysisLexicalUnit[] units = [.. document.LexicalUnits.Where(item => item.TokenIds.Contains(selected.Id))];
        AnalysisDictionaryCandidate[] candidates = [.. document.DictionaryCandidates
            .Where(candidate => candidate.TokenIds.Contains(selected.Id))];
        lockedSenses.TryGetValue(selected.Id, out string? lockedSenseId);
        var headerMeaning = AnalysisWordMeaning.Choose(units, candidates, morphemes, lockedSenseId);
        string posSummary = AnalysisPosTags.FormatTokenPos(selected, posDisplayMode);
        SetInspectorHeader(
            selected.Surface,
            Ui.Format($"原形 {selected.Lemma} · 位置 [{selected.Span.Start}, {selected.Span.End})"),
            posSummary, PosClass(selected.Upos), headerMeaning);

        // Bilingual POS tag explanation card (Kiwi / Sejong + UPOS)
        IReadOnlyList<PosTagInfo> posInfos = AnalysisPosTags.LookupCompound(selected.Xpos);
        if (posInfos.Count == 0 && AnalysisPosTags.Lookup(selected.Upos) is { } uposInfo)
            posInfos = [uposInfo];
        if (posInfos.Count > 0)
        {
            AddSection(Ui.Text("词性说明（POS ≠ 实体/术语确认）"));
            foreach (PosTagInfo info in posInfos)
            {
                var box = new StackPanel { Spacing = 3 };
                box.Children.Add(new TextBlock
                {
                    Text = $"{info.Tag} · {info.ChineseName}（{info.EnglishName}）",
                    FontWeight = FontWeight.SemiBold,
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });
                box.Children.Add(new TextBlock
                {
                    Text = info.Description,
                    FontSize = 11.5,
                    Classes = { "analysisMuted" },
                    TextWrapping = TextWrapping.Wrap
                });
                if (!string.IsNullOrWhiteSpace(info.Examples))
                    box.Children.Add(new TextBlock
                    {
                        Text = Ui.Text("例：") + info.Examples,
                        FontSize = 11,
                        Classes = { "analysisMuted" },
                        TextWrapping = TextWrapping.Wrap
                    });
                if (!string.IsNullOrWhiteSpace(info.Caution))
                    box.Children.Add(new Border
                    {
                        Background = App.Brush("AnalysisAmberFill"),
                        BorderBrush = App.Brush("AnalysisAmber"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(7, 4),
                        Margin = new Thickness(0, 2, 0, 0),
                        Child = new TextBlock
                        {
                            Text = info.Caution,
                            FontSize = 11,
                            Foreground = App.Brush("AnalysisAmber"),
                            TextWrapping = TextWrapping.Wrap
                        }
                    });
                AddCard(box);
            }
        }

        // Project Terminology Section (strictly separate from POS!)
        RenderInspectorTerminology(selected);

        if (Features(selected) is { Length: > 0 } features)
        {
            AddSection(Ui.Text("词形特征"));
            AddMuted(features);
        }

        if (morphemes.Length > 0)
        {
            AddSection(Ui.Text("词素与词汇重组"));
            foreach (AnalysisMorpheme morpheme in morphemes)
                AddCard(new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = $"{morpheme.Form} · {AnalysisPosTags.FormatTag(morpheme.Kind, posDisplayMode)}" +
                                (string.IsNullOrWhiteSpace(morpheme.LexicalForm) ? "" : $" → {morpheme.LexicalForm}"),
                            FontWeight = FontWeight.SemiBold,
                            TextWrapping = TextWrapping.Wrap
                        },
                        new TextBlock
                        {
                            Text = $"{MappingLabel(morpheme.Mapping)}" +
                                (morpheme.Meaning is { Length: > 0 } meaning ? $" · {meaning}" : ""),
                            FontSize = 11, Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap
                        }
                    }
                });
        }

        AnalysisGroup[] groups = [.. document.Groups.Where(item => item.TokenIds.Contains(selected.Id))];
        if (groups.Length > 0)
        {
            AddSection(Ui.Text("词组"));
            foreach (AnalysisGroup group in groups)
                AddCard(new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = $"{group.Kind} · {group.Label}", FontWeight = FontWeight.SemiBold },
                        new TextBlock
                        {
                            Text = Snippet(group.TokenIds), FontSize = 11, Classes = { "analysisMuted" },
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                });
        }

        AddSection(Ui.Text("语境义"));
        if (units.Length == 0)
            AddMuted(Ui.Text("模型没有给出这一词块的词义分析。"));
        foreach (AnalysisLexicalUnit unit in units)
        {
            var content = new StackPanel { Spacing = 4 };
            content.Children.Add(SourceTag(unit.State));
            content.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(unit.ContextualMeaning) ? Ui.Text("（未给出语境义）") : unit.ContextualMeaning,
                TextWrapping = TextWrapping.Wrap, FontSize = 13
            });
            if (unit.Rationale is { Length: > 0 } rationale)
                content.Children.Add(new TextBlock
                {
                    Text = rationale, FontSize = 11, Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap
                });
            string[] chosen = [.. document.DictionaryCandidates
                .Where(candidate => unit.SelectedSenseIds.Contains(candidate.SenseId))
                .Select(candidate => $"{candidate.Lemma}：{candidate.Gloss}")];
            if (chosen.Length > 0)
                content.Children.Add(new TextBlock
                {
                    Text = Ui.Text("已选义项：") + string.Join("；", chosen), FontSize = 11, TextWrapping = TextWrapping.Wrap
                });
            if (unit.SelectedSenseIds.FirstOrDefault() is { } selectedSense)
            {
                string lockToken = unit.TokenIds.Contains(selected.Id) ? selected.Id : unit.TokenIds[0];
                bool locked = lockedSenses.TryGetValue(lockToken, out string? lockedSense) &&
                    lockedSense == selectedSense;
                var lockButton = new Button
                {
                    Content = locked ? Ui.Text("取消锁定义项") : Ui.Text("锁定义项"),
                    Classes = { "analysisAction" }
                };
                lockButton.Click += (_, e) =>
                {
                    ToggleLock(lockToken, selectedSense);
                    e.Handled = true;
                };
                content.Children.Add(lockButton);
            }
            AddCard(content);
        }

        AddSection(Ui.Text("词典候选"));
        if (candidates.Length == 0)
        {
            AddMuted(document.DictionaryStatus switch
            {
                AnalysisDictionaryStatus.Unsupported => Ui.Text("当前没有可用的词典，只能查看 AI 推断。"),
                AnalysisDictionaryStatus.Error => Ui.Text("词典查询失败，可以重新分析。"),
                AnalysisDictionaryStatus.NotFound => Ui.Text("当前词块没有词典候选；全句也没有命中词典义项。"),
                _ when document.DictionaryCandidates.Length > 0 =>
                    Ui.Format($"当前词块没有词典候选；全句有 {document.DictionaryCandidates.Length} 条候选，可能属于其他词块。"),
                _ => Ui.Text("没有词典候选。")
            });
        }
        foreach (AnalysisDictionaryCandidate candidate in candidates)
        {
            string[] selectedBy = [.. units.Where(unit => unit.SelectedSenseIds.Contains(candidate.SenseId))
                .Select(unit => unit.Id)];
            var content = new StackPanel { Spacing = 3 };
            content.Children.Add(new TextBlock
            {
                Text = candidate.Lemma + (candidate.Reading is { Length: > 0 } reading ? $" · {reading}" : ""),
                FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap
            });
            content.Children.Add(new TextBlock { Text = candidate.Gloss, TextWrapping = TextWrapping.Wrap, FontSize = 12 });
            content.Children.Add(new TextBlock
            {
                Text = $"{candidate.SourceName} · {candidate.License} · {candidate.SenseId}" +
                    (selectedBy.Length > 0 ? Ui.Text(" · 已选") : ""),
                FontSize = 10, Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap
            });
            if (candidate.TokenIds.FirstOrDefault() is { } lockToken)
            {
                bool locked = lockedSenses.TryGetValue(lockToken, out string? lockedSense) &&
                    lockedSense == candidate.SenseId;
                var lockButton = new Button
                {
                    Content = locked ? Ui.Text("已锁定义项") : Ui.Text("锁定此义项"),
                    Classes = { "analysisAction" }
                };
                lockButton.Click += (_, e) =>
                {
                    ToggleLock(lockToken, candidate.SenseId);
                    e.Handled = true;
                };
                content.Children.Add(lockButton);
            }
            if (openDictionary is not null)
            {
                var dictionaryButton = new Button
                {
                    Content = Ui.Text("在主词典查看"),
                    Classes = { "analysisAction" }
                };
                dictionaryButton.Click += (_, e) =>
                {
                    openDictionary(candidate.Lemma);
                    e.Handled = true;
                };
                content.Children.Add(dictionaryButton);
            }
            var card = AddCard(content, selectedBy.Length > 0);
            card.PointerPressed += (_, e) =>
            {
                if (candidate.TokenIds.FirstOrDefault() is { } tokenId)
                    SelectToken(tokenId);
                e.Handled = true;
            };
        }

        AnalysisDependency[] selectedDependencies = [.. ActiveDependencies
            .Where(item => item.HeadId == selected.Id || item.DependentId == selected.Id)];
        if (selectedDependencies.Length > 0)
        {
            AddSection(Ui.Text("依存"));
            foreach (AnalysisDependency dependency in selectedDependencies)
            {
                AnalysisToken? head = document.Tokens.FirstOrDefault(token => token.Id == dependency.HeadId);
                AnalysisToken? dependent = document.Tokens.FirstOrDefault(token => token.Id == dependency.DependentId);
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(TagLabel(dependency.Relation, DependencyKind(dependency.Relation)));
                content.Children.Add(new TextBlock
                {
                    Text = $"{head?.Surface ?? dependency.HeadId} → {dependent?.Surface ?? dependency.DependentId}",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12
                });
                if (dependency.Explanation is { Length: > 0 } explanation)
                    content.Children.Add(new TextBlock
                    {
                        Text = explanation, FontSize = 11, Classes = { "analysisMuted" },
                        TextWrapping = TextWrapping.Wrap
                    });
                var card = AddCard(content);
                card.PointerPressed += (_, e) =>
                {
                    SelectTokens([dependency.HeadId, dependency.DependentId]);
                    e.Handled = true;
                };
            }
        }

        AnalysisSemanticFrame[] selectedFrames = [.. document.SemanticFrames.Where(frame =>
            frame.PredicateTokenIds.Contains(selected.Id) ||
            frame.Participants.Any(participant => participant.TokenIds.Contains(selected.Id)))];
        if (selectedFrames.Length > 0)
        {
            AddSection(Ui.Text("语义"));
            foreach (AnalysisSemanticFrame frame in selectedFrames)
            {
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(new TextBlock
                {
                    Text = Snippet(frame.PredicateTokenIds), FontWeight = FontWeight.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                });
                foreach (AnalysisParticipant participant in frame.Participants)
                {
                    bool hit = participant.TokenIds.Contains(selected.Id);
                    content.Children.Add(new TextBlock
                    {
                        Text = $"{participant.Role}：{Snippet(participant.TokenIds)}" +
                            (participant.Implicit ? Ui.Text("（省略）") : "") + (hit ? Ui.Text(" · 当前词块") : ""),
                        FontSize = 11, Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap
                    });
                }
                AddCard(content);
            }
        }

        AnalysisRhetoricalDevice[] selectedDevices = [.. document.RhetoricalDevices
            .Where(device => device.EvidenceTokenIds.Contains(selected.Id))];
        if (selectedDevices.Length > 0)
        {
            AddSection(Ui.Text("修辞"));
            foreach (AnalysisRhetoricalDevice device in selectedDevices)
            {
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(TagLabel(device.Type, RhetoricKind(device.Type)));
                content.Children.Add(new TextBlock
                {
                    Text = device.Description, TextWrapping = TextWrapping.Wrap, FontSize = 12
                });
                if (device.TranslationImpact is { Length: > 0 } impact)
                    content.Children.Add(new TextBlock
                    {
                        Text = Ui.Text("翻译影响：") + impact, FontSize = 11, Classes = { "analysisMuted" },
                        TextWrapping = TextWrapping.Wrap
                    });
                AddCard(content);
            }
        }

        AnalysisAlignment[] selectedAlignments = [.. document.TranslationAlignments
            .Where(item => item.SourceTokenIds.Contains(selected.Id))];
        if (selectedAlignments.Length > 0)
        {
            AddSection(Ui.Text("对齐"));
            foreach (AnalysisAlignment alignment in selectedAlignments)
            {
                var content = new StackPanel { Spacing = 3 };
                content.Children.Add(TagLabel(AlignmentLabel(alignment.Type), AlignmentKind(alignment.Type)));
                content.Children.Add(new TextBlock
                {
                    Text = $"{Snippet(alignment.SourceTokenIds)} → {TargetSnippet(alignment.TargetTokenIds)}",
                    TextWrapping = TextWrapping.Wrap, FontSize = 12
                });
                var card = AddCard(content, alignment.Id == selectedAlignmentId);
                card.PointerPressed += (_, e) =>
                {
                    SelectTokens(alignment.SourceTokenIds, alignment.TargetTokenIds, alignment.Id);
                    e.Handled = true;
                };
            }
        }

        if (document.Alternatives.Length > 0)
        {
            var alternatives = new StackPanel { Spacing = 6 };
            foreach (AnalysisAlternative alternative in document.Alternatives)
            {
                bool alternativeSelected = alternative.Id == selectedAlternativeId;
                var content = new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        new TextBlock { Text = Snippet(alternative.EvidenceTokenIds), FontWeight = FontWeight.SemiBold,
                            TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = alternative.Description, FontSize = 12, TextWrapping = TextWrapping.Wrap },
                        new TextBlock { Text = Ui.Text("翻译影响：") + alternative.TranslationImpact, FontSize = 11,
                            Classes = { "analysisMuted" }, TextWrapping = TextWrapping.Wrap }
                    }
                };
                var choose = new Button
                {
                    Content = alternativeSelected ? Ui.Text("已选为当前解释") : Ui.Text("选为当前解释"),
                    Classes = { "analysisAction" }
                };
                choose.Click += (_, e) =>
                {
                    selectedAlternativeId = alternativeSelected ? null : alternative.Id;
                    StatusText.Text = selectedAlternativeId is null
                        ? Ui.Text("已取消当前解释标记。")
                        : Ui.Text("已标记当前解释；句法树仍以模型结果为准。");
                    RenderInspector();
                    e.Handled = true;
                };
                content.Children.Add(choose);
                alternatives.Children.Add(BuildCard(content, alternativeSelected));
            }
            Inspector.Children.Add(new Expander
            {
                Header = Ui.Format($"其他解析（{document.Alternatives.Length}）"),
                Content = alternatives,
                IsExpanded = false,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        AnalysisDiagnostic[] lockConflicts = [.. document.Diagnostics
            .Where(item => item.Code == "lock_conflict")];
        if (lockConflicts.Length > 0)
        {
            var conflicts = new StackPanel { Spacing = 4 };
            foreach (AnalysisDiagnostic conflict in lockConflicts)
                conflicts.Children.Add(new TextBlock
                {
                    Text = conflict.Message, TextWrapping = TextWrapping.Wrap, FontSize = 12,
                    Classes = { "analysisMuted" }
                });
            Inspector.Children.Add(new Expander
            {
                Header = Ui.Format($"锁定冲突（{lockConflicts.Length}）"),
                Content = conflicts,
                IsExpanded = true,
                Margin = new Thickness(0, 4, 0, 0)
            });
        }

        AddExpander(Ui.Text("阶段状态"), FormatStages(document), true);
    }

    private void AddExpander(string title, string text, bool expanded)
    {
        Inspector.Children.Add(new Expander
        {
            Header = title,
            IsExpanded = expanded,
            Margin = new Thickness(0, 4, 0, 0),
            Content = new TextBlock
            {
                Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 11, Classes = { "analysisMuted" },
                Margin = new Thickness(0, 4, 0, 2)
            }
        });
    }

    private void AddSection(string text) =>
        Inspector.Children.Add(new TextBlock { Text = text, Classes = { "analysisSection" } });

    private void AddMuted(string text) =>
        Inspector.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 12, Classes = { "analysisMuted" }
        });

    private Border AddCard(Control content, bool selected = false)
    {
        var border = BuildCard(content, selected);
        Inspector.Children.Add(border);
        return border;
    }

    private static Border BuildCard(Control content, bool selected = false)
    {
        var border = new Border { Classes = { "analysisCard" }, Child = content };
        if (selected)
            border.Classes.Add("selected");
        return border;
    }

    private static Control TagLabel(string text, string? kind = null)
    {
        var border = new Border { Classes = { "analysisTag" } };
        if (!string.IsNullOrWhiteSpace(kind))
            border.Classes.Add(kind);
        border.Child = new TextBlock { Text = text, FontSize = 10 };
        return border;
    }

    private static Control SourceTag(string state) => TagLabel(StateLabel(state), StateKind(state));

    private static string PosClass(string upos) => upos switch
    {
        "NOUN" or "PROPN" => "posNoun",
        "VERB" or "AUX" => "posVerb",
        "ADJ" => "posAdjective",
        "ADV" => "posAdverb",
        "PRON" => "posPronoun",
        "ADP" => "posAdposition",
        "CCONJ" or "SCONJ" => "posConjunction",
        "PART" => "posParticle",
        "NUM" => "posNumber",
        "DET" => "posDeterminer",
        "INTJ" => "posInterjection",
        "PUNCT" => "posPunctuation",
        _ => "posOther"
    };

    private static IBrush PosBrush(string upos) => App.Brush(PosBrushKey(upos));

    private static IBrush PosFillBrush(string upos) => App.Brush(PosBrushKey(upos) + "Fill");

    private static string PosBrushKey(string upos) => upos switch
    {
        "NOUN" or "PROPN" => "AnalysisBlue",
        "VERB" or "AUX" => "AnalysisGreen",
        "ADJ" => "AnalysisOrange",
        "ADV" => "AnalysisAmber",
        "PRON" => "AnalysisRose",
        "ADP" => "AnalysisTeal",
        "CCONJ" or "SCONJ" or "DET" => "AnalysisIndigo",
        "NUM" => "AnalysisTeal",
        "INTJ" => "AnalysisRose",
        _ => "AnalysisGray"
    };

    private static string PosLabel(string upos) => upos switch
    {
        "NOUN" => Ui.Text("名词"),
        "PROPN" => Ui.Text("专名"),
        "VERB" => Ui.Text("动词"),
        "AUX" => Ui.Text("助动词"),
        "ADJ" => Ui.Text("形容词"),
        "ADV" => Ui.Text("副词"),
        "PRON" => Ui.Text("代词"),
        "ADP" => Ui.Text("介词/助词"),
        "CCONJ" => Ui.Text("连词"),
        "SCONJ" => Ui.Text("从属连词"),
        "PART" => Ui.Text("助词"),
        "NUM" => Ui.Text("数词"),
        "DET" => Ui.Text("限定词"),
        "INTJ" => Ui.Text("感叹词"),
        "PUNCT" => Ui.Text("标点"),
        _ => Ui.Text("其他")
    };

    private static string StateKind(string state) => state switch
    {
        AnalysisLexicalState.Matched => "colorGreen",
        AnalysisLexicalState.Inferred => "colorBlue",
        AnalysisLexicalState.Ambiguous => "colorAmber",
        _ => "colorGray"
    };

    private static string DependencyKind(string relation)
    {
        string value = relation.ToLowerInvariant();
        if (value is "nsubj" or "obj" or "iobj" or "csubj" or "ccomp" or "xcomp" or "root")
            return "colorBlue";
        if (value is "amod" or "advmod" or "det" or "nummod" or "acl" or "appos" ||
            value.StartsWith("nmod", StringComparison.Ordinal))
            return "colorGreen";
        if (value is "case" or "mark" or "aux" || value.StartsWith("obl", StringComparison.Ordinal) ||
            value is "advcl")
            return "colorOrange";
        if (value is "cc" or "conj")
            return "colorIndigo";
        if (value is "punct")
            return "colorGray";
        return "colorTeal";
    }

    private static string RoleKind(string role)
    {
        if (role.Contains("施", StringComparison.Ordinal) || role.Contains("agent", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("experiencer", StringComparison.OrdinalIgnoreCase))
            return "colorGreen";
        if (role.Contains("受", StringComparison.Ordinal) || role.Contains("patient", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("theme", StringComparison.OrdinalIgnoreCase) || role.Contains("客", StringComparison.Ordinal))
            return "colorBlue";
        if (role.Contains("与", StringComparison.Ordinal) || role.Contains("recipient", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("beneficiary", StringComparison.OrdinalIgnoreCase))
            return "colorTeal";
        if (role.Contains("处", StringComparison.Ordinal) || role.Contains("时间", StringComparison.Ordinal) ||
            role.Contains("location", StringComparison.OrdinalIgnoreCase) || role.Contains("time", StringComparison.OrdinalIgnoreCase) ||
            role.Contains("方向", StringComparison.Ordinal) || role.Contains("direction", StringComparison.OrdinalIgnoreCase))
            return "colorOrange";
        if (role.Contains("方式", StringComparison.Ordinal) || role.Contains("工具", StringComparison.Ordinal) ||
            role.Contains("manner", StringComparison.OrdinalIgnoreCase) || role.Contains("instrument", StringComparison.OrdinalIgnoreCase))
            return "colorAmber";
        if (role.Contains("否", StringComparison.Ordinal) || role.Contains("neg", StringComparison.OrdinalIgnoreCase))
            return "colorRose";
        return "colorIndigo";
    }

    private static string RhetoricKind(string type)
    {
        if (type.Contains("隐喻", StringComparison.Ordinal) || type.Contains("metaphor", StringComparison.OrdinalIgnoreCase))
            return "colorAmber";
        if (type.Contains("重复", StringComparison.Ordinal) || type.Contains("排比", StringComparison.Ordinal) ||
            type.Contains("repetition", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("parallel", StringComparison.OrdinalIgnoreCase))
            return "colorTeal";
        if (type.Contains("矛盾", StringComparison.Ordinal) || type.Contains("反讽", StringComparison.Ordinal) ||
            type.Contains("irony", StringComparison.OrdinalIgnoreCase))
            return "colorRose";
        if (type.Contains("对比", StringComparison.Ordinal) || type.Contains("对照", StringComparison.Ordinal) ||
            type.Contains("contrast", StringComparison.OrdinalIgnoreCase))
            return "colorBlue";
        return "colorIndigo";
    }

    private void RenderInspectorTerminology(AnalysisToken selected)
    {
        if (document is null || selected.Upos is "PUNCT" or "SYM")
            return;
        AddSection(Ui.Text("作品术语（防剧透范围）"));
        int maxPage = Math.Max(0, sentencePage - 1);
        TermConcept? matched = owner.FindTermMatch(selected.Lemma, maxPage)
            ?? owner.FindTermMatch(selected.Surface, maxPage);
        if (matched is not null)
        {
            var stack = new StackPanel { Spacing = 4 };
            var pills = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 5, LineSpacing = 3 };
            string statusColor = matched.Status switch
            {
                TermStatus.Locked => "colorIndigo",
                TermStatus.Accepted => "colorGreen",
                TermStatus.Rejected => "colorRose",
                TermStatus.NeedsContext => "colorOrange",
                _ => "colorAmber"
            };
            pills.Children.Add(TagLabel(TermDisplay.StatusLabel(matched.Status), statusColor));
            pills.Children.Add(TagLabel(TermDisplay.KindLabel(matched.Kind), "colorBlue"));
            stack.Children.Add(pills);
            string? preferred = matched.PreferredTranslation(SelectedTargetLanguage.Code());
            stack.Children.Add(new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(preferred)
                    ? Ui.Format($"{matched.PrimaryForm.Surface}（尚未设定项目译名）")
                    : $"{matched.PrimaryForm.Surface} → {preferred}",
                FontWeight = FontWeight.SemiBold,
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap
            });
            stack.Children.Add(new TextBlock
            {
                Text = $"Concept ID: {matched.Id}" + (string.IsNullOrWhiteSpace(matched.Definition) ? "" : $" · {matched.Definition}"),
                FontSize = 11,
                Classes = { "analysisMuted" },
                TextWrapping = TextWrapping.Wrap
            });
            var openBtn = new Button { Content = Ui.Text("在术语工作台审核 ↗"), Classes = { "analysisAction" } };
            openBtn.Click += (_, e) =>
            {
                openTerminology?.Invoke(SelectedLanguage, SelectedTargetLanguage.Code());
                e.Handled = true;
            };
            stack.Children.Add(openBtn);
            AddCard(stack);
            return;
        }

        var actions = new StackPanel { Spacing = 4 };
        actions.Children.Add(new TextBlock
        {
            Text = Ui.Text("当前可见范围内尚未收录此词。"),
            FontSize = 11.5,
            Classes = { "analysisMuted" }
        });
        var addCandidate = new Button { Content = Ui.Text("＋ 加入作品术语候选队列（待审核）"), Classes = { "analysisAction" } };
        addCandidate.Click += (_, e) =>
        {
            string lemma = SelectedLanguage == AnalysisLanguage.Korean
                ? TerminologyScanner.NormalizeKoreanSurface(selected.Lemma)
                : selected.Lemma;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            bool isPropn = selected.Upos == "PROPN" || (selected.Xpos?.Contains("NNP", StringComparison.OrdinalIgnoreCase) == true);
            var concept = new TermConcept(
                Id: "term-" + Guid.NewGuid().ToString("N")[..8],
                Kind: isPropn ? TermKind.Person : TermKind.WorldConcept,
                Status: TermStatus.Candidate,
                PrimaryForm: new TermForm(SelectedLanguage.Code(), selected.Surface, lemma, selected.Xpos, selected.Upos),
                Labels: [],
                Occurrences: [new TermOccurrence(maxPage, sentenceId, document.SourceText, document.TargetText)],
                Evidence: [new TermEvidence("User", Ui.Text("从语言分析检查器加入待审核候选队列"))],
                Reviews: [],
                Rule: new GlossaryRule(),
                Definition: "",
                CreatedAt: now,
                UpdatedAt: now);
            owner.UpsertTerm(concept);
            StatusText.Text = Ui.Format($"已将「{lemma}」加入术语候选队列（待审核）。");
            RenderInspector();
            e.Handled = true;
        };
        actions.Children.Add(addCandidate);
        AddCard(actions);
    }

    private static string AlignmentKind(string type) => type switch
    {
        AnalysisAlignmentType.Equivalent => "colorGreen",
        AnalysisAlignmentType.Explicitation => "colorBlue",
        AnalysisAlignmentType.Omission => "colorRose",
        AnalysisAlignmentType.Addition => "colorTeal",
        AnalysisAlignmentType.StructuralShift => "colorAmber",
        AnalysisAlignmentType.PunctuationAdjustment => "colorGray",
        _ => "colorGray"
    };

    private static string StateLabel(string state) => state switch
    {
        AnalysisLexicalState.Matched => Ui.Text("词典命中"),
        AnalysisLexicalState.Inferred => Ui.Text("AI 推断"),
        AnalysisLexicalState.Ambiguous => Ui.Text("歧义"),
        _ => Ui.Text("未解析")
    };

    private static string MappingLabel(string mapping) => mapping switch
    {
        AnalysisMorphemeMapping.Exact => Ui.Text("原文对应"),
        AnalysisMorphemeMapping.Shared => Ui.Text("共享范围"),
        AnalysisMorphemeMapping.Abstract => Ui.Text("抽象词素"),
        _ => Ui.Text("未知对应")
    };

    private string? Features(AnalysisToken token) => token.Features.Count == 0 ? null :
        string.Join(" · ", token.Features.Select(pair => $"{pair.Key}={pair.Value}"));

    private string Snippet(IReadOnlyList<string> tokenIds)
    {
        if (document is null || tokenIds.Count == 0)
            return "";
        var ids = tokenIds.ToHashSet(StringComparer.Ordinal);
        var tokens = document.Tokens.Where(token => ids.Contains(token.Id)).ToArray();
        if (tokens.Length == 0)
            return "";
        int start = tokens.Min(token => token.Span.Start);
        int end = tokens.Max(token => token.Span.End);
        string text = document.SourceText[start..end].Replace('\n', ' ').Replace('\r', ' ');
        return text.Length <= 80 ? text : text[..80] + "…";
    }

    private static string[] Context(AgentProjectSnapshot snapshot, int index, int direction)
    {
        var lines = new List<string>();
        for (int step = 1; step <= 2; step++)
        {
            int target = index + direction * step;
            if (target < 0 || target >= snapshot.Sentences.Count)
                break;
            string text = snapshot.Sentences[target].Original;
            if (!string.IsNullOrWhiteSpace(text))
                lines.Add(text.Length <= 600 ? text : text[..600] + "…");
        }
        if (direction < 0)
            lines.Reverse();
        return [.. lines];
    }

    private static string FormatStages(AnalysisDocument document) =>
        Ui.Format($"词法 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Morphology])} · ") +
        Ui.Format($"句法 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Syntax])} · ") +
        Ui.Format($"依存 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Dependency])} · ") +
        Ui.Format($"语义 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Semantics])} · ") +
        Ui.Format($"修辞 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Rhetoric])} · ") +
        Ui.Format($"对齐 {AnalysisStatusLabels.StatusLabel(document.StageStatus[AnalysisStage.Alignment])} · ") +
        Ui.Format($"词典(全句) {AnalysisStatusLabels.DictionaryLabel(document.DictionaryStatus)}");
}

internal static class AnalysisStatusLabels
{
    internal static string StatusLabel(string status) => status switch
    {
        AnalysisStageStatus.Complete => Ui.Text("完成"),
        AnalysisStageStatus.Partial => Ui.Text("部分"),
        AnalysisStageStatus.Error => Ui.Text("失败"),
        AnalysisStageStatus.Skipped => Ui.Text("跳过"),
        AnalysisStageStatus.Running => Ui.Text("进行中"),
        _ => Ui.Text("待处理")
    };

    internal static string DictionaryLabel(string status) => status switch
    {
        AnalysisDictionaryStatus.Matched => Ui.Text("命中"),
        AnalysisDictionaryStatus.NotFound => Ui.Text("未命中"),
        AnalysisDictionaryStatus.Unsupported => Ui.Text("不可用"),
        AnalysisDictionaryStatus.Error => Ui.Text("失败"),
        AnalysisDictionaryStatus.Partial => Ui.Text("部分"),
        _ => Ui.Text("未查询")
    };
}
