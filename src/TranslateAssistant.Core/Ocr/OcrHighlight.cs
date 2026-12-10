using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Ocr;

public readonly record struct OcrHighlight(PageQuad Region, bool SingleGlyph)
{
    internal PageRect? SelectionBoundary { get; init; }

    public PageQuad FitTo(PixelRaster raster)
    {
        PageRect bounds = Region.Bounds.Intersect(PageRect.FullPage);
        if (bounds.Area == 0 || Math.Abs(Region.A.Y - Region.B.Y) > bounds.Height * .15 ||
            Math.Abs(Region.D.Y - Region.C.Y) > bounds.Height * .15)
            return Region;

        double left = bounds.X * raster.Width, right = bounds.Right * raster.Width;
        int top = Math.Max(0, (int)Math.Floor(bounds.Y * raster.Height));
        int bottom = Math.Min(raster.Height, (int)Math.Ceiling(bounds.Bottom * raster.Height));
        int height = bottom - top;
        if (right - left < 2 || height < 5)
            return Region;

        // OCR boxes can begin or end inside a glyph. Include nearby ink without searching the whole line.
        int margin = Math.Max(2, height / 3);
        int start = Math.Max(0, (int)Math.Floor(left) - margin), end = Math.Min(raster.Width, (int)Math.Ceiling(right) + margin);
        Span<int> histogram = stackalloc int[16];
        histogram.Clear();
        for (int y = top; y < bottom; y++)
        for (int x = start; x < end; x++)
            histogram[Luminance(x, y) / 16]++;

        int paper = 15, samples = histogram[paper];
        while (paper > 0 && samples * 4 < (end - start) * height)
            samples += histogram[--paper];
        if (paper < 8)
            return Region;

        int threshold = paper * 16 - 45;
        var runs = new List<InkRun>();
        InkRun? current = null;
        for (int x = start; x < end; x++)
        {
            int first = bottom, last = top;
            for (int y = top; y < bottom; y++)
            {
                if (Luminance(x, y) >= threshold)
                    continue;
                first = Math.Min(first, y);
                last = y + 1;
            }

            if (first < last)
            {
                current = current is { } run
                    ? new InkRun(run.Left, x + 1, Math.Min(run.Top, first), Math.Max(run.Bottom, last))
                    : new InkRun(x, x + 1, first, last);
            }
            else if (current is { } completed)
            {
                runs.Add(completed);
                current = null;
            }
        }
        if (current is { } remaining)
            runs.Add(remaining);

        var nearby = runs.Where(run => Overlap(run) > 0 && run.Right - run.Left < end - start);
        InkRun[] selected = SingleGlyph
            ? [.. nearby.OrderByDescending(run => Overlap(run) - .25 * Math.Abs(run.Left + run.Right - left - right)).Take(1)]
            : [.. nearby.Where(run => Overlap(run) >= Math.Min(run.Right - run.Left, right - left) * .34)];
        if (selected.Length == 0)
            return Region;

        // One pixel of padding separates the frame from the strokes at the current zoom.
        PageRect fitted = PageRect.Between(
            new PagePoint((double)Math.Max(0, selected.Min(run => run.Left) - 1) / raster.Width,
                (double)Math.Max(0, selected.Min(run => run.Top) - 1) / raster.Height),
            new PagePoint((double)Math.Min(raster.Width, selected.Max(run => run.Right) + 1) / raster.Width,
                (double)Math.Min(raster.Height, selected.Max(run => run.Bottom) + 1) / raster.Height));
        if (SelectionBoundary is { } area)
            fitted = fitted.Intersect(area);
        return fitted.Area > 0 ? PageQuad.FromRect(fitted) : Region;

        double Overlap(InkRun run) => Math.Min(right, run.Right) - Math.Max(left, run.Left);

        int Luminance(int x, int y)
        {
            int offset = y * raster.Stride + x * 4;
            return (raster.Pixels[offset] + 2 * raster.Pixels[offset + 1] + raster.Pixels[offset + 2]) / 4;
        }
    }

    private readonly record struct InkRun(int Left, int Right, int Top, int Bottom);
}
