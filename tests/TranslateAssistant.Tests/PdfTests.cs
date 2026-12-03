using TranslateAssistant.Core;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Tests;

public class PdfTests
{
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
