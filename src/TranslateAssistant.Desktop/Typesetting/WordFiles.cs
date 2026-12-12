using System.Diagnostics;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ProEdit.OpenXml;
using ProEdit.Editing;
using ImageInline = ProEdit.Documents.ImageInline;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using Document = ProEdit.Documents.Document;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordFiles
{
    public static bool Supports(string path) => Extension(path) is ".docx" or ".doc" or ".odt";
    private static string Extension(string path) => Path.GetExtension(path).ToLowerInvariant();

    public static async Task<byte[]> EncodeAsync(Document document)
    {
        var work = Directory.CreateTempSubdirectory("ta-pack-");
        try
        {
            string path = Path.Combine(work.FullName, "edition.docx");
            await SaveAsync(document, path);
            return await File.ReadAllBytesAsync(path);
        }
        finally { Cleanup(work); }
    }

    public static async Task<Document> DecodeAsync(ReadOnlyMemory<byte> content)
    {
        var work = Directory.CreateTempSubdirectory("ta-unpack-");
        try
        {
            string path = Path.Combine(work.FullName, "edition.docx");
            await File.WriteAllBytesAsync(path, content);
            return ImportDocx(path);
        }
        finally { Cleanup(work); }
    }

    public static async Task ExportAsync(ReadOnlyMemory<byte> content, string path)
    {
        if (Extension(path) != ".docx")
        {
            await SaveAsync(await DecodeAsync(content), path);
            return;
        }
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".ta-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, content);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task<Document> LoadAsync(string path)
    {
        if (!Supports(path))
            throw new InvalidDataException(Ui.Text("请选择 DOCX、DOC 或 ODT 文档。"));
        if (Extension(path) == ".docx")
            return ImportDocx(path);

        var work = Directory.CreateTempSubdirectory("ta-word-");
        try
        {
            var source = Path.Combine(work.FullName, "source" + Extension(path));
            File.Copy(path, source);
            var converted = await ConvertAsync(source, ".docx");
            return ImportDocx(converted);
        }
        finally { Cleanup(work); }
    }

    // Word normalizes wrap polygons to a 21600-unit square. ProEdit 0.1
    // interprets those coordinates as EMUs. For the standard rectangle let
    // ProEdit use the actual image bounds, including after interactive resizing.
    private const int WrapExtent = 21600;

    private static Document ImportDocx(string path)
    {
        var document = new DocxImporter().Load(path);
        const float side = WrapExtent / 9525f;
        foreach (var paragraph in DocumentEditHelpers.BuildParagraphList(document))
        foreach (var item in paragraph.FloatingObjects)
        {
            if (item.Content is ImageInline && item.Anchor.WrapPolygon is { } polygon && polygon.Points is
                [{ X: 0, Y: 0 }, { X: side, Y: 0 }, { X: side, Y: side }, { X: 0, Y: side }, { X: 0, Y: 0 }])
                item.Anchor.WrapPolygon = null;
        }
        return document;
    }

    public static void Backup(string path, bool enabled)
    {
        if (!enabled || !File.Exists(path)) return;
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(path, temp);
            File.Move(temp, path + ".bak", true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static async Task SaveAsync(Document document, string path, bool backup = false)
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
            PrepareDocx(docx);
            string ready = extension == ".docx" ? docx : await ConvertAsync(docx, extension);
            // Stage the completed file on the target volume, even when the temp folder is on another drive.
            File.Copy(ready, output);
            Backup(path, backup);
            File.Move(output, path, overwrite: true);
        }
        finally
        {
            Cleanup(work);
            if (File.Exists(output)) File.Delete(output);
        }
    }

    private static void PrepareDocx(string path)
    {
        using var package = WordprocessingDocument.Open(path, true);
        var main = package.MainDocumentPart!;
        // Both wrapping modes require a polygon in DOCX, even for a rectangular image.
        foreach (var wrap in main.Document!.Descendants().Where(e => e is DW.WrapTight or DW.WrapThrough).ToArray())
        {
            if (wrap.GetFirstChild<DW.WrapPolygon>() is not null) continue;
            wrap.PrependChild(new DW.WrapPolygon(
                new DW.StartPoint { X = 0L, Y = 0L },
                new DW.LineTo { X = WrapExtent, Y = 0L },
                new DW.LineTo { X = WrapExtent, Y = WrapExtent },
                new DW.LineTo { X = 0L, Y = WrapExtent },
                new DW.LineTo { X = 0L, Y = 0L }));
        }

        // ProEdit 0.1.0 appends w:suff after w:lvlJc. CT_Lvl requires it before w:lvlText.
        var numbering = main.NumberingDefinitionsPart?.Numbering;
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
