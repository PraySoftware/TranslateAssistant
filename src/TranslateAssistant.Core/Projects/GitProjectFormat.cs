using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public sealed record GitSyncLink(string Remote, string Branch, string? BaseCommit);
internal sealed record GitProjectHeader(int Format, string PdfSha256, int PageCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PdfUrl = null);

internal static class GitProjectFormat
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    internal static Dictionary<string, byte[]> Write(ProjectState state, GitProjectHeader header)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        Add("project.json", header with { PdfUrl = state.GitPdfUrl });
        foreach (var (page, ocr) in state.Ocr)
            Add(FormattableString.Invariant($"ocr/{page + 1:D8}.json"), new PageReading(page, ocr));
        foreach (var (page, annotations) in state.Annotations)
        {
            for (int index = 0; index < annotations.Text.Length; index++)
            {
                TextAnnotation text = annotations.Text[index];
                Add($"notes/{text.Id:N}.json", new Note(page, index, text));
            }
            for (int index = 0; index < annotations.Ink.Length; index++)
            {
                InkAnnotation ink = annotations.Ink[index];
                Add($"ink/{ink.Id:N}.json", new Ink(page, index, ink));
            }
        }
        foreach (var (id, edit) in state.SentenceEdits ?? [])
            Add($"sentences/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))}.json", new Edit(id, edit));
        foreach (SentenceLayoutEdit edit in (state.SentenceLayouts ?? []).Values)
            Add($"layout/{edit.Id:N}.json", edit);
        foreach (AssistantConversation chat in (state.AssistantConversations ?? []).Values)
            Add($"chats/{chat.Id:N}.json", chat);
        foreach (var (id, term) in state.Terminology ?? [])
            Add($"terms/{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))}.json", term);
        return files;

        void Add<T>(string name, T value) => files.Add(name, Encode(JsonSerializer.SerializeToNode(value, Json)));
    }

    internal static ProjectState Read(IReadOnlyDictionary<string, byte[]> files, ProjectState local, GitProjectHeader expected)
    {
        if (!files.TryGetValue("project.json", out byte[]? header))
            throw new InvalidDataException("远程分支没有工程清单。");
        GitProjectHeader manifest = VerifyHeader(header, expected);
        var ocr = new Dictionary<int, PageOcr>();
        var notes = new List<Note>();
        var ink = new List<Ink>();
        var edits = new Dictionary<string, SentenceEdit>(StringComparer.Ordinal);
        var layouts = new Dictionary<Guid, SentenceLayoutEdit>();
        var chats = new Dictionary<Guid, AssistantConversation>();
        var terms = new Dictionary<string, TermConcept>(StringComparer.Ordinal);
        foreach (var (name, bytes) in files)
        {
            string folder = name.Split('/')[0];
            switch (folder)
            {
                case "project.json": break;
                case "ocr":
                    PageReading reading = Decode<PageReading>(bytes);
                    ocr.Add(reading.Page, reading.Ocr);
                    break;
                case "notes": notes.Add(Decode<Note>(bytes)); break;
                case "ink": ink.Add(Decode<Ink>(bytes)); break;
                case "sentences":
                    Edit edit = Decode<Edit>(bytes);
                    edits.Add(edit.Id, edit.Value);
                    break;
                case "layout":
                    SentenceLayoutEdit layout = Decode<SentenceLayoutEdit>(bytes);
                    layouts.Add(layout.Id, layout);
                    break;
                case "chats":
                    AssistantConversation chat = Decode<AssistantConversation>(bytes);
                    chats.Add(chat.Id, chat);
                    break;
                case "terms":
                    TermConcept term = Decode<TermConcept>(bytes);
                    terms.Add(term.Id, term);
                    break;
                default: throw new InvalidDataException("远程分支包含未知的工程文件。");
            }
        }
        var notesByPage = notes.ToLookup(note => note.Page);
        var inkByPage = ink.ToLookup(mark => mark.Page);
        var annotations = notesByPage.Select(page => page.Key).Union(inkByPage.Select(page => page.Key))
            .ToDictionary(page => page, page => new PageAnnotations(
                [.. notesByPage[page].OrderBy(note => note.Order).ThenBy(note => note.Value.Id).Select(note => note.Value)],
                [.. inkByPage[page].OrderBy(mark => mark.Order).ThenBy(mark => mark.Value.Id).Select(mark => mark.Value)]));
        ProjectState state = local with { Ocr = ocr, Annotations = annotations, SentenceEdits = edits, SentenceLayouts = layouts,
            AssistantConversations = chats, Terminology = terms.Count > 0 ? terms : null, GitPdfUrl = manifest.PdfUrl };
        state.Validate(expected.PageCount);
        if (!Write(state, expected).Keys.ToHashSet(StringComparer.Ordinal).SetEquals(files.Keys))
            throw new InvalidDataException("远程分支包含命名不正确或重复的工程文件。");
        return state;
    }

    internal static GitProjectHeader ReadHeader(byte[] bytes)
    {
        GitProjectHeader header = Decode<GitProjectHeader>(bytes);
        if (header.Format != 1 || header.PdfSha256.Length != 64 || !header.PdfSha256.All(Uri.IsHexDigit) ||
            header.PageCount <= 0)
            throw new InvalidDataException("Git 工程清单的版本、PDF 指纹或页数无效。");
        if (header.PdfUrl is { } url)
            GitPdfSource.ValidateUrl(url);
        return header;
    }

    internal static GitProjectHeader VerifyHeader(byte[] header, GitProjectHeader expected)
    {
        GitProjectHeader actual = ReadHeader(header);
        if (actual.Format != expected.Format || actual.PdfSha256 != expected.PdfSha256 || actual.PageCount != expected.PageCount)
            throw new InvalidDataException("Git 分支的 PDF 指纹、页数或同步格式不匹配。");
        return actual;
    }

    internal static Dictionary<string, byte[]> Merge(IReadOnlyDictionary<string, byte[]> baseline,
        IReadOnlyDictionary<string, byte[]> local, IReadOnlyDictionary<string, byte[]> remote)
    {
        var merged = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        foreach (string name in baseline.Keys.Union(local.Keys).Union(remote.Keys).Order(StringComparer.Ordinal))
        {
            bool haveBase = baseline.TryGetValue(name, out byte[]? baseBytes);
            bool haveLocal = local.TryGetValue(name, out byte[]? localBytes);
            bool haveRemote = remote.TryGetValue(name, out byte[]? remoteBytes);
            if (Equal(localBytes, remoteBytes) || Equal(baseBytes, remoteBytes))
            {
                if (haveLocal) merged[name] = localBytes!;
            }
            else if (Equal(baseBytes, localBytes))
            {
                if (haveRemote) merged[name] = remoteBytes!;
            }
            else if (haveLocal && haveRemote && TryMergeNodes(haveBase ? JsonNode.Parse(baseBytes!) : NewFileBaseline(name, localBytes!),
                JsonNode.Parse(localBytes!), JsonNode.Parse(remoteBytes!), out JsonNode? result))
                merged[name] = Encode(result);
            else
                conflicts.Add(name);
        }
        if (conflicts.Count > 0)
            throw new GitProjectConflictException(conflicts);
        return merged;

        static bool Equal(byte[]? left, byte[]? right) => left is null || right is null ? left == right : left.AsSpan().SequenceEqual(right);
    }

    private static JsonNode? NewFileBaseline(string name, byte[] local)
    {
        if (name == "project.json")
            return JsonSerializer.SerializeToNode(ReadHeader(local) with { PdfUrl = null }, Json);
        if (!name.StartsWith("sentences/", StringComparison.Ordinal))
            return null;
        Edit current = Decode<Edit>(local);
        return JsonSerializer.SerializeToNode(current with
        {
            Value = current.Value with { OriginalText = null, OriginalConfirmed = false, Translation = null,
                IsDeleted = false, Tags = null, ReviewOnly = false }
        }, Json);
    }

    private static bool TryMergeNodes(JsonNode? baseline, JsonNode? local, JsonNode? remote, out JsonNode? merged)
    {
        if (JsonNode.DeepEquals(local, remote) || JsonNode.DeepEquals(baseline, remote))
        { merged = local?.DeepClone(); return true; }
        if (JsonNode.DeepEquals(baseline, local))
        { merged = remote?.DeepClone(); return true; }
        if (baseline is not JsonObject prior || local is not JsonObject left || remote is not JsonObject right)
        { merged = null; return false; }

        var result = new JsonObject();
        foreach (string key in prior.Select(item => item.Key).Union(left.Select(item => item.Key)).Union(right.Select(item => item.Key)))
        {
            if (!TryMergeNodes(prior[key], left[key], right[key], out JsonNode? child))
            { merged = null; return false; }
            if (child is not null || left.ContainsKey(key) || right.ContainsKey(key))
                result[key] = child;
        }
        merged = result;
        return true;
    }

    private static byte[] Encode(JsonNode? node) => Encoding.UTF8.GetBytes((node?.ToJsonString(Json) ?? "null") + "\n");
    private static T Decode<T>(byte[] value) => JsonSerializer.Deserialize<T>(value, Json) ??
        throw new InvalidDataException("远程工程数据不完整。");

    private sealed record PageReading(int Page, PageOcr Ocr);
    private sealed record Note(int Page, int Order, TextAnnotation Value);
    private sealed record Ink(int Page, int Order, InkAnnotation Value);
    private sealed record Edit(string Id, SentenceEdit Value);
}

public sealed class GitProjectConflictException(IReadOnlyList<string> files) : InvalidOperationException(
    $"有 {files.Count} 个文件在两端被同时修改。请在 Git 中处理冲突，或从一份工程副本重新同步。")
{
    public IReadOnlyList<string> Files { get; } = files;
}
