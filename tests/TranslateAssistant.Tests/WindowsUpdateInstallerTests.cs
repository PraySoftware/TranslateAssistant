using System.Diagnostics;
using System.IO.Compression;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Tests;

public sealed class WindowsUpdateInstallerTests
{
    [Fact]
    public async Task HandoffRequiresPermissionAndWaitsForTheOldProcess()
    {
        using var files = new TestFiles();
        using var parent = Process.GetCurrentProcess();
        using var cancellation = new CancellationTokenSource();
        var plan = MakePlan(files) with { ParentId = parent.Id, ParentStartTime = parent.StartTime.ToUniversalTime().Ticks };
        Task waiting = WindowsUpdateInstaller.WaitForParentAsync(plan, cancellation.Token);

        Assert.True(File.Exists(Path.Combine(plan.Root, "ready")));
        Assert.False(waiting.IsCompleted);
        File.WriteAllText(Path.Combine(plan.Root, "apply"), "");
        await Task.Delay(250);
        Assert.False(waiting.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Fact]
    public async Task InstallationReportsProgressAndPreservesFilesOutsideThePackage()
    {
        using var files = new TestFiles();
        WindowsUpdatePlan plan = MakePlan(files);
        var progress = new ProgressCapture();
        bool restarted = false;

        await WindowsUpdateInstaller.ApplyAsync(plan, progress, () =>
        {
            restarted = true;
            Assert.Equal("updated", File.ReadAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe")));
            return Task.CompletedTask;
        });

        Assert.True(restarted);
        Assert.Equal("my project", File.ReadAllText(Path.Combine(plan.Target, "reader.taproj")));
        Assert.Equal([.5, 1], progress.Values);
    }

    [Fact]
    public async Task FailedRestartRestoresPreviousFilesAndRemovesNewFiles()
    {
        using var files = new TestFiles();
        WindowsUpdatePlan plan = MakePlan(files);

        await Assert.ThrowsAsync<IOException>(() => WindowsUpdateInstaller.ApplyAsync(plan, new ProgressCapture(),
            () => throw new IOException("Test launch failure")));

        Assert.Equal("old version", File.ReadAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe")));
        Assert.False(File.Exists(Path.Combine(plan.Target, "new.dll")));
        Assert.Equal("my project", File.ReadAllText(Path.Combine(plan.Target, "reader.taproj")));
    }

    [Fact]
    public async Task StagingRejectsAnArchiveEntryOutsideItsPackageDirectory()
    {
        using var files = new TestFiles();
        string zip = files.PathFor("update.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            using var entry = new StreamWriter(archive.CreateEntry("../out.txt").Open());
            entry.Write("outside");
        }
        var progress = new ProgressCapture();

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            WindowsUpdateInstaller.ExtractAsync(zip, files.PathFor("package"), progress, default));
        Assert.False(File.Exists(files.PathFor("out.txt")));
        Assert.Empty(progress.Values);
    }


    [Fact]
    public async Task FrameworkDependentUpdateRemovesStaleSelfContainedRuntimeDllsOnlyAtRoot()
    {
        using var files = new TestFiles();
        WindowsUpdatePlan plan = MakeSelfContainedToFrameworkPlan(files);

        await WindowsUpdateInstaller.ApplyAsync(plan, new ProgressCapture(), () => Task.CompletedTask);

        Assert.Equal("updated", File.ReadAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe")));
        Assert.Equal("updated dll", File.ReadAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.dll")));
        Assert.False(File.Exists(Path.Combine(plan.Target, "hostfxr.dll")));
        Assert.False(File.Exists(Path.Combine(plan.Target, "coreclr.dll")));
        Assert.False(File.Exists(Path.Combine(plan.Target, "System.Private.CoreLib.dll")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(plan.Target, "ocr", "keep.txt")));
    }

    [Fact]
    public async Task FailedRestartRestoresRemovedSelfContainedRuntimeDlls()
    {
        using var files = new TestFiles();
        WindowsUpdatePlan plan = MakeSelfContainedToFrameworkPlan(files);

        await Assert.ThrowsAsync<IOException>(() => WindowsUpdateInstaller.ApplyAsync(plan, new ProgressCapture(),
            () => throw new IOException("Test launch failure")));

        Assert.Equal("old version", File.ReadAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe")));
        Assert.Equal("old hostfxr", File.ReadAllText(Path.Combine(plan.Target, "hostfxr.dll")));
        Assert.Equal("old coreclr", File.ReadAllText(Path.Combine(plan.Target, "coreclr.dll")));
        Assert.Equal("old corelib", File.ReadAllText(Path.Combine(plan.Target, "System.Private.CoreLib.dll")));
        Assert.False(File.Exists(Path.Combine(plan.Target, "TranslateAssistant.Desktop.dll")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(plan.Target, "ocr", "keep.txt")));
    }

    private static WindowsUpdatePlan MakeSelfContainedToFrameworkPlan(TestFiles files)
    {
        var plan = new WindowsUpdatePlan(files.PathFor("staging"), files.PathFor("installed"), 0, 0, null);
        Directory.CreateDirectory(plan.PackageDirectory);
        Directory.CreateDirectory(plan.Target);
        File.WriteAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe"), "old version");
        File.WriteAllText(Path.Combine(plan.Target, "hostfxr.dll"), "old hostfxr");
        File.WriteAllText(Path.Combine(plan.Target, "coreclr.dll"), "old coreclr");
        File.WriteAllText(Path.Combine(plan.Target, "System.Private.CoreLib.dll"), "old corelib");
        Directory.CreateDirectory(Path.Combine(plan.Target, "ocr"));
        File.WriteAllText(Path.Combine(plan.Target, "ocr", "keep.txt"), "keep");
        File.WriteAllText(Path.Combine(plan.PackageDirectory, "TranslateAssistant.Desktop.exe"), "updated");
        File.WriteAllText(Path.Combine(plan.PackageDirectory, "TranslateAssistant.Desktop.dll"), "updated dll");
        return plan;
    }

    private static WindowsUpdatePlan MakePlan(TestFiles files)
    {
        var plan = new WindowsUpdatePlan(files.PathFor("staging"), files.PathFor("installed"), 0, 0, null);
        Directory.CreateDirectory(plan.PackageDirectory);
        Directory.CreateDirectory(plan.Target);
        File.WriteAllText(Path.Combine(plan.Target, "TranslateAssistant.Desktop.exe"), "old version");
        File.WriteAllText(Path.Combine(plan.Target, "reader.taproj"), "my project");
        File.WriteAllText(Path.Combine(plan.PackageDirectory, "TranslateAssistant.Desktop.exe"), "updated");
        File.WriteAllText(Path.Combine(plan.PackageDirectory, "new.dll"), "new");
        return plan;
    }

    private sealed class ProgressCapture : IProgress<double>
    {
        public List<double> Values { get; } = [];
        public void Report(double value) => Values.Add(value);
    }
}
