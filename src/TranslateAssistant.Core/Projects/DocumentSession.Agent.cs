using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    public AgentProjectSnapshot CreateAgentSnapshot(CancellationToken token = default, bool readProject = true, bool currentPageOnly = false)
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!readProject)
                return new(Document.PageCount, State.CurrentPage + 1, []);
            snapshot = State.Snapshot();
        }
        var edits = snapshot.SentenceEdits?.ToLookup(pair => pair.Value.Page);
        var sentences = new List<AgentSentence>();
        var outline = BuildOutline(snapshot);
        var entries = currentPageOnly ? outline.GetPage(snapshot.CurrentPage) : outline.Entries;
        foreach (SentenceOutlineEntry entry in entries)
        {
            token.ThrowIfCancellationRequested();
            SentenceEdit? edit = edits is null ? null : ReadSentenceEdit(entry, FindSentenceEdits(entry, edits));
            if (edit?.IsDeleted != true)
                sentences.Add(new(entry.Id, entry.Page + 1, entry.Text, edit?.OriginalText ?? entry.Text, edit?.Translation,
                    edit?.Tags ?? [], edit?.OriginalConfirmed == true,
                    edit?.OriginalConfirmed != true && OcrComparison.Compare(entry, snapshot.Ocr).Agreement == OcrAgreement.Different));
        }
        return new(Document.PageCount, snapshot.CurrentPage + 1, sentences);
    }

    public void ApplyAgentEdits(AgentProjectSnapshot snapshot, IReadOnlyList<AgentProjectEdit> edits)
    {
        if (edits.Count is < 1 or > 80)
            throw new ArgumentException("请检查拟应用的操作数量。");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var byId = snapshot.Sentences.ToDictionary(sentence => sentence.Id, StringComparer.Ordinal);
            var current = CreateSentenceOutline().Entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
            foreach (AgentProjectEdit change in edits)
            {
                if (change.Kind is not ("original" or "translation" or "tag") || string.IsNullOrWhiteSpace(change.Text) ||
                    change.Text.Length > (change.Kind == "tag" ? 32 : 8000))
                    throw new InvalidOperationException("Pi Agent 提出了无效操作。");
                if (!byId.TryGetValue(change.Id, out AgentSentence? prior) ||
                    !current.TryGetValue(change.Id, out SentenceOutlineEntry? entry))
                    throw new InvalidOperationException("拟修改的句子已变化，请重新运行 Pi Agent。");
                SentenceEdit? edit = GetSentenceEdit(entry);
                if (prior.Raw != entry.Text || prior.Original != (edit?.OriginalText ?? entry.Text) ||
                    prior.Translation != edit?.Translation || prior.Confirmed != (edit?.OriginalConfirmed == true) ||
                    !prior.Tags.SequenceEqual(edit?.Tags ?? []))
                    throw new InvalidOperationException("拟修改的句子已有其他修改，请重新运行 Pi Agent。");
            }

            ProjectState before = State.Snapshot();
            long previousRevision = revision;
            try
            {
                foreach (AgentProjectEdit edit in edits)
                {
                    SentenceOutlineEntry entry = current[edit.Id];
                    switch (edit.Kind)
                    {
                        case "original": ConfirmSentenceOriginal(entry, edit.Text.Trim()); break;
                        case "translation": ConfirmSentenceTranslation(entry, edit.Text.Trim()); break;
                        case "tag": SetSentenceTags(entry, [.. GetSentenceEdit(entry)?.Tags ?? [], edit.Text.Trim()]); break;
                    }
                }
            }
            catch
            {
                State = before;
                revision = previousRevision;
                sentenceEditsByPage = null;
                throw;
            }
        }
    }
}
