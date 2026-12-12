using System.Diagnostics;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ProEdit.OpenXml;
using Document = ProEdit.Documents.Document;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordFiles
{
    public static bool Supports(string path) => Extension(path) is ".docx" or ".doc" or ".odt";
    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    public static async Task<Document> LoadAsync(string path)
    {
        if (!Supports(path))
            throw new InvalidDataException(Ui.Text("请选择 DOCX、DOC 或 ODT 文档。"));
        if (Extension(path) == ".docx")
            return new DocxImporter().Load(path);

        var work = Directory.CreateTempSubdirectory("ta-word-");
        try
        {
            var source = Path.Combine(work.FullName, "source" + Extension(path));
            File.Copy(path, source);
            var converted = await ConvertAsync(source, ".docx");
            return new DocxImporter().Load(converted);
        }
        finally { Cleanup(work); }
    }

    public static async Task SaveAsync(Document document, string path)
    {
        if (!Supports(path))
            throw new InvalidDataException(Ui.Text("请选择 DOCX、DOC 或 ODT 文档。"));
        var extension = Extension(path);
        var work = Directory.CreateTempSubdirectory("ta-word-");
        var output = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".ta-{Guid.NewGuid():N}.tmp");
        try
        {
            var docx = Path.Combine(work.FullName, "document.docx");
            new DocxExporter().Save(document, docx);
            FixNumbering(docx);
            string ready = extension == ".docx" ? docx : await ConvertAsync(docx, extension);
            // Stage the completed file on the target volume, even when the temp folder is on another drive.
            File.Copy(ready, output);
            File.Move(output, path, overwrite: true);
        }
        finally
        {
            Cleanup(work);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    // ProEdit 0.1.0 appends w:suff after w:lvlJc. CT_Lvl requires it before w:lvlText.
    private static void FixNumbering(string path)
    {
        using var package = WordprocessingDocument.Open(path, true);
        var numbering = package.MainDocumentPart?.NumberingDefinitionsPart?.Numbering;
        if (numbering is null) return;
        foreach (var level in numbering.Descendants<Level>())
        {
            if (level.GetFirstChild<LevelSuffix>() is not { } suffix ||
                level.GetFirstChild<LevelText>() is not { } text) continue;
            suffix.Remove();
            level.InsertBefore(suffix, text);
        }
        numbering.Save();
    }

    private static async Task<string> ConvertAsync(string input, string extension)
    {
        var folder = Path.GetDirectoryName(input)!;
        var profile = Directory.CreateDirectory(Path.Combine(folder, "profile"));
        var filter = extension switch
        {
            ".doc" => "doc:MS Word 97",
            ".odt" => "odt:writer8",
            ".docx" => "docx:Office Open XML Text",
            _ => throw new ArgumentOutOfRangeException(nameof(extension))
        };
        var start = new ProcessStartInfo(FindLibreOffice() ??
            throw new FileNotFoundException(Ui.Text("读写 DOC 和 ODT 需要安装 LibreOffice Writer。")))
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = folder, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-env:UserInstallation=" + new Uri(profile.FullName).AbsoluteUri,
                "--headless", "--nologo", "--norestore", "--convert-to", filter, "--outdir", folder, input }
        };
        using var process = Process.Start(start) ?? throw new IOException(Ui.Text("无法启动 LibreOffice。"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null, timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
            await Task.WhenAll(stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            throw new TimeoutException(Ui.Text("LibreOffice 转换超时。"));
        }
        string converted = Path.ChangeExtension(input, extension);
        if (process.ExitCode != 0 || new FileInfo(converted) is not { Exists: true, Length: > 0 })
            throw new InvalidDataException(Ui.Text("LibreOffice 转换失败，请检查文档是否损坏或加密。"));
        return converted;
    }

    internal static string? FindLibreOffice()
    {
        var directories = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                directories.Add(Path.Combine(Environment.GetFolderPath(root), "LibreOffice", "program"));
        }
        else if (OperatingSystem.IsMacOS())
        {
            directories.Add("/Applications/LibreOffice.app/Contents/MacOS");
            directories.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "Applications/LibreOffice.app/Contents/MacOS"));
        }
        else directories.AddRange(["/usr/bin", "/usr/local/bin", "/snap/bin"]);
        directories.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        string[] names = OperatingSystem.IsWindows() ? ["soffice.com", "soffice.exe"] : ["soffice", "libreoffice"];
        return directories.Where(Path.IsPathFullyQualified)
            .SelectMany(dir => names.Select(name => Path.Combine(dir, name))).FirstOrDefault(File.Exists);
    }

    private static void Cleanup(DirectoryInfo work)
    {
        try { work.Delete(recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            App.Log.Write("排版", "清理临时文件", "失败", error: error);
        }
    }
}
