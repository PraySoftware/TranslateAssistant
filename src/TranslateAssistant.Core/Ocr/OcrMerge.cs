namespace TranslateAssistant.Core.Ocr;

public readonly record struct TileLine(OcrLine Line, bool NearTileEdge, int TileIndex = -1);

public static class OcrMerge
{
    public static OcrLine[] FromTiles(IEnumerable<TileLine> input)
    {
        var merged = new List<TileLine>();
        foreach (TileLine original in input)
        {
            TileLine candidate = original;
            for (int i = merged.Count - 1; i >= 0; i--)
            {
                TileLine? joined = TryJoin(merged[i], candidate);
                if (joined is null)
                    continue;
                candidate = joined.Value;
                merged.RemoveAt(i);
            }
            merged.Add(candidate);
        }
        return merged.Select(candidate => candidate.Line).ToArray();
    }

    private static TileLine? TryJoin(TileLine first, TileLine second)
    {
        PageRect a = first.Line.Region.Bounds;
        PageRect b = second.Line.Region.Bounds;
        PageRect intersection = a.Intersect(b);
        if (intersection.Width == 0 || intersection.Height < Math.Min(a.Height, b.Height) * .70)
            return null;

        var aText = first.Line.Text.Trim();
        var bText = second.Line.Text.Trim();
        if (intersection.Area >= Math.Min(a.Area, b.Area) * .65)
        {
            bool differentTiles = first.TileIndex >= 0 && second.TileIndex >= 0 && first.TileIndex != second.TileIndex;
            bool sameTileRegion = differentTiles && intersection.Area >= Math.Max(a.Area, b.Area) * .80;
            if (sameTileRegion || aText.Equals(bText, StringComparison.OrdinalIgnoreCase))
            {
                if (first.NearTileEdge != second.NearTileEdge)
                    return first.NearTileEdge ? second : first;
                return first.Line.Score >= second.Line.Score ? first : second;
            }
            if (first.NearTileEdge && bText.Contains(aText, StringComparison.OrdinalIgnoreCase))
                return second;
            if (second.NearTileEdge && aText.Contains(bText, StringComparison.OrdinalIgnoreCase))
                return first;
            // Across separate selection boxes or tiles, a smaller edge-clipped sliver subsumed by a full detection is noise.
            if (differentTiles && intersection.Area >= Math.Min(a.Area, b.Area) * .80)
                return a.Area >= b.Area ? first : second;
        }

        if (!first.NearTileEdge && !second.NearTileEdge)
            return null;
        return a.X <= b.X ? Stitch(first, second) : Stitch(second, first);
    }

    private static TileLine? Stitch(TileLine left, TileLine right)
    {
        string prefix = left.Line.Text.TrimEnd();
        string suffix = right.Line.Text.TrimStart();
        int overlap = Math.Min(prefix.Length, suffix.Length) - 1;
        for (; overlap >= 2; overlap--)
        {
            if (prefix.AsSpan(prefix.Length - overlap).Equals(suffix.AsSpan(0, overlap), StringComparison.OrdinalIgnoreCase))
                break;
        }
        if (overlap < 2 || !prefix.AsSpan(prefix.Length - overlap).ContainsAnyExcept(' ', '.', ','))
            return null;

        PageRect a = left.Line.Region.Bounds;
        PageRect b = right.Line.Region.Bounds;
        if (b.Right <= a.Right)
            return null;
        var region = PageRect.Between(new(a.X, Math.Min(a.Y, b.Y)), new(b.Right, Math.Max(a.Bottom, b.Bottom)));
        var words = left.Line.Words.ToList();
        foreach (OcrWord word in right.Line.Words)
        {
            PageRect bounds = word.Region.Bounds;
            if (!words.Any(other => other.Text.Equals(word.Text, StringComparison.OrdinalIgnoreCase) &&
                other.Region.Bounds.Intersect(bounds).Area > bounds.Area * .45))
                words.Add(word);
        }
        return new TileLine(new OcrLine(prefix + suffix[overlap..], PageQuad.FromRect(region),
            Math.Min(left.Line.Score, right.Line.Score), [.. words.OrderBy(word => word.Region.Bounds.X)]), true);
    }
}
