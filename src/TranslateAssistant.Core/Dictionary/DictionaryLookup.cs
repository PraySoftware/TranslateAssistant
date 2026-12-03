using System.Text;
using Microsoft.Data.Sqlite;

namespace TranslateAssistant.Core.Dictionary;

public enum DictionaryLanguage { Auto, Chinese, Japanese, Korean, English }

public sealed record DictionaryEntry(DictionaryLanguage Language, string Headword, string Reading, string Meaning,
    string MeaningLanguage, string Source, string License, bool IsAlternateForm);

public static class DictionaryLookup
{
    private const int ResultLimit = 32;

    public static IReadOnlyList<DictionaryLanguage> DetectLanguages(string query) => DetectNormalized(Normalize(query));

    public static Task<IReadOnlyList<DictionaryEntry>> LookupAsync(IReadOnlyDictionary<DictionaryLanguage, string> databasePaths,
        string query, DictionaryLanguage preferredLanguage = DictionaryLanguage.Auto, CancellationToken cancellationToken = default) =>
        Task.Run(() => Lookup(databasePaths, query, preferredLanguage, cancellationToken), cancellationToken);

    internal static string Normalize(string value) => value.Normalize(NormalizationForm.FormKC)
        .ToLowerInvariant().Trim().Normalize(NormalizationForm.FormC);

    private static IReadOnlyList<DictionaryLanguage> DetectNormalized(string query)
    {
        bool han = false, kana = false, hangul = false, latin = false;
        foreach (Rune rune in query.EnumerateRunes())
        {
            int value = rune.Value;
            han |= value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF;
            kana |= value is >= 0x3041 and <= 0x309F or >= 0x30A1 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x1B000 and <= 0x1B16F;
            hangul |= value is >= 0x1100 and <= 0x11FF or >= 0x3131 and <= 0x318E or >= 0xAC00 and <= 0xD7AF;
            latin |= Rune.IsLetter(rune) && value is (>= 0x41 and <= 0x024F or >= 0x1E00 and <= 0x1EFF);
        }

        if (hangul)
            return kana ? [DictionaryLanguage.Korean, DictionaryLanguage.Japanese] : [DictionaryLanguage.Korean];
        if (kana)
            return [DictionaryLanguage.Japanese];
        if (han)
            return [DictionaryLanguage.Chinese, DictionaryLanguage.Japanese];
        return latin ? [DictionaryLanguage.English] : [];
    }

    private static IReadOnlyList<DictionaryEntry> Lookup(IReadOnlyDictionary<DictionaryLanguage, string> databasePaths,
        string query, DictionaryLanguage preferredLanguage, CancellationToken token)
    {
        string normalized = Normalize(query);
        if (normalized.Length == 0)
            return [];

        IReadOnlyList<DictionaryLanguage> languages = preferredLanguage == DictionaryLanguage.Auto
            ? DetectNormalized(normalized) : [preferredLanguage];
        var hits = new List<RankedEntry>();
        for (int index = 0; index < languages.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            DictionaryLanguage language = languages[index];
            if (databasePaths.TryGetValue(language, out string? path))
                hits.AddRange(Search(path, language, index, normalized, token));
        }
        return [.. hits.OrderBy(hit => hit.Rank).Take(ResultLimit).Select(hit => hit.Entry)];
    }

    private static IEnumerable<RankedEntry> Search(string path, DictionaryLanguage language, int languageOrder, string query,
        CancellationToken token)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT e.id, e.headword, e.reading, e.meaning, e.meaning_language, e.source, e.license, MIN(f.kind)
            FROM forms f JOIN entries e ON e.id = f.entry_id
            WHERE f.form = $form
            GROUP BY e.id
            ORDER BY MIN(f.kind), CASE WHEN e.meaning_language LIKE 'zh%' THEN 0 ELSE 1 END, e.id
            LIMIT $limit
            """;
        var form = command.Parameters.Add("$form", SqliteType.Text);
        command.Parameters.AddWithValue("$limit", ResultLimit);

        int order = 0;
        var hits = new Dictionary<long, RankedEntry>();
        var tested = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string candidate, bool derived) in CandidateForms(query, language))
        {
            token.ThrowIfCancellationRequested();
            if (!tested.Add(candidate))
                continue;
            form.Value = candidate;
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                token.ThrowIfCancellationRequested();
                long id = rows.GetInt64(0);
                string meaningLanguage = rows.GetString(4);
                int kind = rows.GetInt32(7);
                var rank = (derived || kind == 3 ? 1 : 0, kind, languageOrder,
                    meaningLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? 0 : 1, order, id);
                if (hits.TryGetValue(id, out RankedEntry? prior) && prior.Rank.CompareTo(rank) <= 0)
                    continue;
                var entry = new DictionaryEntry(language, rows.GetString(1), rows.GetString(2), rows.GetString(3),
                    meaningLanguage, rows.GetString(5), rows.GetString(6), derived || kind != 0);
                hits[id] = new RankedEntry(entry, rank);
            }
            order++;
        }
        return hits.Values.ToArray();
    }

    private static IEnumerable<(string Form, bool Derived)> CandidateForms(string query, DictionaryLanguage language)
    {
        yield return (query, false);
        int start = 0, end = query.Length;
        while (start < end && (char.IsWhiteSpace(query[start]) || char.IsPunctuation(query[start])))
            start++;
        while (end > start && (char.IsWhiteSpace(query[end - 1]) || char.IsPunctuation(query[end - 1])))
            end--;
        if (start == end)
            yield break;

        string term = query[start..end];
        yield return (term, false);
        if (language == DictionaryLanguage.Japanese)
        {
            term = new(term.Select(character => character is >= 'ァ' and <= 'ヶ' ? (char)(character - 0x60) : character).ToArray());
            yield return (term, false);
        }
        else if (language == DictionaryLanguage.English)
        {
            term = term.Replace('’', '\'');
            yield return (term, false);
        }

        foreach (string variant in DictionaryInflections.For(language, term))
            yield return (variant, true);
    }

    private sealed record RankedEntry(DictionaryEntry Entry,
        (int Variant, int Kind, int Language, int GlossLanguage, int Candidate, long Id) Rank);
}
