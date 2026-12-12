using System.Text;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    private static SentenceOutline BuildOutline(ProjectState state)
    {
        var reviews = state.SentenceEdits is { Count: > 0 } edits && state.Ocr.Values.Any(page => page.OutlineSelections is not null)
            ? edits.ToLookup(pair => pair.Value.Page) : null;
        SentenceOutline outline = SentenceOutline.Create(state.Ocr, reviews is null ? null : entry =>
            FindSentenceEdits(entry, reviews).Any(match => match.ExactSentence &&
                (HasReview(match.Edit) || match.Edit.OriginalText is not null || match.Edit.Translation is not null)));
        return state.SentenceLayouts is { Count: > 0 } layouts ? SentenceLayoutEdit.Apply(outline, layouts.Values) : outline;
    }

    private static IEnumerable<string> ConsumedSentenceIds(ProjectState state) =>
        state.SentenceLayouts?.Values.SelectMany(layout => layout.Inputs.Select(input => input.Id)) ?? [];

    public bool HasLayoutEdits => State.SentenceLayouts is { Count: > 0 };

    public IReadOnlyList<SentenceOutlineEntry> SplitSentence(string id, int character) =>
        SplitSentence(id, (entry, text) => SentenceLayoutEdit.Split(entry, text, character));

    public IReadOnlyList<SentenceOutlineEntry> SplitSentenceAtPeriods(string id) =>
        SplitSentence(id, SentenceLayoutEdit.SplitAtPeriods);

    public IReadOnlyList<SentenceOutlineEntry> SplitSentenceByRegex(string id, SentenceRegexSplit preview) =>
        SplitSentence(id, (entry, text) => SentenceLayoutEdit.SplitByRegex(entry, text, preview));

    private IReadOnlyList<SentenceOutlineEntry> SplitSentence(string id, Func<SentenceOutlineEntry, string, SentenceLayoutEdit> split)
    {
        lock (gate)
        {
            SentenceOutlineEntry entry = CreateSentenceOutline().Entries.FirstOrDefault(item => item.Id == id) ??
                throw new InvalidOperationException("该 OCR 条目已发生变化，请重新选择。");
            if (GetSentenceEdit(entry) is not { OriginalConfirmed: true } confirmed)
                throw new InvalidOperationException("请先确认原文，再拆分句子。");
            SentenceLayoutEdit layout = split(entry, confirmed.OriginalText ?? entry.Text);
            GroupUndo(ProjectUndoKind.Layout, () =>
            {
                ApplyLayout(layout);
                foreach (SentenceOutlineEntry part in layout.Outputs)
                {
                    ConfirmSentenceOriginal(part, part.Text);
                    if (confirmed.Tags is { Count: > 0 } tags)
                        SetSentenceTags(part, tags);
                }
            }, layout.Id);
            return layout.Outputs;
        }
    }

    public SentenceOutlineEntry MergeSentences(IReadOnlyCollection<string> ids)
    {
        lock (gate)
        {
            var uniqueIds = ids.ToHashSet(StringComparer.Ordinal);
            var visible = CreateSentenceOutline().Entries;
            SentenceOutlineEntry[] entries = [.. visible.Where(entry => uniqueIds.Contains(entry.Id))];
            if (entries.Length < 2 || entries.Length != uniqueIds.Count)
                throw new InvalidOperationException("请选择至少两个仍存在的 OCR 条目。");
            SentenceEdit?[] previous = [.. entries.Select(GetSentenceEdit)];
            SentenceLayoutEdit layout = SentenceLayoutEdit.Merge(entries);
            SentenceOutlineEntry merged = layout.Outputs[0];
            GroupUndo(ProjectUndoKind.Layout, () =>
            {
                ApplyLayout(layout);
                var originalText = new StringBuilder();
                for (int index = 0; index < entries.Length; index++)
                    OcrLineLayout.AppendText(originalText, previous[index]?.OriginalText ?? entries[index].Text);
                string original = originalText.ToString();
                string? translation = previous.All(edit => !string.IsNullOrWhiteSpace(edit?.Translation))
                    ? string.Join("\n", previous.Select(edit => edit!.Translation)) : null;
                if (previous.All(edit => edit?.OriginalConfirmed == true))
                    SetSentenceEdit(merged, original, translation);
                else
                    UpdateSentenceEdit(merged, _ => (previous.Any(edit => edit?.OriginalText is not null) ? original : null, translation, false));
                SetSentenceTags(merged, [.. previous.SelectMany(edit => edit?.Tags ?? []).Distinct(StringComparer.OrdinalIgnoreCase)]);
            }, layout.Id);
            return merged;
        }
    }

    public bool UndoSentenceLayout()
    {
        lock (gate)
        {
            if (disposed || State.SentenceLayouts is not { Count: > 0 } layouts)
                return false;
            SentenceLayoutEdit last = SentenceLayoutEdit.InOrder(layouts.Values).Last();
            if (undoHistory.LastOrDefault() is { Kind: ProjectUndoKind.Layout } latest && latest.Operation == last.Id)
                return UndoLastChange() is not null;

            var removedEdits = last.Outputs.Select(entry => (entry.Id, Edit: State.SentenceEdits?.GetValueOrDefault(entry.Id))).ToArray();
            RecordUndo(ProjectUndoKind.Layout, () =>
            {
                var currentLayouts = State.SentenceLayouts ?? [];
                currentLayouts[last.Id] = last;
                var currentEdits = State.SentenceEdits;
                foreach (var (id, edit) in removedEdits)
                    if (edit is not null)
                        (currentEdits ??= new(StringComparer.Ordinal))[id] = edit;
                State = State with { SentenceLayouts = currentLayouts, SentenceEdits = currentEdits };
            });
            layouts.Remove(last.Id);
            foreach (SentenceOutlineEntry entry in last.Outputs)
                State.SentenceEdits?.Remove(entry.Id);
            sentenceEditsByPage = null;
            revision++;
            return true;
        }
    }

    private void ApplyLayout(SentenceLayoutEdit layout)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        bool hadLayouts = State.SentenceLayouts is not null;
        Dictionary<Guid, SentenceLayoutEdit> edits = State.SentenceLayouts ?? [];
        edits.Add(layout.Id, layout);
        RecordUndo(ProjectUndoKind.Layout, () =>
        {
            State.SentenceLayouts?.Remove(layout.Id);
            if (!hadLayouts && State.SentenceLayouts?.Count == 0)
                State = State with { SentenceLayouts = null };
        }, layout.Id);
        State = State with { SentenceLayouts = edits };
        revision++;
    }
}
