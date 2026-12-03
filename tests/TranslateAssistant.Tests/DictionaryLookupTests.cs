using Microsoft.Data.Sqlite;
using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Tests;

public class DictionaryLookupTests
{
    [Theory]
    [InlineData("你好", DictionaryLanguage.Chinese, DictionaryLanguage.Japanese)]
    [InlineData("𠮷", DictionaryLanguage.Chinese, DictionaryLanguage.Japanese)]
    [InlineData("食べました", DictionaryLanguage.Japanese)]
    [InlineData("ﾀﾍﾞﾙ", DictionaryLanguage.Japanese)]
    [InlineData("먹었어요", DictionaryLanguage.Korean)]
    [InlineData("Ｇｏ!", DictionaryLanguage.English)]
    [InlineData("•• 123")]
    public void DetectsScriptsAndSearchesBothLanguagesForHan(string text, params DictionaryLanguage[] expected) =>
        Assert.Equal(expected, DictionaryLookup.DetectLanguages(text));

    [Fact]
    public async Task ExactLookupFindsRankedSensesAndCollapsesDuplicateIndexForms()
    {
        using var files = new TestFiles();
        var paths = new Dictionary<DictionaryLanguage, string>
        {
            [DictionaryLanguage.English] = Pack(files, "en", """
                INSERT INTO entries VALUES (1, 'record', '', 'document', 'en', 'English pack', 'CC BY'),
                    (2, 'record', 'rɪˈkɔːd', '记录', 'zh', 'English pack', 'CC BY'),
                    (3, 'recording', '', '录音', 'zh', 'English pack', 'CC BY');
                INSERT INTO forms VALUES ('record', 1, 0), ('record', 2, 0), ('record', 2, 1), ('recording', 3, 0);
                """)
        };

        var results = await DictionaryLookup.LookupAsync(paths, " ＲＥＣＯＲＤ ");

        Assert.Equal(["记录", "document"], results.Select(entry => entry.Meaning));
        Assert.Equal("rɪˈkɔːd", results[0].Reading);
        Assert.Equal("English pack", results[0].Source);
        Assert.Equal("CC BY", results[0].License);
        Assert.All(results, entry => Assert.False(entry.IsAlternateForm));
        Assert.Empty(await DictionaryLookup.LookupAsync(paths, "recor"));
        Assert.Empty(await DictionaryLookup.LookupAsync(paths, "' OR 1=1 --"));
    }

    [Fact]
    public async Task HanSearchIncludesChineseAndJapaneseAndCanBeLimitedExplicitly()
    {
        using var files = new TestFiles();
        var paths = new Dictionary<DictionaryLanguage, string>
        {
            [DictionaryLanguage.Japanese] = Pack(files, "ja", """
                INSERT INTO entries VALUES (1, '大丈夫', 'だいじょうぶ', 'fine; safe', 'en', 'JMdict', 'CC BY-SA');
                INSERT INTO forms VALUES ('大丈夫', 1, 0), ('だいじょうぶ', 1, 2);
                """),
            [DictionaryLanguage.Chinese] = Pack(files, "zh", """
                INSERT INTO entries VALUES (1, '大丈夫', 'dà zhàng fu', 'man of character', 'en', 'CC-CEDICT', 'CC BY-SA');
                INSERT INTO forms VALUES ('大丈夫', 1, 0);
                """)
        };

        Assert.Equal([DictionaryLanguage.Chinese, DictionaryLanguage.Japanese],
            (await DictionaryLookup.LookupAsync(paths, "大丈夫")).Select(entry => entry.Language));
        var japanese = Assert.Single(await DictionaryLookup.LookupAsync(paths, "大丈夫", DictionaryLanguage.Japanese));
        Assert.Equal("fine; safe", japanese.Meaning);
        var reading = Assert.Single(await DictionaryLookup.LookupAsync(paths, "ダイジョウブ"));
        Assert.Equal("大丈夫", reading.Headword);
        Assert.True(reading.IsAlternateForm);
    }

    [Theory]
    [InlineData(DictionaryLanguage.English, "went", "go")]
    [InlineData(DictionaryLanguage.English, "running", "run")]
    [InlineData(DictionaryLanguage.Japanese, "食べました", "食べる")]
    [InlineData(DictionaryLanguage.Japanese, "書きました", "書く")]
    [InlineData(DictionaryLanguage.Japanese, "読んで", "読む")]
    [InlineData(DictionaryLanguage.Korean, "먹었어요", "먹다")]
    [InlineData(DictionaryLanguage.Korean, "했습니다", "하다")]
    [InlineData(DictionaryLanguage.Korean, "봤어요", "보다")]
    public async Task CommonInflectionsFindTheIndexedBaseForm(DictionaryLanguage language, string query, string headword)
    {
        using var files = new TestFiles();
        var paths = new Dictionary<DictionaryLanguage, string>
        {
            [language] = Pack(files, "variant", $"""
                INSERT INTO entries VALUES (1, '{headword}', '', 'definition', 'en', 'Test Dictionary', 'CC BY');
                INSERT INTO forms VALUES ('{headword}', 1, 0);
                """)
        };

        var entry = Assert.Single(await DictionaryLookup.LookupAsync(paths, query));

        Assert.Equal(headword, entry.Headword);
        Assert.True(entry.IsAlternateForm);
    }

    [Fact]
    public async Task ExactHeadwordRanksBeforeDerivedAndIndexedInflections()
    {
        using var files = new TestFiles();
        var paths = new Dictionary<DictionaryLanguage, string>
        {
            [DictionaryLanguage.English] = Pack(files, "en", """
                INSERT INTO entries VALUES (1, 'go', '', '走', 'zh', 'English pack', 'CC BY'),
                    (2, 'went', '', 'go 的过去式', 'zh', 'English pack', 'CC BY');
                INSERT INTO forms VALUES ('go', 1, 0), ('went', 1, 3), ('went', 2, 0);
                """)
        };

        var results = await DictionaryLookup.LookupAsync(paths, "went.");

        Assert.Equal(["went", "go"], results.Select(entry => entry.Headword));
        Assert.False(results[0].IsAlternateForm);
        Assert.True(results[1].IsAlternateForm);
    }

    [Fact]
    public async Task LookupHonorsCancellationBeforeOpeningAnyDatabase()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DictionaryLookup.LookupAsync(new Dictionary<DictionaryLanguage, string>(), "go", cancellationToken: cancellation.Token));
    }

    private static string Pack(TestFiles files, string name, string content)
    {
        string path = files.PathFor($"{name}.sqlite");
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE entries(id INTEGER PRIMARY KEY, headword TEXT NOT NULL, reading TEXT NOT NULL DEFAULT '',
                meaning TEXT NOT NULL, meaning_language TEXT NOT NULL DEFAULT 'en', source TEXT NOT NULL, license TEXT NOT NULL);
            CREATE TABLE forms(form TEXT NOT NULL, entry_id INTEGER NOT NULL REFERENCES entries(id), kind INTEGER NOT NULL,
                PRIMARY KEY(form, entry_id, kind)) WITHOUT ROWID;
            """ + content;
        command.ExecuteNonQuery();
        return path;
    }
}
