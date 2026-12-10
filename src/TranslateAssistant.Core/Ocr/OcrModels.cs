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

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SelectionId { get; init; }
}

public sealed record PageOcr(OcrLine[] Automatic, OcrLine[] Manual, OcrLine[]? Surya = null, PageRect[]? SuryaCoverage = null)
{
    public static PageOcr Empty { get; } = new([], []);

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ComparisonPending { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PageRect[]? PendingComparisonRegions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid[]? ComparedSelections { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<Guid, PageRect[]>? SelectionAreas { get; init; }

    internal PageOcr WithKoreanComparison(OcrLine[] lines, OcrEngine engine, PageRect? selection, bool pending)
    {
        if (selection is { } area)
            return WithRegionOcr(lines, engine, [area], pending);

        PageOcr prior = pending ? this with
        {
            Automatic = [], Manual = [], Surya = null, SuryaCoverage = null, ComparedSelections = null, SelectionAreas = null
        } : this;
        PageOcr result = engine == OcrEngine.Surya ? prior.WithSurya(lines, null) : prior with { Automatic = lines };
        return result with { ComparisonPending = pending, PendingComparisonRegions = null };
    }

    internal PageOcr WithRegionOcr(OcrLine[] lines, OcrEngine engine, IReadOnlyList<PageRect> areas, bool? comparisonPending,
        Guid? selectionId = null)
    {
        PageRect[] readAreas = [.. areas.Where(area => lines.Any(line => OcrSelectionScope.Contains(area, line.Region.Bounds)))];
        bool replaceBoth = comparisonPending == true || selectionId.HasValue && comparisonPending == false;
        bool replacePrimary = replaceBoth || engine == OcrEngine.Paddle;
        bool replaceSurya = replaceBoth || engine == OcrEngine.Surya;
        PageOcr result = this with
        {
            Automatic = replacePrimary ? KeepOutside(Automatic, readAreas, selectionId) : Automatic,
            Manual = replacePrimary ? KeepOutside(Manual, readAreas, selectionId) : Manual,
            Surya = replaceSurya && Surya is not null ? KeepOutside(Surya, readAreas, selectionId) : Surya
        };

        if (engine == OcrEngine.Surya || comparisonPending == false)
            result = result with { Surya = result.Surya ?? [], SuryaCoverage = Cover(areas) };
        result = engine == OcrEngine.Surya
            ? result with { Surya = [.. result.Surya!, .. lines.Select(line => line with { Engine = OcrEngine.Surya })] }
            : result with { Manual = [.. result.Manual, .. lines.Select(line => line with { IsManual = true })] };
        if (selectionId is { } id)
        {
            if (result.SelectionAreas?.ContainsKey(id) != true)
            {
                Dictionary<Guid, PageRect[]> stored = result.SelectionAreas is { } existing ? new(existing) : [];
                stored[id] = [.. areas];
                result = result with { SelectionAreas = stored };
            }
            if ((comparisonPending == false || engine == OcrEngine.Surya) && result.ComparedSelections?.Contains(id) != true)
                result = result with { ComparedSelections = [.. result.ComparedSelections ?? [], id] };
        }
        if (comparisonPending is not { } pending)
            return result;
        PageRect[] otherRegions = (PendingComparisonRegions ?? [])
            .Where(region => !areas.Any(area => Covers(area, region, .99))).ToArray();
        return result with { PendingComparisonRegions = pending ? [.. otherRegions, .. areas] : otherRegions.Length == 0 ? null : otherRegions };
    }

    public PageOcr WithSelection(IEnumerable<OcrLine> lines, PageRect? selection = null)
    {
        var newer = lines.Select(line => line with { IsManual = true }).ToArray();
        if (selection is { } area && newer.Length > 0)
            return WithPaddleRegions(newer, [area]);
        return this with { Manual = [.. Manual.Where(old => !newer.Any(line => Covers(line, old))), .. newer] };
    }

    private PageOcr WithPaddleRegions(OcrLine[] lines, IReadOnlyList<PageRect> areas)
    {
        PageRect[] readAreas = areas.Where(area => lines.Any(line => area.Intersect(line.Region.Bounds).Area > 0)).ToArray();
        return this with
        {
            Automatic = KeepOutside(Automatic, readAreas),
            Manual = [.. KeepOutside(Manual, readAreas), .. lines.Select(line => line with { IsManual = true })]
        };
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
        return selection is { } area ? WithSuryaRegions(lines, [area]) : this with
        {
            Surya = [.. lines.Select(line => line with { Engine = OcrEngine.Surya })], SuryaCoverage = null, ComparedSelections = null
        };
    }

    private PageOcr WithSuryaRegions(OcrLine[] lines, IReadOnlyList<PageRect> areas)
        => this with
        {
            Surya = [.. KeepOutside(Surya ?? [], areas), .. lines.Select(line => line with { Engine = OcrEngine.Surya })],
            SuryaCoverage = Cover(areas)
        };

    private PageRect[]? Cover(IReadOnlyList<PageRect> areas)
    {
        IReadOnlyList<PageRect>? coverage = Surya is null ? [] : SuryaCoverage;
        if (coverage is not null)
            foreach (PageRect area in areas)
            {
                if (!coverage.Any(old => Covers(old, area, .99)))
                    coverage = [.. coverage.Where(old => !Covers(area, old, .99)), area];
            }
        return coverage?.ToArray();
    }

    private static OcrLine[] KeepOutside(OcrLine[] previous, IReadOnlyList<PageRect> areas, Guid? keepSelection = null) =>
        areas.Aggregate(previous, (lines, area) => [.. lines.SelectMany(line =>
            keepSelection.HasValue && line.SelectionId == keepSelection ? [line] : OcrComparison.OutsideSelection(line, area))]);

    private static bool Covers(OcrLine replacement, OcrLine old) => Covers(replacement.Region.Bounds, old.Region.Bounds, .72);

    private static bool Covers(PageRect outer, PageRect inner, double fraction) =>
        inner.Area > 0 && outer.Intersect(inner).Area >= inner.Area * fraction;
}
