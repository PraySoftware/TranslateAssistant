using System.Diagnostics;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Pdf;
using Xunit.Abstractions;

namespace TranslateAssistant.Tests;

public sealed class AdaptiveDarkModeTests
{
    private readonly ITestOutputHelper _output;

    public AdaptiveDarkModeTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void SrgbOklabRoundTripIsAccurateForGraysPrimariesAndSecondaries()
    {
        var samples = new List<(byte R, byte G, byte B)>();
        for (int v = 0; v <= 255; v++)
            samples.Add(((byte)v, (byte)v, (byte)v));
        samples.AddRange(
        [
            (255, 0, 0), (0, 255, 0), (0, 0, 255),
            (255, 255, 0), (255, 0, 255), (0, 255, 255),
            (255, 128, 0), (12, 200, 77), (77, 12, 200),
            (40, 40, 40), (128, 128, 128), (230, 230, 230)
        ]);
        for (int r = 0; r <= 255; r += 51)
        {
            for (int g = 0; g <= 255; g += 51)
            {
                for (int b = 0; b <= 255; b += 51)
                    samples.Add(((byte)r, (byte)g, (byte)b));
            }
        }

        foreach (var (r, g, b) in samples)
        {
            var (L, A, B) = AdaptiveDarkMode.SrgbToOklab(r, g, b);
            var (outR, outG, outB) = AdaptiveDarkMode.OklabToSrgbGamutClipped(L, A, B);
            Assert.True(
                Math.Abs(outR - r) <= 1 && Math.Abs(outG - g) <= 1 && Math.Abs(outB - b) <= 1,
                $"Round trip failed for ({r},{g},{b}) -> ({outR},{outG},{outB})");
        }
    }

    [Fact]
    public void GamutOverflowClipsCleanlyAndPreservesHueDirection()
    {
        const double inputL = 0.62;
        const double inputA = 0.34;
        const double inputB = 0.21;
        double inputChroma = Math.Sqrt(inputA * inputA + inputB * inputB);
        double inputHue = Math.Atan2(inputB, inputA);

        var (r, g, b) = AdaptiveDarkMode.OklabToSrgbGamutClipped(inputL, inputA, inputB);
        var (outL, outA, outB) = AdaptiveDarkMode.SrgbToOklab(r, g, b);
        double outChroma = Math.Sqrt(outA * outA + outB * outB);
        double outputHue = Math.Atan2(outB, outA);
        double hueDifference = Math.Abs(Math.Atan2(
            Math.Sin(outputHue - inputHue),
            Math.Cos(outputHue - inputHue)));

        Assert.True(outChroma > 0.02, $"Expected visible chroma after clipping, got {outChroma}");
        Assert.True(outChroma < inputChroma - 0.05, $"Expected gamut reduction, got {outChroma}");
        Assert.True(hueDifference < 0.08, $"Hue drifted by {hueDifference} radians");
        Assert.InRange(outL, 0.50, 0.75);

        const double secondA = -0.32;
        const double secondB = 0.28;
        double secondHue = Math.Atan2(secondB, secondA);
        var (r2, g2, b2) = AdaptiveDarkMode.OklabToSrgbGamutClipped(0.55, secondA, secondB);
        var (_, secondOutA, secondOutB) = AdaptiveDarkMode.SrgbToOklab(r2, g2, b2);
        Assert.True(secondOutA < 0.0 && secondOutB > 0.0, "Hue quadrant must not wrap");
        double secondOutputHue = Math.Atan2(secondOutB, secondOutA);
        double secondDifference = Math.Abs(Math.Atan2(
            Math.Sin(secondOutputHue - secondHue),
            Math.Cos(secondOutputHue - secondHue)));
        Assert.True(secondDifference < 0.08, $"Second hue drifted by {secondDifference} radians");

        Assert.Equal((0, 0, 0), AdaptiveDarkMode.OklabToSrgbGamutClipped(-0.4, 0.3, 0.2));
        Assert.Equal((255, 255, 255), AdaptiveDarkMode.OklabToSrgbGamutClipped(1.3, 0.3, 0.2));
        Assert.Equal((0, 0, 0), AdaptiveDarkMode.OklabToSrgbGamutClipped(0.0, 0.3, 0.2));
    }

    [Fact]
    public void DocumentMappingProducesCharcoalPaperLightInkAndPreservedHues()
    {
        PixelRaster page = Solid(80, 80, 255, 255, 255);
        FillRect(page, 34, 34, 12, 12, 0, 0, 0);
        FillRect(page, 4, 4, 8, 8, 255, 0, 0);
        FillRect(page, 68, 4, 8, 8, 0, 255, 0);
        FillRect(page, 4, 68, 8, 8, 0, 0, 255);

        PixelRaster result = AdaptiveDarkMode.Apply(page);

        double paperLightness = LightnessAt(result, 20, 20);
        double inkLightness = LightnessAt(result, 40, 40);
        Assert.True(paperLightness < 0.30, $"White paper mapped to L={paperLightness}");
        Assert.True(inkLightness > 0.80, $"Black ink mapped to L={inkLightness}");

        AssertHuePreserved(page, result, 8, 8, "red");
        AssertHuePreserved(page, result, 72, 8, "green");
        AssertHuePreserved(page, result, 8, 72, "blue");

        PixelRaster yellowed = Solid(24, 24, 245, 236, 215);
        PixelRaster yellowedResult = AdaptiveDarkMode.Apply(yellowed);
        double yellowedLightness = LightnessAt(yellowedResult, 12, 12);
        Assert.True(yellowedLightness < 0.30, $"Yellowed paper mapped to L={yellowedLightness}");

        PixelRaster blackPage = Solid(16, 16, 0, 0, 0);
        PixelRaster blackResult = AdaptiveDarkMode.Apply(blackPage);
        Assert.True(LightnessAt(blackResult, 8, 8) > 0.80, "Black page ink should become light");
    }

    [Fact]
    public void PureCvPhotoDetectionSeparatesPhotoFromTextWithoutPriors()
    {
        PixelRaster page = BuildSyntheticPage(400, 400);
        AdaptiveDarkAnalysis analysis = AdaptiveDarkMode.AnalyzeLowRes(page);

        Assert.True(Math.Max(analysis.Width, analysis.Height) <= 288);
        Assert.Equal(288, Math.Max(analysis.Width, analysis.Height));
        Assert.InRange(analysis.BackgroundLightness, 0.95, 1.0);

        int brightX = 100;
        int brightY = 250;
        int darkX = 300;
        int darkY = 250;
        int textY = 36;
        int textX = 200;

        float brightConfidence = ConfidenceNearest(analysis, page, brightX, brightY);
        float darkConfidence = ConfidenceNearest(analysis, page, darkX, darkY);
        float backgroundConfidence = ConfidenceNearest(analysis, page, textX, 8);
        float textGapConfidence = ConfidenceNearest(analysis, page, textX, textY);

        Assert.True(brightConfidence > 0.6f, $"Bright photo confidence was {brightConfidence}");
        Assert.True(darkConfidence > 0.6f, $"Dark photo confidence was {darkConfidence}");
        Assert.True(backgroundConfidence < 0.2f, $"Background confidence was {backgroundConfidence}");
        Assert.True(textGapConfidence < 0.2f, $"Text half confidence was {textGapConfidence}");

        Assert.Equal(ContentRegionKind.Photo, RegionNearest(analysis, page, brightX, brightY));
        Assert.Equal(ContentRegionKind.Photo, RegionNearest(analysis, page, darkX, darkY));
        Assert.NotEqual(ContentRegionKind.Photo, RegionNearest(analysis, page, textX, textY));

        PixelRaster result = AdaptiveDarkMode.Apply(page);

        double brightOutput = AverageLightness(result, brightX, brightY, 12);
        double darkOutput = AverageLightness(result, darkX, darkY, 12);
        Assert.True(brightOutput > darkOutput + 0.15, $"Photo lighting was inverted: bright={brightOutput}, dark={darkOutput}");
        Assert.True(brightOutput > 0.45, $"Bright photo too dark: {brightOutput}");
        Assert.True(darkOutput < 0.40, $"Dark photo too bright: {darkOutput}");

        double backgroundOutput = AverageLightness(result, 200, 8, 3);
        double inkOutput = AverageLightness(result, 30, 23, 2);
        Assert.True(backgroundOutput < 0.30, $"Background was not inverted: {backgroundOutput}");
        Assert.True(inkOutput > 0.80, $"Text ink was not inverted: {inkOutput}");
    }

    [Fact]
    public void GuidedFilterSmoothsPhotoBoundaryWithoutInvalidValues()
    {
        PixelRaster page = BuildSyntheticPage(400, 400);
        AdaptiveDarkAnalysis analysis = AdaptiveDarkMode.AnalyzeLowRes(page);

        int column = analysis.Width / 4;
        float[] values = new float[analysis.Height];
        for (int y = 0; y < analysis.Height; y++)
        {
            float value = analysis.PhotoConfidence[y * analysis.Width + column];
            Assert.True(float.IsFinite(value), $"Non-finite confidence at row {y}");
            Assert.InRange(value, 0f, 1f);
            values[y] = value;
        }

        int topEnd = analysis.Height / 3;
        int bottomStart = analysis.Height * 2 / 3;
        for (int y = 0; y < topEnd; y++)
            Assert.True(values[y] < 0.2f, $"Top region confidence {values[y]} at row {y}");
        for (int y = bottomStart; y < analysis.Height; y++)
            Assert.True(values[y] > 0.6f, $"Photo region confidence {values[y]} at row {y}");

        float maxStep = 0f;
        int intermediateCount = 0;
        for (int y = topEnd; y < bottomStart - 1; y++)
        {
            Assert.True(
                values[y + 1] >= values[y] - 0.20f,
                $"Confidence rippled across boundary at row {y}: {values[y]} -> {values[y + 1]}");
            float step = Math.Abs(values[y + 1] - values[y]);
            if (step > maxStep)
                maxStep = step;
            if (values[y] > 0.05f && values[y] < 0.75f)
                intermediateCount++;
        }
        Assert.True(maxStep < 0.60f, $"Boundary transition jumped by {maxStep} in one row");
        Assert.True(intermediateCount >= 4, $"Expected a gradual blend, saw {intermediateCount} intermediate values");

        PixelRaster clean = Solid(200, 200, 250, 250, 250);
        FillRect(clean, 100, 0, 100, 200, 140, 148, 160);
        AdaptiveDarkAnalysis cleanAnalysis = AdaptiveDarkMode.AnalyzeLowRes(
            clean, null, [new PageRect(0.5, 0, 0.5, 1)]);
        int cleanRow = cleanAnalysis.Height / 2;
        float previous = -1f;
        float cleanMaxStep = 0f;
        int cleanIntermediates = 0;
        for (int x = 0; x < cleanAnalysis.Width; x++)
        {
            float value = cleanAnalysis.PhotoConfidence[cleanRow * cleanAnalysis.Width + x];
            Assert.True(float.IsFinite(value), $"Non-finite confidence at column {x}");
            Assert.InRange(value, 0f, 1f);
            if (previous >= 0f)
            {
                Assert.True(value >= previous - 1e-5f, $"Clean boundary not monotonic at {x}: {previous} -> {value}");
                cleanMaxStep = Math.Max(cleanMaxStep, value - previous);
            }
            if (value > 0.05f && value < 0.95f)
                cleanIntermediates++;
            previous = value;
        }
        Assert.True(cleanMaxStep < 0.80f, $"Clean boundary jumped by {cleanMaxStep}");
        Assert.True(cleanIntermediates >= 4, $"Expected intermediate values, saw {cleanIntermediates}");
    }

    [Fact]
    public void PriorPhotoRegionsBoostConfidenceAndIgnoreFullPageBitmap()
    {
        PixelRaster page = Solid(320, 320, 250, 250, 250);
        FillRect(page, 80, 80, 160, 160, 140, 148, 160);
        var prior = new PageRect(0.25, 0.25, 0.5, 0.5);

        AdaptiveDarkAnalysis analysis = AdaptiveDarkMode.AnalyzeLowRes(page, null, [prior]);
        int cx = analysis.Width / 2;
        int cy = analysis.Height / 2;
        int center = cy * analysis.Width + cx;
        Assert.Equal(ContentRegionKind.Photo, analysis.RegionMap[center]);
        Assert.True(analysis.PhotoConfidence[center] > 0.8f, $"Prior confidence {analysis.PhotoConfidence[center]}");

        AdaptiveDarkAnalysis ignored = AdaptiveDarkMode.AnalyzeLowRes(page, null, [PageRect.FullPage]);
        Assert.NotEqual(ContentRegionKind.Photo, ignored.RegionMap[center]);
        Assert.True(ignored.PhotoConfidence[center] < 0.2f, $"Full-page prior applied: {ignored.PhotoConfidence[center]}");

        PixelRaster withPrior = AdaptiveDarkMode.Apply(page, null, [prior]);
        Assert.True(LightnessAt(withPrior, 160, 160) >= 0.35, "Prior region should stay photo-like");
    }

    [Fact]
    public void FullResolutionApplyPreservesDimensionsAlphaAndSource()
    {
        PixelRaster page = BuildSyntheticPage(1200, 1600);
        int stride = page.Stride;
        for (int y = 0; y < page.Height; y++)
        {
            for (int x = 0; x < page.Width; x++)
                page.Pixels[y * stride + x * 4 + 3] = (byte)((x * 7 + y * 13) % 256);
        }
        byte[] original = (byte[])page.Pixels.Clone();

        var stopwatch = Stopwatch.StartNew();
        PixelRaster result = AdaptiveDarkMode.Apply(page);
        stopwatch.Stop();
        _output.WriteLine($"Rendered {page.Width}x{page.Height} in {stopwatch.ElapsedMilliseconds} ms");

        Assert.Equal(page.Width, result.Width);
        Assert.Equal(page.Height, result.Height);
        Assert.Equal(page.Stride, result.Stride);
        Assert.NotSame(page.Pixels, result.Pixels);
        Assert.Equal(original, page.Pixels);
        Assert.Equal(original.Length, result.Pixels.Length);

        int alphaMismatches = 0;
        for (int i = 3; i < result.Pixels.Length; i += 4)
        {
            if (result.Pixels[i] != original[i])
                alphaMismatches++;
        }
        Assert.Equal(0, alphaMismatches);
        Assert.True(stopwatch.ElapsedMilliseconds < 5000, $"Apply took {stopwatch.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void ProtectPhotosFalseInvertsEntirePageUniformly()
    {
        PixelRaster page = BuildSyntheticPage(400, 400);
        var options = new AdaptiveDarkModeOptions(ProtectPhotos: false);

        AdaptiveDarkAnalysis analysis = AdaptiveDarkMode.AnalyzeLowRes(page, options);
        Assert.All(analysis.PhotoConfidence, c => Assert.Equal(0f, c));
        Assert.DoesNotContain(ContentRegionKind.Photo, analysis.RegionMap);

        PixelRaster result = AdaptiveDarkMode.Apply(page, options);
        double brightOutput = AverageLightness(result, 100, 250, 12);
        double darkOutput = AverageLightness(result, 300, 250, 12);
        Assert.True(darkOutput > brightOutput + 0.15, $"Expected uniform inversion: bright={brightOutput}, dark={darkOutput}");

        PixelRaster protectedResult = AdaptiveDarkMode.Apply(page);
        double protectedBright = AverageLightness(protectedResult, 100, 250, 12);
        double protectedDark = AverageLightness(protectedResult, 300, 250, 12);
        Assert.True(protectedBright > protectedDark + 0.15, "Protected rendering should keep photo lighting");
    }

    private static PixelRaster BuildSyntheticPage(int width, int height)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 1] = 255;
            pixels[i + 2] = 255;
            pixels[i + 3] = 255;
        }

        int topArea = (int)(height * 0.45);
        int lineHeight = Math.Max(4, (int)(height * 0.018));
        int lineStep = Math.Max(lineHeight + 4, (int)(height * 0.06));
        for (int lineY = (int)(height * 0.05); lineY + lineHeight < topArea; lineY += lineStep)
        {
            int segmentWidth = Math.Max(4, (int)(width * 0.08));
            int gap = Math.Max(3, (int)(width * 0.03));
            for (int wordX = (int)(width * 0.06); wordX + segmentWidth < width * 0.94; wordX += segmentWidth + gap)
            {
                for (int y = lineY; y < lineY + lineHeight; y++)
                {
                    int row = y * stride;
                    for (int x = wordX; x < wordX + segmentWidth; x++)
                    {
                        int index = row + x * 4;
                        pixels[index] = 0;
                        pixels[index + 1] = 0;
                        pixels[index + 2] = 0;
                        pixels[index + 3] = 255;
                    }
                }
            }
        }

        var random = new Random(20241216);
        int photoStart = height / 2;
        int photoSplit = width / 2;
        for (int y = photoStart; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x * 4;
                byte r;
                byte g;
                byte b;
                if (x < photoSplit)
                {
                    r = (byte)random.Next(96, 256);
                    g = (byte)random.Next(96, 256);
                    b = (byte)random.Next(96, 256);
                }
                else
                {
                    r = (byte)random.Next(0, 120);
                    g = (byte)random.Next(0, 120);
                    b = (byte)random.Next(0, 120);
                }
                pixels[index] = b;
                pixels[index + 1] = g;
                pixels[index + 2] = r;
                pixels[index + 3] = 255;
            }
        }
        return new PixelRaster(width, height, stride, pixels);
    }

    private static PixelRaster Solid(int width, int height, byte r, byte g, byte b)
    {
        int stride = width * 4;
        byte[] pixels = new byte[stride * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = row + x * 4;
                pixels[index] = b;
                pixels[index + 1] = g;
                pixels[index + 2] = r;
                pixels[index + 3] = 255;
            }
        }
        return new PixelRaster(width, height, stride, pixels);
    }

    private static void FillRect(PixelRaster raster, int left, int top, int width, int height, byte r, byte g, byte b)
    {
        for (int y = top; y < top + height; y++)
        {
            int row = y * raster.Stride;
            for (int x = left; x < left + width; x++)
            {
                int index = row + x * 4;
                raster.Pixels[index] = b;
                raster.Pixels[index + 1] = g;
                raster.Pixels[index + 2] = r;
                raster.Pixels[index + 3] = 255;
            }
        }
    }

    private static double LightnessAt(PixelRaster raster, int x, int y)
    {
        int index = y * raster.Stride + x * 4;
        var (L, _, _) = AdaptiveDarkMode.SrgbToOklab(raster.Pixels[index + 2], raster.Pixels[index + 1], raster.Pixels[index]);
        return L;
    }

    private static double AverageLightness(PixelRaster raster, int centerX, int centerY, int half)
    {
        double sum = 0.0;
        int count = 0;
        for (int y = centerY - half; y <= centerY + half; y++)
        {
            int row = y * raster.Stride;
            for (int x = centerX - half; x <= centerX + half; x++)
            {
                int index = row + x * 4;
                var (L, _, _) = AdaptiveDarkMode.SrgbToOklab(raster.Pixels[index + 2], raster.Pixels[index + 1], raster.Pixels[index]);
                sum += L;
                count++;
            }
        }
        return sum / count;
    }

    private static float ConfidenceNearest(AdaptiveDarkAnalysis analysis, PixelRaster source, int x, int y)
    {
        int lx = Math.Clamp((int)((x + 0.5) * analysis.Width / source.Width), 0, analysis.Width - 1);
        int ly = Math.Clamp((int)((y + 0.5) * analysis.Height / source.Height), 0, analysis.Height - 1);
        return analysis.PhotoConfidence[ly * analysis.Width + lx];
    }

    private static ContentRegionKind RegionNearest(AdaptiveDarkAnalysis analysis, PixelRaster source, int x, int y)
    {
        int lx = Math.Clamp((int)((x + 0.5) * analysis.Width / source.Width), 0, analysis.Width - 1);
        int ly = Math.Clamp((int)((y + 0.5) * analysis.Height / source.Height), 0, analysis.Height - 1);
        return analysis.RegionMap[ly * analysis.Width + lx];
    }

    private static void AssertHuePreserved(PixelRaster source, PixelRaster result, int x, int y, string label)
    {
        int sourceIndex = y * source.Stride + x * 4;
        var (_, inputA, inputB) = AdaptiveDarkMode.SrgbToOklab(
            source.Pixels[sourceIndex + 2], source.Pixels[sourceIndex + 1], source.Pixels[sourceIndex]);
        int resultIndex = y * result.Stride + x * 4;
        var (outL, outputA, outputB) = AdaptiveDarkMode.SrgbToOklab(
            result.Pixels[resultIndex + 2], result.Pixels[resultIndex + 1], result.Pixels[resultIndex]);
        double inputHue = Math.Atan2(inputB, inputA);
        double outputHue = Math.Atan2(outputB, outputA);
        double difference = Math.Abs(Math.Atan2(
            Math.Sin(outputHue - inputHue),
            Math.Cos(outputHue - inputHue)));
        double outputChroma = Math.Sqrt(outputA * outputA + outputB * outputB);
        Assert.True(outputChroma > 0.02, $"{label} lost its chroma: {outputChroma}");
        Assert.True(difference < 0.15, $"{label} hue shifted by {difference} radians at L={outL}");
    }
}
