using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class KoreanTerminologyTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private static AgentSentence Sentence(string text, int id = 0) =>
        new($"s{id}", 1, text, text, null, [], true, false);

    private sealed class RecordedKiwi(params AnalysisMorpheme[] parts) : ICjkNlpSegmenter
    {
        public string Version => "recorded";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token)
        {
            Assert.Equal(AnalysisLanguage.Korean, language);
            return Task.FromResult<CjkNlpResult?>(parts.Length == 0 ? null : new([], parts, Version));
        }
    }

    private static AnalysisMorpheme Part(int start, string form, string tag, int? size = null) =>
        new($"m{start}", "t", form, tag, "exact", new(start, start + (size ?? form.Length)), "");

    [Fact]
    public async Task MissingKiwiFailsWithoutInventingNouns()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => TerminologyScanner.ScanSentencesAsync(
            [Sentence("나는 갑자기 말했다.")], new HashSet<int> { 1 }, AnalysisLanguage.Korean, [], new RecordedKiwi()));
    }

    [Fact]
    public async Task EverydayNounsBecomeNamesOnlyWithContext()
    {
        var kiwi = new RecordedKiwi(Part(3, "선풍기", "NNG"), Part(9, "트랙터", "NNG"));
        var terms = await TerminologyScanner.ScanSentencesAsync([Sentence("각기'선풍기'와'트랙터'라는 이름이 붙었다.")],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [], kiwi);
        Assert.Equal(2, terms.Count);
        Assert.All(terms, t =>
        {
            Assert.Equal("NNG", t.PrimaryForm.NativePos);
            Assert.Equal("NOUN", t.PrimaryForm.Upos);
            Assert.Equal(TermKind.Person, t.Kind);
            Assert.Contains("命名", t.Evidence.Single().Summary);
        });
        var ordinary = await TerminologyScanner.ScanSentencesAsync([Sentence("집에 선풍기와 트랙터가 있다.")],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [], new RecordedKiwi(Part(3,"선풍기","NNG"), Part(8,"트랙터","NNG")));
        Assert.Empty(ordinary);
    }

    [Fact]
    public async Task InflectionsAndUnknownTagsPreserveOffsetsAndLemmas()
    {
        var text = "‘루미’라는 이름. 정령들을 소환했다.";
        int noun = text.IndexOf("정령", StringComparison.Ordinal);
        int verb = text.IndexOf("소환", StringComparison.Ordinal);
        var kiwi = new RecordedKiwi(Part(1, "루미", "UNK"), Part(noun, "정령", "NNG"),
            Part(noun + 2, "들", "XSN"), Part(noun + 3, "을", "JKO"),
            Part(verb, "소환", "NNG"), Part(verb + 2, "하", "XSV"), Part(verb + 2, "었", "EP"), Part(verb + 3, "다", "EF"));
        TermConcept Known(string lemma) => new(lemma, TermKind.Ability, TermStatus.Locked, new("ko", lemma),
            [], [], [], [], new(), "", default, default);
        var terms = await TerminologyScanner.ScanSentencesAsync([Sentence(text)], new HashSet<int> { 1 },
            AnalysisLanguage.Korean, [Known("소환하다"), Known("정령")], kiwi);
        Assert.Equal("X", terms.Single(t => t.PrimaryForm.Lemma == "루미").PrimaryForm.Upos);
        Assert.Equal("소환했다", terms.Single(t => t.Id == "소환하다").Occurrences.Single().Surface);
        Assert.Equal("정령들을", terms.Single(t => t.Id == "정령").Occurrences.Single().Surface);
    }

    [Fact]
    public async Task CountsAllPositionsButBoundsSamplesAndRescansIdempotently()
    {
        var kiwi = new RecordedKiwi(Part(0, "에린", "NNP"), Part(3, "에린", "NNP"));
        var sentences = Enumerable.Range(0, 20).Select(i => Sentence("에린 에린", i)).ToArray();
        Task<IReadOnlyList<TermConcept>> Scan(TermConcept[] prior) => TerminologyScanner.ScanSentencesAsync(
            sentences, new HashSet<int> { 1 }, AnalysisLanguage.Korean, prior, kiwi);
        var term = Assert.Single(await Scan([]));
        Assert.Equal(40, term.Frequency);
        Assert.Equal(12, term.ContextSampleCount);
        Assert.Equal([0, 3], term.Occurrences.Take(2).Select(o => o.Start));
        Assert.Empty(await Scan([term]));
        Assert.Empty(await Scan([term with { Status = TermStatus.Rejected }]));
    }

    private sealed class CorpusFactAttribute : FactAttribute
    {
        public CorpusFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("TA_TRICKCAL_PROJECT") == null)
                Skip = "Requires TA_TRICKCAL_PROJECT and Python with the pinned Kiwi packages.";
        }
    }

    [CorpusFact]
    public async Task RealProjectThroughDesktopWorkerAndExport()
    {
        using var session = await DocumentSession.OpenProjectAsync(Environment.GetEnvironmentVariable("TA_TRICKCAL_PROJECT")!);
        using var kiwi = new CjkNlpSegmenter(Environment.GetEnvironmentVariable("TA_KIWI_PYTHON") ?? "python3",
            Path.Combine(AppContext.BaseDirectory, "ocr/cjk_nlp_worker.py"));
        string[] names = ["부르스타", "정수기", "선풍기", "트랙터"];
        var repeated = Enumerable.Range(0, 16).Select(i => Sentence("갑자기 나는 말했다. 그리고 나는 말했다.", i)).ToArray();
        Assert.Empty(await TerminologyScanner.ScanSentencesAsync(repeated, new HashSet<int> { 1 },
            AnalysisLanguage.Korean, [], kiwi));
        Dictionary<int, string[]> reference = new()
        {
            [38] = [.. names, "에린", "엘드르", "마법", "마법 생명체", "정령"],
            [58] = ["주인", "에린", "부르스타", "정령"],
            [76] = ["기념식수", "에린", "요정", "정령", "마법"],
            [326] = [.. names, "에린", "주인", "코코", "토토", "정령"]
        };
        int tp = 0, fp = 0, fn = 0;
        foreach (var group in new int[][] { [38], [76], [58], [326], [37, 38, 71, 72, 75, 76, 77, 79] })
        {
            var pages = group.ToHashSet();
            var sentences = session.CreateAgentSnapshot(pageNumbers: pages).Sentences;
            var found = await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [], kiwi);
            var terms = found.ToDictionary(t => t.PrimaryForm.Lemma!);
            if (pages.Contains(38))
            {
                foreach (var name in names)
                {
                    Assert.Equal(TermKind.Person, terms[name].Kind);
                    Assert.Equal("NNG", terms[name].PrimaryForm.NativePos);
                }
                Assert.Contains("엘드르", terms.Keys);
            }
            if (pages.Contains(76))
                Assert.Contains("기념식수", terms.Keys);
            if (group[0] == 326)
                Assert.All(names, name => Assert.Contains(name, terms.Keys));
            if (group[0] == 58)
                Assert.Contains("부르스타", terms.Keys);
            Assert.Contains("에린", terms.Keys);
            Assert.Empty(terms.Keys.Intersect(["갑자기", "그리고", "나는", "말했다", "말하다"]));
            foreach (var t in found)
            {
                Assert.NotNull(t.Confidence);
                Assert.False(string.IsNullOrWhiteSpace(t.PrimaryForm.NativePos));
                foreach (var o in t.Occurrences)
                {
                    var source = sentences.Single(s => s.Id == o.SentenceId && s.Page == o.Page + 1);
                    Assert.Equal(o.Surface, source.Original.Substring(o.Start!.Value, o.Surface!.Length));
                }
            }
            if (pages.Count == 1)
            {
                var gold = reference[group[0]];
                var predicted = terms.Keys.Select(s => s == "주인님" ? "주인" : s).ToHashSet();
                tp += predicted.Intersect(gold).Count();
                fp += predicted.Except(gold).Count();
                fn += gold.Except(predicted).Count();
                output.WriteLine($"PDF {group[0]} ({sentences.Count}) TP {predicted.Intersect(gold).Count()} " +
                    $"FP [{string.Join(", ", predicted.Except(gold))}] FN [{string.Join(", ", gold.Except(predicted))}]");
                continue;
            }
            output.WriteLine($"Precision {(double)tp / (tp + fp):P1}, recall {(double)tp / (tp + fn):P1}");
            Assert.True(tp >= 25 && fp <= 8, $"TP {tp}, FP {fp}, FN {fn}");
            Assert.Equal(found.Count, session.ApplyTermScan([], found));
            var json = session.ExportTerminologyJson();
            var bundle = JsonSerializer.Deserialize<TerminologyExportBundle>(json, JsonSerializerOptions.Web)!;
            Assert.All(names, name => Assert.Contains(bundle.Entries, t => t.PrimaryForm.Lemma == name));
            Assert.Equal(bundle.Entries.Length, session.ImportTerminologyJson(json));
            Assert.Empty(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean,
                session.GetTerms(), kiwi));
        }
    }
}
