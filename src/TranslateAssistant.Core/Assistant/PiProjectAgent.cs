using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace TranslateAssistant.Core.Assistant;

public sealed record AgentSentence(string Id, int Page, string Raw, string Original, string? Translation,
    IReadOnlyList<string> Tags, bool Confirmed, bool Disagreement);
public sealed record AgentProjectSnapshot(int PageCount, int CurrentPage, IReadOnlyList<AgentSentence> Sentences);
public sealed record AgentProjectEdit(string Kind, string Id, string Text);
public sealed record AgentProjectReply(string Answer, IReadOnlyList<AgentProjectEdit> Edits);
public enum AgentActivityKind { ReplyStarted, ReplyDelta, ToolStarted, ToolFinished }
public sealed record AgentActivity(AgentActivityKind Kind, string? Text = null, string? ToolId = null,
    string? Tool = null, int? Page = null, bool Failed = false);

public sealed class PiProjectAgent
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true
    };

    public async Task<AgentProjectReply> AskAsync(AgentProjectSnapshot snapshot, AssistantConversation conversation, string question,
        string apiKey, Action<AgentActivity> progress, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("请先在设置中填写 DeepSeek API 密钥。");
        string folder = Path.Combine(AppContext.BaseDirectory, "agent");
        string script = Path.Combine(folder, "runner.mjs");
        if (!File.Exists(script) || !Directory.Exists(Path.Combine(folder, "node_modules", "@earendil-works", "pi-agent-core")))
            throw new InvalidOperationException("此构建缺少 Pi Agent 运行组件，请使用完整发布包。");
        string bundled = Path.Combine(folder, OperatingSystem.IsWindows() ? "node.exe" : "node");
        var info = new ProcessStartInfo(File.Exists(bundled) ? bundled : "node")
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true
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
                apiKey, question, snapshot.PageCount, snapshot.CurrentPage, snapshot.Sentences, language = conversation.TargetLanguage,
                history = conversation.Turns.TakeLast(12).Select(turn => new { turn.Question, turn.Reply.Answer })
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
            "reply_delta" when ReadText(entry, "text") is { Length: > 0 } text => new(AgentActivityKind.ReplyDelta, Text: text),
            "tool_started" or "tool_finished" when ReadText(entry, "id") is { Length: > 0 } id =>
                new(type == "tool_started" ? AgentActivityKind.ToolStarted : AgentActivityKind.ToolFinished,
                    ToolId: id, Tool: ReadText(entry, "tool"),
                    Page: entry.TryGetProperty("page", out var page) && page.ValueKind == JsonValueKind.Number &&
                        page.TryGetInt32(out int number) && number > 0 ? number : null,
                    Failed: entry.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True),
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
