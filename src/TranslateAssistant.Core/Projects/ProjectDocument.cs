using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace TranslateAssistant.Core.Projects;

// Content lives in its own ZIP/Git entry. A rename never rewrites the document.
public sealed record ProjectDocument(Guid Id, string Name, string Sha256)
{
    [JsonIgnore] public ReadOnlyMemory<byte> Content { get; internal init; }
    [JsonIgnore] internal string Path => $"documents/{Id:N}.docx";
    internal const int MaxBytes = 256 * 1024 * 1024;

    internal ProjectDocument Bind(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes || Convert.ToHexString(SHA256.HashData(bytes)) != Sha256)
            throw new InvalidDataException("工程文档不完整或校验失败。");
        using var archive = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
        if (archive.GetEntry("word/document.xml") is null || archive.GetEntry("[Content_Types].xml") is null)
            throw new InvalidDataException("工程文档不是有效的 DOCX。");
        return this with { Content = bytes };
    }

    internal static void Validate(Dictionary<Guid, ProjectDocument>? documents)
    {
        if (documents is null) return;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var (id, doc) in documents)
        {
            if (doc is null || id == Guid.Empty || doc.Id != id || string.IsNullOrWhiteSpace(doc.Name) ||
                doc.Name.Length > 120 || doc.Name != doc.Name.Trim() || doc.Name is "." or ".." ||
                doc.Name.Any(c => char.IsControl(c) || "\\/:*?\"<>|".Contains(c)) || !names.Add(doc.Name))
                throw new InvalidDataException("工程文档名称无效或重复。");
            if (doc.Content.IsEmpty || (total += doc.Content.Length) > 2L * MaxBytes)
                throw new InvalidDataException("工程文档缺失或过大。");
        }
    }
}

public sealed partial class DocumentSession
{
    public ProjectDocument PutDocument(string name, byte[] docx, Guid? id = null)
    {
        var bytes = docx.ToArray();
        var doc = new ProjectDocument(id ?? Guid.NewGuid(), name.Trim(), Convert.ToHexString(SHA256.HashData(bytes))).Bind(bytes);
        lock (gate)
        {
            ChangeDocument(doc.Id, doc, id.HasValue);
            return doc;
        }
    }

    public void RenameDocument(Guid id, string name)
    {
        lock (gate)
        {
            var doc = State.Documents?.GetValueOrDefault(id) ?? throw new InvalidOperationException("找不到工程文档。");
            ChangeDocument(id, doc with { Name = name.Trim() }, true);
        }
    }

    public void RemoveDocument(Guid id)
    {
        lock (gate) ChangeDocument(id, null, true);
    }

    private void ChangeDocument(Guid id, ProjectDocument? doc, bool existing)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var previous = State.Documents;
        if (existing && previous?.ContainsKey(id) != true) throw new InvalidOperationException("找不到工程文档。");
        var next = new Dictionary<Guid, ProjectDocument>(previous ?? []);
        if (doc is null) next.Remove(id);
        else next[id] = doc;
        ProjectDocument.Validate(next);
        RecordUndo(ProjectUndoKind.Document, () => State = State with { Documents = previous });
        State = State with { Documents = next.Count > 0 ? next : null };
        revision++;
    }
}
