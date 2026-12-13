using System.Text;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Tests;

public class PdfTextLayerExtractorTests
{
    [Fact]
    public void EmptyPageHasNoUsableText()
    {
        var characters = Characters();
        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(characters);

        Assert.False(assessment.HasUsableText);
        Assert.Equal(0, assessment.CharacterCount);
        Assert.Equal(1.0, assessment.InvalidRatio);
        Assert.Equal("页面没有可提取的原生文字层", assessment.Reason);

        PdfTextLayerExtraction extraction = PdfTextLayerExtractor.Extract(characters);
        Assert.Equal(assessment, extraction.Assessment);
        Assert.Empty(extraction.PageOcr.Automatic);
        Assert.Empty(extraction.PageOcr.Manual);
    }

    [Fact]
    public void WhitespaceOnlyPageHasNoUsableText()
    {
        var characters = Characters("   \n\t  ", .1, .2);
        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(characters);

        Assert.False(assessment.HasUsableText);
        Assert.Equal(0, assessment.CharacterCount);
        Assert.Contains("没有可提取", assessment.Reason);
        Assert.Empty(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);
    }

    [Fact]
    public void ControlCharactersDoNotCountAsVisibleText()
    {
        var characters = Characters();
        characters.Add(new PdfCharacterBox(new Rune('\u0001'), new PageRect(.5, .5, .01, .01)));

        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(characters);

        Assert.Equal(0, assessment.CharacterCount);
        Assert.False(assessment.HasUsableText);
        Assert.Empty(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);
    }

    [Theory]
    [InlineData("\ufffd\ufffd\ufffd\ufffdab")]
    [InlineData("\ue001\ue002\ue003\ue004ab")]
    [InlineData("\uf8ff\uf8fe\uf8fd\uf8fcab")]
    public void GarbledOrPrivateUseGlyphsMarkThePageAsScanned(string text)
    {
        var characters = Characters(text, .1, .2);
        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(characters);

        Assert.False(assessment.HasUsableText);
        Assert.Equal(6, assessment.CharacterCount);
        Assert.True(assessment.InvalidRatio > .25);
        Assert.Equal("文字层包含大量乱码或私用区字符，建议改用 OCR", assessment.Reason);
        Assert.Empty(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);
    }

    [Fact]
    public void AFewStrayGlyphsStillLeaveThePageUsable()
    {
        var characters = Characters("Hello\ue001 world", .1, .2);
        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(characters);

        Assert.True(assessment.HasUsableText);
        Assert.Equal(11, assessment.CharacterCount);
        Assert.Equal(1.0 / 11, assessment.InvalidRatio, 6);
        Assert.Null(assessment.Reason);
        Assert.Single(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);
    }

    [Fact]
    public void MissingCharacterBoxesOnlyMatterWhenMostGlyphsLackGeometry()
    {
        var sparse = Characters("Some text here", .1, .2);
        sparse.Add(new PdfCharacterBox(new Rune('a'), default));
        sparse.Add(new PdfCharacterBox(new Rune('b'), default));
        Assert.True(PdfTextLayerExtractor.Assess(sparse).HasUsableText);

        var lost = Characters();
        for (int index = 0; index < 6; index++)
            lost.Add(new PdfCharacterBox(new Rune((char)('a' + index)), default));
        PdfTextLayerAssessment assessment = PdfTextLayerExtractor.Assess(lost);

        Assert.False(assessment.HasUsableText);
        Assert.Equal(6, assessment.CharacterCount);
        Assert.Equal(1.0, assessment.InvalidRatio);
        Assert.Equal("文字层字符缺少有效的页面位置，建议改用 OCR", assessment.Reason);
        Assert.Empty(PdfTextLayerExtractor.Extract(lost).PageOcr.Automatic);
    }

    [Fact]
    public void EnglishLinesKeepWordsSpacesAndWordGeometry()
    {
        var characters = Characters();
        AddLine(characters, "The first sentence.", .1, .20);
        AddLine(characters, "The second sentence.", .1, .24);
        PdfTextLayerExtraction extraction = PdfTextLayerExtractor.Extract(characters);

        Assert.True(extraction.Assessment.HasUsableText);
        Assert.Equal(2, extraction.PageOcr.Automatic.Length);
        OcrLine line = extraction.PageOcr.Automatic[0];
        Assert.Equal("The first sentence.", line.Text);
        Assert.Equal(1.0, line.Score);
        Assert.Equal(["The", "first", "sentence."], line.Words.Select(word => word.Text));
        Assert.Equal(.1, line.Region.Bounds.X, 6);
        Assert.Equal(.20, line.Region.Bounds.Y, 6);
        Assert.Equal(.314, line.Region.Bounds.Right, 6);
        Assert.Equal(.02, line.Region.Bounds.Height, 6);

        OcrWord first = line.Words[0];
        Assert.Equal(.1, first.Region.A.X, 6);
        Assert.Equal(.2, first.Region.A.Y, 6);
        Assert.Equal(.134, first.Region.B.X, 6);
        Assert.Equal(.134, first.Region.C.X, 6);
        Assert.Equal(.22, first.Region.C.Y, 6);
        Assert.Equal(.1, first.Region.D.X, 6);
        Assert.Equal(.142, line.Words[1].Region.Bounds.X, 6);
        Assert.Equal(.208, line.Words[2].Region.Bounds.X, 6);
        Assert.Equal(.314, line.Words[2].Region.Bounds.Right, 6);
        Assert.All(line.Words, word => Assert.Equal(.02, word.Region.Bounds.Height, 6));

        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr> { [0] = extraction.PageOcr });
        Assert.Equal(["The first sentence.", "The second sentence."], outline.GetPage(0).Select(entry => entry.Text));
        Assert.Equal("The first sentence.", outline.Find(0, new PagePoint(.15, .21))!.Text);
        Assert.Equal("The second sentence.", outline.Find(0, new PagePoint(.20, .25))!.Text);
        Assert.Null(outline.Find(0, new PagePoint(.15, .30)));
    }

    [Fact]
    public void WideGapsSplitWordsEvenWithoutWhitespaceCharacters()
    {
        var characters = Characters();
        double right = AddLine(characters, "Hello", .1, .2);
        AddLine(characters, "world", right + .02, .2);

        OcrLine line = Assert.Single(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);

        Assert.Equal("Hello world", line.Text);
        Assert.Equal(["Hello", "world"], line.Words.Select(word => word.Text));
        Assert.Equal(.18, line.Words[1].Region.Bounds.X, 6);
        Assert.Equal(.238, line.Region.Bounds.Right, 6);
    }

    [Fact]
    public void ChineseTextKeepsRunningCharactersTogether()
    {
        var characters = Characters("这是一个句子。另一个句子。", .1, .20);
        PdfTextLayerExtraction extraction = PdfTextLayerExtractor.Extract(characters);

        OcrLine line = Assert.Single(extraction.PageOcr.Automatic);
        Assert.Equal("这是一个句子。另一个句子。", line.Text);
        Assert.DoesNotContain(' ', line.Text);
        OcrWord word = Assert.Single(line.Words);
        Assert.Equal("这是一个句子。另一个句子。", word.Text);
        Assert.Equal(.1, word.Region.Bounds.X, 6);
        Assert.Equal(.26, word.Region.Bounds.Width, 6);

        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr> { [0] = extraction.PageOcr });
        Assert.Equal(["这是一个句子。", "另一个句子。"], outline.GetPage(0).Select(entry => entry.Text));
        Assert.Equal("这是一个句子。", outline.Find(0, new PagePoint(.15, .21))!.Text);
        Assert.Equal("另一个句子。", outline.Find(0, new PagePoint(.30, .21))!.Text);
    }

    [Fact]
    public void JapaneseAndKoreanTextNeedNoInsertedSpaces()
    {
        var japanese = Characters("日本語のテキストです。", .1, .20);
        OcrLine line = Assert.Single(PdfTextLayerExtractor.Extract(japanese).PageOcr.Automatic);
        Assert.Equal("日本語のテキストです。", line.Text);
        Assert.DoesNotContain(' ', line.Text);
        Assert.Equal(.32, line.Region.Bounds.Right, 6);

        var korean = Characters("한국어테스트입니다", .1, .20);
        line = Assert.Single(PdfTextLayerExtractor.Extract(korean).PageOcr.Automatic);
        Assert.Equal("한국어테스트입니다", line.Text);
        Assert.DoesNotContain(' ', line.Text);
        Assert.Single(line.Words);

        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr> { [0] = PageOcrOf(japanese) });
        Assert.Equal("日本語のテキストです。", Assert.Single(outline.GetPage(0)).Text);
    }

    [Fact]
    public void MixedScriptsKeepSeparateWordRegionsAndNaturalSpacing()
    {
        var characters = Characters();
        double cursor = AddLine(characters, "使用", .1, .20);
        cursor = AddLine(characters, " PDF ", cursor, .20);
        AddLine(characters, "格式。", cursor, .20);
        PdfTextLayerExtraction extraction = PdfTextLayerExtractor.Extract(characters);

        OcrLine line = Assert.Single(extraction.PageOcr.Automatic);
        Assert.Equal("使用 PDF 格式。", line.Text);
        Assert.Equal(["使用", "PDF", "格式。"], line.Words.Select(word => word.Text));
        Assert.Equal(.146, line.Words[1].Region.Bounds.X, 6);
        Assert.Equal(.18, line.Words[1].Region.Bounds.Right, 6);
        Assert.Equal(.188, line.Words[2].Region.Bounds.X, 6);
        Assert.Equal(.248, line.Region.Bounds.Right, 6);

        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr> { [0] = extraction.PageOcr });
        Assert.Equal("使用 PDF 格式。", Assert.Single(outline.GetPage(0)).Text);
        Assert.NotNull(outline.Find(0, new PagePoint(.15, .21)));
    }

    [Fact]
    public void TwoColumnPagesKeepColumnsApartAndReadLeftFirst()
    {
        var characters = Characters();
        AddLine(characters, "Left column first.", .08, .20);
        AddLine(characters, "Left column second.", .08, .24);
        AddLine(characters, "Right column first.", .56, .20);
        AddLine(characters, "Right column second.", .56, .24);
        OcrLine[] lines = PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic;

        Assert.Equal([
            "Left column first.", "Left column second.", "Right column first.", "Right column second."
        ], lines.Select(line => line.Text));
        Assert.Equal([.08, .08, .56, .56], lines.Select(line => line.Region.Bounds.X));
        Assert.All(lines, line => Assert.True(line.Region.Bounds.Right <= .31 || line.Region.Bounds.X >= .56,
            $"跨栏字符被合并到同一行：{line.Text}"));
    }

    [Fact]
    public void AWideRowGapBecomesSeparateLineSegments()
    {
        var characters = Characters();
        AddLine(characters, "Price", .1, .2);
        AddLine(characters, "12.00", .3, .2);
        OcrLine[] lines = PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic;

        Assert.Equal(["Price", "12.00"], lines.Select(line => line.Text));
        Assert.Equal([.1, .3], lines.Select(line => line.Region.Bounds.X));
    }

    [Fact]
    public void CharacterBoxesAreClampedToTheVisiblePage()
    {
        var characters = Characters("Edge", .96, .2);
        OcrLine line = Assert.Single(PdfTextLayerExtractor.Extract(characters).PageOcr.Automatic);

        Assert.Equal(1, line.Region.Bounds.Right, 6);
        Assert.Equal(.04, line.Region.Bounds.Width, 6);
        Assert.True(line.Region.Contains(new PagePoint(.99, .21)));
    }

    private static PageOcr PageOcrOf(IReadOnlyList<PdfCharacterBox> characters) =>
        PdfTextLayerExtractor.Extract(characters).PageOcr;

    private static List<PdfCharacterBox> Characters() => [];

    private static List<PdfCharacterBox> Characters(string text, double x, double y)
    {
        var characters = Characters();
        AddLine(characters, text, x, y);
        return characters;
    }

    private static double AddLine(List<PdfCharacterBox> characters, string text, double x, double y, double height = .02)
    {
        double cursor = x;
        foreach (Rune rune in text.EnumerateRunes())
        {
            characters.Add(new PdfCharacterBox(rune, new PageRect(cursor, y, WidthOf(rune, height), height)));
            cursor += AdvanceOf(rune, height);
        }
        return cursor;
    }

    private static double WidthOf(Rune rune, double height) =>
        Rune.IsWhiteSpace(rune) ? .006 : IsWide(rune) ? height : .010;

    private static double AdvanceOf(Rune rune, double height) =>
        Rune.IsWhiteSpace(rune) ? .006 : IsWide(rune) ? height : .012;

    private static bool IsWide(Rune rune) => rune.Value is >= 0x2e80 and <= 0x9fff or >= 0xac00 and <= 0xd7af;
}
