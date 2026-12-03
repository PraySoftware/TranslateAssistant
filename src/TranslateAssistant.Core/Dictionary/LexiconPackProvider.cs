using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;

namespace TranslateAssistant.Core.Dictionary;

public sealed class LexiconPackProvider(string bundledDirectory)
{
    private const long MaxDownloadBytes = 128 * 1024 * 1024;
    private static readonly HttpClient SharedHttpClient = new();
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> CacheLocks = new(StringComparer.Ordinal);
    private readonly string cacheDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TranslateAssistant", "dictionary", "v1");
    private readonly HttpClient httpClient = SharedHttpClient;
    private readonly Func<DictionaryLanguage, LexiconSource> sourceFor = LexiconSource.For;

    internal LexiconPackProvider(string bundledDirectory, string cacheDirectory, HttpClient httpClient,
        Func<DictionaryLanguage, LexiconSource>? sourceFor = null)
        : this(bundledDirectory)
    {
        this.cacheDirectory = cacheDirectory;
        this.httpClient = httpClient;
        this.sourceFor = sourceFor ?? LexiconSource.For;
    }

    public async Task<string> EnsureAsync(DictionaryLanguage language, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var source = sourceFor(language);
        string bundledPack = Path.GetFullPath(Path.Combine(bundledDirectory, source.Id + ".sqlite3"));
        if (LexiconImport.IsUsable(bundledPack, source))
            return bundledPack;

        string cachedPack = Path.GetFullPath(Path.Combine(cacheDirectory, source.Id + ".sqlite3"));
        var cacheLock = CacheLocks.GetOrAdd(cachedPack, static _ => new SemaphoreSlim(1));
        await cacheLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (LexiconImport.IsUsable(cachedPack, source))
                return cachedPack;

            Directory.CreateDirectory(cacheDirectory);
            string staging = Path.Combine(cacheDirectory, $".{source.Id}-{Guid.NewGuid():N}");
            string download = staging + ".download";
            string builtPack = staging + ".sqlite3";
            try
            {
                progress?.Report($"正在下载 {source.Name} 词库…");
                await DownloadAsync(source, download, token).ConfigureAwait(false);
                progress?.Report($"正在为 {source.Name} 建立离线索引…");
                await Task.Run(() => LexiconImport.Build(source, download, builtPack, token), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!LexiconImport.IsUsable(cachedPack, source))
                    File.Move(builtPack, cachedPack, overwrite: true);
                return cachedPack;
            }
            finally
            {
                DeleteStaging(download);
                DeleteStaging(builtPack);
                DeleteStaging(builtPack + "-journal");
            }
        }
        finally
        {
            cacheLock.Release();
        }
    }

    private async Task DownloadAsync(LexiconSource source, string destination, CancellationToken token)
    {
        using var response = await httpClient.GetAsync(source.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var contentLength = response.Content.Headers.ContentLength;
        if (contentLength is 0 or > MaxDownloadBytes)
            throw new InvalidDataException($"{source.Name} 词库下载的大小无效。");

        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long actualLength = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            actualLength += count;
            if (actualLength > MaxDownloadBytes)
                throw new InvalidDataException($"{source.Name} 词库下载的大小无效。");
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }

        if (actualLength == 0 || contentLength is not null && contentLength != actualLength)
            throw new InvalidDataException($"{source.Name} 词库下载不完整。");
        if (source.Sha256 is string sha256 &&
            !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"{source.Name} 词库下载的校验值不匹配。");
    }

    private static void DeleteStaging(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed record LexiconSource(DictionaryLanguage Language, string Id, string Name, string License,
    string DownloadUrl, string? Sha256 = null)
{
    internal static LexiconSource For(DictionaryLanguage language) => language switch
    {
        DictionaryLanguage.Chinese => new(language, "zh", "CC-CEDICT／MDBG", "CC BY-SA 4.0",
            "https://www.mdbg.net/chinese/export/cedict/cedict_1_0_ts_utf-8_mdbg.txt.gz"),
        DictionaryLanguage.English => new(language, "en", "ECDICT／Linwei", "MIT",
            "https://raw.githubusercontent.com/skywind3000/ECDICT/39cfb9672c0906b63569e0453c2e6abfb9ab182a/ecdict.csv",
            "d1ecbdf9ee2b920afb6f430ca6b6bb9f559588cf0dff86e04bd255f9390843cc"),
        DictionaryLanguage.Japanese => new(language, "ja", "JMdict／EDRDG", "CC BY-SA 4.0",
            "https://ftp.edrdg.org/pub/Nihongo/JMdict_e.gz"),
        DictionaryLanguage.Korean => new(language, "ko", "KRDICT／国立国语院（Lyroxide 转换）", "CC BY-SA 2.0 KR",
            "https://github.com/Lyroxide/yomitan-ko-dic/releases/download/1.0.0/KO-ZH.KRDICT.No.Examples.zip",
            "901da65c3d5fd5cea46b1dd22300221fd6f66dde659ffc4ff78f033ad9c7ef75"),
        _ => throw new ArgumentOutOfRangeException(nameof(language), language, "词库需要明确的语言。")
    };
}
