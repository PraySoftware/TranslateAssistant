using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public sealed class OcrDiagnosticLogTests : IDisposable
{
    private readonly DirectoryInfo sandbox = Directory.CreateTempSubdirectory("ocr-diagnostics-");
    private string LogPath => Path.Combine(sandbox.FullName, "ocr.log");

    [Fact]
    public void PersistsUnicodeMessagesAcrossLogInstances()
    {
        new OcrDiagnosticLog(LogPath).Write("worker", "模型已就绪");

        Assert.Contains("[worker] 模型已就绪", new OcrDiagnosticLog(LogPath).Read());
    }

    [Fact]
    public void RedactsCredentialsAndOmitsProtocolPayloads()
    {
        var log = new OcrDiagnosticLog(LogPath);
        log.Write("worker stderr", "request https://alice:secret@example.com/model?token=secret");
        log.Write("worker stderr", "Authorization: Bearer opaque-token");
        log.Write("worker stderr", "HF_TOKEN=hf_fakecredential123");
        log.Write("worker stderr", "AWS_SECRET_ACCESS_KEY=temporary-access-key");
        log.Write("worker stderr", "Cookie: session=sensitive-cookie; other=sensitive-cookie");
        log.Write("worker stderr", "proxy socks5://alice:proxy-password@example.com");
        log.Write("worker stderr", "{\"lines\":[{\"text\":\"recognized text\"}]}");

        string snapshot = log.Read();
        Assert.Contains("example.com", snapshot);
        Assert.Contains("Authorization", snapshot);
        Assert.DoesNotContain("secret", snapshot);
        Assert.DoesNotContain("opaque-token", snapshot);
        Assert.DoesNotContain("hf_fakecredential123", snapshot);
        Assert.DoesNotContain("temporary-access-key", snapshot);
        Assert.DoesNotContain("sensitive-cookie", snapshot);
        Assert.DoesNotContain("proxy-password", snapshot);
        Assert.DoesNotContain("recognized text", snapshot);
    }

    [Fact]
    public void RedactsRelativeSignedUrlsAndStandaloneBearerTokens()
    {
        var log = new OcrDiagnosticLog(LogPath);
        log.Write("installer stderr", "Max retries exceeded with url: /model?X-Amz-Algorithm=example&X-Amz-Signature=private-model-signature");
        log.Write("installer stderr", "request failed with Bearer eyJ-sample.token+value=");

        string snapshot = log.Read();
        Assert.Contains("Max retries exceeded with url: /model", snapshot);
        Assert.DoesNotContain("X-Amz-Signature", snapshot);
        Assert.DoesNotContain("private-model-signature", snapshot);
        Assert.DoesNotContain("eyJ-sample.token+value=", snapshot);
    }

    [Theory]
    [InlineData("a private recognized line")]
    [InlineData("{\"engine\":\"PaddleOCR\",\"message\":\"private diagnostic text\"}")]
    [InlineData("{\"engine\":\"Surya\",\"event\":\"preview\",\"lines\":[]}")]
    public void WorkerStderrIgnoresUnsupportedPayloads(string message)
    {
        Assert.Null(OcrDiagnosticLog.FormatWorkerDiagnostic(message));
    }

    [Theory]
    [InlineData("ready")]
    [InlineData("fallback")]
    public void WorkerStderrKeepsOnlyRecognizedEventFields(string stage)
    {
        string message = $$"""{"engine":"PaddleOCR","event":"model_preparation","stage":"{{stage}}","language":"korean","requested_device":"dml","providers":["DmlExecutionProvider","private provider text"],"recognition_model":"korean_PP-OCRv5_mobile_rec","adapter_id":1,"requested_provider":"CPUExecutionProvider","fallback_provider":"Paddle CPU","error_type":"RuntimeError","message":"private recognized text"}""";
        string diagnostic = Assert.IsType<string>(OcrDiagnosticLog.FormatWorkerDiagnostic(message));

        Assert.Contains($"stage={stage}", diagnostic);
        Assert.Contains("language=korean", diagnostic);
        Assert.Contains("recognition_model=korean_PP-OCRv5_mobile_rec", diagnostic);
        Assert.Contains("DmlExecutionProvider", diagnostic);
        Assert.Contains("adapter_id=1", diagnostic);
        Assert.Contains("requested_provider=CPUExecutionProvider", diagnostic);
        Assert.Contains("fallback_provider=Paddle CPU", diagnostic);
        Assert.Contains("error_type=RuntimeError", diagnostic);
        Assert.DoesNotContain("private", diagnostic);
    }

    [Fact]
    public void WorkerStderrKeepsTypedErrorAndStackWithoutNativeMessage()
    {
        const string message = """{"engine":"Surya","event":"error","stage":"recognize","error_type":"RuntimeError","frames":["surya_worker.py:113 recognize","private recognized text"],"message":"native exception data"}""";
        string diagnostic = Assert.IsType<string>(OcrDiagnosticLog.FormatWorkerDiagnostic(message));

        Assert.Contains("RuntimeError", diagnostic);
        Assert.Contains("surya_worker.py:113 recognize", diagnostic);
        Assert.DoesNotContain("private recognized text", diagnostic);
        Assert.DoesNotContain("native exception data", diagnostic);
    }

    [Fact]
    public void RetainsRecentMessagesWithinDiskAndSnapshotLimits()
    {
        var log = new OcrDiagnosticLog(LogPath);
        log.Write("worker", "initial message");
        string message = new('测', 7000);
        for (int index = 0; index < 200; index++)
            log.Write("worker", message);
        log.Write("worker", "most recent message");

        var snapshot = new OcrDiagnosticLog(LogPath).Read();
        Assert.DoesNotContain("initial message", snapshot);
        Assert.DoesNotContain('\ufffd', snapshot);
        Assert.Contains("most recent message", snapshot);
        Assert.InRange(sandbox.GetFiles().Sum(file => file.Length), 1, 1024 * 1024);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(snapshot), 1, 1024 * 1024);
    }

    [Fact]
    public void RetainsAnInMemorySnapshotWhenTheFileCannotBeOpened()
    {
        Directory.CreateDirectory(LogPath);
        var log = new OcrDiagnosticLog(LogPath);

        log.Write("worker", "model load failed");

        Assert.Contains("model load failed", log.Read());
    }

    [Fact]
    public void ConcurrentWritersRecordCompleteMessages()
    {
        var first = new OcrDiagnosticLog(LogPath);
        var second = new OcrDiagnosticLog(LogPath);
        Parallel.For(0, 40, index => (index % 2 == 0 ? first : second).Write("worker", $"message {{{index}}}"));

        string snapshot = first.Read();
        for (int index = 0; index < 40; index++)
            Assert.Contains($"message {{{index}}}", snapshot);
    }

    [Fact]
    public async Task WorkerLogsPreparationAndAcceleratorFallbackFailures()
    {
        var log = new OcrDiagnosticLog(LogPath);
        await using var worker = new OcrWorker(Path.Combine(sandbox.FullName, "missing-worker.py")) { Diagnostics = log };
        worker.UseDevice(OcrDevice.DirectMl);

        await Assert.ThrowsAsync<FileNotFoundException>(() => worker.PrepareAsync(CancellationToken.None));

        string snapshot = log.Read();
        Assert.Contains("prepare failed on DirectMl", snapshot);
        Assert.Contains("fallback to CPU", snapshot);
        Assert.Contains("prepare failed on Cpu", snapshot);
    }

    [Fact]
    public async Task InstallerLogsSetupFailuresBeforeLaunchingPython()
    {
        var log = new OcrDiagnosticLog(LogPath);
        using var http = new HttpClient();
        var installer = new OcrRuntimeInstaller(sandbox.FullName, sandbox.FullName, http) { Diagnostics = log };

        await Assert.ThrowsAsync<FileNotFoundException>(() => installer.EnsureAsync(OcrEngine.Surya, null, CancellationToken.None));

        string snapshot = log.Read();
        Assert.Contains("Surya", snapshot);
        Assert.Contains("FileNotFoundException", snapshot);
    }

    public void Dispose() => sandbox.Delete(recursive: true);
}
