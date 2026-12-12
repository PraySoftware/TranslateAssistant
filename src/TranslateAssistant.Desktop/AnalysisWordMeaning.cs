using TranslateAssistant.Core.Analysis;

namespace TranslateAssistant.Desktop;

internal enum MeaningSource { Locked, Context, Ambiguous, Phrase, Selected, Candidate, Morpheme }

internal sealed record AnalysisWordMeaning(string Text, MeaningSource Source)
{
    // All three collections belong to the selected token. Never borrow a sense from another word.
    internal static AnalysisWordMeaning? Choose(AnalysisLexicalUnit[] units,
        AnalysisDictionaryCandidate[] candidates, AnalysisMorpheme[] morphemes, string? lockedSense)
    {
        var chinese = candidates.Where(c => c.MeaningLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(c.Gloss)).ToArray();
        if (lockedSense is not null && chinese.FirstOrDefault(c => c.SenseId == lockedSense) is { } locked)
            return new(locked.Gloss.Trim(), MeaningSource.Locked);

        // Explanations are requested in Chinese, but local analysis may copy a foreign dictionary gloss.
        var context = units.Where(u => u.State != AnalysisLexicalState.Unresolved && HasHan(u.ContextualMeaning))
            .MinBy(u => u.TokenIds.Length);
        if (context is not null)
            return new(context.ContextualMeaning.Trim(), context.State == AnalysisLexicalState.Ambiguous
                ? MeaningSource.Ambiguous : context.TokenIds.Length > 1 ? MeaningSource.Phrase : MeaningSource.Context);

        if (chinese.FirstOrDefault(c => units.Any(u => u.SelectedSenseIds.Contains(c.SenseId))) is { } selected)
            return new(selected.Gloss.Trim(), MeaningSource.Selected);
        if (chinese.Length > 0)
            return new(chinese[0].Gloss.Trim(), MeaningSource.Candidate);

        string parts = string.Join(" · ", morphemes.Where(m => HasHan(m.Meaning)).Select(m => m.Meaning.Trim()));
        return parts.Length == 0 ? null : new(parts, MeaningSource.Morpheme);
    }

    private static bool HasHan(string? text) =>
        text?.Any(c => c is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff') == true;
}
