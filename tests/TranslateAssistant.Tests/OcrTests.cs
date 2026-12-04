using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Tests;

public class OcrTests
{
    [Fact]
    public void SentenceSpanningTwoLinesCanBeSelectedFromEitherLine()
    {
        var map = SentenceMap.Create([Line("This sentence wraps", .1, .2, .5), Line("onto the next line.", .1, .23, .4)]);
        var first = map.Find(new PagePoint(.25, .21));
        Assert.Equal("This sentence wraps onto the next line.", first!.Text);
        Assert.Same(first, map.Find(new PagePoint(.25, .24)));
        Assert.Equal(2, first.Regions.Count);
        Assert.Null(map.Find(new PagePoint(.25, .226)));
    }

    [Fact]
    public void WordsDisambiguateTwoSentencesOnOneLine()
    {
        var line = Line("One ends. Two starts.", .1, .2, .4) with
        {
            Words = [Word("One", .1), Word("ends", .18), Word("Two", .31), Word("starts", .41)]
        };
        var map = SentenceMap.Create([line]);
        Assert.Equal("One ends.", map.Find(new PagePoint(.20, .21))!.Text);
        Assert.Equal("Two starts.", map.Find(new PagePoint(.33, .21))!.Text);
    }

    [Fact]
    public void MissingWordGeometryReturnsTheRecognizedFragment()
    {
        var map = SentenceMap.Create([Line("One ends. Two starts.", .1, .2, .4)]);
        Assert.Equal("One ends. Two starts.", map.Find(new PagePoint(.20, .21))!.Text);
    }

    [Fact]
    public void UnpunctuatedNeighboringLinesUseTheirOwnRecognizedFragments()
    {
        var map = SentenceMap.Create([Line("First agenda item", .1, .2, .45), Line("Second agenda item", .1, .23, .42)]);
        Assert.Equal("First agenda item", map.Find(new PagePoint(.2, .21))!.Text);
        Assert.Equal("Second agenda item", map.Find(new PagePoint(.2, .24))!.Text);
    }

    [Fact]
    public void FragmentsFromRealScansJoinEachVisualLineBeforeClickingAContinuedSentence()
    {
        var map = SentenceMap.Create([
            Line("This", .087, .167, .062), Line("sentence", .148, .167, .133),
            Line("can", .284, .169, .051), Line("be inspected", .340, .165, .182),
            Line("by", .088, .193, .039), Line("clicking", .124, .191, .114), Line("either", .238, .193, .090),
            Line("of its", .326, .192, .075), Line("two", .405, .194, .053), Line("lines", .461, .192, .072)]);
        var first = map.Find(new PagePoint(.3, .178));
        Assert.Equal("This sentence can be inspected by clicking either of its two lines", first!.Text);
        Assert.Same(first, map.Find(new PagePoint(.3, .202)));
    }

    [Fact]
    public void ParallelColumnsAreReadIndependently()
    {
        var map = SentenceMap.Create([
            Line("The left column", .1, .2, .33), Line("The right column", .55, .2, .33),
            Line("continues here.", .1, .23, .25), Line("stays separate.", .55, .23, .25)]);
        Assert.Equal("The left column continues here.", map.Find(new PagePoint(.15, .21))!.Text);
        Assert.Equal("The right column stays separate.", map.Find(new PagePoint(.60, .24))!.Text);
    }

    [Fact]
    public void AdjacentTilesStitchARepeatedPhraseOnce()
    {
        OcrLine left = Line("A long sentence crosses", .1, .2, .45);
        OcrLine right = Line("sentence crosses this boundary.", .36, .2, .5);
        var lines = OcrMerge.FromTiles([new TileLine(left, true), new TileLine(right, true)]);
        Assert.Equal("A long sentence crosses this boundary.", Assert.Single(lines).Text);
        Assert.Equal("A long sentence crosses this boundary.", SentenceMap.Create(lines).Find(new PagePoint(.8, .21))!.Text);
    }

    [Fact]
    public void AWordRepeatedInOverlappingTilesKeepsTheUnclippedRecognition()
    {
        OcrLine clipped = Line("alignment", .20, .2, .27) with { Score = .99 };
        OcrLine complete = Line("alignment", .19, .2, .30) with { Score = .93 };
        var lines = OcrMerge.FromTiles([new TileLine(clipped, true), new TileLine(complete, false)]);
        Assert.Equal(complete.Region, Assert.Single(lines).Region);
    }

    [Fact]
    public void OverlappingTilesReconcileConflictingReadingsOfTheSameLine()
    {
        OcrLine correct = Line("Total", .2, .2, .25) with { Score = .97 };
        OcrLine misread = Line("Tota1", .202, .201, .25) with { Score = .87 };
        var lines = OcrMerge.FromTiles([new TileLine(misread, false, 0), new TileLine(correct, false, 1)]);
        Assert.Equal("Total", Assert.Single(lines).Text);
    }

    [Fact]
    public void ManualCorrectionWinsWithoutDiscardingUnrelatedLines()
    {
        OcrLine existing = Line("A misspelled sentense.", .1, .2, .45);
        OcrLine unrelated = Line("Another sentence.", .1, .5, .4);
        OcrLine manual = Line("A misspelled sentence.", .1, .2, .45);
        var page = new PageOcr([existing, unrelated], []).WithSelection([manual]);
        var map = SentenceMap.Create(page.VisibleLines());
        Assert.Equal("A misspelled sentence.", map.Find(new PagePoint(.2, .21))!.Text);
        Assert.Equal("Another sentence.", map.Find(new PagePoint(.2, .51))!.Text);
        Assert.Equal(2, page.VisibleLines().Count);
    }

    [Fact]
    public void BoxedCorrectionKeepsNearbyTextWithoutDuplicatingTheOldMiddleWord()
    {
        var older = Line("left wrong right", .1, .2, .6) with
        {
            Words = [Word("left", .12), Word("wrong", .36), Word("right", .58)]
        };
        OcrLine fresh = Line("correct", .36, .2, .065);
        var selection = new PageRect(.33, .18, .12, .07);
        var page = new PageOcr([older], [], [older]);

        var updated = page.WithSelection([fresh], selection).WithSurya([fresh], selection);

        string[] expected = ["left", "correct", "right"];
        Assert.Equal(expected, updated.PrimaryLines().OrderBy(line => line.Region.Bounds.X).Select(line => line.Text));
        Assert.Equal(expected, updated.Surya!.OrderBy(line => line.Region.Bounds.X).Select(line => line.Text));
    }

    [Fact]
    public void SixHundredDpiTilesCoverThePageWithoutFullSizeBitmaps()
    {
        var tiles = OcrProcessor.Tiles(new PageSize(595, 842), PageRect.FullPage, 600).ToArray();
        Assert.True(tiles.Length > 1);
        Assert.All(tiles, tile => Assert.InRange(tile.Width * tile.Height, 1, 5_760_000));
        Assert.Equal(4959, tiles.Max(tile => tile.X + tile.Width));
        Assert.Equal(7017, tiles.Max(tile => tile.Y + tile.Height));
        Assert.Contains(tiles, tile => tile.X == 0 && tile.Y == 0);
        Assert.Contains(tiles, tile => tile.X > 0 && tile.X < tiles[0].Width && tile.Y == 0);
    }

    [Fact]
    public void WidePaddleTilesKeepKoreanLinesTogetherWithinTheRasterLimit()
    {
        var tiles = OcrProcessor.Tiles(new PageSize(595, 842), PageRect.FullPage, 600, preferFullWidth: true).ToArray();
        Assert.True(tiles.Length > 1);
        Assert.All(tiles, tile =>
        {
            Assert.Equal(0, tile.X);
            Assert.Equal(4959, tile.Width);
            Assert.InRange(tile.Width * tile.Height, 1, 5_760_000);
        });
        Assert.Equal(0, tiles[0].Y);
        Assert.Equal(7017, tiles[^1].Y + tiles[^1].Height);
        Assert.InRange(tiles[1].Y, 1, tiles[0].Height - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MultiLineCropKeepsEveryTileInsideTheSelectedPixelEdges(bool preferFullWidth)
    {
        var region = new PageRect(.1111, .2001, .5551, .5111);
        var tiles = OcrProcessor.Tiles(new PageSize(576, 720), region, 600, preferFullWidth).ToArray();

        Assert.True(tiles.Length > 1);
        Assert.Equal(534, tiles.Min(tile => tile.X));
        Assert.Equal(1201, tiles.Min(tile => tile.Y));
        Assert.Equal(3197, tiles.Max(tile => tile.X + tile.Width));
        Assert.Equal(4267, tiles.Max(tile => tile.Y + tile.Height));
    }

    private static OcrLine Line(string text, double x, double y, double width) =>
        new(text, PageQuad.FromRect(new PageRect(x, y, width, .023)), .98, []);

    private static OcrWord Word(string text, double x) =>
        new(text, PageQuad.FromRect(new PageRect(x, .2, .065, .023)));
}
