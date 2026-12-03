using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Tests;

public sealed class LexiconPackProviderTests
{
    private const string Ecdict = """
        word,phonetic,definition,translation,pos,collins,oxford,tag,bnc,frq,exchange,detail,audio
        run,rʌn,"to move, quickly","v. 跑步\nn. 跑",,,,,,,p:ran/i:running/0:run/1:d,,
        """;

    private const string Jmdict = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE JMdict [<!ENTITY v1 "Ichidan verb">]>
        <JMdict>
        <entry><k_ele><keb>食べる</keb></k_ele><r_ele><reb>たべる</reb></r_ele>
        <sense><pos>&v1;</pos><gloss>to eat</gloss><gloss xml:lang="ger">essen</gloss></sense></entry>
        </JMdict>
        """;

    private const string Krdict = """
        [["사랑", "", "Noun", "", 0,
            [{"type":"structured-content","content":[
                {"tag":"span","lang":"ko","content":"사랑"},
                {"tag":"div","lang":"zh","content":[
                    {"tag":"span","content":"1. "},
                    {"tag":"span","lang":"zh","content":"爱 &amp; 喜爱"}]},
                {"tag":"div","lang":"zh","content":"真挚的感情。"},
                {"tag":"div","content":[{"tag":"span","lang":"zh","content":"句型"},
                    {"tag":"span","lang":"ko","content":"사랑이 느껴지다"}]}]}], 1, ""]]
        """;

    [Theory]
    [InlineData(DictionaryLanguage.Chinese, "學習", "学习", "xue2 xi2", "to study", "en", "CC-CEDICT", 1)]
    [InlineData(DictionaryLanguage.English, "running", "run", "rʌn", "v. 跑步\nn. 跑", "zh", "ECDICT", 3)]
    [InlineData(DictionaryLanguage.Japanese, "たべる", "食べる", "たべる", "to eat", "en", "JMdict", 2)]
    [InlineData(DictionaryLanguage.Korean, "사랑", "사랑", "", "爱 & 喜爱\n真挚的感情。", "zh", "KRDICT", 0)]
    public async Task ADownloadedSourceProducesAnIndexedOfflinePack(DictionaryLanguage language, string form,
        string headword, string reading, string meaning, string meaningLanguage, string source, int kind)
    {
        using var directory = new TestFiles();
        byte[] bytes = SourceBytes(language);
        using var client = new HttpClient(new FixtureSource(bytes));
        var online = new LexiconPackProvider(directory.PathFor("bundled"), directory.PathFor("cache"), client,
            requested => LexiconSource.For(requested) with { Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) });

        string installedPath = await online.EnsureAsync(language, null, CancellationToken.None);

        using var offlineClient = new HttpClient(new FixtureSource(null));
        var offline = new LexiconPackProvider(directory.PathFor("bundled"), directory.PathFor("cache"), offlineClient);
        Assert.Equal(installedPath, await offline.EnsureAsync(language, null, CancellationToken.None));
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = installedPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        await connection.OpenAsync();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT headword, reading, meaning, meaning_language, source, license, kind
              FROM forms JOIN entries ON id = entry_id WHERE form = $form;
            """;
        command.Parameters.AddWithValue("$form", form);
        using var row = await command.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        Assert.Equal(headword, row.GetString(0));
        Assert.Equal(reading, row.GetString(1));
        Assert.Equal(meaning, row.GetString(2));
        Assert.Equal(meaningLanguage, row.GetString(3));
        Assert.Contains(source, row.GetString(4));
        Assert.False(string.IsNullOrWhiteSpace(row.GetString(5)));
        Assert.Equal(kind, row.GetInt32(6));
    }

    [Fact]
    public async Task AFailedImportLeavesNoPartialPackAndCanBeRetried()
    {
        using var directory = new TestFiles();
        string bundled = directory.PathFor("bundled");
        string cache = directory.PathFor("cache");
        using var badClient = new HttpClient(new FixtureSource(Compress("# empty", zip: false)));
        var bad = new LexiconPackProvider(bundled, cache, badClient);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            bad.EnsureAsync(DictionaryLanguage.Chinese, null, CancellationToken.None));

        Assert.Empty(Directory.EnumerateFiles(cache));
        using var goodClient = new HttpClient(new FixtureSource(SourceBytes(DictionaryLanguage.Chinese)));
        var retry = new LexiconPackProvider(bundled, cache, goodClient);
        string path = await retry.EnsureAsync(DictionaryLanguage.Chinese, null, CancellationToken.None);
        Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(cache)));
    }

    private static byte[] SourceBytes(DictionaryLanguage language) => language switch
    {
        DictionaryLanguage.Chinese => Compress("學習 学习 [xue2 xi2] /to study/", zip: false),
        DictionaryLanguage.English => Encoding.UTF8.GetBytes(Ecdict),
        DictionaryLanguage.Japanese => Compress(Jmdict, zip: false),
        DictionaryLanguage.Korean => Compress(Krdict, zip: true),
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    private static byte[] Compress(string value, bool zip)
    {
        using var output = new MemoryStream();
        if (zip)
        {
            using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            using var entry = archive.CreateEntry("term_bank_1.json").Open();
            entry.Write(Encoding.UTF8.GetBytes(value));
        }
        else
        {
            using var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true);
            gzip.Write(Encoding.UTF8.GetBytes(value));
        }
        return output.ToArray();
    }

    private sealed class FixtureSource(byte[]? source) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (source is null)
                throw new HttpRequestException("The dictionary server is offline.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(source)
            });
        }
    }
}
