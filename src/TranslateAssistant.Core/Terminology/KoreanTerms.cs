using System.Text.RegularExpressions;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

internal sealed partial class KoreanTerms : ITermStrategy
{
    // Only for fuzzy lookup of unanalysed text in legacy entries.
    private static readonly string[] KoreanParticles =
    [
        "에서는", "에게는", "한테는", "까지는", "부터는", "으로", "에서", "에게", "한테", "까지", "부터", "처럼", "보다",
        "이라", "라고", "하고", "은", "는", "이", "가", "을", "를", "의", "에", "로", "와", "과", "도", "만"
    ];

    private static readonly HashSet<string> OrdinaryKoreanWords = new(StringComparer.Ordinal)
    {
        "동쪽", "서쪽", "남쪽", "북쪽", "왼쪽", "오른쪽", "위쪽", "아래쪽", "앞쪽", "뒤쪽",
        "다리", "머리", "얼굴", "어깨", "가슴", "손가락", "꽃잎", "나뭇잎", "흙덩어리", "돌멩이",
        "구름", "바람", "하늘"
    };

    private static readonly HashSet<string> KoreanSoundWords = new(StringComparer.Ordinal)
    {
        "로로", "반짝", "몽글"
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

    // Restrict evidence to the local naming construction, including coordinated names.
    [GeneratedRegex("""(?:이름|명칭|별명|호칭|코드명)(?:은|는|이|가|으로)?\s*[:：]?\s*(?:['‘“「『]?[가-힣A-Za-z0-9]+['’”」』]?(?:와|과|,|및)\s*)*['‘“「『]?$""")]
    private static partial Regex NameBefore();

    [GeneratedRegex("""^['’”」』]?(?:(?:와|과|,|및)\s*['‘“「『]?[가-힣A-Za-z0-9]+['’”」』]?)*(?:이?라(?:는|고(?:는|도|서|만|들)?)?|이?란)\s*(?:이름|별명|명칭|부르|불리|불렀|불러|칭하|명명)""")]
    private static partial Regex NameAfter();

    [GeneratedRegex("""^\s*(?:님|씨|공주|왕자|대장|선생|기사|장군|폐하|각하|경)(?:[이가은는을를의께도]|\W|$)""")]
    private static partial Regex Title();

    [GeneratedRegex("""(?:마을|도시|왕국|수도|섬|대륙|길드|기사단|조직|대장|여왕|왕자|공주|기사|장군)\s+$""")]
    private static partial Regex Apposition();

    [GeneratedRegex("""^(?:을|를|이|가|은|는|의)?\s*(?:사용|시전|발동|습득|배우|가르|부여|제작|강화|창조|소환|장착|개념|속성|능력|종족|무기|스킬|뭔데|무슨 뜻)""")]
    private static partial Regex Domain();

    [GeneratedRegex("""^(?:의\s*(?:명칭|이름|별명|속성|능력)|(?:을|를)\s*(?:시전|발동|습득|장착))""")]
    private static partial Regex DefinedPhrase();

    [GeneratedRegex("""^(?:[가-힣]+)(?:나요|어요|아요|해요|네요|니까|습니다|했다|해버)$""")]
    private static partial Regex SentenceEnding();

    // A short spoken list can be split from its closing quotation mark by OCR.
    [GeneratedRegex("""^\s*["“「『]\s*(?<word>[가-힣]{2,12})(?:\s*[,、]\s*(?<word>[가-힣]{2,12}))+[.!?…]?\s*["”」』]?\s*$""")]
    private static partial Regex SpokenList();

    [GeneratedRegex("""['‘“「『"](?<phrase>[가-힣A-Za-z0-9]{1,12}(?: [가-힣A-Za-z0-9]{1,12}){1,4})['’”」』"]""")]
    private static partial Regex QuotedPhrase();

    [GeneratedRegex("""(?:이?란|이?라는)\s+이름의\s+$""")]
    private static partial Regex NamedClass();

    [GeneratedRegex("""(?:나를|너를|그를|그녀를|날|널|저를|우리를)\s*['‘“「『]?$""")]
    private static partial Regex PersonalReference();

    // Reconsider an opaque Kiwi reading only if a separate nominal stem was observed
    // in this document. Never truncate dictionary stems based on the final syllable.
    public IEnumerable<TermHit> Reconcile(List<TermHit> hits)
    {
        var stems = hits.Where(h => h.Lemma.Length >= 2 && h.Upos is "NOUN" or "PROPN" &&
                (h.Weight >= .65 || h.Native?.Contains("+J") == true))
            .Select(h => h.Lemma).ToHashSet(StringComparer.Ordinal);
        var attestedNames = hits.Where(h => h.Quoted && h.Named).Select(h => h.Lemma).ToHashSet();
        var markedStems = hits.Where(h => h.Native?.Contains("+J") == true && h.Upos == "PROPN")
            .Select(h => h.Lemma).ToHashSet();
        hits = RepairBoundaries(hits);
        var quotedNames = hits.Where(h => h.Named && h.Quoted && h.Lemma.Length >= 3)
            .ToLookup(h => (h.Sentence.Page, h.Lemma.Length));
        foreach (var hit in hits)
        {
            // OCR sometimes repeats a line with a single corrupted syllable.
            // Keep both readings; never merge two similar character names automatically.
            if (hit.Oov && hit.Named && !hit.Quoted && hit.Lemma.Length >= 3 &&
                quotedNames[(hit.Sentence.Page, hit.Lemma.Length)].Any(other =>
                    other.Lemma.Zip(hit.Lemma).Count(pair => pair.First != pair.Second) == 1))
            {
                yield return hit with { Weight = .52, Reason = hit.Reason + "、与同页引号内名称近似，需核对原图" };
                continue;
            }
            if (hit.Oov && !hit.Named && !hit.Quoted && hit.Lemma.Length >= 4)
            {
                string trimmed = NormalizeKoreanSurface(hit.Lemma[..^1]);
                if (trimmed.Length < hit.Lemma.Length - 1 && stems.Contains(trimmed))
                {
                    yield return hit with { Weight = .15, Reliability = .35, Reason = hit.Reason + "、疑似助词与识别残片" };
                    continue;
                }
            }
            if (!attestedNames.Contains(hit.Lemma) && hit.Upos is "NOUN" or "PROPN")
            {
                var root = NormalizeKoreanSurface(hit.Lemma);
                if (root != hit.Lemma && stems.Contains(root) && ParticleFits(root, hit.Lemma[root.Length..]) &&
                    (hit.Oov || hit.Surface == hit.Lemma && !hit.Named && !hit.Quoted ||
                     hit.Lemma == root + "이" && markedStems.Contains(root) &&
                     (hit.Surface == hit.Lemma || hit.Surface.StartsWith(hit.Lemma + "라", StringComparison.Ordinal))))
                {
                    yield return hit with { Lemma = root, Reason = hit.Reason + "、文内独立词干与助词" };
                    continue;
                }
            }
            yield return hit;
        }
    }

    public async Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token)
    {
        if (!sentence.Original.Any(char.IsLetter))
            return [];
        var analysis = await segmenter.SegmentAsync(AnalysisLanguage.Korean, sentence.Original, false, progress, token);
        if (analysis is null || analysis.Morphemes.Length == 0 ||
            analysis.Morphemes.Any(m => string.IsNullOrWhiteSpace(m.Kind) || m.Span is not { } s ||
                s.Start < 0 || s.End < s.Start || s.End > sentence.Original.Length))
            throw new InvalidOperationException($"第 {sentence.Page} 页 Kiwi 未返回形态素，请检查本地语言分析环境。");
        return Analyze(sentence, analysis.Morphemes);
    }

    private static string Tag(AnalysisMorpheme m) => m.Kind.Split('-')[0];
    private static bool Nominal(string tag) => tag is "NNP" or "NNG" or "SL" or "SH";
    private static bool IsSuffix(AnalysisMorpheme m) => Tag(m).StartsWith('J') ||
        (Tag(m) == "XSN" && m.Form is "들" or "이" or "적" or "들끼리");

    // Morphological boundaries, not spaces, delimit stems. OCR often joins several words.
    internal static IEnumerable<TermHit> Analyze(AgentSentence sentence, AnalysisMorpheme[] parts)
    {
        string text = sentence.Original;
        foreach (Match match in QuotedPhrase().Matches(text))
        {
            var phrase = match.Groups["phrase"];
            var unit = parts.Where(m => m.Span is { } span && span.Start >= phrase.Index &&
                span.End <= phrase.Index + phrase.Length && span.End > span.Start).ToArray();
            if (!unit.Any(m => Nominal(Tag(m))) || unit.Any(m => Tag(m) == "EF"))
                continue;
            string after = text[(phrase.Index + phrase.Length)..];
            bool named = NameAfter().IsMatch(after) || NameBefore().IsMatch(text[..phrase.Index]);
            yield return new TermHit(sentence, phrase.Index, phrase.Value, phrase.Value,
                string.Join("+", unit.Select(m => m.Kind)), "X", TermKind.FixedExpression,
                named ? .76 : .32, "Kiwi · 引号内多词短语", Named: named, Quoted: true);
        }
        var listItems = SpokenList().Match(text).Groups["word"].Captures;
        TermHit? previous = null;
        for (int i = 0; i < parts.Length; i++)
        {
            var first = parts[i];
            if (first.Span is not { } span || span.End <= span.Start)
                continue;
            string tag = Tag(first);
            bool verb = tag is "VV" or "VA";
            bool splitName = tag is ("IC" or "VV") && i + 1 < parts.Length &&
                parts[i + 1].Span?.Start == span.End && Nominal(Tag(parts[i + 1]));
            if (!Nominal(tag) && !verb && !splitName && tag is not ("XR" or "UNK" or "UN"))
                continue;

            int j = i + 1, end = span.End;
            while ((!verb || splitName) && j < parts.Length && parts[j].Span is { } next && next.Start == end &&
                (Nominal(Tag(parts[j])) || Tag(parts[j]) == "XSN" && !IsSuffix(parts[j])))
            {
                end = next.End;
                j++;
            }
            bool derived = j < parts.Length && parts[j].Span?.Start == end && Tag(parts[j]) is "XSV" or "XSA";
            if (derived)
                end = parts[j++].Span!.End;
            bool predicate = derived || verb && !splitName;
            int stemEnd = end;
            while (j < parts.Length && parts[j].Span is { } tail && tail.Start <= end &&
                (predicate ? Tag(parts[j]).StartsWith('E') : IsSuffix(parts[j])))
                end = Math.Max(end, parts[j++].Span!.End);
            var unit = parts[i..j];
            i = j - 1;
            var hit = Classify(sentence, span.Start, stemEnd, end, unit, predicate, splitName,
                listItems.Any(c => c.Index == span.Start && c.Length == stemEnd - span.Start));
            // A bare noun modifying a head in a definition or ability construction.
            if (!predicate && hit.Upos is "NOUN" or "PROPN" && previous is { Upos: "NOUN" or "PROPN" } left &&
                left.Surface == left.Lemma && left.Lemma.Length >= 2 && hit.Lemma.Length >= 2 &&
                left.Start + left.Surface.Length + 1 == span.Start && char.IsWhiteSpace(text[span.Start - 1]) &&
                DefinedPhrase().IsMatch(text[stemEnd..Math.Min(text.Length, stemEnd + 64)]))
            {
                yield return new TermHit(sentence, left.Start, text[left.Start..end], left.Lemma + " " + hit.Lemma,
                    left.Native + " " + hit.Native, "NOUN", TermKind.WorldConcept, .78, "Kiwi · 定义或技能结构中的复合名词");
            }
            yield return hit;
            previous = hit;
        }
    }

    private static TermHit Classify(AgentSentence sentence, int start, int stemEnd, int end,
        AnalysisMorpheme[] unit, bool predicate, bool splitName, bool inList)
    {
        var first = unit[0];
        string tag = Tag(first);
        string text = sentence.Original;
        string stem = text[start..stemEnd];
        string surface = text[start..end];
        string lemma = predicate ? KoreanMorphologyRecombiner.RecombineTokenLemma(unit, stem) : stem;
        string before = text[Math.Max(0, start - 64)..start];
        string after = text[stemEnd..Math.Min(text.Length, stemEnd + 64)];
        bool quoted = before.Length > 0 && after.Length > 0 &&
            "'‘“「『\"".Contains(before[^1]) && "'’”」』\"".Contains(after[0]);
        bool named = (!predicate || quoted) && (NameBefore().IsMatch(before) || NameAfter().IsMatch(after));
        bool boundary = before.Length == 0 || !char.IsLetterOrDigit(before[^1]);
        bool vocative = boundary && before.Length > 0 && "\"“‘,「".Contains(before[^1]) &&
            after.Length > 0 && ".!,?…".Contains(after[0]);
        bool honorific = unit.Any(m => Tag(m) == "XSN" && m.Form is "님" or "씨");
        bool title = !predicate && (honorific || Title().IsMatch(after) || unit.Any(m => Tag(m) == "JKV"));
        bool apposition = !predicate && Apposition().IsMatch(before);
        bool proper = unit.Any(m => Tag(m) == "NNP");
        bool compound = !splitName && unit.Count(m => Nominal(Tag(m))) >= 2;
        bool unknown = unit.Any(m => m.IsOov) || splitName || tag is "UNK" or "UN";
        bool marked = unit.Any(m => Tag(m).StartsWith('J'));
        bool domain = stem.Length >= 2 && Domain().IsMatch(after.TrimStart('’', '\'', '”', '」', '』'));
        string native = string.Join("+", unit.Select(m => m.Kind));
        string upos = predicate ? (tag == "VA" || unit.Any(m => Tag(m) == "XSA") ? "ADJ" : "VERB") :
            proper ? "PROPN" : unit.Any(m => Tag(m) == "NNG") ? "NOUN" : "X";

        var kind = TermKind.WorldConcept;
        var clues = new List<string>();
        double weight = .12;
        if (inList)
        {
            weight = .66;
            kind = TermKind.Person;
            clues.Add("对话中的并列称呼");
        }
        if (NamedClass().IsMatch(before) && !predicate)
        {
            weight = .78;
            kind = TermKind.Species;
            clues.Add("命名对象的类别");
        }
        if (named || title || apposition)
        {
            kind = Apposition().Match(before).Value.Trim() switch
            {
                "마을" or "도시" or "왕국" or "수도" or "섬" or "대륙" => TermKind.Place,
                "길드" or "기사단" or "조직" => TermKind.Organization,
                _ when title => TermKind.RoleTitle,
                _ when PersonalReference().IsMatch(before) => TermKind.RoleTitle,
                _ when NameAfter().IsMatch(after) && !after.Contains("이름") => TermKind.WorldConcept,
                _ => TermKind.Person
            };
            weight = named ? .94 : .82;
            clues.Add(named ? "命名结构" : title ? "敬称或呼格" : "同位语");
        }
        if (quoted) { weight = Math.Max(weight, .68); clues.Add("引号标记"); }
        if (predicate && proper && vocative && boundary && text.Trim().Length <= surface.Length + 3)
        {
            // An ambiguous one-word call can be parsed as NNP + a contracted predicate.
            // Keep the original reading alongside its native tags for review.
            lemma = surface;
            kind = TermKind.Person;
            weight = .59;
            clues.Add("独立呼语与谓词分析有歧义");
        }
        else if (predicate)
        {
            if (quoted) kind = TermKind.FixedExpression;
            clues.Add("谓词还原");
        }
        else
        {
            if (domain) { weight = Math.Max(weight, .65); clues.Add("领域搭配"); }
            if (vocative && (unknown || proper))
            {
                kind = TermKind.Person;
                weight = Math.Max(weight, .74);
                clues.Add("对话呼语");
            }
            if (proper && stem.Length >= 2)
            {
                weight = Math.Max(weight, .72);
                if (!named && !apposition && !title && unit.Any(m => Tag(m) is "JKS" or "JX" or "JKB"))
                    kind = TermKind.Person;
                clues.Add("专名词性");
            }
            if (unknown && stem.Length >= 2 && stem.Length <= 12)
            {
                weight = Math.Max(weight, marked || stem.Length >= 3 && !splitName ? .55 : .34);
                clues.Add(splitName ? "异常切分与名词组合" : "未登录词");
            }
            if (compound && (stem.Length >= 3 || marked && unit[0].Form == unit[1].Form))
            {
                weight = Math.Max(weight, .54);
                clues.Add("连续名词复合");
            }
            if (stem.Length >= 2 && first.RawScore is < -11 && marked)
            {
                weight = Math.Max(weight, .41);
                clues.Add("低预测概率名词与格助词");
            }
        }
        if (!named && !quoted && !marked && tag == "NNG" && after.StartsWith('!') &&
            before.Length > 0 && "“\"".Contains(before[^1]) && !unknown)
            weight *= .65;
        // Isolated OCR fragments, repeated sounds and mis-tagged endings need corroboration.
        if (!named && !apposition && !title && !quoted && !marked && !inList &&
            (!boundary || SentenceEnding().IsMatch(stem) || stem.Length >= 3 && stem.Distinct().Count() == 1 ||
             unknown && stem.Length > 7 || compound && stem.Length == 3 && stem.Distinct().Count() < 3))
        {
            weight *= .45;
            clues.Add("疑似切分噪声");
        }
        if (!named && !quoted && !title && !apposition && !inList &&
            (OrdinaryKoreanWords.Contains(stem) ||
             !proper && stem.Length == 2 && (stem[0] == stem[1] || KoreanSoundWords.Contains(stem))))
        {
            weight *= .45;
            clues.Add("常见普通词或拟声词降权");
        }
        return new TermHit(sentence, start, surface, lemma, native, upos, kind, weight,
            "Kiwi · " + (clues.Count == 0 ? "词形匹配" : string.Join("、", clues)), unknown, named, quoted,
            Identity: title ? "固定称谓" : named && (before.Contains("별명") || TemporaryName().IsMatch(before)) ? "临时命名" :
                named || apposition || inList ? "正式专名" : domain ? "世界观概念" : null);
    }
}
