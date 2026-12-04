using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public class OcrCharacterDifferenceTests
{
    [Fact]
    public void HighlightsTheMissingSpaceAfterACommaWithoutCreatingPdfDisagreement()
    {
        var comparison = Compare("한국, 다음.", "한국,다음.");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(new OcrTextDifference(3, 1), Assert.Single(paddle));
        Assert.Empty(surya);
        Assert.Equal(OcrAgreement.Match, comparison.Agreement);
        Assert.Empty(comparison.PaddleDifferences);
        Assert.Empty(comparison.SuryaDifferences);
        Assert.Empty(comparison.DifferenceRegions(0));
    }

    [Fact]
    public void HighlightsOnlyTheChangedKoreanSyllable()
    {
        var comparison = Compare("대한민국에서.", "대한민극에서.");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(new OcrTextDifference(3, 1), Assert.Single(paddle));
        Assert.Equal(new OcrTextDifference(3, 1), Assert.Single(surya));
    }

    [Fact]
    public void HighlightsTheChangedLetterInsideAnEnglishWord()
    {
        var comparison = Compare("He spells trace.", "He spells track.");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(new OcrTextDifference(14, 1), Assert.Single(paddle));
        Assert.Equal(new OcrTextDifference(14, 1), Assert.Single(surya));
        Assert.Equal("trace", Text(comparison.PaddleText, comparison.PaddleDifferences));
        Assert.Equal("track", Text(comparison.SuryaText, comparison.SuryaDifferences));
    }

    [Fact]
    public void AlignsUnchangedTextAcrossPunctuationDeletionAndSubstitution()
    {
        var comparison = Compare("Hello, world!", "Hello world?");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal([new(5, 1), new(12, 1)], paddle);
        Assert.Equal(new OcrTextDifference(11, 1), Assert.Single(surya));
    }

    [Fact]
    public void UsesCanonicalEquivalenceAndKeepsTheEntireChangedEmojiGrapheme()
    {
        const string first = "👩🏽‍💻";
        const string second = "👩🏼‍💻";
        var comparison = Compare($"Cafe\u0301 {first}.", $"Café {second}.");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(new OcrTextDifference(6, first.Length), Assert.Single(paddle));
        Assert.Equal(new OcrTextDifference(5, second.Length), Assert.Single(surya));
    }

    [Fact]
    public void SkipsSuryaMathDelimitersWhileComparingTheirContents()
    {
        var comparison = Compare("Set μ today.", "Set <math>\\mu</math> today.");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal("μ", Text(comparison.PaddleText, paddle));
        Assert.Equal("\\mu", Text(comparison.SuryaText, surya));
    }

    [Fact]
    public void UncheckedReadingsNeverShowDifferences()
    {
        var comparison = new OcrComparison(OcrAgreement.Unchecked, "First version", "Second version");

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Empty(paddle);
        Assert.Empty(surya);
    }

    [Fact]
    public void RetainsExactOffsetsForLongReadingsWithALocalChange()
    {
        string prefix = new('a', 25000), suffix = new('b', 25000);
        var comparison = new OcrComparison(OcrAgreement.Different, prefix + "X" + suffix, prefix + "Y" + suffix);

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(new OcrTextDifference(prefix.Length, 1), Assert.Single(paddle));
        Assert.Equal(new OcrTextDifference(prefix.Length, 1), Assert.Single(surya));
    }

    [Fact]
    public void HighlightsSpacesThroughoutALongReadingWithTheSameWords()
    {
        const int repeats = 12500;
        string spaced = string.Concat(Enumerable.Repeat("한 글 ", repeats));
        string joined = string.Concat(Enumerable.Repeat("한글 ", repeats));
        var comparison = new OcrComparison(OcrAgreement.Match, spaced, joined);

        var (paddle, surya) = comparison.GetCharacterDifferences();

        Assert.Equal(Enumerable.Range(0, repeats).Select(i => new OcrTextDifference(i * 4 + 1, 1)), paddle);
        Assert.Empty(surya);
    }

    private static OcrComparison Compare(string paddle, string surya)
    {
        var region = PageQuad.FromRect(new PageRect(.1, .1, .8, .05));
        var first = new OcrLine(paddle, region, .99, []);
        var second = first with { Text = surya };
        var entry = new SentenceOutlineEntry("test", 0, paddle, [new(0, [region])]);
        return OcrComparison.Compare(entry, new Dictionary<int, PageOcr> { [0] = new([first], [], [second]) });
    }

    private static string Text(string source, IReadOnlyList<OcrTextDifference> ranges) =>
        string.Concat(ranges.Select(range => source.Substring(range.Start, range.Length)));
}
