using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Tests;

public sealed class UpdateDownloadTests
{
    private const string Asset = "TranslateAssistant-win-x64.zip";
    private const string Url = "https://example.test/package";
    private const string Checksums = "https://example.test/checksums";

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task DownloadsFourRangesOrFallsBackAndVerifiesTheWholeFile(bool invalidRange, bool unknownSize)
    {
        using var files = new TestFiles();
        byte[] payload = MakePayload();
        using var handler = new UpdateHandler(payload, invalidRange);
        using var http = new HttpClient(handler);
        var progress = new ProgressCapture();
        var result = await new AppUpdateService(http).DownloadAndVerifyAsync(
            Update(unknownSize ? null : payload.Length), files.PathFor("updates"), progress, default);

        Assert.True(result.ChecksumVerified);
        byte[] actual = await File.ReadAllBytesAsync(result.ZipPath);
        Assert.True(payload.AsSpan().SequenceEqual(actual));
        Assert.Equal(1, handler.Probes);
        Assert.Equal(4, handler.Segments);
        Assert.Equal(invalidRange ? 1 : 0, handler.WholeDownloads);
        Assert.True(handler.PeakConcurrentSegments > 1);
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.Equal(progress.Values.Order().ToArray(), progress.Values.ToArray());
    }

    [Fact]
    public async Task BadChecksumDoesNotPublishOrLeaveAPartialFile()
    {
        using var files = new TestFiles();
        byte[] payload = MakePayload();
        using var handler = new UpdateHandler(payload, invalidRange: false, wrongHash: true);
        using var http = new HttpClient(handler);
        string directory = files.PathFor("updates");

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new AppUpdateService(http).DownloadAndVerifyAsync(Update(payload.Length), directory, null, default));
        Assert.Empty(Directory.GetFiles(directory));
    }


    [Fact]
    public async Task DownloadsFrameworkDependentPackageAndVerifiesChecksum()
    {
        using var files = new TestFiles();
        byte[] payload = MakeSmallPayload();
        const string baseUrl = "https://example.test/download";
        string frameworkName = "TranslateAssistant-v0.6.8-win-x64-framework-dependent.zip";
        string selfContainedName = "TranslateAssistant-v0.6.8-win-x64.zip";
        string frameworkUrl = $"{baseUrl}/{frameworkName}";
        string selfContainedUrl = $"{baseUrl}/{selfContainedName}";
        string checksumsUrl = $"{baseUrl}/SHA256SUMS.txt";
        string checksums = $"{Hash(payload)}  {frameworkName}\n{Hash(payload)}  {selfContainedName}\n";
        using var handler = new PackageHandler(checksumsUrl, checksums, new() { [frameworkUrl] = payload });
        using var http = new HttpClient(handler);
        var update = PackageUpdate(frameworkName, frameworkUrl, payload.Length, checksumsUrl, frameworkDependent: true);

        var result = await new AppUpdateService(http).DownloadAndVerifyAsync(
            update, files.PathFor("updates"), null, default);

        Assert.True(result.ChecksumVerified);
        Assert.Equal(frameworkName, Path.GetFileName(result.ZipPath));
        byte[] actual = await File.ReadAllBytesAsync(result.ZipPath);
        Assert.True(payload.AsSpan().SequenceEqual(actual));
        Assert.Contains(frameworkUrl, handler.Requests);
        Assert.DoesNotContain(selfContainedUrl, handler.Requests);
    }

    [Fact]
    public async Task MissingFrameworkChecksumFallsBackToSelfContainedPackage()
    {
        using var files = new TestFiles();
        byte[] payload = MakeSmallPayload();
        const string baseUrl = "https://example.test/download";
        string frameworkName = "TranslateAssistant-v0.6.8-win-x64-framework-dependent.zip";
        string selfContainedName = "TranslateAssistant-v0.6.8-win-x64.zip";
        string frameworkUrl = $"{baseUrl}/{frameworkName}";
        string selfContainedUrl = $"{baseUrl}/{selfContainedName}";
        string checksumsUrl = $"{baseUrl}/SHA256SUMS.txt";
        string checksums = $"{Hash(payload)}  {selfContainedName}\n";
        using var handler = new PackageHandler(checksumsUrl, checksums, new() { [selfContainedUrl] = payload });
        using var http = new HttpClient(handler);
        var update = PackageUpdate(frameworkName, frameworkUrl, payload.Length, checksumsUrl, frameworkDependent: true);

        var result = await new AppUpdateService(http).DownloadAndVerifyAsync(
            update, files.PathFor("updates"), null, default);

        Assert.True(result.ChecksumVerified);
        Assert.Equal(selfContainedName, Path.GetFileName(result.ZipPath));
        byte[] actual = await File.ReadAllBytesAsync(result.ZipPath);
        Assert.True(payload.AsSpan().SequenceEqual(actual));
        Assert.DoesNotContain(frameworkUrl, handler.Requests);
        Assert.Contains(selfContainedUrl, handler.Requests);
    }

    [Fact]
    public async Task NotFoundFrameworkDownloadFallsBackToSelfContainedPackage()
    {
        using var files = new TestFiles();
        byte[] payload = MakeSmallPayload();
        const string baseUrl = "https://example.test/download";
        string frameworkName = "TranslateAssistant-v0.6.8-win-x64-framework-dependent.zip";
        string selfContainedName = "TranslateAssistant-v0.6.8-win-x64.zip";
        string frameworkUrl = $"{baseUrl}/{frameworkName}";
        string selfContainedUrl = $"{baseUrl}/{selfContainedName}";
        string checksumsUrl = $"{baseUrl}/SHA256SUMS.txt";
        string checksums = $"{Hash(payload)}  {frameworkName}\n{Hash(payload)}  {selfContainedName}\n";
        using var handler = new PackageHandler(checksumsUrl, checksums, new() { [selfContainedUrl] = payload });
        using var http = new HttpClient(handler);
        var update = PackageUpdate(frameworkName, frameworkUrl, payload.Length, checksumsUrl, frameworkDependent: true);

        var result = await new AppUpdateService(http).DownloadAndVerifyAsync(
            update, files.PathFor("updates"), null, default);

        Assert.True(result.ChecksumVerified);
        Assert.Equal(selfContainedName, Path.GetFileName(result.ZipPath));
        byte[] actual = await File.ReadAllBytesAsync(result.ZipPath);
        Assert.True(payload.AsSpan().SequenceEqual(actual));
        Assert.Contains(frameworkUrl, handler.Requests);
        Assert.Contains(selfContainedUrl, handler.Requests);
    }

    private static byte[] MakeSmallPayload()
    {
        var payload = new byte[4096];
        new Random(7).NextBytes(payload);
        return payload;
    }

    private static string Hash(byte[] payload) => Convert.ToHexStringLower(SHA256.HashData(payload));

    private static AppUpdateInfo PackageUpdate(string assetName, string assetUrl, long? size, string checksumsUrl,
        bool frameworkDependent) =>
        new(new(0, 6, 7), new(0, 6, 8), "v0.6.8", "", "", Url, assetName, assetUrl, size, checksumsUrl, null, true,
            frameworkDependent);

    private sealed class PackageHandler(string checksumsUrl, string checksums, Dictionary<string, byte[]> packages)
        : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);
            if (url == checksumsUrl)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksums)
                });
            if (packages.TryGetValue(url, out byte[]? payload))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload)
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static byte[] MakePayload()
    {
        var payload = new byte[8 * 1024 * 1024 + 15];
        new Random(42).NextBytes(payload);
        return payload;
    }

    private static AppUpdateInfo Update(long? size) =>
        new(new(0, 6, 7), new(0, 6, 8), "v0.6.8", "", "", Url, Asset, Url, size, Checksums, null, true);

    private sealed class ProgressCapture : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }

    private sealed class UpdateHandler(byte[] bytes, bool invalidRange, bool wrongHash = false) : HttpMessageHandler
    {
        public int Probes;
        public int Segments;
        public int WholeDownloads;
        public int PeakConcurrentSegments;
        private int active;
        private readonly object gate = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsoluteUri == Checksums)
                return new(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{(wrongHash ? new string('0', 64) : Convert.ToHexStringLower(SHA256.HashData(bytes)))}  {Asset}\n")
                };
            if (request.Headers.Range?.Ranges.SingleOrDefault() is not { From: { } start, To: { } end })
            {
                Interlocked.Increment(ref WholeDownloads);
                return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
            if (end == start)
                Interlocked.Increment(ref Probes);
            else
            {
                lock (gate)
                {
                    Segments++;
                    PeakConcurrentSegments = Math.Max(PeakConcurrentSegments, ++active);
                }
                try { await Task.Delay(20, token); }
                finally { lock (gate) active--; }
                if (invalidRange)
                    return new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            }
            var content = new ByteArrayContent(bytes, (int)start, (int)(end - start + 1));
            content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, bytes.Length);
            return new(HttpStatusCode.PartialContent) { Content = content, RequestMessage = request };
        }
    }
}
