using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

public enum OcrEngine { Paddle, Surya }

public sealed class OcrRuntimeInstaller
{
    private const string PythonVersion = "3.12.16";
    private const int InstallRecipeVersion = 1;
    private const string PyPi = "https://pypi.org/simple";
    private const string TorchCpu = "https://download.pytorch.org/whl/cpu";
    private static readonly HttpClient Downloads = new() { Timeout = TimeSpan.FromMinutes(10) };
    private readonly string ocrDirectory;
    private readonly string dataDirectory;
    private readonly HttpClient http;
    private readonly OcrStorage? storage;

    public OcrDiagnosticLog? Diagnostics { get; set; }

    public OcrRuntimeInstaller(string ocrDirectory) : this(ocrDirectory, DefaultDataDirectory(), Downloads) { }

    public OcrRuntimeInstaller(string ocrDirectory, OcrStorage storage) : this(ocrDirectory, storage.RuntimeDirectory, Downloads) =>
        this.storage = storage;

    internal OcrRuntimeInstaller(string ocrDirectory, string dataDirectory, HttpClient http)
    {
        this.ocrDirectory = Path.GetFullPath(ocrDirectory);
        this.dataDirectory = Path.GetFullPath(dataDirectory);
        this.http = http;
    }

    public Task<string> EnsureAsync(OcrEngine engine, IProgress<string>? progress, CancellationToken token) => engine switch
    {
        OcrEngine.Paddle => EnsureRuntimeAsync("Paddle", "PaddleOCR", "requirements.txt", progress, token),
        OcrEngine.Surya => EnsureRuntimeAsync("Surya", "Surya OCR", "surya-requirements.txt", progress, token),
        _ => throw new ArgumentOutOfRangeException(nameof(engine))
    };

    private async Task<string> EnsureRuntimeAsync(string profile, string name, string requirementName,
        IProgress<string>? progress, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        Diagnostics?.Write($"{name} installer", $"checking Python {PythonVersion} runtime in {dataDirectory}");
        try
        {
            string python = await InstallRuntimeAsync(profile, name, requirementName, progress, token).ConfigureAwait(false);
            Diagnostics?.Write($"{name} installer", $"runtime ready after {elapsed.ElapsedMilliseconds} ms: {python}");
            return python;
        }
        catch (OperationCanceledException)
        {
            Diagnostics?.Write($"{name} installer", $"setup canceled after {elapsed.ElapsedMilliseconds} ms");
            throw;
        }
        catch (Exception error)
        {
            Diagnostics?.Write($"{name} installer", $"setup failed after {elapsed.ElapsedMilliseconds} ms ({error.GetType().Name}): {error.Message}");
            throw;
        }
    }

    private async Task<string> InstallRuntimeAsync(string profile, string name, string requirementName,
        IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var requirements = Path.Combine(ocrDirectory, requirementName);
        if (!File.Exists(requirements))
            throw new FileNotFoundException($"找不到 {name} 的依赖清单。", requirements);

        var asset = OcrRuntimeAsset.ForCurrentPlatform();
        var root = Path.Combine(dataDirectory, asset.Platform);
        var environmentRoot = Path.Combine(root, "venvs");
        var requirementsBytes = await File.ReadAllBytesAsync(requirements, token).ConfigureAwait(false);
        if (profile == "Paddle" && OperatingSystem.IsMacOS())
        {
            // Windows already has the CPU provider in its DirectML wheel. Keep its existing runtime receipt valid.
            requirementsBytes = [.. requirementsBytes, .. "\nonnxruntime==1.24.4\n"u8];
        }
        var requirementsHash = Convert.ToHexString(SHA256.HashData(requirementsBytes));
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{InstallRecipeVersion}/{OcrRuntimeUv.Version}/{PythonVersion}/{profile}/{requirementsHash}")));
        string environmentKey = $"{profile.ToLowerInvariant()}-{fingerprint[..16]}";
        string readyFile = Path.Combine(environmentRoot, environmentKey + ".ready");

        if (ReadReady() is { } cached)
            return cached;

        Directory.CreateDirectory(environmentRoot);
        await using var environmentLock = await AcquireLockAsync(Path.Combine(root, $"{profile}.lock"), token).ConfigureAwait(false);
        if (ReadReady() is { } installed)
            return installed;

        var tool = new OcrRuntimeUv(root, asset, http, storage, Diagnostics, name);
        string basePython;
        await using (await AcquireLockAsync(Path.Combine(root, "python.lock"), token).ConfigureAwait(false))
        {
            await tool.EnsureAsync(progress, token).ConfigureAwait(false);
            Report("正在准备 Python 3.12…");
            await tool.RunAsync(["python", "install", PythonVersion, "--no-bin", "--no-registry"], token).ConfigureAwait(false);
            basePython = (await tool.RunAsync(["python", "find", PythonVersion, "--managed-python", "--no-project",
                "--no-python-downloads"], token).ConfigureAwait(false)).Trim();
            if (!Path.IsPathFullyQualified(basePython) || !File.Exists(basePython))
                throw new IOException("无法找到已安装的 Python 3.12 解释器。");
        }

        // Venvs contain absolute paths. Build each attempt in its final location and publish only its receipt.
        string directoryName = $"{environmentKey}-{Guid.NewGuid():N}";
        var directory = Path.Combine(environmentRoot, directoryName);
        var python = VenvPython(directory);
        var pendingReceipt = directory + ".pending";
        try
        {
            Report($"正在创建 {name} 的独立环境…");
            await tool.RunAsync(["venv", "--python", basePython, directory], token).ConfigureAwait(false);
            var snapshot = Path.Combine(directory, "requirements.txt");
            await File.WriteAllBytesAsync(snapshot, requirementsBytes, token).ConfigureAwait(false);

            Report($"正在下载和安装 {name} 的依赖…");
            string[] indexes = profile == "Surya" && !OperatingSystem.IsMacOS() ? ["--index", TorchCpu] : [];
            await tool.RunAsync(["pip", "install", "--python", python, "--default-index", PyPi, .. indexes,
                "-r", snapshot], token).ConfigureAwait(false);
            await tool.RunAsync(["pip", "check", "--python", python], token).ConfigureAwait(false);
            if (!File.Exists(python) || !File.Exists(Path.Combine(directory, "pyvenv.cfg")))
                throw new IOException($"无法找到 {name} 环境的 Python 解释器。");

            await File.WriteAllLinesAsync(pendingReceipt, [fingerprint, directoryName, basePython], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(pendingReceipt, readyFile, overwrite: true);
            return python;
        }
        catch
        {
            if (Directory.Exists(directory))
                TryRemove(() => Directory.Delete(directory, recursive: true));
            TryRemove(() => File.Delete(pendingReceipt));
            throw;
        }

        void Report(string stage)
        {
            Diagnostics?.Write($"{name} installer", stage);
            progress?.Report(stage);
        }

        string? ReadReady()
        {
            if (!File.Exists(readyFile))
                return null;
            string[] receipt = File.ReadAllLines(readyFile);
            if (receipt.Length != 3 || receipt[0] != fingerprint || Path.GetFileName(receipt[1]) != receipt[1] ||
                !receipt[1].StartsWith(environmentKey + "-", StringComparison.Ordinal) ||
                !Path.IsPathFullyQualified(receipt[2]) || !File.Exists(receipt[2]))
                return null;
            var existingDirectory = Path.Combine(environmentRoot, receipt[1]);
            var existingPython = VenvPython(existingDirectory);
            return File.Exists(existingPython) && File.Exists(Path.Combine(existingDirectory, "pyvenv.cfg")) ? existingPython : null;
        }
    }

    private static string DefaultDataDirectory()
    {
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(localData))
            throw new IOException("无法找到用户数据目录。");
        return Path.Combine(localData, "TranslateAssistant", "ocr");
    }

    private static string VenvPython(string directory) => OperatingSystem.IsWindows()
        ? Path.Combine(directory, "Scripts", "python.exe") : Path.Combine(directory, "bin", "python");

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (File.Exists(path)) { await Task.Delay(200, token).ConfigureAwait(false); }
        }
    }

    internal static void TryRemove(Action remove)
    {
        try { remove(); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
