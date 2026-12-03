using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Tests;

public class PdfTests
{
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
