using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public enum ProjectUndoKind
{
    Sentence, Tags, Deletion, Layout, Annotations, BoxedOcr, Ocr, Terminology, AgentEdits, PdfLink, OcrResolution, Document
}

public sealed partial class DocumentSession
{
    private const int UndoLimit = 100;
    private readonly List<UndoEntry> undoHistory = [];
    private UndoEntry? undoGroup;

    private sealed class UndoEntry(ProjectUndoKind kind, Guid? operation = null)
    {
        public ProjectUndoKind Kind { get; } = kind;
        public Guid? Operation { get; } = operation;
        public List<Action> Restore { get; } = [];
        public Dictionary<int, PageOcr?> OcrBefore { get; } = [];
    }

    public bool CanUndo
    {
        get { lock (gate) return !disposed && undoHistory.Count != 0; }
    }

    public ProjectUndoKind? UndoLastChange()
    {
        lock (gate)
        {
            if (disposed || undoHistory.Count == 0 || undoGroup is not null)
                return null;
            UndoEntry entry = undoHistory[^1];
            undoHistory.RemoveAt(undoHistory.Count - 1);
            RestoreUndo(entry);
            revision++;
            return entry.Kind;
        }
    }

    // Only synchronous mutations of this document may be grouped.
    public void GroupSentenceConfirmations(Action confirm) => GroupUndo(ProjectUndoKind.Sentence, confirm);

    private void GroupUndo(ProjectUndoKind kind, Action edit, Guid? operation = null)
    {
        lock (gate)
        {
            if (undoGroup is not null)
            {
                edit();
                return;
            }
            var entry = new UndoEntry(kind, operation);
            undoGroup = entry;
            long before = revision;
            try
            {
                edit();
                if (entry.Restore.Count != 0)
                    PushUndo(entry);
            }
            catch
            {
                RestoreUndo(entry);
                revision = before;
                throw;
            }
            finally
            {
                undoGroup = null;
            }
        }
    }

    private void RecordUndo(ProjectUndoKind kind, Action restore, Guid? operation = null)
    {
        if (undoGroup is { } group)
        {
            group.Restore.Add(restore);
            return;
        }
        var entry = new UndoEntry(kind, operation);
        entry.Restore.Add(restore);
        PushUndo(entry);
    }

    private void RecordOcrUndo(int page, ProjectUndoKind kind, Guid? operation)
    {
        // Both engines and all pages of the same OCR command are one undo step.
        int existing = operation is null ? -1 : undoHistory.FindLastIndex(entry =>
            entry.Kind == kind && entry.Operation == operation);
        var undo = existing < 0 ? new UndoEntry(kind, operation) : undoHistory[existing];
        undo.OcrBefore.TryAdd(page, State.Ocr.GetValueOrDefault(page));
        if (existing >= 0)
            undoHistory.RemoveAt(existing);
        PushUndo(undo);
    }

    private void PushUndo(UndoEntry entry)
    {
        // Keep a batch together without moving its changes across an intervening user edit.
        if (entry.Kind == ProjectUndoKind.Sentence && entry.Operation is { } operation &&
            undoHistory.Count > 0 && undoHistory[^1].Kind == entry.Kind && undoHistory[^1].Operation == operation)
        {
            undoHistory[^1].Restore.AddRange(entry.Restore);
            return;
        }
        undoHistory.Add(entry);
        if (undoHistory.Count > UndoLimit)
            undoHistory.RemoveAt(0);
    }

    private void RestoreUndo(UndoEntry entry)
    {
        for (int i = entry.Restore.Count - 1; i >= 0; i--)
            entry.Restore[i]();
        foreach ((int page, PageOcr? prior) in entry.OcrBefore)
            RestoreItem(State.Ocr, page, prior);
        sentenceEditsByPage = null;
    }

    private static void RestoreItem<TKey, TValue>(Dictionary<TKey, TValue> items, TKey key, TValue? prior)
        where TKey : notnull where TValue : class
    {
        if (prior is null)
            items.Remove(key);
        else
            items[key] = prior;
    }
}
