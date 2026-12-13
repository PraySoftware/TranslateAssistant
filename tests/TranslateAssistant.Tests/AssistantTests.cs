using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Tests;

public sealed class AssistantTests
{
    [Fact]
    public void PiActivityKeepsToolIdentitySeparateFromReplyText()
    {
        using var started = JsonDocument.Parse("""{"event":"tool_started","id":"read-8","tool":"list_sentences","page":8}""");
        using var ended = JsonDocument.Parse("""{"event":"tool_finished","id":"read-8","tool":"list_sentences","failed":true}""");
        using var reply = JsonDocument.Parse("""{"event":"reply_delta","text":"已读取"}""");
        using var result = JsonDocument.Parse("""{"answer":"完成","edits":[]}""");

        Assert.Equal(new(AgentActivityKind.ToolStarted, ToolId: "read-8", Tool: "list_sentences", Page: 8),
            PiProjectAgent.ReadActivity(started.RootElement));
        Assert.Equal(new(AgentActivityKind.ToolFinished, ToolId: "read-8", Tool: "list_sentences", Failed: true),
            PiProjectAgent.ReadActivity(ended.RootElement));
        Assert.Equal(new(AgentActivityKind.ReplyDelta, Text: "已读取"), PiProjectAgent.ReadActivity(reply.RootElement));
        Assert.Null(PiProjectAgent.ReadActivity(result.RootElement));
    }

    [Fact]
    public async Task ReviewFollowUpReplaysTheSystemPromptImagesBothReadingsAndPriorTurns()
    {
        var chat = Start(AssistantTask.OcrReview) with
        {
            Context = [new(0, "She opened the door.")],
            Turns = [new("Check the image", new("The light glowed.", [new("The light glowed.", "The image shows a g.")]))]
        };
        using var handler = new ReplyHandler(new("The letter is a g.", []));
        using var http = new HttpClient(handler);
        var reply = await new DeepSeekClient(http).ReplyAsync("test-key", chat, "Why?", [new(1, [1, 2, 3])], default);

        Assert.Equal("The letter is a g.", reply.Answer);
        Assert.Equal("https://api.deepseek.com/chat/completions", handler.Uri?.AbsoluteUri);
        Assert.Equal("Bearer", handler.Scheme);
        using var input = JsonDocument.Parse(handler.Body!);
        var root = input.RootElement;
        Assert.Equal(DeepSeekClient.Model, root.GetProperty("model").GetString());
        Assert.Equal("enabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("high", root.GetProperty("reasoning_effort").GetString());
        var messages = root.GetProperty("messages");
        Assert.Equal(4, messages.GetArrayLength());
        Assert.Contains("Test instructions", messages[0].GetProperty("content").GetString());
        var parts = messages[1].GetProperty("content");
        Assert.Contains("PaddleOCR：The light flowed.", parts[0].GetProperty("text").GetString());
        Assert.Contains("Surya：The light glowed.", parts[0].GetProperty("text").GetString());
        Assert.Contains("第 1 页：She opened the door.", parts[0].GetProperty("text").GetString());
        Assert.Equal("data:image/png;base64,AQID", parts[2].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal("Check the image", parts[3].GetProperty("text").GetString());
        Assert.Contains("The image shows a g.", messages[2].GetProperty("content").GetString());
        Assert.Equal("Why?", messages[3].GetProperty("content").GetString());
    }

    [Fact]
    public async Task PolishKeepsTheSourceLanguageAndOmitsOcrAndTranslationInstructions()
    {
        var chat = Start(AssistantTask.Polish);
        using var handler = new ReplyHandler(new("Edited.", [new("It glowed.", "Shorter"), new("The light shone.", "More direct")]));
        using var http = new HttpClient(handler);
        await new DeepSeekClient(http).ReplyAsync("test-key", chat, "Polish", [], default);
        using var input = JsonDocument.Parse(handler.Body!);
        var messages = input.RootElement.GetProperty("messages");
        string? prompt = messages[0].GetProperty("content").GetString();
        Assert.Contains("保留原文语言", prompt);
        Assert.DoesNotContain("目标语言是", prompt);
        Assert.Equal("待润色文字：The light glowed.", messages[1].GetProperty("content")[0].GetProperty("text").GetString());
        Assert.DoesNotContain("image_url", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitialTranslationRequiresTwoDistinctExplainedOptionsAndSendsOnlyChosenText()
    {
        var chat = Start(AssistantTask.Translation);
        using var handler = new ReplyHandler(new("Two readings.", [new("译文", "解释"), new("译文 ", "另一条解释")]));
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new DeepSeekClient(http).ReplyAsync("test-key", chat, "Translate", [], default));

        Assert.Contains("The light glowed.", handler.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("The light flowed.", handler.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("image_url", handler.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitialTranslationSendsSelectedReferenceSentencesWithTheirPageNumbers()
    {
        var chat = Start(AssistantTask.Translation) with
        {
            Context = [new(0, "She opened the door."), new(2, "He was still awake.")]
        };
        using var handler = new ReplyHandler(new("Two readings.", [new("灯亮了。", "直接"), new("灯发着光。", "侧重状态")]));
        using var http = new HttpClient(handler);
        await new DeepSeekClient(http).ReplyAsync("test-key", chat, "Translate", [], default);

        using var input = JsonDocument.Parse(handler.Body!);
        Assert.Equal("enabled", input.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal("high", input.RootElement.GetProperty("reasoning_effort").GetString());
        var parts = input.RootElement.GetProperty("messages")[1].GetProperty("content");
        string? prompt = parts[0].GetProperty("text").GetString();
        Assert.Contains("原文：The light glowed.", prompt);
        Assert.Contains("第 1 页：She opened the door.\n第 3 页：He was still awake.", prompt);
        Assert.Equal("Translate", parts[1].GetProperty("text").GetString());
        Assert.DoesNotContain("image_url", handler.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AssistantTask.OcrReview, AssistantThinkingEffort.Off, "disabled", "none")]
    [InlineData(AssistantTask.Translation, AssistantThinkingEffort.Low, "enabled", "low")]
    [InlineData(AssistantTask.Polish, AssistantThinkingEffort.Low, "enabled", "low")]
    [InlineData(AssistantTask.Translation, AssistantThinkingEffort.Max, "enabled", "max")]
    public async Task RequestUsesTheSelectedThinkingEffortForItsTask(AssistantTask task, AssistantThinkingEffort effort,
        string expectedMode, string expectedEffort)
    {
        var settings = task == AssistantTask.OcrReview
            ? new AppSettings { AssistantReviewThinkingEffort = effort }
            : new AppSettings { AssistantTranslationThinkingEffort = effort };
        var chat = Start(task) with { Turns = [new("First question", new("First reply", []))] };
        IReadOnlyList<AssistantImage> images = task == AssistantTask.OcrReview ? [new(1, [1, 2, 3])] : [];
        using var handler = new ReplyHandler(new("Follow-up reply", []));
        using var http = new HttpClient(handler);
        await new DeepSeekClient(http).ReplyAsync("test-key", chat, "Follow-up question", images, settings.ThinkingEffortFor(task), default);

        using var input = JsonDocument.Parse(handler.Body!);
        Assert.Equal(expectedMode, input.RootElement.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal(expectedEffort, input.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task ConversationHistoriesStayInSessionAndAreNotSavedInProject()
    {
        using var files = new TestFiles();
        using var source = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(source, "synthetic.pdf");
        var context = new SentenceLocation(0, [PageQuad.FromRect(new PageRect(.2, .3, .4, .05))]);
        var review = Start(AssistantTask.OcrReview) with
        {
            ImageLocations = [context],
            Context = [new(0, "She opened the door.")]
        };
        var translation = Start(AssistantTask.Translation);
        var first = new AssistantTurn("请判断", new("见图", [new("The light glowed.", "理由")]));
        var last = new AssistantTurn("再解释", new("第二轮", []));
        Assert.False(session.IsDirty);
        var saved = Assert.IsType<AssistantConversation>(session.TryAppendAssistantTurn(review, first, default));
        Assert.NotNull(session.TryAppendAssistantTurn(saved, last, default));
        Assert.Null(session.TryAppendAssistantTurn(saved, last, default));
        Assert.NotNull(session.TryAppendAssistantTurn(translation, new("翻译", new("两条", [new("灯亮了。", "直接"), new("灯发着光。", "侧重状态")])), default));
        // AI conversations do not dirty the project or persist into .taproj archives.
        Assert.False(session.IsDirty);
        var inSession = Assert.Single(session.GetAssistantConversations(AssistantTask.OcrReview));
        Assert.Equal("第二轮", inSession.Turns[1].Reply.Answer);
        Assert.Single(session.GetAssistantConversations(AssistantTask.Translation));

        string path = files.PathFor("conversation.taproj");
        await session.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        Assert.Empty(reopened.GetAssistantConversations());
    }

    private static AssistantConversation Start(AssistantTask mode) => AssistantConversation.Start("sentence", mode,
        "The light glowed.", "The light flowed.", "The light glowed.", "简体中文", "Test instructions", []);

    private sealed class ReplyHandler(AssistantReply reply) : HttpMessageHandler
    {
        public Uri? Uri { get; private set; }
        public string? Scheme { get; private set; }
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Uri = request.RequestUri;
            Scheme = request.Headers.Authorization?.Scheme;
            Body = await request.Content!.ReadAsStringAsync(token);
            var content = JsonSerializer.Serialize(reply, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
            };
        }
    }
}
