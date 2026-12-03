using System.Text;

namespace TranslateAssistant.Core.Ocr;

public sealed record OcrSentence(string Text, IReadOnlyList<PageQuad> Regions, bool IsManual);

public sealed class SentenceMap
{
    private readonly OcrSentence[] sentences;

    private SentenceMap(OcrSentence[] sentences) => this.sentences = sentences;

    public static SentenceMap Create(IEnumerable<OcrLine> lines)
    {
        var sentences = new List<OcrSentence>();
        foreach (var source in lines.Where(line => !string.IsNullOrWhiteSpace(line.Text)).GroupBy(line => line.IsManual))
        {
            var blocks = new List<List<OcrLine>>();
            foreach (OcrLine line in OcrLineLayout.JoinRowFragments(source).OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X))
            {
                List<OcrLine>? block = blocks.Where(block => CanFollow(block[^1], line))
                    .MinBy(block => Math.Abs(block[^1].Region.Bounds.X - line.Region.Bounds.X));
                if (block is null)
                    blocks.Add([line]);
                else
                    block.Add(line);
            }
            foreach (List<OcrLine> block in blocks)
                AddSentences(block, sentences, source.Key);
        }
        return new SentenceMap([.. sentences.OrderByDescending(sentence => sentence.IsManual)]);
    }

    public OcrSentence? Find(PagePoint point) => sentences.FirstOrDefault(sentence =>
        sentence.Regions.Any(region => region.Contains(point)));

    private static bool CanFollow(OcrLine previous, OcrLine next)
    {
        PageRect a = previous.Region.Bounds;
        PageRect b = next.Region.Bounds;
        double height = Math.Max(a.Height, b.Height);
        double verticalGap = b.Y - a.Bottom;
        double sharedWidth = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        return b.Y - a.Y >= height * .55 && verticalGap <= height * 1.1 &&
            sharedWidth >= Math.Min(a.Width, b.Width) * .60 && Math.Abs(a.X - b.X) <= .065;
    }

    private static void AddSentences(List<OcrLine> block, List<OcrSentence> output, bool manual)
    {
        var combined = new StringBuilder();
        var spans = new List<LineSpan>();
        foreach (OcrLine line in block)
        {
            string text = line.Text.Trim();
            OcrLineLayout.AppendText(combined, text);
            int start = combined.Length - text.Length;
            spans.Add(new LineSpan(line, text, start, RegionsForWords(text, line.Words)));
        }

        var fallback = new HashSet<int>();
        string paragraph = combined.ToString();
        foreach ((int start, int end, bool complete) in Segments(paragraph))
        {
            var regions = new List<PageQuad>();
            var parts = spans.Where(span => span.Start < end && span.Start + span.Text.Length > start).ToArray();
            if (!complete && parts.Skip(1).Any(span => !char.IsLower(span.Text[0])))
            {
                foreach (LineSpan span in parts)
                    fallback.Add(span.Start);
                continue;
            }
            foreach (LineSpan span in parts)
            {
                int left = Math.Max(0, start - span.Start);
                int right = Math.Min(span.Text.Length, end - span.Start);
                if (left >= right)
                    continue;
                if (left == 0 && right == span.Text.Length)
                {
                    regions.Add(span.Line.Region);
                    continue;
                }

                WordSpan[] words = span.Words.Where(word => word.Start >= left && word.End <= right).ToArray();
                if (words.Length == 0 || !CoversLetters(span.Text, left, right, words))
                    fallback.Add(span.Start);
                else
                    regions.AddRange(words.Select(word => word.Region));
            }
            if (regions.Count != 0)
                output.Add(new OcrSentence(paragraph[start..end], regions, manual));
        }

        foreach (LineSpan span in spans.Where(span => fallback.Contains(span.Start)))
            output.Add(new OcrSentence(span.Text, [span.Line.Region], manual));
    }

    private static bool CoversLetters(string text, int start, int end, WordSpan[] words)
    {
        for (int position = start; position < end; position++)
        {
            if (char.IsLetterOrDigit(text[position]) && !words.Any(word => word.Start <= position && position < word.End))
                return false;
        }
        return true;
    }

    private static WordSpan[] RegionsForWords(string text, OcrWord[] words)
    {
        var spans = new List<WordSpan>();
        int cursor = 0;
        foreach (OcrWord word in words)
        {
            string token = word.Text.Trim();
            int position = text.IndexOf(token, cursor, StringComparison.OrdinalIgnoreCase);
            if (token.Length == 0 || position < 0)
                continue;
            cursor = position + token.Length;
            spans.Add(new WordSpan(position, cursor, word.Region));
        }
        return [.. spans];
    }

    private static IEnumerable<(int Start, int End, bool Complete)> Segments(string text)
    {
        int start = 0;
        for (int position = 0; position < text.Length; position++)
        {
            char value = text[position];
            if (!"。！？?!．.".Contains(value))
                continue;
            int end = position + 1;
            if (value == '.' && end < text.Length && !char.IsWhiteSpace(text[end]) &&
                !".?!\"')]}”’」』".Contains(text[end]))
                continue;
            while (end < text.Length && "。！？?!．.\"')]}”’」』".Contains(text[end]))
                end++;
            if (start < end)
                yield return (start, end, true);
            while (end < text.Length && char.IsWhiteSpace(text[end]))
                end++;
            start = end;
            position = end - 1;
        }
        if (start < text.Length)
            yield return (start, text.Length, false);
    }

    private sealed record LineSpan(OcrLine Line, string Text, int Start, WordSpan[] Words);
    private readonly record struct WordSpan(int Start, int End, PageQuad Region);
}
