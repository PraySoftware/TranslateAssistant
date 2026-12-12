using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TranslateAssistant.Core.Assistant;

internal static class ProviderTransport
{
    internal static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = Timeout.InfiniteTimeSpan };

    internal static void Authenticate(HttpRequestMessage request, AiProvider p)
    {
        if (p.Kind == ProviderKind.Anthropic)
        {
            request.Headers.Add("anthropic-version", "2023-06-01");
            if (p.ApiKey.Length != 0) request.Headers.Add("x-api-key", p.ApiKey);
        }
        else if (p.ApiKey.Length != 0)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", p.ApiKey);
    }

    public static object Image(AiProvider p, byte[] png)
    {
        var data = Convert.ToBase64String(png);
        if (p.Kind == ProviderKind.Anthropic)
            return new { type = "image", source = new { type = "base64", media_type = "image/png", data } };
        return new { type = "image_url", image_url = new { url = "data:image/png;base64," + data } };
    }

    public static async Task<string> CompleteAsync(HttpClient client, AiProvider p, string system,
        List<object> messages, AssistantThinkingEffort effort, int limit, int seconds, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, p.Endpoint());
        string limitField = p.Kind == ProviderKind.OpenAI && request.RequestUri!.Host == "api.openai.com"
            ? "max_completion_tokens" : "max_tokens";
        var body = new Dictionary<string, object> { ["model"] = p.Model, ["messages"] = messages, [limitField] = limit };
        Authenticate(request, p);
        bool anthropic = p.Kind == ProviderKind.Anthropic;
        if (anthropic)
        {
            body["system"] = system;
        }
        else
        {
            body["messages"] = new object[] { new { role = "system", content = system } }.Concat(messages);
            if (p.Kind == ProviderKind.DeepSeek)
            {
                bool thinking = effort != AssistantThinkingEffort.Off;
                body["thinking"] = new { type = thinking ? "enabled" : "disabled" };
                body["reasoning_effort"] = thinking ? effort.ToString().ToLowerInvariant() : "none";
                body["response_format"] = new { type = "json_object" };
            }
        }
        request.Content = JsonContent.Create(body);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw new ProviderFailure($"HTTP {(int)response.StatusCode}");
            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: deadline.Token).ConfigureAwait(false);
            var root = doc.RootElement;
            string? text = anthropic
                ? string.Concat(root.GetProperty("content").EnumerateArray().Where(x => x.GetProperty("type").GetString() == "text")
                    .Select(x => x.GetProperty("text").GetString()))
                : root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(text)) throw new ProviderFailure("空回复");
            text = text.Trim();
            if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) &&
                text.IndexOf('\n') is > 0 and var i && i < text.Length - 3) text = text[(i + 1)..^3].Trim();
            return text;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new ProviderFailure("请求超时"); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new ProviderFailure("连接失败"); }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException)
        { throw new ProviderFailure("回复格式无效"); }
    }
}
