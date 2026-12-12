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
            foreach (List<OcrLine> block in OcrLineLayout.GroupBlocks(OcrLineLayout.JoinRowFragments(source)))
                AddSentences(block, sentences, source.Key);
        return new SentenceMap([.. sentences.OrderByDescending(sentence => sentence.IsManual)]);
    }

    public OcrSentence? Find(PagePoint point) => sentences.FirstOrDefault(sentence =>
        sentence.Regions.Any(region => region.Contains(point)));

    private static void AddSentences(List<OcrLine> block, List<OcrSentence> output, bool manual)
    {
        (string paragraph, LineSpan[] spans) = BuildParagraph(block);
        var fallback = new HashSet<int>();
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

    internal static (string Text, LineSpan[] Lines) BuildParagraph(IEnumerable<OcrLine> block)
    {
        var combined = new StringBuilder();
        var spans = new List<LineSpan>();
        foreach (OcrLine line in block)
        {
            string text = line.Text.Trim();
            OcrLineLayout.AppendText(combined, text);
            spans.Add(new LineSpan(line, text, combined.Length - text.Length, RegionsForWords(text, line.Words)));
        }
        return (combined.ToString(), [.. spans]);
    }

    internal static bool CoversLetters(string text, int start, int end, WordSpan[] words)
    {
        for (int position = start; position < end; position++)
        {
            if (char.IsLetterOrDigit(text[position]) && !words.Any(word => word.Start <= position && position < word.End))
                return false;
        }
        return true;
    }

    internal static WordSpan[] RegionsForWords(string text, OcrWord[] words)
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

    internal static IEnumerable<(int Start, int End, bool Complete)> Segments(string text, bool periodsOnly = false)
    {
        const string closing = "\"')]}”’」』";
        const string otherClosing = "）】〉》〗〕";
        string trailing = "。！？?!．." + closing + (periodsOnly ? otherClosing : "");
        int start = 0;
        for (int position = 0; position < text.Length; position++)
        {
            char value = text[position];
            if (!(periodsOnly ? "。．." : "。！？?!．.").Contains(value))
                continue;
            int end = position + 1;
            if (periodsOnly && (value is '.' or '．') && end < text.Length && (text[end] is '.' or '．'))
            {
                while (end < text.Length && (text[end] is '.' or '．'))
                    end++;
                position = end - 1;
                continue;
            }

            bool dotted = value == '.' || periodsOnly && value == '．';
            if (dotted && end < text.Length && !char.IsWhiteSpace(text[end]) && !OcrLineLayout.IsCjk(text[end]) &&
                !(".?!" + closing).Contains(text[end]) &&
                !(periodsOnly && (otherClosing.Contains(text[end]) || text[end] is >= '\uac00' and <= '\ud7a3')))
                continue;
            if (dotted && IsAbbreviation(text, start, position))
                continue;
            while (end < text.Length && trailing.Contains(text[end]))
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

    private static bool IsAbbreviation(string text, int sentenceStart, int period)
    {
        int next = period + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
            next++;
        if (next == text.Length || !char.IsLetterOrDigit(text[next]))
            return false;

        int wordStart = period;
        while (wordStart > sentenceStart && (char.IsLetter(text[wordStart - 1]) || text[wordStart - 1] == '.'))
            wordStart--;
        return text[wordStart..period].ToLowerInvariant() is "mr" or "mrs" or "ms" or "dr" or "prof" or "e.g" or "i.e" or "fig";
    }

    internal sealed record LineSpan(OcrLine Line, string Text, int Start, WordSpan[] Words)
    {
        public int End => Start + Text.Length;
    }

    internal readonly record struct WordSpan(int Start, int End, PageQuad Region);
}
