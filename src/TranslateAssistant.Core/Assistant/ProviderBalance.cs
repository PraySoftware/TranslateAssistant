using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TranslateAssistant.Core.Assistant;

public static class ProviderBalance
{
    public static async Task<string> QueryAsync(AiProvider p, CancellationToken token, HttpClient? client = null)
    {
        using var request = CreateRequest(p, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var response = await (client ?? ProviderTransport.Client).SendAsync(request, timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)response.StatusCode}");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
        var root = doc.RootElement;
        if (p.Kind == ProviderKind.DeepSeek)
        {
            var amounts = root.GetProperty("balance_infos").EnumerateArray()
                .Select(item => Amount(item, "total_balance", "currency")).ToArray();
            if (amounts.Length == 0) throw new JsonException();
            return string.Join(" · ", amounts);
        }
        if (root.GetProperty("Success").ValueKind != JsonValueKind.True) throw new JsonException();
        return Amount(root.GetProperty("Data"), "AvailableAmount", "Currency");
    }

    private static string Amount(JsonElement item, string field, string currency)
    {
        var amount = item.GetProperty(field).ToString();
        string? unit = item.GetProperty(currency).GetString();
        if (!decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out _) ||
            string.IsNullOrWhiteSpace(unit) || unit.Length > 10) throw new JsonException();
        return $"{amount} {unit}";
    }

    internal static HttpRequestMessage CreateRequest(AiProvider p, DateTimeOffset time, string nonce)
    {
        if (!p.IsValid()) throw new ArgumentException();
        if (p.Kind == ProviderKind.DeepSeek && p.ApiKey.Length > 0)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "https://api.deepseek.com/user/balance");
            request.Headers.Authorization = new("Bearer", p.ApiKey);
            return request;
        }
        if (p.Kind != ProviderKind.Bailian || p.AccessKeyId.Length == 0 || p.AccessKeySecret.Length == 0)
            throw new ArgumentException();

        // BSS OpenAPI uses ACS3 credentials. Neither access key is used for inference.
        const string host = "business.aliyuncs.com";
        const string algorithm = "ACS3-HMAC-SHA256";
        string hash = Hash("");
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            ["host"] = host, ["x-acs-action"] = "QueryAccountBalance", ["x-acs-content-sha256"] = hash,
            ["x-acs-date"] = time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["x-acs-signature-nonce"] = nonce, ["x-acs-version"] = "2017-12-14"
        };
        string signed = string.Join(';', headers.Keys);
        string canonical = "GET\n/\n\n" + string.Concat(headers.Select(h => $"{h.Key}:{h.Value}\n")) + $"\n{signed}\n{hash}";
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(p.AccessKeySecret),
            Encoding.UTF8.GetBytes(algorithm + "\n" + Hash(canonical)));
        var query = new HttpRequestMessage(HttpMethod.Get, $"https://{host}/");
        foreach (var (key, value) in headers) query.Headers.Add(key, value);
        query.Headers.Accept.ParseAdd("application/json");
        query.Headers.TryAddWithoutValidation("Authorization",
            $"{algorithm} Credential={p.AccessKeyId},SignedHeaders={signed},Signature={Convert.ToHexStringLower(signature)}");
        return query;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}
