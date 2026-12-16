using System.Diagnostics;
using System.Text;
using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Desktop;

/// <summary>Optional local CJK tokenizer. Runtime is downloaded on first use.</summary>
public sealed class CjkNlpSegmenter : ICjkNlpSegmenter, IDisposable
{
    private const string ExpectedVersion = "jieba-0.42.1/sudachi-0.6.10/kiwi-0.25.1";
    private readonly Func<IProgress<string>?, CancellationToken, Task<string>> getPython;
    private readonly string scriptPath;
    private readonly OcrDiagnosticLog? diagnostics;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Process? process;
    private StreamWriter? input;
    private StreamReader? output;
    private Task? stderrDrain;
    private int requestId;
    private bool disposed;

    public CjkNlpSegmenter(Func<CancellationToken, Task<OcrRuntimeInstaller>> getInstaller, string scriptPath, OcrDiagnosticLog? diagnostics = null)
    {
        getPython = async (progress, token) =>
        {
            var installer = await getInstaller(token).ConfigureAwait(false);
            return await installer.EnsureCjkNlpAsync(progress, token).ConfigureAwait(false);
        };
        this.scriptPath = Path.GetFullPath(scriptPath);
        this.diagnostics = diagnostics;
    }

    internal CjkNlpSegmenter(string python, string scriptPath)
    {
        getPython = (_, _) => Task.FromResult(python);
        this.scriptPath = scriptPath;
    }

    public IReadOnlyList<string> UserWords { get; set; } = [];

    public string Version => UserWords.Count == 0
        ? ExpectedVersion
        : ExpectedVersion + "+ud:" + UserWords.Count;

    public async Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
        IProgress<string>? progress, CancellationToken token)
    {
        if (language is not (AnalysisLanguage.Chinese or AnalysisLanguage.Japanese or AnalysisLanguage.Korean))
            return null;
        if (string.IsNullOrEmpty(text))
            return new CjkNlpResult([], [], Version);
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!await EnsureWorkerAsync(progress, token).ConfigureAwait(false))
                return null;
            string languageCode = language switch
            {
                AnalysisLanguage.Chinese => "zh",
                AnalysisLanguage.Japanese => "ja",
                _ => "ko"
            };
            int id = Interlocked.Increment(ref requestId);
            string request = JsonSerializer.Serialize(new
            {
                id,
                language = languageCode,
                text,
                target,
                userWords = language == AnalysisLanguage.Korean && UserWords.Count > 0 ? UserWords : null
            });
            await input!.WriteLineAsync(request.AsMemory(), token).ConfigureAwait(false);
            await input.FlushAsync(token).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            string? line = await output!.ReadLineAsync(timeout.Token).ConfigureAwait(false);
            if (line is null)
            {
                diagnostics?.Write("CJK NLP", "worker closed stdout");
                StopWorker();
                return null;
            }
            using var document = JsonDocument.Parse(line);
            JsonElement root = document.RootElement;
            if (!root.TryGetProperty("ok", out JsonElement ok) || ok.ValueKind != JsonValueKind.True)
            {
                string error = root.TryGetProperty("error", out JsonElement message) &&
                    message.ValueKind == JsonValueKind.String ? message.GetString() ?? "unknown" : "unknown";
                diagnostics?.Write("CJK NLP", $"{languageCode} tokenizer failed: {error}");
                return null;
            }
            if (!root.TryGetProperty("tokens", out JsonElement tokenArray) ||
                tokenArray.ValueKind != JsonValueKind.Array)
                return null;
            var tokens = new List<AnalysisToken>();
            var morphemes = new List<AnalysisMorpheme>();
            int morphemeId = 0;
            foreach (JsonElement item in tokenArray.EnumerateArray())
            {
                string surface = String(item, "surface");
                int start = Integer(item, "start");
                int end = Integer(item, "end");
                if (surface.Length == 0 || start < 0 || end <= start || end > text.Length)
                {
                    diagnostics?.Write("CJK NLP", $"invalid span {start}..{end} for '{surface}'");
                    return null;
                }
                string tokenId = "t" + tokens.Count;
                tokens.Add(new AnalysisToken(tokenId, surface, new AnalysisSpan(start, end),
                    String(item, "lemma") is { Length: > 0 } lemma ? lemma : surface,
                    String(item, "upos") is { Length: > 0 } upos ? upos : "X",
                    StringOrNull(item, "xpos"), []));
                if (item.TryGetProperty("morphemes", out JsonElement nested) &&
                    nested.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement morpheme in nested.EnumerateArray())
                    {
                        string form = String(morpheme, "form");
                        int mStart = Integer(morpheme, "start");
                        int mEnd = Integer(morpheme, "end");
                        if (form.Length == 0 || mStart < 0 || mEnd < mStart || mEnd > text.Length)
                            continue;
                        morphemes.Add(new AnalysisMorpheme("m" + morphemeId++, tokenId, form,
                            String(morpheme, "kind"), String(morpheme, "mapping"),
                            new AnalysisSpan(mStart, mEnd), "")
                        {
                            RawScore = morpheme.TryGetProperty("score", out var weight) && weight.TryGetDouble(out var value) ? value : null,
                            IsOov = morpheme.TryGetProperty("oov", out var oov) && oov.ValueKind == JsonValueKind.True
                        });
                    }
                }
            }
            if (tokens.Count == 0)
                return null;
            string version = String(root, "version") is { Length: > 0 } returned ? returned : Version;
            double? score = root.TryGetProperty("score", out JsonElement scoreEl) && scoreEl.TryGetDouble(out double rawScore)
                ? rawScore : null;
            return new CjkNlpResult([.. tokens], [.. morphemes], version, score);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            diagnostics?.Write("CJK NLP", "worker request timed out");
            StopWorker();
            return null;
        }
        catch (Exception error)
        {
            diagnostics?.Write("CJK NLP", $"worker request failed: {error.GetType().Name}: {error.Message}");
            StopWorker();
            return null;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<bool> EnsureWorkerAsync(IProgress<string>? progress, CancellationToken token)
    {
        if (process is { HasExited: false })
            return true;
        StopWorker();
        if (!File.Exists(scriptPath))
        {
            diagnostics?.Write("CJK NLP", $"worker script missing: {scriptPath}");
            return false;
        }
        try
        {
            string python = await getPython(progress, token).ConfigureAwait(false);
            var start = new ProcessStartInfo(python)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            start.ArgumentList.Add(scriptPath);
            start.Environment["PYTHONIOENCODING"] = "utf-8";
            start.Environment["PYTHONUTF8"] = "1";
            start.Environment["PYTHONUNBUFFERED"] = "1";
            var started = Process.Start(start);
            if (started is null)
                return false;
            process = started;
            input = started.StandardInput;
            output = started.StandardOutput;
            input.AutoFlush = true;
            stderrDrain = Task.Run(async () =>
            {
                try
                {
                    while (await started.StandardError.ReadLineAsync(token).ConfigureAwait(false) is { } line)
                    {
                        if (line.Contains("Warning", StringComparison.OrdinalIgnoreCase) ||
                            line.Contains("Error", StringComparison.OrdinalIgnoreCase))
                            diagnostics?.Write("CJK NLP stderr", line);
                    }
                }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
            }, CancellationToken.None);
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        {
            diagnostics?.Write("CJK NLP", $"startup failed: {error.GetType().Name}: {error.Message}");
            StopWorker();
            return false;
        }
    }

    private void StopWorker()
    {
        try
        {
            if (process is { HasExited: false })
                process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        process = null;
        input = null;
        output = null;
        stderrDrain = null;
    }

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? "" : "";

    private static string? StringOrNull(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static int Integer(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int number) ? number : -1;

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        StopWorker();
        gate.Dispose();
        stderrDrain = null;
    }
}
