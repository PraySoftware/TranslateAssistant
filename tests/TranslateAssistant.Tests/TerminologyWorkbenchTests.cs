using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Tests;

public sealed class TerminologyWorkbenchTests
{
    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1-11")]
    [InlineData("4-2")]
    [InlineData("1,,3")]
    [InlineData("1-")]
    [InlineData("1-3-5")]
    [InlineData("a")]
    public void InvalidRangeNeverFallsBackToFullBook(string input) =>
        Assert.Null(TerminologyScanner.ParsePages(input, 10));

    [Fact]
    public async Task ScanCountsOnlySelectedPagesAndPreservesEarlierEvidence()
    {
        var pages = TerminologyScanner.ParsePages(" 2 – 3，3, 5 ", 5)!;
        Assert.Equal([2, 3, 5], pages.Order());
        AgentSentence[] sentences =
        [
            Sentence(1, "다람쥐"), Sentence(2, "에린은 다람쥐"), Sentence(3, "에린이"),
            Sentence(4, "다람쥐"), Sentence(5, "에린을")
        ];
        var existing = Term() with { Occurrences = [new TermOccurrence(0, "old", "에린")] };
        var found = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [], new NameSegmenter()));
        Assert.Equal("에린", found.PrimaryForm.Lemma);
        Assert.Equal([1, 2, 4], found.Occurrences.Select(o => o.Page));
        var updated = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [existing], new NameSegmenter()));
        Assert.Equal([0, 1, 2, 4], updated.Occurrences.Select(o => o.Page));
        Assert.Equal(TermStatus.Locked, updated.Status);
        Assert.Equal("精灵", updated.Category);
        Assert.Equal("Erin", updated.PreferredTranslation("en"));
        Assert.Empty(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [updated], new NameSegmenter()));
        var one = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences,
            TerminologyScanner.ParsePages("5", 5)!, AnalysisLanguage.Korean, [existing], new NameSegmenter()));
        Assert.Equal([0, 4], one.Occurrences.Select(o => o.Page));

        static AgentSentence Sentence(int page, string text) => new($"s{page}", page, text, text, null, [], true, false);
    }

    private sealed class NameSegmenter : ICjkNlpSegmenter
    {
        public string Version => "fixture";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token) =>
            Task.FromResult<CjkNlpResult?>(new([], [
                new("m0", "t0", "에린", "NNP", "exact", new(0, 2), ""),
                new("m1", "t0", text[2..3], "JX", "exact", new(2, 3), "")
            ], Version));
    }

    [Fact]
    public async Task MultilingualTermsRoundTripAndUseOnlyTheRequestedTranslation()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var term = Term();
        var labels = term.EditLabels(new Dictionary<string, string>
            { ["zh"] = " 艾琳 ", ["ja"] = "エリン" }, TermStatus.Locked);
        Assert.All(labels, l => Assert.True(l.IsLocked));
        Assert.Equal("保留注释", labels.Single(l => l.Language == "en").Notes);
        session.UpsertTerm(term with { Labels = labels });
        string path = files.PathFor("multi.taproj");
        await session.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        var json = reopened.ExportTerminologyJson();
        session.DeleteTerm(term.Id);
        Assert.Equal(1, session.ImportTerminologyJson(json));
        var restored = Assert.Single(session.GetTerms());
        Assert.Equal("精灵", restored.Category);
        Assert.Equal("艾琳", restored.PreferredTranslation("zh"));
        Assert.Equal("エリン", restored.PreferredTranslation("ja"));
        Assert.Null(restored.PreferredTranslation("ko"));
        Assert.Equal("Erin", Assert.Single(session.GetActiveAssistantGlossary("English")).Translation);
        Assert.Equal("精灵", Assert.Single(session.GetActiveAssistantGlossary("日文")).Kind);
        Assert.Equal("エリン", Assert.Single(session.GetActiveAnalysisTermHints("ja", "ko")).PreferredTranslation);
        var edited = restored.EditLabels(new Dictionary<string, string> { ["zh"] = "" }, TermStatus.Accepted);
        Assert.Equal(2, edited.Length);
        Assert.All(edited, label => Assert.False(label.IsLocked));
        session.UpsertTerm(restored with { Labels = edited });
        Assert.Empty(session.GetActiveAssistantGlossary("简体中文"));
    }

    [Fact]
    public async Task LateScanCannotOverwriteManualEditsOrRestoreDeletedEntries()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        session.UpsertTerm(Term());
        var old = session.GetTerms();
        session.UpsertTerm(old.Single() with { CustomKind = "角色" });
        Assert.Equal(0, session.ApplyTermScan(old, old));
        Assert.Equal("角色", session.GetTerms().Single().Category);
        session.DeleteTerm("erin");
        Assert.Equal(0, session.ApplyTermScan(old, old));
        Assert.Empty(session.GetTerms());
    }

    private static TermConcept Term() => new("erin", TermKind.Other, TermStatus.Locked, new TermForm("ko", "에린"),
        [new TermLabel("en", "Erin", Notes: "保留注释")], [], [], [], new GlossaryRule(), "",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { CustomKind = "精灵" };
}
