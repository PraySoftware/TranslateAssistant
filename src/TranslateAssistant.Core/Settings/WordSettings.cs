namespace TranslateAssistant.Core.Settings;

// Text measurements are points, page and picture dimensions are millimetres.
public sealed record WordTemplate
{
    public string Latin { get; init; } = "";
    public string Chinese { get; init; } = "";
    public string Japanese { get; init; } = "";
    public string Korean { get; init; } = "";
    public string Fallback { get; init; } = "";
    public int Language { get; init; }
    public float Size { get; init; } = 11;
    public float Indent { get; init; }
    public float Before { get; init; }
    public float After { get; init; }
    public float Leading { get; init; } = 1.15f;
    public int Alignment { get; init; }
    public int Paper { get; init; }
    public bool Landscape { get; init; }
    public float Left { get; init; } = 25;
    public float Right { get; init; } = 25;
    public float Top { get; init; } = 25;
    public float Bottom { get; init; } = 25;
    public int Binding { get; init; }
    public float Gutter { get; init; }
    public int Columns { get; init; } = 1;
    public float Gap { get; init; } = 10;

    public (float Width, float Height) Dimensions()
    {
        (float w, float h) = Paper switch
        {
            1 => (148, 210), 2 => (176, 250), 3 => (215.9f, 279.4f), 4 => (297, 420), _ => (210, 297)
        };
        return Landscape ? (h, w) : (w, h);
    }

    public bool IsValid()
    {
        var (w, h) = Dimensions();
        return new[] { Latin, Chinese, Japanese, Korean, Fallback }.All(f => f is { Length: <= 128 } && !f.Any(char.IsControl))
            && Size is >= 5 and <= 96 && Language is >= 0 and <= 3 && Indent is >= -144 and <= 144
            && Before is >= 0 and <= 144 && After is >= 0 and <= 144 && Leading is >= .5f and <= 5
            && Alignment is >= 0 and <= 3 && Paper is >= 0 and <= 4 && Binding is >= 0 and <= 2
            && new[] { Left, Right, Top, Bottom, Gutter, Gap }.All(v => v is >= 0 and <= 100) && Columns is >= 1 and <= 4
            && w - Left - Right - (Binding == 1 ? 0 : Gutter) - Gap * (Columns - 1) >= Columns * 15
            && h - Top - Bottom - (Binding == 1 ? Gutter : 0) >= 25;
    }
}

public sealed record WordOptions
{
    public WordTemplate? Template { get; init; }
    public Dictionary<string, WordTemplate>? Presets { get; init; }
    public int Wrap { get; init; }
    public int Side { get; init; }
    public float PictureGap { get; init; } = 1.6f;
    public float MaxWidth { get; init; }
    public float MaxHeight { get; init; }
    public bool Shrink { get; init; } = true;
    public bool FullWidth { get; init; }
    public int View { get; init; }
    public int Zoom { get; init; } = 100;
    public bool HarfBuzz { get; init; } = true;
    public bool PageCache { get; init; } = true;
    public int TextRendering { get; init; }
    public int AutoSaveMinutes { get; init; }
    public bool Backup { get; init; }
    public int Format { get; init; }

    internal WordOptions Normalize() => this with
    {
        Template = Template?.IsValid() == true ? Template : null,
        Presets = Presets?.Where(p => !string.IsNullOrWhiteSpace(p.Key) && p.Key.Length <= 48 && p.Value?.IsValid() == true)
            .DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(p => p.Key, p => p.Value),
        Wrap = Math.Clamp(Wrap, 0, 5), Side = Math.Clamp(Side, 0, 3),
        MaxWidth = Math.Clamp(MaxWidth, 0, 1000), MaxHeight = Math.Clamp(MaxHeight, 0, 1000),
        PictureGap = Math.Clamp(PictureGap, 0, 50), View = Math.Clamp(View, 0, 4), Zoom = Math.Clamp(Zoom, 25, 400),
        AutoSaveMinutes = Math.Clamp(AutoSaveMinutes, 0, 120), Format = Math.Clamp(Format, 0, 2),
        TextRendering = Math.Clamp(TextRendering, 0, 2)
    };
}
