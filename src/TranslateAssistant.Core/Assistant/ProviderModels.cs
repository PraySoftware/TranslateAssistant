using System.Text.Json;

namespace TranslateAssistant.Core.Assistant;

public static class ProviderModels
{
    // A working catalog does not guarantee access to the selected model, and vice versa.
    public static async Task TestAsync(AiProvider provider, CancellationToken token, HttpClient? client = null)
    {
        if (!provider.CanConnect || !AiProvider.IsModelId(provider.Model)) throw new ArgumentException(nameof(provider));
        await ProviderTransport.CompleteAsync(client ?? ProviderTransport.Client, provider,
            "Return a short JSON object.", [new { role = "user", content = "Reply with {\"ok\":true}." }],
            AssistantThinkingEffort.Off, 64, 20, token).ConfigureAwait(false);
    }

    // Model discovery is scoped to the edited endpoint. Never fall back to a different provider.
    public static async Task<string[]> ListAsync(AiProvider provider, CancellationToken token, HttpClient? client = null)
    {
        if (!provider.IsValidEndpoint()) throw new ArgumentException(nameof(provider));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var models = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string url = provider.ApiRoot() + "/models";
        string page = url;
        while (true)
        {
            timeout.Token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, page);
            ProviderTransport.Authenticate(request, provider);
            using var response = await (client ?? ProviderTransport.Client).SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
            var root = json.RootElement;
            foreach (var entry in root.GetProperty("data").EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("id", out var id) ||
                    id.ValueKind != JsonValueKind.String) continue;
                string model = id.GetString()!;
                if (AiProvider.IsModelId(model)) models.Add(model);
            }
            if (provider.Kind != ProviderKind.Anthropic || !root.TryGetProperty("has_more", out var more) ||
                more.ValueKind != JsonValueKind.True) break;
            var cursor = root.GetProperty("last_id").GetString();
            if (cursor is not { Length: > 0 and <= 1024 } || cursors.Count >= 100 || !cursors.Add(cursor))
                throw new JsonException();
            page = url + "?after_id=" + Uri.EscapeDataString(cursor);
        }
        return models.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
