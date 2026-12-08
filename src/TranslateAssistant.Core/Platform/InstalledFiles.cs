namespace TranslateAssistant.Core.Platform;

public static class InstalledFiles
{
    private static readonly string? BundleContents = FindBundleContents();

    public static string ResourceDirectory(string name)
    {
        string primary = Path.Combine(BundleContents is null ? AppContext.BaseDirectory : Path.Combine(BundleContents, "Resources"), name);
        if (Directory.Exists(primary) || BundleContents is not null)
            return primary;

        // Allow local source builds (bin/Debug or bin/Release) to locate repo-root resources such as agent/.
        DirectoryInfo? current = Directory.GetParent(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        for (int depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
        {
            string candidate = Path.Combine(current.FullName, name);
            if (Directory.Exists(candidate))
                return candidate;
        }
        return primary;
    }

    public static string PiAgentExecutable => BundleContents is { } contents
        ? Path.Combine(contents, "Helpers", "node")
        : Path.Combine(ResourceDirectory("agent"), OperatingSystem.IsWindows() ? "node.exe" : "node");

    private static string? FindBundleContents()
    {
        if (!OperatingSystem.IsMacOS())
            return null;

        string executableDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        string? contents = Path.GetDirectoryName(executableDirectory);
        return contents is not null && Path.GetFileName(executableDirectory) == "MacOS" &&
            File.Exists(Path.Combine(contents, "Info.plist")) && Directory.Exists(Path.Combine(contents, "Resources"))
                ? contents : null;
    }
}
