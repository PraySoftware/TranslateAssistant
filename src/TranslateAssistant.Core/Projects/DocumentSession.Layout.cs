using System.Text;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    private static SentenceOutline BuildOutline(ProjectState state)
    {
        SentenceOutline outline = SentenceOutline.Create(state.Ocr);
        return state.SentenceLayouts is { Count: > 0 } layouts ? SentenceLayoutEdit.Apply(outline, layouts.Values) : outline;
    }

    private static IEnumerable<string> ConsumedSentenceIds(ProjectState state) =>
        state.SentenceLayouts?.Values.SelectMany(layout => layout.Inputs.Select(input => input.Id)) ?? [];

    public bool HasLayoutEdits => State.SentenceLayouts is { Count: > 0 };

    public IReadOnlyList<SentenceOutlineEntry> SplitSentence(string id, int character)
    {
        lock (gate)
        {
            SentenceOutlineEntry entry = CreateSentenceOutline().Entries.FirstOrDefault(item => item.Id == id) ??
                throw new InvalidOperationException("该 OCR 条目已发生变化，请重新选择。");
            SentenceLayoutEdit layout = SentenceLayoutEdit.Split(entry, character);
            ApplyLayout(layout);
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
            int from = visible.ToList().FindIndex(entry => entry.Id == entries[0].Id);
            if (!visible.Skip(from).Take(entries.Length).All(entry => uniqueIds.Contains(entry.Id)))
                throw new InvalidOperationException("请选择大纲中连续相邻的条目。");
            SentenceEdit?[] previous = [.. entries.Select(GetSentenceEdit)];
            SentenceLayoutEdit layout = SentenceLayoutEdit.Merge(entries);
            ApplyLayout(layout);
            SentenceOutlineEntry merged = layout.Outputs[0];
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
        Dictionary<Guid, SentenceLayoutEdit> edits = State.SentenceLayouts ?? [];
        edits.Add(layout.Id, layout);
        State = State with { SentenceLayouts = edits };
        revision++;
    }
}
