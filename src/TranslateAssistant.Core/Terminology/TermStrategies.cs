using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

internal sealed record TermHit(AgentSentence Sentence, int Start, string Surface, string Lemma,
    string? Native, string Upos, TermKind Kind, double Weight, string Reason, bool Oov = false, bool Named = false, bool Quoted = false,
    string? Alias = null, double Reliability = 1, double? LocalWeight = null, string? Identity = null,
    string? SuggestedTranslation = null);

internal interface ITermStrategy
{
    IEnumerable<TermHit> Reconcile(List<TermHit> hits) => hits;

    List<TermHit> CompleteMatches(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlyCollection<TermConcept> existing, CancellationToken token) => hits;

    Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token);
}

internal sealed class EnglishTerms : ITermStrategy
{
    private static readonly HashSet<string> Connectors = new(StringComparer.Ordinal)
    {
        "of", "the", "de", "von", "van", "la", "le", "du", "al", "in", "and"
    };

    private static readonly HashSet<string> SentenceStartWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "The", "This", "That", "These", "Those", "There", "Their", "They", "Then",
        "When", "Where", "Which", "While", "What", "Who", "Why", "How", "However",
        "Although", "Because", "Before", "After", "Since", "Until", "Unless", "Though",
        "Still", "Even", "Just", "Only", "Never", "Always", "Maybe", "Perhaps",
        "Suddenly", "Finally", "Meanwhile", "Instead", "Actually", "Anyway", "Indeed",
        "Therefore", "Otherwise", "Also", "Here", "Now", "Yes", "Well", "Look", "Wait",
        "Listen", "Please", "Sorry", "Thanks", "Chapter", "Section", "Page", "Part",
        "Volume", "Book", "Prologue", "Epilogue"
    };

    private static readonly HashSet<string> ExcludedUpper = new(StringComparer.Ordinal)
    {
        "II", "III", "IV", "VI", "VII", "VIII", "IX", "XI", "XII",
        "OK", "OH", "AH", "NO", "SO", "IN", "ON", "TO", "OF", "IF", "IT", "IS",
        "AT", "BY", "AS", "OR", "AN", "UP", "US", "WE", "HE", "ME", "MY", "DO", "GO"
    };

    private readonly HashSet<string> lowercaseSeen = new(StringComparer.Ordinal);

    private readonly record struct EnToken(int Start, int End, string Text);

    private static bool IsAsciiLetter(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    private static bool IsAsciiUpper(char c) => c is >= 'A' and <= 'Z';
    private static bool IsAsciiLower(char c) => c is >= 'a' and <= 'z';
    private static bool IsAsciiDigit(char c) => c is >= '0' and <= '9';
    private static bool IsAsciiAlnum(char c) => IsAsciiLetter(c) || IsAsciiDigit(c);

    private static List<EnToken> Tokenize(string text)
    {
        var tokens = new List<EnToken>();
        int i = 0;
        while (i < text.Length)
        {
            if (!IsAsciiLetter(text[i]))
            {
                i++;
                continue;
            }
            int start = i;
            i++;
            while (i < text.Length)
            {
                char c = text[i];
                if (IsAsciiLetter(c))
                {
                    i++;
                    continue;
                }
                if ((c == '-' || c == '\'' || c == '’') && i + 1 < text.Length && IsAsciiLetter(text[i + 1]))
                {
                    i++;
                    continue;
                }
                break;
            }
            int end = i;
            if ((start > 0 && IsAsciiAlnum(text[start - 1])) || (end < text.Length && IsAsciiAlnum(text[end])))
                continue;
            tokens.Add(new EnToken(start, end, text[start..end]));
        }
        return tokens;
    }

    private static bool OnlyWhitespace(string text, int start, int end)
    {
        for (int i = start; i < end; i++)
            if (!char.IsWhiteSpace(text[i]))
                return false;
        return true;
    }

    private static bool HasWhitespace(string text)
    {
        foreach (char c in text)
            if (char.IsWhiteSpace(c))
                return true;
        return false;
    }

    private static bool IsAllUpperAsciiWord(string text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
            if (!IsAsciiUpper(c))
                return false;
        return true;
    }

    private static bool IsAbbreviation(string text) =>
        text.Length is >= 2 and <= 6 && IsAllUpperAsciiWord(text) && !ExcludedUpper.Contains(text);

    private static bool IsAllLowerWord(string text)
    {
        bool hasLower = false;
        foreach (char c in text)
        {
            if (IsAsciiUpper(c)) return false;
            if (IsAsciiLower(c)) hasLower = true;
        }
        return hasLower;
    }

    private static int AsciiLetterCount(string text)
    {
        int count = 0;
        foreach (char c in text)
            if (IsAsciiLetter(c))
                count++;
        return count;
    }

    private static bool CanStartName(string token)
    {
        if (token.Length == 0 || !IsAsciiUpper(token[0]))
            return false;
        if (IsAllUpperAsciiWord(token))
            return IsAbbreviation(token);
        bool hasLower = false;
        foreach (char c in token)
            if (IsAsciiLower(c)) { hasLower = true; break; }
        return hasLower && AsciiLetterCount(token) >= 2;
    }

    private static bool IsSentenceStart(string text, int start)
    {
        int i = start - 1;
        while (i >= 0)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c is '"' or '\'' or '“' or '‘' or '«' or '「' or '-' or '–' or '—')
            {
                i--;
                continue;
            }
            return c is '.' or '!' or '?' or '…';
        }
        return true;
    }

    private static bool IsQuoted(string text, int start, int end)
    {
        if (start <= 0 || end >= text.Length)
            return false;
        char before = text[start - 1];
        char after = text[end];
        return (before == '"' && after == '"') ||
               (before == '“' && after == '”') ||
               (before == '\'' && after == '\'') ||
               (before == '‘' && after == '’');
    }

    public Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token)
    {
        string text = sentence.Original;
        var tokens = Tokenize(text);
        foreach (var word in tokens)
            if (IsAllLowerWord(word.Text))
                lowercaseSeen.Add(word.Text);

        var hits = new List<TermHit>();
        int i = 0;
        while (i < tokens.Count)
        {
            var first = tokens[i];
            if (!CanStartName(first.Text))
            {
                i++;
                continue;
            }
            int last = i;
            int contentCount = 1;
            while (contentCount < 5)
            {
                int next = last + 1;
                if (next >= tokens.Count || !OnlyWhitespace(text, tokens[last].End, tokens[next].Start))
                    break;
                if (CanStartName(tokens[next].Text))
                {
                    last = next;
                    contentCount++;
                    continue;
                }
                if (!Connectors.Contains(tokens[next].Text))
                {
                    // Connectors are lowercase words such as "of"; allow a crossing only across them.
                    break;
                }
                int look = next;
                while (look < tokens.Count && Connectors.Contains(tokens[look].Text) &&
                       OnlyWhitespace(text, tokens[look - 1].End, tokens[look].Start))
                    look++;
                if (look > next && look < tokens.Count &&
                    OnlyWhitespace(text, tokens[look - 1].End, tokens[look].Start) &&
                    CanStartName(tokens[look].Text))
                {
                    last = look;
                    contentCount++;
                    continue;
                }
                break;
            }

            int start = first.Start;
            int end = tokens[last].End;
            string surface = text[start..end];
            bool singleWord = last == i;
            bool quoted = IsQuoted(text, start, end);
            bool abbreviation = singleWord && IsAbbreviation(surface);
            double weight = abbreviation ? .58 : quoted ? .74 : singleWord ? .68 : .82;
            string reason = abbreviation ? "英文 · 全大写缩写" :
                quoted ? "英文 · 引号内专名" :
                singleWord ? "英文 · 首字母大写专名" : "英文 · 多词专名";
            hits.Add(new TermHit(sentence, start, surface, surface, null, "X", TermKind.WorldConcept,
                weight, reason, Quoted: quoted));
            i = last + 1;
        }
        return Task.FromResult<IEnumerable<TermHit>>(hits);
    }

    public IEnumerable<TermHit> Reconcile(List<TermHit> hits)
    {
        foreach (var sentence in hits.Select(h => h.Sentence)
                     .DistinctBy(s => (s.Page, s.Id, s.Original)))
        {
            foreach (var token in Tokenize(sentence.Original))
                if (IsAllLowerWord(token.Text))
                    lowercaseSeen.Add(token.Text);
        }

        var midSentenceCapitalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in hits)
        {
            if (HasWhitespace(hit.Surface) || hit.Quoted || IsAllUpperAsciiWord(hit.Surface) ||
                hit.Surface.Length == 0 || !IsAsciiUpper(hit.Surface[0]))
                continue;
            if (!IsSentenceStart(hit.Sentence.Original, hit.Start))
                midSentenceCapitalized.Add(hit.Lemma);
        }

        var result = new List<TermHit>(hits.Count);
        foreach (var hit in hits)
        {
            bool multiword = HasWhitespace(hit.Surface);
            bool abbreviation = !multiword && IsAbbreviation(hit.Surface);
            bool quoted = hit.Quoted || (hit.Start >= 0 && hit.Start + hit.Surface.Length <= hit.Sentence.Original.Length &&
                IsQuoted(hit.Sentence.Original, hit.Start, hit.Start + hit.Surface.Length));
            double weight;
            string reason;
            if (abbreviation)
            {
                weight = .58;
                reason = "英文 · 全大写缩写";
            }
            else if (quoted)
            {
                weight = .74;
                reason = "英文 · 引号内专名";
            }
            else if (multiword)
            {
                weight = .82;
                reason = "英文 · 多词专名";
            }
            else
            {
                bool downgraded = false;
                if (!midSentenceCapitalized.Contains(hit.Lemma))
                {
                    bool functionWord = SentenceStartWords.Contains(hit.Lemma);
                    bool seenLowercase = lowercaseSeen.Contains(hit.Lemma.ToLowerInvariant());
                    if (functionWord || seenLowercase)
                    {
                        weight = .18;
                        reason = hit.Reason + "、句首普通词降权";
                        downgraded = true;
                    }
                    else
                    {
                        weight = .68;
                        reason = IsSentenceStart(hit.Sentence.Original, hit.Start) ? "英文 · 句首专名" : "英文 · 首字母大写专名";
                    }
                }
                else
                {
                    weight = .68;
                    reason = "英文 · 专名";
                }
                if (!downgraded)
                    weight = Math.Max(weight, .68);
            }
            result.Add(hit with { Weight = weight, Reason = reason, Quoted = quoted });
        }
        return result;
    }

    public List<TermHit> CompleteMatches(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlyCollection<TermConcept> existing, CancellationToken token)
    {
        var existingNames = new HashSet<string>(existing.Select(t => t.CanonicalName), StringComparer.OrdinalIgnoreCase);
        var seeds = new Dictionary<string, TermHit>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in hits)
        {
            if (hit.Weight < .3 && !existingNames.Contains(hit.Lemma))
                continue;
            if (!seeds.TryGetValue(hit.Lemma, out var current) || hit.Weight > current.Weight)
                seeds[hit.Lemma] = hit;
        }
        var template = sentences.FirstOrDefault();
        if (template != null)
        {
            foreach (var term in existing)
            {
                string name = term.CanonicalName;
                if (string.IsNullOrWhiteSpace(name) || seeds.ContainsKey(name))
                    continue;
                seeds[name] = new TermHit(template, 0, name, name, term.PrimaryForm.NativePos,
                    term.PrimaryForm.Upos ?? "X", term.Kind, 0, "既有词条", Reliability: .91);
            }
        }
        if (seeds.Count == 0)
            return [.. hits];

        var forms = seeds.Values.OrderByDescending(s => s.Lemma.Length)
            .ThenBy(s => s.Lemma, StringComparer.Ordinal).ToArray();
        var bySentence = hits.GroupBy(h => (h.Sentence.Page, h.Sentence.Id))
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<TermHit>();
        var visited = new HashSet<(int, string)>();
        foreach (var sentence in sentences)
        {
            token.ThrowIfCancellationRequested();
            string text = sentence.Original;
            if (string.IsNullOrEmpty(text))
                continue;
            var key = (sentence.Page, sentence.Id);
            visited.Add(key);
            var local = bySentence.TryGetValue(key, out var listed) ? listed : [];
            var claimed = new List<(int Start, int End)>();
            foreach (var seed in forms)
            {
                string form = seed.Lemma;
                if (form.Length == 0 || form.Length > text.Length)
                    continue;
                bool caseSensitive = existingNames.Contains(seed.Lemma) || IsAllUpperAsciiWord(seed.Lemma);
                int index = 0;
                while (index <= text.Length - form.Length)
                {
                    int found = text.IndexOf(form, index, StringComparison.OrdinalIgnoreCase);
                    if (found < 0)
                        break;
                    int end = found + form.Length;
                    index = end;
                    if (found > 0 && IsAsciiAlnum(text[found - 1]))
                        continue;
                    if (end < text.Length && IsAsciiAlnum(text[end]))
                        continue;
                    string matched = text[found..end];
                    if (caseSensitive && !EnglishCaseMatches(seed.Lemma, matched))
                        continue;
                    if (claimed.Any(span => found < span.End && end > span.Start))
                        continue;
                    claimed.Add((found, end));
                    if (local.Any(h => h.Start == found &&
                                       string.Equals(h.Lemma, form, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    bool quoted = IsQuoted(text, found, end);
                    local.Add(new TermHit(sentence, found, matched, form, seed.Native, seed.Upos, seed.Kind,
                        0, "全文补查 · " + seed.Reason, Quoted: quoted, Reliability: .91));
                }
            }
            result.AddRange(local);
        }
        foreach (var hit in hits)
            if (!visited.Contains((hit.Sentence.Page, hit.Sentence.Id)))
                result.Add(hit);
        return result;
    }

    private static bool EnglishCaseMatches(string form, string matched)
    {
        if (string.Equals(form, matched, StringComparison.Ordinal))
            return true;
        if (IsAllUpperAsciiWord(form))
            return false;
        if (form.Length == 0 || matched.Length == 0 || !IsAsciiUpper(form[0]) || !IsAsciiUpper(matched[0]))
            return false;
        return string.Equals(form, matched, StringComparison.OrdinalIgnoreCase);
    }
}

internal sealed class CjkTerms(AnalysisLanguage language) : ITermStrategy
{
    private static readonly HashSet<string> OrdinaryChinese = new(StringComparer.Ordinal)
    {
        "时候", "地方", "事情", "东西", "问题", "人们", "自己", "世界", "现在", "今天", "明天", "昨天",
        "大家", "小时", "分钟", "声音", "眼神", "身体", "心里", "意识", "感觉", "方式", "原因", "结果",
        "过程", "状态", "情况", "方向", "位置", "旁边", "里面", "外面", "上面", "下面", "前面", "后面"
    };

    private static readonly HashSet<string> OrdinaryJapanese = new(StringComparer.Ordinal)
    {
        "こと", "もの", "ところ", "とき", "自分", "人間", "世界", "時間", "場所", "今日", "明日", "昨日",
        "気持ち", "言葉", "名前", "意味", "理由", "状態", "状況", "方向", "最初", "最後", "全体", "一緒", "本当"
    };

    private static bool IsKatakanaOnly(string text)
    {
        if (text.Length == 0) return false;
        foreach (char c in text)
            if (!((c >= '\u30A0' && c <= '\u30FF') || c == 'ー'))
                return false;
        return true;
    }

    private bool IsOrdinaryWord(string text) =>
        (language == AnalysisLanguage.Japanese ? OrdinaryJapanese : OrdinaryChinese).Contains(text);

    private static bool IsWrapped(string text, int start, int end)
    {
        if (start <= 0 || end >= text.Length)
            return false;
        char left = text[start - 1];
        char right = text[end];
        return (left == '「' && right == '」') ||
               (left == '『' && right == '』') ||
               (left == '《' && right == '》') ||
               (left == '“' && right == '”') ||
               (left == '"' && right == '"');
    }

    private bool IsJapaneseKatakana(AnalysisToken token) =>
        language == AnalysisLanguage.Japanese && IsKatakanaOnly(token.Surface);

    private bool Eligible(AnalysisToken token) =>
        token.Upos is "PROPN" or "NOUN" || IsJapaneseKatakana(token) && token.Surface.Length >= 2;

    private static bool Adjacent(AnalysisToken previous, AnalysisToken next, string text)
    {
        if (previous.Span.End == next.Span.Start)
            return true;
        if (next.Span.Start == previous.Span.End + 1 && previous.Span.End >= 0 && previous.Span.End < text.Length &&
            text[previous.Span.End] is '・' or '·')
            return true;
        return false;
    }

    public async Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token)
    {
        var analysis = await segmenter.SegmentAsync(language, sentence.Original, false, progress, token)
            ?? throw new InvalidOperationException("本地分词失败，请检查语言分析环境。");
        string text = sentence.Original;
        var tokens = analysis.Tokens.Where(t => t.Span.Start >= 0 && t.Span.End > t.Span.Start &&
                t.Span.End <= text.Length)
            .OrderBy(t => t.Span.Start).ToArray();
        var hits = new List<TermHit>();

        foreach (var item in tokens)
        {
            string surface = item.Surface;
            if (surface.Length == 0)
                continue;
            bool katakana = IsJapaneseKatakana(item);
            double weight;
            string reason;
            string upos = item.Upos ?? "X";
            if (upos == "PROPN" && item.Lemma.Length >= 2)
            {
                weight = .72;
                reason = "分词 · 专名";
            }
            else if (katakana && surface.Length >= 3)
            {
                weight = .60;
                reason = "分词 · 日语片假名";
            }
            else if (upos == "NOUN" && item.Lemma.Length >= 2)
            {
                weight = .36;
                reason = "分词 · 普通名词";
            }
            else
            {
                continue;
            }
            bool quoted = IsWrapped(text, item.Span.Start, item.Span.End);
            if (quoted)
            {
                weight = Math.Max(weight, .74);
                reason += "、引号内";
            }
            if (!quoted && upos != "PROPN" && IsOrdinaryWord(item.Lemma))
            {
                weight *= .45;
                reason += "、普通词降权";
            }
            hits.Add(new TermHit(sentence, item.Span.Start, surface, item.Lemma, item.Xpos, upos,
                TermKind.WorldConcept, weight, reason, Quoted: quoted));
        }

        var run = new List<AnalysisToken>();
        void FlushRun()
        {
            if (run.Count < 2)
            {
                run.Clear();
                return;
            }
            int index = 0;
            while (index < run.Count - 1)
            {
                int end = index;
                int spanLength = 0;
                while (end < run.Count && end - index < 4)
                {
                    int nextLength = run[end].Span.End - run[index].Span.Start;
                    if (nextLength > 16)
                        break;
                    spanLength = nextLength;
                    end++;
                }
                if (end - index >= 2 && spanLength > 0)
                {
                    var slice = run.GetRange(index, end - index);
                    int start = slice[0].Span.Start;
                    int finish = slice[^1].Span.End;
                    string surface = text[start..finish];
                    bool proper = slice.Any(t => t.Upos == "PROPN");
                    bool hasKatakana = slice.Any(t => IsJapaneseKatakana(t) && t.Surface.Length >= 2);
                    double weight = proper || hasKatakana ? .74 : .64;
                    string upos = proper ? "PROPN" : "NOUN";
                    string reason = proper ? "分词 · 专名复合词" :
                        hasKatakana ? "分词 · 片假名复合词" : "分词 · 连续名词复合";
                    bool quoted = IsWrapped(text, start, finish);
                    if (quoted)
                    {
                        weight = Math.Max(weight, .74);
                        reason += "、引号内";
                    }
                    if (!quoted && upos != "PROPN" && IsOrdinaryWord(surface))
                    {
                        weight *= .45;
                        reason += "、普通词降权";
                    }
                    string native = string.Join("+", slice.Select(t => t.Xpos ?? t.Upos ?? "X"));
                    hits.Add(new TermHit(sentence, start, surface, surface, native, upos,
                        TermKind.WorldConcept, weight, reason, Quoted: quoted));
                    index = end;
                }
                else
                {
                    index++;
                }
            }
            run.Clear();
        }

        foreach (var item in tokens)
        {
            if (!Eligible(item))
            {
                // A middle dot token may sit between two eligible tokens; Adjacent checks the text gap.
                if (run.Count > 0 && !(item.Span.End - item.Span.Start == 1 &&
                        text[item.Span.Start] is '・' or '·'))
                    FlushRun();
                continue;
            }
            if (run.Count > 0 && !Adjacent(run[^1], item, text))
                FlushRun();
            run.Add(item);
        }
        FlushRun();
        return hits;
    }

    public IEnumerable<TermHit> Reconcile(List<TermHit> hits)
    {
        var bySentence = hits.GroupBy(h => (h.Sentence.Page, h.Sentence.Id))
            .ToDictionary(g => g.Key, g => g.ToArray());
        bool Covered(TermHit hit)
        {
            if (!bySentence.TryGetValue((hit.Sentence.Page, hit.Sentence.Id), out var local))
                return false;
            int end = hit.Start + hit.Surface.Length;
            foreach (var other in local)
            {
                if (other.Surface.Length <= hit.Surface.Length)
                    continue;
                int otherEnd = other.Start + other.Surface.Length;
                if (other.Start <= hit.Start && otherEnd >= end)
                    return true;
            }
            return false;
        }

        var downweighted = new HashSet<(int Page, string Id, int Start, string Lemma, string Surface)>();
        foreach (var group in hits.GroupBy(h => h.Lemma, StringComparer.Ordinal))
        {
            var eligible = group.Where(h => h.Upos != "PROPN" && !h.Quoted).ToArray();
            if (eligible.Length == 0)
                continue;
            int covered = eligible.Count(Covered);
            if (covered / (double)eligible.Length < .8)
                continue;
            foreach (var hit in eligible)
                downweighted.Add((hit.Sentence.Page, hit.Sentence.Id, hit.Start, hit.Lemma, hit.Surface));
        }

        foreach (var hit in hits)
        {
            if (hit.Upos != "PROPN" && !hit.Quoted &&
                downweighted.Contains((hit.Sentence.Page, hit.Sentence.Id, hit.Start, hit.Lemma, hit.Surface)))
            {
                yield return hit with
                {
                    Weight = hit.Weight * .55,
                    Reason = hit.Reason + "、被更长复合词覆盖降权"
                };
            }
            else
            {
                yield return hit;
            }
        }
    }

    private static bool IsAsciiLetterOrDigit(char c) =>
        c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    private static bool BoundaryOkay(string text, int start, int end, string form)
    {
        if (!IsAsciiLetterOrDigit(form[0]) && !IsAsciiLetterOrDigit(form[^1]))
            return true;
        if (start > 0 && IsAsciiLetterOrDigit(text[start - 1]))
            return false;
        if (end < text.Length && IsAsciiLetterOrDigit(text[end]))
            return false;
        return true;
    }

    public List<TermHit> CompleteMatches(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlyCollection<TermConcept> existing, CancellationToken token)
    {
        var existingNames = new HashSet<string>(existing.Select(t => t.CanonicalName), StringComparer.OrdinalIgnoreCase);
        var seeds = new Dictionary<string, TermHit>(StringComparer.OrdinalIgnoreCase);
        foreach (var hit in hits)
        {
            if (hit.Weight < .3 && !existingNames.Contains(hit.Lemma))
                continue;
            if (!seeds.TryGetValue(hit.Lemma, out var current) || hit.Weight > current.Weight)
                seeds[hit.Lemma] = hit;
        }
        var template = sentences.FirstOrDefault();
        if (template != null)
        {
            foreach (var term in existing)
            {
                string name = term.CanonicalName;
                if (string.IsNullOrWhiteSpace(name) || seeds.ContainsKey(name))
                    continue;
                seeds[name] = new TermHit(template, 0, name, name, term.PrimaryForm.NativePos,
                    term.PrimaryForm.Upos ?? "NOUN", term.Kind, 0, "既有词条", Reliability: .91);
            }
        }
        if (seeds.Count == 0)
            return [.. hits];

        var forms = seeds.Values.OrderByDescending(s => s.Lemma.Length)
            .ThenBy(s => s.Lemma, StringComparer.Ordinal).ToArray();
        var bySentence = hits.GroupBy(h => (h.Sentence.Page, h.Sentence.Id))
            .ToDictionary(g => g.Key, g => g.ToList());
        var result = new List<TermHit>();
        var visited = new HashSet<(int, string)>();
        foreach (var sentence in sentences)
        {
            token.ThrowIfCancellationRequested();
            string text = sentence.Original;
            if (string.IsNullOrEmpty(text))
                continue;
            var key = (sentence.Page, sentence.Id);
            visited.Add(key);
            var local = bySentence.TryGetValue(key, out var listed) ? listed : [];
            var claimed = new List<(int Start, int End)>();
            foreach (var seed in forms)
            {
                string form = seed.Lemma;
                if (form.Length == 0 || form.Length > text.Length)
                    continue;
                int index = 0;
                while (index <= text.Length - form.Length)
                {
                    int found = text.IndexOf(form, index, StringComparison.OrdinalIgnoreCase);
                    if (found < 0)
                        break;
                    int end = found + form.Length;
                    index = end;
                    if (!BoundaryOkay(text, found, end, form))
                        continue;
                    if (claimed.Any(span => found < span.End && end > span.Start))
                        continue;
                    claimed.Add((found, end));
                    if (local.Any(h => h.Start == found &&
                                       string.Equals(h.Lemma, form, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    string matched = text[found..end];
                    bool quoted = IsWrapped(text, found, end);
                    local.Add(new TermHit(sentence, found, matched, form, seed.Native, seed.Upos, seed.Kind,
                        0, "全文补查 · " + seed.Reason, Quoted: quoted, Reliability: .91));
                }
            }
            result.AddRange(local);
        }
        foreach (var hit in hits)
            if (!visited.Contains((hit.Sentence.Page, hit.Sentence.Id)))
                result.Add(hit);
        return result;
    }
}
