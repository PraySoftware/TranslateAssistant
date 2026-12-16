using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public SentenceOutlineEntry? FindNextUntranslatedSentence(int currentPage, string? currentSentenceId)
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        var editsByPage = snapshot.SentenceEdits?.ToLookup(pair => pair.Value.Page);
        var entries = new List<SentenceOutlineEntry>();
        var untranslated = new List<bool>();
        foreach (SentenceOutlineEntry entry in BuildOutline(snapshot).Entries)
        {
            EditMatch[] matches = editsByPage is null ? [] : FindSentenceEdits(entry, editsByPage);
            if (ReviewMatch(matches)?.Edit.IsDeleted == true)
                continue;
            string? translation = ReadSentenceEdit(entry, matches)?.Translation;
            entries.Add(entry);
            untranslated.Add(string.IsNullOrWhiteSpace(translation));
        }

        if (!string.IsNullOrEmpty(currentSentenceId))
        {
            int index = entries.FindIndex(entry => string.Equals(entry.Id, currentSentenceId, StringComparison.Ordinal));
            if (index >= 0)
            {
                for (int i = index + 1; i < entries.Count; i++)
                    if (untranslated[i])
                        return entries[i];
                return null;
            }
        }

        for (int i = 0; i < entries.Count; i++)
            if (entries[i].Page >= currentPage && untranslated[i])
                return entries[i];
        return null;
    }

    public (int Translated, int Total) GetTranslationProgress()
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        var editsByPage = snapshot.SentenceEdits?.ToLookup(pair => pair.Value.Page);
        int translated = 0;
        int total = 0;
        foreach (SentenceOutlineEntry entry in BuildOutline(snapshot).Entries)
        {
            EditMatch[] matches = editsByPage is null ? [] : FindSentenceEdits(entry, editsByPage);
            if (ReviewMatch(matches)?.Edit.IsDeleted == true)
                continue;
            total++;
            if (!string.IsNullOrWhiteSpace(ReadSentenceEdit(entry, matches)?.Translation))
                translated++;
        }
        return (translated, total);
    }
}
