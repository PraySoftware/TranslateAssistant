using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public bool SetTranslationDraft(SentenceOutlineEntry entry, string? draft, Guid? undoOperation = null)
    {
        string? normalized = string.IsNullOrWhiteSpace(draft) ? null : draft.Trim();
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EditMatch[] matches = FindSentenceEdits(entry);
            SentenceEdit? prior = ReadSentenceEdit(entry, matches);
            if (prior?.TranslationDraft == normalized)
                return false;

            EditMatch? exact = ReviewMatch(matches);
            EditMatch? existing = exact ?? matches.FirstOrDefault(match => match.WholeSentence && !HasReview(match.Edit));
            string? originalText = prior?.OriginalText == entry.Text ? null : prior?.OriginalText;
            string? translation = string.IsNullOrEmpty(prior?.Translation) ? null : prior?.Translation;
            bool originalConfirmed = prior?.OriginalConfirmed == true;
            SentenceEdit changed = EmptySentenceEdit(entry) with
            {
                OriginalText = originalText,
                Translation = translation,
                OriginalConfirmed = originalConfirmed,
                IsDeleted = exact?.Edit.IsDeleted == true,
                Tags = exact?.Edit.Tags,
                TranslationDraft = normalized
            };
            bool keep = originalText is not null || translation is not null || normalized is not null ||
                HasReview(changed) || matches.Any(match => match.Key != existing?.Key);
            GroupUndo(ProjectUndoKind.Sentence, () =>
                WriteSentenceEdit(entry, existing?.Key, keep ? changed : null, ProjectUndoKind.Sentence), undoOperation);
            return true;
        }
    }

    public int ClearTranslationDrafts(IReadOnlySet<int>? pages = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State.SentenceEdits is not { Count: > 0 } edits)
                return 0;
            string[] keys =
            [
                .. edits.Where(pair => !string.IsNullOrWhiteSpace(pair.Value.TranslationDraft) &&
                    (pages is null || pages.Contains(pair.Value.Page))).Select(pair => pair.Key)
            ];
            if (keys.Length == 0)
                return 0;

            GroupUndo(ProjectUndoKind.Sentence, () =>
            {
                Dictionary<string, SentenceEdit> current = State.SentenceEdits ?? new(StringComparer.Ordinal);
                bool changed = false;
                foreach (string key in keys)
                {
                    if (!current.TryGetValue(key, out SentenceEdit? prior) ||
                        string.IsNullOrWhiteSpace(prior.TranslationDraft))
                        continue;
                    SentenceEdit updated = prior with { TranslationDraft = null };
                    string capturedKey = key;
                    SentenceEdit capturedPrior = prior;
                    RecordUndo(ProjectUndoKind.Sentence, () =>
                    {
                        Dictionary<string, SentenceEdit> restored = State.SentenceEdits ?? new(StringComparer.Ordinal);
                        RestoreItem(restored, capturedKey, capturedPrior);
                        State = State with { SentenceEdits = restored };
                    });
                    bool keep = updated.OriginalText is not null || updated.Translation is not null ||
                        HasReview(updated) || updated.ReviewOnly;
                    if (keep)
                        current[capturedKey] = updated;
                    else
                        current.Remove(capturedKey);
                    changed = true;
                }
                if (changed)
                {
                    State = State with { SentenceEdits = current };
                    sentenceEditsByPage = null;
                    revision++;
                }
            });
            return keys.Length;
        }
    }

    public bool HasTranslationDrafts
    {
        get
        {
            lock (gate)
                return State.SentenceEdits?.Values.Any(edit => !edit.IsDeleted &&
                    !string.IsNullOrWhiteSpace(edit.TranslationDraft)) == true;
        }
    }
}
