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
    public OcrDiagnosticLog? Diagnostics { get; set; }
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

    internal void Log(string category, string message) => Diagnostics?.Write($"{engineName} {category}", message);

    public async Task PrepareAsync(CancellationToken token, IProgress<string>? progress = null, bool korean = false)
    {
        bool reportProgress = progress is not null || Diagnostics is not null;
        await SendAsync("prepare", korean ? new { command = "prepare", reportProgress, korean = true } :
            new { command = "prepare", reportProgress }, reply => reply.Ready == true
            ? true : throw new InvalidDataException($"{engineName} 没有确认模型已就绪。"), token, progress);
    }

    internal Task<WorkerLine[]> RecognizeAsync(string bitmapPath, CancellationToken token, bool korean = false, bool selection = false) =>
        SendAsync(selection ? "selection inference" : "inference", new { path = bitmapPath, korean, selection }, reply => reply.Lines
            ?? throw new InvalidDataException($"{engineName} 响应缺少识别结果。"), token);

    private async Task<T> SendAsync<T>(string operation, object request, Func<WorkerReply, T> readResult, CancellationToken token,
        IProgress<string>? progress = null)
    {
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            try
            {
                return await ExchangeAsync(operation, request, readResult, token, progress).ConfigureAwait(false);
            }
            catch (Exception error) when (Device != OcrDevice.Cpu && !token.IsCancellationRequested && error is not OperationCanceledException)
            {
                Log("worker", $"{operation}: fallback to CPU after {Device} failure ({error.GetType().Name})");
                await StopAsync().ConfigureAwait(false);
                Device = OcrDevice.Cpu;
                progress?.Report("GPU 加速不可用，正在切换到 CPU…");
                return await ExchangeAsync(operation, request, readResult, token, progress).ConfigureAwait(false);
            }
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<T> ExchangeAsync<T>(string operation, object request, Func<WorkerReply, T> readResult, CancellationToken token,
        IProgress<string>? progress)
    {
        var elapsed = Stopwatch.StartNew();
        Log("worker", $"{operation} started on {Device}");
        try
        {
            if (process is null || process.HasExited)
            {
                await StopAsync().ConfigureAwait(false);
                process = Start();
            }

            string payload = JsonSerializer.Serialize(request);
            await process.StandardInput.WriteLineAsync(payload.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            while (true)
            {
                string? reply = await process.StandardOutput.ReadLineAsync(token);
                if (reply is null)
                {
                    string exitCode = process.HasExited ? process.ExitCode.ToString() : "unavailable";
                    Log("worker", $"{operation}: worker stdout closed before a reply, exit code {exitCode}");
                    throw new IOException($"{engineName} 进程意外退出，请重试识别。");
                }
                WorkerReply response = JsonSerializer.Deserialize<WorkerReply>(reply, JsonOptions)
                    ?? throw new InvalidDataException($"{engineName} 返回了空响应。");
                if (response.Error is not null)
                {
                    Log("worker", $"{operation}: worker returned an error");
                    throw new InvalidOperationException(response.Error);
                }
                if (response.Progress is not { } stage)
                {
                    T result = readResult(response);
                    string count = result is WorkerLine[] lines ? $", {lines.Length} lines" : "";
                    Log("worker", $"{operation} completed on {Device} in {elapsed.ElapsedMilliseconds} ms{count}");
                    return result;
                }
                if (operation == "prepare")
                    Log("progress", stage);
                progress?.Report(stage);
            }
        }
        catch (OperationCanceledException)
        {
            Log("worker", $"{operation} canceled after {elapsed.ElapsedMilliseconds} ms");
            throw;
        }
        catch (Exception error)
        {
            Log("worker", $"{operation} failed on {Device} after {elapsed.ElapsedMilliseconds} ms ({error.GetType().Name})");
            throw;
        }
    }

    private Process Start()
    {
        if (!File.Exists(scriptPath))
            throw new FileNotFoundException($"找不到 {engineName} 工作进程脚本。", scriptPath);

        string? configured = ConfiguredRuntime;
        var start = new ProcessStartInfo
        {
            FileName = configured ?? installedPython ?? (OperatingSystem.IsWindows() ? "python.exe" : "python3"),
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
        OcrDiagnosticLog? diagnostics = Diagnostics;
        child.ErrorDataReceived += (_, data) =>
        {
            // stderr and protocol responses arrive independently. The same filter applies throughout the process lifetime.
            if (data.Data is not { } message || OcrDiagnosticLog.FormatWorkerDiagnostic(message) is not { } safe)
                return;
            if (diagnostics is not null)
                diagnostics.Write($"{engineName} stderr", safe);
            else
                Trace.WriteLine(safe);
        };
        try
        {
            string runtimeSource = configured is not null ? "configured" : installedPython is not null ? "managed" : "PATH";
            Log("worker", $"starting Python ({runtimeSource}) {start.FileName}, device {Device}");
            if (!child.Start())
                throw new IOException($"无法启动 {engineName} 进程。");
            child.BeginErrorReadLine();
            return child;
        }
        catch (Win32Exception error)
        {
            child.Dispose();
            Log("worker", $"Python startup failed (native error {error.NativeErrorCode})");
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

    private async Task StopAsync()
    {
        Process? previous = process;
        process = null;
        if (previous is null)
            return;
        try
        {
            if (!previous.HasExited)
                previous.Kill(entireProcessTree: true);
            if (Diagnostics is not null)
                await previous.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // The worker can exit between the status check and Kill.
        }
        catch (TimeoutException)
        {
            Log("worker", "timed out draining worker stderr on shutdown");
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
            await StopAsync().ConfigureAwait(false);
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
            await StopAsync().ConfigureAwait(false);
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
