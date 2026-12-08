using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using TranslateAssistant.Core.Platform;

namespace TranslateAssistant.Core.Assistant;

public sealed record AgentSentence(string Id, int Page, string Raw, string Original, string? Translation,
    IReadOnlyList<string> Tags, bool Confirmed, bool Disagreement);
public sealed record AgentProjectSnapshot(int PageCount, int CurrentPage, IReadOnlyList<AgentSentence> Sentences);
public sealed record AgentProjectEdit(string Kind, string Id, string Text);
public sealed record AgentProjectReply(string Answer, IReadOnlyList<AgentProjectEdit> Edits);
public enum AgentAccess { Conversation, ReadProject, ProposeEdits }
public enum AgentScope { CurrentPage, EntireProject }
public sealed record AgentAttachment(string Name, string? Text = null, string? MimeType = null, byte[]? Data = null);
public sealed record AgentRunOptions(string Model, string Effort, AgentAccess Access, AgentScope Scope)
{
    public bool SupportsImages => Model == "deepseek-flash";
}
public enum AgentActivityKind { ReplyStarted, ReplyDelta, ThinkingDelta, ToolStarted, ToolFinished }
public sealed record AgentActivity(AgentActivityKind Kind, string? Text = null, string? ToolId = null,
    string? Tool = null, int? Page = null, bool Failed = false, string? Detail = null);

public sealed class PiProjectAgent
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    public async Task<AgentProjectReply> AskAsync(AgentProjectSnapshot snapshot, AssistantConversation conversation, string question,
        string apiKey, AgentRunOptions options, IReadOnlyList<AgentAttachment> attachments,
        Action<AgentActivity> progress, CancellationToken token,
        IReadOnlyList<AssistantGlossaryTerm>? glossary = null)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 DeepSeek API 密钥。");
        if (options.Model is not ("deepseek-flash" or "deepseek-v4-pro") ||
            options.Effort is not ("off" or "low" or "high" or "max") ||
            (!options.SupportsImages && options.Effort == "low") ||
            !Enum.IsDefined(options.Access) || !Enum.IsDefined(options.Scope))
            throw new ArgumentException("Pi Agent 的模型、思考强度或权限无效。");
        if (attachments.Count > 6 || attachments.Any(item => item.Name.Length is 0 or > 250 ||
            (item.Data is null ? item.Text is not { Length: > 0 and <= 40000 } : !options.SupportsImages ||
            item.Data.Length is 0 or > 4_000_000 || item.MimeType is not ("image/png" or "image/jpeg" or "image/gif" or "image/webp"))))
            throw new ArgumentException("请检查附件类型、大小和当前模型的图像支持。");
        var allowedSentences = (options.Access == AgentAccess.Conversation ? [] : snapshot.Sentences
            .Where(sentence => options.Scope == AgentScope.EntireProject || sentence.Page == snapshot.CurrentPage)).ToArray();
        int? scopePage = options.Access != AgentAccess.Conversation && options.Scope == AgentScope.CurrentPage
            ? snapshot.CurrentPage : null;
        // A run with restricted scope must not replay broader context from an earlier turn.
        var history = conversation.Turns.Where(turn => turn.Access is { } prior
            ? prior == options.Access && turn.AgentScopePage == scopePage
            : options.Access != AgentAccess.Conversation && scopePage is null).TakeLast(12);
        string folder = InstalledFiles.ResourceDirectory("agent");
        string script = Path.Combine(folder, "runner.mjs");
        if (!File.Exists(script) || !Directory.Exists(Path.Combine(folder, "node_modules", "@earendil-works", "pi-agent-core")))
            throw new InvalidOperationException("此构建缺少 Pi Agent 运行组件，请使用完整发布包。");
        string bundled = InstalledFiles.PiAgentExecutable;
        var info = new ProcessStartInfo(File.Exists(bundled) ? bundled : "node")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            // The runner emits UTF-8 JSON; decode it as UTF-8 instead of the Windows code page.
            StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(false)
        };
        info.Environment.Remove("NODE_OPTIONS");
        info.Environment.Remove("DEEPSEEK_API_KEY");
        info.Environment["NODE_USE_ENV_PROXY"] = "1";
        info.ArgumentList.Add(script);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        using Process process = Open(info);
        using var registration = deadline.Token.Register(() => Stop(process));
        Task<string> log = process.StandardError.ReadToEndAsync(deadline.Token);
        try
        {
            await JsonSerializer.SerializeAsync(process.StandardInput.BaseStream, new
            {
                apiKey, question, snapshot.PageCount, snapshot.CurrentPage, sentences = allowedSentences, language = conversation.TargetLanguage,
                options.Model, options.Effort, readProject = options.Access != AgentAccess.Conversation,
                editProject = options.Access == AgentAccess.ProposeEdits, attachments,
                glossary = glossary is { Count: > 0 } ? glossary : null,
                history = history.Select(turn => new { turn.Question, turn.Reply.Answer })
            }, Json, deadline.Token);
            process.StandardInput.Close();
            string? agentError = null;
            AgentProjectReply? reply = null;
            while (await process.StandardOutput.ReadLineAsync(deadline.Token) is { } line)
            {
                using JsonDocument message = JsonDocument.Parse(line);
                JsonElement entry = message.RootElement;
                if (ReadActivity(entry) is { } activity)
                    progress(activity);
                else if (entry.TryGetProperty("error", out var error))
                    agentError = error.GetString();
                else if (entry.TryGetProperty("answer", out _))
                    reply = entry.Deserialize<AgentProjectReply>(Json);
            }
            await process.WaitForExitAsync(deadline.Token);
            if (process.ExitCode != 0 || reply is null || string.IsNullOrWhiteSpace(reply.Answer) || reply.Edits.Count > 80)
            {
                string? diagnostic = agentError ?? (await log);
                string safe = diagnostic.Replace(apiKey, "[hidden]", StringComparison.Ordinal).Trim();
                throw new InvalidOperationException(safe.Length > 0 ? safe[..Math.Min(safe.Length, 450)] : "Pi Agent 未返回可用结果。");
            }
            if (reply.Edits.Count > 0)
            {
                var allowedIds = allowedSentences.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                if (options.Access != AgentAccess.ProposeEdits || reply.Edits.Any(edit => !allowedIds.Contains(edit.Id)))
                    throw new InvalidOperationException("Pi Agent 返回了超出此任务权限的修改。");
            }
            return reply;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("Pi Agent 请求超时，可重试。");
        }
        finally { Stop(process); }
    }

    internal static AgentActivity? ReadActivity(JsonElement entry)
    {
        string? type = ReadText(entry, "event");
        return type switch
        {
            "reply_started" => new(AgentActivityKind.ReplyStarted),
            "thinking_delta" when ReadText(entry, "text") is { Length: > 0 } text => new(AgentActivityKind.ThinkingDelta, Text: text),
            "reply_delta" when ReadText(entry, "text") is { Length: > 0 } text => new(AgentActivityKind.ReplyDelta, Text: text),
            "tool_started" or "tool_finished" when ReadText(entry, "id") is { Length: > 0 } id =>
                new(type == "tool_started" ? AgentActivityKind.ToolStarted : AgentActivityKind.ToolFinished,
                    ToolId: id, Tool: ReadText(entry, "tool"),
                    Page: entry.TryGetProperty("page", out var page) && page.ValueKind == JsonValueKind.Number &&
                        page.TryGetInt32(out int number) && number > 0 ? number : null,
                    Failed: entry.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True,
                    Detail: ReadText(entry, "detail")),
            _ => null
        };

        static string? ReadText(JsonElement value, string name) =>
            value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;
    }

    private static Process Open(ProcessStartInfo info)
    {
        try { return Process.Start(info) ?? throw new IOException("无法启动 Pi Agent。"); }
        catch (Win32Exception error) { throw new IOException("无法启动 Pi Agent 的 Node.js 运行环境。", error); }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }
}
