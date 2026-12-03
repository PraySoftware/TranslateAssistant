using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

internal sealed record OcrRuntimeAsset(string Platform, string Archive, string Entry, string Sha256)
{
    // Digests from https://github.com/astral-sh/uv/releases/tag/0.13.9, also verified against the archives.
    internal static OcrRuntimeAsset ForCurrentPlatform() => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 when OperatingSystem.IsWindows() => new("win-x64", "uv-x86_64-pc-windows-msvc.zip",
            "uv.exe", "edd61f7f5728a56cc62455386661860bdfc7bab65872f39b0c25bdcc1d8e1beb"),
        Architecture.Arm64 when OperatingSystem.IsMacOS() => new("osx-arm64", "uv-aarch64-apple-darwin.tar.gz",
            "uv-aarch64-apple-darwin/uv", "5aeca67f2283f75235de40d0bd9c0a5bbc5fce23b6d48b3bf9fa1b2db08382ca"),
        Architecture.X64 when OperatingSystem.IsLinux() => new("linux-x64", "uv-x86_64-unknown-linux-gnu.tar.gz",
            "uv-x86_64-unknown-linux-gnu/uv", "a7fbaff2b9a271d85c1bdb540941090fd1ce011797b4abeb48e4dcd39c2471d5"),
        _ => throw new PlatformNotSupportedException("自动安装 OCR 支持 Windows x64、Apple Silicon Mac 和 Linux x64。")
    };
}

internal sealed class OcrRuntimeUv(string root, OcrRuntimeAsset asset, HttpClient http, OcrStorage? storage = null)
{
    internal const string Version = "0.13.9";
    private const string Release = "https://github.com/astral-sh/uv/releases/download/" + Version;
    private readonly string executable = Path.Combine(root, "tools", Version, Path.GetFileName(asset.Entry));

    internal async Task EnsureAsync(IProgress<string>? progress, CancellationToken token)
    {
        if (File.Exists(executable))
            return;

        progress?.Report("正在下载 OCR 环境安装工具…");
        var tools = Path.GetDirectoryName(executable)!;
        Directory.CreateDirectory(tools);
        var staging = storage?.CreateTemporarySubdirectory("translate-assistant-uv-") ??
            Directory.CreateTempSubdirectory("translate-assistant-uv-");
        var stagedExecutable = Path.Combine(tools, $"{Guid.NewGuid():N}.tmp");
        try
        {
            var archivePath = Path.Combine(staging.FullName, asset.Archive);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                using var response = await http.GetAsync($"{Release}/{asset.Archive}", HttpCompletionOption.ResponseHeadersRead,
                    deadline.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var download = File.Create(archivePath);
                await response.Content.CopyToAsync(download, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new IOException("下载 OCR 环境安装工具超时。请检查网络后重试。");
            }

            await using var archive = File.OpenRead(archivePath);
            string actual = Convert.ToHexString(await SHA256.HashDataAsync(archive, token).ConfigureAwait(false));
            if (!actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("OCR 环境安装工具的下载校验失败。请重试。");
            archive.Position = 0;
            await ExtractAsync(archive, stagedExecutable, token).ConfigureAwait(false);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(stagedExecutable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            token.ThrowIfCancellationRequested();
            File.Move(stagedExecutable, executable);
        }
        finally
        {
            OcrRuntimeInstaller.TryRemove(() => File.Delete(stagedExecutable));
            OcrRuntimeInstaller.TryRemove(() => staging.Delete(recursive: true));
        }
    }

    private async Task ExtractAsync(Stream archive, string output, CancellationToken token)
    {
        if (asset.Archive.EndsWith(".zip", StringComparison.Ordinal))
        {
            using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
            if (zip.GetEntry(asset.Entry) is not { } entry)
                throw new InvalidDataException("OCR 环境安装包缺少程序文件。");
            await using var source = entry.Open();
            await using var file = File.Create(output);
            await source.CopyToAsync(file, token).ConfigureAwait(false);
            return;
        }

        await using var gzip = new GZipStream(archive, CompressionMode.Decompress, leaveOpen: true);
        await using var tar = new TarReader(gzip, leaveOpen: true);
        while (await tar.GetNextEntryAsync(cancellationToken: token).ConfigureAwait(false) is { } entry)
        {
            if (entry.Name != asset.Entry || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                entry.DataStream is not { } source)
                continue;
            await using var file = File.Create(output);
            await source.CopyToAsync(file, token).ConfigureAwait(false);
            return;
        }
        throw new InvalidDataException("OCR 环境安装包缺少程序文件。");
    }

    internal async Task<string> RunAsync(string[] arguments, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = root,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in (string[])["--no-config", "--system-certs", "--no-progress", "--color", "never", .. arguments])
            start.ArgumentList.Add(argument);
        foreach (string key in start.Environment.Keys.Where(key => key.StartsWith("UV_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment.Remove("VIRTUAL_ENV");
        start.Environment.Remove("PYTHONHOME");
        start.Environment.Remove("PYTHONPATH");
        start.Environment["UV_CACHE_DIR"] = Path.Combine(root, "cache");
        start.Environment["UV_PYTHON_INSTALL_DIR"] = Path.Combine(root, "python");
        storage?.ApplyTo(start);

        using var process = Process.Start(start) ?? throw new IOException("无法启动 OCR 环境安装工具。");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            throw;
        }
        string diagnostics = (await error.ConfigureAwait(false)).Trim();
        if (process.ExitCode != 0)
        {
            Trace.WriteLine(diagnostics);
            const int maxLength = 1600;
            if (diagnostics.Length > maxLength)
                diagnostics = diagnostics[..maxLength];
            throw new IOException($"安装 OCR 环境失败（退出码 {process.ExitCode}）。{Environment.NewLine}{diagnostics}");
        }
        return await output.ConfigureAwait(false);
    }
}
