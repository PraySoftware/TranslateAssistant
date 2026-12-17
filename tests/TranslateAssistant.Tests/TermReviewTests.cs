using System.Net;
using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Terminology;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class TermReviewTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static readonly AgentSentence Line = new("s1", 1, "", "돌문은 열렸다.", null, [], true, false);
    private static readonly TermHit Hit = new(Line, 0, "돌문은", "돌문", "NNG+JX", "NOUN", TermKind.WorldConcept, .12, "Kiwi");

    private sealed class Handler(string answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = answer } } } }))
            });
    }

    private static TermReviewService Review(string answer) => new([AiProvider.DeepSeek("fake")])
        { Client = new HttpClient(new Handler(answer)) };

    [Fact]
    public async Task RescuesWeakTermAndKeepsNativeAnalysis()
    {
        var service = Review("""{"keep":[{"id":0,"kind":"Place","reason":"地名"}],"drop":[]}""");
        var hit = Assert.Single(await service.ReviewAsync([Hit], "ko", null, default));
        Assert.Equal(TermKind.Place, hit.Kind);
        Assert.Equal(Hit.Native, hit.Native);
        Assert.Equal(Hit.Surface, hit.Surface);
        Assert.True(hit.Weight > .5);
        Assert.Contains("地名", hit.Reason);
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("""{"keep":[],"drop":[100]}""")]
    [InlineData("""{"keep":[{"id":0,"kind":"Person","reason":"ok"}],"drop":[0]}""")]
    public async Task InvalidJudgmentFallsBackToLocal(string answer)
    {
        var service = Review(answer);
        Assert.Equal(Hit, Assert.Single(await service.ReviewAsync([Hit], "ko", null, default)));
        Assert.NotNull(service.Failure);
    }

    [Fact]
    public async Task DropDoesNotInventRejectionOrOverrideCancellation()
    {
        var service = Review("""{"keep":[],"drop":[0]}""");
        Assert.Equal(0, Assert.Single(await service.ReviewAsync([Hit], "ko", null, default)).Weight);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ReviewAsync([Hit], "ko", null, new CancellationToken(true)));
    }

    private sealed class RecordingHandler(params string[] replies) : HttpMessageHandler
    {
        public List<JsonElement> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Requests.Add(body.RootElement.Clone());
            var content = replies[(Requests.Count - 1) % replies.Length];
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }))
            };
        }

        public JsonElement Candidates(int index) =>
            JsonSerializer.Deserialize<JsonElement>(Requests[index].GetProperty("messages")[1].GetProperty("content").GetString()!)
                .GetProperty("candidates");
    }

    private sealed class ScanEvents : List<TermScanProgress>, IProgress<TermScanProgress>
    {
        public void Report(TermScanProgress value) => Add(value);
    }

    [Fact]
    public async Task ReviewReportsEachBatchBeforeWaitingAndAfterCompletion()
    {
        var events = new ScanEvents();
        var handler = new RecordingHandler(JsonSerializer.Serialize(new { keep = Array.Empty<int>(), drop = Enumerable.Range(0, 64) }),
            """{"keep":[],"drop":[0]}""");
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        var hits = Enumerable.Range(0, 65).Select(i => Hit with { Lemma = $"돌문{i}" }).ToList();
        await service.ReviewAsync(hits, "ko", null, default, events);
        Assert.Null(service.Failure);
        Assert.Equal([0, 64, 64, 65], events.Select(e => e.Completed));
        Assert.Equal([1, 1, 2, 2], events.Select(e => e.Batch));
        Assert.Equal([64, 64, 1, 1], events.Select(e => e.BatchSize));
        Assert.All(events, e => Assert.True(e.Total == 65 && e.Batches == 2 && e.Stage == TermScanStage.Review));
    }

    [Fact]
    public async Task RechecksOnlyDisputesAndSamplesDistinctPages()
    {
        var handler = new RecordingHandler(
            """{"keep":[],"drop":[0,1]}""",
            """{"keep":[{"id":0,"kind":"Place","reason":"地名"}],"drop":[]}""");
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        var hits = Enumerable.Range(0, 6).Select(i => Hit with
            { Weight = .9, Sentence = Line with { Id = i.ToString(), Page = i < 4 ? 1 : i } }).ToList();
        hits.Add(Hit with { Lemma = "다른" });
        var events = new ScanEvents();
        var result = await service.ReviewAsync(hits, "ko", null, default, events);
        Assert.Equal([0, 1], events.Where(e => e.Stage == TermScanStage.Recheck).Select(e => e.Completed));
        Assert.Equal(1, service.Rechecked);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, r => Assert.Equal("high", r.GetProperty("reasoning_effort").GetString()));
        Assert.Equal([1, 4, 5], handler.Candidates(0)[0].GetProperty("contexts").EnumerateArray()
            .Select(x => x.GetProperty("page").GetInt32()));
        Assert.Equal(6, Assert.Single(handler.Candidates(1).EnumerateArray()).GetProperty("contexts").GetArrayLength());
        Assert.Equal(TermKind.Place, result[0].Kind);
        Assert.Equal(0, result[^1].Weight);
    }

    [Fact]
    public async Task CacheSurvivesRestartButSeparatesEffortAndSource()
    {
        using var files = new TestFiles();
        var handler = new RecordingHandler("""{"keep":[],"drop":[0]}""");
        using var client = new HttpClient(handler);
        async Task<int> Scan(AssistantThinkingEffort effort, TermHit hit)
        {
            var service = new TermReviewService([AiProvider.DeepSeek("fake")], effort,
                new TermReviewCache(files.PathFor("reviews"))) { Client = client };
            await service.ReviewAsync([hit], "ko", null, default);
            return service.CacheHits;
        }
        Assert.Equal(0, await Scan(AssistantThinkingEffort.Max, Hit));
        Assert.Equal(1, await Scan(AssistantThinkingEffort.Max, Hit));
        Assert.Equal(0, await Scan(AssistantThinkingEffort.Off, Hit));
        Assert.Equal(0, await Scan(AssistantThinkingEffort.Max, Hit with { Sentence = Line with { Original = "돌문은 닫혔다." } }));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("max", handler.Requests[0].GetProperty("reasoning_effort").GetString());
        Assert.Equal("disabled", handler.Requests[1].GetProperty("thinking").GetProperty("type").GetString());
    }

    [Fact]
    public async Task PartialFailureKeepsFirstDecisionAndRetriesOnlyFailedPass()
    {
        using var files = new TestFiles();
        var handler = new RecordingHandler("""{"keep":[],"drop":[0]}""", "bad",
            """{"keep":[{"id":0,"kind":"Place","reason":"地名"}],"drop":[]}""");
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")], cache: new TermReviewCache(files.PathFor("reviews")))
            { Client = client };
        var strong = Hit with { Named = true };
        Assert.Equal(0, Assert.Single(await service.ReviewAsync([strong], "ko", null, default)).Weight);
        Assert.True(service.RecheckFailed);
        Assert.Equal(TermKind.Place, Assert.Single(await service.ReviewAsync([strong], "ko", null, default)).Kind);
        Assert.False(service.RecheckFailed);
        Assert.Equal(1, service.CacheHits);
        await service.ReviewAsync([strong], "ko", null, default);
        Assert.Equal(2, service.CacheHits);
        Assert.Equal(3, handler.Requests.Count);
    }

    private sealed class QueueHandler(IEnumerable<string> replies) : HttpMessageHandler
    {
        private readonly Queue<string> queue = new(replies);
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestCount++;
            string content = queue.Count > 0 ? queue.Dequeue() : "bad";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } }))
            });
        }
    }

    private sealed class NoEnglishSegmenter : ICjkNlpSegmenter
    {
        public string Version => "fixture";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token) =>
            throw new InvalidOperationException("English scan must not segment locally.");
    }

    [Fact]
    public async Task DirtyEntriesAreSkippedWithoutDiscardingValidDecisionsAndFencesAreStripped()
    {
        string longReason = new('长', 340);
        string answer = $$"""
            ```json
            {"keep":[{"id":0,"kind":"NotAKind","reason":"有效回退"},{"id":99,"kind":"Place","reason":"越界"},{"id":1,"kind":"Place","reason":"地名","suggestion":" 佐林 "},{"id":3,"kind":"Person","reason":"{{longReason}}"}],"drop":[2]}
            ```
            """;
        string recheck = """{"keep":[{"id":0,"kind":"Other","reason":"复核"},{"id":1,"kind":"Place","reason":"复核"}],"drop":[]}""";
        var handler = new QueueHandler([answer, recheck]);
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        var hits = Enumerable.Range(0, 4).Select(i => Hit with { Lemma = $"돌문{i}" }).ToList();
        var result = await service.ReviewAsync(hits, "ko", null, default);
        Assert.Null(service.Failure);
        Assert.Equal(TermKind.Other, result[0].Kind);
        Assert.True(result[0].Weight > .5);
        Assert.Equal(TermKind.Place, result[1].Kind);
        Assert.Equal("佐林", result[1].SuggestedTranslation);
        Assert.Equal(0, result[2].Weight);
        Assert.Equal(TermKind.Person, result[3].Kind);
        Assert.EndsWith(new string('长', 300), result[3].Reason);
        Assert.Null(result[3].SuggestedTranslation);
    }

    [Fact]
    public async Task FailedLargeBatchIsSplitIntoSmallBatchesAndRetried()
    {
        string drop16 = JsonSerializer.Serialize(new { keep = Array.Empty<int>(), drop = Enumerable.Range(0, 16) });
        var handler = new QueueHandler(["bad", drop16, drop16, drop16, drop16]);
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        var hits = Enumerable.Range(0, 64).Select(i => Hit with { Lemma = $"词{i:00}" }).ToList();
        var result = await service.ReviewAsync(hits, "ko", null, default);
        Assert.Null(service.Failure);
        Assert.Equal(5, handler.RequestCount);
        Assert.All(result, h => Assert.Equal(0, h.Weight));
    }

    [Fact]
    public async Task SplitRetryKeepsSuccessfulChunksWhenASmallBatchStillFails()
    {
        string drop16 = JsonSerializer.Serialize(new { keep = Array.Empty<int>(), drop = Enumerable.Range(0, 16) });
        string drop8 = JsonSerializer.Serialize(new { keep = Array.Empty<int>(), drop = Enumerable.Range(0, 8) });
        var handler = new QueueHandler(["bad", drop16, "bad", drop8]);
        using var client = new HttpClient(handler);
        var service = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        var hits = Enumerable.Range(0, 40).Select(i => Hit with { Lemma = $"词{i:00}" }).ToList();
        var result = await service.ReviewAsync(hits, "ko", null, default);
        Assert.NotNull(service.Failure);
        Assert.Contains("部分批次", service.Failure);
        Assert.Equal(4, handler.RequestCount);
        Assert.All(result.Take(16), h => Assert.Equal(0, h.Weight));
        Assert.All(result.Skip(16).Take(16), h => Assert.Equal(.12, h.Weight, 3));
        Assert.All(result.Skip(32), h => Assert.Equal(0, h.Weight));
    }

    [Fact]
    public async Task TargetLanguagePromptIsOptionalAndUnchangedWhenAbsent()
    {
        var handler = new RecordingHandler("""{"keep":[],"drop":[0]}""");
        using var client = new HttpClient(handler);
        var without = new TermReviewService([AiProvider.DeepSeek("fake")]) { Client = client };
        await without.ReviewAsync([Hit], "ko", null, default);
        var with = new TermReviewService([AiProvider.DeepSeek("fake")], targetLanguageCode: "zh") { Client = client };
        await with.ReviewAsync([Hit], "ko", null, default);
        string firstSystem = handler.Requests[0].GetProperty("messages")[0].GetProperty("content").GetString()!;
        string secondSystem = handler.Requests[1].GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.DoesNotContain("suggestion", firstSystem);
        Assert.Contains("suggestion", secondSystem);
        Assert.Contains("zh", secondSystem);
        Assert.Equal("zh", with.TargetLanguageCode);
    }

    [Fact]
    public async Task SuggestionDraftIsStoredAsUnlockedCandidateLabelWithoutOverwritingManualTranslations()
    {
        string answer = """
            {"keep":[{"id":0,"kind":"Person","reason":"人物","suggestion":"佐林"},{"id":1,"kind":"Person","reason":"人物","suggestion":"凯尔草稿"},{"id":2,"kind":"Person","reason":"人物","suggestion":"米拉"}],"drop":[]}
            """;
        var service = new TermReviewService([AiProvider.DeepSeek("fake")], AssistantThinkingEffort.Off, null, "zh")
            { Client = new HttpClient(new Handler(answer)) };
        AgentSentence[] sentences =
        [
            new("s0", 1, "Zorin arrived.", "Zorin arrived.", null, [], true, false),
            new("s1", 1, "Kael arrived.", "Kael arrived.", null, [], true, false),
            new("s2", 1, "Mira arrived.", "Mira arrived.", null, [], true, false)
        ];
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var unreviewed = new TermConcept("prior-zorin", TermKind.WorldConcept, TermStatus.Candidate,
            new TermForm("en", "Zorin", "Zorin"), [], [], [new TermEvidence("Scanner", "旧记录")], [],
            new GlossaryRule(), "", now, now);
        var manual = new TermConcept("prior-kael", TermKind.Person, TermStatus.Candidate,
            new TermForm("en", "Kael", "Kael"), [new TermLabel("zh", "人工凯尔", IsLocked: true)],
            [], [new TermEvidence("Scanner", "旧记录")], [], new GlossaryRule(), "", now, now);
        var terms = await TerminologyScanner.ScanSentencesAsync(sentences, new HashSet<int> { 1 },
            AnalysisLanguage.English, [unreviewed, manual], new NoEnglishSegmenter(), review: service);
        Assert.Null(service.Failure);
        var mira = Assert.Single(terms, t => t.CanonicalName == "Mira");
        Assert.Equal(TermStatus.Candidate, mira.Status);
        var miraLabel = Assert.Single(mira.Labels);
        Assert.Equal("zh", miraLabel.Language);
        Assert.Equal("米拉", miraLabel.PreferredLabel);
        Assert.False(miraLabel.IsLocked);
        Assert.Equal("AI 审校建议（待确认）", miraLabel.Notes);
        var zorin = Assert.Single(terms, t => t.CanonicalName == "Zorin");
        var zorinLabel = Assert.Single(zorin.Labels);
        Assert.Equal("佐林", zorinLabel.PreferredLabel);
        Assert.False(zorinLabel.IsLocked);
        var kael = Assert.Single(terms, t => t.CanonicalName == "Kael");
        Assert.Single(kael.Labels);
        Assert.Equal("人工凯尔", kael.PreferredTranslation("zh"));
        Assert.True(kael.Labels[0].IsLocked);
    }

    private sealed class LiveFactAttribute : FactAttribute
    {
        public LiveFactAttribute()
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TA_TEST_KEY")))
                Skip = "Set TA_TEST_KEY for the opt-in DeepSeek synthetic corpus test.";
        }
    }

    [LiveFact]
    public async Task SyntheticKoreanApi()
    {
        string[] lines = [
            "항해사의 이름은 '나침반'이었다. 나침반은 내게 손을 흔들었다.",
            "그들은 새 왕국을 '은빛항구'라고 불렀다. 은빛항구의 여왕이 돌아왔다.",
            "도시의 마력을 저장하는 광석은 월석이다. 월석을 모아야 한다.",
            "우리 길드에서 시간을 멈추는 주문을 '고요한 밤'이라고 부른다.",
            "해마다 별의 문을 여는 의식은 개문제다. 개문제가 시작되었다.",
            "대장님은 새로 태어난 두 정령에게 각각 '연필'과 '지우개'라는 이름을 붙였다.",
            "갑자기 나는 말했다. 그리고 나는 집으로 돌아갔다. 창문을 닫았다.",
            "서쪽으로 걸었다. 동쪽에서 바람이 불었다. 꽃잎이 떨어졌다. 손을 흔들었다."
        ];
        string[] gold = ["나침반", "은빛항구", "월석", "고요한 밤", "개문제", "연필", "지우개", "정령"];
        var sentences = lines.Select((text, i) => new AgentSentence($"s{i}", 1, text, text, null, [], true, false)).ToArray();
        using var kiwi = new CjkNlpSegmenter("python3", Path.Combine(AppContext.BaseDirectory, "ocr/cjk_nlp_worker.py"));
        var service = new TermReviewService([AiProvider.DeepSeek(Environment.GetEnvironmentVariable("TA_TEST_KEY")!)]);
        foreach (var review in new TermReviewService?[] { null, service })
        {
            var terms = await TerminologyScanner.ScanSentencesAsync(sentences, new HashSet<int> { 1 },
                AnalysisLanguage.Korean, [], kiwi, review: review);
            Assert.True(service.Failure == null, service.Failure);
            var lemmas = terms.Select(t => t.PrimaryForm.Lemma!).ToHashSet();
            output.WriteLine($"AI {review != null} TP {lemmas.Intersect(gold).Count()} FP [{string.Join(", ", lemmas.Except(gold))}] FN [{string.Join(", ", gold.Except(lemmas))}]");
            Assert.All(terms, t => Assert.Equal(TermStatus.Candidate, t.Status));
            if (review != null) Assert.Contains(terms, t => t.Evidence.Any(e => e.Summary.Contains(DeepSeekClient.Model)));
        }
    }
}
