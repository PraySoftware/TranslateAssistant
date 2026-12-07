using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Analysis;

public sealed record AnalysisTokenizationResult(AnalysisToken[] Tokens, bool UsedFallback, string? Note);

public static class AnalysisSegmenter
{
    public static AnalysisTokenizationResult Tokenize(AnalysisLanguage language, string source,
        IReadOnlyList<AnalysisSegmentProposal> proposals)
    {
        if (TryExact(source, proposals, out AnalysisToken[] exact))
            return new(exact, false, null);
        return new(Fallback(language, source), true, "分词结果与原文不完全一致，已按字符／词语回退分块。");
    }

    public static AnalysisToken[] Fallback(AnalysisLanguage language, string source)
    {
        int[] starts = StringInfo.ParseCombiningCharacters(source);
        var tokens = new List<AnalysisToken>();
        int index = 0;
        while (index < starts.Length)
        {
            int start = starts[index];
            int end = index + 1 < starts.Length ? starts[index + 1] : source.Length;
            string cluster = source[start..end];
            if (string.IsNullOrWhiteSpace(cluster))
            {
                index++;
                continue;
            }

            Rune rune = FirstRune(cluster);
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            if (language == AnalysisLanguage.Korean && IsHangul(rune))
            {
                int last = index;
                while (last + 1 < starts.Length)
                {
                    int nextStart = starts[last + 1];
                    int nextEnd = last + 2 < starts.Length ? starts[last + 2] : source.Length;
                    string next = source[nextStart..nextEnd];
                    if (string.IsNullOrWhiteSpace(next) || !IsHangul(FirstRune(next)))
                        break;
                    last++;
                }
                end = last + 1 < starts.Length ? starts[last + 1] : source.Length;
                cluster = source[start..end];
                tokens.Add(CreateToken(tokens.Count, cluster, start, end, "X"));
                index = last + 1;
                continue;
            }

            if (IsWordRune(rune))
            {
                int last = index;
                while (last + 1 < starts.Length)
                {
                    int nextStart = starts[last + 1];
                    int nextEnd = last + 2 < starts.Length ? starts[last + 2] : source.Length;
                    string next = source[nextStart..nextEnd];
                    if (string.IsNullOrWhiteSpace(next) || !IsWordRune(FirstRune(next)))
                        break;
                    last++;
                }
                end = last + 1 < starts.Length ? starts[last + 1] : source.Length;
                cluster = source[start..end];
                tokens.Add(CreateToken(tokens.Count, cluster, start, end, "X"));
                index = last + 1;
                continue;
            }

            string upos = category is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                or UnicodeCategory.OtherPunctuation
                ? "PUNCT"
                : category is UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
                    or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol
                    ? "SYM" : "X";
            tokens.Add(CreateToken(tokens.Count, cluster, start, end, upos));
            index++;
        }
        return [.. tokens];
    }

    private static bool TryExact(string source, IReadOnlyList<AnalysisSegmentProposal> proposals,
        out AnalysisToken[] tokens)
    {
        tokens = [];
        if (proposals.Count == 0)
            return false;

        var built = new List<AnalysisToken>(proposals.Count);
        int cursor = 0;
        foreach (AnalysisSegmentProposal proposal in proposals)
        {
            string surface = (proposal.Surface ?? "").Trim();
            if (surface.Length == 0)
                continue;
            int index = source.IndexOf(surface, cursor, StringComparison.Ordinal);
            if (index < 0 || !TryAddGap(source, cursor, index, built))
                return false;

            string lemma = string.IsNullOrWhiteSpace(proposal.Lemma) ? surface : proposal.Lemma.Trim();
            Dictionary<string, string> features = proposal.Features is { Count: > 0 }
                ? proposal.Features.Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)
                : [];
            built.Add(new AnalysisToken($"t{built.Count}", source[index..(index + surface.Length)],
                new AnalysisSpan(index, index + surface.Length), lemma, AnalysisUpos.Normalize(proposal.Upos),
                string.IsNullOrWhiteSpace(proposal.Xpos) ? null : proposal.Xpos.Trim(), features));
            cursor = index + surface.Length;
        }

        if (built.Count == 0 || !TryAddGap(source, cursor, source.Length, built))
            return false;
        tokens = [.. built];
        return true;
    }

    private static bool TryAddGap(string source, int start, int end, List<AnalysisToken> tokens)
    {
        if (start >= end)
            return true;
        int[] boundaries = StringInfo.ParseCombiningCharacters(source[start..end]);
        for (int index = 0; index < boundaries.Length; index++)
        {
            int from = start + boundaries[index];
            int to = start + (index + 1 < boundaries.Length ? boundaries[index + 1] : end - start);
            string cluster = source[from..to];
            if (string.IsNullOrWhiteSpace(cluster))
                continue;
            Rune rune = FirstRune(cluster);
            UnicodeCategory category = Rune.GetUnicodeCategory(rune);
            string upos = category is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation
                or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation
                or UnicodeCategory.OtherPunctuation
                ? "PUNCT"
                : category is UnicodeCategory.MathSymbol or UnicodeCategory.CurrencySymbol
                    or UnicodeCategory.ModifierSymbol or UnicodeCategory.OtherSymbol ? "SYM" : "";
            if (upos.Length == 0)
                return false;
            tokens.Add(CreateToken(tokens.Count, cluster, from, to, upos));
        }
        return true;
    }

    private static AnalysisToken CreateToken(int id, string surface, int start, int end, string upos) =>
        new($"t{id}", surface, new AnalysisSpan(start, end), surface, upos, null, []);

    private static Rune FirstRune(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
            return rune;
        return Rune.ReplacementChar;
    }

    private static bool IsWordRune(Rune rune)
    {
        if (!Rune.IsLetterOrDigit(rune))
            return false;
        return !IsCjk(rune) && !IsKana(rune) && !IsHangul(rune);
    }

    private static bool IsCjk(Rune rune) => rune.Value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF
        or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF;

    private static bool IsKana(Rune rune) => rune.Value is >= 0x3041 and <= 0x309F or >= 0x30A1 and <= 0x30FF
        or >= 0x31F0 and <= 0x31FF or >= 0x1B000 and <= 0x1B16F;

    private static bool IsHangul(Rune rune) => rune.Value is >= 0x1100 and <= 0x11FF or >= 0x3131 and <= 0x318E
        or >= 0xAC00 and <= 0xD7AF;
}
