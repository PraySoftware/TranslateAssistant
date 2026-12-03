using System.Net;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public sealed class OcrRuntimeInstallerTests : IDisposable
{
    private readonly DirectoryInfo sandbox = Directory.CreateTempSubdirectory("ocr-installer-");

    [Fact]
    public async Task MissingRequirementsIdentifyTheSelectedEngine()
    {
        using var http = new HttpClient(new InvalidDownload());
        var installer = new OcrRuntimeInstaller(sandbox.FullName, DataDirectory, http);

        var error = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            installer.EnsureAsync(OcrEngine.Surya, null, CancellationToken.None));

        Assert.Equal("surya-requirements.txt", Path.GetFileName(error.FileName));
        Assert.False(Directory.Exists(DataDirectory));
    }

    [Fact]
    public async Task InvalidBootstrapDownloadDoesNotCreateAReadyRuntime()
    {
        await File.WriteAllTextAsync(Path.Combine(sandbox.FullName, "requirements.txt"), "paddleocr==3.4.1\n");
        using var http = new HttpClient(new InvalidDownload());
        var installer = new OcrRuntimeInstaller(sandbox.FullName, DataDirectory, http);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            installer.EnsureAsync(OcrEngine.Paddle, null, CancellationToken.None));

        Assert.Contains("校验", error.Message);
        Assert.DoesNotContain(Directory.EnumerateFiles(DataDirectory, "*", SearchOption.AllDirectories),
            file => Path.GetFileName(file).StartsWith("uv", StringComparison.Ordinal) || file.EndsWith(".ready", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CancellationLeavesTheRuntimeDirectoryUntouched()
    {
        using var token = new CancellationTokenSource();
        token.Cancel();
        using var http = new HttpClient(new InvalidDownload());
        var installer = new OcrRuntimeInstaller(sandbox.FullName, DataDirectory, http);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => installer.EnsureAsync(OcrEngine.Paddle, null, token.Token));

        Assert.False(Directory.Exists(DataDirectory));
    }

    [Fact]
    public async Task CancelledDownloadReleasesTheInstallationForRetry()
    {
        await File.WriteAllTextAsync(Path.Combine(sandbox.FullName, "requirements.txt"), "paddleocr==3.4.1\n");
        using var token = new CancellationTokenSource();
        using var download = new CancelFirstDownload();
        using var http = new HttpClient(download);
        var installer = new OcrRuntimeInstaller(sandbox.FullName, DataDirectory, http);

        var first = installer.EnsureAsync(OcrEngine.Paddle, null, token.Token);
        await download.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        token.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);

        using var retry = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<InvalidDataException>(() => installer.EnsureAsync(OcrEngine.Paddle, null, retry.Token));
    }

    private string DataDirectory => Path.Combine(sandbox.FullName, "data");

    public void Dispose() => sandbox.Delete(recursive: true);

    private sealed class InvalidDownload : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid archive") });
    }

    private sealed class CancelFirstDownload : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Started.TrySetResult())
                await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("invalid archive") };
        }
    }
}
