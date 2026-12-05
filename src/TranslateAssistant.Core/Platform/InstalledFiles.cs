namespace TranslateAssistant.Core.Platform;

public static class InstalledFiles
{
    private static readonly string? BundleContents = FindBundleContents();

    public static string ResourceDirectory(string name) =>
        Path.Combine(BundleContents is null ? AppContext.BaseDirectory : Path.Combine(BundleContents, "Resources"), name);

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
