using System.Text;

namespace TranslateAssistant.Core.Ocr;

public static class OcrSelectionText
{
    public static string FormatRows(IEnumerable<OcrLine> lines) => string.Join(Environment.NewLine,
        OcrLineLayout.JoinRowFragments(lines).Select(line => line.Text));

    public static string Read(PageOcr page, PageRect region, bool preferSurya = false)
    {
        region = region.Intersect(PageRect.FullPage);
        if (!(region.Area > 0))
            return string.Empty;

        var primary = page.PrimaryLines(maskBoxed: true);
        var surya = page.SuryaLines(primary.Where(line => line.Engine == OcrEngine.Surya).ToArray(), maskBoxed: true);
        string text = ReadLines(preferSurya ? surya : primary, region);
        return text.Length > 0 ? text : ReadLines(preferSurya ? primary : surya, region);
    }

    private static string ReadLines(IReadOnlyList<OcrLine> lines, PageRect region)
    {
        var result = new StringBuilder();
        foreach (OcrLine line in lines.Where(line => region.Intersect(line.Region.Bounds).Area > 0)
            .OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X))
        {
            string text = ReadLine(line, region);
            if (text.Length > 0)
                OcrLineLayout.AppendText(result, text);
        }
        return result.ToString();
    }

    private static string ReadLine(OcrLine line, PageRect region)
    {
        if (HasOverlap(line.Region, region, .86, includeTightSelection: false))
            return line.Text.Trim();

        var selected = new StringBuilder();
        int cursor = 0;
        int previousEnd = -1;
        foreach (OcrWord word in line.Words)
        {
            string fragment = word.Text.Trim();
            if (fragment.Length == 0)
                continue;
            int start = line.Text.IndexOf(fragment, cursor, StringComparison.OrdinalIgnoreCase);
            if (start >= 0)
                cursor = start + fragment.Length;
            if (!HasOverlap(word.Region, region, .45, includeTightSelection: true))
            {
                previousEnd = -1;
                continue;
            }

            // A provider can box several parts of a single word. Keep the original spacing when the parts align.
            if (previousEnd >= 0 && start >= previousEnd && line.Text[previousEnd..start].All(IsSeparator))
                selected.Append(line.Text.AsSpan(previousEnd, start - previousEnd)).Append(fragment);
            else
                OcrLineLayout.AppendText(selected, fragment);
            previousEnd = start >= 0 ? cursor : -1;
        }
        return selected.ToString();
    }

    private static bool IsSeparator(char character) => char.IsWhiteSpace(character) || char.IsPunctuation(character);

    private static bool HasOverlap(PageQuad quad, PageRect region, double fraction, bool includeTightSelection)
    {
        if (!(region.Intersect(quad.Bounds).Area > 0))
            return false;

        Span<PagePoint> vertices = stackalloc PagePoint[8];
        Span<PagePoint> scratch = stackalloc PagePoint[8];
        vertices[0] = quad.A;
        vertices[1] = quad.B;
        vertices[2] = quad.C;
        vertices[3] = quad.D;
        double area = PolygonArea(vertices[..4]);
        if (!(area > 0))
            return false;

        int count = Clip(vertices[..4], scratch, region.X, useX: true, sign: 1);
        count = Clip(scratch[..count], vertices, region.Right, useX: true, sign: -1);
        count = Clip(vertices[..count], scratch, region.Y, useX: false, sign: 1);
        count = Clip(scratch[..count], vertices, region.Bottom, useX: false, sign: -1);
        double referenceArea = includeTightSelection ? Math.Min(area, region.Area) : area;
        return PolygonArea(vertices[..count]) >= referenceArea * fraction;
    }

    private static int Clip(ReadOnlySpan<PagePoint> polygon, Span<PagePoint> output, double boundary, bool useX, int sign)
    {
        if (polygon.IsEmpty)
            return 0;

        int count = 0;
        PagePoint previous = polygon[^1];
        double prior = ((useX ? previous.X : previous.Y) - boundary) * sign;
        foreach (PagePoint vertex in polygon)
        {
            double distance = ((useX ? vertex.X : vertex.Y) - boundary) * sign;
            if (prior * distance < 0)
            {
                double t = prior / (prior - distance);
                output[count++] = new(previous.X + (vertex.X - previous.X) * t, previous.Y + (vertex.Y - previous.Y) * t);
            }
            if (distance >= 0)
                output[count++] = vertex;
            previous = vertex;
            prior = distance;
        }
        return count;
    }

    private static double PolygonArea(ReadOnlySpan<PagePoint> polygon)
    {
        double twiceArea = 0;
        for (int i = 0; i < polygon.Length; i++)
        {
            PagePoint a = polygon[i], b = polygon[(i + 1) % polygon.Length];
            twiceArea += a.X * b.Y - a.Y * b.X;
        }
        return Math.Abs(twiceArea) / 2;
    }
}
