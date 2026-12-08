using System.Text.Json;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Tests;

public sealed class WorkbenchV2Tests
{
    [Fact]
    public void SelectionPaddingCentersPixelsInWhiteAndMapsCoordinatesBackExactly()
    {
        byte[] pixels = new byte[4 * 2 * 4];
        Array.Fill(pixels, (byte)0x20);
        var raster = new PixelRaster(4, 2, 16, pixels);

        PixelRaster padded = raster.PadWhite(10, 6, 10, 6);
        Assert.Equal(24, padded.Width);
        Assert.Equal(14, padded.Height);
        // Top-left border is white
        Assert.Equal(0xFF, padded.Pixels[0]);
        // First original pixel sits at (10, 6)
        Assert.Equal(0x20, padded.Pixels[6 * padded.Stride + 10 * 4]);

        var tile = new RasterArea(1000, 1000, 100, 200, 400, 200);
        (int padX, int padY) = OcrProcessor.SelectionPadding(tile.Width, tile.Height);
        double[][] rawCoords =
        [
            [padX + 20, padY + 10],
            [padX + 220, padY + 10],
            [padX + 220, padY + 60],
            [padX + 20, padY + 60]
        ];
        Assert.True(OcrProcessor.TryMap(rawCoords, tile, padX, padY, out PageQuad mapped));
        Assert.Equal(0.12, mapped.A.X, 4);
        Assert.Equal(0.21, mapped.A.Y, 4);
        Assert.Equal(0.32, mapped.C.X, 4);
        Assert.Equal(0.26, mapped.C.Y, 4);
    }

    [Fact]
    public void MultiRegionMergeDropsSubsumedEdgeSliverWhileKeepingSecondLine()
    {
        var line1 = new OcrLine("첫 번째 줄입니다.", PageQuad.FromRect(new(0.10, 0.20, 0.45, 0.03)), 0.96, []);
        var line2Full = new OcrLine("두 번째 줄입니다.", PageQuad.FromRect(new(0.10, 0.24, 0.45, 0.03)), 0.95, []);
        var line2Sliver = new OcrLine("뷁?", PageQuad.FromRect(new(0.10, 0.242, 0.12, 0.025)), 0.60, []);

        OcrLine[] merged = OcrMerge.FromTiles(
        [
            new TileLine(line1, NearTileEdge: false, TileIndex: 0),
            new TileLine(line2Sliver, NearTileEdge: false, TileIndex: 0),
            new TileLine(line2Full, NearTileEdge: false, TileIndex: 1)
        ]);

        Assert.Equal(2, merged.Length);
        Assert.Contains(merged, line => line.Text == line1.Text);
        Assert.Contains(merged, line => line.Text == line2Full.Text);
        Assert.DoesNotContain(merged, line => line.Text == line2Sliver.Text);
    }

    [Fact]
    public void PiActivityReadsThinkingDeltaAndToolDetail()
    {
        using var thinking = JsonDocument.Parse("""{"event":"thinking_delta","text":"检查第 2 页"}""");
        using var tool = JsonDocument.Parse("""{"event":"tool_started","id":"t1","tool":"list_sentences","page":2,"detail":"第 2 页 · different"}""");

        Assert.Equal(new(AgentActivityKind.ThinkingDelta, Text: "检查第 2 页"),
            PiProjectAgent.ReadActivity(thinking.RootElement));
        Assert.Equal(new(AgentActivityKind.ToolStarted, ToolId: "t1", Tool: "list_sentences", Page: 2, Detail: "第 2 页 · different"),
            PiProjectAgent.ReadActivity(tool.RootElement));
    }

    [Fact]
    public void KoreanMorphologyRecombinerHandlesErinAndNegationPatterns()
    {
        // K03 & K04: 에린이 겨우 진정하고 말했다.
        AnalysisToken[] tokens =
        [
            new("t0", "에린이", new(0, 3), "에린", "PROPN", "NNP+JKS", []),
            new("t1", "겨우", new(4, 6), "겨우", "ADV", "MAG", []),
            new("t2", "진정하고", new(7, 11), "진정하다", "VERB", "NNG+XSV+EC", []),
            new("t3", "말했다", new(12, 15), "말하다", "VERB", "NNG+XSV+EP+EF", [])
        ];
        AnalysisMorpheme[] morphemes =
        [
            new("m0", "t0", "에린", "NNP", AnalysisMorphemeMapping.Exact, new(0, 2), ""),
            new("m1", "t0", "이", "JKS", AnalysisMorphemeMapping.Exact, new(2, 3), ""),
            new("m2", "t2", "진정", "NNG", AnalysisMorphemeMapping.Exact, new(7, 9), ""),
            new("m3", "t2", "하", "XSV", AnalysisMorphemeMapping.Exact, new(9, 10), ""),
            new("m4", "t2", "고", "EC", AnalysisMorphemeMapping.Exact, new(10, 11), ""),
            new("m5", "t3", "말", "NNG", AnalysisMorphemeMapping.Exact, new(12, 13), ""),
            new("m6", "t3", "하", "XSV", AnalysisMorphemeMapping.Shared, new(13, 14), ""),
            new("m7", "t3", "였", "EP", AnalysisMorphemeMapping.Shared, new(13, 14), ""),
            new("m8", "t3", "다", "EF", AnalysisMorphemeMapping.Exact, new(14, 15), "")
        ];

        Assert.Equal("진정하다", KoreanMorphologyRecombiner.RecombineTokenLemma(morphemes[2..5], "진정하고"));
        Assert.Equal("말하다", KoreanMorphologyRecombiner.RecombineTokenLemma(morphemes[5..9], "말했다"));

        AnalysisMorpheme[] annotated = KoreanMorphologyRecombiner.AnnotateLexicalForms(tokens, morphemes);
        Assert.Equal("진정하다", annotated[2].LexicalForm);
        Assert.Equal("진정하다", annotated[3].LexicalForm);
        Assert.Equal("말하다", annotated[5].LexicalForm);
        Assert.Equal("过去时", annotated[7].LexicalForm);

        // K05: 들리지 않았다 (-지 않다 negation pattern)
        AnalysisToken[] negTokens =
        [
            new("t0", "들리지", new(0, 3), "들리다", "VERB", "VV+EC", []),
            new("t1", "않았다", new(4, 7), "않다", "AUX", "VX+EP+EF", [])
        ];
        AnalysisMorpheme[] negMorphemes =
        [
            new("m0", "t0", "들리", "VV", AnalysisMorphemeMapping.Exact, new(0, 2), ""),
            new("m1", "t0", "지", "EC", AnalysisMorphemeMapping.Exact, new(2, 3), ""),
            new("m2", "t1", "않", "VX", AnalysisMorphemeMapping.Exact, new(4, 5), ""),
            new("m3", "t1", "았", "EP", AnalysisMorphemeMapping.Exact, new(5, 6), ""),
            new("m4", "t1", "다", "EF", AnalysisMorphemeMapping.Exact, new(6, 7), "")
        ];
        AnalysisGrammarPattern[] patterns = KoreanMorphologyRecombiner.ExtractPatterns(negTokens, negMorphemes);
        Assert.Contains(patterns, p => p.Pattern == "-지 않다" && p.Category == "否定构式");
    }

    [Fact]
    public void PosTagsExposeBilingualLabelsAndCautionNotes()
    {
        Assert.Equal("NNP · 专有名词", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Bilingual));
        Assert.Equal("专有名词", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Chinese));
        Assert.Equal("NNP", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Abbreviation));
        Assert.Contains("不等于人物实体识别", AnalysisPosTags.Lookup("NNP")?.Caution);
        Assert.Contains("不排除作品术语", AnalysisPosTags.Lookup("NNG")?.Caution);
        Assert.NotEqual(AnalysisPosTags.Lookup("JKS")?.ChineseName, AnalysisPosTags.Lookup("JX")?.ChineseName);
        Assert.NotEqual(AnalysisPosTags.Lookup("EP")?.ChineseName, AnalysisPosTags.Lookup("EF")?.ChineseName);
    }

    [Fact]
    public async Task TerminologySupportsAntiSpoilerFilteringHomonymsAndPersistence()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");

        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린이"));
        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린은"));
        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린을"));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var page1Term = new TermConcept(
            "term-001", TermKind.Person, TermStatus.Locked,
            new TermForm("ko", "에린", "에린", "NNP", "PROPN"),
            [new TermLabel("zh", "艾琳", IsLocked: true)],
            [new TermOccurrence(0, "s1", "에린이 겨우 진정하고 말했다.")],
            [new TermEvidence("User", "已确认人物")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "主角之一", now, now);
        var futureTerm = new TermConcept(
            "term-002", TermKind.WorldConcept, TermStatus.Accepted,
            new TermForm("ko", "세계수", "세계수", "NNG", "NOUN"),
            [new TermLabel("zh", "世界树")],
            [new TermOccurrence(5, "s99", "세계수의 비밀이 밝혀졌다.")],
            [new TermEvidence("User", "后续章节剧透")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "世界核心", now, now);
        var unconfirmedCandidate = new TermConcept(
            "term-003", TermKind.WorldConcept, TermStatus.Candidate,
            new TermForm("ko", "빛", "빛", "NNG", "NOUN"),
            [new TermLabel("zh", "光")],
            [new TermOccurrence(0, "s2", "어느 날 빛이 내렸다.")],
            [new TermEvidence("NLP", "单句证据不足")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "", now, now);

        session.UpsertTerms([page1Term, futureTerm, unconfirmedCandidate]);

        // T10: Spoiler-safe mode at page 0 hides page 5 term
        IReadOnlyList<TermConcept> visiblePage0 = session.GetTerms(maxPage: 0);
        Assert.Contains(visiblePage0, t => t.Id == "term-001");
        Assert.DoesNotContain(visiblePage0, t => t.Id == "term-002");

        // T11: Only confirmed + explicitly opted-in terms enter Kiwi user dictionary; candidate never enters
        IReadOnlyList<string> kiwiWords = session.GetKiwiUserWords(currentPage: 0, spoilerSafe: true);
        Assert.Equal(["에린"], kiwiWords);

        // Save and reopen .taproj verifies persistence
        string path = files.PathFor("terms.taproj");
        await session.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        Assert.Equal(3, reopened.GetTerms().Count);
        Assert.Equal("艾琳", reopened.FindTermMatch("에린이", maxPage: 0)?.PreferredTranslation("zh"));
    }
}
