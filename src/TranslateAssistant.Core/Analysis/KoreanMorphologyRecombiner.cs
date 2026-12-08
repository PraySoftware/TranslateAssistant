namespace TranslateAssistant.Core.Analysis;

/// <summary>Recombines Korean Kiwi morphemes into dictionary lemmas and cross-morpheme grammar patterns.</summary>
public static class KoreanMorphologyRecombiner
{
    private static readonly HashSet<string> PredicateTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "VV", "VA", "VX", "VCP", "VCN"
    };

    private static readonly HashSet<string> DerivationalVerbTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "XSV", "XSA"
    };

    public static string RecombineTokenLemma(IReadOnlyList<AnalysisMorpheme> morphemes, string fallback)
    {
        if (morphemes.Count == 0)
            return fallback;

        // NNG/XR + XSV/XSA (e.g. 진정/NNG + 하/XSV -> 진정하다, 말/NNG + 하/XSV -> 말하다)
        for (int i = 0; i + 1 < morphemes.Count; i++)
        {
            string leftTag = BaseTag(morphemes[i].Kind);
            string rightTag = BaseTag(morphemes[i + 1].Kind);
            if (leftTag is ("NNG" or "NNP" or "XR") && DerivationalVerbTags.Contains(rightTag))
            {
                string combined = morphemes[i].Form + morphemes[i + 1].Form;
                return EnsureDa(combined);
            }
        }

        // First content morpheme (skipping pure particles/endings/punctuation)
        AnalysisMorpheme content = morphemes.FirstOrDefault(m =>
        {
            string tag = BaseTag(m.Kind);
            return !tag.StartsWith('J') && !tag.StartsWith('E') && !tag.StartsWith('S');
        }) ?? morphemes[0];

        string contentTag = BaseTag(content.Kind);
        if (PredicateTags.Contains(contentTag) || DerivationalVerbTags.Contains(contentTag))
            return EnsureDa(content.Form);

        return content.Form;
    }

    public static AnalysisMorpheme[] AnnotateLexicalForms(AnalysisToken[] tokens, AnalysisMorpheme[] morphemes)
    {
        if (morphemes.Length == 0)
            return morphemes;
        var byToken = morphemes.GroupBy(m => m.ParentTokenId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
        var result = new List<AnalysisMorpheme>(morphemes.Length);

        foreach (AnalysisToken token in tokens)
        {
            if (!byToken.TryGetValue(token.Id, out AnalysisMorpheme[]? group))
                continue;
            var derivedIndices = new Dictionary<int, string>();
            for (int i = 0; i + 1 < group.Length; i++)
            {
                string leftTag = BaseTag(group[i].Kind);
                string rightTag = BaseTag(group[i + 1].Kind);
                if (leftTag is ("NNG" or "NNP" or "XR") && DerivationalVerbTags.Contains(rightTag))
                {
                    string recombined = EnsureDa(group[i].Form + group[i + 1].Form);
                    derivedIndices[i] = recombined;
                    derivedIndices[i + 1] = recombined;
                }
            }

            for (int i = 0; i < group.Length; i++)
            {
                AnalysisMorpheme item = group[i];
                string tag = BaseTag(item.Kind);
                string lexical = derivedIndices.TryGetValue(i, out string? combined)
                    ? combined
                    : PredicateTags.Contains(tag)
                        ? EnsureDa(item.Form)
                        : tag is "EC"
                            ? "-" + item.Form
                            : tag is "EP"
                                ? item.Form is "았" or "었" or "였" ? "过去时" : item.Form == "시" ? "敬语" : item.Form == "겠" ? "推测/意志" : item.Form
                                : tag is "EF"
                                    ? "终结(" + item.Form + ")"
                                    : tag.StartsWith('J')
                                        ? "助词(" + item.Form + ")"
                                        : tag.StartsWith('S')
                                            ? "标点"
                                            : item.Form;
                result.Add(item with { LexicalForm = string.IsNullOrWhiteSpace(item.LexicalForm) ? lexical : item.LexicalForm });
            }
        }
        return [.. result];
    }

    public static AnalysisGrammarPattern[] ExtractPatterns(AnalysisToken[] tokens, AnalysisMorpheme[] morphemes)
    {
        if (morphemes.Length == 0)
            return [];

        var patterns = new List<AnalysisGrammarPattern>();
        int nextId = 1;

        for (int i = 0; i < morphemes.Length; i++)
        {
            AnalysisMorpheme current = morphemes[i];
            string tag = BaseTag(current.Kind);

            // 1. NNG/XR + XSV/XSA lexical derivation
            if (i + 1 < morphemes.Length && tag is ("NNG" or "XR") && DerivationalVerbTags.Contains(BaseTag(morphemes[i + 1].Kind)) &&
                current.ParentTokenId == morphemes[i + 1].ParentTokenId)
            {
                AnalysisMorpheme suffix = morphemes[i + 1];
                string lemma = EnsureDa(current.Form + suffix.Form);
                patterns.Add(new($"gp{nextId++}", $"{current.Form} + {suffix.Form} → {lemma}", "词法派生",
                    [current.ParentTokenId], [current.Id, suffix.Id],
                    $"名词/词根「{current.Form}」与派生后缀「{suffix.Form}/{suffix.Kind}」组合为完整词典原形「{lemma}」。"));
            }

            // 2. -지 않다 negation pattern (can span adjacent tokens like "들리지" + "않았다")
            if (tag == "EC" && current.Form == "지" && i + 1 < morphemes.Length &&
                BaseTag(morphemes[i + 1].Kind) == "VX" && morphemes[i + 1].Form.StartsWith("않", StringComparison.Ordinal))
            {
                AnalysisMorpheme aux = morphemes[i + 1];
                var mIds = new List<string> { current.Id, aux.Id };
                var tIds = new List<string> { current.ParentTokenId };
                if (!tIds.Contains(aux.ParentTokenId, StringComparer.Ordinal))
                    tIds.Add(aux.ParentTokenId);
                if (i > 0 && PredicateTags.Contains(BaseTag(morphemes[i - 1].Kind)))
                {
                    mIds.Insert(0, morphemes[i - 1].Id);
                    if (!tIds.Contains(morphemes[i - 1].ParentTokenId, StringComparer.Ordinal))
                        tIds.Insert(0, morphemes[i - 1].ParentTokenId);
                }
                patterns.Add(new($"gp{nextId++}", "-지 않다", "否定构式", [.. tIds], [.. mIds],
                    "由连接语尾「-지/EC」与辅助谓词「않다/VX」构成的否定结构，译文需保持否定语义。"));
            }

            // 3. -아/어서 connective (cause / sequence)
            if (tag == "EC" && current.Form is "어서" or "아서" or "여서" or "서")
            {
                patterns.Add(new($"gp{nextId++}", $"-{current.Form}", "连接语尾（原因/顺承）",
                    [current.ParentTokenId], [current.Id],
                    $"连接语尾「-{current.Form}/EC」表达前后分句的原因、理由或先后动作关系。"));
            }

            // 4. -고 connective (sequence / coordination)
            if (tag == "EC" && current.Form == "고")
            {
                patterns.Add(new($"gp{nextId++}", "-고", "连接语尾（并列/先后）",
                    [current.ParentTokenId], [current.Id],
                    "连接语尾「-고/EC」连接并列动作或表示先完成前一动作再进行后一动作。"));
            }

            // 5. Tense / Honorific EP
            if (tag == "EP" && current.Form is "았" or "었" or "였")
            {
                patterns.Add(new($"gp{nextId++}", $"-{current.Form}-", "时态标记（过去时）",
                    [current.ParentTokenId], [current.Id],
                    $"先语末语尾「{current.Form}/EP」标示动作或状态发生在过去。"));
            }
        }

        return [.. patterns];
    }

    private static string BaseTag(string? tag) =>
        string.IsNullOrWhiteSpace(tag) ? "" : tag.Trim().Split('-', 2)[0];

    private static string EnsureDa(string stem) =>
        stem.EndsWith('다') ? stem : stem + "다";
}
