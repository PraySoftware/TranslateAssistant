using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TranslateAssistant.Core.Analysis;

public sealed class AnalysisCache
{
    private readonly ConcurrentDictionary<string, AnalysisDocument> memory = new(StringComparer.Ordinal);
    private readonly string? directory;

    public AnalysisCache(string? directory)
    {
        this.directory = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
    }

    public static AnalysisCache Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslateAssistant", "analysis", "v1"));

    public bool TryRead(string key, out AnalysisDocument? document)
    {
        if (memory.TryGetValue(key, out document))
            return true;
        if (directory is null)
            return false;
        string path = Path.Combine(directory, key + ".json");
        try
        {
            if (!File.Exists(path))
                return false;
            document = JsonSerializer.Deserialize<AnalysisDocument>(File.ReadAllBytes(path), AnalysisJson.Options);
            if (document is null)
                return false;
            memory[key] = document;
            return true;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            Remove(key);
            document = null;
            return false;
        }
    }

    public void Write(string key, AnalysisDocument document)
    {
        memory[key] = document;
        if (directory is null)
            return;
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, key + ".json");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(document, AnalysisJson.Options));
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public void Remove(string key)
    {
        memory.TryRemove(key, out _);
        if (directory is null)
            return;
        try { File.Delete(Path.Combine(directory, key + ".json")); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    public static string Key(AnalysisRequest request, string modelName, string promptVersion, string dictionaryVersion,
        string? localNlpVersion = null)
    {
        string context = string.Join('\u001e', request.ContextBefore) + "\u001f" +
            string.Join('\u001e', request.ContextAfter);
        string locks = request.LockedSenses is null ? "" : string.Join('\u001e',
            request.LockedSenses.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "\u001f" + pair.Value));
        string terms = request.ProjectTerms is not { Count: > 0 } ? "" : string.Join('\u001e',
            request.ProjectTerms.OrderBy(item => item.ConceptId, StringComparer.Ordinal)
                .Select(item => $"{item.ConceptId}\u001f{item.SourceForm}\u001f{item.PreferredTranslation}\u001f{item.IsLocked}"));
        string material = string.Join('\u001e',
            "ila-v2", modelName, promptVersion, dictionaryVersion, localNlpVersion ?? "none",
            request.Language.Code(), request.TargetLanguage,
            request.SourceText, request.TargetText ?? "", locks, terms, context);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
