using System.Text.Json.Serialization;

namespace TranslateAssistant.Core.Ocr;

public readonly record struct PageQuad(PagePoint A, PagePoint B, PagePoint C, PagePoint D)
{
    [JsonIgnore]
    public PageRect Bounds => PageRect.Between(
        new PagePoint(Math.Min(Math.Min(A.X, B.X), Math.Min(C.X, D.X)), Math.Min(Math.Min(A.Y, B.Y), Math.Min(C.Y, D.Y))),
        new PagePoint(Math.Max(Math.Max(A.X, B.X), Math.Max(C.X, D.X)), Math.Max(Math.Max(A.Y, B.Y), Math.Max(C.Y, D.Y))));

    public static PageQuad FromRect(PageRect rect) => new(new(rect.X, rect.Y), new(rect.Right, rect.Y),
        new(rect.Right, rect.Bottom), new(rect.X, rect.Bottom));

    public bool Contains(PagePoint point)
    {
        if (!Bounds.Contains(point))
            return false;
        double first = Cross(A, B), second = Cross(B, C), third = Cross(C, D), fourth = Cross(D, A);
        return (first >= 0 && second >= 0 && third >= 0 && fourth >= 0) ||
            (first <= 0 && second <= 0 && third <= 0 && fourth <= 0);

        double Cross(PagePoint start, PagePoint end) =>
            (end.X - start.X) * (point.Y - start.Y) - (end.Y - start.Y) * (point.X - start.X);
    }
}

public sealed record OcrWord(string Text, PageQuad Region);

public sealed record OcrLine(string Text, PageQuad Region, double Score, OcrWord[] Words, bool IsManual = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public OcrEngine Engine { get; init; }
}

public sealed record PageOcr(OcrLine[] Automatic, OcrLine[] Manual, OcrLine[]? Surya = null, PageRect[]? SuryaCoverage = null)
{
    public static PageOcr Empty { get; } = new([], []);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ComparisonPending { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PageRect[]? PendingComparisonRegions { get; init; }

    internal PageOcr WithKoreanComparison(OcrLine[] lines, OcrEngine engine, PageRect? selection, bool pending)
    {
        PageOcr prior = this;
        if (pending)
        {
            prior = selection is { } region ? this with
            {
                Automatic = KeepOutside(Automatic, region),
                Manual = KeepOutside(Manual, region),
                Surya = Surya is null ? null : KeepOutside(Surya, region)
            } : this with { Automatic = [], Manual = [], Surya = null, SuryaCoverage = null };
        }

        PageOcr result = engine == OcrEngine.Surya ? prior.WithSurya(lines, selection) :
            selection is null ? prior with { Automatic = lines } : prior.WithSelection(lines);
        if (selection is not { } area)
            return result with { ComparisonPending = pending, PendingComparisonRegions = null };

        PageRect[] otherRegions = (PendingComparisonRegions ?? []).Where(region => area.Intersect(region).Area < region.Area * .99).ToArray();
        return result with { PendingComparisonRegions = pending ? [.. otherRegions, area] : otherRegions.Length == 0 ? null : otherRegions };
    }

    public PageOcr WithSelection(IEnumerable<OcrLine> lines, PageRect? selection = null)
    {
        var newer = lines.Select(line => line with { IsManual = true }).ToArray();
        if (selection is { } area && newer.Length > 0)
            return this with { Automatic = KeepOutside(Automatic, area), Manual = [.. KeepOutside(Manual, area), .. newer] };
        return this with { Manual = [.. Manual.Where(old => !newer.Any(line => Covers(line, old))), .. newer] };
    }

    internal IReadOnlyList<OcrLine> PrimaryLines() =>
        [.. Automatic.Where(old => !Manual.Any(line => Covers(line, old))), .. Manual];

    public IReadOnlyList<OcrLine> VisibleLines()
    {
        IReadOnlyList<OcrLine> primary = PrimaryLines();
        if (Surya is null)
            return primary;
        PageRect[] covered = primary.Select(line => line.Region.Bounds).ToArray();
        return [.. primary, .. Surya.SelectMany(line => OcrComparison.UnmatchedFragments(line, covered))];
    }

    internal IReadOnlyList<OcrLine> SuryaLines(IReadOnlyList<OcrLine> primarySurya)
    {
        if (Surya is null)
            return primarySurya;
        if (primarySurya.Count == 0)
            return Surya;
        PageRect[] covered = primarySurya.Select(line => line.Region.Bounds).ToArray();
        return [.. primarySurya, .. Surya.SelectMany(line => OcrComparison.UnmatchedFragments(line, covered))];
    }

    public PageOcr WithSurya(OcrLine[] lines, PageRect? selection)
    {
        lines = [.. lines.Select(line => line with { Engine = OcrEngine.Surya })];
        if (selection is not { } area)
            return this with { Surya = lines, SuryaCoverage = null };

        OcrLine[] kept = KeepOutside(Surya ?? [], area);
        PageRect[]? coverage = Surya switch
        {
            null => [area],
            _ when SuryaCoverage is null => null,
            _ when SuryaCoverage.Any(old => old.Intersect(area).Area >= area.Area * .99) => SuryaCoverage,
            _ => [.. SuryaCoverage.Where(old => old.Intersect(area).Area < old.Area * .99), area]
        };
        return this with { Surya = [.. kept, .. lines], SuryaCoverage = coverage };
    }

    private static OcrLine[] KeepOutside(OcrLine[] previous, PageRect region) =>
        [.. previous.SelectMany(line => OcrComparison.OutsideSelection(line, region))];

    private static bool Covers(OcrLine replacement, OcrLine old)
    {
        PageRect region = old.Region.Bounds;
        return region.Area > 0 && replacement.Region.Bounds.Intersect(region).Area >= region.Area * .72;
    }
}
