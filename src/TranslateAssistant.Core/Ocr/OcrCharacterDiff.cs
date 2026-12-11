using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

internal static class OcrCharacterDiff
{
    internal static (IReadOnlyList<OcrTextDifference> Paddle, IReadOnlyList<OcrTextDifference> Surya) Compare(string paddle, string surya)
    {
        var graphemeIds = new Dictionary<string, int>(StringComparer.Ordinal);
        Grapheme[] left = GetGraphemes(paddle, graphemeIds, surya: false);
        Grapheme[] right = GetGraphemes(surya, graphemeIds, surya: true);
        var first = new List<OcrTextDifference>();
        var second = new List<OcrTextDifference>();
        if (HasSameNonSpacingText(left, right))
            CompareSpacing(left, right, first, second);
        else if (left.Length >= right.Length)
            Align(left, right, first, second);
        else
            Align(right, left, second, first);
        return (first, second);
    }

    internal static int[] MapTextOffsets(string source, string edited)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        Grapheme[] raw = GetGraphemes(source, ids, surya: false);
        Grapheme[] corrected = GetGraphemes(edited, ids, surya: false);
        var sourceDifferences = new List<OcrTextDifference>();
        var editedDifferences = new List<OcrTextDifference>();
        Align(raw, corrected, sourceDifferences, editedDifferences);

        // Keep matched glyphs aligned and distribute the intervening edits between them.
        var anchors = new List<(double Source, double Edited)> { (0, 0) };
        anchors.AddRange(Unchanged(raw, sourceDifferences).Zip(Unchanged(corrected, editedDifferences),
            (before, after) => ((before.Start + before.End) / 2.0, (after.Start + after.End) / 2.0)));
        anchors.Add((source.Length, edited.Length));

        int[] offsets = new int[source.Length + 1];
        int[] editedBoundaries = [.. corrected.Select(glyph => glyph.Start), edited.Length];
        int next = 1;
        for (int index = 1; index < source.Length; index++)
        {
            while (anchors[next].Source < index)
                next++;
            var before = anchors[next - 1];
            var after = anchors[next];
            double fraction = (index - before.Source) / (after.Source - before.Source);
            double position = before.Edited + (after.Edited - before.Edited) * fraction;
            int boundary = Array.BinarySearch(editedBoundaries, (int)Math.Ceiling(position));
            if (boundary < 0)
                boundary = Math.Min(~boundary, editedBoundaries.Length - 1);
            offsets[index] = boundary > 0 && position - editedBoundaries[boundary - 1] < editedBoundaries[boundary] - position
                ? editedBoundaries[boundary - 1] : editedBoundaries[boundary];
        }
        offsets[^1] = edited.Length;
        return offsets;

        static IEnumerable<Grapheme> Unchanged(Grapheme[] glyphs, List<OcrTextDifference> changes)
        {
            int change = 0;
            foreach (Grapheme glyph in glyphs)
            {
                while (change < changes.Count && changes[change].Start + changes[change].Length <= glyph.Start)
                    change++;
                if (change == changes.Count || glyph.Start < changes[change].Start)
                    yield return glyph;
            }
        }
    }

    private static Grapheme[] GetGraphemes(string text, Dictionary<string, int> ids, bool surya)
    {
        int[] boundaries = [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        var result = new List<Grapheme>(boundaries.Length - 1);
        bool math = false;
        for (int i = 0; i < boundaries.Length - 1; i++)
        {
            int start = boundaries[i];
            if (surya && text[start] == '<')
            {
                int tagLength = OcrTextDiff.ConsumeSuryaMathTag(text.AsSpan(start), ref math);
                if (tagLength != 0)
                {
                    while (boundaries[i + 1] < start + tagLength)
                        i++;
                    continue;
                }
            }

            int end = boundaries[i + 1];
            ReadOnlySpan<char> value = text.AsSpan(start, end - start);
            string normalized = value.ToString().Normalize(NormalizationForm.FormC);
            if (!ids.TryGetValue(normalized, out int id))
                ids.Add(normalized, id = ids.Count);
            result.Add(new Grapheme(id, start, end, value.IsWhiteSpace()));
        }
        return [.. result];
    }

    private static bool HasSameNonSpacingText(ReadOnlySpan<Grapheme> left, ReadOnlySpan<Grapheme> right)
    {
        while (true)
        {
            left = left[CountSpacing(left)..];
            right = right[CountSpacing(right)..];
            if (left.IsEmpty || right.IsEmpty)
                return left.IsEmpty && right.IsEmpty;
            if (left[0].Id != right[0].Id)
                return false;
            left = left[1..];
            right = right[1..];
        }
    }

    // Match equal letters first when only spacing changes, even across a long reading.
    private static void CompareSpacing(ReadOnlySpan<Grapheme> left, ReadOnlySpan<Grapheme> right,
        List<OcrTextDifference> first, List<OcrTextDifference> second)
    {
        while (true)
        {
            int a = CountSpacing(left), b = CountSpacing(right);
            if (a != 0 || b != 0)
                Align(left[..a], right[..b], first, second);
            if (a == left.Length)
                return;
            left = left[(a + 1)..];
            right = right[(b + 1)..];
        }
    }

    private static int CountSpacing(ReadOnlySpan<Grapheme> graphemes)
    {
        int count = 0;
        while (count < graphemes.Length && graphemes[count].IsSpacing)
            count++;
        return count;
    }

    private static void Align(ReadOnlySpan<Grapheme> left, ReadOnlySpan<Grapheme> right,
        List<OcrTextDifference> first, List<OcrTextDifference> second)
    {
        int prefix = 0;
        while (prefix < Math.Min(left.Length, right.Length) && left[prefix].Id == right[prefix].Id)
            prefix++;
        left = left[prefix..];
        right = right[prefix..];

        int suffix = 0;
        while (suffix < Math.Min(left.Length, right.Length) && left[^(suffix + 1)].Id == right[^(suffix + 1)].Id)
            suffix++;
        left = left[..^suffix];
        right = right[..^suffix];

        if (left.IsEmpty || right.IsEmpty)
        {
            AddRanges(left, first);
            AddRanges(right, second);
            return;
        }
        if (left.Length == 1)
        {
            int match = 0;
            while (match < right.Length && left[0].Id != right[match].Id)
                match++;
            AddRanges(right[..match], second);
            if (match == right.Length)
                AddRanges(left, first);
            else
                AddRanges(right[(match + 1)..], second);
            return;
        }

        // Split an optimal alignment using two score rows, without storing a quadratic table.
        int middle = left.Length / 2;
        int split = FindSplit(left[..middle], left[middle..], right);
        Align(left[..middle], right[..split], first, second);
        Align(left[middle..], right[split..], first, second);
    }

    private static int FindSplit(ReadOnlySpan<Grapheme> before, ReadOnlySpan<Grapheme> after, ReadOnlySpan<Grapheme> right)
    {
        int[] prefix = MatchScores(before, right, reverse: false);
        int[] suffix = MatchScores(after, right, reverse: true);
        int best = 0;
        int target = (int)((long)right.Length * before.Length / (before.Length + after.Length));
        for (int i = 1; i <= right.Length; i++)
        {
            int score = prefix[i] + suffix[right.Length - i];
            int bestScore = prefix[best] + suffix[right.Length - best];
            if (score > bestScore || (score == bestScore && Math.Abs(i - target) < Math.Abs(best - target)))
                best = i;
        }
        return best;
    }

    private static int[] MatchScores(ReadOnlySpan<Grapheme> left, ReadOnlySpan<Grapheme> right, bool reverse)
    {
        var scores = new int[right.Length + 1];
        for (int i = 0; i < left.Length; i++)
        {
            int id = left[reverse ? left.Length - 1 - i : i].Id;
            int previous = 0;
            for (int j = 1; j < scores.Length; j++)
            {
                int saved = scores[j];
                scores[j] = id == right[reverse ? right.Length - j : j - 1].Id
                    ? previous + 1 : Math.Max(scores[j - 1], saved);
                previous = saved;
            }
        }
        return scores;
    }

    private static void AddRanges(ReadOnlySpan<Grapheme> graphemes, List<OcrTextDifference> differences)
    {
        foreach (Grapheme grapheme in graphemes)
        {
            if (differences.Count != 0 && differences[^1] is { } previous && previous.Start + previous.Length == grapheme.Start)
                differences[^1] = new OcrTextDifference(previous.Start, grapheme.End - previous.Start);
            else
                differences.Add(new OcrTextDifference(grapheme.Start, grapheme.End - grapheme.Start));
        }
    }

    private readonly record struct Grapheme(int Id, int Start, int End, bool IsSpacing);
}
