using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

public enum TermScanStage { Analyze, Reconcile, Review, Recheck, Match, Aggregate }

public sealed record TermScanProgress(TermScanStage Stage, int Completed = 0, int Total = 0,
    int Page = 0, int Batch = 0, int Batches = 0, int BatchSize = 0, int CacheHits = 0);

/// <summary>Evidence-driven terminology candidate discovery.</summary>
public static class TerminologyScanner
{
    public static string NormalizeKoreanSurface(string surface) => KoreanTerms.NormalizeKoreanSurface(surface);

    /// <summary>Extracts non-authoritative term candidates from a single completed AnalysisDocument.</summary>
    public static IReadOnlyList<TermConcept> ExtractFromAnalysis(AnalysisDocument document, int page, string sentenceId,
        string targetLanguageCode)
    {
        var sentence = new AgentSentence(sentenceId, page + 1, document.SourceText, document.SourceText,
            document.TargetText, [], true, false);
        var hits = document.Language == AnalysisLanguage.Korean
            ? KoreanTerms.Analyze(sentence, document.Morphemes.Where(m => m.Span is { Start: >= 0 } span &&
                span.End <= sentence.Original.Length).ToArray())
            : document.Tokens.Where(t => t.Upos is "NOUN" or "PROPN" && t.Lemma.Length >= 2)
                .Select(t => new TermHit(sentence, t.Span.Start, t.Surface, t.Lemma, t.Xpos, t.Upos,
                    TermKind.WorldConcept, t.Upos == "PROPN" ? .7 : .5, "NLP · " + (t.Xpos ?? t.Upos)));
        var terms = Aggregate(document.Language.Code(), new HashSet<int> { page + 1 }, [.. hits], []);
        var targets = document.TargetTokens.ToDictionary(t => t.Id);
        return terms.Select(term =>
        {
            var ids = document.Tokens.Where(t => term.Occurrences.Any(o =>
                t.Span.Start <= o.Start && o.Start < t.Span.End)).Select(t => t.Id).ToHashSet();
            string? aligned = document.TranslationAlignments.Where(a => a.SourceTokenIds.Any(ids.Contains))
                .Select(a => string.Concat(a.TargetTokenIds.Where(targets.ContainsKey).Select(id => targets[id].Surface)))
                .FirstOrDefault(t => !string.IsNullOrWhiteSpace(t));
            var dictionary = document.DictionaryCandidates.FirstOrDefault(c => c.TokenIds.Any(ids.Contains));
            return term with
            {
                Labels = aligned == null ? [] : [new TermLabel(targetLanguageCode, aligned, Notes: "来自当前句对齐候选（未锁定）")],
                Evidence = dictionary == null ? term.Evidence : [.. term.Evidence,
                    new("Dictionary", dictionary.Gloss, $"{dictionary.SourceName} · {dictionary.EntryId}")]
            };
        }).ToArray();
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

    public static async Task<IReadOnlyList<TermConcept>> ScanSentencesAsync(
        IReadOnlyList<AgentSentence> sentences, IReadOnlySet<int> pages, AnalysisLanguage language,
        IReadOnlyCollection<TermConcept> existing, ICjkNlpSegmenter segmenter,
        CancellationToken cancellation = default, IProgress<string>? progress = null, TermReviewService? review = null,
        IProgress<TermScanProgress>? scanProgress = null, bool fullCorpus = false)
    {
        ITermStrategy strategy = language switch
        {
            AnalysisLanguage.Korean => new KoreanTerms(),
            AnalysisLanguage.English => new EnglishTerms(),
            _ => new CjkTerms(language)
        };
        var observations = new List<TermHit>();
        int processed = 0;
        var inputs = sentences.Where(s => pages.Contains(s.Page) && !string.IsNullOrWhiteSpace(s.Original)).ToArray();
        long lastUpdate = Environment.TickCount64;
        foreach (var sentence in inputs)
        {
            cancellation.ThrowIfCancellationRequested();
            if (processed == 0 || Environment.TickCount64 - lastUpdate >= 100)
            {
                scanProgress?.Report(new(TermScanStage.Analyze, processed, inputs.Length, sentence.Page));
                lastUpdate = Environment.TickCount64;
            }
            observations.AddRange(await strategy.Extract(sentence, segmenter, progress, cancellation).ConfigureAwait(false));
            if (++processed % 50 == 0 && scanProgress == null)
                progress?.Report($"已分析 {processed} 句");
        }
        cancellation.ThrowIfCancellationRequested();
        if (processed > 0)
            scanProgress?.Report(new(TermScanStage.Analyze, processed, inputs.Length, inputs[^1].Page));
        scanProgress?.Report(new(TermScanStage.Reconcile));
        var hits = strategy.Reconcile(observations).ToList();
        if (review != null)
            hits = await review.ReviewAsync(hits, language.Code(), progress, cancellation, scanProgress).ConfigureAwait(false);
        cancellation.ThrowIfCancellationRequested();
        var prior = existing.Where(t => t.PrimaryForm.Language == language.Code()).ToArray();
        scanProgress?.Report(new(TermScanStage.Match));
        if (fullCorpus && strategy is KoreanTerms korean)
            await korean.AppendCorpusMorphology(hits, sentences, pages, segmenter, progress, scanProgress, cancellation)
                .ConfigureAwait(false);
        hits = strategy.CompleteMatches(hits, fullCorpus ? sentences : inputs, prior, cancellation);
        cancellation.ThrowIfCancellationRequested();
        scanProgress?.Report(new(TermScanStage.Aggregate));
        return Aggregate(language.Code(), pages, hits, existing, fullCorpus && strategy is KoreanTerms,
            review?.TargetLanguageCode);
    }

    private static IReadOnlyList<TermConcept> Aggregate(string language, IReadOnlySet<int> pages,
        IEnumerable<TermHit> hits, IReadOnlyCollection<TermConcept> existing, bool refreshed = false,
        string? suggestionLanguage = null)
    {
        var index = new Dictionary<string, TermConcept>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in existing.Where(t => t.PrimaryForm.Language.Equals(language, StringComparison.OrdinalIgnoreCase)))
        {
            index.TryAdd(term.CanonicalName, term);
        }

        foreach (var aliases in index.Values.ToArray().SelectMany(t => t.PrimaryForm.SafeAliases.Select(a => (a, t)))
            .GroupBy(x => x.a, StringComparer.OrdinalIgnoreCase))
            if (aliases.DistinctBy(x => x.t.Id).Count() == 1)
                index.TryAdd(aliases.Key, aliases.First().t);

        var result = new List<TermConcept>();
        var now = DateTimeOffset.UtcNow;
        var matched = new HashSet<string>();
        foreach (var group in hits.GroupBy(h => index.TryGetValue(h.Lemma, out var t) ? t.CanonicalName : h.Lemma,
                     StringComparer.OrdinalIgnoreCase))
        {
            index.TryGetValue(group.Key, out var prior);
            if (prior?.Status is TermStatus.Rejected or TermStatus.Deprecated)
                continue;
            if (prior != null) matched.Add(prior.Id);
            var matches = group.GroupBy(h => (h.Sentence.Page, h.Sentence.Id, h.Start))
                .Select(g => g.MaxBy(h => h.Weight)!).OrderBy(h => h.Sentence.Page).ThenBy(h => h.Sentence.Id).ThenBy(h => h.Start).ToArray();
            var best = matches.MaxBy(h => h.Weight)!;
            string? suggested = null;
            if (!string.IsNullOrWhiteSpace(suggestionLanguage))
            {
                var suggestionHit = matches.Where(h => !string.IsNullOrWhiteSpace(h.SuggestedTranslation))
                    .OrderByDescending(h => h.Weight).FirstOrDefault();
                if (suggestionHit?.SuggestedTranslation is { } candidateSuggestion)
                {
                    string trimmed = candidateSuggestion.Trim();
                    if (trimmed.Length > 0)
                        suggested = trimmed;
                }
            }
            int spread = matches.Select(h => h.Sentence.Page).Distinct().Count();
            int contexts = matches.Select(h => (h.Sentence.Page, h.Sentence.Id)).Distinct().Count();
            // Repetition strengthens independent lexical/contextual evidence, but cannot qualify a weak item alone.
            double eligibility = Math.Round(Math.Min(.99, best.Weight +
                Math.Min(.12, .045 * Math.Log2(matches.Length)) + Math.Min(.09, .04 * (spread - 1)) +
                (contexts > 1 ? .05 : 0)), 3);
            if (prior is null && eligibility < .50)
                continue;

            double local = best.LocalWeight ?? best.Weight;
            double validity = Math.Clamp(.20 + .70 * local + (best.LocalWeight.HasValue ? .11 : 0)
                + Math.Min(.08, .025 * Math.Log2(contexts)), .05, .97);
            double identity = best.Named ? .93 : best.Alias != null ? .76 : best.Oov ? .59 :
                best.Upos == "PROPN" || best.Identity != null ? .82 : .63;
            if (spread > 1) identity += .03;
            if (matches.Any(m => m.Alias != null)) identity = Math.Min(identity, .78);
            double matching = matches.Average(h => h.Reliability * (h.Sentence.Disagreement ? .84 : .97));
            string role = best.Identity ?? (best.Kind == TermKind.RoleTitle ? "固定称谓" :
                best.Kind is TermKind.Person or TermKind.Place or TermKind.Organization || best.Upos == "PROPN" ? "正式专名" :
                best.Kind == TermKind.WorldConcept && best.Weight >= .5 ? "世界观概念" : "普通词汇");
            var assessment = new TermAssessment(Math.Round(validity, 3), Math.Round(identity, 3), Math.Round(matching, 3), role);
            double confidence = Math.Round(validity * .6 + identity * .22 + matching * .18, 3);

            var occurrences = SampleContexts((prior?.Occurrences ?? [])
                .Where(o => !refreshed && (!pages.Contains(o.Page + 1) || (o.Start == null &&
                    !matches.Any(h => h.Sentence.Page == o.Page + 1 && h.Sentence.Id == o.SentenceId))))
                .Concat(matches.Select(h => new TermOccurrence(h.Sentence.Page - 1, h.Sentence.Id,
                    h.Sentence.Original, h.Sentence.Translation)
                    { Start = h.Start, Surface = h.Surface, NativePos = h.Native, Basis = h.Reason }))
                .OrderBy(o => o.Page)).ToArray();
            string[] variants = [.. matches.Select(h => h.Surface).Where(s => s != group.Key)
                .Concat(prior?.PrimaryForm.SafeVariants ?? []).Distinct(StringComparer.OrdinalIgnoreCase)];
            string[] aliases = [.. matches.Select(h => h.Alias).OfType<string>().Concat(prior?.PrimaryForm.SafeAliases ?? [])
                .Where(a => a != group.Key).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal)];
            var form = new TermForm(language, group.Key, group.Key, best.Native, best.Upos,
                Aliases: aliases.Length == 0 ? null : aliases, Variants: variants);
            var evidence = new TermEvidence("Scanner", best.Reason,
                $"{best.Native ?? best.Upos} · 本次 {matches.Length} 处 · {spread} 页 · {confidence:P0}") { Assessment = assessment };
            if (prior is null)
            {
                TermLabel[] initialLabels = suggestionLanguage is not null && suggested is not null
                    ? [new TermLabel(suggestionLanguage, suggested, IsLocked: false, Notes: "AI 审校建议（待确认）")]
                    : [];
                result.Add(new TermConcept("term-" + Guid.NewGuid().ToString("N")[..12], best.Kind,
                    TermStatus.Candidate, form, initialLabels, occurrences, [evidence], [], new GlossaryRule(), "", now, now)
                    { Confidence = confidence });
                continue;
            }
            bool unattended = prior.IsUnreviewedScan;
            bool legacy = unattended && prior.PrimaryForm.NativePos == null &&
                prior.Reviews.Length == 0 && prior.Evidence.Any(e => e.Source == "Rule");
            TermLabel[] labels = prior.Labels;
            bool addedSuggestion = false;
            if (unattended && suggestionLanguage is not null && suggested is not null &&
                !prior.Labels.Any(l => l.Language.Equals(suggestionLanguage, StringComparison.OrdinalIgnoreCase)))
            {
                labels = [.. prior.Labels,
                    new TermLabel(suggestionLanguage, suggested, IsLocked: false, Notes: "AI 审校建议（待确认）")];
                addedSuggestion = true;
            }
            TermEvidence[] reasons = [.. prior.Evidence.Where(e => e.Source != "Scanner" &&
                !(legacy && e.Source == "Rule")), evidence];
            if (occurrences.SequenceEqual(prior.Occurrences) && reasons.SequenceEqual(prior.Evidence) &&
                !addedSuggestion &&
                (!unattended || prior.PrimaryForm.Surface == form.Surface && prior.PrimaryForm.SafeAliases.SequenceEqual(aliases)))
                continue;
            result.Add(prior with
            {
                PrimaryForm = unattended ? form :
                    prior.PrimaryForm with { Variants = variants },
                Kind = legacy || unattended && best.Weight >= .72 ? best.Kind : prior.Kind,
                Labels = labels,
                Occurrences = occurrences, Evidence = reasons, Confidence = confidence, UpdatedAt = now
            });
        }
        // An edited sentence may have lost the last match. Keep the reviewed entry itself.
        foreach (var prior in index.Values.DistinctBy(t => t.Id).ExceptBy(matched, t => t.Id))
        {
            if (prior.Status is TermStatus.Rejected or TermStatus.Deprecated)
                continue;
            var kept = prior.Occurrences.Where(o => o.Start == null || !pages.Contains(o.Page + 1)).ToArray();
            if (kept.Length != prior.Occurrences.Length)
                result.Add(prior with { Occurrences = kept, UpdatedAt = now, Confidence = null,
                    Evidence = prior.Evidence.Where(e => e.Source != "Scanner").ToArray() });
        }
        return result.OrderByDescending(t => t.Confidence).ToArray();
    }

    // Retain every position but store at most one full context per sentence and twelve per term.
    private static IEnumerable<TermOccurrence> SampleContexts(IEnumerable<TermOccurrence> ordered)
    {
        var sampled = new HashSet<(int, string)>();
        foreach (var item in ordered)
        {
            if (item.Start == null || item.Excerpt.Length == 0 ||
                sampled.Count < 12 && sampled.Add((item.Page, item.SentenceId)))
                yield return item;
            else
                yield return item with { Excerpt = "", TranslationExcerpt = null };
        }
    }
}
