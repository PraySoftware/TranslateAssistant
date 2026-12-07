using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Analysis;

public sealed record DictionaryHit(string EntryId, string SenseId, string Lemma, string? Pos, string Reading,
    string Gloss, string MeaningLanguage, string SourceName, string License, string ProviderId, string SourceLocator);

public interface IAnalysisDictionarySession : IDisposable
{
    string Version { get; }
    Task<IReadOnlyList<DictionaryHit>> LookupAsync(string query, int limit, CancellationToken token);
}

public interface IAnalysisDictionarySource
{
    Task<IAnalysisDictionarySession> OpenAsync(AnalysisLanguage language, IProgress<string>? progress,
        CancellationToken token);
}

public sealed class SqliteAnalysisDictionarySource(
    Func<DictionaryLanguage, IProgress<string>?, CancellationToken, Task<string?>> resolvePack)
    : IAnalysisDictionarySource
{
    public async Task<IAnalysisDictionarySession> OpenAsync(AnalysisLanguage language,
        IProgress<string>? progress, CancellationToken token)
    {
        string? path = await resolvePack(language.ToDictionaryLanguage(), progress, token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new AnalysisDictionaryUnavailableException($"没有可用的{language.DisplayName()}词典。");
        string version = await Task.Run(() => DictionaryVersion.For(path), token).ConfigureAwait(false);
        return new SqliteSession(path, language.ToDictionaryLanguage(), version);
    }

    private sealed class SqliteSession(string path, DictionaryLanguage language, string version)
        : IAnalysisDictionarySession
    {
        private readonly string providerId = language.Code() + "-dictionary";

        public string Version => version;

        public void Dispose() { }

        public Task<IReadOnlyList<DictionaryHit>> LookupAsync(string query, int limit, CancellationToken token) =>
            Task.Run(() => Query(query, limit, token), token);

        private IReadOnlyList<DictionaryHit> Query(string query, int limit, CancellationToken token)
        {
            string normalized = DictionaryLookup.Normalize(query);
            if (normalized.Length == 0 || limit <= 0)
                return [];

            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT e.id, e.headword, e.reading, e.meaning, e.meaning_language, e.source, e.license, MIN(f.kind)
                FROM forms f JOIN entries e ON e.id = f.entry_id
                WHERE f.form = $form
                GROUP BY e.id
                ORDER BY MIN(f.kind), e.id
                LIMIT $limit
                """;
            var form = command.Parameters.Add("$form", SqliteType.Text);
            command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 64));

            var hits = new Dictionary<long, RankedHit>();
            var tested = new HashSet<string>(StringComparer.Ordinal);
            int order = 0;
            foreach ((string candidate, bool derived) in CandidateForms(normalized, language))
            {
                token.ThrowIfCancellationRequested();
                if (!tested.Add(candidate))
                    continue;
                form.Value = candidate;
                using SqliteDataReader rows = command.ExecuteReader();
                while (rows.Read())
                {
                    token.ThrowIfCancellationRequested();
                    long entryId = rows.GetInt64(0);
                    int kind = rows.GetInt32(7);
                    var rank = (derived || kind != 0 ? 1 : 0, kind, order, entryId);
                    if (hits.TryGetValue(entryId, out RankedHit? prior) && prior.Rank.CompareTo(rank) <= 0)
                        continue;
                    hits[entryId] = new RankedHit(entryId, rows.GetString(1), rows.GetString(2), rows.GetString(3),
                        rows.GetString(4), rows.GetString(5), rows.GetString(6), rank);
                }
                order++;
            }

            var result = new List<DictionaryHit>();
            foreach (RankedHit hit in hits.Values.OrderBy(hit => hit.Rank).ThenBy(hit => hit.EntryId)
                         .Take(Math.Clamp(limit, 1, 32)))
            {
                string[] senses = SplitSenses(hit.Meaning);
                for (int index = 0; index < senses.Length; index++)
                {
                    string senseId = $"{hit.EntryId}:{index}";
                    result.Add(new DictionaryHit(hit.EntryId.ToString(), senseId, hit.Headword, null, hit.Reading,
                        senses[index], hit.MeaningLanguage, hit.SourceName, hit.License, providerId,
                        $"{providerId}:{hit.EntryId}:{index}"));
                }
            }
            return result;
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
                term = new string(term.Select(character => character is >= 'ァ' and <= 'ヶ'
                    ? (char)(character - 0x60) : character).ToArray());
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

        private static string[] SplitSenses(string meaning)
        {
            string normalized = meaning.Replace("\\n", "\n", StringComparison.Ordinal);
            string[] lines = normalized.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return lines.Length == 0 ? [meaning.Trim()] : lines.Take(8).ToArray();
        }

        private sealed record RankedHit(long EntryId, string Headword, string Reading, string Meaning,
            string MeaningLanguage, string SourceName, string License, (int Derived, int Kind, int Order, long Id) Rank);
    }
}

internal static class DictionaryVersion
{
    private static readonly ConcurrentDictionary<string, (long Length, long Ticks, string Version)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    internal static string For(string path)
    {
        var info = new FileInfo(path);
        if (Cache.TryGetValue(path, out var cached) && cached.Length == info.Length &&
            cached.Ticks == info.LastWriteTimeUtc.Ticks)
            return cached.Version;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16,
            FileOptions.SequentialScan);
        string version = Convert.ToHexString(SHA256.HashData(stream));
        Cache[path] = (info.Length, info.LastWriteTimeUtc.Ticks, version);
        return version;
    }
}

internal static class DictionaryLanguageCodes
{
    internal static string Code(this DictionaryLanguage language) => language switch
    {
        DictionaryLanguage.Chinese => "zh",
        DictionaryLanguage.Japanese => "ja",
        DictionaryLanguage.English => "en",
        DictionaryLanguage.Korean => "ko",
        _ => "auto"
    };
}
