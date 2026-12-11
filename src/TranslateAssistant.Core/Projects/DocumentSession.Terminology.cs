using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public IReadOnlyList<TermConcept> GetTerms(int? maxPage = null)
    {
        lock (gate)
        {
            if (State.Terminology is not { Count: > 0 } terms)
                return [];
            return
            [
                .. terms.Values
                    .Where(term => term.IsVisibleAt(maxPage))
                    .OrderBy(term => term.Status switch
                    {
                        TermStatus.Locked => 0,
                        TermStatus.Accepted => 1,
                        TermStatus.Candidate => 2,
                        TermStatus.NeedsContext => 3,
                        TermStatus.Rejected => 4,
                        _ => 5
                    })
                    .ThenBy(term => term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface, StringComparer.OrdinalIgnoreCase)
            ];
        }
    }

    public TermConcept? FindTermMatch(string surfaceOrLemma, int? maxPage = null)
    {
        if (string.IsNullOrWhiteSpace(surfaceOrLemma))
            return null;
        string normalized = TerminologyScanner.NormalizeKoreanSurface(surfaceOrLemma);
        lock (gate)
        {
            if (State.Terminology is not { Count: > 0 } terms)
                return null;
            return terms.Values
                .Where(term => term.Status != TermStatus.Deprecated && term.IsVisibleAt(maxPage))
                .OrderByDescending(term => term.IsConfirmed)
                .FirstOrDefault(term => MatchesForm(term, surfaceOrLemma) || MatchesForm(term, normalized));
        }

        static bool MatchesForm(TermConcept term, string form) =>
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

    public bool DeleteTerm(string id)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State.Terminology is not { } existing || !existing.ContainsKey(id))
                return false;
            Dictionary<string, TermConcept> map = new(existing, StringComparer.Ordinal);
            map.Remove(id);
            ApplyTerminology(map.Count > 0 ? map : null);
            return true;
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

            string[] mergedAliases =
            [
                .. keep.PrimaryForm.SafeAliases
                    .Append(other.PrimaryForm.Surface)
                    .Append(other.PrimaryForm.Lemma ?? "")
                    .Concat(other.PrimaryForm.SafeAliases)
                    .Where(s => !string.IsNullOrWhiteSpace(s) &&
                        !string.Equals(s, keep.PrimaryForm.Surface, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(s, keep.PrimaryForm.Lemma, StringComparison.OrdinalIgnoreCase))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
            ];
            TermOccurrence[] mergedOccs =
            [
                .. keep.Occurrences
                    .Concat(other.Occurrences.Where(o => keep.Occurrences.All(k => k.SentenceId != o.SentenceId)))
                    .OrderBy(o => o.Page)
            ];
            TermEvidence[] mergedEvidence =
            [
                .. keep.Evidence,
                .. other.Evidence,
                new TermEvidence("User", $"已合并概念「{other.PrimaryForm.Surface}」（{other.Id}）作为别名")
            ];
            TermConcept combined = keep with
            {
                PrimaryForm = keep.PrimaryForm with { Aliases = mergedAliases },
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
        string value = targetLanguage?.Trim() ?? "";
        if (value.Equals("ja", StringComparison.OrdinalIgnoreCase) || value.Contains('日'))
            return "ja";
        if (value.Equals("en", StringComparison.OrdinalIgnoreCase) || value.Contains('英'))
            return "en";
        if (value.Equals("ko", StringComparison.OrdinalIgnoreCase) || value.Contains('韩'))
            return "ko";
        return "zh";
    }

    /// <summary>Returns confirmed/locked project terms formatted for DeepSeek / Pi Agent translation assistance.</summary>
    public IReadOnlyList<AssistantGlossaryTerm> GetActiveAssistantGlossary(
        int currentPage,
        string? targetLanguage,
        string? focusText = null,
        bool spoilerSafe = true,
        int maxCount = 60)
    {
        string code = ResolveTargetLanguageCode(targetLanguage);
        int? maxPage = spoilerSafe ? currentPage : null;
        string focus = focusText ?? "";
        return
        [
            .. GetTerms(maxPage)
                .Where(term => term.IsConfirmed)
                .Select(term => (
                    Term: term,
                    Matched: focus.Length > 0 && MatchesFocus(term, focus),
                    Translation: term.PreferredTranslation(code) ?? ""))
                .Where(item => !string.IsNullOrWhiteSpace(item.Translation) || !string.IsNullOrWhiteSpace(item.Term.Definition))
                .OrderByDescending(item => item.Matched)
                .ThenByDescending(item => item.Term.Status == TermStatus.Locked)
                .ThenBy(item => item.Term.PrimaryForm.Lemma ?? item.Term.PrimaryForm.Surface, StringComparer.OrdinalIgnoreCase)
                .Take(Math.Clamp(maxCount, 1, 200))
                .Select(item => new AssistantGlossaryTerm(
                    item.Term.PrimaryForm.Lemma ?? item.Term.PrimaryForm.Surface,
                    item.Translation,
                    TermDisplay.KindLabel(item.Term.Kind),
                    item.Term.Status == TermStatus.Locked,
                    string.IsNullOrWhiteSpace(item.Term.Definition) ? null : item.Term.Definition.Trim(),
                    item.Term.PrimaryForm.SafeAliases.Length > 0 ? item.Term.PrimaryForm.SafeAliases : null))
        ];

        static bool MatchesFocus(TermConcept term, string text)
        {
            if (text.Contains(term.PrimaryForm.Surface, StringComparison.OrdinalIgnoreCase))
                return true;
            if (!string.IsNullOrWhiteSpace(term.PrimaryForm.Lemma) &&
                text.Contains(term.PrimaryForm.Lemma, StringComparison.OrdinalIgnoreCase))
                return true;
            return term.PrimaryForm.SafeAliases.Any(alias =>
                !string.IsNullOrWhiteSpace(alias) && text.Contains(alias, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Returns confirmed/locked project terms visible up to currentPage for terminology-aware analysis.</summary>
    public IReadOnlyList<AnalysisTermHint> GetActiveAnalysisTermHints(int currentPage, string targetLanguageCode, bool spoilerSafe = true)
    {
        string code = ResolveTargetLanguageCode(targetLanguageCode);
        int? maxPage = spoilerSafe ? currentPage : null;
        return
        [
            .. GetTerms(maxPage)
                .Where(term => term.IsConfirmed)
                .Select(term => new AnalysisTermHint(
                    term.Id,
                    term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface,
                    term.PreferredTranslation(code),
                    TermDisplay.KindLabel(term.Kind),
                    term.Status == TermStatus.Locked,
                    string.IsNullOrWhiteSpace(term.Definition) ? null : term.Definition.Trim(),
                    term.PrimaryForm.SafeAliases.Length > 0 ? term.PrimaryForm.SafeAliases : null))
        ];
    }

    /// <summary>Returns Korean terms explicitly approved by the translator for Kiwi user dictionary injection.</summary>
    public IReadOnlyList<string> GetKiwiUserWords(int currentPage, bool spoilerSafe = true)
    {
        int? maxPage = spoilerSafe ? currentPage : null;
        return
        [
            .. GetTerms(maxPage)
                .Where(term => term.IsConfirmed && term.Rule.SyncToKiwiUserDict &&
                    string.Equals(term.PrimaryForm.Language, "ko", StringComparison.OrdinalIgnoreCase))
                .Select(term => term.PrimaryForm.Lemma ?? term.PrimaryForm.Surface)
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
}
