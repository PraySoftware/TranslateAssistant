using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class OcrComparisonTests
{
    [Fact]
    public void ComparesOnlyTheWordsInTheTargetSentence()
    {
        var first = Line("First sentence.", .10, .28);
        var second = Line("Second sentence.", .41, .31);
        var alternate = Line("First sentence. Second sentence.", .10, .62) with
        {
            Words = [new("First", Area(.10, .10)), new("sentence.", Area(.21, .17)),
                new("Second", Area(.41, .13)), new("sentence.", Area(.55, .17))]
        };
        var pages = new Dictionary<int, PageOcr> { [0] = new([first, second], [], [alternate]) };
        OcrComparison result = OcrComparison.Compare(Entry(first), pages);
        Assert.Equal(OcrAgreement.Match, result.Agreement);
        Assert.Equal("First sentence.", result.SuryaText);
    }

    [Theory]
    [InlineData("오늘 아침 책을 읽었다.")]
    [InlineData("오늘 아침 책을 정말 열심히 읽었다.")]
    public void UsesTheSameTextBoundsToSliceAWholeRowWordWhenBuildingAndComparingASentence(string sentence)
    {
        var paddle = Line(sentence + " 또 편지를 썼다.", .10, .80) with
        {
            Words = [new(sentence + " 또 편지를 썼다.", Area(.135, .73))]
        };
        var surya = Line(sentence, .12, .46);
        var pages = new Dictionary<int, PageOcr> { [0] = new([paddle], [], [surya]) };
        var entry = Assert.Single(SentenceOutline.Create(pages).Entries, item => item.Text == sentence);

        OcrComparison result = OcrComparison.Compare(entry, pages);

        Assert.Equal(sentence, result.PaddleText);
        Assert.Equal(sentence, result.SuryaText);
        Assert.Equal(OcrAgreement.Match, result.Agreement);
    }

    [Fact]
    public void SegmentationAndWidthDifferencesAloneDoNotMarkARowRed()
    {
        var paddle = Line("Weekly report", .10, .38);
        var pages = new Dictionary<int, PageOcr>
        {
            [0] = new([paddle], [], [Line("Ｗｅｅｋｌｙ", .10, .20), Line("report", .31, .17)])
        };
        Assert.Equal(OcrAgreement.Match, OcrComparison.Compare(Entry(paddle), pages).Agreement);
    }

    [Fact]
    public void DistinguishesUncomparedRegionsFromDifferentOrMissingText()
    {
        var paddle = Line("Total 150.", .10, .28);
        var pages = new Dictionary<int, PageOcr> { [0] = new([paddle], []) };
        var entry = Entry(paddle);
        Assert.Equal(OcrAgreement.Unchecked, OcrComparison.Compare(entry, pages).Agreement);
        pages[0] = pages[0] with { Surya = [], SuryaCoverage = [new PageRect(.6, .6, .2, .2)] };
        Assert.Equal(OcrAgreement.Unchecked, OcrComparison.Compare(entry, pages).Agreement);
        pages[0] = pages[0] with { SuryaCoverage = null };
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(entry, pages).Agreement);
        pages[0] = pages[0] with { Surya = [Line("Total 130.", .10, .28)] };
        var result = OcrComparison.Compare(entry, pages);
        Assert.Equal(OcrAgreement.Different, result.Agreement);
        Assert.Equal("Total 150.", result.PaddleText);
        Assert.Equal("Total 130.", result.SuryaText);
    }

    [Fact]
    public void ALineFoundOnlyBySuryaIsAvailableInTheOutlineAndFlagged()
    {
        var alternate = Line("Only one engine saw this.", .10, .52);
        var pages = new Dictionary<int, PageOcr> { [0] = new([], [], [alternate]) };
        Assert.Equal(alternate, Assert.Single(pages[0].VisibleLines()));
        var result = OcrComparison.Compare(Entry(alternate), pages);
        Assert.Equal(OcrAgreement.Different, result.Agreement);
        Assert.Empty(result.PaddleText);
        Assert.Equal(alternate.Text, result.SuryaText);
    }

    [Fact]
    public async Task SavedSuryaSelectionUsesItsOwnReadingWhileNearbyPaddleTextRemainsComparable()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var outside = Line("Outside the selection.", .10, .30);
        var korean = Line("연구 결과를 확인했습니다.", .55, .32);
        var previous = Line("연구 결파를 확인했슴니다.", .55, .32);
        session.TryApplyOcr(0, [outside, Line("Incorrect Paddle reading.", .55, .32)], false, default);
        session.TryApplySurya(0, [outside, previous], null, default);
        session.TryApplyOcr(0, [korean], true, default, OcrEngine.Surya);

        string path = files.PathFor("korean-selection.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        Dictionary<int, PageOcr> pages = restored.State.Ocr;
        SentenceOutline outline = SentenceOutline.Create(pages);
        var entry = Assert.Single(outline.Entries, item => item.Text == "연구 결과를 확인했습니다.");
        OcrComparison selected = OcrComparison.Compare(entry, pages);
        Assert.Equal(OcrAgreement.Unchecked, selected.Agreement);
        Assert.True(selected.ShowUncomparedSurya);
        Assert.Empty(selected.PaddleText);
        Assert.Equal("연구 결과를 확인했습니다.", selected.SuryaText);
        Assert.Equal("연구 결과를 확인했습니다.", OcrSelectionText.Read(pages[0], korean.Region.Bounds, preferSurya: true));
        Assert.Equal(OcrAgreement.Match, OcrComparison.Compare(Entry(outside), pages).Agreement);
    }

    [Fact]
    public async Task SuryaResultsWaitForPaddleBeforeFlaggingAComparisonDifference()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var alternate = Line("Only Surya found this.", .10, .50);
        session.TryApplySurya(0, [alternate], null, default, comparisonPending: true);

        string path = files.PathFor("pending-comparison.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        var entry = Assert.Single(SentenceOutline.Create(restored.State.Ocr).Entries);
        OcrComparison pending = OcrComparison.Compare(entry, restored.State.Ocr);
        Assert.Equal(OcrAgreement.Unchecked, pending.Agreement);
        Assert.True(pending.ShowUncomparedSurya);
        Assert.Equal("Only Surya found this.", pending.SuryaText);

        restored.TryApplyOcr(0, [], false, default);
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(entry, restored.State.Ocr).Agreement);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RerunWaitsForBothFreshReadingsBeforeComparing(bool suryaFirst)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var stale = Line("Previous reading.", .10, .40);
        var fresh = Line("Current reading.", .10, .40);
        session.TryApplyOcr(0, [stale], false, default);
        session.TryApplySurya(0, [stale], null, default);

        if (suryaFirst)
            session.TryApplySurya(0, [fresh], null, default, comparisonPending: true);
        else
            session.TryApplyOcr(0, [fresh], false, default, comparisonPending: true);
        Assert.Equal(OcrAgreement.Unchecked, OcrComparison.Compare(Entry(fresh), session.State.Ocr).Agreement);

        if (suryaFirst)
            session.TryApplyOcr(0, [fresh], false, default);
        else
            session.TryApplySurya(0, [fresh], null, default);
        Assert.Equal(OcrAgreement.Match, OcrComparison.Compare(Entry(fresh), session.State.Ocr).Agreement);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KoreanBoxReplacesTheSuryaOnlyReadingAndPreservesNearbyResults(bool paddleEmpty)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var outside = Line("Earlier result.", .10, .30);
        var legacy = Line("이전 인식 결과입니다.", .50, .40);
        var fresh = Line("현재 결과입니다.", .52, .22);
        session.TryApplyOcr(0, [outside, legacy], false, default);
        session.TryApplySurya(0, [outside, legacy], null, default);
        session.TryApplyOcr(0, [legacy], true, default, OcrEngine.Surya);
        session.ConfirmSentenceTranslation(Entry(outside), "已确认");
        var region = new PageRect(.48, .18, .45, .08);

        session.TryApplyKoreanComparison(0, [fresh], OcrEngine.Surya, region, true, default);
        var entry = Assert.Single(SentenceOutline.Create(session.State.Ocr).Entries, item => item.Text == fresh.Text);
        Assert.Equal(OcrAgreement.Unchecked, OcrComparison.Compare(entry, session.State.Ocr).Agreement);
        Assert.Equal(OcrAgreement.Match, OcrComparison.Compare(Entry(outside), session.State.Ocr).Agreement);

        session.TryApplyKoreanComparison(0, paddleEmpty ? [] : [fresh], OcrEngine.Paddle, region, false, default);
        OcrComparison comparison = OcrComparison.Compare(entry, session.State.Ocr);
        Assert.Equal(paddleEmpty ? OcrAgreement.Different : OcrAgreement.Match, comparison.Agreement);
        Assert.Equal(paddleEmpty ? string.Empty : fresh.Text, comparison.PaddleText);
        Assert.Equal(fresh.Text, comparison.SuryaText);
        Assert.Equal("已确认", session.GetSentenceEdit(Entry(outside))?.Translation);
    }

    [Fact]
    public async Task KoreanBoxPreservesTheUnselectedPartsOfAnOlderLineWithoutWordBoxes()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var legacy = Line("LEFT MIDDLE RIGHT", .10, .60);
        var fresh = Line("가운데", .34, .13);
        session.TryApplyOcr(0, [legacy], false, default, OcrEngine.Surya);
        var region = new PageRect(.10 + .60 * 5 / 17, .18, .60 * 7 / 17, .08);

        session.TryApplyKoreanComparison(0, [fresh], OcrEngine.Paddle, region, true, default);

        Assert.Equal(["LEFT", "가운데", "RIGHT"], session.State.Ocr[0].VisibleLines()
            .OrderBy(line => line.Region.Bounds.X).Select(line => line.Text));
    }

    [Fact]
    public void ExtractingWordsKeepsPunctuationFromTheUnderlyingEngineText()
    {
        var paddle = Line("One ends. Two starts.", .10, .62) with
        {
            Words = [new("One", Area(.10, .09)), new("ends", Area(.20, .17)),
                new("Two", Area(.42, .11)), new("starts", Area(.54, .18))]
        };
        var alternate = Line("One ends.", .10, .27);
        var pages = new Dictionary<int, PageOcr> { [0] = new([paddle], [], [alternate]) };
        var entry = new SentenceOutlineEntry("first", 0, "One ends.", [new(0, [Area(.10, .27)])]);
        var result = OcrComparison.Compare(entry, pages);
        Assert.Equal("One ends.", result.PaddleText);
        Assert.Equal(OcrAgreement.Match, result.Agreement);
    }

    [Fact]
    public void SupplementalWordsAreKeptEvenWhenTheOtherEngineReadsPartOfTheirLine()
    {
        var paddle = Line("Approved.", .10, .24);
        var alternate = Line("Approved. Extra sentence.", .10, .64) with
        {
            Words = [new("Approved", Area(.10, .24)), new("Extra", Area(.36, .14)), new("sentence", Area(.52, .22))]
        };
        var pages = new Dictionary<int, PageOcr> { [0] = new([paddle], [], [alternate]) };
        var outline = SentenceOutline.Create(pages);
        var supplemental = Assert.Single(outline.Entries, entry => entry.Text == "Extra sentence.");
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(supplemental, pages).Agreement);
        Assert.Equal(supplemental.Id, outline.Find(0, new PagePoint(.66, .217))?.Id);
    }

    [Fact]
    public void LineOnlyComparisonDoesNotMatchTheSameWordsAtADifferentPosition()
    {
        var paddle = Line("Alpha.", .10, .25);
        var alternate = Line("Omega. Alpha.", .10, .53);
        var pages = new Dictionary<int, PageOcr> { [0] = new([paddle], [], [alternate]) };
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(Entry(paddle), pages).Agreement);
    }

    [Fact]
    public async Task ProjectPreservesRawReadingsAndSentenceEditsSeparately()
    {
        using var files = new TestFiles();
        string pdf = files.WritePdf();
        using var input = File.OpenRead(pdf);
        using var session = await DocumentSession.ImportAsync(input, "scan.pdf");
        var line = Line("Total 150.", .10, .28);
        var entry = Entry(line);
        session.TryApplyOcr(0, [line], false, default);
        session.TryApplySurya(0, [Line("Total 130.", .10, .28)], null, default);
        session.SetSentenceEdit(entry, "Total 150 units.", "总计 150 件。");

        string path = files.PathFor("checked.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        Assert.Equal("Total 150.", Assert.Single(restored.State.Ocr[0].Automatic).Text);
        OcrLine alternate = Assert.Single(restored.State.Ocr[0].Surya!);
        Assert.Equal("Total 130.", alternate.Text);
        Assert.Equal(OcrEngine.Surya, alternate.Engine);
        Assert.Equal("Total 150 units.", restored.GetSentenceEdit(entry)?.OriginalText);
        Assert.Equal("总计 150 件。", restored.GetSentenceEdit(entry)?.Translation);
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(entry, restored.State.Ocr).Agreement);
    }

    private static SentenceOutlineEntry Entry(OcrLine line) => new("0-sample", 0, line.Text, [new(0, [line.Region])]);
    private static OcrLine Line(string text, double x, double width) => new(text, Area(x, width), .95, []);
    private static PageQuad Area(double x, double width) => PageQuad.FromRect(new PageRect(x, .2, width, .035));
}
