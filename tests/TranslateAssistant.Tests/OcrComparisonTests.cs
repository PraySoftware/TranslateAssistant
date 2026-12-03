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
        Assert.Equal("Total 130.", Assert.Single(restored.State.Ocr[0].Surya!).Text);
        Assert.Equal("Total 150 units.", restored.GetSentenceEdit(entry)?.OriginalText);
        Assert.Equal("总计 150 件。", restored.GetSentenceEdit(entry)?.Translation);
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(entry, restored.State.Ocr).Agreement);
    }

    private static SentenceOutlineEntry Entry(OcrLine line) => new("0-sample", 0, line.Text, [new(0, [line.Region])]);
    private static OcrLine Line(string text, double x, double width) => new(text, Area(x, width), .95, []);
    private static PageQuad Area(double x, double width) => PageQuad.FromRect(new PageRect(x, .2, width, .035));
}
