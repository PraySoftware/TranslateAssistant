using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TranslateAssistant.Core.Ocr;

public enum OcrDevice { Cpu, DirectMl, Mps }

public sealed class OcrWorker(string scriptPath, string? pythonPath = null, string engineName = "PaddleOCR",
    string pythonVariable = "TRANSLATE_ASSISTANT_PYTHON", string environmentDirectory = ".venv") : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1);
    private Process? process;
    private string? installedPython;
    private bool disposed;

    public string? ConfiguredRuntime => pythonPath ?? ConfiguredPython() ?? (File.Exists(LocalPython()) ? LocalPython() : null);
    public OcrStorage? Storage { get; set; }
    public OcrDevice Device { get; private set; }

    public bool IsProcessRunning
    {
        get
        {
            try { return process is { HasExited: false }; }
            catch (InvalidOperationException) { return false; }
        }
    }

    public void UseInstalledRuntime(string interpreter) => installedPython = Path.GetFullPath(interpreter);

    public void UseDevice(OcrDevice device) => Device = device;

    public async Task PrepareAsync(CancellationToken token, IProgress<string>? progress = null, bool korean = false) =>
        await SendAsync(korean ? new { command = "prepare", reportProgress = progress is not null, korean = true } :
            new { command = "prepare", reportProgress = progress is not null }, reply => reply.Ready == true
            ? true : throw new InvalidDataException($"{engineName} 没有确认模型已就绪。"), token, progress);

    internal Task<WorkerLine[]> RecognizeAsync(string bitmapPath, CancellationToken token, bool korean = false) =>
        SendAsync(korean ? new { path = bitmapPath, korean = true } : new { path = bitmapPath }, reply => reply.Lines
            ?? throw new InvalidDataException($"{engineName} 响应缺少识别结果。"), token);

    private async Task<T> SendAsync<T>(object request, Func<WorkerReply, T> readResult, CancellationToken token,
        IProgress<string>? progress = null)
    {
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                return await ExchangeAsync(request, readResult, token, progress).ConfigureAwait(false);
            }
            catch (Exception error) when (Device != OcrDevice.Cpu && !token.IsCancellationRequested && error is not OperationCanceledException)
            {
                Trace.WriteLine($"{engineName} {Device}: {error.Message}");
                Stop();
                Device = OcrDevice.Cpu;
                progress?.Report("GPU 加速不可用，正在切换到 CPU…");
                return await ExchangeAsync(request, readResult, token, progress).ConfigureAwait(false);
            }
        }
        catch
        {
            Stop();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<T> ExchangeAsync<T>(object request, Func<WorkerReply, T> readResult, CancellationToken token,
        IProgress<string>? progress)
    {
        if (process is null || process.HasExited)
        {
            Stop();
            process = Start();
        }

        string payload = JsonSerializer.Serialize(request);
        await process.StandardInput.WriteLineAsync(payload.AsMemory(), token);
        await process.StandardInput.FlushAsync(token);
        while (true)
        {
            string reply = await process.StandardOutput.ReadLineAsync(token)
                ?? throw new IOException($"{engineName} 进程意外退出，请重试识别。");
            WorkerReply response = JsonSerializer.Deserialize<WorkerReply>(reply, JsonOptions)
                ?? throw new InvalidDataException($"{engineName} 返回了空响应。");
            if (response.Error is not null)
                throw new InvalidOperationException(response.Error);
            if (response.Progress is not { } stage)
                return readResult(response);
            progress?.Report(stage);
        }
    }

    private Process Start()
    {
        if (!File.Exists(scriptPath))
            throw new FileNotFoundException($"找不到 {engineName} 工作进程脚本。", scriptPath);

        var start = new ProcessStartInfo
        {
            FileName = ConfiguredRuntime ?? installedPython ?? (OperatingSystem.IsWindows() ? "python.exe" : "python3"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false)
        };
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add(scriptPath);
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["TRANSLATE_ASSISTANT_OCR_DEVICE"] = Device switch
        {
            OcrDevice.DirectMl => "dml",
            OcrDevice.Mps => "mps",
            _ => "cpu"
        };
        Storage?.ApplyTo(start);

        var child = new Process { StartInfo = start };
        child.ErrorDataReceived += (_, data) => { if (data.Data is not null) Trace.WriteLine(data.Data); };
        try
        {
            if (!child.Start())
                throw new IOException($"无法启动 {engineName} 进程。");
            child.BeginErrorReadLine();
            return child;
        }
        catch (Win32Exception error)
        {
            child.Dispose();
            throw new IOException($"无法启动 {engineName} 的 Python。", error);
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    private string LocalPython()
    {
        string venv = Path.Combine(Path.GetDirectoryName(scriptPath)!, environmentDirectory);
        return OperatingSystem.IsWindows() ? Path.Combine(venv, "Scripts", "python.exe") : Path.Combine(venv, "bin", "python");
    }

    private string? ConfiguredPython()
    {
        string? path = Environment.GetEnvironmentVariable(pythonVariable);
        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private void Stop()
    {
        Process? previous = process;
        process = null;
        if (previous is null)
            return;
        try
        {
            if (!previous.HasExited)
                previous.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The worker can exit between the status check and Kill.
        }
        finally
        {
            previous.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await gate.WaitAsync();
        try
        {
            disposed = true;
            Stop();
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task ReleaseProcessAsync(CancellationToken token)
    {
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Stop();
        }
        finally
        {
            gate.Release();
        }
    }

    private sealed record WorkerReply(WorkerLine[]? Lines, string? Error, bool? Ready, string? Progress);
    internal sealed record WorkerLine(string Text, double Score, double[][] Region, WorkerWord[] Words);
    internal sealed record WorkerWord(string Text, double[][] Region);
}
