using System.Security.Cryptography;
using System.Text;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

/// <summary>Local validated decisions only. Keys never include provider credentials.</summary>
public sealed class TermReviewCache(string directory)
{
    public static TermReviewCache Default() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslateAssistant", "term-review", "v1"));

    internal static string Key(AiProvider provider, AssistantThinkingEffort effort, string prompt, string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{provider.Kind}\n{provider.Endpoint()}\n{provider.Model}\n{effort}\n{prompt}\n{input}")));

    internal string? Read(string key)
    {
        try
        {
            var file = new FileInfo(Path.Combine(directory, key + ".json"));
            if (file.Exists && file.Length < 1024 * 1024)
                return File.ReadAllText(file.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    internal void Write(string key, string response)
    {
        try
        {
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, key + ".json");
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tmp, response);
                File.Move(tmp, path, overwrite: true);
            }
            finally { File.Delete(tmp); }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
