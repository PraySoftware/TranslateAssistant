using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Core.Pdf;

public static class PaperToneFilter
{
    public static (byte R, byte G, byte B) PaperRgb(PaperAppearance appearance) => appearance switch
    {
        PaperAppearance.Original => (255, 255, 255),
        PaperAppearance.Sepia => (242, 231, 208),
        PaperAppearance.Dimmed => (184, 180, 172),
        PaperAppearance.Night => (31, 31, 31),
        _ => (255, 255, 255)
    };

    public static PixelRaster Apply(PixelRaster source, PaperAppearance appearance, IReadOnlyList<PageRect>? preserveRegions = null) =>
        Apply(source, appearance, preserveRegions, protectPhotos: true);

    public static PixelRaster Apply(PixelRaster source, PaperAppearance appearance,
        IReadOnlyList<PageRect>? preserveRegions, bool protectPhotos)
    {
        if (appearance == PaperAppearance.Original || source.Width <= 0 || source.Height <= 0)
            return source;

        if (appearance == PaperAppearance.Night)
            return AdaptiveDarkMode.Apply(source, new AdaptiveDarkModeOptions(ProtectPhotos: protectPhotos), preserveRegions);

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
}
