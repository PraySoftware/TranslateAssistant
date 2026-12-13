using System.Text;
using System.Text.RegularExpressions;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public static class ProjectSearchEngine
{
    public static IReadOnlyList<TextMatchSpan> FindMatches(string text, ProjectSearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        if (string.IsNullOrEmpty(query.Pattern))
            throw new ArgumentException("搜索内容不能为空。", nameof(query));

        if (query.UseRegex)
        {
            Regex regex = CreateRegex(query);
            return Execute(query, () =>
            {
                var spans = new List<TextMatchSpan>();
                foreach (Match match in regex.Matches(text))
                    if (match.Success && match.Length > 0)
                        spans.Add(new TextMatchSpan(match.Index, match.Length));
                return spans;
            });
        }

        StringComparison comparison = query.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        var matches = new List<TextMatchSpan>();
        int position = 0;
        while (position <= text.Length - query.Pattern.Length)
        {
            int index = text.IndexOf(query.Pattern, position, comparison);
            if (index < 0)
                break;
            matches.Add(new TextMatchSpan(index, query.Pattern.Length));
            position = index + query.Pattern.Length;
        }

        return matches;
    }

    public static (string Updated, int Count) ReplaceMatches(string text, ProjectSearchQuery query, string replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(query);
        replacement ??= string.Empty;
        if (query.UseRegex)
        {
            Regex regex = CreateRegex(query);
            return Execute(query, () =>
            {
                int count = regex.Matches(text).Count(match => match.Success && match.Length > 0);
                return count == 0 ? (text, 0) : (regex.Replace(text, replacement), count);
            });
        }

        IReadOnlyList<TextMatchSpan> matches = FindMatches(text, query);
        if (matches.Count == 0)
            return (text, 0);

        var builder = new StringBuilder(text.Length);
        int position = 0;
        foreach (TextMatchSpan match in matches)
        {
            builder.Append(text, position, match.Start - position);
            builder.Append(replacement);
            position = match.Start + match.Length;
        }

        builder.Append(text, position, text.Length - position);
        return (builder.ToString(), matches.Count);
    }

    private static Regex CreateRegex(ProjectSearchQuery query)
    {
        RegexOptions options = RegexOptions.CultureInvariant |
            (query.CaseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        try
        {
            return new Regex(query.Pattern, options, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException exception)
        {
            throw new ArgumentException($"正则表达式无效：{exception.Message}", nameof(query), exception);
        }
    }

    private static T Execute<T>(ProjectSearchQuery query, Func<T> action)
    {
        try
        {
            return action();
        }
        catch (RegexMatchTimeoutException exception)
        {
            throw new ArgumentException($"正则表达式匹配超时，请简化表达式：{query.Pattern}", nameof(query), exception);
        }
    }
}

public sealed partial class DocumentSession
{
    public IReadOnlyList<ProjectSearchHit> SearchSentences(ProjectSearchQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        var editsByPage = snapshot.SentenceEdits is { Count: > 0 } edits ? edits.ToLookup(pair => pair.Value.Page) : null;
        var hits = new List<ProjectSearchHit>();
        foreach (SentenceOutlineEntry entry in BuildOutline(snapshot).Entries)
        {
            if (query.Pages is not null && !SearchPagesInclude(entry, query.Pages))
                continue;
            SentenceEdit? edit = editsByPage is null ? null : ReadSentenceEdit(entry, FindSentenceEdits(entry, editsByPage));
            if (edit?.IsDeleted == true)
                continue;

            if (query.Field is SearchField.Original or SearchField.Both)
            {
                string text = edit?.OriginalText ?? entry.Text;
                IReadOnlyList<TextMatchSpan> matches = ProjectSearchEngine.FindMatches(text, query);
                if (matches.Count > 0)
                    hits.Add(new ProjectSearchHit(entry.Page, entry.Id, SearchField.Original, text, matches, entry));
            }

            if (query.Field is SearchField.Translation or SearchField.Both)
            {
                string text = edit?.Translation ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(text))
                {
                    IReadOnlyList<TextMatchSpan> matches = ProjectSearchEngine.FindMatches(text, query);
                    if (matches.Count > 0)
                        hits.Add(new ProjectSearchHit(entry.Page, entry.Id, SearchField.Translation, text, matches, entry));
                }
            }
        }

        return hits;
    }

    public ProjectReplaceResult ReplaceInSentence(SentenceOutlineEntry entry, SearchField field,
        ProjectSearchQuery query, string replacement)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(query);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ProjectReplaceResult result = new(0, 0);
            GroupUndo(ProjectUndoKind.Sentence, () => result = ApplyReplacement(entry, field, query, replacement));
            return result;
        }
    }

    public ProjectReplaceResult ReplaceAll(ProjectSearchQuery query, string replacement)
    {
        ArgumentNullException.ThrowIfNull(query);
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            SentenceOutlineEntry[] entries = [.. BuildOutline(State).Entries
                .Where(entry => query.Pages is null || SearchPagesInclude(entry, query.Pages))];
            int sentences = 0;
            int occurrences = 0;
            GroupUndo(ProjectUndoKind.Sentence, () =>
            {
                foreach (SentenceOutlineEntry entry in entries)
                {
                    ProjectReplaceResult result = ApplyReplacement(entry, query.Field, query, replacement);
                    if (result.ReplacedOccurrences == 0)
                        continue;
                    sentences++;
                    occurrences += result.ReplacedOccurrences;
                }
            });
            return new ProjectReplaceResult(sentences, occurrences);
        }
    }

    private ProjectReplaceResult ApplyReplacement(SentenceOutlineEntry entry, SearchField field,
        ProjectSearchQuery query, string replacement)
    {
        SentenceEdit? edit = GetSentenceEdit(entry);
        if (edit?.IsDeleted == true)
            return new ProjectReplaceResult(0, 0);

        int occurrences = 0;
        if (field is SearchField.Original or SearchField.Both)
        {
            string source = edit?.OriginalText ?? entry.Text;
            (string updated, int count) = ProjectSearchEngine.ReplaceMatches(source, query, replacement);
            if (count > 0 && updated != source)
            {
                UpdateSentenceEdit(entry, prior => (updated, prior?.Translation, prior?.OriginalConfirmed == true));
                occurrences += count;
            }
        }

        if (field is SearchField.Translation or SearchField.Both)
        {
            string translation = edit?.Translation ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(translation))
            {
                (string updated, int count) = ProjectSearchEngine.ReplaceMatches(translation, query, replacement);
                if (count > 0 && updated != translation)
                {
                    ConfirmSentenceTranslation(entry, updated);
                    occurrences += count;
                }
            }
        }

        return new ProjectReplaceResult(occurrences > 0 ? 1 : 0, occurrences);
    }

    private static bool SearchPagesInclude(SentenceOutlineEntry entry, IReadOnlySet<int> pages) =>
        entry.Locations.Count > 0
            ? entry.Locations.Any(location => pages.Contains(location.Page))
            : pages.Contains(entry.Page);
}
