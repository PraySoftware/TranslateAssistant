using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace TranslateAssistant.Desktop;

public sealed partial class App
{
    // Retain the original theme brushes, including for controls that cache them.
    private readonly Dictionary<string, (SolidColorBrush Brush, Color Original)> palette = [];

    internal static IReadOnlyDictionary<string, (SolidColorBrush Brush, Color Original)> Palette
    {
        get
        {
            var app = (App)Current!;
            if (app.palette.Count == 0)
            {
                foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
                {
                    var dictionary = (ResourceDictionary)app.Resources.ThemeDictionaries[variant];
                    foreach (object key in dictionary.Keys.ToArray())
                    {
                        if (!dictionary.TryGetResource(key, variant, out var value) || value is not ISolidColorBrush source) continue;
                        if (source is not SolidColorBrush brush)
                        {
                            brush = new SolidColorBrush(source.Color);
                            dictionary[key] = brush;
                        }
                        app.palette[$"{variant.Key}.{key}"] = (brush, brush.Color);
                    }
                }
            }
            return app.palette;
        }
    }

    internal static void ApplyPalette(Dictionary<string, string>? values)
    {
        foreach (var (key, (brush, original)) in Palette)
            brush.Color = values?.TryGetValue(key, out var hex) == true && Color.TryParse(hex, out var value) ? value : original;
    }

    internal static string Hex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    internal static Dictionary<string, string> Scheme(string id)
    {
        var result = new Dictionary<string, string>();
        var (primary, night, tint) = id switch
        {
            "jade" => ("#006B5F", "#72DBC7", "#408B7D"),
            "iris" => ("#6242AB", "#CDB8FF", "#8663C5"),
            "clay" => ("#92442B", "#FFB59C", "#B67455"),
            _ => ("", "", "")
        };
        if (primary == "") return result;
        foreach (var (key, (_, original)) in Palette)
        {
            bool dark = key.StartsWith("Dark.");
            string role = key.Split('.')[1];
            string? value = role switch
            {
                "ReaderAccent" => dark ? night : primary,
                "ReaderCta" => dark ? Mix(primary, "#FFFFFF", .12) : primary,
                "ReaderCtaHover" => Mix(primary, dark ? "#FFFFFF" : "#000000", dark ? .2 : .14),
                "ReaderCtaPressed" => Mix(primary, "#000000", .24),
                "MdTonalContainer" or "ReaderSelected" => Mix(dark ? "#101010" : "#FFFFFF", tint, dark ? .48 : .21),
                "MdTonalHover" => Mix(dark ? "#101010" : "#FFFFFF", tint, dark ? .58 : .31),
                "MdOnTonalContainer" => dark ? Mix(night, "#FFFFFF", .48) : Mix(primary, "#000000", .5),
                "ReaderHover" or "ReaderInset" or "ReaderCanvas" or "MdSurfaceHigh" or "MdStatusBarBg"
                    or "ReaderSurface" or "ReaderDivider" or "ReaderInputBorder" or "MdKeycapSurface" or "MdKeycapBorder"
                    => Mix(Hex(Color.FromRgb(original.G, original.G, original.G)), tint, role == "ReaderSurface" ? .02 : .09),
                _ => null
            };
            if (value != null) result[key] = value;
        }
        return result;
    }

    private static string Mix(string from, string to, double amount)
    {
        Color a = Color.Parse(from), b = Color.Parse(to);
        byte Blend(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return Hex(Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B)));
    }
}
