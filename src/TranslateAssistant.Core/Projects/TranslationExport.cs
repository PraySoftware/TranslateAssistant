using System.Globalization;
using System.Text;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public static class PageRangeParser
{
    public static bool TryParse(string? spec, int pageCount, out HashSet<int>? pages, out string? error)
    {
        pages = null;
        error = null;
        if (string.IsNullOrWhiteSpace(spec))
            return true;
        if (pageCount <= 0)
        {
            error = "文档没有可导出的页面。";
            return false;
        }

        var selected = new HashSet<int>();
        foreach (string raw in spec.Replace('，', ',').Split(','))
        {
            string token = Normalize(raw).Trim();
            if (token.Length == 0)
                continue;

            int dash = token.IndexOf('-');
            int start;
            int end;
            if (dash < 0)
            {
                if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out start))
                {
                    error = $"页码格式无效：{raw.Trim()}。";
                    return false;
                }

                end = start;
            }
            else
            {
                string first = token[..dash].Trim();
                string second = token[(dash + 1)..].Trim();
                if (first.Length == 0 || second.Length == 0 || second.Contains('-') ||
                    !int.TryParse(first, NumberStyles.Integer, CultureInfo.InvariantCulture, out start) ||
                    !int.TryParse(second, NumberStyles.Integer, CultureInfo.InvariantCulture, out end))
                {
                    error = $"页码范围格式无效：{raw.Trim()}。";
                    return false;
                }
            }

            if (start < 1 || end < 1 || start > end || end > pageCount)
            {
                error = $"页码超出范围（1-{pageCount}）：{raw.Trim()}。";
                return false;
            }

            for (int page = start; page <= end; page++)
                selected.Add(page - 1);
        }

        if (selected.Count == 0)
        {
            error = "未填写有效的页码。";
            return false;
        }

        pages = selected;
        return true;

        static string Normalize(string value) => value
            .Replace('～', '-').Replace('–', '-').Replace('—', '-').Replace('－', '-').Replace('−', '-');
    }
}

public static class TranslationExport
{
    public static byte[] Format(IReadOnlyList<ExportedSentence> sentences, TranslationExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(sentences);
        options ??= new TranslationExportOptions();
        IReadOnlyList<ExportedSentence> selected = options.Pages is null
            ? sentences
            : [.. sentences.Where(sentence => options.Pages.Contains(sentence.Page))];
        string text = options.Format switch
        {
            TranslationExportFormat.BilingualText => FormatBilingual(selected, options, markdown: false),
            TranslationExportFormat.BilingualMarkdown => FormatBilingual(selected, options, markdown: true),
            TranslationExportFormat.TranslationMarkdown => FormatTranslationMarkdown(selected, options),
            _ => FormatPlainText(selected, options)
        };
        return new UTF8Encoding(false).GetBytes(text);
    }

    private static string FormatPlainText(IReadOnlyList<ExportedSentence> sentences, TranslationExportOptions options)
    {
        var blocks = new List<string>();
        foreach (var group in sentences.GroupBy(sentence => sentence.Page).OrderBy(group => group.Key))
        {
            if (options.IncludePageHeadings)
                blocks.Add($"=== 第 {group.Key + 1} 页 ===");
            foreach (ExportedSentence sentence in group)
                if (!string.IsNullOrWhiteSpace(sentence.TranslationText))
                    blocks.Add(sentence.TranslationText);
        }

        return string.Join("\n\n", blocks);
    }

    private static string FormatBilingual(IReadOnlyList<ExportedSentence> sentences, TranslationExportOptions options, bool markdown)
    {
        var blocks = new List<string>();
        foreach (var group in sentences.GroupBy(sentence => sentence.Page).OrderBy(group => group.Key))
        {
            if (options.IncludePageHeadings)
                blocks.Add(markdown ? $"## 第 {group.Key + 1} 页" : $"=== 第 {group.Key + 1} 页 ===");
            foreach (ExportedSentence sentence in group)
            {
                string source = markdown ? Quote(sentence.SourceText) : sentence.SourceText;
                blocks.Add(source + "\n\n" + sentence.TranslationText);
            }
        }

        return string.Join("\n\n", blocks);
    }

    private static string FormatTranslationMarkdown(IReadOnlyList<ExportedSentence> sentences, TranslationExportOptions options)
    {
        var blocks = new List<string>();
        foreach (var group in sentences.GroupBy(sentence => sentence.Page).OrderBy(group => group.Key))
        {
            if (options.IncludePageHeadings)
                blocks.Add($"## 第 {group.Key + 1} 页");
            foreach (ExportedSentence sentence in group)
                if (!string.IsNullOrWhiteSpace(sentence.TranslationText))
                    blocks.Add(sentence.TranslationText);
        }

        return string.Join("\n\n", blocks);
    }

    private static string Quote(string text) => string.Join("\n", text.Replace("\r\n", "\n").Replace('\r', '\n')
        .Split('\n').Select(line => line.Length == 0 ? ">" : $"> {line}"));
}

public sealed partial class DocumentSession
{
    public IReadOnlyList<ExportedSentence> BuildExportSentences(IReadOnlySet<int>? pages = null,
        bool onlyConfirmedTranslations = true)
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        return BuildExportSentences(snapshot, pages, onlyConfirmedTranslations);
    }

    public byte[] BuildTranslationExport(TranslationExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        // Page selection already happened while building the sentences; keep it from being applied twice.
        return TranslationExport.Format(BuildExportSentences(options.Pages, options.OnlyConfirmedTranslations),
            options with { Pages = null });
    }

    private static IReadOnlyList<ExportedSentence> BuildExportSentences(ProjectState snapshot, IReadOnlySet<int>? pages,
        bool onlyConfirmedTranslations) => [.. ReadExportEntries(snapshot, pages)
            .Where(item => !onlyConfirmedTranslations || !string.IsNullOrWhiteSpace(item.Edit?.Translation))
            .Select((item, index) => CreateExportSentence(item.Entry, item.Edit, index))];

    private static ExportedSentence CreateExportSentence(SentenceOutlineEntry entry, SentenceEdit? edit, int order)
    {
        string source = edit?.OriginalConfirmed == true ? edit.OriginalText ?? entry.Text : entry.Text;
        string translation = edit?.Translation ?? string.Empty;
        return new ExportedSentence(entry.Page, order, entry.Id, source, translation, edit?.OriginalConfirmed == true,
            !string.IsNullOrWhiteSpace(translation), edit?.Tags ?? []);
    }

    private static List<ExportEntry> ReadExportEntries(ProjectState snapshot, IReadOnlySet<int>? pages)
    {
        var consumed = ConsumedSentenceIds(snapshot).ToHashSet(StringComparer.Ordinal);
        var editsByPage = snapshot.SentenceEdits is { Count: > 0 } edits ? edits.ToLookup(pair => pair.Value.Page) : null;
        var result = new List<ExportEntry>();
        foreach (SentenceOutlineEntry entry in BuildOutline(snapshot).Entries)
        {
            if (consumed.Contains(entry.Id))
                continue;
            if (pages is not null && !(entry.Locations.Count > 0
                    ? entry.Locations.Any(location => pages.Contains(location.Page))
                    : pages.Contains(entry.Page)))
                continue;
            SentenceEdit? edit = editsByPage is null ? null : ReadSentenceEdit(entry, FindSentenceEdits(entry, editsByPage));
            if (edit?.IsDeleted == true)
                continue;
            result.Add(new ExportEntry(entry, edit));
        }

        return result;
    }

    private readonly record struct ExportEntry(SentenceOutlineEntry Entry, SentenceEdit? Edit);
}
