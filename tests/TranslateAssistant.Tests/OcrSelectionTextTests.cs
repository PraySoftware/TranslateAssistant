using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public sealed class OcrSelectionTextTests
{
    [Fact]
    public void BoxedResultReadsWordFragmentsInTheOrderOfTheirRows()
    {
        OcrLine[] fragments = [
            Fragment("line.", .29, .21), Fragment("First", .12, .216), Fragment("selected", .20, .212),
            Fragment("selected", .20, .267), Fragment("Second", .12, .261), Fragment("line.", .29, .263)];

        Assert.Equal(string.Join(Environment.NewLine, "First selected line.", "Second selected line."),
            OcrSelectionText.FormatRows(fragments));

        static OcrLine Fragment(string text, double x, double y) => new(text,
            PageQuad.FromRect(new(x, y, .07, .03)), .99, []);
    }

    [Fact]
    public void SelectionKeepsTheOriginalSeparatorBetweenAdjacentWordFragments()
    {
        var line = Line("A café opens today.",
            new("A", Box(.10, .13)), new("ca", Box(.17, .23)), new("fé", Box(.23, .30)),
            new("opens", Box(.35, .51)), new("today.", Box(.56, .75)));

        Assert.Equal("café opens", OcrSelectionText.Read(new([line], []), new(.16, .18, .36, .09)));
    }

    [Fact]
    public void SelectedCjkCharactersRemainAdjacentAndExcludeOtherWords()
    {
        var line = Line("我爱中文课", new("我", Box(.10, .14)), new("爱", Box(.15, .19)),
            new("中", Box(.20, .24)), new("文", Box(.25, .29)), new("课", Box(.30, .34)));

        Assert.Equal("中文", OcrSelectionText.Read(new([line], []), new(.197, .18, .095, .09)));
    }

    [Fact]
    public void SelectionDoesNotHitAnEmptyCornerOfAnAngledWordBox()
    {
        var angled = new PageQuad(new(.20, .20), new(.50, .40), new(.48, .43), new(.18, .23));
        var line = new OcrLine("diagonal", angled, .99, [new("diagonal", angled)]);

        Assert.Empty(OcrSelectionText.Read(new([line], []), new(.42, .22, .06, .05)));
        Assert.Equal("diagonal", OcrSelectionText.Read(new([line], []), new(.31, .285, .04, .045)));
    }

    [Fact]
    public void PreferredEngineCanSupplyKoreanOrFallBackWhenTheSelectionHasNoReading()
    {
        var paddle = Line("한 국", new OcrWord("한 국", Box(.20, .30)));
        var surya = Line("한국", new OcrWord("한국", Box(.20, .30)));
        var page = new PageOcr([paddle], [], [surya]);
        var selection = new PageRect(.19, .18, .12, .09);

        Assert.Equal("한 국", OcrSelectionText.Read(page, selection));
        Assert.Equal("한국", OcrSelectionText.Read(page, selection, preferSurya: true));
        Assert.Equal("한 국", OcrSelectionText.Read(page with { Surya = [] }, selection, preferSurya: true));
    }

    [Fact]
    public void LineOnlyOcrCanSupplyACompleteLineButDoesNotGuessTheTextInASmallCrop()
    {
        var page = new PageOcr([Line("Entire line")], []);

        Assert.Equal("Entire line", OcrSelectionText.Read(page, new(.08, .18, .8, .09)));
        Assert.Empty(OcrSelectionText.Read(page, new(.19, .18, .12, .09)));
    }

    private static PageQuad Box(double left, double right) => PageQuad.FromRect(new(left, .20, right - left, .05));

    private static OcrLine Line(string text, params OcrWord[] words) => new(text, Box(.10, .78), .99, words);
}
