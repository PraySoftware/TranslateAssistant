using Microsoft.Data.Sqlite;

namespace TranslateAssistant.Core.Dictionary;

internal static class LexiconImport
{
    private const int SchemaVersion = 1;
    private const string Schema = """
        CREATE TABLE entries (
            id INTEGER PRIMARY KEY,
            headword TEXT NOT NULL,
            reading TEXT NOT NULL DEFAULT '',
            meaning TEXT NOT NULL,
            meaning_language TEXT NOT NULL DEFAULT 'en',
            source TEXT NOT NULL,
            license TEXT NOT NULL
        );
        CREATE TABLE forms (
            form TEXT NOT NULL,
            entry_id INTEGER NOT NULL REFERENCES entries(id),
            kind INTEGER NOT NULL,
            PRIMARY KEY(form, entry_id, kind)
        ) WITHOUT ROWID;
        """;

    internal static bool IsUsable(string path, LexiconSource source)
    {
        if (!File.Exists(path))
            return false;
        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA user_version";
            if (Convert.ToInt32(command.ExecuteScalar()) != SchemaVersion)
                return false;
            command.CommandText = """
                SELECT source, headword, reading, meaning, meaning_language, license, form, kind
                  FROM forms JOIN entries ON id = entry_id LIMIT 1
                """;
            using var result = command.ExecuteReader();
            return result.Read() && result.GetString(0) == source.Name;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    internal static void Build(LexiconSource source, string dataPath, string databasePath, CancellationToken token)
    {
        using var connection = Open(databasePath, SqliteOpenMode.ReadWriteCreate);
        using var schema = connection.CreateCommand();
        schema.CommandText = Schema;
        schema.ExecuteNonQuery();

        using var transaction = connection.BeginTransaction();
        using var entryWriter = connection.CreateCommand();
        entryWriter.Transaction = transaction;
        entryWriter.CommandText = """
            INSERT INTO entries (id, headword, reading, meaning, meaning_language, source, license)
                         VALUES ($id, $word, $reading, $meaning, $meaningLanguage, $source, $license);
            """;
        var entryId = entryWriter.Parameters.Add("$id", SqliteType.Integer);
        var headword = entryWriter.Parameters.Add("$word", SqliteType.Text);
        var reading = entryWriter.Parameters.Add("$reading", SqliteType.Text);
        var meaning = entryWriter.Parameters.Add("$meaning", SqliteType.Text);
        var meaningLanguage = entryWriter.Parameters.Add("$meaningLanguage", SqliteType.Text);
        entryWriter.Parameters.AddWithValue("$source", source.Name);
        entryWriter.Parameters.AddWithValue("$license", source.License);
        entryWriter.Prepare();

        using var formWriter = connection.CreateCommand();
        formWriter.Transaction = transaction;
        formWriter.CommandText = "INSERT OR IGNORE INTO forms(form, entry_id, kind) VALUES ($form, $id, $kind)";
        var form = formWriter.Parameters.Add("$form", SqliteType.Text);
        var formId = formWriter.Parameters.Add("$id", SqliteType.Integer);
        var kind = formWriter.Parameters.Add("$kind", SqliteType.Integer);
        formWriter.Prepare();

        int count = 0;
        foreach (var entry in LexiconReaders.Read(source.Language, dataPath, token))
        {
            token.ThrowIfCancellationRequested();
            entryId.Value = ++count;
            headword.Value = entry.Headword;
            reading.Value = entry.Reading;
            meaning.Value = entry.Meaning;
            meaningLanguage.Value = entry.MeaningLanguage;
            entryWriter.ExecuteNonQuery();

            formId.Value = count;
            string canonical = DictionaryLookup.Normalize(entry.Headword);
            WriteForm(canonical, 0);
            foreach (var wordForm in entry.Forms)
            {
                string normalized = DictionaryLookup.Normalize(wordForm.Text);
                if (normalized.Length > 0 && normalized != canonical)
                    WriteForm(normalized, wordForm.Kind);
            }
        }

        if (count == 0)
            throw new InvalidDataException($"{source.Name} 词库不包含可用词条。");

        token.ThrowIfCancellationRequested();
        schema.Transaction = transaction;
        schema.CommandText = $"PRAGMA user_version = {SchemaVersion}";
        schema.ExecuteNonQuery();
        transaction.Commit();

        void WriteForm(string text, int formKind)
        {
            form.Value = text;
            kind.Value = formKind;
            formWriter.ExecuteNonQuery();
        }
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false
        }.ToString());
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
