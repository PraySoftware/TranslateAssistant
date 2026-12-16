using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace TranslateAssistant.Core.Updates;

public sealed record WindowsUpdatePlan(string Root, string Target, int ParentId, long ParentStartTime, string? ProjectPath)
{
    public string PackageDirectory => Path.Combine(Root, "package");
}

public static class WindowsUpdateInstaller
{
    private const string ExecutableName = "TranslateAssistant.Desktop.exe";
    public const string InstallArgument = "--apply-staged-update";
    public const string CleanupArgument = "--clean-staged-update";

    public static async Task<WindowsUpdatePlan> PrepareAsync(DownloadedUpdate update,
        IProgress<double> progress, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !AppUpdateService.CanApplyInPlace())
            throw new PlatformNotSupportedException();
        if (!update.ChecksumVerified)
            throw new InvalidDataException("自动安装需要通过 SHA-256 校验的安装包。");

        string target = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        using var parent = Process.GetCurrentProcess();
        string root = Path.Combine(Path.GetDirectoryName(update.ZipPath)!, $"install-{Guid.NewGuid():N}");
        var plan = new WindowsUpdatePlan(root, target, parent.Id, parent.StartTime.ToUniversalTime().Ticks, null);
        try
        {
            await Task.Run(async () =>
            {
                // A protected installation directory should fail here while the current app is still open.
                using (File.Create(Path.Combine(target, $".update-probe-{Guid.NewGuid():N}"), 1, FileOptions.DeleteOnClose)) { }
                await ExtractAsync(update.ZipPath, plan.PackageDirectory, progress, token).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
            return plan;
        }
        catch
        {
            TryDelete(root);
            throw;
        }
    }

    internal static async Task ExtractAsync(string zipPath, string destination, IProgress<double> progress, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(zipPath);
        long total = Math.Max(1, archive.Entries.Sum(entry => entry.Length));
        long copied = 0;
        Directory.CreateDirectory(destination);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            token.ThrowIfCancellationRequested();
            string file = ChildPath(destination, entry.FullName);
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(file);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await using Stream input = entry.Open();
            await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true);
            await input.CopyToAsync(output, token).ConfigureAwait(false);
            copied += entry.Length;
            progress.Report((double)copied / total);
        }
        if (!File.Exists(Path.Combine(destination, ExecutableName)))
            throw new InvalidDataException("安装包缺少 Windows 主程序。");
    }

    public static async Task LaunchAsync(WindowsUpdatePlan plan, CancellationToken token)
    {
        await File.WriteAllTextAsync(Path.Combine(plan.Root, "plan.json"), JsonSerializer.Serialize(plan), token).ConfigureAwait(false);
        var info = new ProcessStartInfo(Path.Combine(plan.PackageDirectory, ExecutableName))
        {
            WorkingDirectory = plan.PackageDirectory,
            UseShellExecute = false,
            ArgumentList = { InstallArgument, plan.Root }
        };
        using Process process = Process.Start(info) ?? throw new IOException("无法启动更新程序。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            while (!File.Exists(Path.Combine(plan.Root, "ready")))
            {
                if (process.HasExited)
                    throw new IOException("更新程序在就绪前已退出。");
                await Task.Delay(150, timeout.Token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.WriteAllText(Path.Combine(plan.Root, "apply"), "");
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            throw;
        }
    }

    public static WindowsUpdatePlan Load(string root)
    {
        if (!OperatingSystem.IsWindows() || !IsUpdateRoot(root))
            throw new InvalidDataException("更新暂存目录无效。");
        var plan = JsonSerializer.Deserialize<WindowsUpdatePlan>(File.ReadAllText(Path.Combine(root, "plan.json")));
        if (plan is null || !SamePath(root, plan.Root) || !SamePath(AppContext.BaseDirectory, plan.PackageDirectory) ||
            !AppUpdateService.CanApplyInPlace(plan.Target) || SamePath(plan.Target, plan.PackageDirectory))
            throw new InvalidDataException("更新计划无效。");
        return plan;
    }

    public static async Task WaitForParentAsync(WindowsUpdatePlan plan, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        File.WriteAllText(Path.Combine(plan.Root, "ready"), "");
        while (!File.Exists(Path.Combine(plan.Root, "apply")))
            await Task.Delay(150, timeout.Token).ConfigureAwait(false);
        Process parent;
        try { parent = Process.GetProcessById(plan.ParentId); }
        catch (ArgumentException) { return; }
        using (parent)
        {
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != plan.ParentStartTime)
                return;
            await parent.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
    }

    // Restart is included in the transaction. A failed launch restores the previous installation.
    public static async Task ApplyAsync(WindowsUpdatePlan plan, IProgress<double> progress, Func<Task> restart)
    {
        using var updateLock = new FileStream(Path.Combine(plan.Target, ".translateassistant-update.lock"),
            FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        string[] files = Directory.GetFiles(plan.PackageDirectory, "*", SearchOption.AllDirectories);
        var replaced = new List<(string Target, string? Backup)>();
        string backupRoot = Path.Combine(plan.Root, "backup");
        try
        {
            bool newIsFrameworkDependent = !File.Exists(Path.Combine(plan.PackageDirectory, "hostfxr.dll")) &&
                !File.Exists(Path.Combine(plan.PackageDirectory, "coreclr.dll"));
            bool targetWasSelfContained = File.Exists(Path.Combine(plan.Target, "hostfxr.dll")) ||
                File.Exists(Path.Combine(plan.Target, "coreclr.dll"));
            if (newIsFrameworkDependent && targetWasSelfContained)
            {
                // Remove stale self-contained runtime DLLs from the old installation root.
                var packageRootFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string packageFile in Directory.GetFiles(plan.PackageDirectory, "*", SearchOption.TopDirectoryOnly))
                    packageRootFiles.Add(Path.GetFileName(packageFile));
                foreach (string stale in Directory.GetFiles(plan.Target, "*.dll", SearchOption.TopDirectoryOnly))
                {
                    if (packageRootFiles.Contains(Path.GetFileName(stale)))
                        continue;
                    RejectReparsePoints(plan.Target, stale);
                    string relative = Path.GetRelativePath(plan.Target, stale);
                    string backup = ChildPath(backupRoot, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(stale, backup);
                    replaced.Add((stale, backup));
                    File.Delete(stale);
                }
            }

            for (int index = 0; index < files.Length; index++)
            {
                string relative = Path.GetRelativePath(plan.PackageDirectory, files[index]);
                string target = ChildPath(plan.Target, relative);
                RejectReparsePoints(plan.Target, target);
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = ChildPath(backupRoot, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(target, backup);
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                ReplaceFile(files[index], target);
                replaced.Add((target, backup));
                progress.Report((index + 1d) / files.Length);
            }
            await restart().ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            var rollbackErrors = new List<Exception>();
            for (int index = replaced.Count - 1; index >= 0; index--)
            {
                var (target, backup) = replaced[index];
                try
                {
                    if (backup is null)
                        File.Delete(target);
                    else
                        ReplaceFile(backup, target);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    rollbackErrors.Add(error);
                }
            }
            if (rollbackErrors.Count != 0)
                throw new AggregateException("更新失败，部分文件未能自动恢复。", [failure, .. rollbackErrors]);
            throw;
        }
    }

    public static Process Restart(WindowsUpdatePlan plan, bool cleanup)
    {
        var info = new ProcessStartInfo(Path.Combine(plan.Target, ExecutableName))
        {
            WorkingDirectory = plan.Target,
            UseShellExecute = false
        };
        if (cleanup)
        {
            info.ArgumentList.Add(CleanupArgument);
            info.ArgumentList.Add(plan.Root);
            info.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        if (plan.ProjectPath is { } path && File.Exists(path))
            info.ArgumentList.Add(path);
        return Process.Start(info) ?? throw new IOException("无法重新启动 TranslateAssistant。");
    }

    public static async Task CleanupAsync(string root, int installerId)
    {
        if (!IsUpdateRoot(root) || installerId == Environment.ProcessId)
            return;
        try
        {
            using Process installer = Process.GetProcessById(installerId);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            await installer.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (ArgumentException) { }
        catch (OperationCanceledException) { return; }
        TryDelete(root);
    }

    public static void Discard(WindowsUpdatePlan plan)
    {
        if (IsUpdateRoot(plan.Root))
            TryDelete(plan.Root);
    }

    private static bool IsUpdateRoot(string root)
    {
        if (!Path.IsPathFullyQualified(root))
            return false;
        string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslateAssistant", "updates");
        string relative = Path.GetRelativePath(cache, root);
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        return parts.Length == 2 && parts[0] != ".." && parts[1].StartsWith("install-", StringComparison.Ordinal) &&
            Guid.TryParseExact(parts[1][8..], "N", out _);
    }

    private static string ChildPath(string root, string relative)
    {
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        string full = Path.GetFullPath(Path.Combine(prefix, relative));
        if (!full.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("安装包包含无效的文件路径。");
        return full;
    }

    private static bool SamePath(string first, string second) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);

    private static void RejectReparsePoints(string root, string path)
    {
        for (string current = path; !SamePath(current, root); current = Path.GetDirectoryName(current)!)
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("安装目录中的文件或子目录链接阻止了自动更新。");
    }

    private static void ReplaceFile(string source, string destination)
    {
        string temp = Path.Combine(Path.GetDirectoryName(destination)!, $".update-{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(source, temp);
            File.Move(temp, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void TryDelete(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
