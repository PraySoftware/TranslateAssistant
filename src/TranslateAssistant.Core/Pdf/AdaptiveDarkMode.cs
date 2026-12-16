using System.Numerics;
using System.Runtime.CompilerServices;
using TranslateAssistant.Core;

namespace TranslateAssistant.Core.Pdf;

public static class AdaptiveDarkMode
{
    private const int LinearToSrgbLutSize = 4096;

    private static readonly double[] SrgbToLinearLut = BuildSrgbToLinearLut();
    private static readonly double[] LinearToSrgbLut = BuildLinearToSrgbLut();
    private const int EntropyWindowRadius = 3;
    private const int EntropyWindowSize = (2 * EntropyWindowRadius + 1) * (2 * EntropyWindowRadius + 1);
    private static readonly double[] EntropyContributions = BuildEntropyContributions();

    public static (double L, double A, double B) SrgbToOklab(byte r, byte g, byte b)
    {
        double lr = SrgbToLinearLut[r];
        double lg = SrgbToLinearLut[g];
        double lb = SrgbToLinearLut[b];
        double l = 0.4122214708 * lr + 0.5363325363 * lg + 0.0514459929 * lb;
        double m = 0.2119034982 * lr + 0.6806995451 * lg + 0.1073969566 * lb;
        double s = 0.0883024619 * lr + 0.2817188376 * lg + 0.6299787005 * lb;
        double lRoot = Math.Cbrt(l);
        double mRoot = Math.Cbrt(m);
        double sRoot = Math.Cbrt(s);
        double L = 0.2104542553 * lRoot + 0.7936177850 * mRoot - 0.0040720468 * sRoot;
        double A = 1.9779984951 * lRoot - 2.4285922050 * mRoot + 0.4505937099 * sRoot;
        double B = 0.0259040371 * lRoot + 0.7827717662 * mRoot - 0.8086757660 * sRoot;
        return (L, A, B);
    }

    public static (byte R, byte G, byte B) OklabToSrgbGamutClipped(double l, double a, double b)
    {
        OklabToLinearSrgb(l, a, b, out double lr, out double lg, out double lb);
        if (IsInGamut(lr) && IsInGamut(lg) && IsInGamut(lb))
            return (EncodeLinearExact(lr), EncodeLinearExact(lg), EncodeLinearExact(lb));

        l = Math.Clamp(l, 0.0, 1.0);
        if (l <= 0.0)
            return (0, 0, 0);
        if (l >= 1.0)
            return (255, 255, 255);

        double lo = 0.0;
        double hi = 1.0;
        for (int i = 0; i < 10; i++)
        {
            double mid = (lo + hi) * 0.5;
            OklabToLinearSrgb(l, a * mid, b * mid, out double rr, out double rg, out double rb);
            if (IsInGamut(rr) && IsInGamut(rg) && IsInGamut(rb))
                lo = mid;
            else
                hi = mid;
        }

        OklabToLinearSrgb(l, a * lo, b * lo, out lr, out lg, out lb);
        return (EncodeLinearExact(lr), EncodeLinearExact(lg), EncodeLinearExact(lb));
    }

    public static AdaptiveDarkAnalysis AnalyzeLowRes(
        PixelRaster source,
        AdaptiveDarkModeOptions? options = null,
        IReadOnlyList<PageRect>? priorPhotoRegions = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Width <= 0 || source.Height <= 0)
            return new AdaptiveDarkAnalysis(0, 0, 1.0, [], [], []);

        options ??= new AdaptiveDarkModeOptions();
        int sourceWidth = source.Width;
        int sourceHeight = source.Height;
        int maxDimension = Math.Max(8, options.AnalysisMaxDimension);
        int width;
        int height;
        if (Math.Max(sourceWidth, sourceHeight) <= maxDimension)
        {
            width = sourceWidth;
            height = sourceHeight;
        }
        else
        {
            double scale = (double)maxDimension / Math.Max(sourceWidth, sourceHeight);
            width = Math.Clamp((int)Math.Round(sourceWidth * scale), 1, maxDimension);
            height = Math.Clamp((int)Math.Round(sourceHeight * scale), 1, maxDimension);
        }

        int count = width * height;
        byte[] avgR = new byte[count];
        byte[] avgG = new byte[count];
        byte[] avgB = new byte[count];
        Downsample(source, width, height, avgR, avgG, avgB);

        float[] lightness = new float[count];
        float[] chroma = new float[count];
        byte[] quantRgb = new byte[count];
        for (int i = 0; i < count; i++)
        {
            byte r = avgR[i];
            byte g = avgG[i];
            byte b = avgB[i];
            var (L, A, B) = SrgbToOklab(r, g, b);
            lightness[i] = (float)L;
            chroma[i] = (float)Math.Sqrt(A * A + B * B);
            quantRgb[i] = (byte)(((r >> 6) << 4) | ((g >> 6) << 2) | (b >> 6));
        }

        double backgroundLightness = EstimateBackgroundLightness(lightness);

        float[] gradient = ComputeSobelGradient(lightness, width, height);
        float[] entropy = ComputeLocalEntropy(lightness, width, height);
        float[] colorRichness = ComputeColorRichness(quantRgb, width, height, EntropyWindowRadius);

        float[] chromaSquared = new float[count];
        float[] midToneFlag = new float[count];
        float midToneCeiling = (float)(backgroundLightness - 0.14);
        for (int i = 0; i < count; i++)
        {
            float c = chroma[i];
            chromaSquared[i] = c * c;
            float L = lightness[i];
            midToneFlag[i] = L > 0.15f && L < midToneCeiling && gradient[i] < 0.5f ? 1f : 0f;
        }

        double[] integralGradient = BuildIntegral(gradient, width, height);
        double[] integralChroma = BuildIntegral(chroma, width, height);
        double[] integralChromaSquared = BuildIntegral(chromaSquared, width, height);
        double[] integralMidTone = BuildIntegral(midToneFlag, width, height);

        ContentRegionKind[] regionMap = new ContentRegionKind[count];
        bool[] photoCandidate = new bool[count];
        bool protectPhotos = options.ProtectPhotos;

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                float H = entropy[i];
                float rich = colorRichness[i];
                float L = lightness[i];
                float C = chroma[i];
                double meanG = BoxMean(integralGradient, width, height, x, y, 3);
                double meanC = BoxMean(integralChroma, width, height, x, y, 3);
                double meanC2 = BoxMean(integralChromaSquared, width, height, x, y, 3);
                double varC = Math.Max(0.0, meanC2 - meanC * meanC);
                double midRatio = BoxMean(integralMidTone, width, height, x, y, 3);

                bool photo = protectPhotos && (
                    (H >= 0.50f && rich >= 0.35f) ||
                    (H >= 0.56f && midRatio >= 0.45 && meanG >= 0.025 && meanG <= 0.35));
                photoCandidate[i] = photo;

                bool background = Math.Abs(L - backgroundLightness) < 0.08 &&
                                  meanG < 0.03 &&
                                  H < 0.35f &&
                                  meanC < 0.04 &&
                                  varC < 0.02;
                bool flatTinted = C >= 0.02f &&
                                  L < backgroundLightness - 0.10 &&
                                  H < 0.35f &&
                                  meanG < 0.025;
                bool graphics = !background && (meanC >= 0.06 || flatTinted);
                regionMap[i] = background
                    ? ContentRegionKind.Background
                    : graphics
                        ? ContentRegionKind.Graphics
                        : ContentRegionKind.Text;
            }
        }

        float[] photoConfidence = new float[count];

        if (protectPhotos)
        {
            bool[] closed = MorphClose(photoCandidate, width, height, 2);
            int[] labels = new int[count];
            int labelCounter = 0;
            int minArea = Math.Max(24, (int)(count * 0.008));
            var queue = new Queue<int>();
            var component = new List<int>();

            for (int start = 0; start < count; start++)
            {
                if (!closed[start] || labels[start] != 0)
                    continue;

                labelCounter++;
                component.Clear();
                queue.Clear();
                queue.Enqueue(start);
                labels[start] = labelCounter;

                int area = 0;
                int minX = width;
                int maxX = -1;
                int minY = height;
                int maxY = -1;
                double sumEntropy = 0.0;
                double sumRichness = 0.0;

                while (queue.Count > 0)
                {
                    int p = queue.Dequeue();
                    component.Add(p);
                    int px = p % width;
                    int py = p / width;
                    area++;
                    if (px < minX) minX = px;
                    if (px > maxX) maxX = px;
                    if (py < minY) minY = py;
                    if (py > maxY) maxY = py;
                    sumEntropy += entropy[p];
                    sumRichness += colorRichness[p];

                    if (px > 0)
                    {
                        int n = p - 1;
                        if (closed[n] && labels[n] == 0)
                        {
                            labels[n] = labelCounter;
                            queue.Enqueue(n);
                        }
                    }
                    if (px < width - 1)
                    {
                        int n = p + 1;
                        if (closed[n] && labels[n] == 0)
                        {
                            labels[n] = labelCounter;
                            queue.Enqueue(n);
                        }
                    }
                    if (py > 0)
                    {
                        int n = p - width;
                        if (closed[n] && labels[n] == 0)
                        {
                            labels[n] = labelCounter;
                            queue.Enqueue(n);
                        }
                    }
                    if (py < height - 1)
                    {
                        int n = p + width;
                        if (closed[n] && labels[n] == 0)
                        {
                            labels[n] = labelCounter;
                            queue.Enqueue(n);
                        }
                    }
                }

                int boxWidth = maxX - minX + 1;
                int boxHeight = maxY - minY + 1;
                int shortSide = Math.Max(1, Math.Min(boxWidth, boxHeight));
                double aspect = (double)Math.Max(boxWidth, boxHeight) / shortSide;
                double extent = (double)area / (boxWidth * boxHeight);
                double avgEntropy = sumEntropy / area;
                double avgRichness = sumRichness / area;

                bool rejected = area < minArea ||
                                aspect > 8.5 ||
                                (extent < 0.28 && avgEntropy < 0.62);
                if (rejected)
                    continue;

                double entropyFactor = Math.Clamp((avgEntropy - 0.50) / 0.50, 0.0, 1.0);
                double richnessFactor = Math.Clamp((avgRichness - 0.35) / 0.65, 0.0, 1.0);
                float confidence = (float)Math.Clamp(0.85 + 0.10 * entropyFactor + 0.05 * richnessFactor, 0.85, 1.0);
                foreach (int p in component)
                {
                    photoConfidence[p] = confidence;
                    regionMap[p] = ContentRegionKind.Photo;
                }
            }

            if (priorPhotoRegions is { Count: > 0 })
            {
                foreach (PageRect region in priorPhotoRegions)
                {
                    PageRect clamped = region.Intersect(PageRect.FullPage);
                    if (clamped.Area >= 0.72)
                        continue;
                    int left = Math.Clamp((int)Math.Ceiling(clamped.X * width), 0, width);
                    int top = Math.Clamp((int)Math.Ceiling(clamped.Y * height), 0, height);
                    int right = Math.Clamp((int)Math.Floor(clamped.Right * width), 0, width);
                    int bottom = Math.Clamp((int)Math.Floor(clamped.Bottom * height), 0, height);
                    for (int y = top; y < bottom; y++)
                    {
                        int row = y * width;
                        for (int x = left; x < right; x++)
                        {
                            int i = row + x;
                            photoConfidence[i] = 1.0f;
                            regionMap[i] = ContentRegionKind.Photo;
                        }
                    }
                }
            }

            int radius = Math.Max(0, options.GuidedFilterRadius);
            double epsilon = Math.Max(1e-6, options.GuidedFilterEpsilon);
            photoConfidence = GuidedFilter(lightness, photoConfidence, width, height, radius, epsilon);
        }

        float[] graphicsConfidence = new float[count];
        for (int i = 0; i < count; i++)
            graphicsConfidence[i] = regionMap[i] == ContentRegionKind.Graphics ? 1f : 0f;

        return new AdaptiveDarkAnalysis(
            width,
            height,
            backgroundLightness,
            regionMap,
            photoConfidence,
            graphicsConfidence);
    }

    public static PixelRaster Apply(
        PixelRaster source,
        AdaptiveDarkModeOptions? options = null,
        IReadOnlyList<PageRect>? priorPhotoRegions = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        options ??= new AdaptiveDarkModeOptions();
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride;
        byte[] output = (byte[])source.Pixels.Clone();
        if (width <= 0 || height <= 0)
            return new PixelRaster(width, height, stride, output);

        AdaptiveDarkAnalysis? analysis = null;
        double backgroundLightness;
        if (options.ProtectPhotos)
        {
            analysis = AnalyzeLowRes(source, options, priorPhotoRegions);
            backgroundLightness = analysis.BackgroundLightness;
        }
        else
        {
            backgroundLightness = EstimateBackgroundLightnessFast(source);
        }

        if (backgroundLightness <= 1e-6)
            backgroundLightness = 1.0;

        double darkPaper = Math.Clamp(options.DarkPaperLightness, 0.0, 1.0);
        double darkInk = Math.Clamp(options.DarkInkLightness, 0.0, 1.0);
        double inversionGamma = Math.Max(0.05, options.InversionGamma);
        double photoScale = options.PhotoHighlightScale;
        double photoBase = options.PhotoBaseLift;
        double photoGamma = Math.Max(0.05, options.PhotoGamma);
        double[] docPowerLut = BuildPowerLut(inversionGamma);
        double[] photoPowerLut = BuildPowerLut(photoGamma);

        float[]? confidence = analysis?.PhotoConfidence;
        int analysisWidth = analysis?.Width ?? 0;
        int analysisHeight = analysis?.Height ?? 0;
        bool usePhoto = confidence is not null && analysisWidth > 0 && analysisHeight > 0;

        int[]? x0 = null;
        int[]? x1 = null;
        float[]? xWeight = null;
        if (usePhoto)
        {
            x0 = new int[width];
            x1 = new int[width];
            xWeight = new float[width];
            for (int x = 0; x < width; x++)
            {
                double fx = (x + 0.5) * analysisWidth / width - 0.5;
                if (fx <= 0.0)
                {
                    x0[x] = 0;
                    x1[x] = 0;
                    xWeight[x] = 0f;
                }
                else if (fx >= analysisWidth - 1)
                {
                    x0[x] = analysisWidth - 1;
                    x1[x] = analysisWidth - 1;
                    xWeight[x] = 0f;
                }
                else
                {
                    int ix = (int)fx;
                    int ix1 = Math.Min(ix + 1, analysisWidth - 1);
                    x0[x] = ix;
                    x1[x] = ix1;
                    xWeight[x] = (float)(fx - ix);
                }
            }
        }

        byte[] sourcePixels = source.Pixels;
        if ((long)width * height >= 200_000)
        {
            Parallel.For(0, height, y => RenderRow(
                y, sourcePixels, output, width, height, stride,
                backgroundLightness, darkPaper, darkInk, docPowerLut,
                photoScale, photoBase, photoPowerLut,
                confidence, analysisWidth, analysisHeight, x0, x1, xWeight));
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                RenderRow(
                    y, sourcePixels, output, width, height, stride,
                    backgroundLightness, darkPaper, darkInk, docPowerLut,
                    photoScale, photoBase, photoPowerLut,
                    confidence, analysisWidth, analysisHeight, x0, x1, xWeight);
            }
        }

        return new PixelRaster(width, height, stride, output);
    }

    private static void RenderRow(
        int y,
        byte[] source,
        byte[] destination,
        int width,
        int height,
        int stride,
        double backgroundLightness,
        double darkPaper,
        double darkInk,
        double[] docPowerLut,
        double photoScale,
        double photoBase,
        double[] photoPowerLut,
        float[]? confidence,
        int analysisWidth,
        int analysisHeight,
        int[]? x0,
        int[]? x1,
        float[]? xWeight)
    {
        int rowStart = y * stride;
        bool usePhoto = confidence is not null && x0 is not null && x1 is not null && xWeight is not null &&
                        analysisWidth > 0 && analysisHeight > 0;

        int y0 = 0;
        int y1 = 0;
        float yWeight = 0f;
        if (usePhoto)
        {
            double fy = (y + 0.5) * analysisHeight / height - 0.5;
            if (fy <= 0.0)
            {
                y0 = 0;
                y1 = 0;
                yWeight = 0f;
            }
            else if (fy >= analysisHeight - 1)
            {
                y0 = analysisHeight - 1;
                y1 = analysisHeight - 1;
                yWeight = 0f;
            }
            else
            {
                int iy = (int)fy;
                int iy1 = Math.Min(iy + 1, analysisHeight - 1);
                y0 = iy;
                y1 = iy1;
                yWeight = (float)(fy - iy);
            }
        }

        for (int x = 0; x < width; x++)
        {
            double photoWeight = 0.0;
            if (usePhoto)
            {
                int c0 = x0![x];
                int c1 = x1![x];
                float tx = xWeight![x];
                int rowA = y0 * analysisWidth;
                int rowB = y1 * analysisWidth;
                float v00 = confidence![rowA + c0];
                float v01 = confidence[rowA + c1];
                float v10 = confidence[rowB + c0];
                float v11 = confidence[rowB + c1];
                float top = v00 + (v01 - v00) * tx;
                float bottom = v10 + (v11 - v10) * tx;
                photoWeight = top + (bottom - top) * yWeight;
                if (photoWeight < 0.0)
                    photoWeight = 0.0;
                else if (photoWeight > 1.0)
                    photoWeight = 1.0;
            }

            int index = rowStart + x * 4;
            byte pb = source[index];
            byte pg = source[index + 1];
            byte pr = source[index + 2];
            byte pa = source[index + 3];

            double lr = SrgbToLinearLut[pr];
            double lg = SrgbToLinearLut[pg];
            double lb = SrgbToLinearLut[pb];
            double l = 0.4122214708 * lr + 0.5363325363 * lg + 0.0514459929 * lb;
            double m = 0.2119034982 * lr + 0.6806995451 * lg + 0.1073969566 * lb;
            double s = 0.0883024619 * lr + 0.2817188376 * lg + 0.6299787005 * lb;
            double lRoot = FastCbrt(l);
            double mRoot = FastCbrt(m);
            double sRoot = FastCbrt(s);
            double L = 0.2104542553 * lRoot + 0.7936177850 * mRoot - 0.0040720468 * sRoot;
            double A = 1.9779984951 * lRoot - 2.4285922050 * mRoot + 0.4505937099 * sRoot;
            double B = 0.0259040371 * lRoot + 0.7827717662 * mRoot - 0.8086757660 * sRoot;

            double t = L / backgroundLightness;
            if (t < 0.0)
                t = 0.0;
            else if (t > 1.0)
                t = 1.0;
            double lDoc = darkPaper + (darkInk - darkPaper) * (1.0 - LookupPowerLut(docPowerLut, t));
            double aDoc = A * 0.92;
            double bDoc = B * 0.92;

            double lOut = lDoc;
            double aOut = aDoc;
            double bOut = bDoc;

            if (photoWeight > 0.001)
            {
                double clampedL = Math.Clamp(L, 0.0, 1.0);
                double lPhoto = photoBase + photoScale * LookupPowerLut(photoPowerLut, clampedL);
                double aPhoto = A * 0.94;
                double bPhoto = B * 0.94;
                lOut = lDoc + (lPhoto - lDoc) * photoWeight;
                aOut = aDoc + (aPhoto - aDoc) * photoWeight;
                bOut = bDoc + (bPhoto - bDoc) * photoWeight;
            }

            EncodeOklabFast(lOut, aOut, bOut, out byte outR, out byte outG, out byte outB);
            destination[index] = outB;
            destination[index + 1] = outG;
            destination[index + 2] = outR;
            destination[index + 3] = pa;
        }
    }

    private static void Downsample(
        PixelRaster source,
        int width,
        int height,
        byte[] avgR,
        byte[] avgG,
        byte[] avgB)
    {
        int sourceWidth = source.Width;
        int sourceHeight = source.Height;
        int stride = source.Stride;
        byte[] pixels = source.Pixels;

        if (width == sourceWidth && height == sourceHeight)
        {
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * stride;
                int dstRow = y * width;
                for (int x = 0; x < width; x++)
                {
                    int index = rowStart + x * 4;
                    int target = dstRow + x;
                    avgB[target] = pixels[index];
                    avgG[target] = pixels[index + 1];
                    avgR[target] = pixels[index + 2];
                }
            }
            return;
        }

        for (int y = 0; y < height; y++)
        {
            int y0 = (int)((long)y * sourceHeight / height);
            int y1 = (int)((long)(y + 1) * sourceHeight / height);
            if (y1 <= y0)
                y1 = Math.Min(sourceHeight, y0 + 1);
            int dstRow = y * width;
            for (int x = 0; x < width; x++)
            {
                int x0 = (int)((long)x * sourceWidth / width);
                int x1 = (int)((long)(x + 1) * sourceWidth / width);
                if (x1 <= x0)
                    x1 = Math.Min(sourceWidth, x0 + 1);
                long sumB = 0;
                long sumG = 0;
                long sumR = 0;
                int samples = 0;
                for (int sy = y0; sy < y1; sy++)
                {
                    int rowStart = sy * stride;
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int index = rowStart + sx * 4;
                        sumB += pixels[index];
                        sumG += pixels[index + 1];
                        sumR += pixels[index + 2];
                        samples++;
                    }
                }
                int target = dstRow + x;
                avgB[target] = (byte)(sumB / samples);
                avgG[target] = (byte)(sumG / samples);
                avgR[target] = (byte)(sumR / samples);
            }
        }
    }

    private static double EstimateBackgroundLightness(float[] lightness)
    {
        int[] histogram = new int[256];
        for (int i = 0; i < lightness.Length; i++)
        {
            int bin = Math.Clamp((int)(lightness[i] * 255.0 + 0.5), 0, 255);
            histogram[bin]++;
        }
        int target = (int)Math.Ceiling(lightness.Length * 0.85);
        int accumulated = 0;
        int percentileBin = 255;
        for (int i = 0; i < 256; i++)
        {
            accumulated += histogram[i];
            if (accumulated >= target)
            {
                percentileBin = i;
                break;
            }
        }
        return Math.Clamp(percentileBin / 255.0, 0.72, 1.0);
    }

    private static double EstimateBackgroundLightnessFast(PixelRaster source)
    {
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride;
        byte[] pixels = source.Pixels;
        long total = (long)width * height;
        int step = Math.Max(1, (int)Math.Sqrt(Math.Max(1.0, total / 65536.0)));
        int[] histogram = new int[256];
        int samples = 0;
        for (int y = 0; y < height; y += step)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x += step)
            {
                int index = rowStart + x * 4;
                var (L, _, _) = SrgbToOklab(pixels[index + 2], pixels[index + 1], pixels[index]);
                int bin = Math.Clamp((int)(L * 255.0 + 0.5), 0, 255);
                histogram[bin]++;
                samples++;
            }
        }
        if (samples == 0)
            return 1.0;
        int target = (int)Math.Ceiling(samples * 0.85);
        int accumulated = 0;
        int percentileBin = 255;
        for (int i = 0; i < 256; i++)
        {
            accumulated += histogram[i];
            if (accumulated >= target)
            {
                percentileBin = i;
                break;
            }
        }
        return Math.Clamp(percentileBin / 255.0, 0.72, 1.0);
    }

    private static float[] ComputeSobelGradient(float[] lightness, int width, int height)
    {
        float[] gradient = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            int rowUp = (y > 0 ? y - 1 : 0) * width;
            int rowDown = (y < height - 1 ? y + 1 : height - 1) * width;
            for (int x = 0; x < width; x++)
            {
                int xm = x > 0 ? x - 1 : 0;
                int xp = x < width - 1 ? x + 1 : width - 1;
                float tl = lightness[rowUp + xm];
                float tc = lightness[rowUp + x];
                float tr = lightness[rowUp + xp];
                float ml = lightness[row + xm];
                float mr = lightness[row + xp];
                float bl = lightness[rowDown + xm];
                float bc = lightness[rowDown + x];
                float br = lightness[rowDown + xp];
                float gx = (tr + 2f * mr + br) - (tl + 2f * ml + bl);
                float gy = (bl + 2f * bc + br) - (tl + 2f * tc + tr);
                gradient[row + x] = MathF.Sqrt(gx * gx + gy * gy) * 0.25f;
            }
        }
        return gradient;
    }

    private static double[] BuildEntropyContributions()
    {
        double[] contributions = new double[EntropyWindowSize + 1];
        for (int count = 1; count <= EntropyWindowSize; count++)
        {
            double p = (double)count / EntropyWindowSize;
            contributions[count] = -p * Math.Log2(p);
        }
        return contributions;
    }

    private static float[] ComputeLocalEntropy(float[] lightness, int width, int height)
    {
        float[] entropy = new float[width * height];
        int[] histogram = new int[16];
        const int radius = EntropyWindowRadius;
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                Array.Clear(histogram);
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = Math.Clamp(y + dy, 0, height - 1) * width;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int xx = Math.Clamp(x + dx, 0, width - 1);
                        int bin = (int)(lightness[yy + xx] * 16f);
                        if (bin < 0) bin = 0;
                        else if (bin > 15) bin = 15;
                        histogram[bin]++;
                    }
                }
                double h = 0.0;
                for (int i = 0; i < 16; i++)
                {
                    h += EntropyContributions[histogram[i]];
                }
                entropy[row + x] = (float)(h * 0.25);
            }
        }
        return entropy;
    }

    private static float[] ComputeColorRichness(byte[] quantRgb, int width, int height, int radius)
    {
        float[] richness = new float[width * height];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                ulong mask = 0UL;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = Math.Clamp(y + dy, 0, height - 1) * width;
                    for (int dx = -radius; dx <= radius; dx++)
                    {
                        int xx = Math.Clamp(x + dx, 0, width - 1);
                        mask |= 1UL << quantRgb[yy + xx];
                    }
                }
                int unique = BitOperations.PopCount(mask);
                richness[row + x] = MathF.Min(unique / 12f, 1f);
            }
        }
        return richness;
    }

    private static bool[] MorphClose(bool[] mask, int width, int height, int radius)
    {
        bool[] dilated = Morph(mask, width, height, radius, true);
        return Morph(dilated, width, height, radius, false);
    }

    private static bool[] Morph(bool[] mask, int width, int height, int radius, bool dilate)
    {
        int count = width * height;
        bool[] horizontal = new bool[count];
        bool[] result = new bool[count];
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                bool value = !dilate;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int xx = Math.Clamp(x + dx, 0, width - 1);
                    bool sample = mask[row + xx];
                    if (dilate)
                    {
                        if (sample)
                        {
                            value = true;
                            break;
                        }
                    }
                    else if (!sample)
                    {
                        value = false;
                        break;
                    }
                }
                horizontal[row + x] = value;
            }
        }
        for (int y = 0; y < height; y++)
        {
            int row = y * width;
            for (int x = 0; x < width; x++)
            {
                bool value = !dilate;
                for (int dy = -radius; dy <= radius; dy++)
                {
                    int yy = Math.Clamp(y + dy, 0, height - 1);
                    bool sample = horizontal[yy * width + x];
                    if (dilate)
                    {
                        if (sample)
                        {
                            value = true;
                            break;
                        }
                    }
                    else if (!sample)
                    {
                        value = false;
                        break;
                    }
                }
                result[row + x] = value;
            }
        }
        return result;
    }

    private static float[] GuidedFilter(
        float[] guide,
        float[] source,
        int width,
        int height,
        int radius,
        double epsilon)
    {
        int count = width * height;
        double[] integralI = BuildIntegral(guide, width, height);
        double[] integralP = BuildIntegral(source, width, height);

        float[] guideSquared = new float[count];
        float[] guideSource = new float[count];
        for (int i = 0; i < count; i++)
        {
            guideSquared[i] = guide[i] * guide[i];
            guideSource[i] = guide[i] * source[i];
        }
        double[] integralII = BuildIntegral(guideSquared, width, height);
        double[] integralIP = BuildIntegral(guideSource, width, height);

        float[] aMap = new float[count];
        float[] bMap = new float[count];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                double meanI = BoxMean(integralI, width, height, x, y, radius);
                double meanP = BoxMean(integralP, width, height, x, y, radius);
                double corrI = BoxMean(integralII, width, height, x, y, radius);
                double corrIP = BoxMean(integralIP, width, height, x, y, radius);
                double varI = Math.Max(0.0, corrI - meanI * meanI);
                double covIP = corrIP - meanI * meanP;
                double a = covIP / (varI + epsilon);
                double b = meanP - a * meanI;
                aMap[i] = (float)a;
                bMap[i] = (float)b;
            }
        }

        double[] integralA = BuildIntegral(aMap, width, height);
        double[] integralB = BuildIntegral(bMap, width, height);
        float[] output = new float[count];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int i = y * width + x;
                double meanA = BoxMean(integralA, width, height, x, y, radius);
                double meanB = BoxMean(integralB, width, height, x, y, radius);
                double value = meanA * guide[i] + meanB;
                if (double.IsNaN(value))
                    value = 0.0;
                output[i] = (float)Math.Clamp(value, 0.0, 1.0);
            }
        }
        return output;
    }

    private static double[] BuildIntegral(float[] values, int width, int height)
    {
        int integralWidth = width + 1;
        double[] integral = new double[integralWidth * (height + 1)];
        for (int y = 0; y < height; y++)
        {
            double rowSum = 0.0;
            int sourceRow = y * width;
            int targetRow = (y + 1) * integralWidth;
            int previousRow = y * integralWidth;
            for (int x = 0; x < width; x++)
            {
                rowSum += values[sourceRow + x];
                integral[targetRow + x + 1] = integral[previousRow + x + 1] + rowSum;
            }
        }
        return integral;
    }

    private static double BoxMean(double[] integral, int width, int height, int x, int y, int radius)
    {
        int x0 = Math.Max(0, x - radius);
        int x1 = Math.Min(width, x + radius + 1);
        int y0 = Math.Max(0, y - radius);
        int y1 = Math.Min(height, y + radius + 1);
        int integralWidth = width + 1;
        double sum = integral[y1 * integralWidth + x1]
                     - integral[y0 * integralWidth + x1]
                     - integral[y1 * integralWidth + x0]
                     + integral[y0 * integralWidth + x0];
        return sum / ((x1 - x0) * (y1 - y0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double FastCbrt(double x)
    {
        if (x <= 0.0)
            return 0.0;
        long bits = BitConverter.DoubleToInt64Bits(x);
        bits = bits / 3 + 0x2A9F7893E4A8B49AL;
        double y = BitConverter.Int64BitsToDouble(bits);
        y = (2.0 * y + x / (y * y)) * (1.0 / 3.0);
        y = (2.0 * y + x / (y * y)) * (1.0 / 3.0);
        return y;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void OklabToLinearSrgb(double l, double a, double b, out double r, out double g, out double blue)
    {
        double lRoot = l + 0.3963377774 * a + 0.2158037573 * b;
        double mRoot = l - 0.1055613458 * a - 0.0638541728 * b;
        double sRoot = l - 0.0894841775 * a - 1.2914855480 * b;
        double ll = lRoot * lRoot * lRoot;
        double mm = mRoot * mRoot * mRoot;
        double ss = sRoot * sRoot * sRoot;
        r = 4.0767416621 * ll - 3.3077115913 * mm + 0.2309699292 * ss;
        g = -1.2684380046 * ll + 2.6097574011 * mm - 0.3413193965 * ss;
        blue = -0.0041960863 * ll - 0.7034186147 * mm + 1.7076147010 * ss;
    }

    private static void EncodeOklabFast(double l, double a, double b, out byte r, out byte g, out byte blue)
    {
        OklabToLinearSrgb(l, a, b, out double lr, out double lg, out double lb);
        if (IsInGamut(lr) && IsInGamut(lg) && IsInGamut(lb))
        {
            r = EncodeLinearFast(lr);
            g = EncodeLinearFast(lg);
            blue = EncodeLinearFast(lb);
            return;
        }

        double clampedL = Math.Clamp(l, 0.0, 1.0);
        if (clampedL <= 0.0)
        {
            r = 0;
            g = 0;
            blue = 0;
            return;
        }
        if (clampedL >= 1.0)
        {
            r = 255;
            g = 255;
            blue = 255;
            return;
        }

        double lo = 0.0;
        double hi = 1.0;
        for (int i = 0; i < 10; i++)
        {
            double mid = (lo + hi) * 0.5;
            OklabToLinearSrgb(clampedL, a * mid, b * mid, out double rr, out double rg, out double rb);
            if (IsInGamut(rr) && IsInGamut(rg) && IsInGamut(rb))
                lo = mid;
            else
                hi = mid;
        }

        OklabToLinearSrgb(clampedL, a * lo, b * lo, out lr, out lg, out lb);
        r = EncodeLinearFast(lr);
        g = EncodeLinearFast(lg);
        blue = EncodeLinearFast(lb);
    }

    private const double GamutTolerance = 1e-5;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsInGamut(double channel) =>
        channel >= -GamutTolerance && channel <= 1.0 + GamutTolerance;

    private static double[] BuildPowerLut(double gamma)
    {
        double[] lut = new double[LinearToSrgbLutSize];
        for (int i = 0; i < LinearToSrgbLutSize; i++)
        {
            double t = (double)i / (LinearToSrgbLutSize - 1);
            lut[i] = t <= 0.0 ? 0.0 : Math.Pow(t, gamma);
        }
        return lut;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double LookupPowerLut(double[] lut, double value)
    {
        if (value <= 0.0)
            return 0.0;
        if (value >= 1.0)
            return lut[lut.Length - 1];
        double position = value * (lut.Length - 1);
        int index = (int)position;
        if (index >= lut.Length - 1)
            return lut[lut.Length - 1];
        double fraction = position - index;
        return lut[index] + (lut[index + 1] - lut[index]) * fraction;
    }

    private static double[] BuildSrgbToLinearLut()
    {
        double[] lut = new double[256];
        for (int i = 0; i < 256; i++)
        {
            double c = i / 255.0;
            lut[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return lut;
    }

    private static double[] BuildLinearToSrgbLut()
    {
        double[] lut = new double[LinearToSrgbLutSize];
        for (int i = 0; i < LinearToSrgbLutSize; i++)
        {
            double c = (double)i / (LinearToSrgbLutSize - 1);
            lut[i] = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
        }
        return lut;
    }

    private static byte EncodeLinearExact(double channel)
    {
        double c = Math.Clamp(channel, 0.0, 1.0);
        double srgb = c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1.0 / 2.4) - 0.055;
        return (byte)Math.Clamp((int)Math.Round(srgb * 255.0, MidpointRounding.AwayFromZero), 0, 255);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte EncodeLinearFast(double channel)
    {
        if (channel <= 0.0)
            return 0;
        if (channel >= 1.0)
            return 255;
        double position = channel * (LinearToSrgbLutSize - 1);
        int index = (int)position;
        if (index >= LinearToSrgbLutSize - 1)
            index = LinearToSrgbLutSize - 2;
        double fraction = position - index;
        double srgb = LinearToSrgbLut[index] + (LinearToSrgbLut[index + 1] - LinearToSrgbLut[index]) * fraction;
        return (byte)Math.Clamp((int)Math.Round(srgb * 255.0, MidpointRounding.AwayFromZero), 0, 255);
    }
}
