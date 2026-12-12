using System.Buffers;
using System.IO.Compression;
using System.Text.Json;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Projects;

public sealed class OpenedProject : IDisposable
{
    private readonly DirectoryInfo directory;

    internal OpenedProject(DirectoryInfo directory, string pdfPath, ProjectState state)
    {
        this.directory = directory;
        PdfPath = pdfPath;
        State = state;
    }

    public string PdfPath { get; }
    public ProjectState State { get; }

    public void Dispose() => ProjectArchive.DeleteTemporaryDirectory(directory);
}

public static class ProjectArchive
{
    public const string Extension = ".taproj";
    private const string PdfEntry = "document.pdf";
    private const string ProjectEntry = "project.json";
    private const int FormatVersion = 3;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public static async Task SaveAsync(string target, string pdfPath, ProjectState state, CancellationToken token = default,
        IProgress<double>? progress = null)
    {
        if (!Path.GetExtension(target).Equals(Extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"工程文件需使用 {Extension} 扩展名。", nameof(target));
        target = Path.GetFullPath(target);
        if (target.Equals(Path.GetFullPath(pdfPath), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("工程文件必须保存到独立路径。", nameof(target));

        token.ThrowIfCancellationRequested();
        string temporary = Path.Combine(Path.GetDirectoryName(target)!, $".translate-assistant-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = OpenFile(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    // PDFs already contain compressed streams. Deflating them again costs seconds
                    // on a large scan while shrinking the file by only a few percent, so store the
                    // bytes as-is and spend the time on disk I/O instead.
                    await using (Stream entry = archive.CreateEntry(PdfEntry, CompressionLevel.NoCompression).Open())
                    await using (var source = OpenFile(pdfPath, FileMode.Open, FileAccess.Read))
                    {
                        await CopyWithProgressAsync(source, entry, progress, token);
                    }

                    ProjectDocument.Validate(state.Documents);
                    foreach (var doc in (state.Documents ?? []).Values)
                    {
                        await using var entry = archive.CreateEntry(doc.Path, CompressionLevel.NoCompression).Open();
                        await entry.WriteAsync(doc.Content, token);
                    }

                    // OCR JSON compresses well even at Fastest; save latency matters more here.
                    // AI chat history is intentionally kept out of saved project archives, while terminology follows the project.
                    await using Stream json = archive.CreateEntry(ProjectEntry, CompressionLevel.Fastest).Open();
                    ProjectState persisted = state with { AssistantConversations = null };
                    bool versionTwo = persisted.GitSync is not null || persisted.GitPdfUrl is not null ||
                        persisted.SentenceLayouts is { Count: > 0 } || persisted.Terminology is { Count: > 0 };
                    await JsonSerializer.SerializeAsync(json, new Manifest(persisted.Documents is { Count: > 0 } ? FormatVersion : versionTwo ? 2 : 1, persisted), JsonOptions, token);
                }
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static async Task CopyWithProgressAsync(Stream source, Stream destination, IProgress<double>? progress,
        CancellationToken token)
    {
        long length = source.Length;
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            long copied = 0;
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), token).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                copied += read;
                if (length > 0)
                    progress?.Report((double)copied / length);
            }
            progress?.Report(1);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static async Task<OpenedProject> OpenAsync(string path, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        await using var input = OpenFile(path, FileMode.Open, FileAccess.Read);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read, leaveOpen: true);
        var jsonEntry = RequiredEntry(archive, ProjectEntry);
        var pdfEntry = RequiredEntry(archive, PdfEntry);
        await using var json = jsonEntry.Open();
        Manifest manifest;
        try
        {
            manifest = await JsonSerializer.DeserializeAsync<Manifest>(json, JsonOptions, token)
                ?? throw new InvalidDataException("工程数据为空。");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("工程数据损坏。", error);
        }
        if (manifest.FormatVersion is not (1 or 2 or FormatVersion))
            throw new InvalidDataException($"当前应用不支持工程格式版本 {manifest.FormatVersion}。");

        if (manifest.State.Documents is { } documents)
        {
            long total = 0;
            foreach (var (id, doc) in documents.ToArray())
            {
                if (doc is null || doc.Id != id) throw new InvalidDataException("工程文档索引损坏。");
                var entry = RequiredEntry(archive, doc.Path);
                if (entry.Length > ProjectDocument.MaxBytes || (total += entry.Length) > 2L * ProjectDocument.MaxBytes)
                    throw new InvalidDataException("工程文档过大。");
                var bytes = new byte[(int)entry.Length];
                await using var stream = entry.Open();
                await stream.ReadExactlyAsync(bytes, token);
                documents[id] = doc.Bind(bytes);
            }
            ProjectDocument.Validate(documents);
        }
        DirectoryInfo directory = Directory.CreateTempSubdirectory("translate-assistant-project-");
        try
        {
            string pdfPath = Path.Combine(directory.FullName, PdfEntry);
            await using var source = pdfEntry.Open();
            await using var pdf = OpenFile(pdfPath, FileMode.CreateNew, FileAccess.Write);
            await source.CopyToAsync(pdf, token);
            if (pdf.Length != pdfEntry.Length || pdf.Length == 0)
                throw new InvalidDataException("工程中的 PDF 不完整。");
            return new OpenedProject(directory, pdfPath, manifest.State);
        }
        catch
        {
            DeleteTemporaryDirectory(directory);
            throw;
        }
    }

    private static ZipArchiveEntry RequiredEntry(ZipArchive archive, string name)
    {
        var entries = archive.Entries.Where(entry => entry.FullName.Equals(name, StringComparison.Ordinal)).Take(2).ToArray();
        return entries.Length == 1 ? entries[0] : throw new InvalidDataException($"工程条目 {name} 缺失或重复。");
    }

    private static FileStream OpenFile(string path, FileMode mode, FileAccess access) => new(path, mode, access,
        access == FileAccess.Read ? FileShare.Read : FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.SequentialScan);

    internal static void DeleteTemporaryDirectory(DirectoryInfo directory)
    {
        try
        {
            if (!directory.Exists)
                return;
            // Git stores objects read-only, and Windows refuses to delete read-only files.
            foreach (FileSystemInfo entry in directory.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                entry.Attributes = FileAttributes.Normal;
            directory.Delete(recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed record Manifest(int FormatVersion, ProjectState State);
}
