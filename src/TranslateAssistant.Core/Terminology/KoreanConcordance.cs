using System.Text.RegularExpressions;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Analysis;

namespace TranslateAssistant.Core.Terminology;

internal sealed partial class KoreanTerms
{
    [GeneratedRegex(@"(?:임시로|일단|당분간|잠시|별명|가칭).{0,18}$")]
    private static partial Regex TemporaryName();

    [GeneratedRegex("""(?<![가-힣])(?<name>[가-힣]{2,20})의\s*(?:별명|이명|애칭|가명|본명|다른\s*이름)(?:은|이|:|：)\s*['‘“「『](?<alias>[가-힣]{2,20})['’”」』]""")]
    private static partial Regex ExplicitAlias();

    [GeneratedRegex("""(?:내|제|나의|저의)\s*이름은\s*['‘“「『](?<original>[가-힣]{2,15})['’”」』]""")]
    private static partial Regex Introduced();

    [GeneratedRegex("""(?<![가-힣])(?<chosen>[가-힣]{2,15}?)이?라고\s*(?:하자|부르자|부르기로)""")]
    private static partial Regex AgreedName();

    // Allow only complete grammatical tails. A longer lexical continuation is not a match.
    [GeneratedRegex(@"^(?:들)?(?:에게서|에게|한테서|한테|께서|께|으로부터|에서|으로|까지|부터|처럼|보다|하고|이라도|이랑|랑|이라고|라고|이라는|라는|이란|란|이었다|였다|이다|입니다|이야|야|아|에|로|와|과)?(?:까지|부터|만)?(?:은|는|이|가|을|를|도|의)?$")]
    private static partial Regex Tail();

    private static bool ParticleFits(string stem, string tail)
    {
        if (tail.Length == 0) return true;
        if (!Tail().IsMatch(tail)) return false;
        if (stem[^1] is < '가' or > '힣') return true;
        bool consonant = (stem[^1] - '가') % 28 != 0;
        return tail switch
        {
            "이" or "은" or "을" or "과" => consonant,
            "가" or "는" or "를" or "와" => !consonant,
            _ => true
        };
    }

    internal static string Canonical(TermForm form)
    {
        string surface = form.Surface.Trim();
        string lemma = string.IsNullOrWhiteSpace(form.Lemma) ? surface : form.Lemma.Trim();
        if (form.Language != "ko" || surface.Length == 0) return lemma;
        bool marked = form.NativePos?.Contains("+J") == true;
        string bare = marked ? NormalizeKoreanSurface(surface) : surface;
        if (bare == lemma + "님" || bare == lemma + "씨") return bare;
        if (marked && string.IsNullOrWhiteSpace(form.Lemma) && bare.Length > 0 && ParticleFits(bare, surface[bare.Length..]))
            return bare;
        return lemma;
    }

    internal static string MergeName(TermConcept keep, TermConcept other)
    {
        string main = keep.CanonicalName, alternate = other.CanonicalName;
        if (keep.PrimaryForm.Language != "ko" || other.PrimaryForm.Language != "ko") return main;
        if (main.Length > alternate.Length && main.StartsWith(alternate, StringComparison.Ordinal) &&
            (keep.PrimaryForm.NativePos?.Contains("+J") == true ||
             main == alternate + "이" && keep.PrimaryForm.NativePos?.Contains("XSN") == true) &&
            ParticleFits(alternate, main[alternate.Length..])) return alternate;
        if (alternate.StartsWith(main, StringComparison.Ordinal) && alternate.Length > main.Length &&
            keep.Occurrences.Length > 0 && IsCoveredVariant(keep, other)) return alternate;
        return main;
    }

    internal static bool IsCoveredVariant(TermConcept old, TermConcept main)
    {
        string a = old.CanonicalName, b = main.CanonicalName;
        if (a == b || main.PrimaryForm.SafeAliases.Contains(a)) return true;
        if (a.StartsWith(b, StringComparison.Ordinal) && ParticleFits(b, a[b.Length..]))
            return old.PrimaryForm.NativePos?.Contains("XSN") == true;
        return b.StartsWith(a, StringComparison.Ordinal) && old.Occurrences.All(o =>
            o.Start is int pos && pos >= 0 && pos < o.Excerpt.Length &&
            o.Excerpt.AsSpan(pos).StartsWith(b, StringComparison.Ordinal));
    }

    private static string Compact(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    private static int WordEnd(string text, int pos)
    {
        while (pos < text.Length && char.IsLetterOrDigit(text[pos])) pos++;
        return pos;
    }

    // Revisit a split only with independent evidence for the longer stem.
    private static List<TermHit> RepairBoundaries(List<TermHit> hits)
    {
        var known = hits.Where(h => h.Lemma.Length >= 2 && (h.Named || h.Quoted || h.Weight >= .50 ||
            h.Native?.Contains("+J") == true) && h.Upos is not ("VERB" or "ADJ"))
            .Select(h => h.Lemma).ToHashSet(StringComparer.Ordinal);
        var result = new List<TermHit>();
        foreach (var hit in hits)
        {
            string text = hit.Sentence.Original;
            int end = WordEnd(text, hit.Start);
            string word = text[hit.Start..end];
            if ((hit.Start > 0 && char.IsLetterOrDigit(text[hit.Start - 1])) || word.Length <= hit.Lemma.Length ||
                hit.Surface.Length != hit.Lemma.Length || hit.Quoted || hit.Upos is "VERB" or "ADJ")
            {
                result.Add(hit);
                continue;
            }
            if (ParticleFits(hit.Lemma, word[hit.Lemma.Length..]))
            {
                result.Add(hit);
                continue;
            }
            string? longer = null;
            for (int n = Math.Min(word.Length, 48); n > hit.Lemma.Length; n--)
            {
                if (known.Contains(word[..n]) && ParticleFits(word[..n], word[n..]))
                {
                    longer = word[..n];
                    break;
                }
            }
            if (longer != null)
                result.Add(hit with { Lemma = longer, Surface = word, Reliability = .86,
                    Reason = hit.Reason + "、文内完整词形修复切分" });
            else if (hit.Native?.Contains("+") == true || hit.Named || hit.Identity != null || hit.Kind == TermKind.Species)
                result.Add(hit);
            else
                result.Add(hit with { Weight = Math.Min(.17, hit.Weight), Reliability = .42 });
        }
        return result;
    }

    private static Dictionary<string, string> Aliases(List<TermHit> hits, IReadOnlyCollection<TermConcept> existing)
    {
        var pairs = new List<(string Alias, string Main)>();
        foreach (var term in existing)
            foreach (var alias in term.PrimaryForm.SafeAliases)
                pairs.Add((alias, term.CanonicalName));
        var lines = hits.Select(h => h.Sentence).DistinctBy(s => (s.Page, s.Id)).ToArray();
        foreach (var sentence in lines)
            foreach (Match m in ExplicitAlias().Matches(sentence.Original))
                pairs.Add((m.Groups["alias"].Value, m.Groups["name"].Value));
        // Require a self-introduction, an echoed question and explicit agreement in one exchange.
        // A spelling difference on its own is never evidence of identity.
        for (int i = 0; i + 2 < lines.Length; i++)
        {
            var intro = Introduced().Match(lines[i].Original);
            if (!intro.Success) continue;
            string original = intro.Groups["original"].Value;
            string echo = lines[i + 1].Original.Trim(' ', '“', '”', '"', '‘', '’', '?', '？');
            if (!lines[i + 1].Original.Contains('?') || original.Length != echo.Length ||
                original.Zip(echo).Count(p => p.First != p.Second) != 1) continue;
            var exchange = string.Join(" ", lines.Skip(i + 2).Take(10)
                .TakeWhile(s => s.Page <= lines[i].Page + 1).Select(s => s.Original));
            if (AgreedName().Match(exchange[..Math.Min(exchange.Length, 250)]).Groups["chosen"].Value == echo)
                pairs.Add((original, echo));
        }
        var protectedNames = existing.Where(t => !t.IsUnreviewedScan).Select(t => t.CanonicalName)
            .Concat(pairs.Select(p => p.Main)).ToHashSet();
        return pairs.Where(p => !protectedNames.Contains(p.Alias)).GroupBy(p => p.Alias)
            .Where(g => g.Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First().Main);
    }

    // Local only: do not send additional pages to providers or discover new terms outside the requested range.
    public async Task AppendCorpusMorphology(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlySet<int> pages, ICjkNlpSegmenter segmenter, IProgress<string>? progress,
        IProgress<TermScanProgress>? scanProgress, CancellationToken token)
    {
        var accepted = hits.Where(h => h.Weight >= .3).Select(h => h.Lemma).ToHashSet();
        if (accepted.Count == 0) return;
        var remaining = sentences.Where(s => !pages.Contains(s.Page) && !string.IsNullOrWhiteSpace(s.Original)).ToArray();
        long last = 0;
        for (int i = 0; i < remaining.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var sentence = remaining[i];
            if (i == 0 || Environment.TickCount64 - last >= 150)
            {
                scanProgress?.Report(new(TermScanStage.Match, i, remaining.Length, sentence.Page));
                last = Environment.TickCount64;
            }
            foreach (var hit in await Extract(sentence, segmenter, progress, token).ConfigureAwait(false))
            {
                if (!accepted.Contains(hit.Lemma)) continue;
                // A partial parse in the middle of a longer word needs raw boundary verification below.
                var end = hit.Start + hit.Surface.Length;
                if (hit.Upos is not ("VERB" or "ADJ") &&
                    (end < sentence.Original.Length && char.IsLetterOrDigit(sentence.Original[end]) ||
                     hit.Start > 0 && char.IsLetterOrDigit(sentence.Original[hit.Start - 1]))) continue;
                hits.Add(hit with { Weight = 0, Reason = "全文补查 · " + hit.Reason });
            }
        }
    }

    public List<TermHit> CompleteMatches(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlyCollection<TermConcept> existing, CancellationToken token)
    {
        var aliases = Aliases(hits.Where(h => h.Weight > 0).ToList(), existing);
        var prior = existing.Select(t => t.CanonicalName).ToHashSet();
        var mapped = hits.Select(h => aliases.TryGetValue(h.Lemma, out var main)
            ? h with { Lemma = main, Alias = h.Lemma, Reason = h.Reason + "、明确别名", Reliability = .92 }
            : h).ToList();
        var seeds = mapped.Where(h => h.Lemma.Length >= 2 && h.Upos is not ("VERB" or "ADJ") &&
                (h.Weight >= .3 || prior.Contains(h.Lemma)))
            .GroupBy(h => h.Lemma).Select(g => g.MaxBy(h => h.Weight)!).ToDictionary(h => h.Lemma);
        var forms = seeds.Keys.Select(k => (Name: k, Main: k))
            .Concat(aliases.Where(a => seeds.ContainsKey(a.Value)).Select(a => (Name: a.Key, Main: a.Value)))
            .Select(x => (x.Name, x.Main, Key: Compact(x.Name))).Where(x => x.Key.Length >= 2)
            .GroupBy(x => x.Key).Where(g => g.Select(x => x.Main).Distinct().Count() == 1)
            .Select(g => g.First()).OrderByDescending(x => x.Key.Length).ToLookup(x => x.Key[0]);
        var bySentence = mapped.ToLookup(h => (h.Sentence.Page, h.Sentence.Id));
        var result = new List<TermHit>();
        foreach (var sentence in sentences)
        {
            token.ThrowIfCancellationRequested();
            var local = bySentence[(sentence.Page, sentence.Id)].ToList();
            string text = sentence.Original;
            for (int start = 0; start < text.Length; start++)
            {
                if (start > 0 && char.IsLetterOrDigit(text[start - 1])) continue;
                foreach (var form in forms[text[start]])
                {
                    int end = start;
                    foreach (char ch in form.Key)
                    {
                        while (end < text.Length && char.IsWhiteSpace(text[end])) end++;
                        if (end >= text.Length || text[end] != ch) { end = -1; break; }
                        end++;
                    }
                    if (end < 0) continue;
                    int tail = WordEnd(text, end);
                    if (!ParticleFits(form.Key, text[end..tail])) continue;
                    bool spaced = text[start..end] != form.Name;
                    if (spaced && form.Key.Length < 3 && !seeds[form.Main].Named && seeds[form.Main].Upos != "PROPN")
                        continue;
                    local.RemoveAll(h => h.Start >= start && h.Start < end && h.Lemma != form.Main &&
                        h.Start + h.Surface.Length <= tail && h.Start + h.Lemma.Length <= tail && !h.Named &&
                        !text.AsSpan(start, end - start).Contains(' ') && !ParticleFits(h.Lemma, text[(h.Start + h.Lemma.Length)..tail]));
                    int present = local.FindIndex(h => h.Start == start && h.Lemma == form.Main);
                    if (present >= 0 && local[present].Surface.Length < tail - start)
                        local[present] = local[present] with { Surface = text[start..tail] };
                    if (present < 0)
                    {
                        var seed = seeds[form.Main];
                        local.Add(new TermHit(sentence, start, text[start..tail], form.Main, null,
                            seed.Upos, seed.Kind, 0, spaced ? "原文 · OCR 空格归并" : "原文 · 完整词形与词界",
                            Alias: form.Name == form.Main ? null : form.Name, Reliability: spaced ? .76 : .91));
                    }
                    break;
                }
            }
            result.AddRange(local);
        }
        return result;
    }
}
