using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public class OcrDifferenceTests
{
    [Fact]
    public void ReplacementUsesOnlyTheAffectedWordAndItsPaddleBox()
    {
        var number = Area(.31, .1);
        var paddle = Line("Total 150 units.", .10, .62) with
        {
            Words = [new("Total", Area(.10, .19)), new("150", number), new("units.", Area(.48, .24))]
        };
        var surya = paddle with { Text = "Total 130 units.", Words = [new("130", Area(.35, .1))] };
        var result = Compare(paddle, surya);

        Assert.Equal(new OcrTextDifference(6, 3), Assert.Single(result.PaddleDifferences));
        Assert.Equal(new OcrTextDifference(6, 3), Assert.Single(result.SuryaDifferences));
        Assert.Equal(number, Assert.Single(result.DifferenceRegions(0)));
        Assert.Empty(result.DifferenceRegions(1));
    }

    [Fact]
    public void SuryaInsertionKeepsTheMatchedOccurrenceOfARepeatedWord()
    {
        var inserted = Area(.38, .10);
        var paddle = Line("Please read this.", .1, .6) with
        {
            Words = [new("Please", Area(.1, .14)), new("read", Area(.25, .10)), new("this.", Area(.5, .20))]
        };
        var surya = paddle with
        {
            Text = "Please read read this.",
            Words = [paddle.Words[0], paddle.Words[1], new("read", inserted), paddle.Words[2]]
        };
        var result = Compare(paddle, surya);

        Assert.Empty(result.PaddleDifferences);
        Assert.Equal(new OcrTextDifference(12, 4), Assert.Single(result.SuryaDifferences));
        Assert.Equal(inserted, Assert.Single(result.DifferenceRegions(0)));
    }

    [Fact]
    public void MarksChineseCharactersAndPunctuationIndividuallyWithLineOnlyGeometry()
    {
        var paddle = Line("今天下雨。", .1, .60);
        var result = Compare(paddle, paddle with { Text = "今天下雪！" });
        OcrTextDifference[] differences = [new(3, 1), new(4, 1)];

        Assert.Equal(differences, result.PaddleDifferences);
        Assert.Equal(differences, result.SuryaDifferences);
        Assert.Equal(2, result.DifferenceRegions(0).Count);
        Assert.All(result.DifferenceRegions(0), region => Assert.True(region.Bounds.Width < .20));
        Assert.DoesNotContain(result.DifferenceRegions(0), region => region.Contains(new(.2, .218)));
    }

    [Fact]
    public void NormalizesWordSpacingAndWidthEvenWhenAnUnrelatedNumberDiffers()
    {
        var paddle = Line("News room 150.", .1, .60);
        var result = Compare(paddle, paddle with { Text = "Ｎｅｗｓｒｏｏｍ 130." });

        Assert.Equal(new OcrTextDifference(10, 3), Assert.Single(result.PaddleDifferences));
        Assert.Equal(new OcrTextDifference(9, 3), Assert.Single(result.SuryaDifferences));
        Assert.True(Assert.Single(result.DifferenceRegions(0)).Bounds.Width < .20);
    }

    [Fact]
    public void SuryaMathMarkupDoesNotHighlightAdjacentWordsOrMatchingNumbers()
    {
        var symbol = Area(.38, .03);
        var paddle = Line("Set μ = 0.8 today.", .1, .75) with
        {
            Words = [new("Set", Area(.1, .1)), new("μ", symbol), new("=", Area(.43, .02)),
                new("0.8", Area(.47, .08)), new("today.", Area(.65, .2))]
        };
        var surya = paddle with
        {
            Text = "Set <math>\\mu = 0.8</math> today.", Words = [paddle.Words[0], paddle.Words[^1]]
        };
        var result = Compare(paddle, surya);

        Assert.Equal("μ", string.Concat(result.PaddleDifferences.Select(diff => result.PaddleText.Substring(diff.Start, diff.Length))));
        Assert.Equal("\\mu", string.Concat(result.SuryaDifferences.Select(diff => result.SuryaText.Substring(diff.Start, diff.Length))));
        Assert.Equal(symbol, Assert.Single(result.DifferenceRegions(0)));
    }

    [Fact]
    public void ComparisonOfASelectedPartOfALineUsesTheSecondWordBox()
    {
        var second = Area(.48, .16);
        var paddle = Line("bad. bad.", .1, .54) with { Words = [new("bad", Area(.1, .16)), new("bad", second)] };
        var surya = paddle with { Text = "bad. mad.", Words = [paddle.Words[0], new("mad", second)] };
        var entry = Entry(paddle) with { Locations = [new(0, [second])] };
        var result = OcrComparison.Compare(entry, new Dictionary<int, PageOcr> { [0] = new([paddle], [], [surya]) });

        Assert.Equal("bad.", result.PaddleText);
        Assert.Equal("mad.", result.SuryaText);
        Assert.Equal(new OcrTextDifference(0, 3), Assert.Single(result.PaddleDifferences));
        Assert.Equal(second, Assert.Single(result.DifferenceRegions(0)));
    }

    [Fact]
    public void CrossPageChangesRetainGlobalTextOffsetsAndTheirActualPage()
    {
        var first = Line("This is", .10, .35);
        var second = Line("perfect.", .10, .40);
        var entry = new SentenceOutlineEntry("continued", 0, "This is perfect.", [new(0, [first.Region]), new(1, [second.Region])]);
        var result = OcrComparison.Compare(entry, new Dictionary<int, PageOcr>
        {
            [0] = new([first], [], [first]),
            [1] = new([second], [], [second with { Text = "precise." }])
        });

        Assert.Equal(new OcrTextDifference(8, 7), Assert.Single(result.PaddleDifferences));
        Assert.Empty(result.DifferenceRegions(0));
        Assert.Single(result.DifferenceRegions(1));
    }

    private static OcrComparison Compare(OcrLine paddle, OcrLine surya) =>
        OcrComparison.Compare(Entry(paddle), new Dictionary<int, PageOcr> { [0] = new([paddle], [], [surya]) });
    private static SentenceOutlineEntry Entry(OcrLine line) => new("sample", 0, line.Text, [new(0, [line.Region])]);
    private static OcrLine Line(string text, double x, double width) => new(text, Area(x, width), .95, []);
    private static PageQuad Area(double x, double width) => PageQuad.FromRect(new PageRect(x, .2, width, .035));
}
