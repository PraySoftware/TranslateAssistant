using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public IReadOnlyList<TermConcept> GetTerms()
    {
        lock (gate)
        {
            if (State.Terminology is not { Count: > 0 } terms)
                return [];
            return
            [
                .. terms.Values
                    .OrderBy(term => term.Status switch
                    {
                        TermStatus.Locked => 0,
                        TermStatus.Accepted => 1,
                        TermStatus.Candidate => 2,
                        TermStatus.NeedsContext => 3,
                        TermStatus.Rejected => 4,
                        _ => 5
                    })
                    .ThenByDescending(term => term.Confidence)
                    .ThenBy(term => term.CanonicalName, StringComparer.OrdinalIgnoreCase)
            ];
        }
    }

    public TermConcept? FindTermMatch(string surfaceOrLemma, string? sourceLanguage = null)
    {
        if (string.IsNullOrWhiteSpace(surfaceOrLemma))
            return null;
        string normalized = TerminologyScanner.NormalizeKoreanSurface(surfaceOrLemma);
        lock (gate)
        {
            if (State.Terminology is not { Count: > 0 } terms)
                return null;
            return terms.Values
                .Where(term => term.Status != TermStatus.Deprecated
                    && (sourceLanguage is null || term.PrimaryForm.Language.Equals(sourceLanguage, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(term => term.CanonicalName.Equals(surfaceOrLemma, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(term => term.IsConfirmed)
                .FirstOrDefault(term => MatchesForm(term, surfaceOrLemma) || MatchesForm(term, normalized));
        }

        static bool MatchesForm(TermConcept term, string form) =>
            string.Equals(term.CanonicalName, form, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(term.PrimaryForm.Surface, form, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(term.PrimaryForm.Lemma, form, StringComparison.OrdinalIgnoreCase) ||
            term.PrimaryForm.SafeAliases.Any(alias => string.Equals(alias, form, StringComparison.OrdinalIgnoreCase)) ||
            term.PrimaryForm.SafeVariants.Any(variant => string.Equals(variant, form, StringComparison.OrdinalIgnoreCase));
    }

    public void UpsertTerm(TermConcept term)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Dictionary<string, TermConcept> map = State.Terminology is { } existing
                ? new(existing, StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
            map[term.Id] = term with { UpdatedAt = DateTimeOffset.UtcNow };
            ApplyTerminology(map);
        }
    }

    public int UpsertTerms(IEnumerable<TermConcept> incoming)
    {
        int changed = 0;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Dictionary<string, TermConcept> map = State.Terminology is { } existing
                ? new(existing, StringComparer.Ordinal)
                : new(StringComparer.Ordinal);
            foreach (TermConcept term in incoming)
            {
                if (string.IsNullOrWhiteSpace(term.Id) || string.IsNullOrWhiteSpace(term.PrimaryForm.Surface))
                    continue;
                map[term.Id] = term;
                changed++;
            }
            if (changed > 0)
                ApplyTerminology(map);
        }
        return changed;
    }

    public int ApplyTermScan(IReadOnlyList<TermConcept> before, IReadOnlyList<TermConcept> discovered, bool reconcileDuplicates = false)
    {
        lock (gate)
        {
            // A scan runs in the background. Never restore deleted terms or replace a newer manual edit.
            var original = before.ToDictionary(t => t.Id);
            var current = State.Terminology;
            var updates = discovered.Where(t => ReferenceEquals(
                original.GetValueOrDefault(t.Id), current?.GetValueOrDefault(t.Id))).ToArray();
            if (!reconcileDuplicates || current == null || updates.Length == 0)
                return UpsertTerms(updates);

            // Only retire untouched, scanner-created fragments when one replacement accounts
            // for every old offset. Never resolve an ambiguous spelling by edit distance.
            var merged = new Dictionary<string, TermConcept>(current, StringComparer.Ordinal);
            foreach (var update in updates)
                merged[update.Id] = update;
            var replacements = updates.Where(t => t.PrimaryForm.Language == "ko" && t.Occurrences.Length > 0)
                .SelectMany(t => t.Occurrences.Select(o => (o.Page, o.SentenceId, o.Start, Term: t)))
                .ToLookup(x => (x.Page, x.SentenceId, x.Start), x => x.Term);
            foreach (var old in before)
            {
                if (old.PrimaryForm.Language != "ko" || !old.IsUnreviewedScan ||
                    old.PrimaryForm.SafeAliases.Length != 0 || old.Occurrences.Length == 0 ||
                    !ReferenceEquals(current.GetValueOrDefault(old.Id), old) ||
                    merged[old.Id].Occurrences.Length > 0 || old.Occurrences.Any(o => o.Start == null))
                    continue;
                var covering = old.Occurrences.Select(o => replacements[(o.Page, o.SentenceId, o.Start)].ToHashSet())
                    .Aggregate((a, b) => { a.IntersectWith(b); return a; });
                // OCR corrections can change sentence IDs. For an explicit alias require
                // the same original spelling and page, and a unique destination.
                if (covering.Count == 0)
                    covering = updates.Where(t => t.PrimaryForm.SafeAliases.Contains(old.CanonicalName) &&
                        old.Occurrences.All(o => t.Occurrences.Any(n => n.Page == o.Page &&
                            n.Surface == o.Surface && n.Surface == old.CanonicalName))).ToHashSet();
                if (covering.Count == 1 && KoreanTerms.IsCoveredVariant(old, covering.Single()))
                    merged.Remove(old.Id);
            }
            ApplyTerminology(merged);
            return updates.Length;
        }
    }

    public bool DeleteTerm(string id) => DeleteTerms([id]) != 0;

    public int DeleteTerms(IEnumerable<string> ids)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State.Terminology is not { } existing)
                return 0;
            Dictionary<string, TermConcept> map = new(existing, StringComparer.Ordinal);
            foreach (string id in ids)
                map.Remove(id);
            int removed = existing.Count - map.Count;
            if (removed > 0)
                ApplyTerminology(map.Count > 0 ? map : null);
            return removed;
        }
    }

    public TermConcept? MergeTerms(string keepId, string mergeId)
    {
        if (keepId == mergeId)
            return null;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State.Terminology is not { } existing ||
                !existing.TryGetValue(keepId, out TermConcept? keep) ||
                !existing.TryGetValue(mergeId, out TermConcept? other))
                return null;

            string main = KoreanTerms.MergeName(keep, other);
            string alternate = other.CanonicalName;
            string[] mergedAliases =
            [
                .. keep.PrimaryForm.SafeAliases
                    .Append(alternate)
                    .Concat(other.PrimaryForm.SafeAliases)
                    .Where(s => !string.IsNullOrWhiteSpace(s) &&
                        !string.Equals(s, main, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
            ];
            TermOccurrence[] mergedOccs =
            [
                .. keep.Occurrences
                    .Concat(other.Occurrences.Where(o => keep.Occurrences.All(k => k.Page != o.Page || k.SentenceId != o.SentenceId || k.Start != o.Start)))
                    .OrderBy(o => o.Page)
            ];
            TermEvidence[] mergedEvidence =
            [
                .. keep.Evidence,
                .. other.Evidence,
                new TermEvidence("User", $"已合并概念「{other.PrimaryForm.Surface}」（{other.Id}）作为别名")
            ];
            var labels = keep.Labels.ToList();
            foreach (TermLabel label in other.Labels)
            {
                int index = labels.FindIndex(l => l.Language.Equals(label.Language, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    labels.Add(label with { IsLocked = keep.Status == TermStatus.Locked });
                else
                {
                    TermLabel preferred = labels[index];
                    labels[index] = preferred with
                    {
                        AlternativeLabels = [.. preferred.SafeAlternatives.Concat(label.SafeAlternatives)
                            .Append(label.PreferredLabel).Where(text => text != preferred.PreferredLabel).Distinct()]
                    };
                }
            }
            TermConcept combined = keep with
            {
                Labels = [.. labels],
                PrimaryForm = keep.PrimaryForm with { Surface = main, Lemma = main, Aliases = mergedAliases,
                    Variants = [.. keep.PrimaryForm.SafeVariants.Concat(other.PrimaryForm.SafeVariants)
                        .Append(keep.PrimaryForm.Surface).Append(other.PrimaryForm.Surface).Where(x => x != main).Distinct()] },
                Occurrences = mergedOccs,
                Evidence = mergedEvidence,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            Dictionary<string, TermConcept> map = new(existing, StringComparer.Ordinal);
            map.Remove(mergeId);
            map[keepId] = combined;
            ApplyTerminology(map);
            return combined;
        }
    }

    private void ApplyTerminology(Dictionary<string, TermConcept>? terms)
    {
        var before = State.Terminology;
        RecordUndo(ProjectUndoKind.Terminology, () => State = State with { Terminology = before });
        State = State with { Terminology = terms };
        revision++;
    }

    /// <summary>Resolves a display target language (e.g. "简体中文") or ISO code into a normalized code.</summary>
    public static string ResolveTargetLanguageCode(string? targetLanguage)
    {
        string value = targetLanguage?.Trim().ToLowerInvariant() ?? "";
        if (value is "ja" or "japanese" or "にほんご" || value.StartsWith("ja-") || value.Contains("일본") || value.Contains('日'))
            return "ja";
        if (value is "en" or "english" || value.StartsWith("en-") || value.StartsWith("english ") || value.Contains("영어") || value.Contains('英'))
            return "en";
        if (value is "ko" or "korean" || value.StartsWith("ko-") || value.Contains("한국") || value.Contains('韓') || value.Contains('韩'))
            return "ko";
        if (value.Length == 0 || value is "zh" or "chinese" || value.StartsWith("zh-") || value.Contains('中') || value.Contains("중국"))
            return "zh";
        return value;
    }

    /// <summary>Returns confirmed/locked project terms formatted for DeepSeek / Pi Agent translation assistance.</summary>
    public IReadOnlyList<AssistantGlossaryTerm> GetActiveAssistantGlossary(
        string? targetLanguage,
        string? focusText = null,
        int maxCount = 60,
        string? contextText = null,
        int? maxUnmatchedCount = null)
    {
        string code = ResolveTargetLanguageCode(targetLanguage);
        string focus = focusText ?? "";
        string context = contextText ?? "";
        int limit = Math.Clamp(maxCount, 1, 200);
        int unmatchedLimit = maxUnmatchedCount.HasValue ? Math.Max(0, maxUnmatchedCount.Value) : limit;

        var ranked = GetTerms()
            .Where(term => term.IsConfirmed)
            .Select(term => (
                Term: term,
                MatchTier: ComputeMatchTier(term, focus, context),
                Translation: term.PreferredTranslation(code) ?? ""))
            .Where(item => !string.IsNullOrWhiteSpace(item.Translation) || !string.IsNullOrWhiteSpace(item.Term.Definition))
            .OrderByDescending(item => item.MatchTier)
            .ThenByDescending(item => item.Term.Status == TermStatus.Locked)
            .ThenByDescending(item => item.Term.Frequency)
            .ThenBy(item => item.Term.CanonicalName, StringComparer.OrdinalIgnoreCase);

        var selected = new List<AssistantGlossaryTerm>(Math.Min(limit, 64));
        int unmatchedAdded = 0;
        foreach (var item in ranked)
        {
            if (selected.Count >= limit)
                break;
            if (item.MatchTier == 0)
            {
                if (unmatchedAdded >= unmatchedLimit)
                    continue;
                unmatchedAdded++;
            }
            selected.Add(new AssistantGlossaryTerm(
                item.Term.CanonicalName,
                item.Translation,
                item.Term.Category,
                item.Term.Status == TermStatus.Locked,
                string.IsNullOrWhiteSpace(item.Term.Definition) ? null : item.Term.Definition.Trim(),
                item.Term.PrimaryForm.SafeAliases.Length > 0 ? item.Term.PrimaryForm.SafeAliases : null));
        }
        return selected;

        static int ComputeMatchTier(TermConcept term, string focusText, string contextText)
        {
            if (focusText.Length > 0 && MatchesFocus(term, focusText))
                return 2;
            if (contextText.Length > 0 && MatchesFocus(term, contextText))
                return 1;
            return 0;
        }

        static bool MatchesFocus(TermConcept term, string text)
        {
            if (ContainsTerm(text, term.PrimaryForm.Surface))
                return true;
            if (!string.IsNullOrWhiteSpace(term.PrimaryForm.Lemma) &&
                ContainsTerm(text, term.PrimaryForm.Lemma))
                return true;
            if (term.PrimaryForm.SafeAliases.Any(alias =>
                    !string.IsNullOrWhiteSpace(alias) && ContainsTerm(text, alias)))
                return true;
            return term.PrimaryForm.SafeVariants.Any(variant =>
                !string.IsNullOrWhiteSpace(variant) && ContainsTerm(text, variant));
        }
    }

    internal static bool ContainsTerm(string text, string needle)
    {
        if (string.IsNullOrWhiteSpace(needle) || string.IsNullOrEmpty(text))
            return false;
        bool requiresAsciiBoundary = true;
        foreach (char c in needle)
        {
            if (c <= 0x7F)
                continue;
            requiresAsciiBoundary = false;
            break;
        }
        if (!requiresAsciiBoundary &&
            (IsAsciiLetterOrDigit(needle[0]) || IsAsciiLetterOrDigit(needle[^1])))
            requiresAsciiBoundary = true;
        if (!requiresAsciiBoundary)
            return text.Contains(needle, StringComparison.OrdinalIgnoreCase);
        int index = 0;
        while (index <= text.Length - needle.Length)
        {
            int found = text.IndexOf(needle, index, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
                return false;
            int end = found + needle.Length;
            bool left = found == 0 || !IsAsciiLetterOrDigit(text[found - 1]);
            bool right = end >= text.Length || !IsAsciiLetterOrDigit(text[end]);
            if (left && right)
                return true;
            index = found + 1;
        }
        return false;
    }

    private static bool IsAsciiLetterOrDigit(char c) =>
        c is >= '0' and <= '9' or >= 'A' and <= 'Z' or >= 'a' and <= 'z';

    /// <summary>Returns confirmed/locked project terms for terminology-aware analysis.</summary>
    public IReadOnlyList<AnalysisTermHint> GetActiveAnalysisTermHints(string targetLanguageCode, string? sourceLanguage = null)
    {
        string code = ResolveTargetLanguageCode(targetLanguageCode);
        return
        [
            .. GetTerms()
                .Where(term => term.IsConfirmed)
                .Where(term => sourceLanguage is null || term.PrimaryForm.Language.Equals(sourceLanguage, StringComparison.OrdinalIgnoreCase))
                .Select(term => new AnalysisTermHint(
                    term.Id,
                    term.CanonicalName,
                    term.PreferredTranslation(code),
                    term.Category,
                    term.Status == TermStatus.Locked,
                    string.IsNullOrWhiteSpace(term.Definition) ? null : term.Definition.Trim(),
                    term.PrimaryForm.SafeAliases.Length > 0 ? term.PrimaryForm.SafeAliases : null))
        ];
    }

    /// <summary>Returns Korean terms explicitly approved by the translator for Kiwi user dictionary injection.</summary>
    public IReadOnlyList<string> GetKiwiUserWords()
    {
        return
        [
            .. GetTerms()
                .Where(term => term.IsConfirmed && term.Rule.SyncToKiwiUserDict &&
                    string.Equals(term.PrimaryForm.Language, "ko", StringComparison.OrdinalIgnoreCase))
                .Select(term => term.CanonicalName)
                .Where(word => !string.IsNullOrWhiteSpace(word))
                .Distinct(StringComparer.Ordinal)
        ];
    }

    public byte[] ExportTerminologyJson()
    {
        TermConcept[] all = [.. GetTerms()];
        var bundle = new TerminologyExportBundle("2.0", State.OriginalName, DateTimeOffset.UtcNow, all);
        return JsonSerializer.SerializeToUtf8Bytes(bundle, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    }

    public int ImportTerminologyJson(byte[] bytes)
    {
        TerminologyExportBundle? bundle = JsonSerializer.Deserialize<TerminologyExportBundle>(bytes,
            new JsonSerializerOptions(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true });
        if (bundle?.Entries is not { Length: > 0 })
            return 0;
        return UpsertTerms(bundle.Entries);
    }

    public byte[] ExportTerminologyDelimited(char delimiter) =>
        TerminologyDelimitedCodec.Export(GetTerms(), delimiter);

    public int ImportTerminologyDelimited(
        byte[] bytes,
        char delimiter,
        string defaultSourceLanguage = "ko",
        string defaultTargetLanguage = "zh")
    {
        IReadOnlyList<TermConcept> imported = TerminologyDelimitedCodec.Import(
            bytes, delimiter, GetTerms(), defaultSourceLanguage, defaultTargetLanguage);
        return UpsertTerms(imported);
    }
}
