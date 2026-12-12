using System.Security.Cryptography;
using System.Text;

namespace TranslateAssistant.Core.Assistant;

public enum ProviderKind { DeepSeek, Bailian, OpenAI, Anthropic }

public sealed record AiProvider(ProviderKind Kind, string Name, string BaseUrl, string Model, string ApiKey,
    bool Enabled = true, bool Images = true, string AccessKeyId = "", string AccessKeySecret = "")
{
    public static AiProvider Preset(ProviderKind kind) => kind switch
    {
        ProviderKind.DeepSeek => new(kind, "DeepSeek", "https://api.deepseek.com", DeepSeekClient.Model, ""),
        ProviderKind.Bailian => new(kind, "百炼", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus", ""),
        ProviderKind.OpenAI => new(kind, "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", ""),
        ProviderKind.Anthropic => new(kind, "Anthropic", "https://api.anthropic.com/v1", "claude-sonnet-4-6", ""),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    public static AiProvider DeepSeek(string key) => Preset(ProviderKind.DeepSeek) with { ApiKey = key.Trim() };
    public override string ToString() => $"{Name} · {Model}";
    public bool IsValid() => !string.IsNullOrWhiteSpace(Name) && Name.Length <= 60 && !Name.Any(char.IsControl)
        && IsModelId(Model) && IsValidEndpoint() && ValidSecret(AccessKeyId) && ValidSecret(AccessKeySecret);

    public bool IsValidEndpoint()
    {
        if (!Enum.IsDefined(Kind) || !Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || BaseUrl.Length > 2048 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback)) return false;
        if (Kind is ProviderKind.DeepSeek or ProviderKind.Bailian && BaseUrl != Preset(Kind).BaseUrl) return false;
        return ValidSecret(ApiKey);
    }

    public static bool IsModelId(string? model) => model is { Length: > 0 and <= 200 } &&
        !model.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    private static bool ValidSecret(string value) => value is { Length: <= 4096 } && value.All(c => c is >= '!' and <= '~');
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanConnect => IsValidEndpoint() && (ApiKey.Length > 0 || new Uri(BaseUrl).IsLoopback);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Ready => Enabled && IsValid() && (ApiKey.Length > 0 || new Uri(BaseUrl).IsLoopback);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool CanReadImages => Images && !(Kind == ProviderKind.DeepSeek && Model == "deepseek-v4-pro");

    public string ApiRoot()
    {
        string root = BaseUrl.TrimEnd('/');
        string suffix = Kind == ProviderKind.Anthropic ? "/messages" : "/chat/completions";
        if (root.EndsWith(suffix, StringComparison.Ordinal)) return root[..^suffix.Length];
        return new Uri(root).AbsolutePath == "/" && Kind != ProviderKind.DeepSeek ? root + "/v1" : root;
    }

    public Uri Endpoint() => new(ApiRoot() + (Kind == ProviderKind.Anthropic ? "/messages" : "/chat/completions"));

    public static AiProvider[] Resolve(IEnumerable<AiProvider> configured)
    {
        return configured.Select(p => p.Kind == ProviderKind.DeepSeek && p.ApiKey.Length == 0
                ? p with { ApiKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")?.Trim() ?? "" } : p)
            .Where(p => p.Ready).ToArray();
    }
}

public sealed record ProviderResult<T>(T Value, AiProvider Provider);

public static class ProviderChain
{
    internal static string CacheId(IEnumerable<AiProvider> providers)
    {
        string config = string.Join('\n', providers.Select(p => $"{p.Kind} {p.ApiRoot()} {p.Model}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config)))[..20];
    }

    public static async Task<ProviderResult<T>> RunAsync<T>(IReadOnlyList<AiProvider> providers, bool images,
        Func<AiProvider, Task<T>> run, CancellationToken token, Action<string>? report = null)
    {
        var failures = new List<string>();
        token.ThrowIfCancellationRequested();
        foreach (var p in providers)
        {
            if (!p.Ready || images && !p.CanReadImages) continue;
            token.ThrowIfCancellationRequested();
            try
            {
                T result = await run(p).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return new(result, p);
            }
            catch (ProviderFailure failure)
            {
                token.ThrowIfCancellationRequested();
                string reason = $"{p.Name} · {failure.Message}";
                failures.Add(reason);
                report?.Invoke(reason);
            }
        }
        throw new InvalidOperationException(failures.Count > 0 ? string.Join("\n", failures) :
            images ? "没有可用的图像模型。" : "请先配置可用的 AI 服务。");
    }
}

public sealed class ProviderFailure(string message) : Exception(message);
