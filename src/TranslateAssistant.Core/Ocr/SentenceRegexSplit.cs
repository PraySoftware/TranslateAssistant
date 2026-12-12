using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace TranslateAssistant.Core.Ocr;

public sealed class SentenceRegexSplit
{
    private static readonly TimeSpan MatchBudget = TimeSpan.FromMilliseconds(250);

    private SentenceRegexSplit(string text, (int Start, int End)[] ranges)
    {
        Text = text;
        Ranges = ranges;
        Parts = Array.AsReadOnly(ranges.Select(range => text[range.Start..range.End]).ToArray());
    }

    internal string Text { get; }
    internal (int Start, int End)[] Ranges { get; }
    public IReadOnlyList<string> Parts { get; }

    public static SentenceRegexSplit Create(string text, string pattern, bool keepSeparator = true)
    {
        if (pattern.Length == 0)
            throw new ArgumentException("请输入正则表达式。");

        Regex regex;
        try { regex = new Regex(pattern, RegexOptions.CultureInvariant, MatchBudget); }
        catch (RegexParseException error) { throw new ArgumentException("正则表达式有语法错误。", error); }

        int[] boundaries = [.. StringInfo.ParseCombiningCharacters(text), text.Length];
        var parts = new List<(int Start, int End)>();
        int start = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            foreach (ValueMatch match in regex.EnumerateMatches(text))
            {
                if (clock.Elapsed >= MatchBudget)
                    throw new InvalidOperationException("正则匹配超时，请简化表达式。");
                int next = match.Index + match.Length;
                AddPart(start, keepSeparator ? next : match.Index);
                start = next;
            }
        }
        catch (RegexMatchTimeoutException error)
        {
            throw new InvalidOperationException("正则匹配超时，请简化表达式。", error);
        }
        if (clock.Elapsed >= MatchBudget)
            throw new InvalidOperationException("正则匹配超时，请简化表达式。");

        AddPart(start, text.Length);
        if (parts.Count < 2)
            throw new InvalidOperationException("此表达式未能分出两段以上文字。");
        return new(text, [.. parts]);

        void AddPart(int left, int right)
        {
            ReadOnlySpan<char> part = text.AsSpan(left, right - left);
            int from = right - part.TrimStart().Length;
            int to = left + part.TrimEnd().Length;
            if (from >= to)
                return;
            if (Array.BinarySearch(boundaries, from) < 0 || Array.BinarySearch(boundaries, to) < 0)
                throw new ArgumentException("正则分割位置落在一个字符内部，请调整表达式。");
            parts.Add((from, to));
        }
    }
}
