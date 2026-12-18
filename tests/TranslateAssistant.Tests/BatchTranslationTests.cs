using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Tests;

public sealed class BatchTranslationTests
{
    [Fact]
    public async Task CollectCandidatesSkipsConfirmedTranslationsAndUnconfirmedOriginals()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.", "Third sentence.");
        session.ConfirmSentenceOriginal(entries[0], entries[0].Text);
        session.ConfirmSentenceOriginal(entries[1], entries[1].Text);
        session.ConfirmSentenceTranslation(entries[1], "第二句译文");
        var request = DefaultRequest();

        BatchTranslationItem item = Assert.Single(BatchTranslationQueue.CollectCandidates(session, request));
        Assert.Equal(entries[0].Id, item.Entry.Id);
        Assert.Equal(0, item.Page);
        Assert.Equal("First sentence.", item.SourceText);

        var includingUnconfirmed = BatchTranslationQueue.CollectCandidates(session,
            request with { IncludeUnconfirmedOriginals = true });
        Assert.Equal([entries[0].Id, entries[2].Id], includingUnconfirmed.Select(candidate => candidate.Entry.Id).ToArray());
        Assert.Equal(["First sentence.", "Third sentence."],
            includingUnconfirmed.Select(candidate => candidate.SourceText).ToArray());
    }

    [Fact]
    public async Task CollectCandidatesHonorsExistingDraftsAndOverwriteFlag()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        session.ConfirmSentenceOriginal(entries[0], entries[0].Text);
        session.ConfirmSentenceOriginal(entries[1], entries[1].Text);
        Assert.True(session.SetTranslationDraft(entries[0], "旧草稿"));
        session.ConfirmSentenceTranslation(entries[1], "已确认译文");
        var request = DefaultRequest();

        Assert.Empty(BatchTranslationQueue.CollectCandidates(session, request));

        var overwriting = BatchTranslationQueue.CollectCandidates(session,
            request with { OverwriteExistingDrafts = true });
        BatchTranslationItem item = Assert.Single(overwriting);
        Assert.Equal(entries[0].Id, item.Entry.Id);
        Assert.Equal("First sentence.", item.SourceText);
    }

    [Fact]
    public async Task CollectCandidatesFiltersByPages()
    {
        using var session = await OpenSessionAsync(pageCount: 2);
        var page0 = SeedPage(session, 0, "Page zero first.", "Page zero second.");
        var page1 = SeedPage(session, 1, "Page one first.", "Page one second.");
        foreach (SentenceOutlineEntry entry in page0.Concat(page1))
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest() with { Pages = new HashSet<int> { 1 } };

        var pageOneItems = BatchTranslationQueue.CollectCandidates(session, request);
        Assert.Equal([page1[0].Id, page1[1].Id], pageOneItems.Select(candidate => candidate.Entry.Id).ToArray());
        Assert.All(pageOneItems, candidate => Assert.Equal(1, candidate.Page));
        Assert.Equal(["Page one first.", "Page one second."],
            pageOneItems.Select(candidate => candidate.SourceText).ToArray());

        var pageZeroItems = BatchTranslationQueue.CollectCandidates(session,
            request with { Pages = new HashSet<int> { 0 } });
        Assert.Equal([page0[0].Id, page0[1].Id], pageZeroItems.Select(candidate => candidate.Entry.Id).ToArray());
        Assert.All(pageZeroItems, candidate => Assert.Equal(0, candidate.Page));
    }

    [Fact]
    public async Task CollectCandidatesIncludesSurroundingContextAndActiveGlossary()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "Opening line.", "Second line.", "The light glowed.",
            "Fourth line.", "Closing line.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        foreach (SentenceOutlineEntry neighbor in new[] { entries[0], entries[1], entries[3], entries[4] })
            session.ConfirmSentenceTranslation(neighbor, "已译");
        session.UpsertTerm(new TermConcept("term-light", TermKind.Item, TermStatus.Locked,
            new TermForm("en", "light", "light"), [new TermLabel("zh", "光")], [],
            [new TermEvidence("User", "核心术语")], [], new GlossaryRule(), "照明",
            DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
        var request = DefaultRequest();

        BatchTranslationItem item = Assert.Single(BatchTranslationQueue.CollectCandidates(session, request));
        Assert.Equal(entries[2].Id, item.Entry.Id);
        Assert.Equal("The light glowed.", item.SourceText);
        AssistantContextLine[] expectedContext =
        [
            new(0, "Opening line."),
            new(0, "Second line."),
            new(0, "Fourth line."),
            new(0, "Closing line.")
        ];
        Assert.Equal(expectedContext, item.Context.ToArray());
        AssistantGlossaryTerm glossary = Assert.Single(item.Glossary);
        Assert.Equal("light", glossary.Source);
        Assert.Equal("光", glossary.Translation);
        Assert.True(glossary.Locked);

        BatchTranslationItem withoutGlossary = Assert.Single(BatchTranslationQueue.CollectCandidates(session,
            request with { UseGlossary = false }));
        Assert.Empty(withoutGlossary.Glossary);
        Assert.Equal(expectedContext, withoutGlossary.Context.ToArray());
    }

    [Fact]
    public async Task RunAsyncTranslatesSequentiallyNotifiesDraftsReportsProgressAndSendsNoImages()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        Assert.Equal(2, items.Count);

        using var handler = new Handler((_, call) => call == 1
            ? OpenAiMessage("""{"translation":"  第一句译文  "}""")
            : OpenAiMessage("""{"translation":"第二句译文"}"""));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();
        var progressLog = new List<BatchTranslationProgress>();

        BatchTranslationSummary summary = await queue.RunAsync([Provider("Primary", "primary.invalid")],
            items, request, (_, draft) => drafts.Add(draft),
            new InlineProgress<BatchTranslationProgress>(progressLog.Add));

        Assert.Equal(new BatchTranslationSummary(2, 2, 0, false, null), summary);
        Assert.Equal(["第一句译文", "第二句译文"], drafts);
        Assert.Equal(2, handler.Calls);
        Assert.All(handler.Uris, uri => Assert.Equal("https://primary.invalid/v1/chat/completions", uri.AbsoluteUri));
        Assert.Equal(2, progressLog.Count);
        Assert.Equal(new BatchTranslationProgress(1, 2, 1, 0, 0, "第一句译文"), progressLog[0]);
        Assert.Equal(new BatchTranslationProgress(2, 2, 2, 0, 0, "第二句译文"), progressLog[1]);

        for (int index = 0; index < handler.Bodies.Count; index++)
        {
            string body = handler.Bodies[index];
            Assert.DoesNotContain("image_url", body, StringComparison.Ordinal);
            Assert.DoesNotContain("data:image", body, StringComparison.Ordinal);
            using var document = JsonDocument.Parse(body);
            JsonElement root = document.RootElement;
            Assert.Equal("test-model", root.GetProperty("model").GetString());
            Assert.False(root.TryGetProperty("thinking", out _));
            JsonElement messages = root.GetProperty("messages");
            Assert.Equal(2, messages.GetArrayLength());
            Assert.Equal("system", messages[0].GetProperty("role").GetString());
            string system = messages[0].GetProperty("content").GetString()!;
            Assert.Contains("简体中文", system);
            Assert.Contains("保持简洁。", system);
            Assert.Contains("translation", system);
            JsonElement userMessage = messages[1];
            Assert.Equal("user", userMessage.GetProperty("role").GetString());
            Assert.Equal(JsonValueKind.String, userMessage.GetProperty("content").ValueKind);
            Assert.Contains(items[index].SourceText, userMessage.GetProperty("content").GetString()!);
        }
    }

    [Fact]
    public async Task RunAsyncFallsBackToTheNextProviderAfterHttpFailure()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.");
        session.ConfirmSentenceOriginal(entries[0], entries[0].Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var handler = new Handler((_, call) => call == 1
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : OpenAiMessage("""{"translation":"回退译文"}"""));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();

        BatchTranslationSummary summary = await queue.RunAsync(
            [Provider("Primary", "primary.invalid"), Provider("Secondary", "secondary.invalid")],
            items, request, (_, draft) => drafts.Add(draft));

        Assert.Equal(new BatchTranslationSummary(1, 1, 0, false, null), summary);
        Assert.Equal(["回退译文"], drafts);
        Assert.Equal(2, handler.Calls);
        Assert.Equal("https://primary.invalid/v1/chat/completions", handler.Uris[0].AbsoluteUri);
        Assert.Equal("https://secondary.invalid/v1/chat/completions", handler.Uris[1].AbsoluteUri);
    }

    [Fact]
    public async Task RunAsyncCancellationMidBatchPreservesDraftsAndReportsCanceled()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var cancellation = new CancellationTokenSource();
        using var handler = new Handler((_, call) => OpenAiMessage(call == 1
            ? """{"translation":"第一句译文"}"""
            : """{"translation":"第二句译文"}"""));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();
        var progressLog = new List<BatchTranslationProgress>();

        BatchTranslationSummary summary = await queue.RunAsync([Provider("Primary", "primary.invalid")],
            items, request, (item, draft) =>
            {
                drafts.Add(draft);
                Assert.True(session.SetTranslationDraft(item.Entry, draft));
                cancellation.Cancel();
            }, new InlineProgress<BatchTranslationProgress>(progressLog.Add), cancellation.Token);

        Assert.Equal(new BatchTranslationSummary(2, 1, 0, true, null), summary);
        Assert.Equal(["第一句译文"], drafts);
        Assert.Equal(1, handler.Calls);
        Assert.Single(progressLog);
        Assert.Equal(1, progressLog[0].Completed);
        Assert.Equal(1, progressLog[0].Succeeded);
        Assert.Equal("第一句译文", session.GetSentenceEdit(items[0].Entry)?.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(items[1].Entry)?.TranslationDraft);
        Assert.True(session.HasTranslationDrafts);
    }

    [Fact]
    public async Task RunAsyncContinuesAfterPerItemFailureAndKeepsFirstError()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var handler = new Handler((_, call) => call <= 3
            ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
            : OpenAiMessage("""{"translation":"第二句译文"}"""));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();
        var progressLog = new List<BatchTranslationProgress>();

        BatchTranslationSummary summary = await queue.RunAsync([Provider("Primary", "primary.invalid")],
            items, request, (_, draft) => drafts.Add(draft),
            new InlineProgress<BatchTranslationProgress>(progressLog.Add));

        Assert.Equal(2, summary.Total);
        Assert.Equal(1, summary.Succeeded);
        Assert.Equal(1, summary.Failed);
        Assert.False(summary.Canceled);
        Assert.Contains("HTTP 500", summary.FirstError);
        Assert.Equal(["第二句译文"], drafts);
        Assert.Equal(4, handler.Calls);
        Assert.Equal(2, progressLog.Count);
        Assert.Equal(new BatchTranslationProgress(1, 2, 0, 1, 0, "Primary · HTTP 500"), progressLog[0]);
        Assert.Equal(new BatchTranslationProgress(2, 2, 1, 1, 0, "第二句译文"), progressLog[1]);
    }

    [Fact]
    public async Task RunAsyncRejectsEmptyJsonTranslationAndFallsBackToPlainText()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var handler = new Handler((_, call) => call <= 3
            ? OpenAiMessage("""{"translation":"   "}""")
            : OpenAiMessage("Plain fallback translation"));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();

        BatchTranslationSummary summary = await queue.RunAsync([Provider("Primary", "primary.invalid")],
            items, request, (_, draft) => drafts.Add(draft));

        Assert.Equal(2, summary.Total);
        Assert.Equal(1, summary.Succeeded);
        Assert.Equal(1, summary.Failed);
        Assert.False(summary.Canceled);
        Assert.Contains("回复格式无效", summary.FirstError);
        Assert.Equal(["Plain fallback translation"], drafts);
    }

    [Fact]
    public async Task RunAsyncStopsAfterFirstFailureWhenNoProvidersAreConfigured()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First sentence.", "Second sentence.");
        foreach (SentenceOutlineEntry entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var handler = new Handler((_, _) => throw new InvalidOperationException("should not be called"));
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new List<string>();
        var progressLog = new List<BatchTranslationProgress>();

        BatchTranslationSummary summary = await queue.RunAsync([], items, request, (_, draft) => drafts.Add(draft),
            new InlineProgress<BatchTranslationProgress>(progressLog.Add));

        Assert.Equal(new BatchTranslationSummary(2, 0, 1, false, "请先配置可用的 AI 服务。"), summary);
        Assert.Equal(0, handler.Calls);
        Assert.Empty(drafts);
        Assert.Single(progressLog);
        Assert.Equal(0, progressLog[0].Succeeded);
        Assert.Equal(1, progressLog[0].Failed);
    }

    [Fact]
    public async Task SetTranslationDraftNormalizesAndPreservesConfirmedFields()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "Raw source one.", "Raw source two.");
        SentenceOutlineEntry entry = entries[0];
        session.ConfirmSentenceOriginal(entry, "Corrected source.");
        session.ConfirmSentenceTranslation(entry, "已确认译文");

        Assert.True(session.SetTranslationDraft(entry, "  第一稿  "));
        SentenceEdit? edit = session.GetSentenceEdit(entry);
        Assert.Equal("Corrected source.", edit?.OriginalText);
        Assert.Equal("已确认译文", edit?.Translation);
        Assert.True(edit?.OriginalConfirmed);
        Assert.Equal("第一稿", edit?.TranslationDraft);
        Assert.True(session.HasTranslationDrafts);

        Assert.False(session.SetTranslationDraft(entry, " 第一稿 "));
        Assert.Equal("第一稿", session.GetSentenceEdit(entry)?.TranslationDraft);
        Assert.Equal("已确认译文", session.GetSentenceEdit(entry)?.Translation);

        Assert.True(session.SetTranslationDraft(entry, "   "));
        Assert.Null(session.GetSentenceEdit(entry)?.TranslationDraft);
        Assert.Equal("Corrected source.", session.GetSentenceEdit(entry)?.OriginalText);
        Assert.Equal("已确认译文", session.GetSentenceEdit(entry)?.Translation);
        Assert.True(session.GetSentenceEdit(entry)?.OriginalConfirmed);
        Assert.False(session.HasTranslationDrafts);

        Assert.False(session.SetTranslationDraft(entries[1], " \t "));
        Assert.Null(session.GetSentenceEdit(entries[1]));

        Assert.True(session.SetTranslationDraft(entries[1], "未确认草稿"));
        Assert.True(session.HasTranslationDrafts);
        Assert.Equal(1, session.ClearTranslationDrafts());
        Assert.Null(session.GetSentenceEdit(entries[1]));
        Assert.False(session.HasTranslationDrafts);
    }

    [Fact]
    public async Task TranslationDraftDoesNotPolluteConfirmedTranslationsOrExport()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First source.", "Second source.");
        session.ConfirmSentenceOriginal(entries[0], entries[0].Text);
        session.ConfirmSentenceOriginal(entries[1], entries[1].Text);
        Assert.True(session.SetTranslationDraft(entries[0], "草稿一"));
        Assert.True(session.SetTranslationDraft(entries[1], "草稿二"));

        Assert.False(session.HasConfirmedTranslations);
        Assert.Empty(session.BuildConfirmedTranslationExport());
        Assert.True(session.HasTranslationDrafts);

        session.ConfirmSentenceTranslation(entries[0], "第一句译文");

        Assert.True(session.HasConfirmedTranslations);
        Assert.Equal("第一句译文", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
        Assert.Null(session.GetSentenceEdit(entries[0])?.TranslationDraft);
        Assert.Equal("草稿二", session.GetSentenceEdit(entries[1])?.TranslationDraft);
        Assert.True(session.HasTranslationDrafts);
    }

    [Fact]
    public async Task TranslationDraftsUndoFromPreviousDraftToRemovedDraft()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First source.");
        SentenceOutlineEntry entry = entries[0];
        session.ConfirmSentenceOriginal(entry, "Corrected source.");

        Assert.False(session.SetTranslationDraft(entry, "   "));
        Assert.True(session.SetTranslationDraft(entry, "第一稿"));
        Assert.True(session.SetTranslationDraft(entry, "第二稿"));
        Assert.Equal("第二稿", session.GetSentenceEdit(entry)?.TranslationDraft);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Equal("第一稿", session.GetSentenceEdit(entry)?.TranslationDraft);
        Assert.Equal("Corrected source.", session.GetSentenceEdit(entry)?.OriginalText);
        Assert.True(session.GetSentenceEdit(entry)?.OriginalConfirmed);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Null(session.GetSentenceEdit(entry)?.TranslationDraft);
        Assert.Equal("Corrected source.", session.GetSentenceEdit(entry)?.OriginalText);
        Assert.True(session.GetSentenceEdit(entry)?.OriginalConfirmed);
        Assert.False(session.HasTranslationDrafts);

        Assert.True(session.SetTranslationDraft(entry, "带操作", Guid.NewGuid()));
        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Null(session.GetSentenceEdit(entry)?.TranslationDraft);
        Assert.Equal("Corrected source.", session.GetSentenceEdit(entry)?.OriginalText);
    }

    [Fact]
    public async Task ClearTranslationDraftsFiltersPagesAndUndoesInOneStep()
    {
        using var session = await OpenSessionAsync(pageCount: 2);
        var page0 = SeedPage(session, 0, "Page zero first.", "Page zero second.");
        var page1 = SeedPage(session, 1, "Page one first.", "Page one second.");
        foreach (SentenceOutlineEntry entry in page0.Concat(page1))
            session.ConfirmSentenceOriginal(entry, entry.Text);
        Assert.True(session.SetTranslationDraft(page0[0], "p0a"));
        Assert.True(session.SetTranslationDraft(page0[1], "p0b"));
        Assert.True(session.SetTranslationDraft(page1[0], "p1a"));
        Assert.True(session.SetTranslationDraft(page1[1], "p1b"));

        Assert.Equal(2, session.ClearTranslationDrafts(new HashSet<int> { 0 }));
        Assert.Null(session.GetSentenceEdit(page0[0])?.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(page0[1])?.TranslationDraft);
        Assert.Equal("p1a", session.GetSentenceEdit(page1[0])?.TranslationDraft);
        Assert.Equal("p1b", session.GetSentenceEdit(page1[1])?.TranslationDraft);
        Assert.True(session.HasTranslationDrafts);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Equal("p0a", session.GetSentenceEdit(page0[0])?.TranslationDraft);
        Assert.Equal("p0b", session.GetSentenceEdit(page0[1])?.TranslationDraft);
        Assert.Equal("p1a", session.GetSentenceEdit(page1[0])?.TranslationDraft);
        Assert.Equal("p1b", session.GetSentenceEdit(page1[1])?.TranslationDraft);

        Assert.Equal(4, session.ClearTranslationDrafts());
        Assert.False(session.HasTranslationDrafts);
        Assert.Null(session.GetSentenceEdit(page0[0])?.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(page0[1])?.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(page1[0])?.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(page1[1])?.TranslationDraft);

        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Equal("p0a", session.GetSentenceEdit(page0[0])?.TranslationDraft);
        Assert.Equal("p0b", session.GetSentenceEdit(page0[1])?.TranslationDraft);
        Assert.Equal("p1a", session.GetSentenceEdit(page1[0])?.TranslationDraft);
        Assert.Equal("p1b", session.GetSentenceEdit(page1[1])?.TranslationDraft);
        Assert.True(session.HasTranslationDrafts);

        Assert.Equal(0, session.ClearTranslationDrafts(new HashSet<int> { 7 }));
        Assert.True(session.HasTranslationDrafts);
    }

    [Fact]
    public async Task DraftUpdatesJoinAnExistingSentenceUndoGroup()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "First source.", "Second source.");
        session.GroupSentenceConfirmations(() =>
        {
            Assert.True(session.SetTranslationDraft(entries[0], "draft zero"));
            Assert.True(session.SetTranslationDraft(entries[1], "draft one"));
        });

        Assert.Equal("draft zero", session.GetSentenceEdit(entries[0])?.TranslationDraft);
        Assert.Equal("draft one", session.GetSentenceEdit(entries[1])?.TranslationDraft);
        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.False(session.HasTranslationDrafts);
        Assert.Null(session.GetSentenceEdit(entries[0]));
        Assert.Null(session.GetSentenceEdit(entries[1]));
    }

    private static BatchTranslationRequest DefaultRequest() =>
        new("简体中文", "保持简洁。", AssistantThinkingEffort.Off);

    private static async Task<DocumentSession> OpenSessionAsync(int pageCount = 1)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf(pageCount: pageCount));
        return await DocumentSession.ImportAsync(input, "batch.pdf");
    }

    private static IReadOnlyList<SentenceOutlineEntry> SeedPage(DocumentSession session, int page, params string[] texts)
    {
        Assert.True(session.TryApplyOcr(page,
            [.. texts.Select((text, index) => Line(text, .2 + index * .1))], false, default));
        return session.CreateSentenceOutline().GetPage(page);
    }

    [Fact]
    public void DefaultSingleSentenceInstructionsAreExcludedFromBatchPrompt()
    {
        var defaultReq = DefaultRequest() with { Instructions = AssistantDefaults.TranslationInstructions };
        string prompt = BatchTranslationQueue.BuildSystemPrompt(defaultReq, hasGlossary: false);
        Assert.DoesNotContain("分别用中文解释", prompt);
        Assert.Contains("严禁包含任何解释", prompt);

        var customReq = DefaultRequest() with { Instructions = "保持轻小说幽默口吻" };
        string customPrompt = BatchTranslationQueue.BuildSystemPrompt(customReq, hasGlossary: true);
        Assert.Contains("保持轻小说幽默口吻", customPrompt);
        Assert.Contains("<glossary>", customPrompt);
    }

    [Fact]
    public void ParseTranslationStripsCodeFenceExtractsOptionsAndRejectsPollutedText()
    {
        Assert.Equal("夜幕降临了。", BatchTranslationQueue.ParseTranslation("```json\n{\"translation\":\"夜幕降临了。\"}\n```"));
        Assert.Equal("纯译文方案", BatchTranslationQueue.ParseTranslation("{\"answer\":\"说明\",\"options\":[{\"text\":\"纯译文方案\",\"explanation\":\"语气自然\"}]}"));
        Assert.Throws<ProviderFailure>(() => BatchTranslationQueue.ParseTranslation("方案1：你好\n解释：口语化表达"));
    }

    [Fact]
    public async Task RunAsyncRetriesTransientFailureAndFeedsRollingPreviousTranslations()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0, "Line one.", "Line two.");
        foreach (var entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        var request = DefaultRequest();
        var items = BatchTranslationQueue.CollectCandidates(session, request);

        var handler = new Handler((_, call) => call switch
        {
            1 => OpenAiMessage("方案1：第一句\n解释：不应该直接写入草稿"),
            2 => OpenAiMessage("{\"translation\":\"第一句译文。\"}"),
            _ => OpenAiMessage("{\"translation\":\"第二句译文。\"}")
        });
        using var http = new HttpClient(handler);
        var queue = new BatchTranslationQueue(http);
        var drafts = new Dictionary<string, string>();
        var summary = await queue.RunAsync([Provider("primary", "api.example.com")], items, request,
            (item, draft) => drafts[item.Entry.Id] = draft);

        Assert.Equal(2, summary.Succeeded);
        Assert.Equal(0, summary.Failed);
        Assert.Equal("第一句译文。", drafts[entries[0].Id]);
        Assert.Equal("第二句译文。", drafts[entries[1].Id]);
        Assert.Equal(3, handler.Calls);
        // Third call (for Line two) must carry the rolling draft of Line one in <preceding_context>.
        using var payload = JsonDocument.Parse(handler.Bodies[2]);
        string userPrompt = payload.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
        Assert.Contains("<preceding_context>", userPrompt);
        Assert.Contains("第一句译文。", userPrompt);
    }

    [Fact]
    public async Task CollectCandidatesRanksSentenceAndContextGlossaryAndCapsUnmatchedTerms()
    {
        using var session = await OpenSessionAsync();
        var entries = SeedPage(session, 0,
            "Zelda entered the room.",
            "She picked up the ZetaBlade.",
            "ZetaFort stood far away.");
        foreach (var entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        session.ConfirmSentenceTranslation(entries[0], "塞尔达走进了房间。");
        session.ConfirmSentenceTranslation(entries[2], "泽塔堡矗立在远处。");

        DateTimeOffset now = DateTimeOffset.UtcNow;
        // 70 unmatched locked terms starting with "Alpha..." (alphabetically ahead of Zeta/Zelda)
        for (int i = 0; i < 70; i++)
        {
            string name = $"AlphaTerm{i:D2}";
            session.UpsertTerm(new TermConcept($"t-{i}", TermKind.Other, TermStatus.Locked,
                new TermForm("en", name, name), [new TermLabel("zh", $"术语{i}")], [],
                [], [], new GlossaryRule(), "", now, now));
        }
        // High-frequency unmatched locked term starting with "Zzz" should still beat low-frequency "Alpha" terms.
        TermOccurrence[] frequent = Enumerable.Range(0, 12).Select(n => new TermOccurrence(0, $"s{n}", "ZzzHero")).ToArray();
        session.UpsertTerm(new TermConcept("t-freq", TermKind.Person, TermStatus.Locked,
            new TermForm("en", "ZzzHero", "ZzzHero"), [new TermLabel("zh", "核心主角")], frequent,
            [], [], new GlossaryRule(), "", now, now));
        // Term appearing only in preceding context (not locked, starts with Z)
        session.UpsertTerm(new TermConcept("t-prev", TermKind.Person, TermStatus.Accepted,
            new TermForm("en", "Zelda", "Zelda"), [new TermLabel("zh", "塞尔达")], [],
            [], [], new GlossaryRule(), "", now, now));
        // Term appearing only in following context (not locked, starts with Z)
        session.UpsertTerm(new TermConcept("t-next", TermKind.Place, TermStatus.Accepted,
            new TermForm("en", "ZetaFort", "ZetaFort"), [new TermLabel("zh", "泽塔堡")], [],
            [], [], new GlossaryRule(), "", now, now));
        // Term appearing in current sentence (not locked, starts with Z)
        session.UpsertTerm(new TermConcept("t-curr", TermKind.Item, TermStatus.Accepted,
            new TermForm("en", "ZetaBlade", "ZetaBlade"), [new TermLabel("zh", "泽塔之刃")], [],
            [], [], new GlossaryRule(), "", now, now));

        BatchTranslationItem item = Assert.Single(BatchTranslationQueue.CollectCandidates(session, DefaultRequest()));
        // 1 current + 2 surrounding context + 15 capped unmatched = 18 total (instead of flooding 60+)
        Assert.Equal(18, item.Glossary.Count);
        Assert.Equal("ZetaBlade", item.Glossary[0].Source);
        Assert.Contains(item.Glossary.Skip(1).Take(2), t => t.Source == "Zelda");
        Assert.Contains(item.Glossary.Skip(1).Take(2), t => t.Source == "ZetaFort");
        // High-frequency locked term ranks first among unmatched terms.
        Assert.Equal("ZzzHero", item.Glossary[3].Source);
    }

    private static OcrLine Line(string text, double y) =>
        new(text, PageQuad.FromRect(new(.1, y, .65, .024)), .95, []);

    private static AiProvider Provider(string name, string host) =>
        AiProvider.Preset(ProviderKind.OpenAI) with
        {
            Name = name, BaseUrl = $"https://{host}/v1", ApiKey = "test-key", Model = "test-model"
        };

    private static HttpResponseMessage OpenAiMessage(string content) =>
        new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { choices = new[] { new { message = new { content } } } })
        };

    private sealed class Handler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        public List<string> Bodies { get; } = [];
        public List<Uri> Uris { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            int call = ++Calls;
            Bodies.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            Uris.Add(request.RequestUri!);
            return respond(request, call);
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }
}
