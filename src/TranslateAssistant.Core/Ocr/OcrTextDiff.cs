using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

internal static class OcrTextDiff
{
    internal readonly record struct LocatedLine(int Page, int Start, OcrLine Line);

    internal sealed record Result(OcrTextDifference[] Paddle, OcrTextDifference[] Surya, Dictionary<int, OcrHighlight[]> Regions);

    internal static Result Compare(List<LocatedLine> paddle, List<LocatedLine> surya)
    {
        var first = paddle.ToLookup(line => line.Page);
        var second = surya.ToLookup(line => line.Page);
        var paddleDifferences = new List<OcrTextDifference>();
        var suryaDifferences = new List<OcrTextDifference>();
        var regions = new Dictionary<int, OcrHighlight[]>();
        foreach (int page in first.Select(group => group.Key).Union(second.Select(group => group.Key)))
        {
            var left = new TokenRun([.. first[page].SelectMany(line => Tokenize(line, surya: false))]);
            var right = new TokenRun([.. second[page].SelectMany(line => Tokenize(line, surya: true))]);
            var preferred = new List<OcrHighlight>();
            var alternate = new List<OcrHighlight>();
            foreach (var (paddleToken, suryaToken) in Align(left, right))
            {
                if (paddleToken is { } a)
                {
                    paddleDifferences.Add(a.Offset);
                    if (a.HasWordBox || suryaToken is not { HasWordBox: true })
                        preferred.Add(new(a.Region, a.SingleGlyph));
                }
                if (suryaToken is { } b)
                {
                    suryaDifferences.Add(b.Offset);
                    if (paddleToken is null || paddleToken.Value.Region.Bounds.Area == 0 ||
                        (!paddleToken.Value.HasWordBox && b.HasWordBox))
                        alternate.Add(new(b.Region, b.SingleGlyph));
                }
            }

            var pageRegions = new List<OcrHighlight>();
            foreach (OcrHighlight hint in preferred.Concat(alternate))
            {
                PageRect bounds = hint.Region.Bounds;
                if (bounds.Area > 0 && !pageRegions.Any(region => ContainsMost(region.Region.Bounds, bounds)))
                    pageRegions.Add(hint);
            }
            if (pageRegions.Count != 0)
                regions[page] = [.. pageRegions];
        }

        return new Result([.. paddleDifferences.OrderBy(diff => diff.Start)], [.. suryaDifferences.OrderBy(diff => diff.Start)], regions);

        static bool ContainsMost(PageRect existing, PageRect candidate) => existing.Intersect(candidate).Area >= candidate.Area * .85;
    }

    private static IEnumerable<(Token? Paddle, Token? Surya)> Align(TokenRun left, TokenRun right)
    {
        int n = left.Tokens.Length;
        int m = right.Tokens.Length;
        var choices = new Alignment[n + 1, m + 1];
        for (int i = n; i >= 0; i--)
        for (int j = m; j >= 0; j--)
        {
            if (i == n && j == m)
                continue;

            var best = new Alignment((int.MaxValue, 0, 0), 0, 0, false);
            if (i < n && j < m)
            {
                (int first, int second) = CommonRun(left, right, i, j);
                if (first > 0)
                    Consider(first, second, matched: true);
                Consider(1, 1, matched: false);
            }
            if (i < n)
                Consider(1, 0, matched: false);
            if (j < m)
                Consider(0, 1, matched: false);
            choices[i, j] = best;

            void Consider(int a, int b, bool matched)
            {
                var score = choices[i + a, j + b].Score;
                if (matched)
                {
                    score.Matches--;
                    score.Distance += Distance(left.Tokens[i].Region.Bounds, right.Tokens[j].Region.Bounds);
                }
                else
                    score.Changes++;
                if (score.CompareTo(best.Score) < 0)
                    best = new Alignment(score, a, b, matched);
            }
        }

        for (int i = 0, j = 0; i < n || j < m;)
        {
            Alignment next = choices[i, j];
            if (!next.Matched)
                yield return (next.Paddle == 0 ? null : left.Tokens[i], next.Surya == 0 ? null : right.Tokens[j]);
            i += next.Paddle;
            j += next.Surya;
        }

        static double Distance(PageRect a, PageRect b) => Math.Abs((a.X + a.Right) - (b.X + b.Right)) +
            Math.Abs((a.Y + a.Bottom) - (b.Y + b.Bottom));
    }

    private static (int Paddle, int Surya) CommonRun(TokenRun left, TokenRun right, int i, int j)
    {
        int startA = left.Boundaries[i], startB = right.Boundaries[j];
        int endA = i + 1, endB = j + 1;
        int compared = 0;
        while (true)
        {
            int a = left.Boundaries[endA] - startA, b = right.Boundaries[endB] - startB;
            int common = Math.Min(a, b);
            if (!left.Normalized.AsSpan(startA + compared, common - compared)
                .SequenceEqual(right.Normalized.AsSpan(startB + compared, common - compared)))
                return default;
            if (a == b)
                return (endA - i, endB - j);
            if (a < b && endA < left.Tokens.Length)
                endA++;
            else if (b < a && endB < right.Tokens.Length)
                endB++;
            else
                return default;
            compared = common;
        }
    }

    private static IEnumerable<Token> Tokenize(LocatedLine located, bool surya)
    {
        OcrLine line = located.Line;
        int[] graphemes = [.. StringInfo.ParseCombiningCharacters(line.Text), line.Text.Length];
        var words = SentenceMap.RegionsForWords(line.Text, line.Words);
        int word = 0;
        bool math = false;
        for (int i = 0; i < graphemes.Length - 1;)
        {
            int first = i++;
            int start = graphemes[first];
            Rune value = Rune.GetRuneAt(line.Text, start);
            if (Rune.IsWhiteSpace(value))
                continue;
            if (surya && value.Value == '<')
            {
                int tagLength = ConsumeSuryaMathTag(line.Text.AsSpan(start), ref math);
                if (tagLength != 0)
                {
                    while (graphemes[i] < start + tagLength)
                        i++;
                    continue;
                }
            }
            if (PartOfWord(value) || (math && value.Value == '\\'))
            {
                while (i < graphemes.Length - 1 && PartOfWord(Rune.GetRuneAt(line.Text, graphemes[i])))
                    i++;
            }

            int end = graphemes[i];
            string normalized = new(line.Text[start..end].Normalize(NormalizationForm.FormKC)
                .Where(character => !char.IsWhiteSpace(character)).ToArray());
            if (normalized.Length == 0)
                continue;

            while (word < words.Length && words[word].End <= start)
                word++;
            PageQuad region = SliceQuad(line.Region, (double)first / (graphemes.Length - 1), (double)i / (graphemes.Length - 1));
            bool hasWordBox = false;
            if (word < words.Length && words[word].Start <= start)
            {
                int last = word;
                while (words[last].End < end && last + 1 < words.Length && words[last + 1].Start < end)
                    last++;
                if (words[last].End >= end &&
                    WordSlice(words[word], start, Math.Min(end, words[word].End)) is { } leading &&
                    WordSlice(words[last], Math.Max(start, words[last].Start), end) is { } trailing)
                {
                    region = new PageQuad(leading.A, trailing.B, trailing.C, leading.D);
                    hasWordBox = true;
                }
            }
            bool singleGlyph = (i == first + 1 && value.IsAscii) || (math && value.Value == '\\') ||
                (i == first + 1 && value.Value is >= 0x0370 and <= 0x052F or >= 0x2000 and <= 0x22FF);
            yield return new Token(new OcrTextDifference(located.Start + start, end - start), normalized, region, hasWordBox, singleGlyph);
        }

        PageQuad? WordSlice(SentenceMap.WordSpan wordSpan, int start, int end)
        {
            int a = Array.BinarySearch(graphemes, wordSpan.Start), b = Array.BinarySearch(graphemes, wordSpan.End);
            int first = Array.BinarySearch(graphemes, start), last = Array.BinarySearch(graphemes, end);
            return a >= 0 && b > a && first >= a && last > first
                ? SliceQuad(wordSpan.Region, (double)(first - a) / (b - a), (double)(last - a) / (b - a)) : null;
        }

        static bool PartOfWord(Rune value) => Rune.IsLetterOrDigit(value) && value.Value is not
            (>= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF);
    }

    // Surya emits these formatting delimiters without corresponding glyphs on the PDF.
    internal static int ConsumeSuryaMathTag(ReadOnlySpan<char> text, ref bool insideMath)
    {
        string tag = insideMath ? "</math>" : "<math>";
        if (!text.StartsWith(tag, StringComparison.Ordinal))
            return 0;
        insideMath = !insideMath;
        return tag.Length;
    }

    internal static PageQuad SliceQuad(PageQuad quad, double from, double to)
    {
        if (from == 0 && to == 1)
            return quad;
        return new(At(quad.A, quad.B, from), At(quad.A, quad.B, to), At(quad.D, quad.C, to), At(quad.D, quad.C, from));

        static PagePoint At(PagePoint a, PagePoint b, double fraction) =>
            new(a.X + (b.X - a.X) * fraction, a.Y + (b.Y - a.Y) * fraction);
    }

    private readonly record struct Token(OcrTextDifference Offset, string Normalized, PageQuad Region, bool HasWordBox, bool SingleGlyph);
    private readonly record struct Alignment((int Changes, int Matches, double Distance) Score, int Paddle, int Surya, bool Matched);

    private sealed class TokenRun
    {
        public TokenRun(Token[] tokens)
        {
            Tokens = tokens;
            var text = new StringBuilder();
            Boundaries = new int[tokens.Length + 1];
            for (int i = 0; i < tokens.Length; i++)
            {
                text.Append(tokens[i].Normalized);
                Boundaries[i + 1] = text.Length;
            }
            Normalized = text.ToString();
        }

        public Token[] Tokens { get; }
        public string Normalized { get; }
        public int[] Boundaries { get; }
    }
}
