using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

public enum OcrAgreement { Unchecked, Match, Different }

public readonly record struct OcrTextDifference(int Start, int Length);

public sealed record OcrComparison(OcrAgreement Agreement, string PaddleText, string SuryaText)
{
    public bool ShowUncomparedSurya { get; init; }
    public IReadOnlyList<OcrTextDifference> PaddleDifferences { get; init; } = [];
    public IReadOnlyList<OcrTextDifference> SuryaDifferences { get; init; } = [];
    private IReadOnlyDictionary<int, OcrHighlight[]> Regions { get; init; } = new Dictionary<int, OcrHighlight[]>();
    public IReadOnlyList<OcrHighlight> DifferenceHighlights(int page) => Regions.GetValueOrDefault(page) ?? [];
    public IReadOnlyList<PageQuad> DifferenceRegions(int page) => DifferenceHighlights(page).Select(highlight => highlight.Region).ToArray();

    public (IReadOnlyList<OcrTextDifference> Paddle, IReadOnlyList<OcrTextDifference> Surya) GetCharacterDifferences() =>
        Agreement == OcrAgreement.Unchecked || PaddleText == SuryaText ? ([], []) : OcrCharacterDiff.Compare(PaddleText, SuryaText);

    public static OcrComparison Compare(SentenceOutlineEntry entry, IReadOnlyDictionary<int, PageOcr> pages)
    {
        var paddle = new StringBuilder();
        var surya = new StringBuilder();
        var paddleLines = new List<OcrTextDiff.LocatedLine>();
        var suryaLines = new List<OcrTextDiff.LocatedLine>();
        bool covered = entry.Locations.Count > 0;
        bool showUncomparedSurya = false;
        foreach (SentenceLocation location in entry.Locations)
        {
            if (!pages.TryGetValue(location.Page, out PageOcr? page))
            {
                covered = false;
                continue;
            }

            PageRect[] regions = location.Regions.Select(quad => quad.Bounds).ToArray();
            bool includeBoxed = entry.SelectionId.HasValue || entry.LayoutSelections.Count > 0;
            IReadOnlyList<OcrLine> primary = page.PrimaryLines(includeBoxed);
            PageRect[] removed = entry.ReplacedAreas?.GetValueOrDefault(location.Page) ?? [];
            IEnumerable<OcrLine> Remaining(IEnumerable<OcrLine> lines) => removed.Aggregate(lines,
                (current, area) => current.SelectMany(line => OutsideSelection(line, area)));
            if (entry.SelectionId is { } selectionId)
            {
                bool pending = page.PendingComparisonRegions?.Any(area => regions.Any(region => IntersectsText(area, region))) == true;
                covered &= !pending && page.ComparedSelections?.Contains(selectionId) == true;
                PageRect[]? boxes = page.SelectionAreas?.GetValueOrDefault(selectionId);
                IEnumerable<OcrLine> BoxLines(IEnumerable<OcrLine> source)
                {
                    var tagged = source.Where(line => line.SelectionId == selectionId);
                    return Remaining(boxes is null ? tagged : OcrSelectionScope.Constrain(tagged, boxes));
                }

                ReadFragments(BoxLines(primary.Where(line => line.Engine == OcrEngine.Paddle)), location.Page, paddle, paddleLines, join: false);
                ReadFragments(BoxLines(page.Surya ?? []), location.Page, surya, suryaLines, join: false);
                showUncomparedSurya |= surya.Length > 0;
                continue;
            }

            primary = [.. primary.Where(Included)];
            OcrLine[] primarySurya = primary.Where(line => line.Engine == OcrEngine.Surya).ToArray();
            bool usesPrimarySurya = primarySurya.Any(line => regions.Any(region => IntersectsText(line.Region.Bounds, region)));
            bool comparisonPending = page.ComparisonPending || page.PendingComparisonRegions?.Any(area =>
                regions.Any(region => IntersectsText(area, region))) == true;
            showUncomparedSurya |= usesPrimarySurya || comparisonPending;
            Read(Remaining(primary.Where(line => line.Engine == OcrEngine.Paddle)), regions, location.Page, paddle, paddleLines, entry.HasCustomLayout);
            bool CoveredSelection(PageRect region) => entry.LayoutSelections.Any(id => page.ComparedSelections?.Contains(id) == true &&
                page.SelectionAreas?.GetValueOrDefault(id)?.Any(area => area.Intersect(region).Area >= region.Area * .84) == true);
            if (page.Surya is null || (page.SuryaCoverage is { } coverage && regions.Any(region =>
                !CoveredSelection(region) && !coverage.Any(area => area.Intersect(region).Area >= region.Area * .84))))
            {
                covered = false;
                Read(Remaining(primarySurya), regions, location.Page, surya, suryaLines, entry.HasCustomLayout);
                continue;
            }

            covered &= entry.LayoutSelections.All(id => page.SelectionAreas?.ContainsKey(id) != true ||
                page.ComparedSelections?.Contains(id) == true);
            if (usesPrimarySurya || comparisonPending)
                covered = false;
            Read(Remaining(page.SuryaLines(primarySurya, includeBoxed).Where(Included)), regions, location.Page, surya, suryaLines, entry.HasCustomLayout);

            bool Included(OcrLine line) => line.SelectionId is not { } id || entry.LayoutSelections.Contains(id);
        }

        string paddleText = paddle.ToString();
        string suryaText = surya.ToString();
        OcrAgreement agreement = !covered ? OcrAgreement.Unchecked :
            Normalize(paddleText) == Normalize(suryaText) ? OcrAgreement.Match : OcrAgreement.Different;
        var comparison = new OcrComparison(agreement, paddleText, suryaText) { ShowUncomparedSurya = showUncomparedSurya };
        if (agreement != OcrAgreement.Different)
            return comparison;

        var differences = OcrTextDiff.Compare(paddleLines, suryaLines);
        if (differences.Paddle.Length == 0 && differences.Surya.Length == 0)
            return comparison with { Agreement = OcrAgreement.Match };

        if (entry.ComparisonSource is { } source)
        {
            // Comparing cropped remnants can move a diff beyond the selection. Keep only pre-existing page marks there.
            OcrComparison original = Compare(source, pages);
            return comparison with
            {
                PaddleDifferences = differences.Paddle,
                SuryaDifferences = differences.Surya,
                Regions = original.Regions.ToDictionary(pair => pair.Key,
                    pair => pair.Value.Where(mark => !(entry.ReplacedAreas?.GetValueOrDefault(pair.Key) ?? [])
                        .Any(area => area.Intersect(mark.Region.Bounds).Area > 0)).ToArray())
            };
        }

        if (entry.SelectionId is { } box)
            foreach ((int page, OcrHighlight[] marks) in differences.Regions.ToArray())
                if (pages[page].SelectionAreas?.GetValueOrDefault(box) is { } areas)
                    differences.Regions[page] = [.. marks.Select(mark => mark with
                    {
                        SelectionBoundary = areas.Where(area => OcrSelectionScope.Contains(area, mark.Region.Bounds))
                            .OrderBy(area => area.Area).Select(area => (PageRect?)area).FirstOrDefault()
                    }).Where(mark => mark.SelectionBoundary.HasValue)];

        return comparison with
        {
            PaddleDifferences = differences.Paddle,
            SuryaDifferences = differences.Surya,
            Regions = differences.Regions
        };
    }

    internal static bool IntersectsText(PageRect first, PageRect second)
    {
        PageRect shared = first.Intersect(second);
        return shared.Height > Math.Min(first.Height, second.Height) * .36 &&
            shared.Width > Math.Min(first.Width, second.Width) * .19;
    }

    internal static IEnumerable<OcrLine> UnmatchedFragments(OcrLine alternate, PageRect[] primary)
    {
        PageRect line = alternate.Region.Bounds;
        if (!primary.Any(bounds => IntersectsText(line, bounds)))
        {
            yield return alternate;
            yield break;
        }

        var words = SentenceMap.RegionsForWords(alternate.Text, alternate.Words);
        int from = 0;
        for (int index = 0; index <= words.Length; index++)
        {
            if (index < words.Length && !primary.Any(bounds => CoversWord(bounds, words[index].Region.Bounds)))
                continue;
            if (index > from)
            {
                var fragment = words[from..index];
                var boxes = fragment.Select(word => word.Region.Bounds).ToArray();
                var bounds = PageRect.Between(new(boxes.Min(box => box.X), boxes.Min(box => box.Y)),
                    new(boxes.Max(box => box.Right), boxes.Max(box => box.Bottom)));
                yield return alternate with
                {
                    Text = TextBetweenWords(alternate.Text, fragment[0], fragment[^1]),
                    Region = PageQuad.FromRect(bounds),
                    Words = fragment.Select(word => new OcrWord(alternate.Text[word.Start..word.End], word.Region)).ToArray()
                };
            }
            from = index + 1;
        }

        static bool CoversWord(PageRect source, PageRect word)
        {
            PageRect shared = source.Intersect(word);
            return shared.Width >= word.Width * .53 && shared.Height > Math.Min(source.Height, word.Height) * .36;
        }
    }

    internal static IEnumerable<OcrLine> OutsideSelection(OcrLine line, PageRect selection)
    {
        PageRect bounds = line.Region.Bounds;
        if (!IntersectsText(bounds, selection))
            return [line];

        var wordSpans = SentenceMap.RegionsForWords(line.Text, line.Words);
        if (wordSpans.Length > 0)
        {
            OcrWord[] words = SplitWordsAtSentenceBoundaries(line.Text, wordSpans);
            if (words.Length > 1 || wordSpans[0].Start != 0 || wordSpans[0].End != line.Text.TrimEnd().Length)
                return UnmatchedFragments(line with { Words = words }, [selection]);
        }

        PageRect shared = bounds.Intersect(selection);
        double left = (shared.X - bounds.X) / bounds.Width;
        double right = (shared.Right - bounds.X) / bounds.Width;
        int[] characters = StringInfo.ParseCombiningCharacters(line.Text);
        var fragments = new List<OcrLine>(2);
        AddFragment(0, left);
        AddFragment(right, 1);
        return fragments;

        void AddFragment(double start, double end)
        {
            string text = line.Text[Offset(start)..Offset(end)].Trim();
            if (text.Length > 0)
                fragments.Add(line with { Text = text, Region = OcrTextDiff.SliceQuad(line.Region, start, end), Words = [] });
        }

        int Offset(double position)
        {
            int index = Math.Clamp((int)Math.Round(position * characters.Length), 0, characters.Length);
            return index == characters.Length ? line.Text.Length : characters[index];
        }
    }

    private static OcrWord[] SplitWordsAtSentenceBoundaries(string text, SentenceMap.WordSpan[] words)
    {
        // Some engines label a complete row as one word, even when it contains several sentences.
        int[] ends = [.. SentenceMap.Segments(text).Select(segment => segment.End)];
        var result = new List<OcrWord>();
        foreach (var word in words)
        {
            int start = word.Start;
            foreach (int end in ends.Where(end => word.Start < end && end < word.End).Append(word.End))
            {
                string fragment = text[start..end].Trim();
                if (fragment.Length > 0)
                    result.Add(new OcrWord(fragment, OcrTextDiff.SliceQuad(word.Region,
                        (double)(start - word.Start) / (word.End - word.Start), (double)(end - word.Start) / (word.End - word.Start))));
                start = end;
            }
        }
        return [.. result];
    }

    private static void Read(IEnumerable<OcrLine> lines, PageRect[] regions, int page, StringBuilder text,
        List<OcrTextDiff.LocatedLine> locatedLines, bool strict = false)
    {
        var fragments = new List<OcrLine>();
        foreach (OcrLine line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
                continue;
            PageRect bounds = line.Region.Bounds;
            var matches = regions.Where(region => IntersectsText(bounds, region)).ToArray();
            if (matches.Length == 0)
                continue;

            double left = Math.Max(bounds.X, matches.Min(region => region.X));
            double right = Math.Min(bounds.Right, matches.Max(region => region.Right));
            var words = SentenceMap.RegionsForWords(line.Text, line.Words);
            bool wholeLine = right - left >= bounds.Width * (strict ? .997 : .86);
            (int start, int end) = wholeLine ? (0, line.Text.Length) :
                strict ? StrictSlice(line, words, left, right) : Slice(line, words, left, right);
            while (start < end && char.IsWhiteSpace(line.Text[start]))
                start++;
            while (end > start && char.IsWhiteSpace(line.Text[end - 1]))
                end--;
            if (start == end)
                continue;

            var clippedWords = words.Where(word => start <= word.Start && word.End <= end)
                .Select(word => new OcrWord(line.Text[word.Start..word.End], word.Region)).ToArray();
            PageQuad region = wholeLine ? line.Region :
                OcrTextDiff.SliceQuad(line.Region, (left - bounds.X) / bounds.Width, (right - bounds.X) / bounds.Width);
            fragments.Add(line with { Text = line.Text[start..end], Region = region, Words = clippedWords });
        }

        ReadFragments(fragments, page, text, locatedLines);
    }

    private static void ReadFragments(IEnumerable<OcrLine> fragments, int page, StringBuilder text,
        List<OcrTextDiff.LocatedLine> locatedLines, bool join = true)
    {
        var nonempty = fragments.Where(line => !string.IsNullOrWhiteSpace(line.Text));
        var ordered = join
            ? OcrLineLayout.JoinRowFragments(nonempty).OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X)
            : OcrLineLayout.OrderRowFragments(nonempty);
        foreach (OcrLine fragment in ordered)
        {
            OcrLineLayout.AppendText(text, fragment.Text);
            locatedLines.Add(new OcrTextDiff.LocatedLine(page, text.Length - fragment.Text.Length, fragment));
        }
    }

    private static (int Start, int End) Slice(OcrLine line, SentenceMap.WordSpan[] words, double left, double right)
    {
        if (words is [var span] && span.Start == 0 && span.End == line.Text.Length)
            return StrictSlice(line, words, left, right);

        var selected = words.Where(word =>
        {
            PageRect bounds = word.Region.Bounds;
            double midpoint = (bounds.X + bounds.Right) / 2;
            return midpoint >= left && midpoint <= right;
        }).ToArray();
        if (selected.Length > 0)
            return RangeBetweenWords(line.Text, selected[0], selected[^1]);

        PageRect lineBounds = line.Region.Bounds;
        int[] characters = StringInfo.ParseCombiningCharacters(line.Text);
        int first = Math.Clamp((int)Math.Round((left - lineBounds.X) / lineBounds.Width * characters.Length), 0, characters.Length - 1);
        int last = Math.Clamp((int)Math.Round((right - lineBounds.X) / lineBounds.Width * characters.Length), first + 1, characters.Length);
        return (characters[first], last == characters.Length ? line.Text.Length : characters[last]);
    }

    private static (int Start, int End) StrictSlice(OcrLine line, SentenceMap.WordSpan[] words, double left, double right)
    {
        int[] boundaries = [.. StringInfo.ParseCombiningCharacters(line.Text), line.Text.Length];
        return (Offset(left), Offset(right));

        int Offset(double position)
        {
            foreach (var word in words)
            {
                PageRect box = word.Region.Bounds;
                if (position <= box.X)
                    return word.Start;
                if (position < box.Right)
                    return boundaries.MinBy(index => Math.Abs(index -
                        (word.Start + (position - box.X) / box.Width * (word.End - word.Start))));
            }
            if (words.Length > 0)
                return line.Text.Length;
            PageRect bounds = line.Region.Bounds;
            int ordinal = Math.Clamp((int)Math.Round((position - bounds.X) / bounds.Width * (boundaries.Length - 1)),
                0, boundaries.Length - 1);
            return boundaries[ordinal];
        }
    }
    private static string TextBetweenWords(string text, SentenceMap.WordSpan first, SentenceMap.WordSpan last)
    {
        (int start, int end) = RangeBetweenWords(text, first, last);
        return text[start..end].Trim();
    }

    private static (int Start, int End) RangeBetweenWords(string text, SentenceMap.WordSpan first, SentenceMap.WordSpan last)
    {
        int start = first.Start;
        int end = last.End;
        while (start > 0 && "(（[【{‘“「『\"".Contains(text[start - 1]))
            start--;
        while (end < text.Length && (char.IsPunctuation(text[end]) || char.IsSymbol(text[end])))
            end++;
        return (start, end);
    }

    private static string Normalize(string text) => new(text.Normalize(NormalizationForm.FormKC)
        .Where(character => !char.IsWhiteSpace(character)).ToArray());
}
