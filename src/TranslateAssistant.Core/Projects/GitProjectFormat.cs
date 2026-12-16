using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public sealed record GitSyncLink(string Remote, string Branch, string? BaseCommit);
internal sealed record GitProjectHeader(int Format, string PdfSha256, int PageCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PdfUrl = null);

internal static class GitProjectFormat
{
    internal const string ReadmePath = "README.md";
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
        foreach (var doc in (state.Documents ?? []).Values)
        {
            Add($"documents/{doc.Id:N}.json", doc);
            files.Add(doc.Path, doc.Content.ToArray());
        }
        // AI conversations are intentionally NOT written to Git; terminology always follows the project.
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
        var documents = new Dictionary<Guid, ProjectDocument>();
        var terms = new Dictionary<string, TermConcept>(StringComparer.Ordinal);
        foreach (var (name, bytes) in files)
        {
            string folder = name.Split('/')[0];
            switch (folder)
            {
                case "project.json":
                case ReadmePath:
                    break;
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
                case "documents":
                    if (name.EndsWith(".docx", StringComparison.Ordinal)) break;
                    var doc = Decode<ProjectDocument>(bytes);
                    if (!files.TryGetValue(doc.Path, out var content) || !documents.TryAdd(doc.Id, doc.Bind(content)))
                        throw new InvalidDataException("工程文档缺失或重复。");
                    break;
                case "chats":
                    // Legacy commits may still contain AI chat snapshots; ignore them safely so history remains readable.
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
        ProjectState state = local with
        {
            Ocr = ocr,
            Annotations = annotations,
            SentenceEdits = edits,
            SentenceLayouts = layouts,
            AssistantConversations = null,
            Terminology = terms.Count > 0 ? terms : null,
            Documents = documents.Count > 0 ? documents : null,
            GitPdfUrl = manifest.PdfUrl
        };
        state.Validate(expected.PageCount);
        ValidateLayoutIntegrity(state);
        var projectKeys = files.Keys.Where(name => name != ReadmePath && !name.StartsWith("chats/", StringComparison.Ordinal));
        if (!Write(state, expected).Keys.ToHashSet(StringComparer.Ordinal).SetEquals(projectKeys))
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

    /// <summary>
    /// Performs a domain-aware, schema-safe 3-way project merge instead of raw Git text merging.
    /// Guarantees valid JSON, conflict-marker-free output, semantic terminology/tag merging,
    /// and structural layout DAG integrity before any commit is written.
    /// </summary>
    internal static Dictionary<string, byte[]> Merge(IReadOnlyDictionary<string, byte[]> baseline,
        IReadOnlyDictionary<string, byte[]> local, IReadOnlyDictionary<string, byte[]> remote)
    {
        var merged = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var conflicts = new List<string>();
        foreach (string name in baseline.Keys.Union(local.Keys).Union(remote.Keys).Order(StringComparer.Ordinal))
        {
            if (name.StartsWith("chats/", StringComparison.Ordinal))
                continue;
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
            else if (name == ReadmePath || name.EndsWith(".docx", StringComparison.Ordinal))
            {
                conflicts.Add(name);
            }
            else if (haveLocal && haveRemote && TryMergeDomainFile(name, baseBytes, localBytes!, remoteBytes!, out byte[]? domainMerged))
            {
                merged[name] = domainMerged!;
            }
            else if (haveLocal && haveRemote && TryMergeNodes(haveBase ? JsonNode.Parse(baseBytes!) : NewFileBaseline(name, localBytes!),
                JsonNode.Parse(localBytes!), JsonNode.Parse(remoteBytes!), out JsonNode? result))
            {
                merged[name] = Encode(result);
            }
            else
            {
                conflicts.Add(name);
            }
        }

        // Verify merged layout graph never consumes the same sentence twice or introduces cycles.
        if (conflicts.Count == 0)
            CheckMergedLayoutConflicts(merged, conflicts);

        if (conflicts.Count > 0)
            throw new GitProjectConflictException(conflicts);
        return merged;

        static bool Equal(byte[]? left, byte[]? right) => left is null || right is null ? left == right : left.AsSpan().SequenceEqual(right);
    }

    private static bool TryMergeDomainFile(string name, byte[]? baseBytes, byte[] localBytes, byte[] remoteBytes, out byte[]? merged)
    {
        merged = null;
        if (name.StartsWith("terms/", StringComparison.Ordinal))
            return TryMergeTermConcept(baseBytes, localBytes, remoteBytes, out merged);
        if (name.StartsWith("sentences/", StringComparison.Ordinal))
            return TryMergeSentenceEdit(baseBytes, localBytes, remoteBytes, out merged);
        return false;
    }

    private static bool TryMergeSentenceEdit(byte[]? baseBytes, byte[] localBytes, byte[] remoteBytes, out byte[]? merged)
    {
        merged = null;
        Edit local = Decode<Edit>(localBytes);
        Edit remote = Decode<Edit>(remoteBytes);
        if (local.Id != remote.Id)
            return false;
        SentenceEdit prior = baseBytes is not null
            ? Decode<Edit>(baseBytes).Value
            : local.Value with
            {
                OriginalText = null, OriginalConfirmed = false, Translation = null, TranslationDraft = null,
                IsDeleted = false, Tags = null, ReviewOnly = false
            };

        if (!TryMergeScalar(prior.OriginalText, local.Value.OriginalText, remote.Value.OriginalText, out string? origText) ||
            !TryMergeScalar(prior.OriginalConfirmed, local.Value.OriginalConfirmed, remote.Value.OriginalConfirmed, out bool origConfirmed) ||
            !TryMergeScalar(prior.Translation, local.Value.Translation, remote.Value.Translation, out string? translation) ||
            !TryMergeScalar(prior.TranslationDraft, local.Value.TranslationDraft, remote.Value.TranslationDraft, out string? draft) ||
            !TryMergeScalar(prior.IsDeleted, local.Value.IsDeleted, remote.Value.IsDeleted, out bool isDeleted) ||
            !TryMergeScalar(prior.ReviewOnly, local.Value.ReviewOnly, remote.Value.ReviewOnly, out bool reviewOnly))
            return false;

        // Union tags added on either side, respecting removals relative to baseline.
        IReadOnlyList<string>? mergedTags = MergeStringSet(prior.Tags, local.Value.Tags, remote.Value.Tags);
        SentenceEdit combined = local.Value with
        {
            OriginalText = origText,
            OriginalConfirmed = origConfirmed,
            Translation = translation,
            TranslationDraft = draft,
            IsDeleted = isDeleted,
            ReviewOnly = reviewOnly,
            Tags = mergedTags
        };
        merged = Encode(JsonSerializer.SerializeToNode(new Edit(local.Id, combined), Json));
        return true;
    }

    private static bool TryMergeTermConcept(byte[]? baseBytes, byte[] localBytes, byte[] remoteBytes, out byte[]? merged)
    {
        merged = null;
        TermConcept local = Decode<TermConcept>(localBytes);
        TermConcept remote = Decode<TermConcept>(remoteBytes);
        if (local.Id != remote.Id)
            return false;
        TermConcept? prior = baseBytes is not null ? Decode<TermConcept>(baseBytes) : null;

        if (!TryMergeStruct(prior?.Kind, local.Kind, remote.Kind, out TermKind kind) ||
            !TryMergeScalar(prior?.PrimaryForm.Language, local.PrimaryForm.Language, remote.PrimaryForm.Language, out string language) ||
            !TryMergeScalar(prior?.CustomKind, local.CustomKind, remote.CustomKind, out string? customKind) ||
            !TryMergeScalar(prior?.Definition, local.Definition, remote.Definition, out string? definition))
            return false;

        TermStatus status;
        if (prior is not null && local.Status == prior.Status)
            status = remote.Status;
        else if (prior is not null && remote.Status == prior.Status)
            status = local.Status;
        else if (local.Status == remote.Status)
            status = local.Status;
        else
            status = StatusRank(local.Status) >= StatusRank(remote.Status) ? local.Status : remote.Status;

        // Merge translations per language; conflict only if both sides changed the same language to different values.
        var mergedLabels = new List<TermLabel>();
        IEnumerable<string> langs = local.Labels.Select(l => l.Language)
            .Union(remote.Labels.Select(l => l.Language), StringComparer.OrdinalIgnoreCase);
        foreach (string lang in langs)
        {
            TermLabel? baseLabel = prior?.Labels.FirstOrDefault(l => l.Language.Equals(lang, StringComparison.OrdinalIgnoreCase));
            TermLabel? leftLabel = local.Labels.FirstOrDefault(l => l.Language.Equals(lang, StringComparison.OrdinalIgnoreCase));
            TermLabel? rightLabel = remote.Labels.FirstOrDefault(l => l.Language.Equals(lang, StringComparison.OrdinalIgnoreCase));
            if (!TryMergeScalar(baseLabel?.PreferredLabel, leftLabel?.PreferredLabel, rightLabel?.PreferredLabel, out string? chosenText))
                return false;
            if (!string.IsNullOrWhiteSpace(chosenText))
            {
                bool isLocked = status == TermStatus.Locked || leftLabel?.IsLocked == true || rightLabel?.IsLocked == true;
                TermLabel chosen = (leftLabel?.PreferredLabel == chosenText ? leftLabel : rightLabel)!;
                mergedLabels.Add(chosen with { IsLocked = isLocked });
            }
        }

        string[] aliases = [.. (MergeStringSet(prior?.PrimaryForm.Aliases, local.PrimaryForm.Aliases, remote.PrimaryForm.Aliases) ?? [])];
        string[] variants = [.. (MergeStringSet(prior?.PrimaryForm.Variants, local.PrimaryForm.Variants, remote.PrimaryForm.Variants) ?? [])];
        TermOccurrence[] occurrences =
        [
            .. local.Occurrences
                .Concat(remote.Occurrences.Where(o => local.Occurrences.All(k => k.SentenceId != o.SentenceId || k.Page != o.Page || k.Start != o.Start)))
                .OrderBy(o => o.Page)
        ];
        TermEvidence[] evidence =
        [
            .. local.Evidence
                .Concat(remote.Evidence.Where(e => local.Evidence.All(k => k.Source != e.Source || k.Summary != e.Summary)))
        ];
        TermReview[] reviews =
        [
            .. local.Reviews
                .Concat(remote.Reviews.Where(r => local.Reviews.All(k => k.ReviewedAt != r.ReviewedAt || k.Status != r.Status)))
                .OrderBy(r => r.ReviewedAt)
        ];
        bool syncKiwi = prior is not null
            ? (local.Rule.SyncToKiwiUserDict == prior.Rule.SyncToKiwiUserDict ? remote.Rule.SyncToKiwiUserDict :
                remote.Rule.SyncToKiwiUserDict == prior.Rule.SyncToKiwiUserDict ? local.Rule.SyncToKiwiUserDict :
                local.Rule.SyncToKiwiUserDict || remote.Rule.SyncToKiwiUserDict)
            : local.Rule.SyncToKiwiUserDict || remote.Rule.SyncToKiwiUserDict;

        TermConcept combined = local with
        {
            Kind = kind,
            CustomKind = customKind,
            Status = status,
            PrimaryForm = local.PrimaryForm with
            {
                Language = language,
                Aliases = aliases.Length > 0 ? aliases : null,
                Variants = variants.Length > 0 ? variants : null
            },
            Labels = [.. mergedLabels],
            Occurrences = occurrences,
            Evidence = evidence,
            Reviews = reviews,
            Rule = local.Rule with { SyncToKiwiUserDict = syncKiwi },
            Definition = definition ?? "",
            UpdatedAt = local.UpdatedAt >= remote.UpdatedAt ? local.UpdatedAt : remote.UpdatedAt
        };
        merged = Encode(JsonSerializer.SerializeToNode(combined, Json));
        return true;

        static int StatusRank(TermStatus s) => s switch
        {
            TermStatus.Locked => 5,
            TermStatus.Accepted => 4,
            TermStatus.Rejected => 3,
            TermStatus.NeedsContext => 2,
            TermStatus.Candidate => 1,
            _ => 0
        };
    }

    private static bool TryMergeStruct<T>(T? baseline, T left, T right, out T result) where T : struct
    {
        if (EqualityComparer<T>.Default.Equals(left, right))
        {
            result = left;
            return true;
        }
        if (baseline is { } b && EqualityComparer<T>.Default.Equals(b, left))
        {
            result = right;
            return true;
        }
        if (baseline is { } b2 && EqualityComparer<T>.Default.Equals(b2, right))
        {
            result = left;
            return true;
        }
        result = default;
        return false;
    }

    private static bool TryMergeScalar<T>(T? baseline, T left, T right, out T result)
    {
        if (EqualityComparer<T>.Default.Equals(left, right))
        {
            result = left;
            return true;
        }
        if (baseline is not null && EqualityComparer<T>.Default.Equals(baseline, left))
        {
            result = right;
            return true;
        }
        if (baseline is not null && EqualityComparer<T>.Default.Equals(baseline, right))
        {
            result = left;
            return true;
        }
        if (baseline is null)
        {
            if (left is null or "" || EqualityComparer<T>.Default.Equals(left, default!))
            {
                result = right;
                return true;
            }
            if (right is null or "" || EqualityComparer<T>.Default.Equals(right, default!))
            {
                result = left;
                return true;
            }
        }
        result = default!;
        return false;
    }

    private static IReadOnlyList<string>? MergeStringSet(IReadOnlyList<string>? baseline,
        IReadOnlyList<string>? local, IReadOnlyList<string>? remote)
    {
        var baseSet = new HashSet<string>(baseline ?? [], StringComparer.OrdinalIgnoreCase);
        var localSet = new HashSet<string>(local ?? [], StringComparer.OrdinalIgnoreCase);
        var remoteSet = new HashSet<string>(remote ?? [], StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string item in (local ?? []).Concat(remote ?? []))
        {
            bool inBase = baseSet.Contains(item);
            bool removedLocally = inBase && !localSet.Contains(item);
            bool removedRemotely = inBase && !remoteSet.Contains(item);
            if (!removedLocally && !removedRemotely && seen.Add(item))
                result.Add(item);
        }
        return result.Count > 0 ? result : null;
    }

    private static void CheckMergedLayoutConflicts(IReadOnlyDictionary<string, byte[]> merged, List<string> conflicts)
    {
        var layouts = new List<(string Path, SentenceLayoutEdit Edit)>();
        foreach (var (name, bytes) in merged)
        {
            if (name.StartsWith("layout/", StringComparison.Ordinal))
                layouts.Add((name, Decode<SentenceLayoutEdit>(bytes)));
        }
        if (layouts.Count == 0)
            return;
        try
        {
            var consumedBy = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (SentenceLayoutEdit edit in SentenceLayoutEdit.InOrder(layouts.Select(item => item.Edit)))
            {
                string path = $"layout/{edit.Id:N}.json";
                foreach (SentenceLayoutInput input in edit.Inputs)
                {
                    if (!consumedBy.TryAdd(input.Id, path))
                    {
                        if (!conflicts.Contains(path))
                            conflicts.Add(path);
                    }
                }
            }
        }
        catch (InvalidDataException)
        {
            foreach (var (path, _) in layouts)
                if (!conflicts.Contains(path))
                    conflicts.Add(path);
        }
    }

    private static void ValidateLayoutIntegrity(ProjectState state)
    {
        if (state.SentenceLayouts is not { Count: > 0 } layouts)
            return;
        var consumed = new HashSet<string>(StringComparer.Ordinal);
        foreach (SentenceLayoutEdit edit in SentenceLayoutEdit.InOrder(layouts.Values))
        {
            foreach (SentenceLayoutInput input in edit.Inputs)
            {
                if (!consumed.Add(input.Id))
                    throw new InvalidDataException("合并后的句子拆分/合并记录存在重叠引用，已阻止加载以保护工程结构。");
            }
        }
        SentenceLayoutEdit.Apply(SentenceOutline.Create(state.Ocr), layouts.Values);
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
            Value = current.Value with { OriginalText = null, OriginalConfirmed = false, Translation = null, TranslationDraft = null,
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
    $"检测到 {files.Count} 处冲突（同一条译文、锁定术语或重叠的句子重组在两端同时修改）。为保护工程结构不被破坏，已安全中止本次合并；请先协调冲突条目后再同步。")
{
    public IReadOnlyList<string> Files { get; } = files;
}
