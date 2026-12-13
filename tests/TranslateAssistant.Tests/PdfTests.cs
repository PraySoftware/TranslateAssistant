using TranslateAssistant.Core;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Tests;

public class PdfTests
{
    [Fact]
    public void EmbeddedImageInsideFormUsesParentTransformAndExcludesSiblingGraphics()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf(
            pageSettings: "/Resources << /XObject << /Form 5 0 R >> >>",
            drawing: "q 2 0 0 1 30 20 cm /Form Do Q\n",
            form: "q 30 0 0 40 15 20 cm BI /W 1 /H 1 /BPC 8 /CS /RGB /F /AHx ID FF0000>\nEI Q\n" +
                "0 0 1 rg 15 20 30 40 re f\n"));
        var image = Assert.Single(pdf.GetImages(0));
        Assert.Equal(.2, image.Bounds.X, 5);
        Assert.Equal(.6, image.Bounds.Y, 5);
        Assert.Equal(.2, image.Bounds.Width, 5);
        Assert.Equal(.2, image.Bounds.Height, 5);
        var pixels = pdf.RenderPicture(0, image.Bounds, image);
        Assert.Equal(255, pixels.Pixels[pixels.Height / 2 * pixels.Stride + pixels.Width / 2 * 4 + 2]);
    }

    [Theory]
    [InlineData(0, .1, .3)]
    [InlineData(90, .3, .1)]
    public void PictureHitTestingAndIsolationRespectCropAndRotation(int rotation, double x, double y)
    {
        using var files = new TestFiles();
        const string content = "q 80 0 0 40 60 50 cm BI /W 1 /H 1 /BPC 8 /CS /RGB /F /AHx ID FF0000>\nEI Q\n" +
            "0 0 1 rg 80 60 40 20 re f\n";
        using var pdf = PdfDocument.Open(files.WritePdf(pageSettings: $"/CropBox [40 20 240 120] /Rotate {rotation}",
            drawing: content));
        var image = Assert.Single(pdf.GetImages(0));
        Assert.Equal(x, image.Bounds.X, 5);
        Assert.Equal(y, image.Bounds.Y, 5);
        Assert.Equal(.4, image.Bounds.Width, 5);
        Assert.Equal(.4, image.Bounds.Height, 5);
        Assert.True(image.Quad.Contains(new(x + .2, y + .2)));
        Assert.False(image.Quad.Contains(new(.95, .95)));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, Center(pdf.RenderPicture(0, image.Bounds, image)));
        Assert.Equal(new byte[] { 255, 0, 0, 255 }, Center(pdf.RenderPicture(0, image.Bounds)));

        static byte[] Center(PixelRaster pixels) =>
            pixels.Pixels.AsSpan(pixels.Height / 2 * pixels.Stride + pixels.Width / 2 * 4, 4).ToArray();
    }

    [Theory]
    [InlineData(0, .09, .22, .25, .20)]
    [InlineData(90, .58, .09, .20, .25)]
    [InlineData(180, .66, .58, .25, .20)]
    [InlineData(270, .22, .66, .20, .25)]
    public void TextSelectionUsesTheSameCropAndRotationAsRendering(int rotation, double x, double y, double width, double height)
    {
        using var files = new TestFiles();
        string settings = $"/CropBox [40 20 240 120] /Rotate {rotation} " +
            "/Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>";
        const string content = "BT /F1 18 Tf 60 80 Td (Hello world) Tj ET\n" +
            "BT /F1 18 Tf 60 150 Td (Outside crop) Tj ET\n";
        using var pdf = PdfDocument.Open(files.WritePdf(pageSettings: settings, drawing: content));

        Assert.Equal("Hello", pdf.GetTextInRegion(0, new PageRect(x, y, width, height)));
        Assert.Equal("Hello world", pdf.GetTextInRegion(0, PageRect.FullPage));
    }

    [Theory]
    [InlineData(0, .09, .22, .25, .20)]
    [InlineData(90, .58, .09, .20, .25)]
    [InlineData(180, .66, .58, .25, .20)]
    [InlineData(270, .22, .66, .20, .25)]
    public void CharacterBoxesMatchVisibleTextAndRenderedInk(int rotation, double x, double y, double width, double height)
    {
        using var files = new TestFiles();
        string settings = $"/CropBox [40 20 240 120] /Rotate {rotation} " +
            "/Resources << /Font << /F1 << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> >> >>";
        const string content = "BT /F1 18 Tf 60 80 Td (Hello world) Tj ET\n" +
            "BT /F1 18 Tf 60 150 Td (Outside crop) Tj ET\n";
        using var pdf = PdfDocument.Open(files.WritePdf(pageSettings: settings, drawing: content));
        var characters = pdf.GetPageCharacters(0);
        Assert.Equal("Hello world", string.Concat(characters.Select(character => character.Character.ToString())).Trim());
        Assert.Contains(characters, character => System.Text.Rune.IsWhiteSpace(character.Character));
        PageRect selection = new(x, y, width, height);
        Assert.Equal("Hello", string.Concat(characters.Where(character => character.Bounds.Area > 0 &&
            !System.Text.Rune.IsWhiteSpace(character.Character) && selection.Contains(new(
                character.Bounds.X + character.Bounds.Width / 2, character.Bounds.Y + character.Bounds.Height / 2)))
            .Select(character => character.Character.ToString())));
        var raster = pdf.Render(0, new RasterArea(1000, 1000, 0, 0, 1000, 1000));
        foreach (var character in characters.Where(character => !System.Text.Rune.IsWhiteSpace(character.Character)))
        {
            PageRect box = character.Bounds;
            Assert.True(box.X >= 0 && box.Y >= 0 && box.Right <= 1 && box.Bottom <= 1);
            Assert.Equal(character.Character.ToString(), pdf.GetTextInRegion(0, box));
            bool ink = false;
            for (int row = (int)(box.Y * 1000); row < Math.Ceiling(box.Bottom * 1000); row++)
                for (int column = (int)(box.X * 1000); column < Math.Ceiling(box.Right * 1000); column++)
                    ink |= raster.Pixels[row * raster.Stride + column * 4] < 128;
            Assert.True(ink, $"No rendered ink inside {character.Character} at {box}");
        }
    }

    [Fact]
    public void PageWithoutTextHasNoCharacterBoxes()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf());
        Assert.Empty(pdf.GetPageCharacters(0));
    }

    [Fact]
    public void RegionWithNoPdfTextReturnsEmpty()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf());

        Assert.Empty(pdf.GetTextInRegion(0, new(.15, .15, .3, .3)));
    }

    [Fact]
    public void CroppedRotatedPageReportsItsVisibleDimensions()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf());
        Assert.Equal(1, pdf.PageCount);
        Assert.Equal(100, pdf.GetPageSize(0).Width);
        Assert.Equal(200, pdf.GetPageSize(0).Height);
    }

    [Fact]
    public void ClippedRasterMatchesRotatedPageAtTheSamePixelCoordinates()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf());
        var full = pdf.Render(0, new RasterArea(200, 400, 0, 0, 200, 400));
        var part = pdf.Render(0, new RasterArea(200, 400, 70, 35, 60, 80));

        Assert.Equal(60, part.Width);
        Assert.Equal(80, part.Height);
        Assert.Equal(new byte[] { 0, 0, 255 }, part.Pixels.AsSpan(40 * part.Stride + 20 * 4, 3).ToArray());
        for (int row = 0; row < 80; row++)
            Assert.True(full.Pixels.AsSpan((row + 35) * full.Stride + 70 * 4, 60 * 4)
                .SequenceEqual(part.Pixels.AsSpan(row * part.Stride, 60 * 4)));
    }
}
