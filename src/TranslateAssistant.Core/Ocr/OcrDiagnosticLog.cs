using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TranslateAssistant.Core.Ocr;

public sealed partial class OcrDiagnosticLog
{
    private const int SegmentBytes = 496 * 1024;
    private const int FallbackBytes = 32 * 1024;
    private const int MessageCharacters = 4096;
    private static readonly object FileGate = new();
    private readonly Queue<byte[]> fallback = new();
    private int fallbackBytes;

    public OcrDiagnosticLog(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path))
            throw new ArgumentException("OCR 日志需要使用绝对路径。", nameof(path));
        Path = System.IO.Path.GetFullPath(path);
    }

    public string Path { get; }
    private string PreviousPath => Path + ".previous";

    public void Write(string category, string message)
    {
        string safeMessage = Sanitize(message);
        if (safeMessage.Length == 0)
            return;

        string safeCategory = Truncate(Sanitize(category).Replace('\n', ' '), 80);
        byte[] entry = Encoding.UTF8.GetBytes($"{DateTimeOffset.UtcNow:O} [{safeCategory}] {safeMessage}\n");
        lock (FileGate)
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                while (fallback.TryPeek(out byte[]? pending))
                {
                    Append(pending);
                    fallback.Dequeue();
                    fallbackBytes -= pending.Length;
                }
                Append(entry);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                while (fallbackBytes + entry.Length > FallbackBytes)
                    fallbackBytes -= fallback.Dequeue().Length;
                fallback.Enqueue(entry);
                fallbackBytes += entry.Length;
            }
        }
    }

    public string Read()
    {
        lock (FileGate)
        {
            var snapshot = new StringBuilder();
            ReadSegment(PreviousPath, snapshot);
            ReadSegment(Path, snapshot);
            foreach (byte[] entry in fallback)
                snapshot.Append(Encoding.UTF8.GetString(entry));
            return snapshot.ToString();
        }
    }

    private void Append(byte[] entry)
    {
        var current = new FileInfo(Path);
        if (current.Exists && current.Length + entry.Length > SegmentBytes)
            File.Move(Path, PreviousPath, overwrite: true);

        using var stream = new FileStream(Path, FileMode.Append, FileAccess.Write, FileShare.Read);
        stream.Write(entry);
    }

    private static void ReadSegment(string path, StringBuilder snapshot)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > SegmentBytes)
            {
                stream.Seek(-SegmentBytes, SeekOrigin.End);
                int next;
                do { next = stream.ReadByte(); } while (next is not (-1 or '\n'));
            }
            int length = (int)Math.Min(SegmentBytes, Math.Max(0, stream.Length - stream.Position));
            byte[] buffer = new byte[length];
            int read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
            snapshot.Append(Encoding.UTF8.GetString(buffer, 0, read));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    internal static string? FormatWorkerDiagnostic(string message)
    {
        if (message.Length is 0 or > MessageCharacters || message[0] != '{')
            return null;

        try
        {
            using JsonDocument document = JsonDocument.Parse(message, new JsonDocumentOptions { MaxDepth = 5 });
            JsonElement data = document.RootElement;
            string? engine = TextField(data, "engine");
            return (engine, TextField(data, "event")) switch
            {
                ("PaddleOCR", "model_preparation") => FormatPaddlePreparation(data),
                ("Surya", "model_ready") when TextField(data, "device") is "cpu" or "mps" or "cuda" =>
                    $"Surya model_ready device={TextField(data, "device")}",
                ("PaddleOCR", "ocr_error") => FormatWorkerError(data, "PaddleOCR ocr_error"),
                ("Surya", "error") => FormatWorkerError(data, "Surya error"),
                _ => null
            };
        }
        catch (JsonException) { return null; }
    }

    private static string? FormatPaddlePreparation(JsonElement data)
    {
        string? stage = TextField(data, "stage");
        if (stage is not ("checking" or "fetching" or "loading" or "initializing" or "fallback" or "ready"))
            return null;

        var output = new StringBuilder($"PaddleOCR model_preparation stage={stage}");
        string? language = TextField(data, "language");
        if (language is "general" or "korean")
            output.Append($" language={language}");
        string? device = TextField(data, "requested_device");
        if (device is "cpu" or "dml")
            output.Append($" requested_device={device}");
        foreach (string field in new[] { "detection_model", "recognition_model" })
            if (TextField(data, field) is { } model && PaddleModel().IsMatch(model))
                output.Append($" {field}={model}");
        if (data.TryGetProperty("adapter_id", out JsonElement adapter) && adapter.ValueKind == JsonValueKind.Number &&
            adapter.TryGetInt32(out int adapterId) && adapterId >= 0)
            output.Append($" adapter_id={adapterId}");
        if (TextField(data, "error_type") is { } type && PythonIdentifier().IsMatch(type))
            output.Append($" error_type={type}");
        foreach (string field in new[] { "requested_provider", "fallback_provider" })
            if (TextField(data, field) is { } provider && IsPaddleProvider(provider))
                output.Append($" {field}={provider}");
        if (data.TryGetProperty("providers", out JsonElement providers) && providers.ValueKind == JsonValueKind.Array)
            foreach (JsonElement provider in providers.EnumerateArray().Take(8))
                if (provider.ValueKind == JsonValueKind.String && IsPaddleProvider(provider.GetString()))
                    output.Append($" provider={provider.GetString()}");
        return output.ToString();
    }

    private static bool IsPaddleProvider(string? provider) => provider is "Paddle CPU" or "CPUExecutionProvider" or "DmlExecutionProvider";

    private static string? FormatWorkerError(JsonElement data, string title)
    {
        if (TextField(data, "error_type") is not { } type || !PythonIdentifier().IsMatch(type))
            return null;

        var output = new StringBuilder(title);
        string? stage = TextField(data, "stage");
        if (stage is "request" or "preparation" or "inference" or "prepare" or "recognize")
            output.Append($" stage={stage}");
        output.Append($" error_type={type}");
        if (data.TryGetProperty("frames", out JsonElement frames) && frames.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement frame in frames.EnumerateArray().Take(8))
            {
                if (frame.ValueKind == JsonValueKind.String && frame.GetString() is { } trace && PythonStackFrame().IsMatch(trace))
                    output.Append($"\n  {trace}");
                else if (TextField(frame, "function") is { } function && PythonIdentifier().IsMatch(function) &&
                    frame.TryGetProperty("line", out JsonElement line) && line.ValueKind == JsonValueKind.Number &&
                    line.TryGetInt32(out int lineNumber) && lineNumber > 0)
                    output.Append($"\n  {function}:{lineNumber}");
            }
        }
        return output.ToString();
    }

    private static string? TextField(JsonElement data, string name) => data.ValueKind == JsonValueKind.Object &&
        data.TryGetProperty(name, out JsonElement field) && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    internal static string Sanitize(string message)
    {
        if (message.Length > MessageCharacters * 4)
            return "[oversized diagnostic omitted]";

        string value = Ansi().Replace(message, "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (ProtocolField().IsMatch(value))
            return "[OCR protocol data omitted]";

        value = Url().Replace(value, match => Uri.TryCreate(match.Value, UriKind.Absolute, out Uri? uri)
            ? uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped) + "/…"
            : "[URL redacted]");
        value = UrlQuery().Replace(value, "?[redacted]");
        value = SensitiveHeader().Replace(value, "$1[redacted]");
        value = BearerToken().Replace(value, "$1[redacted]");
        value = Credential().Replace(value, "$1[redacted]");
        value = KnownToken().Replace(value, "[redacted]");
        return Truncate(value.TrimEnd(), MessageCharacters);
    }

    private static string Truncate(string value, int length)
    {
        if (value.Length <= length)
            return value;
        int end = char.IsHighSurrogate(value[length - 1]) ? length - 1 : length;
        return value[..end] + "…";
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex Ansi();

    [GeneratedRegex("""["'](?:command|lines|text|rec_texts|word_texts|path)["']\s*:""", RegexOptions.IgnoreCase)]
    private static partial Regex ProtocolField();

    [GeneratedRegex("""[a-z][a-z0-9+.-]*://[^\s<>"']+""", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex("""\?[^\s<>"'?=]*=[^\s<>"']*""")]
    private static partial Regex UrlQuery();

    [GeneratedRegex("""(\b(?:(?:proxy-)?authorization|(?:set-)?cookie)["']?[^\S\r\n]*[:=][^\S\r\n]*)[^\r\n]+""", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveHeader();

    [GeneratedRegex(@"(\bBearer[^\S\r\n]+)[A-Za-z0-9._~+/-]+=*", RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    [GeneratedRegex("""(\b(?:[a-z0-9_-]+[-_])?(?:api[-_ ]?key|access[-_ ]?key|token|secret|password|passwd|credential)(?:[-_][a-z0-9_-]+)?["']?\s*[:=]\s*)(?:"[^"]*"|'[^']*'|[^\s,;]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Credential();

    [GeneratedRegex(@"\b(?:hf_|github_pat_|gh[pousr]_)[A-Za-z0-9_]+")]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"\A(?:korean_)?PP-OCR[A-Za-z0-9_-]{1,64}\z")]
    private static partial Regex PaddleModel();

    [GeneratedRegex(@"\A(?:[A-Za-z_][A-Za-z0-9_]{0,79}|<(?:module|lambda|genexpr|listcomp|dictcomp|setcomp)>)\z")]
    private static partial Regex PythonIdentifier();

    [GeneratedRegex(@"\A[A-Za-z0-9_.-]{1,80}:[0-9]{1,8} (?:[A-Za-z_][A-Za-z0-9_]{0,79}|<(?:module|lambda|genexpr|listcomp|dictcomp|setcomp)>)\z")]
    private static partial Regex PythonStackFrame();
}
