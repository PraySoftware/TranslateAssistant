using System.Text.Json;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Tests;

public sealed class WorkbenchV2Tests
{
    [Fact]
    public void SelectionPaddingCentersPixelsInWhiteAndMapsCoordinatesBackExactly()
    {
        byte[] pixels = new byte[4 * 2 * 4];
        Array.Fill(pixels, (byte)0x20);
        var raster = new PixelRaster(4, 2, 16, pixels);

        PixelRaster padded = raster.PadWhite(10, 6, 10, 6);
        Assert.Equal(24, padded.Width);
        Assert.Equal(14, padded.Height);
        // Top-left border is white
        Assert.Equal(0xFF, padded.Pixels[0]);
        // First original pixel sits at (10, 6)
        Assert.Equal(0x20, padded.Pixels[6 * padded.Stride + 10 * 4]);

        var tile = new RasterArea(1000, 1000, 100, 200, 400, 200);
        (int padX, int padY) = OcrProcessor.SelectionPadding(tile.Width, tile.Height);
        double[][] rawCoords =
        [
            [padX + 20, padY + 10],
            [padX + 220, padY + 10],
            [padX + 220, padY + 60],
            [padX + 20, padY + 60]
        ];
        Assert.True(OcrProcessor.TryMap(rawCoords, tile, padX, padY, out PageQuad mapped));
        Assert.Equal(0.12, mapped.A.X, 4);
        Assert.Equal(0.21, mapped.A.Y, 4);
        Assert.Equal(0.32, mapped.C.X, 4);
        Assert.Equal(0.26, mapped.C.Y, 4);
    }

    [Fact]
    public void MultiRegionMergeDropsSubsumedEdgeSliverWhileKeepingSecondLine()
    {
        var line1 = new OcrLine("첫 번째 줄입니다.", PageQuad.FromRect(new(0.10, 0.20, 0.45, 0.03)), 0.96, []);
        var line2Full = new OcrLine("두 번째 줄입니다.", PageQuad.FromRect(new(0.10, 0.24, 0.45, 0.03)), 0.95, []);
        var line2Sliver = new OcrLine("뷁?", PageQuad.FromRect(new(0.10, 0.242, 0.12, 0.025)), 0.60, []);

        OcrLine[] merged = OcrMerge.FromTiles(
        [
            new TileLine(line1, NearTileEdge: false, TileIndex: 0),
            new TileLine(line2Sliver, NearTileEdge: false, TileIndex: 0),
            new TileLine(line2Full, NearTileEdge: false, TileIndex: 1)
        ]);

        Assert.Equal(2, merged.Length);
        Assert.Contains(merged, line => line.Text == line1.Text);
        Assert.Contains(merged, line => line.Text == line2Full.Text);
        Assert.DoesNotContain(merged, line => line.Text == line2Sliver.Text);
    }

    [Fact]
    public void PiActivityReadsThinkingDeltaAndToolDetail()
    {
        using var thinking = JsonDocument.Parse("""{"event":"thinking_delta","text":"检查第 2 页"}""");
        using var tool = JsonDocument.Parse("""{"event":"tool_started","id":"t1","tool":"list_sentences","page":2,"detail":"第 2 页 · different"}""");

        Assert.Equal(new(AgentActivityKind.ThinkingDelta, Text: "检查第 2 页"),
            PiProjectAgent.ReadActivity(thinking.RootElement));
        Assert.Equal(new(AgentActivityKind.ToolStarted, ToolId: "t1", Tool: "list_sentences", Page: 2, Detail: "第 2 页 · different"),
            PiProjectAgent.ReadActivity(tool.RootElement));
    }

    [Fact]
    public void KoreanMorphologyRecombinerHandlesErinAndNegationPatterns()
    {
        // K03 & K04: 에린이 겨우 진정하고 말했다.
        AnalysisToken[] tokens =
        [
            new("t0", "에린이", new(0, 3), "에린", "PROPN", "NNP+JKS", []),
            new("t1", "겨우", new(4, 6), "겨우", "ADV", "MAG", []),
            new("t2", "진정하고", new(7, 11), "진정하다", "VERB", "NNG+XSV+EC", []),
            new("t3", "말했다", new(12, 15), "말하다", "VERB", "NNG+XSV+EP+EF", [])
        ];
        AnalysisMorpheme[] morphemes =
        [
            new("m0", "t0", "에린", "NNP", AnalysisMorphemeMapping.Exact, new(0, 2), ""),
            new("m1", "t0", "이", "JKS", AnalysisMorphemeMapping.Exact, new(2, 3), ""),
            new("m2", "t2", "진정", "NNG", AnalysisMorphemeMapping.Exact, new(7, 9), ""),
            new("m3", "t2", "하", "XSV", AnalysisMorphemeMapping.Exact, new(9, 10), ""),
            new("m4", "t2", "고", "EC", AnalysisMorphemeMapping.Exact, new(10, 11), ""),
            new("m5", "t3", "말", "NNG", AnalysisMorphemeMapping.Exact, new(12, 13), ""),
            new("m6", "t3", "하", "XSV", AnalysisMorphemeMapping.Shared, new(13, 14), ""),
            new("m7", "t3", "였", "EP", AnalysisMorphemeMapping.Shared, new(13, 14), ""),
            new("m8", "t3", "다", "EF", AnalysisMorphemeMapping.Exact, new(14, 15), "")
        ];

        Assert.Equal("진정하다", KoreanMorphologyRecombiner.RecombineTokenLemma(morphemes[2..5], "진정하고"));
        Assert.Equal("말하다", KoreanMorphologyRecombiner.RecombineTokenLemma(morphemes[5..9], "말했다"));

        AnalysisMorpheme[] annotated = KoreanMorphologyRecombiner.AnnotateLexicalForms(tokens, morphemes);
        Assert.Equal("진정하다", annotated[2].LexicalForm);
        Assert.Equal("진정하다", annotated[3].LexicalForm);
        Assert.Equal("말하다", annotated[5].LexicalForm);
        Assert.Equal("过去时", annotated[7].LexicalForm);

        // K05: 들리지 않았다 (-지 않다 negation pattern)
        AnalysisToken[] negTokens =
        [
            new("t0", "들리지", new(0, 3), "들리다", "VERB", "VV+EC", []),
            new("t1", "않았다", new(4, 7), "않다", "AUX", "VX+EP+EF", [])
        ];
        AnalysisMorpheme[] negMorphemes =
        [
            new("m0", "t0", "들리", "VV", AnalysisMorphemeMapping.Exact, new(0, 2), ""),
            new("m1", "t0", "지", "EC", AnalysisMorphemeMapping.Exact, new(2, 3), ""),
            new("m2", "t1", "않", "VX", AnalysisMorphemeMapping.Exact, new(4, 5), ""),
            new("m3", "t1", "았", "EP", AnalysisMorphemeMapping.Exact, new(5, 6), ""),
            new("m4", "t1", "다", "EF", AnalysisMorphemeMapping.Exact, new(6, 7), "")
        ];
        AnalysisGrammarPattern[] patterns = KoreanMorphologyRecombiner.ExtractPatterns(negTokens, negMorphemes);
        Assert.Contains(patterns, p => p.Pattern == "-지 않다" && p.Category == "否定构式");
    }

    [Fact]
    public void PosTagsExposeBilingualLabelsAndCautionNotes()
    {
        Assert.Equal("NNP · 专有名词", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Bilingual));
        Assert.Equal("专有名词", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Chinese));
        Assert.Equal("NNP", AnalysisPosTags.FormatTag("NNP", PosDisplayMode.Abbreviation));
        Assert.Contains("不等于人物实体识别", AnalysisPosTags.Lookup("NNP")?.Caution);
        Assert.Contains("不排除作品术语", AnalysisPosTags.Lookup("NNG")?.Caution);
        Assert.NotEqual(AnalysisPosTags.Lookup("JKS")?.ChineseName, AnalysisPosTags.Lookup("JX")?.ChineseName);
        Assert.NotEqual(AnalysisPosTags.Lookup("EP")?.ChineseName, AnalysisPosTags.Lookup("EF")?.ChineseName);
    }

    [Fact]
    public async Task TerminologySupportsAntiSpoilerFilteringHomonymsAndPersistence()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");

        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린이"));
        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린은"));
        Assert.Equal("에린", TerminologyScanner.NormalizeKoreanSurface("에린을"));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var page1Term = new TermConcept(
            "term-001", TermKind.Person, TermStatus.Locked,
            new TermForm("ko", "에린", "에린", "NNP", "PROPN"),
            [new TermLabel("zh", "艾琳", IsLocked: true)],
            [new TermOccurrence(0, "s1", "에린이 겨우 진정하고 말했다.")],
            [new TermEvidence("User", "已确认人物")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "主角之一", now, now);
        var futureTerm = new TermConcept(
            "term-002", TermKind.WorldConcept, TermStatus.Accepted,
            new TermForm("ko", "세계수", "세계수", "NNG", "NOUN"),
            [new TermLabel("zh", "世界树")],
            [new TermOccurrence(5, "s99", "세계수의 비밀이 밝혀졌다.")],
            [new TermEvidence("User", "后续章节剧透")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "世界核心", now, now);
        var unconfirmedCandidate = new TermConcept(
            "term-003", TermKind.WorldConcept, TermStatus.Candidate,
            new TermForm("ko", "빛", "빛", "NNG", "NOUN"),
            [new TermLabel("zh", "光")],
            [new TermOccurrence(0, "s2", "어느 날 빛이 내렸다.")],
            [new TermEvidence("NLP", "单句证据不足")],
            [], new GlossaryRule(SyncToKiwiUserDict: true), "", now, now);

        session.UpsertTerms([page1Term, futureTerm, unconfirmedCandidate]);

        // T10: Spoiler-safe mode at page 0 hides page 5 term
        IReadOnlyList<TermConcept> visiblePage0 = session.GetTerms(maxPage: 0);
        Assert.Contains(visiblePage0, t => t.Id == "term-001");
        Assert.DoesNotContain(visiblePage0, t => t.Id == "term-002");

        // T11: Only confirmed + explicitly opted-in terms enter Kiwi user dictionary; candidate never enters
        IReadOnlyList<string> kiwiWords = session.GetKiwiUserWords(currentPage: 0, spoilerSafe: true);
        Assert.Equal(["에린"], kiwiWords);

        // Save and reopen .taproj verifies persistence
        string path = files.PathFor("terms.taproj");
        await session.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        Assert.Equal(3, reopened.GetTerms().Count);
        Assert.Equal("艾琳", reopened.FindTermMatch("에린이", maxPage: 0)?.PreferredTranslation("zh"));

        // Assistant glossary helper resolves display target language, prioritizes focus matches & locked terms, respects anti-spoiler
        IReadOnlyList<AssistantGlossaryTerm> glossaryPage0 = reopened.GetActiveAssistantGlossary(0, "简体中文", focusText: "에린이 말했다", spoilerSafe: true);
        Assert.Single(glossaryPage0);
        Assert.Equal("에린", glossaryPage0[0].Source);
        Assert.Equal("艾琳", glossaryPage0[0].Translation);
        Assert.True(glossaryPage0[0].Locked);

        IReadOnlyList<AssistantGlossaryTerm> glossaryAll = reopened.GetActiveAssistantGlossary(0, "简体中文", spoilerSafe: false);
        Assert.Equal(2, glossaryAll.Count);
        Assert.DoesNotContain(glossaryAll, term => term.Source == "빛");
    }

    [Fact]
    public async Task DeepSeekTranslationInjectsGlossaryOnlyWhenEnabled()
    {
        var capturedBodies = new List<string>();
        using var http = new HttpClient(new StubHttpHandler(body =>
        {
            capturedBodies.Add(body);
            string replyJson = JsonSerializer.Serialize(new
            {
                choices = new[]
                {
                    new
                    {
                        message = new
                        {
                            content = JsonSerializer.Serialize(new
                            {
                                answer = "已根据术语表生成两条译文。",
                                options = new[]
                                {
                                    new { text = "艾琳好不容易冷静下来说道。", explanation = "自然口语" },
                                    new { text = "艾琳勉强平复情绪后开口了。", explanation = "书面描写" }
                                }
                            })
                        }
                    }
                }
            });
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(replyJson, System.Text.Encoding.UTF8, "application/json")
            };
        }));
        var client = new DeepSeekClient(http);
        AssistantGlossaryTerm[] glossary = [new("에린", "艾琳", "人物", Locked: true, Note: "主角之一")];

        var withGlossary = AssistantConversation.Start("s1", AssistantTask.Translation, "에린이 말했다.", "", "",
            "简体中文", AssistantDefaults.TranslationInstructions, []) with
        {
            Glossary = glossary,
            UseGlossary = true
        };
        await client.ReplyAsync("sk-test-key", withGlossary, "请翻译", [], AssistantThinkingEffort.Off, CancellationToken.None);

        var withoutGlossary = withGlossary with { UseGlossary = false };
        await client.ReplyAsync("sk-test-key", withoutGlossary, "请翻译", [], AssistantThinkingEffort.Off, CancellationToken.None);

        Assert.Equal(2, capturedBodies.Count);
        string firstText = ExtractMessageText(capturedBodies[0]);
        string secondText = ExtractMessageText(capturedBodies[1]);
        Assert.Contains("[锁定译名] 에린 → 艾琳", firstText);
        Assert.Contains("必须严格采用其译名", firstText);
        Assert.DoesNotContain("[锁定译名]", secondText);

        static string ExtractMessageText(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var texts = new List<string>();
            foreach (JsonElement msg in doc.RootElement.GetProperty("messages").EnumerateArray())
            {
                JsonElement content = msg.GetProperty("content");
                if (content.ValueKind == JsonValueKind.String)
                    texts.Add(content.GetString() ?? "");
                else if (content.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement part in content.EnumerateArray())
                        if (part.TryGetProperty("text", out JsonElement text))
                            texts.Add(text.GetString() ?? "");
                }
            }
            return string.Join("\n", texts);
        }
    }

    [Fact]
    public async Task AnalysisCoordinatorPassesProjectTermsToDisambiguationSemanticsAndAlignment()
    {
        var model = new GlossarySpyAnalysisModel();
        var coordinator = new AnalysisCoordinator(model, new EmptyDictionarySource());
        var term = new AnalysisTermHint("term-erin", "에린", "艾琳", "人物", IsLocked: true, Definition: "主角");
        var request = new AnalysisRequest("s1", AnalysisLanguage.Korean, "zh", "에린", "艾琳", [], [])
        {
            ProjectTerms = [term]
        };

        AnalysisOutcome outcome = await coordinator.AnalyzeAsync(request, null, CancellationToken.None);

        Assert.NotNull(model.DisambiguationTerms);
        Assert.Single(model.DisambiguationTerms!);
        Assert.NotNull(model.SemanticsTerms);
        Assert.Single(model.SemanticsTerms!);
        Assert.NotNull(model.AlignmentTerms);
        Assert.Single(model.AlignmentTerms!);
        Assert.Contains(outcome.Document.LexicalUnits, unit => unit.TermConceptId == "term-erin" && unit.EvidenceSource == "锁定术语");
    }

    [Fact]
    public async Task MergeSentencesSupportsNonAdjacentEntriesAndUndoRestoresOrder()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "nonadj.pdf");
        session.TryApplyOcr(0,
        [
            new OcrLine("First part", PageQuad.FromRect(new(.1, .15, .4, .03)), .95, []),
            new OcrLine("Footnote middle", PageQuad.FromRect(new(.1, .35, .4, .03)), .95, []),
            new OcrLine("Second part.", PageQuad.FromRect(new(.1, .55, .4, .03)), .95, [])
        ], false, default);

        SentenceOutlineEntry[] entries = [.. session.CreateSentenceOutline().Entries];
        Assert.Equal(3, entries.Length);

        // Merge index 0 and index 2, skipping index 1 (non-adjacent in outline!)
        SentenceOutlineEntry merged = session.MergeSentences([entries[0].Id, entries[2].Id]);
        Assert.Equal("First part Second part.", merged.Text);

        SentenceOutlineEntry[] afterMerge = [.. session.CreateSentenceOutline().Entries];
        Assert.Equal(2, afterMerge.Length);
        Assert.Contains(afterMerge, e => e.Text == "Footnote middle");

        Assert.True(session.UndoSentenceLayout());
        Assert.Equal(3, session.CreateSentenceOutline().Entries.Count);
    }

    [Fact]
    public async Task GitSyncPersistsTerminologySemanticallyAndExcludesAiChats()
    {
        using var files = new TestFiles();
        string pdf = files.WritePdf();
        string remote = files.PathFor("terms-remote.git");
        var init = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["init", "--bare", remote])
        { UseShellExecute = false, CreateNoWindow = true })!;
        await init.WaitForExitAsync();

        using var alice = await DocumentSession.ImportAsync(File.OpenRead(pdf), "terms.pdf");
        using var bob = await DocumentSession.ImportAsync(File.OpenRead(pdf), "terms.pdf");

        DateTimeOffset t0 = DateTimeOffset.UtcNow;
        var baseTerm = new TermConcept("term-erin", TermKind.Person, TermStatus.Candidate,
            new TermForm("ko", "에린", "에린"), [], [new TermOccurrence(0, "s1", "에린")],
            [new TermEvidence("Scanner", "初检")], [], new GlossaryRule(), "", t0, t0);
        alice.UpsertTerm(baseTerm);
        // Add an AI chat turn on Alice: must NOT be pushed to Git
        var chat = AssistantConversation.Start("", AssistantTask.Chat, "", "", "", "简体中文", "test", []);
        alice.TryAppendAssistantTurn(chat, new AssistantTurn("hello", new AssistantReply("hi", [])), default);
        await alice.SyncGitAsync(remote, "main", push: true);
        await bob.SyncGitAsync(remote, "main", push: false);

        // Alice locks translation; Bob adds an alias & another occurrence concurrently -> semantic merge succeeds!
        alice.UpsertTerm(baseTerm with
        {
            Status = TermStatus.Locked,
            Labels = [new TermLabel("zh", "艾琳", IsLocked: true)],
            UpdatedAt = t0.AddMinutes(1)
        });
        bob.UpsertTerm(baseTerm with
        {
            PrimaryForm = baseTerm.PrimaryForm with { Aliases = ["에린님"] },
            Occurrences = [.. baseTerm.Occurrences, new TermOccurrence(0, "s2", "에린님")],
            UpdatedAt = t0.AddMinutes(2)
        });

        await alice.SyncGitAsync(remote, "main", push: true);
        await bob.SyncGitAsync(remote, "main", push: true);

        TermConcept merged = Assert.Single(bob.GetTerms());
        Assert.Equal(TermStatus.Locked, merged.Status);
        Assert.Equal("艾琳", merged.PreferredTranslation("zh"));
        Assert.Contains("에린님", merged.PrimaryForm.SafeAliases);
        Assert.Equal(2, merged.Occurrences.Length);
        Assert.Empty(bob.GetAssistantConversations());
    }

    [Fact]
    public async Task AppUpdateServiceParsesReleasesChecksumsAndRateLimitFallback()
    {
        Assert.True(AppUpdateService.TryParseVersion("v0.6.1+abc123", out Version? parsed));
        Assert.Equal(new Version(0, 6, 1), parsed);

        using var doc = JsonDocument.Parse("""
        {
          "tag_name": "v0.6.0",
          "name": "v0.6.0",
          "body": "新版本更新说明",
          "html_url": "https://github.com/PraySoftware/TranslateAssistant/releases/tag/v0.6.0",
          "assets": [
            { "name": "TranslateAssistant-v0.6.0-win-x64.zip", "size": 10485760, "browser_download_url": "https://example.com/win.zip" },
            { "name": "TranslateAssistant-v0.6.0-linux-x64.zip", "size": 10485761, "browser_download_url": "https://example.com/linux.zip" },
            { "name": "SHA256SUMS.txt", "size": 128, "browser_download_url": "https://example.com/SHA256SUMS.txt" }
          ]
        }
        """);
        AppUpdateInfo info = AppUpdateService.ParseApiRelease(doc.RootElement, new Version(0, 5, 0), ridOverride: "win-x64");
        Assert.True(info.IsUpdateAvailable);
        Assert.Equal("TranslateAssistant-v0.6.0-win-x64.zip", info.AssetName);
        Assert.Equal("https://example.com/win.zip", info.AssetDownloadUrl);
        Assert.Equal("https://example.com/SHA256SUMS.txt", info.ChecksumsDownloadUrl);
        AppUpdateInfo linux = AppUpdateService.ParseApiRelease(doc.RootElement, new Version(0, 5, 0), ridOverride: "linux-x64");
        Assert.Equal("TranslateAssistant-v0.6.0-linux-x64.zip", linux.AssetName);
        Assert.Equal("https://example.com/linux.zip", linux.AssetDownloadUrl);
        if (OperatingSystem.IsLinux() && System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier == "linux-x64")
            Assert.Equal(linux, AppUpdateService.ParseApiRelease(doc.RootElement, new Version(0, 5, 0)));

        string hash = new('a', 64);
        Assert.Equal(hash, AppUpdateService.ParseChecksum($"{hash}  TranslateAssistant-v0.6.0-win-x64.zip\n", "TranslateAssistant-v0.6.0-win-x64.zip"));

        // Verify fallback when API returns 403 rate limit
        using var apiClient = new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden)));
        using var webClient = new HttpClient(new StubHttpHandler(_ =>
        {
            var resp = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
            resp.Headers.Location = new Uri("https://github.com/PraySoftware/TranslateAssistant/releases/tag/v0.7.0");
            return resp;
        }));
        var updater = new AppUpdateService(apiClient, webClient);
        AppUpdateInfo fallback = await updater.CheckForUpdateAsync(new Version(0, 6, 0));
        Assert.True(fallback.IsUpdateAvailable);
        Assert.Equal("v0.7.0", fallback.TagName);
        Assert.Contains("TranslateAssistant-v0.7.0-", fallback.AssetDownloadUrl);
    }

    private sealed class StubHttpHandler(Func<string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return responder(body);
        }
    }

    private sealed class EmptyDictionarySource : IAnalysisDictionarySource
    {
        public Task<IAnalysisDictionarySession> OpenAsync(AnalysisLanguage language, IProgress<string>? progress, CancellationToken token) =>
            throw new AnalysisDictionaryUnavailableException("test-none");
    }

    private sealed class GlossarySpyAnalysisModel : IAnalysisLanguageModel
    {
        public string ModelName => "test-model";
        public string PromptVersion => AnalysisPrompts.Version;
        public IReadOnlyList<AnalysisTermHint>? DisambiguationTerms { get; private set; }
        public IReadOnlyList<AnalysisTermHint>? SemanticsTerms { get; private set; }
        public IReadOnlyList<AnalysisTermHint>? AlignmentTerms { get; private set; }

        public Task<SegmentStageResponse> SegmentAsync(SegmentStageInput input, CancellationToken token) =>
            Task.FromResult(new SegmentStageResponse([new SegmentProposal("에린", "에린", "PROPN", "NNP", null)]));

        public Task<DisambiguationStageResponse> DisambiguateAsync(DisambiguationStageInput input, CancellationToken token)
        {
            DisambiguationTerms = input.ProjectTerms;
            return Task.FromResult(new DisambiguationStageResponse(
                [new TokenUpdate("t0", "에린", "PROPN", "NNP", null)],
                [],
                [],
                [new LexicalUnitProposal("l1", ["t0"], "에린", "word", "角色艾琳", [], "inferred", "项目术语", "term-erin")]));
        }

        public Task<SyntaxStageResponse> SyntaxAsync(SyntaxStageInput input, CancellationToken token) =>
            Task.FromResult(new SyntaxStageResponse(
                [new ConstituentProposal("s1", "NP", "root", ["t0"], [], "人名")],
                [],
                []));

        public Task<SyntaxStageResponse> AlternativeSyntaxAsync(AlternativeSyntaxInput input, CancellationToken token) =>
            Task.FromResult(new SyntaxStageResponse([], [], []));

        public Task<SemanticsStageResponse> SemanticsAsync(SemanticsStageInput input, CancellationToken token)
        {
            SemanticsTerms = input.ProjectTerms;
            return Task.FromResult(new SemanticsStageResponse([], [], []));
        }

        public Task<AlignmentStageResponse> AlignAsync(AlignmentStageInput input, CancellationToken token)
        {
            AlignmentTerms = input.ProjectTerms;
            return Task.FromResult(new AlignmentStageResponse(
                [new AlignmentProposal("a1", ["t0"], ["u0"], AnalysisAlignmentType.Equivalent, "锁定人名一致", "term-erin")]));
        }
    }
}
