using System.Text;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Tests;

public sealed class ProjectProductivityTests
{
    // ---------------------------------------------------------------- PageRangeParser

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void PageRangeEmptySpecMeansAllPages(string? spec)
    {
        Assert.True(PageRangeParser.TryParse(spec, 5, out HashSet<int>? pages, out string? error));
        Assert.Null(pages);
        Assert.Null(error);
    }

    [Fact]
    public void PageRangeParsesSinglePageAndRanges()
    {
        Assert.True(PageRangeParser.TryParse("3", 5, out HashSet<int>? single, out _));
        Assert.Equal([2], single);

        Assert.True(PageRangeParser.TryParse("1-3, 5", 5, out HashSet<int>? mixed, out _));
        Assert.Equal([0, 1, 2, 4], mixed);

        Assert.True(PageRangeParser.TryParse("2-4", 4, out HashSet<int>? range, out _));
        Assert.Equal([1, 2, 3], range);
    }

    [Fact]
    public void PageRangeToleratesChineseCommasAndDashes()
    {
        Assert.True(PageRangeParser.TryParse("1-2，4～5", 5, out HashSet<int>? pages, out _));
        Assert.Equal([0, 1, 3, 4], pages);

        Assert.True(PageRangeParser.TryParse("1–2", 5, out HashSet<int>? enDash, out _));
        Assert.Equal([0, 1], enDash);

        Assert.True(PageRangeParser.TryParse("1—2", 5, out HashSet<int>? emDash, out _));
        Assert.Equal([0, 1], emDash);

        Assert.True(PageRangeParser.TryParse("1，1，2-2", 3, out HashSet<int>? duplicate, out _));
        Assert.Equal([0, 1], duplicate);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1-")]
    [InlineData("-3")]
    [InlineData("1--3")]
    [InlineData("1.5")]
    public void PageRangeRejectsInvalidSyntax(string spec)
    {
        Assert.False(PageRangeParser.TryParse(spec, 5, out HashSet<int>? pages, out string? error));
        Assert.Null(pages);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("4-9")]
    [InlineData("3-1")]
    public void PageRangeRejectsOutOfRangePages(string spec)
    {
        Assert.False(PageRangeParser.TryParse(spec, 5, out HashSet<int>? pages, out string? error));
        Assert.Null(pages);
        Assert.Contains("超出范围", error);
    }

    [Fact]
    public void PageRangeRejectsEmptyDocument()
    {
        Assert.False(PageRangeParser.TryParse("1", 0, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    // ---------------------------------------------------------------- TranslationExport formatting

    private static ExportedSentence Export(int page, int order, string source, string translation, bool confirmed = true) =>
        new(page, order, $"s{page}-{order}", source, translation, confirmed, !string.IsNullOrWhiteSpace(translation), []);

    private static string Decode(byte[] bytes) => new UTF8Encoding(false).GetString(bytes);

    [Fact]
    public void PlainTextJoinsTranslationsWithBlankLines()
    {
        byte[] bytes = TranslationExport.Format(
        [
            Export(0, 0, "One.", "译文一"),
            Export(0, 1, "Two.", "译文二")
        ], new TranslationExportOptions());

        Assert.Equal("译文一\n\n译文二", Decode(bytes));
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    [Fact]
    public void PlainTextCanIncludePageHeadings()
    {
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "One.", "译文一"),
            Export(1, 1, "Two.", "译文二")
        ], new TranslationExportOptions(TranslationExportFormat.PlainText, IncludePageHeadings: true)));

        Assert.Equal("=== 第 1 页 ===\n\n译文一\n\n=== 第 2 页 ===\n\n译文二", text);
    }

    [Fact]
    public void BilingualTextPlacesTranslationUnderSource()
    {
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "Hello.", "你好。"),
            Export(0, 1, "World.", "世界。")
        ], new TranslationExportOptions(TranslationExportFormat.BilingualText)));

        Assert.Equal("Hello.\n\n你好。\n\nWorld.\n\n世界。", text);
    }

    [Fact]
    public void BilingualTextCanIncludePageHeadings()
    {
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "Hello.", "你好。"),
            Export(1, 1, "World.", "世界。")
        ], new TranslationExportOptions(TranslationExportFormat.BilingualText, IncludePageHeadings: true)));

        Assert.Equal("=== 第 1 页 ===\n\nHello.\n\n你好。\n\n=== 第 2 页 ===\n\nWorld.\n\n世界。", text);
    }

    [Fact]
    public void BilingualMarkdownQuotesEachSourceLine()
    {
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "line one\nline two", "译文")
        ], new TranslationExportOptions(TranslationExportFormat.BilingualMarkdown, IncludePageHeadings: true)));

        Assert.Equal("## 第 1 页\n\n> line one\n> line two\n\n译文", text);
    }

    [Fact]
    public void TranslationMarkdownGroupsByPage()
    {
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "One.", "一"),
            Export(1, 1, "Two.", "二")
        ], new TranslationExportOptions(TranslationExportFormat.TranslationMarkdown, IncludePageHeadings: true)));

        Assert.Equal("## 第 1 页\n\n一\n\n## 第 2 页\n\n二", text);
    }

    [Fact]
    public void FormatFiltersByRequestedPages()
    {
        var options = new TranslationExportOptions(TranslationExportFormat.PlainText, Pages: new HashSet<int> { 1 });
        string text = Decode(TranslationExport.Format(
        [
            Export(0, 0, "One.", "一"),
            Export(1, 1, "Two.", "二")
        ], options));

        Assert.Equal("二", text);
    }

    // ---------------------------------------------------------------- Document export

    [Fact]
    public async Task ExportSentencesUseConfirmedOriginalAndSkipDeletedEntries()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 2);
        IReadOnlyList<SentenceOutlineEntry> firstPage = ApplyOcr(session, 0, "First sentence.", "Second sentence.");
        IReadOnlyList<SentenceOutlineEntry> secondPage = ApplyOcr(session, 1, "Third sentence.");

        session.ConfirmSentenceOriginal(firstPage[0], "Confirmed first.");
        session.ConfirmSentenceTranslation(firstPage[0], "第一句。");
        session.SetSentenceTags(firstPage[0], ["复查"]);
        session.ConfirmSentenceTranslation(secondPage[0], "第三句。");
        session.SetSentenceDeleted(firstPage[1], true);

        var all = session.BuildExportSentences(onlyConfirmedTranslations: false);
        Assert.Equal(["Confirmed first.", "Third sentence."], all.Select(sentence => sentence.SourceText));
        Assert.Equal([0, 1], all.Select(sentence => sentence.Page));
        Assert.True(all[0].OriginalConfirmed);
        Assert.True(all[0].HasTranslation);
        Assert.Equal("第一句。", all[0].TranslationText);
        Assert.False(all[1].OriginalConfirmed);
        Assert.Equal("第三句。", all[1].TranslationText);
        Assert.Equal(["复查"], all[0].Tags);
        Assert.Empty(all[1].Tags);
        Assert.Equal([0, 1], all.Select(sentence => sentence.Order));

        var confirmedOnly = session.BuildExportSentences();
        Assert.Equal(2, confirmedOnly.Count);
        Assert.All(confirmedOnly, sentence => Assert.True(sentence.HasTranslation));
    }

    [Fact]
    public async Task ExportSentencesRespectPageFilterAndProduceBytes()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 2);
        IReadOnlyList<SentenceOutlineEntry> firstPage = ApplyOcr(session, 0, "First sentence.");
        IReadOnlyList<SentenceOutlineEntry> secondPage = ApplyOcr(session, 1, "Second sentence.");
        session.ConfirmSentenceTranslation(firstPage[0], "第一句。");
        session.ConfirmSentenceTranslation(secondPage[0], "第二句。");

        var filtered = session.BuildExportSentences(new HashSet<int> { 1 });
        ExportedSentence only = Assert.Single(filtered);
        Assert.Equal("第二句。", only.TranslationText);

        byte[] bytes = session.BuildTranslationExport(new TranslationExportOptions(TranslationExportFormat.PlainText,
            Pages: new HashSet<int> { 0 }));
        Assert.Equal("第一句。", Decode(bytes));
    }

    // ---------------------------------------------------------------- Search engine

    [Fact]
    public void FindMatchesPlainTextRespectsCaseSensitivity()
    {
        var insensitive = new ProjectSearchQuery("cat");
        var matches = ProjectSearchEngine.FindMatches("Cat cat CAT", insensitive);
        Assert.Equal([new TextMatchSpan(0, 3), new TextMatchSpan(4, 3), new TextMatchSpan(8, 3)], matches);

        var sensitive = new ProjectSearchQuery("cat", CaseSensitive: true);
        TextMatchSpan single = Assert.Single(ProjectSearchEngine.FindMatches("Cat cat CAT", sensitive));
        Assert.Equal(new TextMatchSpan(4, 3), single);
    }

    [Fact]
    public void FindMatchesSupportsRegex()
    {
        var query = new ProjectSearchQuery(@"\bcat\b", UseRegex: true);
        var matches = ProjectSearchEngine.FindMatches("cat scatter cat", query);
        Assert.Equal([new TextMatchSpan(0, 3), new TextMatchSpan(12, 3)], matches);
    }

    [Fact]
    public void FindMatchesRejectsInvalidRegexAndEmptyPattern()
    {
        ArgumentException invalid = Assert.Throws<ArgumentException>(() =>
            ProjectSearchEngine.FindMatches("text", new ProjectSearchQuery("[", UseRegex: true)));
        Assert.Contains("正则", invalid.Message);

        ArgumentException empty = Assert.Throws<ArgumentException>(() =>
            ProjectSearchEngine.FindMatches("text", new ProjectSearchQuery("")));
        Assert.Contains("不能为空", empty.Message);
    }

    [Fact]
    public void FindMatchesNeverLoopsOnZeroLengthRegexMatches()
    {
        var query = new ProjectSearchQuery(".*?", UseRegex: true);
        Assert.Empty(ProjectSearchEngine.FindMatches("abc", query));
    }

    [Fact]
    public void ReplaceMatchesSupportsPlainAndRegexReplacement()
    {
        (string updated, int count) = ProjectSearchEngine.ReplaceMatches("cat CAT cat",
            new ProjectSearchQuery("cat"), "dog");
        Assert.Equal("dog dog dog", updated);
        Assert.Equal(3, count);

        (string sensitive, int sensitiveCount) = ProjectSearchEngine.ReplaceMatches("cat CAT",
            new ProjectSearchQuery("cat", CaseSensitive: true), "dog");
        Assert.Equal("dog CAT", sensitive);
        Assert.Equal(1, sensitiveCount);

        (string regex, int regexCount) = ProjectSearchEngine.ReplaceMatches("cat 12",
            new ProjectSearchQuery(@"(\d+)", UseRegex: true), "[$1]");
        Assert.Equal("cat [12]", regex);
        Assert.Equal(1, regexCount);
    }

    [Fact]
    public async Task SearchSentencesFindsOriginalAndTranslationHits()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 1);
        IReadOnlyList<SentenceOutlineEntry> entries = ApplyOcr(session, 0, "The cat sits.", "A dog barks.");
        session.ConfirmSentenceTranslation(entries[1], "The cat is here.");

        var hits = session.SearchSentences(new ProjectSearchQuery("cat"));
        Assert.Equal(2, hits.Count);
        Assert.Equal(SearchField.Original, hits[0].Field);
        Assert.Equal(entries[0].Id, hits[0].SentenceId);
        Assert.Equal(SearchField.Translation, hits[1].Field);
        Assert.Equal(entries[1].Id, hits[1].SentenceId);

        Assert.Empty(session.SearchSentences(new ProjectSearchQuery("Cat", CaseSensitive: true)));

        var onlyTranslation = session.SearchSentences(new ProjectSearchQuery("cat", SearchField.Translation));
        Assert.Equal(SearchField.Translation, Assert.Single(onlyTranslation).Field);

        Assert.Empty(session.SearchSentences(new ProjectSearchQuery("cat", Pages: new HashSet<int> { 1 })));
        Assert.Equal(2, session.SearchSentences(new ProjectSearchQuery("cat", UseRegex: true)).Count);
    }

    [Fact]
    public async Task ReplaceInSentenceKeepsConfirmationState()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 1);
        SentenceOutlineEntry entry = Assert.Single(ApplyOcr(session, 0, "The cat sits."));

        ProjectReplaceResult result = session.ReplaceInSentence(entry, SearchField.Original,
            new ProjectSearchQuery("cat"), "dog");
        Assert.Equal(new ProjectReplaceResult(1, 1), result);
        SentenceEdit edit = session.GetSentenceEdit(entry)!;
        Assert.Equal("The dog sits.", edit.OriginalText);
        Assert.False(edit.OriginalConfirmed);

        session.ConfirmSentenceOriginal(entry, "The dog sits.");
        ProjectReplaceResult translated = session.ReplaceInSentence(entry, SearchField.Translation,
            new ProjectSearchQuery("猫"), "猫咪");
        Assert.Equal(0, translated.ReplacedOccurrences);
        session.ConfirmSentenceTranslation(entry, "猫坐着。");
        translated = session.ReplaceInSentence(entry, SearchField.Translation,
            new ProjectSearchQuery("猫"), "猫咪");
        Assert.Equal(new ProjectReplaceResult(1, 1), translated);
        edit = session.GetSentenceEdit(entry)!;
        Assert.Equal("猫咪坐着。", edit.Translation);
        Assert.True(edit.OriginalConfirmed);
    }

    [Fact]
    public async Task ReplaceAllIsOneUndoStep()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 1);
        IReadOnlyList<SentenceOutlineEntry> entries = ApplyOcr(session, 0, "Cat one.", "Cat two.", "Cat three.");
        session.GroupSentenceConfirmations(() =>
        {
            session.ConfirmSentenceTranslation(entries[0], "cat 一");
            session.ConfirmSentenceTranslation(entries[1], "cat 二");
            session.ConfirmSentenceTranslation(entries[2], "cat 三");
        });

        ProjectReplaceResult result = session.ReplaceAll(new ProjectSearchQuery("cat"), "dog");
        Assert.Equal(new ProjectReplaceResult(3, 6), result);
        Assert.Equal("dog one.", session.GetSentenceEdit(entries[0])!.OriginalText);
        Assert.Equal("dog 一", session.GetSentenceEdit(entries[0])!.Translation);
        Assert.Equal("dog 二", session.GetSentenceEdit(entries[1])!.Translation);
        Assert.Equal("dog 三", session.GetSentenceEdit(entries[2])!.Translation);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Null(session.GetSentenceEdit(entries[0])!.OriginalText);
        Assert.Equal("cat 一", session.GetSentenceEdit(entries[0])!.Translation);
        Assert.Equal("cat 二", session.GetSentenceEdit(entries[1])!.Translation);
        Assert.Equal("cat 三", session.GetSentenceEdit(entries[2])!.Translation);
        Assert.True(session.CanUndo);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Null(session.GetSentenceEdit(entries[1])?.Translation);
        Assert.Null(session.GetSentenceEdit(entries[2])?.Translation);
    }

    [Fact]
    public async Task ReplaceAllCanRewriteOriginalsAndTranslationsTogether()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 1);
        IReadOnlyList<SentenceOutlineEntry> entries = ApplyOcr(session, 0, "Cat one.", "Cat two.");
        session.ConfirmSentenceTranslation(entries[0], "Cat 一");
        session.ConfirmSentenceTranslation(entries[1], "Cat 二");

        ProjectReplaceResult result = session.ReplaceAll(new ProjectSearchQuery("Cat", SearchField.Both), "Dog");
        Assert.Equal(new ProjectReplaceResult(2, 4), result);
        Assert.Equal("Dog one.", session.GetSentenceEdit(entries[0])!.OriginalText);
        Assert.Equal("Dog 一", session.GetSentenceEdit(entries[0])!.Translation);
        Assert.Equal("Dog two.", session.GetSentenceEdit(entries[1])!.OriginalText);
        Assert.Equal("Dog 二", session.GetSentenceEdit(entries[1])!.Translation);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Null(session.GetSentenceEdit(entries[0])!.OriginalText);
        Assert.Equal("Cat 一", session.GetSentenceEdit(entries[0])!.Translation);
    }

    // ---------------------------------------------------------------- QA rules

    private static OcrLine OcrLineAt(string text, double y, double x = .15, double width = .45) =>
        new(text, PageQuad.FromRect(new PageRect(x, y, width, .04)), .98, []);

    private static async Task<DocumentSession> OpenAsync(TestFiles files, int pageCount)
    {
        using var input = File.OpenRead(files.WritePdf(pageCount: pageCount));
        return await DocumentSession.ImportAsync(input, "sample.pdf");
    }

    private static IReadOnlyList<SentenceOutlineEntry> ApplyOcr(DocumentSession session, int page, params string[] texts)
    {
        OcrLine[] lines = [.. texts.Select((text, index) => OcrLineAt(text, .2 + index * .1))];
        Assert.True(session.TryApplyOcr(page, lines, false, default));
        return session.CreateSentenceOutline().GetPage(page);
    }

    private static SentenceOutlineEntry QaEntry(string id, string text, int page = 0) =>
        new(id, page, text, [new SentenceLocation(page, [PageQuad.FromRect(new PageRect(.1, .2, .45, .04))])]);

    private static ExportedSentence QaSentence(string id, string source, string translation, bool confirmed = false,
        int page = 0) =>
        new(page, 0, id, source, translation, confirmed, !string.IsNullOrWhiteSpace(translation), []);

    private static IReadOnlyList<QaIssue> Qa(IReadOnlyList<ExportedSentence> sentences,
        IReadOnlyList<SentenceOutlineEntry> entries, IReadOnlyList<TermConcept> terms,
        QaOptions? options = null, IReadOnlyDictionary<int, PageOcr>? ocr = null)
    {
        var byId = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        return TranslationQaEngine.Check(sentences, ocr ?? new Dictionary<int, PageOcr>(), byId, terms,
            options ?? new QaOptions());
    }

    private static TermConcept LockedTerm(string surface, string language, string label, string[]? aliases = null,
        string[]? alternatives = null) =>
        new($"term-{surface}-{language}", TermKind.Person, TermStatus.Locked,
            new TermForm("en", surface, Aliases: aliases),
            [new TermLabel(language, label, alternatives, IsLocked: true)], [], [], [], new GlossaryRule(), string.Empty,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

    [Fact]
    public void LockedTermReportsMissingExpectedTranslation()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Alice arrived.");
        TermConcept term = LockedTerm("Alice", "zh", "爱丽丝");

        var issues = Qa([QaSentence("s1", "Alice arrived.", "某人来了。", confirmed: true)], [entry], [term],
            new QaOptions(TargetLanguageCode: "zh"));
        QaIssue issue = Assert.Single(issues);
        Assert.Equal(QaRuleKind.MissingLockedTerm, issue.Rule);
        Assert.Equal(QaSeverity.Error, issue.Severity);
        Assert.Contains("Alice", issue.Summary);
        Assert.Contains("爱丽丝", issue.Detail);
        Assert.Same(entry, issue.Entry);

        var satisfied = Qa([QaSentence("s1", "Alice arrived.", "爱丽丝来了。", confirmed: true)], [entry], [term],
            new QaOptions(TargetLanguageCode: "zh"));
        Assert.Empty(satisfied);
    }

    [Fact]
    public void LockedTermMatchesAliasVariantsAndAcceptedAlternativeLabels()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "ALICE and Ally arrived.");
        TermConcept term = new("term-alice", TermKind.Person, TermStatus.Locked,
            new TermForm("en", "Alice", Aliases: ["Ally"], Variants: ["Alicia"]),
            [new TermLabel("zh", "爱丽丝", ["艾丽丝"], IsLocked: true)], [], [], [], new GlossaryRule(), string.Empty,
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);

        var missing = Qa([QaSentence("s1", entry.Text, "某人来了。", confirmed: true)], [entry], [term],
            new QaOptions(TargetLanguageCode: "zh"));
        Assert.Equal(QaRuleKind.MissingLockedTerm, Assert.Single(missing).Rule);

        var satisfied = Qa([QaSentence("s1", entry.Text, "艾丽丝来了。", confirmed: true)], [entry], [term],
            new QaOptions(TargetLanguageCode: "zh"));
        Assert.Empty(satisfied);
    }

    [Fact]
    public void LockedTermWithoutTargetLanguageUsesLockedLabels()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Alice arrived.");
        TermConcept term = LockedTerm("Alice", "zh", "爱丽丝");

        Assert.Empty(Qa([QaSentence("s1", entry.Text, "爱丽丝来了。", confirmed: true)], [entry], [term],
            new QaOptions(CheckNumbers: false, CheckBrackets: false)));
        Assert.Single(Qa([QaSentence("s1", entry.Text, "某人来了。", confirmed: true)], [entry], [term],
            new QaOptions()));
    }

    [Fact]
    public void AcceptedTermsAreNotCheckedAsLocked()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Alice arrived.");
        TermConcept term = LockedTerm("Alice", "zh", "爱丽丝") with { Status = TermStatus.Accepted };

        Assert.Empty(Qa([QaSentence("s1", entry.Text, "某人来了。", confirmed: true)], [entry], [term],
            new QaOptions(TargetLanguageCode: "zh", CheckNumbers: false, CheckBrackets: false)));
    }

    [Fact]
    public void EmptyTranslationWarnsOnlyForConfirmedOriginals()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "First sentence.");

        QaIssue issue = Assert.Single(Qa([QaSentence("s1", entry.Text, "", confirmed: true)], [entry], []));
        Assert.Equal(QaRuleKind.EmptyTranslation, issue.Rule);
        Assert.Equal(QaSeverity.Warning, issue.Severity);

        Assert.Empty(Qa([QaSentence("s1", entry.Text, "", confirmed: false)], [entry], []));
        Assert.Empty(Qa([QaSentence("s1", entry.Text, "", confirmed: true)], [entry], [],
            new QaOptions(CheckEmptyTranslations: false)));
    }

    [Fact]
    public void UnresolvedOcrDiscrepancyIsReportedUntilOriginalIsConfirmed()
    {
        PageOcr page = new([OcrLineAt("Hello world.", .2)], [], [OcrLineAt("Hullo world.", .2)],
            [new PageRect(.15, .2, .45, .04)]);
        var ocr = new Dictionary<int, PageOcr> { [0] = page };
        SentenceOutlineEntry entry = Assert.Single(SentenceOutline.Create(ocr).Entries);

        var options = new QaOptions(CheckEmptyTranslations: false, CheckLockedTerms: false);
        QaIssue issue = Assert.Single(Qa([QaSentence(entry.Id, entry.Text, "", confirmed: false)], [entry], [],
            options, ocr));
        Assert.Equal(QaRuleKind.UnresolvedOcrDiscrepancy, issue.Rule);
        Assert.Equal(QaSeverity.Warning, issue.Severity);

        Assert.Empty(Qa([QaSentence(entry.Id, entry.Text, "", confirmed: true)], [entry], [], options, ocr));
        Assert.Empty(Qa([QaSentence(entry.Id, entry.Text, "", confirmed: false)], [entry], [],
            new QaOptions(CheckOcrDiscrepancies: false)));

        var paddleOnly = new Dictionary<int, PageOcr> { [0] = new([OcrLineAt("Hello world.", .2)], []) };
        Assert.Empty(Qa([QaSentence(entry.Id, entry.Text, "", confirmed: false)], [entry], [], options, paddleOnly));
    }

    [Fact]
    public void MissingNumberWarnsAndToleratesFullwidthDigits()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Volume 2 has 1,500 pages in 2024.");

        QaIssue issue = Assert.Single(Qa([QaSentence("s1", entry.Text, "第2卷有很多页。", confirmed: true)], [entry], []));
        Assert.Equal(QaRuleKind.MissingNumber, issue.Rule);
        Assert.Contains("1500", issue.Summary);
        Assert.Contains("2024", issue.Summary);

        Assert.Empty(Qa([QaSentence("s1", entry.Text, "第２卷有１５００页，共２０２４年。", confirmed: true)],
            [entry], []));
        Assert.Empty(TranslationQaEngine.MissingNumbers("3.5 kg", "3.5 公斤"));
        Assert.Equal(["7"], TranslationQaEngine.MissingNumbers("7 apples", "苹果"));
    }

    [Fact]
    public void UnbalancedBracketsWarnIncludingChinesePairs()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Bracket test.");

        QaIssue issue = Assert.Single(Qa([QaSentence("s1", entry.Text, "这是一个（测试。", confirmed: true)], [entry], []));
        Assert.Equal(QaRuleKind.UnbalancedBrackets, issue.Rule);
        Assert.Contains("）", issue.Detail);

        Assert.Single(Qa([QaSentence("s1", entry.Text, "多余的）括号。", confirmed: true)], [entry], []));
        Assert.Single(Qa([QaSentence("s1", entry.Text, "他说：“没有收尾。", confirmed: true)], [entry], []));
        Assert.Single(Qa([QaSentence("s1", entry.Text, "缺少【右括号。", confirmed: true)], [entry], []));

        Assert.Empty(Qa([QaSentence("s1", entry.Text, "这是（一个）【完整】「括号」『测试』《标题》“引用”。", confirmed: true)],
            [entry], []));
        Assert.Empty(TranslationQaEngine.FindUnbalancedBrackets(""));
        Assert.Equal(2, TranslationQaEngine.FindUnbalancedBrackets("（【").Length);
    }

    [Fact]
    public void QaRulesCanBeDisabledIndependently()
    {
        SentenceOutlineEntry entry = QaEntry("s1", "Alice has 3 cats (and a dog.");

        var all = Qa([QaSentence("s1", entry.Text, "爱丽丝来了（未闭合。", confirmed: true)], [entry],
            [LockedTerm("Alice", "zh", "爱丽丝")], new QaOptions(TargetLanguageCode: "zh"));
        Assert.Contains(all, issue => issue.Rule == QaRuleKind.MissingNumber);
        Assert.Contains(all, issue => issue.Rule == QaRuleKind.UnbalancedBrackets);
        Assert.DoesNotContain(all, issue => issue.Rule == QaRuleKind.MissingLockedTerm);

        var none = Qa([QaSentence("s1", entry.Text, "爱丽丝来了（未闭合。", confirmed: true)], [entry],
            [LockedTerm("Alice", "zh", "爱丽丝")],
            new QaOptions(TargetLanguageCode: "zh", CheckLockedTerms: false, CheckEmptyTranslations: false,
                CheckOcrDiscrepancies: false, CheckNumbers: false, CheckBrackets: false));
        Assert.Empty(none);
    }

    [Fact]
    public async Task RunQualityCheckUsesProjectStateAndFiltersPages()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 2);
        IReadOnlyList<SentenceOutlineEntry> firstPage = ApplyOcr(session, 0, "Alice arrived.");
        IReadOnlyList<SentenceOutlineEntry> secondPage = ApplyOcr(session, 1, "Bob left.");
        session.ConfirmSentenceOriginal(firstPage[0], "Alice arrived.");
        session.ConfirmSentenceTranslation(firstPage[0], "某人来了。");
        session.UpsertTerm(LockedTerm("Alice", "zh", "爱丽丝"));
        session.UpsertTerm(LockedTerm("Bob", "zh", "鲍勃"));

        var issues = session.RunQualityCheck(new QaOptions(TargetLanguageCode: "zh"));
        QaIssue term = Assert.Single(issues, issue => issue.Rule == QaRuleKind.MissingLockedTerm);
        Assert.Equal(firstPage[0].Id, term.SentenceId);
        Assert.Equal(0, term.Page);
        Assert.DoesNotContain(issues, issue => issue.Rule == QaRuleKind.EmptyTranslation);
        Assert.DoesNotContain(issues, issue => issue.SentenceId == secondPage[0].Id &&
            issue.Rule == QaRuleKind.MissingLockedTerm);

        session.ConfirmSentenceTranslation(firstPage[0], "爱丽丝来了。");
        Assert.DoesNotContain(session.RunQualityCheck(new QaOptions(TargetLanguageCode: "zh")),
            issue => issue.Rule == QaRuleKind.MissingLockedTerm);

        var pageFiltered = session.RunQualityCheck(new QaOptions(TargetLanguageCode: "zh", Pages: new HashSet<int> { 0 }));
        Assert.All(pageFiltered, issue => Assert.Equal(0, issue.Page));

        var disabled = session.RunQualityCheck(new QaOptions(CheckLockedTerms: false));
        Assert.DoesNotContain(disabled, issue => issue.Rule == QaRuleKind.MissingLockedTerm);
    }

    [Fact]
    public async Task RunQualityCheckReportsEmptyConfirmedTranslations()
    {
        using var files = new TestFiles();
        using DocumentSession session = await OpenAsync(files, 1);
        SentenceOutlineEntry entry = Assert.Single(ApplyOcr(session, 0, "Unfinished sentence."));
        session.ConfirmSentenceOriginal(entry, "Unfinished sentence.");

        QaIssue issue = Assert.Single(session.RunQualityCheck(new QaOptions()));
        Assert.Equal(QaRuleKind.EmptyTranslation, issue.Rule);
        Assert.Equal(entry.Id, issue.SentenceId);
        Assert.Equal(entry.Id, issue.Entry.Id);

        session.ConfirmSentenceTranslation(entry, "已完成。");
        Assert.Empty(session.RunQualityCheck(new QaOptions()));
    }
}
