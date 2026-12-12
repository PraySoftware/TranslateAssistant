using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

public sealed record SentenceLocation(int Page, IReadOnlyList<PageQuad> Regions);
public sealed record SentenceTextRegion(int Page, int Start, int End, PageQuad Region);

public sealed record SentenceOutlineEntry(string Id, int Page, string Text, IReadOnlyList<SentenceLocation> Locations)
{
    public Guid? SelectionId { get; init; }
    public IReadOnlyList<SentenceTextRegion> TextRegions { get; init; } = [];
    public IReadOnlyList<Guid> LayoutSelections { get; init; } = [];
    internal int SelectionOrder { get; init; } = -1;
    internal SentenceOutlineEntry? ComparisonSource { get; init; }
    internal IReadOnlyDictionary<int, PageRect[]>? ReplacedAreas { get; init; }
    public bool HasCustomLayout => Id.StartsWith("layout:", StringComparison.Ordinal);
}

public sealed class SentenceOutline
{
    private readonly Dictionary<int, SentenceOutlineEntry[]> entriesByPage;
    private readonly Dictionary<int, (SentenceOutlineEntry Entry, SentenceLocation Location)[]> locationsByPage;

    private SentenceOutline(SentenceOutlineEntry[] entries)
    {
        Entries = entries;
        entriesByPage = entries.GroupBy(entry => entry.Page).ToDictionary(group => group.Key, group => group.ToArray());
        locationsByPage = entries.SelectMany(entry => entry.Locations.Select(location => (Entry: entry, Location: location)))
            .GroupBy(hit => hit.Location.Page).ToDictionary(group => group.Key,
                group => group.OrderByDescending(hit => hit.Entry.SelectionId.HasValue)
                    .ThenByDescending(hit => hit.Entry.SelectionOrder).ToArray());
    }

    public IReadOnlyList<SentenceOutlineEntry> Entries { get; }

    public static SentenceOutline Create(IReadOnlyDictionary<int, PageOcr> pages) => Create(pages, preserveReviewed: null);

    internal static SentenceOutline Create(IReadOnlyDictionary<int, PageOcr> pages, Func<SentenceOutlineEntry, bool>? preserveReviewed)
    {
        var rowsByPage = pages.ToDictionary(pair => pair.Key, pair => OcrLineLayout.JoinRowFragments(
            pair.Value.VisibleLines(includeBoxed: false).Where(line => !string.IsNullOrWhiteSpace(line.Text))).ToArray());
        var ordered = rowsByPage.OrderBy(pair => pair.Key).Select(pair => (Page: pair.Key, Fragments: ReadPage(
            pair.Key, pair.Value, rowsByPage.GetValueOrDefault(pair.Key - 1, []), rowsByPage.GetValueOrDefault(pair.Key + 1, []),
            pages[pair.Key]))).ToArray();

        for (int i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Page != ordered[i - 1].Page + 1)
                continue;
            Fragment[] previousPage = ordered[i - 1].Fragments;
            Fragment[] currentPage = ordered[i].Fragments;
            Fragment? last = previousPage.LastOrDefault(fragment => !fragment.IsMarginal && fragment.SelectionId is null);
            Fragment? first = currentPage.FirstOrDefault(fragment => !fragment.IsMarginal && fragment.SelectionId is null);
            if (last is null || first is null || !CanContinue(last, first, previousPage, currentPage))
                continue;

            Fragment owner = last.Owner ?? last;
            owner.Append(first);
            first.Owner = owner;
        }

        var replacementAreas = pages.Where(page => page.Value.OutlineSelections is not null)
            .ToDictionary(page => page.Key, page => page.Value.ReadOutlineSelections());
        var entries = new List<SentenceOutlineEntry>();
        foreach (Fragment fragment in ordered.SelectMany(page => page.Fragments).Where(fragment => fragment.Owner is null))
        {
            SentenceOutlineEntry entry = fragment.ToEntry();
            var areas = entry.SelectionId is { } id && replacementAreas.ContainsKey(entry.Page)
                ? new Dictionary<int, PageRect[]> { [entry.Page] = pages[entry.Page].ReadOutlineSelections(id) }
                : entry.SelectionId is null ? replacementAreas : null;
            if (entry.SelectionId is { } selection && pages[entry.Page].OutlineSelections is { } order)
                entry = entry with { SelectionOrder = Array.IndexOf(order, selection) };
            SentenceOutlineEntry? retained = areas is { Count: > 0 } ? KeepUnselectedText(entry, areas) : entry;
            // Edits still describe the entire source sentence. A crop of one part must not turn
            // a deletion, confirmation or translation into an apparently new, unreviewed remainder.
            if (areas is not null && !ReferenceEquals(retained, entry) && preserveReviewed?.Invoke(entry) == true &&
                !entry.Locations.All(location => location.Regions.All(region => areas.GetValueOrDefault(location.Page, [])
                    .Any(box => OcrSelectionScope.Contains(box, region.Bounds)))))
                retained = entry;
            if (retained is not null)
                entries.Add(retained);
        }
        return new SentenceOutline([.. entries]);
    }

    private static SentenceOutlineEntry? KeepUnselectedText(SentenceOutlineEntry entry, IReadOnlyDictionary<int, PageRect[]> areas)
    {
        // Mask successful crops after segmenting the original page, so adjacent sentences keep their IDs and order.
        if (!entry.Locations.Any(location => areas.GetValueOrDefault(location.Page, []).Any(box =>
            location.Regions.Any(region => OcrComparison.IntersectsText(box, region.Bounds)))))
            return entry;

        var regions = new List<SentenceTextRegion>();
        bool[] removed = new bool[entry.Text.Length];
        foreach (SentenceTextRegion part in entry.TextRegions)
        {
            PageRect bounds = part.Region.Bounds;
            PageRect[] boxes = areas.GetValueOrDefault(part.Page, []);
            if (!boxes.Any(box => OcrComparison.IntersectsText(box, bounds)))
            {
                regions.Add(part);
                continue;
            }

            int[] offsets = [.. StringInfo.ParseCombiningCharacters(entry.Text[part.Start..part.End]), part.End - part.Start];
            int count = offsets.Length - 1;
            int from = 0;
            for (int index = 0; index <= count; index++)
            {
                if (index < count)
                {
                    PageRect glyph = OcrTextDiff.SliceQuad(part.Region, (double)index / count, (double)(index + 1) / count).Bounds;
                    if (!boxes.Any(box => glyph.Area > 0 && box.Intersect(glyph).Area >= glyph.Area * .55))
                        continue;
                    Array.Fill(removed, true, part.Start + offsets[index], offsets[index + 1] - offsets[index]);
                }
                if (index > from)
                    regions.Add(part with
                    {
                        Start = part.Start + offsets[from],
                        End = part.Start + offsets[index],
                        Region = OcrTextDiff.SliceQuad(part.Region, (double)from / count, (double)index / count)
                    });
                from = index + 1;
            }
        }
        if (!removed.Contains(true))
            return entry;
        if (regions.Count == 0)
            return null;

        var retained = new StringBuilder(entry.Text.Length);
        var positions = new int[entry.Text.Length + 1];
        bool omitted = false;
        for (int index = 0; index < entry.Text.Length; index++)
        {
            if (removed[index])
            {
                omitted = true;
                positions[index] = retained.Length;
                continue;
            }
            if (omitted && retained.Length > 0 && !char.IsWhiteSpace(retained[^1]) && !char.IsWhiteSpace(entry.Text[index]))
                retained.Append(' ');
            omitted = false;
            positions[index] = retained.Length;
            retained.Append(entry.Text[index]);
        }
        positions[^1] = retained.Length;
        string trimmedStart = retained.ToString().TrimStart();
        int leading = retained.Length - trimmedStart.Length;
        string text = trimmedStart.TrimEnd();
        if (text.Length == 0 || (!text.EnumerateRunes().Any(Rune.IsLetterOrDigit) &&
            entry.Text.EnumerateRunes().Any(Rune.IsLetterOrDigit)))
            return null;

        SentenceTextRegion[] parts = [.. regions.Select(part => part with
        {
            Start = Math.Clamp(positions[part.Start] - leading, 0, text.Length),
            End = Math.Clamp(positions[part.End - 1] + 1 - leading, 0, text.Length)
        }).Where(part => part.End > part.Start)];
        if (parts.Length == 0)
            return null;

        return entry with
        {
            Text = text,
            Locations = [.. parts.GroupBy(part => part.Page)
                .Select(group => new SentenceLocation(group.Key, [.. group.Select(part => part.Region)]))],
            TextRegions = parts,
            ComparisonSource = entry,
            ReplacedAreas = areas
        };
    }

    public IReadOnlyList<SentenceOutlineEntry> GetPage(int page) => entriesByPage.GetValueOrDefault(page) ?? [];

    internal SentenceOutline Filter(Func<SentenceOutlineEntry, bool> predicate) => new([.. Entries.Where(predicate)]);
    internal SentenceOutline WithEntries(IEnumerable<SentenceOutlineEntry> entries) => new([.. entries]);

    public SentenceOutlineEntry? Find(int page, PagePoint point) =>
        locationsByPage.GetValueOrDefault(page)?.FirstOrDefault(hit => hit.Location.Regions.Any(region => region.Contains(point))).Entry;

    private static Fragment[] ReadPage(int page, OcrLine[] rows, OcrLine[] previous, OcrLine[] next, PageOcr pageOcr)
    {
        OcrLine[] content = rows.Where(line => !IsPrintedPageNumber(line)).ToArray();
        OcrLine[] marginal = content.Where(line => IsMarginal(line, previous, next)).ToArray();
        LineBlock[] blocks = [.. OcrLineLayout.GroupBlocks(content.Except(marginal)).Select(lines => new LineBlock(lines, false)),
            .. marginal.Select(line => new LineBlock([line], true))];
        var fragments = new List<Fragment>();
        var splitOrdinals = new Dictionary<PageRect, int>();
        foreach (LineBlock block in ReadingOrder(blocks))
        {
            (string paragraph, SentenceMap.LineSpan[] spans) = SentenceMap.BuildParagraph(block.Lines);
            foreach ((int start, int end, bool complete) in OutlineSegments(paragraph, spans))
            {
                var parts = spans.Where(span => span.Start < end && span.End > start).ToArray();
                PageRect anchor = parts[0].Line.Region.Bounds;
                int ordinal = splitOrdinals.GetValueOrDefault(anchor);
                splitOrdinals[anchor] = ordinal + 1;
                string id = FormattableString.Invariant($"{page}:{anchor.X:F6}:{anchor.Y:F6}:{anchor.Width:F6}:{anchor.Height:F6}:{ordinal}");
                var location = new SentenceLocation(page, [.. parts.SelectMany(span => RegionsForPart(span, start, end))]);
                fragments.Add(new Fragment(id, paragraph[start..end], complete, block.IsMarginal,
                    parts[0].Line, parts[^1].Line, location,
                    [.. parts.SelectMany(span => TextRegionsForPart(page, span, start, end))]));
            }
        }
        AddBoxedSelections(fragments, page, pageOcr);
        return [.. fragments];
    }

    private static void AddBoxedSelections(List<Fragment> fragments, int page, PageOcr pageOcr)
    {
        var primary = pageOcr.PrimaryLines().Concat(pageOcr.Surya ?? [])
            .Where(line => line.SelectionId.HasValue && !string.IsNullOrWhiteSpace(line.Text));
        foreach (var group in primary.GroupBy(line => line.SelectionId!.Value))
        {
            OcrLine[] scoped = pageOcr.SelectionAreas?.GetValueOrDefault(group.Key) is { } boxes
                ? OcrSelectionScope.Constrain(group, boxes) : [.. group];
            if (scoped.Length == 0)
                continue;
            OcrEngine preferred = scoped.Any(line => line.Engine == OcrEngine.Paddle) ? OcrEngine.Paddle : OcrEngine.Surya;
            OcrLine[] primaryGroup = [.. scoped.Where(line => line.Engine == preferred)];
            OcrLine[] lines = preferred == OcrEngine.Paddle
                ? [.. primaryGroup, .. scoped.Where(line => line.Engine == OcrEngine.Surya)
                    .SelectMany(line => OcrComparison.UnmatchedFragments(line, primaryGroup.Select(item => item.Region.Bounds).ToArray()))]
                : primaryGroup;
            // Preserve each box's geometry, including the gaps between boxes in the same row.
            OcrLine[] rows = [.. OcrLineLayout.OrderRowFragments(lines)];
            (string text, SentenceMap.LineSpan[] spans) = SentenceMap.BuildParagraph(rows);
            var fragment = new Fragment($"{page}:box:{group.Key:N}", text, complete: true, marginal: false,
                rows[0], rows[^1], new SentenceLocation(page, [.. lines.Select(line => line.Region)]),
                [.. spans.SelectMany(span => TextRegionsForPart(page, span, 0, text.Length))]) { SelectionId = group.Key };
            PageRect anchor = fragment.First.Region.Bounds;
            int before = fragments.FindIndex(other =>
            {
                PageRect bounds = other.First.Region.Bounds;
                double overlap = Math.Min(anchor.Bottom, bounds.Bottom) - Math.Max(anchor.Y, bounds.Y);
                return overlap >= Math.Min(anchor.Height, bounds.Height) * .50 ? anchor.X < bounds.X : anchor.Y < bounds.Y;
            });
            if (before >= 0)
                fragments.Insert(before, fragment);
            else
                fragments.Add(fragment);
        }
    }

    private static IEnumerable<(int Start, int End, bool Complete)> OutlineSegments(string paragraph, SentenceMap.LineSpan[] spans)
    {
        foreach ((int start, int end, bool complete) in SentenceMap.Segments(paragraph))
        {
            int current = start;
            if (!complete)
            {
                foreach (var span in spans.Where(line => line.Start > start && line.Start < end))
                {
                    if (char.IsLower(span.Text[0]) || OcrLineLayout.IsCjk(span.Text[0]))
                        continue;
                    int previousEnd = span.Start;
                    while (previousEnd > current && char.IsWhiteSpace(paragraph[previousEnd - 1]))
                        previousEnd--;
                    yield return (current, previousEnd, false);
                    current = span.Start;
                }
            }
            yield return (current, end, complete);
        }
    }

    private static IEnumerable<PageQuad> RegionsForPart(SentenceMap.LineSpan span, int start, int end)
    {
        int left = Math.Max(0, start - span.Start);
        int right = Math.Min(span.Text.Length, end - span.Start);
        if (left == 0 && right == span.Text.Length)
            return [span.Line.Region];

        var words = span.Words.Where(word => word.Start < right && word.End > left).ToArray();
        if (words.Length == 0 || !SentenceMap.CoversLetters(span.Text, left, right, words))
            return [Slice(span.Line.Region, left, right, span.Text.Length)];

        return words.Select(word => Slice(word.Region, Math.Max(0, left - word.Start),
            Math.Min(right, word.End) - word.Start, word.End - word.Start));
    }

    private static PageQuad Slice(PageQuad quad, int left, int right, int length)
    {
        double start = (double)left / length;
        double end = (double)right / length;
        return new(At(quad.A, quad.B, start), At(quad.A, quad.B, end), At(quad.D, quad.C, end), At(quad.D, quad.C, start));

        static PagePoint At(PagePoint start, PagePoint end, double fraction) =>
            new(start.X + (end.X - start.X) * fraction, start.Y + (end.Y - start.Y) * fraction);
    }

    private static IEnumerable<SentenceTextRegion> TextRegionsForPart(int page, SentenceMap.LineSpan span, int start, int end)
    {
        int left = Math.Max(0, start - span.Start);
        int right = Math.Min(span.Text.Length, end - span.Start);
        var words = span.Words.Where(word => word.Start < right && word.End > left).ToArray();
        if (words.Length == 0 || !SentenceMap.CoversLetters(span.Text, left, right, words))
        {
            yield return new(page, left + span.Start - start, right + span.Start - start,
                Slice(span.Line.Region, left, right, span.Text.Length));
            yield break;
        }
        foreach (var word in words)
        {
            int from = Math.Max(left, word.Start);
            int to = Math.Min(right, word.End);
            yield return new(page, from + span.Start - start, to + span.Start - start,
                Slice(word.Region, from - word.Start, to - word.Start, word.End - word.Start));
        }
    }

    private static IEnumerable<LineBlock> ReadingOrder(LineBlock[] blocks)
    {
        if (blocks.Length < 2)
            return blocks;

        LineBlock[] byX = [.. blocks.OrderBy(block => block.Bounds.X)];
        if (byX[^1].Bounds.X - byX[0].Bounds.X >= .10)
        {
            double right = byX[0].Bounds.Right;
            for (int i = 1; i < byX.Length; i++)
            {
                double gap = byX[i].Bounds.X - right;
                if (gap >= .025)
                {
                    LineBlock[] leftColumn = byX[..i];
                    LineBlock[] rightColumn = byX[i..];
                    if (leftColumn.Min(block => block.Bounds.Y) <= rightColumn.Max(block => block.Bounds.Bottom) &&
                        rightColumn.Min(block => block.Bounds.Y) <= leftColumn.Max(block => block.Bounds.Bottom))
                        return ReadingOrder(leftColumn).Concat(ReadingOrder(rightColumn));
                }
                right = Math.Max(right, byX[i].Bounds.Right);
            }

            // A wide heading can cover the gutter while the body below still has columns.
            double width = byX.Max(block => block.Bounds.Right) - byX[0].Bounds.X;
            foreach (LineBlock heading in byX.Where(block => block.Bounds.Width >= width * .80))
            {
                LineBlock[] above = [.. blocks.Where(block => block.Bounds.Bottom <= heading.Bounds.Y)];
                LineBlock[] below = [.. blocks.Where(block => block.Bounds.Y >= heading.Bounds.Bottom)];
                if (above.Length + below.Length == blocks.Length - 1)
                    return ReadingOrder(above).Append(heading).Concat(ReadingOrder(below));
            }
        }

        return blocks.OrderBy(block => block.Bounds.Y).ThenBy(block => block.Bounds.X);
    }

    private static bool IsMarginal(OcrLine line, OcrLine[] previous, OcrLine[] next)
    {
        PageRect bounds = line.Region.Bounds;
        if (bounds.Y > .16 && bounds.Bottom < .84)
            return false;

        string text = line.Text.Trim();
        return previous.Concat(next).Any(other => text.Equals(other.Text.Trim(), StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(bounds.X - other.Region.Bounds.X) <= .05 && Math.Abs(bounds.Y - other.Region.Bounds.Y) <= .035);
    }

    private static bool IsPrintedPageNumber(OcrLine line)
    {
        PageRect bounds = line.Region.Bounds;
        if (bounds.Width >= .15 || (bounds.Y > .16 && bounds.Bottom < .84))
            return false;
        string number = line.Text.Trim(' ', '-', '–', '—', '(', ')', '[', ']');
        if (number.StartsWith("Page ", StringComparison.OrdinalIgnoreCase))
            number = number[5..].Trim();
        return number.Length != 0 && number.All(char.IsDigit);
    }

    private static bool CanContinue(Fragment previous, Fragment next, Fragment[] previousPage, Fragment[] nextPage)
    {
        PageRect from = previous.Last.Region.Bounds;
        PageRect to = next.First.Region.Bounds;
        double height = Math.Max(from.Height, to.Height);
        if (previous.Complete || from.Bottom < .72 || to.Y > .28 || Math.Min(from.Height, to.Height) < height * .65)
            return false;

        double overlap = Math.Min(from.Right, to.Right) - Math.Max(from.X, to.X);
        double offset = Math.Abs(from.X - to.X);
        bool aligned = offset <= .065 && overlap >= Math.Min(from.Width, to.Width) * .55;
        bool wrapsColumns = from.X - to.Right >= .025 && HasColumn(previousPage, to.X) && HasColumn(nextPage, from.X);
        if (!aligned && !wrapsColumns)
            return false;

        char first = next.Text.TrimStart('"', '\'', '“', '‘', '(', '（').FirstOrDefault();
        if (OcrLineLayout.IsCjk(first))
            return previous.Last.Text.Any(OcrLineLayout.IsCjk) && (wrapsColumns || offset <= Math.Clamp(height, .015, .035));

        return char.IsLower(first) || char.IsUpper(first) && ",;:—".Contains(previous.Last.Text.TrimEnd()[^1]);
    }

    private static bool HasColumn(Fragment[] page, double left) =>
        page.Any(fragment => !fragment.IsMarginal && Math.Abs(fragment.First.Region.Bounds.X - left) <= .04);

    private sealed class LineBlock(IReadOnlyList<OcrLine> lines, bool marginal)
    {
        public IReadOnlyList<OcrLine> Lines { get; } = lines;
        public bool IsMarginal { get; } = marginal;
        public PageRect Bounds { get; } = Enclose(lines);

        private static PageRect Enclose(IReadOnlyList<OcrLine> lines)
        {
            PageRect[] bounds = [.. lines.Select(line => line.Region.Bounds)];
            return PageRect.Between(new(bounds.Min(box => box.X), bounds.Min(box => box.Y)),
                new(bounds.Max(box => box.Right), bounds.Max(box => box.Bottom)));
        }
    }

    private sealed class Fragment(string id, string text, bool complete, bool marginal, OcrLine first, OcrLine last,
        SentenceLocation location, IReadOnlyList<SentenceTextRegion> mappedText)
    {
        private readonly List<SentenceLocation> locations = [location];
        private readonly List<SentenceTextRegion> textRegions = [.. mappedText];
        public string Text { get; private set; } = text;
        public bool Complete { get; } = complete;
        public bool IsMarginal { get; } = marginal;
        public OcrLine First { get; } = first;
        public OcrLine Last { get; } = last;
        public Fragment? Owner { get; set; }
        public Guid? SelectionId { get; init; }

        public void Append(Fragment continuation)
        {
            var combined = new StringBuilder(Text);
            OcrLineLayout.AppendText(combined, continuation.Text);
            Text = combined.ToString();
            int offset = Text.Length - continuation.Text.Length;
            textRegions.AddRange(continuation.textRegions.Select(region => region with
                { Start = region.Start + offset, End = region.End + offset }));
            locations.AddRange(continuation.locations);
        }

        public SentenceOutlineEntry ToEntry() => new(id, locations[0].Page, Text, locations.ToArray())
        { SelectionId = SelectionId, TextRegions = [.. textRegions] };
    }
}
