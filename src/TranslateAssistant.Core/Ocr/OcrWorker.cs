using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace TranslateAssistant.Core.Ocr;

public sealed class OcrWorker(string scriptPath, string? pythonPath = null, string engineName = "PaddleOCR",
    string pythonVariable = "TRANSLATE_ASSISTANT_PYTHON", string environmentDirectory = ".venv") : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim gate = new(1);
    private Process? process;
    private bool disposed;

    public bool HasConfiguredRuntime => pythonPath is not null || ConfiguredPython() is not null || File.Exists(LocalPython());

    internal async Task<WorkerLine[]> RecognizeAsync(string bitmapPath, CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (process is null || process.HasExited)
            {
                Stop();
                process = Start();
            }

            string payload = JsonSerializer.Serialize(new { path = bitmapPath });
            await process.StandardInput.WriteLineAsync(payload.AsMemory(), token);
            await process.StandardInput.FlushAsync(token);
            string reply = await process.StandardOutput.ReadLineAsync(token)
                ?? throw new IOException($"{engineName} 进程意外退出。请检查其 Python 环境。");
            WorkerReply response = JsonSerializer.Deserialize<WorkerReply>(reply, JsonOptions)
                ?? throw new InvalidDataException($"{engineName} 返回了空响应。");
            if (response.Error is not null)
                throw new InvalidOperationException(response.Error);
            return response.Lines ?? throw new InvalidDataException($"{engineName} 响应缺少识别结果。");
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

    private Process Start()
    {
        if (!File.Exists(scriptPath))
            throw new FileNotFoundException($"找不到 {engineName} 工作进程脚本。", scriptPath);

        var start = new ProcessStartInfo
        {
            FileName = pythonPath ?? LocatePython(),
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
            throw new IOException($"找不到 {engineName} 的 Python。请安装依赖或设置 {pythonVariable}。", error);
        }
        catch
        {
            child.Dispose();
            throw;
        }
    }

    private string LocatePython()
    {
        if (ConfiguredPython() is { } configured)
            return configured;
        string local = LocalPython();
        return File.Exists(local) ? local : OperatingSystem.IsWindows() ? "python.exe" : "python3";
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

    private sealed record WorkerReply(WorkerLine[]? Lines, string? Error);
    internal sealed record WorkerLine(string Text, double Score, double[][] Region, WorkerWord[] Words);
    internal sealed record WorkerWord(string Text, double[][] Region);
}
