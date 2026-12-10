namespace TranslateAssistant.Core.Ocr;

internal static class OcrSelectionScope
{
    public static OcrLine[] Constrain(IEnumerable<OcrLine> lines, IReadOnlyList<PageRect> areas) =>
        [.. lines.Where(line => !string.IsNullOrWhiteSpace(line.Text)).SelectMany(line => ConstrainLine(line, areas))];

    public static bool Contains(PageRect area, PageRect bounds)
    {
        // Allow rounding in normalized page coordinates, never an extra pixel of the crop.
        const double epsilon = 1e-9;
        return bounds.Width > 0 && bounds.Height > 0 && area.Width > 0 && area.Height > 0 &&
            bounds.X >= area.X - epsilon && bounds.Right <= area.Right + epsilon &&
            bounds.Y >= area.Y - epsilon && bounds.Bottom <= area.Bottom + epsilon;
    }

    private static IEnumerable<OcrLine> ConstrainLine(OcrLine line, IReadOnlyList<PageRect> areas)
    {
        PageRect bounds = line.Region.Bounds;
        foreach (PageRect area in areas)
            if (Contains(area, bounds) && line.Words.All(word => Contains(area, word.Region.Bounds)))
            {
                yield return line;
                yield break;
            }

        // A detector can span the gap between two boxes or spill into padding. Preserve only
        // word spans with known coordinates and never approximate positions for the remaining text.
        SentenceMap.WordSpan[] spans = SentenceMap.RegionsForWords(line.Text, line.Words);
        int areaIndex = -1;
        int start = 0;
        for (int index = 0; index <= spans.Length; index++)
        {
            int nextArea = index < spans.Length ? FindArea(areas, spans[index].Region.Bounds) : -1;
            bool adjacent = index > start && index < spans.Length &&
                line.Text[spans[index - 1].End..spans[index].Start].All(character =>
                    char.IsWhiteSpace(character) || char.IsPunctuation(character));
            if (nextArea == areaIndex && (nextArea < 0 || adjacent))
                continue;
            if (areaIndex >= 0)
                yield return Fragment(line, spans[start..index]);
            areaIndex = nextArea;
            start = index;
        }
    }

    private static int FindArea(IReadOnlyList<PageRect> areas, PageRect bounds)
    {
        for (int index = 0; index < areas.Count; index++)
            if (Contains(areas[index], bounds))
                return index;
        return -1;
    }

    private static OcrLine Fragment(OcrLine source, SentenceMap.WordSpan[] words)
    {
        PageRect[] boxes = words.Select(word => word.Region.Bounds).ToArray();
        var bounds = PageRect.Between(new(boxes.Min(box => box.X), boxes.Min(box => box.Y)),
            new(boxes.Max(box => box.Right), boxes.Max(box => box.Bottom)));
        return source with
        {
            Text = source.Text[words[0].Start..words[^1].End],
            Region = PageQuad.FromRect(bounds),
            Words = [.. words.Select(word => new OcrWord(source.Text[word.Start..word.End], word.Region))]
        };
    }
}
