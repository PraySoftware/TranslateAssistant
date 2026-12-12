using System.Text.RegularExpressions;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

/// <summary>Evidence-driven terminology candidate discovery.</summary>
public static partial class TerminologyScanner
{
    private static readonly string[] KoreanParticles =
    [
        "에서는", "에게는", "한테는", "까지는", "부터는", "으로", "에서", "에게", "한테", "까지", "부터", "처럼", "보다",
        "이라", "라고", "하고", "은", "는", "이", "가", "을", "를", "의", "에", "로", "와", "과", "도", "만"
    ];

    private static readonly HashSet<string> CommonKoreanStopwords = new(StringComparer.Ordinal)
    {
        "것", "수", "때", "말", "곳", "사람", "일", "날", "눈", "손", "마음", "생각", "소리", "모습", "시간",
        "지금", "여기", "거기", "저기", "오늘", "내일", "어제", "그때", "우리", "자신", "모두", "하나", "둘"
    };

    public static string NormalizeKoreanSurface(string surface)
    {
        string trimmed = surface.Trim().Trim('.', ',', '!', '?', '…', '·', '"', '\'', '“', '”', '‘', '’', '(', ')', '「', '」', '『', '』');
        if (trimmed.Length <= 1)
            return trimmed;
        foreach (string particle in KoreanParticles)
        {
            if (trimmed.Length > particle.Length + 1 && trimmed.EndsWith(particle, StringComparison.Ordinal))
                return trimmed[..^particle.Length];
        }
        return trimmed;
    }

    /// <summary>Extracts non-authoritative term candidates from a single completed AnalysisDocument.</summary>
    public static IReadOnlyList<TermConcept> ExtractFromAnalysis(AnalysisDocument document, int page, string sentenceId,
        string targetLanguageCode)
    {
        var results = new List<TermConcept>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string sourceLang = document.Language.Code();
        var candidatesByToken = document.DictionaryCandidates
            .SelectMany(c => c.TokenIds.Select(tid => (TokenId: tid, Candidate: c)))
            .ToLookup(item => item.TokenId, item => item.Candidate, StringComparer.Ordinal);
        var alignmentsBySource = document.TranslationAlignments
            .SelectMany(a => a.SourceTokenIds.Select(tid => (TokenId: tid, Alignment: a)))
            .ToLookup(item => item.TokenId, item => item.Alignment, StringComparer.Ordinal);
        var targetById = document.TargetTokens.ToDictionary(t => t.Id, StringComparer.Ordinal);

        foreach (AnalysisToken token in document.Tokens)
        {
            if (token.Upos is "PUNCT" or "SYM" or "ADP" or "PART" or "AUX" or "CCONJ" or "SCONJ" or "DET" or "ADV" or "PRON" or "NUM")
                continue;

            bool isPropn = token.Upos == "PROPN" || (token.Xpos?.Contains("NNP", StringComparison.OrdinalIgnoreCase) == true);
            bool isNoun = token.Upos == "NOUN" || (token.Xpos?.Contains("NNG", StringComparison.OrdinalIgnoreCase) == true);
            bool dictMissing = !candidatesByToken[token.Id].Any();

            if (!isPropn && !(isNoun && (dictMissing || token.Lemma.Length >= 2)))
                continue;

            string lemma = string.IsNullOrWhiteSpace(token.Lemma) ? token.Surface : token.Lemma.Trim();
            if (document.Language == AnalysisLanguage.Korean)
                lemma = NormalizeKoreanSurface(lemma);
            if (lemma.Length == 0 || CommonKoreanStopwords.Contains(lemma) || !seen.Add(lemma))
                continue;

            // Only emit NNP (proper noun candidate) or dictionary-missing / domain noun candidates.
            if (!isPropn && !dictMissing && token.Surface.Length < 2)
                continue;

            TermKind kind = isPropn ? TermKind.Person : TermKind.WorldConcept;
            TermStatus status = isPropn ? TermStatus.Candidate : TermStatus.NeedsContext;

            string? alignedTarget = alignmentsBySource[token.Id]
                .Select(a => string.Concat(a.TargetTokenIds.Where(targetById.ContainsKey).Select(id => targetById[id].Surface)))
                .FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));

            var evidence = new List<TermEvidence>
            {
                new("NLP", isPropn
                    ? $"词性标注为 {token.Xpos ?? token.Upos}（专有名词词性，不自动确认实体身份）"
                    : $"词性标注为 {token.Xpos ?? token.Upos}（普通名词不排除作品术语，单句证据不足）")
            };
            if (dictMissing)
                evidence.Add(new("Dictionary", "传统词典未命中该词形（仅作弱证据，不自动判定为造词或术语）"));
            else
            {
                AnalysisDictionaryCandidate firstHit = candidatesByToken[token.Id].First();
                evidence.Add(new("Dictionary", $"词典命中「{firstHit.Lemma}」：{firstHit.Gloss}", $"{firstHit.SourceName} · {firstHit.EntryId}"));
            }

            TermLabel[] labels = string.IsNullOrWhiteSpace(alignedTarget)
                ? []
                : [new TermLabel(targetLanguageCode, alignedTarget, IsLocked: false, Notes: "来自当前句对齐候选（未锁定）")];

            DateTimeOffset now = DateTimeOffset.UtcNow;
            results.Add(new TermConcept(
                Id: "term-" + Guid.NewGuid().ToString("N")[..8],
                Kind: kind,
                Status: status,
                PrimaryForm: new TermForm(sourceLang, token.Surface, lemma, token.Xpos, token.Upos,
                    Variants: token.Surface == lemma ? [] : [token.Surface]),
                Labels: labels,
                Occurrences: [new TermOccurrence(page, sentenceId, document.SourceText, document.TargetText)],
                Evidence: [.. evidence],
                Reviews: [],
                Rule: new GlossaryRule(),
                Definition: isPropn ? "专有名称候选，需人工核实上下文与实体类型。" : "单句不足以确认是否为作品术语，需结合后续上下文评估。",
                CreatedAt: now,
                UpdatedAt: now));
        }

        return results;
    }

    // Page numbers in the text field and AgentSentence are both one-based.
    public static IReadOnlySet<int>? ParsePages(string? text, int pageCount)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var pages = new HashSet<int>();
        foreach (string part in text.Split([',', '，', '、'], StringSplitOptions.TrimEntries))
        {
            string[] ends = part.Split(['-', '–', '—', '－'], StringSplitOptions.TrimEntries);
            if (ends.Length > 2 || !int.TryParse(ends[0], out int first) || !int.TryParse(ends[^1], out int last)
                || first < 1 || last < first || last > pageCount)
                return null;
            pages.UnionWith(Enumerable.Range(first, last - first + 1));
        }
        return pages;
    }

    public static IReadOnlyList<TermConcept> ScanSentences(
        IReadOnlyList<AgentSentence> sentences, IReadOnlySet<int> pages, AnalysisLanguage language,
        IReadOnlyCollection<TermConcept> existing)
    {
        var existingByForm = new Dictionary<string, TermConcept>(StringComparer.OrdinalIgnoreCase);
        foreach (TermConcept concept in existing)
        {
            if (!concept.PrimaryForm.Language.Equals(language.Code(), StringComparison.OrdinalIgnoreCase))
                continue;
            string key = concept.PrimaryForm.Lemma ?? concept.PrimaryForm.Surface;
            existingByForm.TryAdd(key, concept);
            foreach (string alias in concept.PrimaryForm.SafeAliases)
                existingByForm.TryAdd(alias, concept);
        }

        var occurrences = new Dictionary<string, List<(AgentSentence Sentence, string Surface)>>(StringComparer.OrdinalIgnoreCase);
        foreach (AgentSentence sentence in sentences.Where(s => pages.Contains(s.Page)))
        {
            foreach (string raw in ExtractCandidateStrings(sentence.Original, language))
            {
                string key = language == AnalysisLanguage.Korean ? NormalizeKoreanSurface(raw) : raw.Trim();
                if (key.Length < 2 || CommonKoreanStopwords.Contains(key))
                    continue;
                if (!occurrences.TryGetValue(key, out var list))
                    occurrences[key] = list = [];
                if (list.All(item => item.Sentence.Id != sentence.Id))
                    list.Add((sentence, raw));
            }
        }

        var discovered = new List<TermConcept>();
        int newCandidates = 0;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach (var (key, list) in occurrences.OrderByDescending(pair => pair.Value.Count).ThenBy(pair => pair.Key, StringComparer.Ordinal))
        {
            // One occurrence is sufficient to attach evidence to an existing term.
            existingByForm.TryGetValue(key, out TermConcept? prior);
            bool strongSingle = language == AnalysisLanguage.English && char.IsUpper(key[0]);
            if (prior is null && list.Count < 2 && !strongSingle)
                continue;

            TermOccurrence[] occs = [.. list.Take(12).Select(item =>
                new TermOccurrence(item.Sentence.Page - 1, item.Sentence.Id, item.Sentence.Original, item.Sentence.Translation))];
            string[] variants = [.. list.Select(item => item.Surface).Where(s => !string.Equals(s, key, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).Take(8)];

            if (prior is not null)
            {
                if (prior.Status == TermStatus.Rejected)
                    continue;
                // Enrich existing term with new occurrences without changing review status.
                var mergedOccs = prior.Occurrences
                    .Concat(occs.Where(o => prior.Occurrences.All(p => p.SentenceId != o.SentenceId)))
                    .OrderBy(o => o.Page)
                    .Take(24)
                    .ToArray();
                if (mergedOccs.Length != prior.Occurrences.Length)
                {
                    discovered.Add(prior with
                    {
                        Occurrences = mergedOccs,
                        PrimaryForm = prior.PrimaryForm with
                        {
                            Variants = [.. prior.PrimaryForm.SafeVariants.Union(variants, StringComparer.OrdinalIgnoreCase)]
                        },
                        UpdatedAt = now
                    });
                }
                continue;
            }

            if (newCandidates >= 40)
                continue;
            newCandidates++;

            discovered.Add(new TermConcept(
                Id: "term-" + Guid.NewGuid().ToString("N")[..8],
                Kind: TermKind.WorldConcept,
                Status: TermStatus.Candidate,
                PrimaryForm: new TermForm(language.Code(), key, key, null, "NOUN", Variants: variants),
                Labels: [],
                Occurrences: occs,
                Evidence:
                [
                    new TermEvidence("Rule", $"在扫描范围内出现 {list.Count} 次（频率仅作候选线索，需人工审核）")
                ],
                Reviews: [],
                Rule: new GlossaryRule(),
                Definition: "自动扫描发现的候选词，尚未经译者确认。",
                CreatedAt: now,
                UpdatedAt: now));
        }

        return discovered;
    }

    private static IEnumerable<string> ExtractCandidateStrings(string text, AnalysisLanguage language)
    {
        if (string.IsNullOrWhiteSpace(text))
            yield break;
        switch (language)
        {
            case AnalysisLanguage.Korean:
                foreach (Match match in KoreanWordRegex().Matches(text))
                    yield return match.Value;
                break;
            case AnalysisLanguage.English:
                foreach (Match match in EnglishProperRegex().Matches(text))
                    yield return match.Value.Trim();
                break;
            case AnalysisLanguage.Japanese:
                foreach (Match match in JapaneseTermRegex().Matches(text))
                    yield return match.Value;
                break;
            default:
                foreach (Match match in QuotedTermRegex().Matches(text))
                    yield return match.Groups[1].Value;
                break;
        }
    }

    [GeneratedRegex(@"[\uAC00-\uD7A3]{2,12}")]
    private static partial Regex KoreanWordRegex();

    [GeneratedRegex(@"\b[A-Z][a-z]{2,}(?:\s+[A-Z][a-z]{2,}){0,2}\b")]
    private static partial Regex EnglishProperRegex();

    [GeneratedRegex(@"[\u30A1-\u30FA\u30FC]{2,14}|[\u4E00-\u9FFF]{2,8}")]
    private static partial Regex JapaneseTermRegex();

    [GeneratedRegex(@"[「『《“""]([^「」『』《》“”""]{2,16})[」』》”""]")]
    private static partial Regex QuotedTermRegex();
}
