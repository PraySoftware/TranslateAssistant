using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using TranslateAssistant.Core.Analysis;

namespace TranslateAssistant.Tests;

public sealed class AnalysisTests
{
    [Fact]
    public void SegmenterKeepsExactSurfacesAndUtf16Spans()
    {
        const string source = "So we beat on, boats.";
        AnalysisSegmentProposal[] proposals =
        [
            new("So", "so", "ADV", null, null),
            new("we", "we", "PRON", null, null),
            new("beat", "beat", "VERB", null, null),
            new("on", "on", "ADP", null, null),
            new(",", ",", "PUNCT", null, null),
            new("boats", "boat", "NOUN", null, null),
            new(".", ".", "PUNCT", null, null)
        ];

        AnalysisTokenizationResult result = AnalysisSegmenter.Tokenize(AnalysisLanguage.English, source, proposals);

        Assert.False(result.UsedFallback);
        Assert.Equal(proposals.Length, result.Tokens.Length);
        Assert.Equal(new[] { (0, 2), (3, 5), (6, 10), (11, 13), (13, 14), (15, 20), (20, 21) },
            result.Tokens.Select(token => (token.Span.Start, token.Span.End)).ToArray());
        Assert.Equal("boat", result.Tokens[5].Lemma);
    }

    [Fact]
    public void SegmenterRepairsMissingPunctuation()
    {
        const string source = "So we beat on, boats.";
        AnalysisSegmentProposal[] proposals =
        [
            new("So", null, "ADV", null, null),
            new("we", null, "PRON", null, null),
            new("beat", null, "VERB", null, null),
            new("on", null, "ADP", null, null),
            new("boats", null, "NOUN", null, null)
        ];

        AnalysisTokenizationResult result = AnalysisSegmenter.Tokenize(AnalysisLanguage.English, source, proposals);

        Assert.False(result.UsedFallback);
        Assert.Contains(result.Tokens, token => token.Surface == ",");
        Assert.Contains(result.Tokens, token => token.Surface == ".");
        Assert.All(result.Tokens, token => Assert.Equal(token.Surface,
            source[token.Span.Start..token.Span.End]));
    }

    [Fact]
    public void SegmenterFallsBackWhenAWordIsMissing()
    {
        const string source = "So we beat on, boats.";
        AnalysisSegmentProposal[] proposals =
        [
            new("So", null, "ADV", null, null),
            new("we", null, "PRON", null, null),
            new("beat", null, "VERB", null, null),
            new("boats", null, "NOUN", null, null)
        ];

        AnalysisTokenizationResult result = AnalysisSegmenter.Tokenize(AnalysisLanguage.English, source, proposals);

        Assert.True(result.UsedFallback);
        Assert.Contains(result.Tokens, token => token.Surface == "on");
    }

    [Fact]
    public void SegmenterCountsUtf16ForEmojiAndCombiningMarks()
    {
        const string source = "가😀e\u0301";
        AnalysisTokenizationResult result = AnalysisSegmenter.Tokenize(AnalysisLanguage.English, source, []);

        Assert.True(result.UsedFallback);
        Assert.Equal(source.Length, result.Tokens[^1].Span.End);
        Assert.Equal("😀", result.Tokens[1].Surface);
        Assert.Equal(1, result.Tokens[1].Span.Start);
        Assert.Equal(3, result.Tokens[1].Span.End);
    }

    [Fact]
    public void ValidatorRejectsFabricatedDictionarySense()
    {
        AnalysisDocument document = SampleDocument() with
        {
            LexicalUnits =
            [
                new AnalysisLexicalUnit("l0", ["t0"], "hello", "word", "语境义", ["999:0"],
                    AnalysisLexicalState.Matched, "")
            ]
        };

        Assert.Throws<AnalysisValidationException>(() => AnalysisValidator.ValidateDocument(document));
    }

    [Fact]
    public void ValidatorRejectsConstituentCycle()
    {
        AnalysisConstituent[] constituents =
        [
            new("s0", "S", "root", ["t0"], ["s1"], ""),
            new("s1", "NP", "主语", ["t0"], ["s0"], "")
        ];

        Assert.Throws<AnalysisValidationException>(() =>
            AnalysisValidator.ValidateConstituents(constituents, SampleDocument().Tokens));
    }

    [Fact]
    public void NormalizerKeepsOneParentForSharedChild()
    {
        AnalysisConstituent[] constituents =
        [
            new("s0", "S", "root", ["t0"], ["s1", "s2"], ""),
            new("s1", "NP", "主语", ["t0"], ["s2"], ""),
            new("s2", "NP", "同位", ["t0"], [], "")
        ];

        var normalized = AnalysisValidator.NormalizeConstituents(constituents);

        Assert.Contains("s2", normalized.Constituents[0].ChildIds);
        Assert.DoesNotContain("s2", normalized.Constituents[1].ChildIds);
        Assert.NotEmpty(normalized.Warnings);
        Assert.Empty(AnalysisValidator.ValidateConstituents(normalized.Constituents, SampleDocument().Tokens));
    }

    [Fact]
    public async Task CoordinatorRunsStagesAndUsesCache()
    {
        using var files = new TestFiles();
        var model = new FakeAnalysisModel();
        var dictionary = new FakeDictionarySource();
        var cache = new AnalysisCache(files.PathFor("analysis-cache"));
        var coordinator = new AnalysisCoordinator(model, dictionary, cache);
        AnalysisRequest request = SampleRequest();

        AnalysisOutcome first = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);
        AnalysisOutcome second = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.False(first.FromCache);
        Assert.True(second.FromCache);
        Assert.Equal(4, model.Calls);
        Assert.Equal(AnalysisStageStatus.Complete, first.Document.StageStatus[AnalysisStage.Morphology]);
        Assert.Equal(AnalysisStageStatus.Complete, first.Document.StageStatus[AnalysisStage.Dictionary]);
        Assert.Equal(AnalysisStageStatus.Complete, first.Document.StageStatus[AnalysisStage.Syntax]);
        Assert.NotEmpty(first.Document.DictionaryCandidates);
        Assert.NotEmpty(first.Document.LexicalUnits);
        Assert.Equal(AnalysisLexicalState.Matched, first.Document.LexicalUnits[0].State);
    }

    [Fact]
    public async Task RefreshRetriesMissingTreeAndKeepsDependencyResultsAvailable()
    {
        using var files = new TestFiles();
        var model = new FakeAnalysisModel { OmitConstituents = true };
        var cache = new AnalysisCache(files.PathFor("analysis-cache"));
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource(), cache);
        var request = SampleRequest();

        var incomplete = await coordinator.AnalyzeAsync(request, null, default);
        Assert.Empty(incomplete.Document.Constituents);
        Assert.NotEmpty(incomplete.Document.Dependencies);
        Assert.Equal(AnalysisStageStatus.Partial, incomplete.Document.StageStatus[AnalysisStage.Syntax]);
        Assert.Equal(AnalysisStageStatus.Skipped, incomplete.Document.StageStatus[AnalysisStage.Alignment]);

        model.OmitConstituents = false;
        var refreshed = await coordinator.AnalyzeAsync(request with { PreviousDocument = incomplete.Document, Refresh = true }, null, default);
        Assert.False(refreshed.FromCache);
        Assert.NotEmpty(refreshed.Document.Constituents);
        Assert.Equal(AnalysisStageStatus.Complete, refreshed.Document.StageStatus[AnalysisStage.Syntax]);
        Assert.True((await coordinator.AnalyzeAsync(request, null, default)).FromCache);
    }

    [Fact]
    public async Task CoordinatorKeepsFallbackSegmentationPartial()
    {
        var model = new FakeAnalysisModel { SkipWord = true };
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest(), null, CancellationToken.None);

        Assert.Equal(AnalysisStageStatus.Partial, outcome.Document.StageStatus[AnalysisStage.Morphology]);
        Assert.Contains(outcome.Document.Diagnostics, item => item.Code == "segmentation_fallback");
        Assert.NotEmpty(outcome.Document.Tokens);
    }

    [Fact]
    public async Task CoordinatorProducesSemanticsAndAlignment()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());
        var request = new AnalysisRequest("sentence", AnalysisLanguage.English, "zh",
            "So we beat on, boats.", "于是我们继续前行。", [], []);

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.Equal(5, model.Calls);
        Assert.Equal(AnalysisStageStatus.Complete, outcome.Document.StageStatus[AnalysisStage.Dependency]);
        Assert.Equal(AnalysisStageStatus.Complete, outcome.Document.StageStatus[AnalysisStage.Semantics]);
        Assert.Equal(AnalysisStageStatus.Complete, outcome.Document.StageStatus[AnalysisStage.Alignment]);
        Assert.NotEmpty(outcome.Document.Dependencies);
        Assert.NotEmpty(outcome.Document.SemanticFrames);
        Assert.NotEmpty(outcome.Document.TargetTokens);
        Assert.NotEmpty(outcome.Document.TranslationAlignments);
    }

    [Theory]
    [InlineData(AnalysisLanguage.English, "en")]
    [InlineData(AnalysisLanguage.English, "zh")]
    [InlineData(AnalysisLanguage.English, "ja")]
    [InlineData(AnalysisLanguage.English, "ko")]
    [InlineData(AnalysisLanguage.Chinese, "en")]
    [InlineData(AnalysisLanguage.Chinese, "zh")]
    [InlineData(AnalysisLanguage.Chinese, "ja")]
    [InlineData(AnalysisLanguage.Chinese, "ko")]
    [InlineData(AnalysisLanguage.Japanese, "en")]
    [InlineData(AnalysisLanguage.Japanese, "zh")]
    [InlineData(AnalysisLanguage.Japanese, "ja")]
    [InlineData(AnalysisLanguage.Japanese, "ko")]
    [InlineData(AnalysisLanguage.Korean, "en")]
    [InlineData(AnalysisLanguage.Korean, "zh")]
    [InlineData(AnalysisLanguage.Korean, "ja")]
    [InlineData(AnalysisLanguage.Korean, "ko")]
    public async Task AllLanguagePairsKeepTargetAlignmentPath(AnalysisLanguage source, string target)
    {
        var coordinator = new AnalysisCoordinator(new FakeAnalysisModel(), new FakeDictionarySource());
        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest() with
        {
            Language = source,
            TargetLanguage = target,
            TargetText = "target"
        }, null, CancellationToken.None);

        Assert.Equal(source, outcome.Document.Language);
        Assert.Equal(target, outcome.Document.TargetLanguage);
        Assert.NotEmpty(outcome.Document.TargetTokens);
        Assert.NotEqual(AnalysisStageStatus.Skipped, outcome.Document.StageStatus[AnalysisStage.Alignment]);
    }

    [Fact]
    public async Task AlternativeTreeIsReturnedOnDemand()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());
        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest(), null, CancellationToken.None);

        AnalysisSyntaxTree? tree = await coordinator.GenerateAlternativeTreeAsync(outcome.Document,
            CancellationToken.None);

        Assert.NotNull(tree);
        Assert.Equal("备选解释", tree!.Label);
        Assert.NotEmpty(tree.Constituents);
        Assert.NotEmpty(tree.Dependencies);
    }

    [Fact]
    public async Task LocalCjkSegmenterReplacesSourceSegmentCall()
    {
        var model = new FakeAnalysisModel();
        var cjk = new FakeCjkNlp();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource(), null, cjk);

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(new AnalysisRequest("s", AnalysisLanguage.Chinese,
            "zh", "森林里充满笑声。", null, [], []), null, CancellationToken.None);

        Assert.Equal(1, cjk.Calls);
        Assert.Equal(0, model.SegmentCalls);
        Assert.Equal("森林", outcome.Document.Tokens[0].Surface);
        Assert.Contains(outcome.Document.Diagnostics, item => item.Code == "local_nlp");
    }

    [Fact]
    public async Task LocalCjkSegmenterTokenizesConfirmedTarget()
    {
        var model = new FakeAnalysisModel();
        var cjk = new FakeCjkNlp();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource(), null, cjk);

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest() with { TargetText = "森林。" },
            null, CancellationToken.None);

        Assert.Equal("森林", outcome.Document.TargetTokens[0].Surface);
        Assert.Equal(1, cjk.Calls);
    }

    [Fact]
    public async Task LocalCjkFailureFallsBackToModelSegmentation()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource(), null, new NullCjkNlp());

        await coordinator.AnalyzeAsync(new AnalysisRequest("s", AnalysisLanguage.Chinese, "zh",
            "森林里充满笑声。", null, [], []), null, CancellationToken.None);

        Assert.Equal(1, model.SegmentCalls);
    }

    [Fact]
    public async Task TranslationOnlyChangeReusesSourceLayers()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());
        AnalysisOutcome first = await coordinator.AnalyzeAsync(SampleRequest() with { TargetText = "old" }, null,
            CancellationToken.None);
        int calls = model.Calls;

        AnalysisOutcome second = await coordinator.AnalyzeAsync(SampleRequest() with
        {
            TargetText = "new",
            PreviousDocument = first.Document
        }, null, CancellationToken.None);

        Assert.Equal(calls + 1, model.Calls);
        Assert.Equal(first.Document.Tokens.Select(item => item.Id), second.Document.Tokens.Select(item => item.Id));
        Assert.Equal(first.Document.Dependencies.Length, second.Document.Dependencies.Length);
        Assert.Equal(AnalysisStageStatus.Complete, second.Document.StageStatus[AnalysisStage.Alignment]);
    }

    [Fact]
    public async Task CoordinatorAppliesLockedSenseOverModelChoice()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());
        AnalysisRequest request = SampleRequest() with
        {
            LockedSenses = new Dictionary<string, string> { ["t0"] = "2:0" }
        };

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.Equal(["2:0"], outcome.Document.LexicalUnits[0].SelectedSenseIds);
        Assert.Equal(AnalysisLexicalState.Matched, outcome.Document.LexicalUnits[0].State);
    }

    [Fact]
    public async Task CoordinatorReportsLockConflictWhenSenseCannotBeRelocated()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());
        AnalysisRequest request = SampleRequest() with
        {
            LockedSenses = new Dictionary<string, string> { ["missing-token"] = "1:0" }
        };

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.Contains(outcome.Document.Diagnostics, item => item.Code == "lock_conflict");
        Assert.NotEmpty(outcome.Document.Tokens);
    }

    [Fact]
    public void ValidatorRejectsAlignmentWithUnknownTargetToken()
    {
        AnalysisToken[] source = [new("t0", "hello", new AnalysisSpan(0, 5), "hello", "INTJ", null, [])];
        AnalysisToken[] target = [new("u0", "你好", new AnalysisSpan(0, 2), "你好", "INTJ", null, [])];
        AnalysisAlignment[] alignments =
        [
            new("a1", ["t0"], ["u999"], AnalysisAlignmentType.Equivalent, "")
        ];

        Assert.Throws<AnalysisValidationException>(() =>
            AnalysisValidator.ValidateAlignments(alignments, target, source));
    }

    [Fact]
    public void ValidatorRejectsDependencyCycle()
    {
        AnalysisToken[] tokens =
        [
            new("t0", "a", new AnalysisSpan(0, 1), "a", "NOUN", null, []),
            new("t1", "b", new AnalysisSpan(1, 2), "b", "NOUN", null, [])
        ];
        AnalysisDependency[] dependencies =
        [
            new("t1", "t0", "dep", ""),
            new("t0", "t1", "dep", "")
        ];

        Assert.Throws<AnalysisValidationException>(() =>
            AnalysisValidator.ValidateDependencies(dependencies, tokens));
    }

    [Fact]
    public async Task CoordinatorKeepsTokensWhenSenseIsFabricated()
    {
        var model = new FakeAnalysisModel { FabricateSense = true };
        var coordinator = new AnalysisCoordinator(model, new FakeDictionarySource());

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest(), null, CancellationToken.None);

        Assert.Equal(AnalysisStageStatus.Partial, outcome.Document.StageStatus[AnalysisStage.Morphology]);
        Assert.Empty(outcome.Document.LexicalUnits);
        Assert.NotEmpty(outcome.Document.Tokens);
        Assert.NotEmpty(outcome.Document.DictionaryCandidates);
        Assert.Contains(outcome.Document.Diagnostics, item => item.Code == "disambiguation_rejected");
    }

    [Fact]
    public async Task CoordinatorContinuesWithoutDictionary()
    {
        var model = new FakeAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new UnavailableDictionarySource());

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(SampleRequest(), null, CancellationToken.None);

        Assert.Equal(AnalysisDictionaryStatus.Unsupported, outcome.Document.DictionaryStatus);
        Assert.Equal(AnalysisStageStatus.Complete, outcome.Document.StageStatus[AnalysisStage.Morphology]);
        Assert.Empty(outcome.Document.DictionaryCandidates);
        Assert.Empty(outcome.Document.LexicalUnits);
    }

    [Fact]
    public async Task SqliteDictionaryReturnsRealIdsAndSenses()
    {
        using var files = new TestFiles();
        string path = files.PathFor("test-dictionary.sqlite3");
        await using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            await connection.OpenAsync();
            await using SqliteCommand schema = connection.CreateCommand();
            schema.CommandText = """
                CREATE TABLE entries (id INTEGER PRIMARY KEY, headword TEXT NOT NULL, reading TEXT NOT NULL DEFAULT '',
                    meaning TEXT NOT NULL, meaning_language TEXT NOT NULL DEFAULT 'zh', source TEXT NOT NULL,
                    license TEXT NOT NULL);
                CREATE TABLE forms (form TEXT NOT NULL, entry_id INTEGER NOT NULL, kind INTEGER NOT NULL,
                    PRIMARY KEY(form, entry_id, kind));
                INSERT INTO entries (id, headword, reading, meaning, meaning_language, source, license)
                    VALUES (7, '책', '책', '书\n书本', 'zh', '测试词典', 'CC0');
                INSERT INTO forms (form, entry_id, kind) VALUES ('책', 7, 0);
                """;
            await schema.ExecuteNonQueryAsync();
        }

        var source = new SqliteAnalysisDictionarySource((_, _, _) => Task.FromResult<string?>(path));
        using IAnalysisDictionarySession session = await source.OpenAsync(AnalysisLanguage.Korean, null,
            CancellationToken.None);
        IReadOnlyList<DictionaryHit> hits = await session.LookupAsync("책", 8, CancellationToken.None);

        Assert.Equal(64, session.Version.Length);
        Assert.Equal(2, hits.Count);
        Assert.All(hits, hit => Assert.Equal("7", hit.EntryId));
        Assert.Equal(["7:0", "7:1"], hits.Select(hit => hit.SenseId).ToArray());
        Assert.Equal(["书", "书本"], hits.Select(hit => hit.Gloss).ToArray());
        Assert.Equal("ko-dictionary", hits[0].ProviderId);
    }

    [Fact]
    public async Task DeepSeekModelRetriesMalformedJsonOnce()
    {
        var handler = new StubHandler(failFirst: true);
        using var http = new HttpClient(handler);
        var model = new DeepSeekAnalysisModel("test-key", http);

        SegmentStageResponse result = await model.SegmentAsync(
            new SegmentStageInput(AnalysisLanguage.English, "Hello.", [], [], "zh"), CancellationToken.None);

        Assert.Equal(2, handler.Calls);
        Assert.Equal("Hello", result.Segments?[0].Surface);
        Assert.Contains("\"response_format\":{\"type\":\"json_object\"}", handler.RequestBody);
        Assert.Contains("\"model\":\"deepseek-flash\"", handler.RequestBody);
    }

    private static AnalysisRequest SampleRequest() =>
        new("sentence", AnalysisLanguage.English, "zh", "So we beat on, boats.", null, [], []);

    private static AnalysisDocument SampleDocument() => new(
        "1.0", AnalysisLanguage.English, "zh", "hello", null, [], [],
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AnalysisStage.Morphology] = AnalysisStageStatus.Complete,
            [AnalysisStage.Dictionary] = AnalysisStageStatus.Complete,
            [AnalysisStage.Syntax] = AnalysisStageStatus.Complete,
            [AnalysisStage.Dependency] = AnalysisStageStatus.Skipped,
            [AnalysisStage.Semantics] = AnalysisStageStatus.Skipped,
            [AnalysisStage.Rhetoric] = AnalysisStageStatus.Skipped,
            [AnalysisStage.Alignment] = AnalysisStageStatus.Skipped
        },
        AnalysisDictionaryStatus.Matched,
        [new AnalysisToken("t0", "hello", new AnalysisSpan(0, 5), "hello", "INTJ", null, [])],
        [], [], [], [], [], [], [], [], [], [], [], [], [], "test", "test", "test", DateTimeOffset.UtcNow);

    private sealed class FakeAnalysisModel : IAnalysisLanguageModel
    {
        public int Calls { get; private set; }
        public int SegmentCalls { get; private set; }
        public bool FabricateSense { get; init; }
        public bool OmitConstituents { get; set; }
        public bool SkipWord { get; init; }
        public string ModelName => "test-model";
        public string PromptVersion => "test-prompt";

        public Task<SegmentStageResponse> SegmentAsync(SegmentStageInput input, CancellationToken token)
        {
            Calls++;
            SegmentCalls++;
            var proposals = new List<SegmentProposal>
            {
                new("So", "so", "ADV", null, null),
                new("we", "we", "PRON", null, null),
                new("beat", "beat", "VERB", null, null),
                new("on", "on", "ADP", null, null),
                new(",", ",", "PUNCT", null, null),
                new("boats", "boat", "NOUN", null, null),
                new(".", ".", "PUNCT", null, null)
            };
            if (SkipWord)
                proposals.RemoveAll(item => item.Surface == "on");
            return Task.FromResult(new SegmentStageResponse([.. proposals]));
        }

        public Task<DisambiguationStageResponse> DisambiguateAsync(DisambiguationStageInput input,
            CancellationToken token)
        {
            Calls++;
            AnalysisToken first = input.Tokens[0];
            string[] selected = FabricateSense
                ? ["999:0"]
                : input.Candidates.FirstOrDefault(candidate => candidate.TokenIds.Contains(first.Id)) is { } candidate
                    ? [candidate.SenseId] : [];
            LexicalUnitProposal[] units = selected.Length == 0
                ? []
                : [new("l0", [first.Id], first.Lemma, "word", "测试语境义", selected, "matched", "测试")];
            return Task.FromResult(new DisambiguationStageResponse(null, null, null, units));
        }

        public Task<SyntaxStageResponse> SyntaxAsync(SyntaxStageInput input, CancellationToken token)
        {
            Calls++;
            string[] ids = [.. input.Tokens.Select(item => item.Id)];
            DependencyProposal[] dependencies = ids.Length == 0
                ? []
                : [.. ids.Skip(1).Select((id, index) =>
                    new DependencyProposal(ids[index], id, "dep", "测试依存"))];
            return Task.FromResult(new SyntaxStageResponse(OmitConstituents ? [] :
            [
                new("s0", "S", "root", ids, [], "测试成分树")
            ], dependencies, []));
        }

        public Task<SyntaxStageResponse> AlternativeSyntaxAsync(AlternativeSyntaxInput input,
            CancellationToken token)
        {
            Calls++;
            string[] ids = [.. input.Tokens.Select(item => item.Id)];
            return Task.FromResult(new SyntaxStageResponse(
                [new("s0", "S", "root", ids, [], "备选成分树")],
                ids.Length == 0 ? [] : [.. ids.Skip(1).Select((id, index) =>
                    new DependencyProposal(ids[index], id, "alt-dep", "备选依存"))],
                [], "备选解释"));
        }

        public Task<SemanticsStageResponse> SemanticsAsync(SemanticsStageInput input, CancellationToken token)        {
            Calls++;
            string[] ids = [.. input.Tokens.Select(item => item.Id)];
            FrameProposal[] frames = ids.Length == 0
                ? []
                : [new("f1", [ids[Math.Min(2, ids.Length - 1)]],
                    [new ParticipantProposal("施事", [ids[0]], false, "测试参与者")], "测试语义")];
            return Task.FromResult(new SemanticsStageResponse(frames, [], []));
        }

        public Task<AlignmentStageResponse> AlignAsync(AlignmentStageInput input, CancellationToken token)
        {
            Calls++;
            string[] sourceIds = [.. input.Tokens.Select(item => item.Id)];
            string[] targetIds = [.. input.TargetTokens.Select(item => item.Id)];
            AlignmentProposal[] alignments = sourceIds.Length == 0 || targetIds.Length == 0
                ? []
                : [new("a1", [sourceIds[0]], [targetIds[0]], AnalysisAlignmentType.Equivalent, "测试对齐")];
            return Task.FromResult(new AlignmentStageResponse(alignments));
        }
    }

    private sealed class NullCjkNlp : ICjkNlpSegmenter
    {
        public string Version => "null";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token) => Task.FromResult<CjkNlpResult?>(null);
    }

    private sealed class FakeCjkNlp : ICjkNlpSegmenter
    {
        public int Calls { get; private set; }
        public string Version => "test-cjk";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token)
        {
            Calls++;
            AnalysisToken[] tokens = target
                ? [new("t0", "森林", new AnalysisSpan(0, 2), "森林", "NOUN", null, []),
                   new("t1", "。", new AnalysisSpan(2, 3), "。", "PUNCT", null, [])]
                : [new("t0", "森林", new AnalysisSpan(0, 2), "森林", "NOUN", null, []),
                   new("t1", "里", new AnalysisSpan(2, 3), "里", "ADP", null, []),
                   new("t2", "充满", new AnalysisSpan(3, 5), "充满", "VERB", null, []),
                   new("t3", "笑声", new AnalysisSpan(5, 7), "笑声", "NOUN", null, []),
                   new("t4", "。", new AnalysisSpan(7, 8), "。", "PUNCT", null, [])];
            return Task.FromResult<CjkNlpResult?>(new CjkNlpResult(tokens, [], Version));
        }
    }

    private sealed class FakeDictionarySource : IAnalysisDictionarySource
    {
        public Task<IAnalysisDictionarySession> OpenAsync(AnalysisLanguage language, IProgress<string>? progress,
            CancellationToken token) => Task.FromResult<IAnalysisDictionarySession>(new FakeSession());

        private sealed class FakeSession : IAnalysisDictionarySession
        {
            public string Version => "test-version";
            public void Dispose() { }

            public Task<IReadOnlyList<DictionaryHit>> LookupAsync(string query, int limit, CancellationToken token) =>
                Task.FromResult<IReadOnlyList<DictionaryHit>>(
                [
                    new("1", "1:0", query, null, "", "测试释义", "zh", "测试词典", "CC0", "test-dictionary",
                        "test-dictionary:1:0"),
                    new("2", "2:0", query, null, "", "第二释义", "zh", "测试词典", "CC0", "test-dictionary",
                        "test-dictionary:2:0")
                ]);
        }
    }

    private sealed class UnavailableDictionarySource : IAnalysisDictionarySource
    {
        public Task<IAnalysisDictionarySession> OpenAsync(AnalysisLanguage language, IProgress<string>? progress,
            CancellationToken token) =>
            throw new AnalysisDictionaryUnavailableException("没有词典。");
    }

    private sealed class StubHandler(bool failFirst) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            string content = failFirst && Calls == 1
                ? "not-json"
                : JsonSerializer.Serialize(new
                {
                    segments = new[]
                    {
                        new
                        {
                            surface = "Hello", lemma = "hello", upos = "INTJ", xpos = (string?)null,
                            features = new Dictionary<string, string>()
                        }
                    }
                });
            string outer = JsonSerializer.Serialize(new
            {
                choices = new[] { new { message = new { content } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(outer, Encoding.UTF8, "application/json")
            };
        }
    }
}
