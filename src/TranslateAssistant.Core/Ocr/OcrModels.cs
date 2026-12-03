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

public sealed record OcrLine(string Text, PageQuad Region, double Score, OcrWord[] Words, bool IsManual = false);

public sealed record PageOcr(OcrLine[] Automatic, OcrLine[] Manual)
{
    public static PageOcr Empty { get; } = new([], []);

    public PageOcr WithSelection(IEnumerable<OcrLine> lines)
    {
        var newer = lines.Select(line => line with { IsManual = true }).ToArray();
        return this with { Manual = [.. Manual.Where(old => !newer.Any(line => Covers(line, old))), .. newer] };
    }

    public IReadOnlyList<OcrLine> VisibleLines() =>
        [.. Automatic.Where(old => !Manual.Any(line => Covers(line, old))), .. Manual];

    private static bool Covers(OcrLine replacement, OcrLine old)
    {
        PageRect region = old.Region.Bounds;
        return region.Area > 0 && replacement.Region.Bounds.Intersect(region).Area >= region.Area * .72;
    }
}
