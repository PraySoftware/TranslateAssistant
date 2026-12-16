using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Core.Pdf;

public static class PaperToneFilter
{
    public static (byte R, byte G, byte B) PaperRgb(PaperAppearance appearance) => appearance switch
    {
        PaperAppearance.Original => (255, 255, 255),
        PaperAppearance.Sepia => (242, 231, 208),
        PaperAppearance.Dimmed => (184, 180, 172),
        PaperAppearance.Night => (30, 31, 34),
        _ => (255, 255, 255)
    };

    public static PixelRaster Apply(PixelRaster source, PaperAppearance appearance, IReadOnlyList<PageRect>? preserveRegions = null)
    {
        if (appearance == PaperAppearance.Original || source.Width <= 0 || source.Height <= 0)
            return source;

        byte[] pixels = new byte[source.Pixels.Length];
        Buffer.BlockCopy(source.Pixels, 0, pixels, 0, source.Pixels.Length);
        int width = source.Width;
        int height = source.Height;
        int stride = source.Stride;
        switch (appearance)
        {
            case PaperAppearance.Sepia:
                ApplySepia(pixels, width, height, stride);
                break;
            case PaperAppearance.Dimmed:
                ApplyDimmed(pixels, width, height, stride);
                break;
            case PaperAppearance.Night:
                ApplyNight(pixels, width, height, stride, preserveRegions);
                break;
            default:
                return source;
        }
        return new PixelRaster(width, height, stride, pixels);
    }

    private static void ApplySepia(byte[] pixels, int width, int height, int stride)
    {
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = rowStart + x * 4;
                int b = pixels[index];
                int g = pixels[index + 1];
                int r = pixels[index + 2];
                pixels[index] = (byte)((b * 208 + 127) / 255);
                pixels[index + 1] = (byte)((g * 231 + 127) / 255);
                pixels[index + 2] = (byte)((r * 242 + 127) / 255);
            }
        }
    }

    private static void ApplyDimmed(byte[] pixels, int width, int height, int stride)
    {
        for (int y = 0; y < height; y++)
        {
            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = rowStart + x * 4;
                int b = pixels[index];
                int g = pixels[index + 1];
                int r = pixels[index + 2];
                pixels[index] = (byte)(10 + (b * (172 - 10) + 127) / 255);
                pixels[index + 1] = (byte)(10 + (g * (180 - 10) + 127) / 255);
                pixels[index + 2] = (byte)(10 + (r * (184 - 10) + 127) / 255);
            }
        }
    }

    private static void ApplyNight(byte[] pixels, int width, int height, int stride, IReadOnlyList<PageRect>? preserveRegions)
    {
        var preserved = BuildPreserveRects(preserveRegions, width, height);
        bool[]? mask = preserved.Length > 0 ? new bool[width] : null;
        for (int y = 0; y < height; y++)
        {
            if (mask is not null)
            {
                Array.Clear(mask);
                foreach (PreserveRect rect in preserved)
                {
                    if (y >= rect.Top && y < rect.Bottom)
                        Array.Fill(mask, true, rect.Left, rect.Right - rect.Left);
                }
            }

            int rowStart = y * stride;
            for (int x = 0; x < width; x++)
            {
                int index = rowStart + x * 4;
                int b = pixels[index];
                int g = pixels[index + 1];
                int r = pixels[index + 2];
                if (mask is not null && mask[x])
                {
                    pixels[index] = Dim86(b);
                    pixels[index + 1] = Dim86(g);
                    pixels[index + 2] = Dim86(r);
                }
                else
                {
                    var (nr, ng, nb) = InvertNight((byte)r, (byte)g, (byte)b);
                    pixels[index] = nb;
                    pixels[index + 1] = ng;
                    pixels[index + 2] = nr;
                }
            }
        }
    }

    private readonly record struct PreserveRect(int Left, int Top, int Right, int Bottom);

    private static PreserveRect[] BuildPreserveRects(IReadOnlyList<PageRect>? regions, int width, int height)
    {
        if (regions is not { Count: > 0 })
            return [];
        var rects = new List<PreserveRect>(regions.Count);
        foreach (PageRect region in regions)
        {
            PageRect clamped = region.Intersect(PageRect.FullPage);
            // Full-page scanned bitmaps represent the page itself rather than an inline illustration.
            if (clamped.Area >= 0.72)
                continue;
            int left = Math.Clamp((int)Math.Ceiling(clamped.X * width), 0, width);
            int top = Math.Clamp((int)Math.Ceiling(clamped.Y * height), 0, height);
            int right = Math.Clamp((int)Math.Floor(clamped.Right * width), 0, width);
            int bottom = Math.Clamp((int)Math.Floor(clamped.Bottom * height), 0, height);
            if (right > left && bottom > top)
                rects.Add(new PreserveRect(left, top, right, bottom));
        }
        return [.. rects];
    }

    private static byte Dim86(int channel) => (byte)((channel * 219 + 127) / 255);

    private static (byte R, byte G, byte B) InvertNight(byte r, byte g, byte b)
    {
        if (r == g && g == b)
        {
            double inverted = 1.0 - r / 255.0;
            return (
                ToChannel(30 + 186 * inverted),
                ToChannel(31 + 185 * inverted),
                ToChannel(34 + 182 * inverted));
        }

        int maxChannel = Math.Max(r, Math.Max(g, b));
        int minChannel = Math.Min(r, Math.Min(g, b));
        double max = maxChannel / 255.0;
        double min = minChannel / 255.0;
        double l = (max + min) * 0.5;
        double delta = max - min;
        double s = delta / (1.0 - Math.Abs(2.0 * l - 1.0));
        double h;
        if (maxChannel == r)
            h = 60.0 * (((((g - b) / 255.0) / delta) % 6.0 + 6.0) % 6.0);
        else if (maxChannel == g)
            h = 60.0 * ((((b - r) / 255.0) / delta) + 2.0);
        else
            h = 60.0 * ((((r - g) / 255.0) / delta) + 4.0);

        return HslToRgb(h, s * 0.92, 0.12 + (1.0 - l) * 0.73);
    }

    private static (byte R, byte G, byte B) HslToRgb(double h, double s, double l)
    {
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double hp = h / 60.0;
        double x = c * (1.0 - Math.Abs((hp % 2.0) - 1.0));
        double r, g, b;
        if (hp < 1.0)
            (r, g, b) = (c, x, 0);
        else if (hp < 2.0)
            (r, g, b) = (x, c, 0);
        else if (hp < 3.0)
            (r, g, b) = (0, c, x);
        else if (hp < 4.0)
            (r, g, b) = (0, x, c);
        else if (hp < 5.0)
            (r, g, b) = (x, 0, c);
        else
            (r, g, b) = (c, 0, x);
        double m = l - c * 0.5;
        return (ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static byte ToByte(double value) => ToChannel(value * 255.0);

    private static byte ToChannel(double value) =>
        (byte)Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, 255);
}
