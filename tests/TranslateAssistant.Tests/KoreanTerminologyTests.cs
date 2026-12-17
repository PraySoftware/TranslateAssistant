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

    [Fact]
    public async Task CanonicalHonorificAndNominalSuffixPreserveEvidence()
    {
        var text = "주인님은 에린이?";
        var kiwi = new RecordedKiwi(Part(0, "주인", "NNG"), Part(2, "님", "XSN"), Part(3, "은", "JX"),
            Part(5, "에린", "NNP"), Part(7, "이", "XSN"));
        var terms = await TerminologyScanner.ScanSentencesAsync([Sentence(text)], new HashSet<int>{1},
            AnalysisLanguage.Korean, [], kiwi);
        var title = terms.Single(t => t.PrimaryForm.Surface == "주인님");
        Assert.Equal("주인님은", title.Occurrences.Single().Surface);
        Assert.Equal("固定称谓", title.Evidence.Single().Assessment?.SemanticRole);
        Assert.Equal("에린이", terms.Single(t => t.CanonicalName == "에린").Occurrences.Single().Surface);
    }

    [Fact]
    public async Task FullPassFindsBrokenSpacingButNotEmbeddedWordsOrUnselectedCandidates()
    {
        var kiwi = new RecordedKiwi(Part(0, "달빛성", "NNP"), Part(3, "은", "JX"));
        var terms = await TerminologyScanner.ScanSentencesAsync(
            [Sentence("달빛성은"), Sentence("달 빛성에 달빛성에서 달빛성당은 새달빛성 세라", 1) with { Page = 4 }],
            new HashSet<int>{1}, AnalysisLanguage.Korean, [], kiwi, fullCorpus: true);
        var term = Assert.Single(terms);
        Assert.Equal("달빛성", term.CanonicalName);
        Assert.Equal(3, term.Frequency);
        Assert.Equal(["달빛성은", "달 빛성에", "달빛성에서"], term.Occurrences.Select(o => o.Surface));
        Assert.Equal([0, 0, 6], term.Occurrences.Select(o => o.Start));
        Assert.True(term.Evidence.Single().Assessment?.Matching < .95);
    }

    [Fact]
    public void LongerAttestedNameRepairsSplitWithoutMergingIndependentNames()
    {
        var strategy = new KoreanTerms();
        var hits = new[] {
            KoreanTerms.Analyze(Sentence("푸르스타"), [Part(0,"푸르스타","NNP")]),
            KoreanTerms.Analyze(Sentence("푸르스타는",1), [Part(0,"푸르스","NNP"),Part(3,"타","VV"),Part(4,"는","ETM")]),
            KoreanTerms.Analyze(Sentence("푸르스",2), [Part(0,"푸르스","NNP")]),
            KoreanTerms.Analyze(Sentence("푸르스티",3), [Part(0,"푸르스티","NNP")])
        }.SelectMany(x => x).ToList();
        var result = strategy.Reconcile(hits).Where(h => h.Upos == "PROPN").ToArray();
        Assert.Equal(["푸르스타","푸르스타","푸르스","푸르스티"], result.Select(h => h.Lemma));
        Assert.Equal("푸르스타는", result[1].Surface);
    }

    [Fact]
    public async Task ExplicitAliasIsLinkedAndConflictingAliasIsNot()
    {
        var text = "루나의 별명은 ‘하늘’";
        var kiwi = new RecordedKiwi(Part(0,"루나","NNP"),Part(2,"의","JKG"),Part(9,"하늘","NNG"));
        var terms = await TerminologyScanner.ScanSentencesAsync([Sentence(text)], new HashSet<int>{1},
            AnalysisLanguage.Korean, [], kiwi);
        var term = Assert.Single(terms);
        Assert.Equal("루나", term.CanonicalName);
        Assert.Contains("하늘", term.PrimaryForm.SafeAliases);
        Assert.Equal(2, term.Frequency);
        var strategy = new KoreanTerms();
        var conflicting = new[] {Sentence(text), Sentence("리나의 별명은 ‘하늘’",1)};
        var hits = conflicting.SelectMany(s => KoreanTerms.Analyze(s,[Part(9,"하늘","NNG")])).ToList();
        Assert.All(strategy.CompleteMatches(hits, conflicting, [], default), h => Assert.Equal("하늘", h.Lemma));
    }

    [Fact]
    public void SpellingSimilarityAloneCannotMergeNarrativeNames()
    {
        var strategy = new KoreanTerms();
        AgentSentence[] lines = [Sentence("내 이름은 ‘레나’야."), Sentence("“리나?”", 1),
            Sentence("그래, 리나라고 하자.", 2)];
        List<TermHit> Analyze(AgentSentence[] source) => source.Select((s,i) =>
        {
            string lemma = i == 0 ? "레나" : "리나";
            return new TermHit(s, s.Original.IndexOf(lemma, StringComparison.Ordinal), lemma, lemma, "NNP",
                "PROPN", TermKind.Person, .8, "Kiwi");
        }).ToList();
        var separate = strategy.CompleteMatches(Analyze(lines[..2]), lines[..2], [], default);
        Assert.Equal(2, separate.Select(h => h.Lemma).Distinct().Count());
        var linked = strategy.CompleteMatches(Analyze(lines), lines, [], default);
        Assert.All(linked, h => Assert.Equal("리나", h.Lemma));
        Assert.Equal("레나", linked[0].Alias);
        Assert.Equal("레나", linked[0].Surface);
    }

    [Fact]
    public async Task TemporaryNamingRetainsDictionaryNounWithoutPromotingOrdinaryUsage()
    {
        var text = "일단 이름은 ‘바람’";
        var terms = await TerminologyScanner.ScanSentencesAsync([Sentence(text)], new HashSet<int> { 1 },
            AnalysisLanguage.Korean, [], new RecordedKiwi(Part(text.IndexOf("바람", StringComparison.Ordinal), "바람", "NNG")));
        var term = Assert.Single(terms);
        Assert.Equal("NOUN", term.PrimaryForm.Upos);
        Assert.Equal("临时命名", term.Evidence.Single().Assessment?.SemanticRole);
    }

    [Fact]
    public async Task OrdinaryWordsAreDownweightedWithoutContextButRecalledWhenQuotedOrNamed()
    {
        var plain = Assert.Single(KoreanTerms.Analyze(Sentence("동쪽으로 걸었다."),
            [Part(0, "동쪽", "NNG"), Part(2, "으로", "JKB")]));
        Assert.Contains("常见普通词或拟声词降权", plain.Reason);
        Assert.True(plain.Weight < .12, $"weight {plain.Weight}");
        var petal = Assert.Single(KoreanTerms.Analyze(Sentence("꽃잎이 떨어졌다."),
            [Part(0, "꽃잎", "NNG"), Part(2, "이", "JKS")]));
        Assert.Contains("常见普通词或拟声词降权", petal.Reason);
        Assert.Empty(await TerminologyScanner.ScanSentencesAsync([Sentence("동쪽으로 걸었다.")],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [],
            new RecordedKiwi(Part(0, "동쪽", "NNG"), Part(2, "으로", "JKB"))));

        string quotedText = "‘꽃잎’이 떨어졌다.";
        int quotedStart = quotedText.IndexOf("꽃잎", StringComparison.Ordinal);
        var quoted = Assert.Single(KoreanTerms.Analyze(Sentence(quotedText),
            [Part(quotedStart, "꽃잎", "NNG")]));
        Assert.True(quoted.Quoted);
        Assert.DoesNotContain("常见普通词或拟声词降权", quoted.Reason);
        Assert.True(quoted.Weight >= .68);
        Assert.Single(await TerminologyScanner.ScanSentencesAsync([Sentence(quotedText)],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [],
            new RecordedKiwi(Part(quotedStart, "꽃잎", "NNG"))));

        string namedText = "꽃잎이라는 이름이 붙었다.";
        var named = Assert.Single(KoreanTerms.Analyze(Sentence(namedText), [Part(0, "꽃잎", "NNG")]));
        Assert.True(named.Named);
        Assert.DoesNotContain("常见普通词或拟声词降权", named.Reason);
        Assert.True(named.Weight >= .94);
        Assert.Single(await TerminologyScanner.ScanSentencesAsync([Sentence(namedText)],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [],
            new RecordedKiwi(Part(0, "꽃잎", "NNG"))));
    }

    [Fact]
    public async Task DoubleParticleResidueIsDownweightedAndFiltered()
    {
        var strategy = new KoreanTerms();
        var first = Sentence("에린은 왔다.", 0);
        var second = Sentence("에린에게으", 1);
        var hits = new List<TermHit>
        {
            new(first, 0, "에린은", "에린", "NNP+JX", "PROPN", TermKind.Person, .8, "Kiwi", Named: true),
            new(second, 0, "에린에게으", "에린에게으", "UNK", "X", TermKind.WorldConcept, .55, "Kiwi", Oov: true)
        };
        var result = strategy.Reconcile(hits).ToArray();
        var residue = Assert.Single(result, h => h.Lemma == "에린에게으");
        Assert.Equal(.15, residue.Weight, 3);
        Assert.Equal(.35, residue.Reliability, 3);
        Assert.Contains("疑似助词与识别残片", residue.Reason);
        var segmented = await TerminologyScanner.ScanSentencesAsync(
            [Sentence("에린은 왔다."), Sentence("에린에게으", 1)],
            new HashSet<int> { 1 }, AnalysisLanguage.Korean, [],
            new TextRecordedKiwi(text => text.StartsWith("에린은", StringComparison.Ordinal)
                ? [Part(0, "에린", "NNP"), Part(2, "은", "JX")]
                : [Part(0, "에린에게으", "UNK") with { IsOov = true }]));
        Assert.Equal("에린", Assert.Single(segmented).CanonicalName);
    }

    private sealed class TextRecordedKiwi(Func<string, AnalysisMorpheme[]> parts) : ICjkNlpSegmenter
    {
        public string Version => "recorded";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token) =>
            Task.FromResult<CjkNlpResult?>(new([], parts(text), Version));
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
    public async Task FullBookConcordancePreservesNamesAndVerifiesEveryOffset()
    {
        using var session = await DocumentSession.OpenProjectAsync(Environment.GetEnvironmentVariable("TA_TRICKCAL_PROJECT")!);
        using var kiwi = new CjkNlpSegmenter(Environment.GetEnvironmentVariable("TA_KIWI_PYTHON") ?? "python3",
            Path.Combine(AppContext.BaseDirectory, "ocr/cjk_nlp_worker.py"));
        var sentences = session.CreateAgentSnapshot().Sentences;
        var pages = Enumerable.Range(21, 40).ToHashSet();
        var source = sentences.ToDictionary(s => (s.Page, s.Id));
        if (Environment.GetEnvironmentVariable("TA_TERM_BASELINE") is { } file)
            session.ImportTerminologyJson(await File.ReadAllBytesAsync(file));
        var before = session.GetTerms();
        var updates = await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, before,
            kiwi, fullCorpus: true);
        session.ApplyTermScan(before, updates, reconcileDuplicates: true);
        var terms = session.GetTerms();
        foreach (var t in terms.Where(t => t.PrimaryForm.Language == "ko"))
        {
            if (t.CanonicalName.StartsWith("에린") || t.CanonicalName is "애린" or "부르스타" or "주인님")
                output.WriteLine($"{t.CanonicalName} {t.Frequency} {t.Confidence:P0} {string.Join(",", t.PrimaryForm.SafeAliases)} {t.Evidence.FirstOrDefault()?.Summary}");
            foreach (var o in t.Occurrences.Where(o => o.Start.HasValue))
                Assert.Equal(o.Surface, source[(o.Page + 1, o.SentenceId)].Original.Substring(o.Start!.Value, o.Surface!.Length));
        }
        foreach (var name in new[] { "부르스타", "정수기", "선풍기", "트랙터", "주인님", "에린", "엘드르" })
            Assert.Single(terms, t => t.CanonicalName == name);
        Assert.DoesNotContain(terms, t => t.CanonicalName is "부르스" or "에린이");
        var erin = terms.Single(t => t.CanonicalName == "에린");
        Assert.Contains("애린", erin.PrimaryForm.SafeAliases);
        Assert.DoesNotContain(terms, t => t.CanonicalName == "애린");
        var named = terms.Single(t => t.CanonicalName == "부르스타");
        Assert.Contains(named.Occurrences, o => o.Surface == "부르스타는");
        Assert.Contains(named.Occurrences, o => !pages.Contains(o.Page + 1));
        Assert.Equal("2.0", JsonSerializer.Deserialize<TerminologyExportBundle>(session.ExportTerminologyJson(),
            JsonSerializerOptions.Web)!.SchemaVersion);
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
