using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

public sealed record SentenceLayoutInput(string Id, IReadOnlyList<SentenceLocation> Locations);

public sealed record SentenceLayoutEdit(Guid Id, DateTimeOffset Created, IReadOnlyList<SentenceLayoutInput> Inputs,
    IReadOnlyList<SentenceOutlineEntry> Outputs)
{
    internal static SentenceLayoutEdit Split(SentenceOutlineEntry entry, string text, int character)
    {
        if (character <= 0 || character >= text.Length || !StringInfo.ParseCombiningCharacters(text).Contains(character))
            throw new ArgumentException("请把光标放在两个字之间。");
        int firstEnd = text[..character].TrimEnd().Length;
        int secondStart = text.Length - text[character..].TrimStart().Length;
        if (firstEnd == 0 || secondStart == text.Length)
            throw new ArgumentException("拆分后的两段都需要有文字。");
        return Split(entry, text, [(0, firstEnd), (secondStart, text.Length)]);
    }

    public static bool CanSplitAtPeriods(string text) => PeriodParts(text).Skip(1).Any();

    internal static SentenceLayoutEdit SplitAtPeriods(SentenceOutlineEntry entry, string text)
    {
        (int Start, int End)[] parts = [.. PeriodParts(text)];
        if (parts.Length < 2)
            throw new InvalidOperationException("原文没有可用于拆分的句号。");
        return Split(entry, text, parts);
    }

    internal static SentenceLayoutEdit SplitByRegex(SentenceOutlineEntry entry, string text, SentenceRegexSplit preview)
    {
        if (text != preview.Text)
            throw new InvalidOperationException("已确认原文发生变化，请重新打开拆分对话框。");
        return Split(entry, text, preview.Ranges);
    }

    private static IEnumerable<(int Start, int End)> PeriodParts(string text)
    {
        foreach (var (start, end, _) in SentenceMap.Segments(text, periodsOnly: true))
        {
            ReadOnlySpan<char> segment = text.AsSpan(start, end - start);
            int left = end - segment.TrimStart().Length;
            int right = start + segment.TrimEnd().Length;
            if (left < right)
                yield return (left, right);
        }
    }

    private static SentenceLayoutEdit Split(SentenceOutlineEntry entry, string text, (int Start, int End)[] parts)
    {
        Guid id = Guid.NewGuid();
        Guid[] selections = Selections([entry]);
        var textRegions = entry.TextRegions;
        if (text != entry.Text)
        {
            int[] offsets = OcrCharacterDiff.MapTextOffsets(entry.Text, text);
            textRegions = [.. textRegions.Select(span => span with { Start = offsets[span.Start], End = offsets[span.End] })
                .Where(span => span.Start < span.End)];
        }
        return new(id, DateTimeOffset.UtcNow, [new(entry.Id, entry.Locations)],
            [.. parts.Select((part, index) => Part(part.Start, part.End, index))]);

        SentenceOutlineEntry Part(int start, int end, int index)
        {
            SentenceTextRegion[] regions = [.. textRegions.Where(span => span.Start < end && span.End > start).Select(span =>
            {
                int left = Math.Max(start, span.Start);
                int right = Math.Min(end, span.End);
                double length = span.End - span.Start;
                return new SentenceTextRegion(span.Page, left - start, right - start,
                    OcrTextDiff.SliceQuad(span.Region, (left - span.Start) / length, (right - span.Start) / length));
            })];
            if (regions.Length == 0)
                throw new InvalidOperationException("这个位置缺少 OCR 字符坐标，无法拆分。");
            return NewEntry(id, index, text[start..end], regions, selections);
        }
    }

    internal static SentenceLayoutEdit Merge(IReadOnlyList<SentenceOutlineEntry> entries)
    {
        Guid id = Guid.NewGuid();
        var text = new StringBuilder();
        List<SentenceTextRegion> regions = [];
        foreach (SentenceOutlineEntry entry in entries)
        {
            OcrLineLayout.AppendText(text, entry.Text);
            int offset = text.Length - entry.Text.Length;
            regions.AddRange(entry.TextRegions.Select(span => span with { Start = span.Start + offset, End = span.End + offset }));
        }
        return new(id, DateTimeOffset.UtcNow, [.. entries.Select(entry => new SentenceLayoutInput(entry.Id, entry.Locations))],
            [NewEntry(id, 0, text.ToString(), regions, Selections(entries)) with
            {
                Locations = [.. entries.SelectMany(entry => entry.Locations).GroupBy(location => location.Page)
                    .Select(group => new SentenceLocation(group.Key, [.. group.SelectMany(location => location.Regions)]))]
            }]);
    }

    private static SentenceOutlineEntry NewEntry(Guid id, int index, string text, IReadOnlyList<SentenceTextRegion> regions,
        IReadOnlyList<Guid> selections) =>
        new($"layout:{id:N}:{index}", regions[0].Page, text, [.. regions.GroupBy(span => span.Page)
            .Select(group => new SentenceLocation(group.Key, [.. group.Select(span => span.Region)]))])
        { TextRegions = regions, LayoutSelections = selections };

    private static Guid[] Selections(IEnumerable<SentenceOutlineEntry> entries) => [.. entries
        .SelectMany(entry => entry.SelectionId is { } selection ? [selection] : entry.LayoutSelections).Distinct()];

    internal static IEnumerable<SentenceLayoutEdit> InOrder(IEnumerable<SentenceLayoutEdit> edits)
    {
        var pending = edits.OrderBy(edit => edit.Created).ThenBy(edit => edit.Id).ToList();
        var produced = new HashSet<string>(StringComparer.Ordinal);
        while (pending.Count > 0)
        {
            int ready = pending.FindIndex(edit => edit.Inputs.All(input =>
                !input.Id.StartsWith("layout:", StringComparison.Ordinal) || produced.Contains(input.Id)));
            if (ready < 0)
                throw new InvalidDataException("拆分／合并记录缺少来源，或出现了循环引用。");
            SentenceLayoutEdit edit = pending[ready];
            pending.RemoveAt(ready);
            foreach (SentenceOutlineEntry entry in edit.Outputs)
                if (!produced.Add(entry.Id))
                    throw new InvalidDataException("拆分／合并记录中有重复的结果。");
            yield return edit;
        }
    }

    internal static SentenceOutline Apply(SentenceOutline outline, IEnumerable<SentenceLayoutEdit> edits)
    {
        var entries = outline.Entries.ToList();
        foreach (SentenceLayoutEdit edit in InOrder(edits))
        {
            var inputs = new HashSet<SentenceOutlineEntry>();
            foreach (SentenceLayoutInput input in edit.Inputs)
            {
                SentenceOutlineEntry? exact = entries.FirstOrDefault(entry => entry.Id == input.Id);
                if (exact is not null)
                    inputs.Add(exact);
                else if (!input.Id.StartsWith("layout:", StringComparison.Ordinal))
                    // An explicit box is a new entry unless the layout names that exact selection.
                    inputs.UnionWith(entries.Where(entry => entry.SelectionId is null && !entry.HasCustomLayout && CoveredBy(entry.ComparisonSource ?? entry, input)));
            }
            int index = entries.FindIndex(inputs.Contains);
            entries.RemoveAll(inputs.Contains);
            if (index < 0)
                index = entries.FindIndex(entry => entry.Page > edit.Outputs[0].Page ||
                    entry.Page == edit.Outputs[0].Page &&
                    entry.Locations[0].Regions[0].Bounds.Y > edit.Outputs[0].Locations[0].Regions[0].Bounds.Y);
            entries.InsertRange(index < 0 ? entries.Count : index, edit.Outputs);
        }
        return outline.WithEntries(entries);

        static bool CoveredBy(SentenceOutlineEntry entry, SentenceLayoutInput input) =>
            entry.Locations.All(location => input.Locations.FirstOrDefault(other => other.Page == location.Page) is { } other &&
                location.Regions.All(region => region.Bounds.Area > 0 &&
                    other.Regions.Sum(box => box.Bounds.Intersect(region.Bounds).Area) >= region.Bounds.Area * .95));
    }
}
