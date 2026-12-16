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
