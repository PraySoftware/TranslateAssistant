using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Analysis;

public sealed class AnalysisCoordinator(
    IAnalysisLanguageModel model,
    IAnalysisDictionarySource dictionary,
    AnalysisCache? cache = null,
    ICjkNlpSegmenter? cjkNlp = null)
{
    private const int MaxSourceLength = 12_000;
    private const int MaxQueries = 240;
    private const int MaxCandidates = 200;
    private const int QueryLimit = 8;
    private const int LookupConcurrency = 4;

    public async Task<AnalysisOutcome> AnalyzeAsync(AnalysisRequest request, IProgress<AnalysisProgress>? progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.SourceText))
            throw new AnalysisException("没有可分析的原文。");
        if (request.SourceText.Length > MaxSourceLength)
            throw new AnalysisException("原文过长，请先拆分句子再分析。");
        token.ThrowIfCancellationRequested();

        var stages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AnalysisStage.Morphology] = AnalysisStageStatus.Running,
            [AnalysisStage.Dictionary] = AnalysisStageStatus.Pending,
            [AnalysisStage.Syntax] = AnalysisStageStatus.Pending,
            [AnalysisStage.Dependency] = AnalysisStageStatus.Pending,
            [AnalysisStage.Semantics] = AnalysisStageStatus.Pending,
            [AnalysisStage.Rhetoric] = AnalysisStageStatus.Pending,
            [AnalysisStage.Alignment] = AnalysisStageStatus.Pending
        };
        var diagnostics = new List<AnalysisDiagnostic>();
        string dictionaryStatus = AnalysisDictionaryStatus.NotQueried;
        string dictionaryVersion = "none";
        IAnalysisDictionarySession? session = null;
        try
        {
            try
            {
                IProgress<string>? packProgress = progress is null
                    ? null
                    : new Progress<string>(stage => progress.Report(new(AnalysisStage.Dictionary, stage)));
                session = await dictionary.OpenAsync(request.Language, packProgress, token).ConfigureAwait(false);
                dictionaryVersion = session.Version;
            }
            catch (AnalysisDictionaryUnavailableException error)
            {
                dictionaryStatus = AnalysisDictionaryStatus.Unsupported;
                diagnostics.Add(new("dictionary_unavailable", AnalysisDiagnosticSeverity.Warning, [], error.Message));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                dictionaryStatus = AnalysisDictionaryStatus.Error;
                diagnostics.Add(new("dictionary_failed", AnalysisDiagnosticSeverity.Warning, [],
                    "词典查询失败：" + error.Message));
            }

            string key = AnalysisCache.Key(request, model.ModelName, model.PromptVersion, dictionaryVersion,
                cjkNlp?.Version);
            if (!request.Refresh && cache?.TryRead(key, out AnalysisDocument? cached) == true && cached is not null)
            {
                try
                {
                    AnalysisValidator.ValidateDocument(cached);
                    return new(cached, true);
                }
                catch (AnalysisValidationException)
                {
                    cache.Remove(key);
                }
            }

            if (!request.Refresh && request.PreviousDocument is { } previous &&
                CanReuseSource(previous, request, model.ModelName, model.PromptVersion, dictionaryVersion))
            {
                return await ReuseSourceAsync(previous, request, key, progress, token).ConfigureAwait(false);
            }

            progress?.Report(new(AnalysisStage.Morphology, "正在分词…"));
            AnalysisTokenizationResult tokenization;
            AnalysisMorpheme[] localMorphemes = [];
            Dictionary<string, string>? localLemmas = null;
            string? localNlpVersion = null;
            double? localNlpScore = null;
            bool localSegmentation = false;
            if (cjkNlp is not null && request.Language is AnalysisLanguage.Chinese or AnalysisLanguage.Japanese
                or AnalysisLanguage.Korean)
            {
                try
                {
                    IProgress<string>? installProgress = progress is null
                        ? null
                        : new Progress<string>(message => progress.Report(new(AnalysisStage.Morphology, message)));
                    CjkNlpResult? local = await cjkNlp.SegmentAsync(request.Language, request.SourceText, false,
                        installProgress, token).ConfigureAwait(false);
                    if (local is { Tokens.Length: > 0 })
                    {
                        tokenization = new(local.Tokens, false, null);
                        localMorphemes = request.Language == AnalysisLanguage.Korean
                            ? KoreanMorphologyRecombiner.AnnotateLexicalForms(local.Tokens, local.Morphemes)
                            : local.Morphemes;
                        localLemmas = local.Tokens.ToDictionary(item => item.Id, item => item.Lemma,
                            StringComparer.Ordinal);
                        localNlpVersion = local.Version;
                        localNlpScore = local.Score;
                        localSegmentation = true;
                        diagnostics.Add(new("local_nlp", AnalysisDiagnosticSeverity.Info, [],
                            "本地 CJK 分词：" + local.Version + "。"));
                    }
                    else
                    {
                        tokenization = new([], true, null);
                        diagnostics.Add(new("local_nlp_failed", AnalysisDiagnosticSeverity.Warning, [],
                            "本地 CJK 分词没有返回结果，已回退模型分词。"));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    tokenization = new([], true, null);
                    diagnostics.Add(new("local_nlp_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "本地 CJK 分词不可用，已回退模型分词：" + error.Message));
                }
            }
            else
            {
                tokenization = new([], true, null);
            }

            if (!localSegmentation)
            {
                SegmentStageResponse segment;
                try
                {
                    segment = await model.SegmentAsync(new(request.Language, request.SourceText, request.ContextBefore,
                        request.ContextAfter, "zh"), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { throw; }
                catch (AnalysisException) { throw; }
                catch (Exception error)
                {
                    throw new AnalysisException("分词阶段失败，可以重试。", error);
                }

                var proposals = (segment.Segments ?? []).Select(item => new AnalysisSegmentProposal(
                    item.Surface ?? "", item.Lemma, item.Upos, item.Xpos, AnalysisFeatures.Text(item.Features))).ToArray();
                tokenization = AnalysisSegmenter.Tokenize(request.Language, request.SourceText, proposals);
            }
            AnalysisToken[] tokens = tokenization.Tokens;
            if (!localSegmentation && tokenization.UsedFallback)
            {
                stages[AnalysisStage.Morphology] = AnalysisStageStatus.Partial;
                diagnostics.Add(new("segmentation_fallback", AnalysisDiagnosticSeverity.Warning, [],
                    tokenization.Note ?? "分词结果已回退为字符分块。"));
            }

            AnalysisDictionaryCandidate[] candidates = [];
            if (session is not null && tokens.Length > 0)
            {
                progress?.Report(new(AnalysisStage.Dictionary, "正在查询词典…"));
                (candidates, dictionaryStatus) = await LookupAsync(session, tokens, token).ConfigureAwait(false);
                if (dictionaryStatus == AnalysisDictionaryStatus.Error)
                    diagnostics.Add(new("dictionary_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "词典查询失败，已保留分词和模型分析。"));
                else if (dictionaryStatus == AnalysisDictionaryStatus.Partial)
                    diagnostics.Add(new("dictionary_partial", AnalysisDiagnosticSeverity.Warning, [],
                        "部分词典查询失败，候选可能不完整。"));
            }
            stages[AnalysisStage.Dictionary] = DictionaryStageStatus(dictionaryStatus);

            AnalysisMorpheme[] morphemes = localMorphemes;
            AnalysisGroup[] groups = [];
            AnalysisLexicalUnit[] units = [];
            AnalysisOcrSuggestion[] ocrSuggestions = [];
            if (tokens.Length > 0)
            {
                try
                {
                    progress?.Report(new(AnalysisStage.Morphology, "正在消歧…"));
                    DisambiguationStageResponse result = await model.DisambiguateAsync(new(request.Language,
                        request.SourceText, request.ContextBefore, request.ContextAfter, "zh", tokens, candidates,
                        request.ProjectTerms),
                        token).ConfigureAwait(false);
                    AnalysisMorpheme[] modelMorphemes;
                    (tokens, modelMorphemes, groups, units) = ValidateDisambiguation(result, tokens, candidates);
                    if (localLemmas is not null)
                        tokens = [.. tokens.Select(item => localLemmas.TryGetValue(item.Id, out string? lemma)
                            ? item with { Lemma = lemma } : item)];
                    // Preserve authoritative local NLP morphemes (e.g. Kiwi) and only enrich meanings from LLM.
                    morphemes = localMorphemes.Length > 0
                        ? MergeMorphemeMeanings(localMorphemes, modelMorphemes)
                        : modelMorphemes;
                    if (request.Language == AnalysisLanguage.Korean && morphemes.Length > 0)
                        morphemes = KoreanMorphologyRecombiner.AnnotateLexicalForms(tokens, morphemes);
                    ocrSuggestions = NormalizeOcrSuggestions(result.OcrSuggestions, request.SourceText);
                    stages[AnalysisStage.Morphology] = tokenization.UsedFallback
                        ? AnalysisStageStatus.Partial : AnalysisStageStatus.Complete;
                }
                catch (OperationCanceledException) { throw; }
                catch (AnalysisValidationException error)
                {
                    stages[AnalysisStage.Morphology] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("disambiguation_rejected", AnalysisDiagnosticSeverity.Warning, [],
                        "模型返回的词义结果未通过校验：" + error.Message));
                }
                catch (AnalysisException error)
                {
                    stages[AnalysisStage.Morphology] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("disambiguation_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "词义阶段未完成：" + error.Message));
                }
            }

            if (localSegmentation)
                units = AugmentLocalUnits(tokens, units, candidates);

            units = ApplyLocks(units, candidates, request.LockedSenses, tokens, diagnostics);
            units = ApplyProjectTermHints(units, tokens, request.ProjectTerms);

            AnalysisConstituent[] constituents = [];
            AnalysisDependency[] dependencies = [];
            AnalysisAlternative[] alternatives = [];
            if (tokens.Length > 0)
            {
                SyntaxStageResponse? syntaxResult = null;
                try
                {
                    progress?.Report(new(AnalysisStage.Syntax, "正在分析句法…"));
                    syntaxResult = await model.SyntaxAsync(new(request.Language, request.SourceText,
                        request.ContextBefore, request.ContextAfter, "zh", tokens, units), token).ConfigureAwait(false);
                    constituents = (syntaxResult.Constituents ?? [])
                        .Select(item => new AnalysisConstituent(item.Id ?? "", item.Category ?? "",
                            item.Function ?? "", item.TokenIds ?? [], item.ChildIds ?? [], item.Description ?? ""))
                        .ToArray();
                    var normalized = AnalysisValidator.NormalizeConstituents(constituents);
                    constituents = normalized.Constituents;
                    IReadOnlyList<string> normalizationWarnings = normalized.Warnings;
                    IReadOnlyList<string> warnings = [.. normalizationWarnings,
                        .. AnalysisValidator.ValidateConstituents(constituents, tokens)];
                    if (constituents.Length == 0)
                    {
                        stages[AnalysisStage.Syntax] = AnalysisStageStatus.Partial;
                        diagnostics.Add(new("syntax_empty", AnalysisDiagnosticSeverity.Info, [],
                            "模型没有给出可靠的成分树，已保留分词与词法结果。"));
                    }
                    else
                    {
                        stages[AnalysisStage.Syntax] = warnings.Count == 0
                            ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                        diagnostics.AddRange(warnings.Select(warning =>
                            new AnalysisDiagnostic("syntax_coverage", AnalysisDiagnosticSeverity.Warning, [], warning)));
                    }
                    alternatives = NormalizeAlternatives(syntaxResult.Alternatives ?? [], tokens);
                }
                catch (OperationCanceledException) { throw; }
                catch (AnalysisValidationException error)
                {
                    constituents = [];
                    stages[AnalysisStage.Syntax] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("syntax_rejected", AnalysisDiagnosticSeverity.Warning, [],
                        "模型返回的成分树未通过校验：" + error.Message));
                }
                catch (AnalysisException error)
                {
                    constituents = [];
                    stages[AnalysisStage.Syntax] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("syntax_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "句法阶段未完成：" + error.Message));
                }

                if (syntaxResult is not null)
                {
                    try
                    {
                        var normalized = NormalizeDependencies(syntaxResult.Dependencies ?? [], tokens);
                        dependencies = normalized.Dependencies;
                        IReadOnlyList<string> warnings = [.. normalized.Warnings,
                            .. AnalysisValidator.ValidateDependencies(dependencies, tokens)];
                        if (dependencies.Length == 0)
                        {
                            stages[AnalysisStage.Dependency] = AnalysisStageStatus.Partial;
                            diagnostics.Add(new("dependency_empty", AnalysisDiagnosticSeverity.Info, [],
                                "模型没有给出可靠的依存关系。"));
                        }
                        else
                        {
                            stages[AnalysisStage.Dependency] = warnings.Count == 0
                                ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                            diagnostics.AddRange(warnings.Select(warning =>
                                new AnalysisDiagnostic("dependency_coverage", AnalysisDiagnosticSeverity.Warning,
                                    [], warning)));
                        }
                    }
                    catch (AnalysisValidationException error)
                    {
                        dependencies = [];
                        stages[AnalysisStage.Dependency] = AnalysisStageStatus.Partial;
                        diagnostics.Add(new("dependency_rejected", AnalysisDiagnosticSeverity.Warning, [],
                            "依存关系未通过校验：" + error.Message));
                    }
                }
                else
                {
                    stages[AnalysisStage.Dependency] = AnalysisStageStatus.Partial;
                }
            }
            else
            {
                stages[AnalysisStage.Syntax] = AnalysisStageStatus.Skipped;
                stages[AnalysisStage.Dependency] = AnalysisStageStatus.Skipped;
            }

            AnalysisSemanticFrame[] semanticFrames = [];
            AnalysisSemanticRelation[] semanticRelations = [];
            AnalysisRhetoricalDevice[] rhetoricalDevices = [];
            if (tokens.Length > 0)
            {
                try
                {
                    progress?.Report(new(AnalysisStage.Semantics, "正在分析语义与修辞…"));
                    SemanticsStageResponse result = await model.SemanticsAsync(new(request.Language, request.SourceText,
                        request.ContextBefore, request.ContextAfter, "zh", tokens, units, constituents, dependencies,
                        request.ProjectTerms),
                        token).ConfigureAwait(false);
                    var normalized = NormalizeSemantics(result.SemanticFrames ?? [], result.SemanticRelations ?? [],
                        result.RhetoricalDevices ?? [], tokens);
                    semanticFrames = normalized.Frames;
                    semanticRelations = normalized.Relations;
                    rhetoricalDevices = normalized.Devices;
                    AnalysisValidator.ValidateSemantics(semanticFrames, semanticRelations, rhetoricalDevices, tokens);
                    if (normalized.Warnings.Count > 0)
                        diagnostics.AddRange(normalized.Warnings.Select(warning =>
                            new AnalysisDiagnostic("semantics_coverage", AnalysisDiagnosticSeverity.Warning,
                                [], warning)));
                    if (semanticFrames.Length == 0)
                    {
                        stages[AnalysisStage.Semantics] = AnalysisStageStatus.Partial;
                        diagnostics.Add(new("semantics_empty", AnalysisDiagnosticSeverity.Info, [],
                            "模型没有给出可靠的语义框架。"));
                    }
                    else
                    {
                        stages[AnalysisStage.Semantics] = normalized.Warnings.Count == 0
                            ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                    }
                    stages[AnalysisStage.Rhetoric] = normalized.Warnings.Count == 0
                        ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                }
                catch (OperationCanceledException) { throw; }
                catch (AnalysisValidationException error)
                {
                    semanticFrames = [];
                    semanticRelations = [];
                    rhetoricalDevices = [];
                    stages[AnalysisStage.Semantics] = AnalysisStageStatus.Partial;
                    stages[AnalysisStage.Rhetoric] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("semantics_rejected", AnalysisDiagnosticSeverity.Warning, [],
                        "语义或修辞结果未通过校验：" + error.Message));
                }
                catch (AnalysisException error)
                {
                    semanticFrames = [];
                    semanticRelations = [];
                    rhetoricalDevices = [];
                    stages[AnalysisStage.Semantics] = AnalysisStageStatus.Partial;
                    stages[AnalysisStage.Rhetoric] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("semantics_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "语义阶段未完成：" + error.Message));
                }
            }
            else
            {
                stages[AnalysisStage.Semantics] = AnalysisStageStatus.Skipped;
                stages[AnalysisStage.Rhetoric] = AnalysisStageStatus.Skipped;
            }

            AnalysisToken[] targetTokens = [];
            AnalysisAlignment[] alignments = [];
            if (!string.IsNullOrWhiteSpace(request.TargetText))
            {
                AnalysisLanguage targetLanguage = AnalysisLanguages.FromCode(request.TargetLanguage);
                targetTokens = await TokenizeTargetAsync(request.TargetLanguage, request.TargetText, progress, token)
                    .ConfigureAwait(false);
                if (targetTokens.Length == 0)
                {
                    stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("target_tokens_empty", AnalysisDiagnosticSeverity.Warning, [],
                        "译文没有可对齐的词块。"));
                }
                else
                {
                    try
                    {
                        progress?.Report(new(AnalysisStage.Alignment, "正在对齐原文与译文…"));
                        AlignmentStageResponse result = await model.AlignAsync(new(request.Language, targetLanguage,
                            request.SourceText, request.TargetText, tokens, targetTokens, units, request.ProjectTerms), token)
                            .ConfigureAwait(false);
                        var normalized = NormalizeAlignments(result.TranslationAlignments ?? [], tokens, targetTokens, request.ProjectTerms);
                        alignments = normalized.Alignments;
                        AnalysisValidator.ValidateAlignments(alignments, targetTokens, tokens);
                        if (normalized.Warnings.Count > 0)
                            diagnostics.AddRange(normalized.Warnings.Select(warning =>
                                new AnalysisDiagnostic("alignment_coverage", AnalysisDiagnosticSeverity.Warning,
                                    [], warning)));
                        if (alignments.Length == 0)
                        {
                            stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                            diagnostics.Add(new("alignment_empty", AnalysisDiagnosticSeverity.Info, [],
                                "模型没有给出可靠的原译文对齐。"));
                        }
                        else
                        {
                            stages[AnalysisStage.Alignment] = normalized.Warnings.Count == 0
                                ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (AnalysisValidationException error)
                    {
                        alignments = [];
                        stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                        diagnostics.Add(new("alignment_rejected", AnalysisDiagnosticSeverity.Warning, [],
                            "对齐结果未通过校验：" + error.Message));
                    }
                    catch (AnalysisException error)
                    {
                        alignments = [];
                        stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                        diagnostics.Add(new("alignment_failed", AnalysisDiagnosticSeverity.Warning, [],
                            "对齐阶段未完成：" + error.Message));
                    }
                }
            }
            else
            {
                stages[AnalysisStage.Alignment] = AnalysisStageStatus.Skipped;
            }

            AnalysisGrammarPattern[] grammarPatterns = request.Language == AnalysisLanguage.Korean
                ? KoreanMorphologyRecombiner.ExtractPatterns(tokens, morphemes)
                : [];
            var document = new AnalysisDocument("1.0", request.Language, request.TargetLanguage, request.SourceText,
                request.TargetText, request.ContextBefore, request.ContextAfter, stages, dictionaryStatus, tokens,
                targetTokens, morphemes, groups, units, candidates,
                constituents, dependencies, semanticFrames, semanticRelations, rhetoricalDevices, alignments,
                alternatives, [.. diagnostics], model.ModelName, model.PromptVersion, dictionaryVersion,
                DateTimeOffset.UtcNow)
            {
                GrammarPatterns = grammarPatterns,
                OcrSuggestions = ocrSuggestions,
                LocalNlpVersion = localNlpVersion,
                LocalNlpScore = localNlpScore
            };
            AnalysisValidator.ValidateDocument(document);
            bool retryable = diagnostics.Any(item => item.Code is
                "dictionary_failed" or "disambiguation_failed" or "disambiguation_rejected" or
                "syntax_failed" or "syntax_rejected" or "dependency_rejected" or "semantics_failed" or
                "semantics_rejected" or "alignment_failed" or "alignment_rejected");
            if (!retryable)
                cache?.Write(key, document);
            return new(document, false);
        }
        finally
        {
            session?.Dispose();
        }
    }

    public async Task<AnalysisSyntaxTree?> GenerateAlternativeTreeAsync(AnalysisDocument document,
        CancellationToken token)
    {
        if (document.Tokens.Length == 0)
            return null;
        var input = new AlternativeSyntaxInput(document.Language, document.SourceText, document.ContextBefore,
            document.ContextAfter, "zh", document.Tokens, document.LexicalUnits, document.Constituents,
            document.Dependencies);
        SyntaxStageResponse result = await model.AlternativeSyntaxAsync(input, token).ConfigureAwait(false);
        var constituents = (result.Constituents ?? []).Select(item => new AnalysisConstituent(item.Id ?? "",
            item.Category ?? "", item.Function ?? "", item.TokenIds ?? [], item.ChildIds ?? [],
            item.Description ?? "")).ToArray();
        constituents = AnalysisValidator.NormalizeConstituents(constituents).Constituents;
        if (constituents.Length == 0)
            return null;
        var normalized = NormalizeDependencies(result.Dependencies ?? [], document.Tokens);
        AnalysisDependency[] dependencies = normalized.Dependencies;
        if (dependencies.Length == 0)
            return null;
        AnalysisValidator.ValidateConstituents(constituents, document.Tokens);
        AnalysisValidator.ValidateDependencies(dependencies, document.Tokens);
        string label = string.IsNullOrWhiteSpace(result.AlternativeLabel) ? "备选树" : result.AlternativeLabel!;
        return new AnalysisSyntaxTree(label, constituents, dependencies);
    }

    private static bool CanReuseSource(AnalysisDocument previous, AnalysisRequest request, string modelName,
        string promptVersion, string dictionaryVersion)
    {
        if (previous.SourceText != request.SourceText || previous.Language != request.Language ||
            previous.Model != modelName || previous.PromptVersion != promptVersion ||
            previous.DictionaryVersion != dictionaryVersion ||
            !previous.ContextBefore.SequenceEqual(request.ContextBefore) ||
            !previous.ContextAfter.SequenceEqual(request.ContextAfter) ||
            request.LockedSenses is { Count: > 0 } ||
            request.ProjectTerms is { Count: > 0 } ||
            previous.LexicalUnits.Any(unit => unit.Rationale == "用户锁定义项" || unit.TermConceptId is not null) ||
            previous.Diagnostics.Any(item => item.Code is
                "disambiguation_failed" or "disambiguation_rejected" or "syntax_failed" or "syntax_rejected" or
                "dependency_rejected" or "semantics_failed" or "semantics_rejected"))
            return false;
        bool targetChanged = previous.TargetLanguage != request.TargetLanguage ||
            !string.Equals(previous.TargetText ?? "", request.TargetText ?? "", StringComparison.Ordinal);
        return targetChanged;
    }

    private async Task<AnalysisOutcome> ReuseSourceAsync(AnalysisDocument previous, AnalysisRequest request,
        string key, IProgress<AnalysisProgress>? progress, CancellationToken token)
    {
        var stages = new Dictionary<string, string>(previous.StageStatus, StringComparer.Ordinal)
        {
            [AnalysisStage.Alignment] = AnalysisStageStatus.Running
        };
        var diagnostics = previous.Diagnostics
            .Where(item => item.Code is not ("alignment_failed" or "alignment_rejected" or "alignment_empty" or
                "alignment_coverage" or "target_tokens_empty"))
            .ToList();
        AnalysisToken[] targetTokens = [];
        AnalysisAlignment[] alignments = [];
        if (!string.IsNullOrWhiteSpace(request.TargetText))
        {
            AnalysisLanguage targetLanguage = AnalysisLanguages.FromCode(request.TargetLanguage);
            targetTokens = await TokenizeTargetAsync(request.TargetLanguage, request.TargetText, progress, token)
                .ConfigureAwait(false);
            if (targetTokens.Length == 0)
            {
                stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                diagnostics.Add(new("target_tokens_empty", AnalysisDiagnosticSeverity.Warning, [],
                    "译文没有可对齐的词块。"));
            }
            else
            {
                try
                {
                    progress?.Report(new(AnalysisStage.Alignment, "译文有变化，只重新对齐…"));
                    AlignmentStageResponse result = await model.AlignAsync(new(request.Language, targetLanguage,
                        request.SourceText, request.TargetText, previous.Tokens, targetTokens,
                        previous.LexicalUnits, request.ProjectTerms), token).ConfigureAwait(false);
                    var normalized = NormalizeAlignments(result.TranslationAlignments ?? [], previous.Tokens,
                        targetTokens, request.ProjectTerms);
                    alignments = normalized.Alignments;
                    AnalysisValidator.ValidateAlignments(alignments, targetTokens, previous.Tokens);
                    if (normalized.Warnings.Count > 0)
                        diagnostics.AddRange(normalized.Warnings.Select(warning =>
                            new AnalysisDiagnostic("alignment_coverage", AnalysisDiagnosticSeverity.Warning,
                                [], warning)));
                    stages[AnalysisStage.Alignment] = alignments.Length == 0
                        ? AnalysisStageStatus.Partial
                        : normalized.Warnings.Count == 0
                            ? AnalysisStageStatus.Complete : AnalysisStageStatus.Partial;
                    if (alignments.Length == 0)
                        diagnostics.Add(new("alignment_empty", AnalysisDiagnosticSeverity.Info, [],
                            "模型没有给出可靠的原译文对齐。"));
                }
                catch (OperationCanceledException) { throw; }
                catch (AnalysisValidationException error)
                {
                    stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("alignment_rejected", AnalysisDiagnosticSeverity.Warning, [],
                        "对齐结果未通过校验：" + error.Message));
                }
                catch (AnalysisException error)
                {
                    stages[AnalysisStage.Alignment] = AnalysisStageStatus.Partial;
                    diagnostics.Add(new("alignment_failed", AnalysisDiagnosticSeverity.Warning, [],
                        "对齐阶段未完成：" + error.Message));
                }
            }
        }
        else
        {
            stages[AnalysisStage.Alignment] = AnalysisStageStatus.Skipped;
        }

        var document = new AnalysisDocument(previous.SchemaVersion, request.Language, request.TargetLanguage,
            request.SourceText, request.TargetText, request.ContextBefore, request.ContextAfter, stages,
            previous.DictionaryStatus, previous.Tokens, targetTokens, previous.Morphemes, previous.Groups,
            previous.LexicalUnits, previous.DictionaryCandidates, previous.Constituents, previous.Dependencies,
            previous.SemanticFrames, previous.SemanticRelations, previous.RhetoricalDevices, alignments,
            previous.Alternatives, [.. diagnostics], model.ModelName, model.PromptVersion,
            previous.DictionaryVersion, DateTimeOffset.UtcNow)
        {
            GrammarPatterns = previous.GrammarPatterns,
            OcrSuggestions = previous.OcrSuggestions,
            LocalNlpVersion = previous.LocalNlpVersion,
            LocalNlpScore = previous.LocalNlpScore
        };
        AnalysisValidator.ValidateDocument(document);
        bool retryable = diagnostics.Any(item => item.Code is "alignment_failed" or "alignment_rejected");
        if (!retryable)
            cache?.Write(key, document);
        return new(document, false);
    }

    private async Task<AnalysisToken[]> TokenizeTargetAsync(string targetLanguageCode, string text,
        IProgress<AnalysisProgress>? progress, CancellationToken token)
    {
        AnalysisLanguage language = AnalysisLanguages.FromCode(targetLanguageCode);
        if (cjkNlp is not null && language is AnalysisLanguage.Chinese or AnalysisLanguage.Japanese
            or AnalysisLanguage.Korean)
        {
            try
            {
                IProgress<string>? installProgress = progress is null
                    ? null
                    : new Progress<string>(message => progress.Report(new(AnalysisStage.Alignment, message)));
                CjkNlpResult? local = await cjkNlp.SegmentAsync(language, text, true, installProgress, token)
                    .ConfigureAwait(false);
                if (local is { Tokens.Length: > 0 })
                    return [.. local.Tokens.Select((item, index) => item with { Id = $"u{index}" })];
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { }
        }
        return [.. AnalysisSegmenter.Fallback(language, text)
            .Select((item, index) => item with { Id = $"u{index}" })];
    }

    private static (AnalysisDependency[] Dependencies, IReadOnlyList<string> Warnings) NormalizeDependencies(
        IEnumerable<DependencyProposal> proposals, IReadOnlyList<AnalysisToken> tokens)
    {
        var tokenIds = tokens.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var headOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = new List<AnalysisDependency>();
        var warnings = new List<string>();
        foreach (DependencyProposal proposal in proposals)
        {
            string head = proposal.HeadId ?? "";
            string dependent = proposal.DependentId ?? "";
            string relation = proposal.Relation ?? "";
            if (!tokenIds.Contains(head) || !tokenIds.Contains(dependent) || head == dependent ||
                string.IsNullOrWhiteSpace(relation))
            {
                warnings.Add("忽略了引用无效词块的依存关系。");
                continue;
            }
            if (headOf.ContainsKey(dependent))
            {
                warnings.Add($"词块 {dependent} 有多个依存头，已保留第一个。");
                continue;
            }
            bool cycle = false;
            string cursor = head;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (headOf.TryGetValue(cursor, out string? parent))
            {
                if (parent == dependent)
                {
                    cycle = true;
                    break;
                }
                if (!seen.Add(cursor))
                    break;
                cursor = parent;
            }
            if (cycle)
            {
                warnings.Add("忽略了会形成循环的依存关系。");
                continue;
            }
            headOf[dependent] = head;
            result.Add(new AnalysisDependency(head, dependent, relation, proposal.Explanation ?? ""));
        }
        return ([.. result], warnings);
    }

    private static (AnalysisSemanticFrame[] Frames, AnalysisSemanticRelation[] Relations,
        AnalysisRhetoricalDevice[] Devices, IReadOnlyList<string> Warnings) NormalizeSemantics(
        IEnumerable<FrameProposal> frameProposals, IEnumerable<SemanticRelationProposal> relationProposals,
        IEnumerable<RhetoricProposal> deviceProposals, IReadOnlyList<AnalysisToken> tokens)
    {
        var tokenIds = tokens.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var frameIds = new HashSet<string>(StringComparer.Ordinal);
        var frames = new List<AnalysisSemanticFrame>();
        var warnings = new List<string>();
        foreach (FrameProposal proposal in frameProposals)
        {
            string id = proposal.Id ?? "";
            string[] predicates = [.. (proposal.PredicateTokenIds ?? [])
                .Where(tokenIds.Contains).Distinct(StringComparer.Ordinal)];
            if (string.IsNullOrWhiteSpace(id) || !frameIds.Add(id) || predicates.Length == 0)
            {
                warnings.Add("忽略了缺少谓词或 ID 的语义框架。");
                continue;
            }
            var participants = new List<AnalysisParticipant>();
            foreach (ParticipantProposal participant in proposal.Participants ?? [])
            {
                string role = participant.Role ?? "";
                string[] participantTokens = [.. (participant.TokenIds ?? [])
                    .Where(tokenIds.Contains).Distinct(StringComparer.Ordinal)];
                bool implicitValue = participant.Implicit == true;
                if (string.IsNullOrWhiteSpace(role))
                    continue;
                if (implicitValue && participantTokens.Length > 0)
                {
                    implicitValue = false;
                    warnings.Add($"参与者「{role}」标为省略但有原文位置，已按显性处理。");
                }
                if (!implicitValue && participantTokens.Length == 0)
                {
                    warnings.Add($"参与者「{role}」没有原文位置，已按省略处理。");
                    implicitValue = true;
                }
                participants.Add(new AnalysisParticipant(role, participantTokens, implicitValue,
                    participant.Description ?? ""));
            }
            frames.Add(new AnalysisSemanticFrame(id, predicates, [.. participants], proposal.Description ?? ""));
        }

        var relations = new List<AnalysisSemanticRelation>();
        foreach (SemanticRelationProposal proposal in relationProposals)
        {
            string[] evidence = [.. (proposal.EvidenceTokenIds ?? [])
                .Where(tokenIds.Contains).Distinct(StringComparer.Ordinal)];
            if (!frameIds.Contains(proposal.FromFrameId ?? "") || !frameIds.Contains(proposal.ToFrameId ?? "") ||
                string.IsNullOrWhiteSpace(proposal.Type))
            {
                warnings.Add("忽略了引用无效框架的语义关系。");
                continue;
            }
            relations.Add(new AnalysisSemanticRelation(proposal.FromFrameId!, proposal.ToFrameId!, proposal.Type,
                evidence, proposal.Description ?? ""));
        }

        var deviceIds = new HashSet<string>(StringComparer.Ordinal);
        var devices = new List<AnalysisRhetoricalDevice>();
        foreach (RhetoricProposal proposal in deviceProposals)
        {
            string id = proposal.Id ?? "";
            string[] evidence = [.. (proposal.EvidenceTokenIds ?? [])
                .Where(tokenIds.Contains).Distinct(StringComparer.Ordinal)];
            if (string.IsNullOrWhiteSpace(id) || !deviceIds.Add(id) || string.IsNullOrWhiteSpace(proposal.Type) ||
                evidence.Length == 0)
            {
                warnings.Add("忽略了缺少原文证据的修辞判断。");
                continue;
            }
            devices.Add(new AnalysisRhetoricalDevice(id, proposal.Type, evidence, proposal.Description ?? "",
                proposal.TranslationImpact ?? ""));
        }
        return ([.. frames], [.. relations], [.. devices], warnings);
    }

    private static (AnalysisAlignment[] Alignments, IReadOnlyList<string> Warnings) NormalizeAlignments(
        IEnumerable<AlignmentProposal> proposals, IReadOnlyList<AnalysisToken> source,
        IReadOnlyList<AnalysisToken> target, IReadOnlyList<AnalysisTermHint>? projectTerms = null)
    {
        var sourceById = source.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var targetById = target.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var termsById = (projectTerms ?? []).ToDictionary(item => item.ConceptId, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var alignments = new List<AnalysisAlignment>();
        var warnings = new List<string>();
        foreach (AlignmentProposal proposal in proposals)
        {
            string id = proposal.Id ?? "";
            string[] sourceTokens = [.. (proposal.SourceTokenIds ?? [])
                .Where(sourceById.ContainsKey).Distinct(StringComparer.Ordinal)];
            string[] targetTokens = [.. (proposal.TargetTokenIds ?? [])
                .Where(targetById.ContainsKey).Distinct(StringComparer.Ordinal)];
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id) || (sourceTokens.Length == 0 && targetTokens.Length == 0))
            {
                warnings.Add("忽略了对齐，它没有可定位的原文或译文词块。");
                continue;
            }
            string type = AnalysisAlignmentType.Values.Contains(proposal.Type ?? "")
                ? proposal.Type! : AnalysisAlignmentType.Uncertain;
            if (proposal.Type != type)
                warnings.Add($"对齐类型「{proposal.Type}」无法识别，已标为不确定。");

            // Punctuation additions/omissions must not be misclassified as semantic additions or omissions.
            bool allSourcePunct = sourceTokens.Length > 0 && sourceTokens.All(tid => IsPunctuationToken(sourceById[tid]));
            bool allTargetPunct = targetTokens.Length > 0 && targetTokens.All(tid => IsPunctuationToken(targetById[tid]));
            if ((sourceTokens.Length == 0 && allTargetPunct) || (targetTokens.Length == 0 && allSourcePunct) ||
                (allSourcePunct && allTargetPunct && type is AnalysisAlignmentType.Addition or AnalysisAlignmentType.Omission))
            {
                type = AnalysisAlignmentType.PunctuationAdjustment;
            }

            string? termConceptId = null;
            string? termLabel = null;
            if (!string.IsNullOrWhiteSpace(proposal.TermConceptId) &&
                termsById.TryGetValue(proposal.TermConceptId, out AnalysisTermHint? hint))
            {
                termConceptId = hint.ConceptId;
                termLabel = string.IsNullOrWhiteSpace(hint.PreferredTranslation)
                    ? hint.SourceForm : $"{hint.SourceForm} → {hint.PreferredTranslation}";
            }
            else if (projectTerms is { Count: > 0 } && sourceTokens.Length > 0)
            {
                string joinedSource = string.Concat(sourceTokens.Select(tid => sourceById[tid].Surface));
                AnalysisTermHint? matched = projectTerms.FirstOrDefault(term =>
                    sourceTokens.Any(tid => string.Equals(sourceById[tid].Lemma, term.SourceForm, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(sourceById[tid].Surface, term.SourceForm, StringComparison.OrdinalIgnoreCase)) ||
                    joinedSource.Contains(term.SourceForm, StringComparison.OrdinalIgnoreCase));
                if (matched is not null)
                {
                    termConceptId = matched.ConceptId;
                    termLabel = string.IsNullOrWhiteSpace(matched.PreferredTranslation)
                        ? matched.SourceForm : $"{matched.SourceForm} → {matched.PreferredTranslation}";
                }
            }

            alignments.Add(new AnalysisAlignment(id, sourceTokens, targetTokens, type, proposal.Description ?? "")
            {
                TermConceptId = termConceptId,
                TermLabel = termLabel
            });
        }
        return ([.. alignments], warnings);

        static bool IsPunctuationToken(AnalysisToken token) =>
            token.Upos == "PUNCT" || token.Surface.All(ch => char.IsPunctuation(ch) || char.IsWhiteSpace(ch));
    }

    private static AnalysisMorpheme[] MergeMorphemeMeanings(AnalysisMorpheme[] local, AnalysisMorpheme[] model)
    {
        if (model.Length == 0)
            return local;
        var modelByParent = model.ToLookup(m => m.ParentTokenId, StringComparer.Ordinal);
        return
        [
            .. local.Select(item =>
            {
                if (!string.IsNullOrWhiteSpace(item.Meaning))
                    return item;
                AnalysisMorpheme? match = modelByParent[item.ParentTokenId].FirstOrDefault(other =>
                    string.Equals(other.Form, item.Form, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(other.Meaning));
                return match is null ? item : item with { Meaning = match.Meaning };
            })
        ];
    }

    private static AnalysisOcrSuggestion[] NormalizeOcrSuggestions(OcrSuggestionProposal[]? proposals, string sourceText)
    {
        if (proposals is not { Length: > 0 })
            return [];
        var result = new List<AnalysisOcrSuggestion>();
        foreach (OcrSuggestionProposal proposal in proposals)
        {
            string original = (proposal.Original ?? "").Trim();
            string suggested = (proposal.Suggested ?? "").Trim();
            if (original.Length == 0 || suggested.Length == 0 ||
                string.Equals(original, suggested, StringComparison.Ordinal) ||
                !sourceText.Contains(original, StringComparison.Ordinal))
                continue;
            result.Add(new AnalysisOcrSuggestion(original, suggested, (proposal.Reason ?? "疑似 OCR 断词或字符异常").Trim(), "AI"));
        }
        return [.. result];
    }

    private static AnalysisAlternative[] NormalizeAlternatives(IEnumerable<AlternativeProposal> proposals,
        IReadOnlyList<AnalysisToken> tokens)
    {
        var tokenIds = tokens.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<AnalysisAlternative>();
        foreach (AlternativeProposal proposal in proposals)
        {
            string id = proposal.Id ?? "";
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id) || string.IsNullOrWhiteSpace(proposal.Description))
                continue;
            string[] evidence = [.. (proposal.EvidenceTokenIds ?? [])
                .Where(tokenIds.Contains).Distinct(StringComparer.Ordinal)];
            result.Add(new AnalysisAlternative(id, evidence, proposal.Description, proposal.TranslationImpact ?? ""));
        }
        return [.. result];
    }

    private static AnalysisLexicalUnit[] AugmentLocalUnits(AnalysisToken[] tokens,
        AnalysisLexicalUnit[] units, AnalysisDictionaryCandidate[] candidates)
    {
        var covered = units.SelectMany(unit => unit.TokenIds).ToHashSet(StringComparer.Ordinal);
        var result = units.ToList();
        for (int index = 0; index < result.Count; index++)
        {
            AnalysisLexicalUnit unit = result[index];
            if (!string.IsNullOrWhiteSpace(unit.ContextualMeaning) && unit.SelectedSenseIds.Length > 0)
                continue;
            AnalysisDictionaryCandidate? candidate = unit.TokenIds
                .SelectMany(tokenId => candidates.Where(item => item.TokenIds.Contains(tokenId, StringComparer.Ordinal)))
                .FirstOrDefault();
            if (candidate is not null)
            {
                result[index] = unit with
                {
                    ContextualMeaning = string.IsNullOrWhiteSpace(unit.ContextualMeaning)
                        ? candidate.Gloss : unit.ContextualMeaning,
                    SelectedSenseIds = unit.SelectedSenseIds.Length > 0
                        ? unit.SelectedSenseIds : [candidate.SenseId],
                    State = AnalysisLexicalState.Matched,
                    Rationale = "词典候选（本地分词）"
                };
            }
            else if (string.IsNullOrWhiteSpace(unit.ContextualMeaning))
            {
                result[index] = unit with
                {
                    ContextualMeaning = "本地分词给出了词形，但没有找到对应词典义项。",
                    State = AnalysisLexicalState.Unresolved,
                    Rationale = "本地分词"
                };
            }
        }
        foreach (AnalysisToken token in tokens)
        {
            if (covered.Contains(token.Id))
                continue;
            AnalysisDictionaryCandidate? candidate = candidates.FirstOrDefault(item =>
                item.TokenIds.Contains(token.Id, StringComparer.Ordinal));
            if (candidate is not null)
            {
                result.Add(new AnalysisLexicalUnit("local_" + token.Id, [token.Id], candidate.Lemma, "word",
                    candidate.Gloss, [candidate.SenseId], AnalysisLexicalState.Matched, "词典候选（本地分词）"));
            }
            else
            {
                result.Add(new AnalysisLexicalUnit("local_" + token.Id, [token.Id], token.Lemma, "word",
                    "本地分词给出了词形，但没有找到对应词典义项。", [], AnalysisLexicalState.Unresolved,
                    "本地分词"));
            }
        }
        return [.. result];
    }

    private static AnalysisLexicalUnit[] ApplyLocks(AnalysisLexicalUnit[] units,
        AnalysisDictionaryCandidate[] candidates, IReadOnlyDictionary<string, string>? lockedSenses,
        IReadOnlyList<AnalysisToken> tokens, List<AnalysisDiagnostic> diagnostics)
    {
        if (lockedSenses is not { Count: > 0 })
            return units;
        var tokenIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var result = units.ToList();
        foreach ((string tokenId, string senseId) in lockedSenses)
        {
            if (!tokenIds.Contains(tokenId))
            {
                diagnostics.Add(new("lock_conflict", AnalysisDiagnosticSeverity.Warning, [],
                    "锁定义项的词块已不存在，已忽略该锁定。"));
                continue;
            }
            AnalysisDictionaryCandidate? candidate = candidates.FirstOrDefault(item =>
                item.SenseId == senseId && item.TokenIds.Contains(tokenId, StringComparer.Ordinal));
            if (candidate is null)
            {
                diagnostics.Add(new("lock_conflict", AnalysisDiagnosticSeverity.Warning, [tokenId],
                    "锁定义项在当前词典或词块中无法重定位，已忽略该锁定。"));
                continue;
            }
            int index = result.FindIndex(unit => unit.TokenIds.Contains(tokenId, StringComparer.Ordinal));
            if (index >= 0)
            {
                AnalysisLexicalUnit previous = result[index];
                result[index] = previous with
                {
                    Lemma = candidate.Lemma,
                    SelectedSenseIds = [senseId],
                    State = AnalysisLexicalState.Matched,
                    Rationale = "用户锁定义项"
                };
            }
            else
            {
                string id = "lock_" + tokenId;
                while (result.Any(unit => unit.Id == id))
                    id += "_";
                result.Add(new AnalysisLexicalUnit(id, [tokenId], candidate.Lemma, "word", candidate.Gloss,
                    [senseId], AnalysisLexicalState.Matched, "用户锁定义项"));
            }
        }
        return [.. result];
    }

    private static AnalysisLexicalUnit[] ApplyProjectTermHints(AnalysisLexicalUnit[] units,
        IReadOnlyList<AnalysisToken> tokens, IReadOnlyList<AnalysisTermHint>? projectTerms)
    {
        if (projectTerms is not { Count: > 0 } || tokens.Count == 0)
            return units;
        var termsById = projectTerms.ToDictionary(item => item.ConceptId, StringComparer.Ordinal);
        var tokenById = tokens.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var result = units.ToList();
        for (int index = 0; index < result.Count; index++)
        {
            AnalysisLexicalUnit unit = result[index];
            AnalysisTermHint? matched = null;
            if (!string.IsNullOrWhiteSpace(unit.TermConceptId) && termsById.TryGetValue(unit.TermConceptId, out AnalysisTermHint? byId))
                matched = byId;
            else
                matched = MatchTerm(unit, tokenById, projectTerms);

            if (matched is null)
                continue;
            string termSummary = string.IsNullOrWhiteSpace(matched.PreferredTranslation)
                ? $"[{matched.Category}] 项目已确认术语"
                : $"[{matched.Category}] 项目术语：{matched.PreferredTranslation}" +
                  (string.IsNullOrWhiteSpace(matched.Definition) ? "" : $"（{matched.Definition}）");
            bool replaceGeneric = string.IsNullOrWhiteSpace(unit.ContextualMeaning) ||
                unit.ContextualMeaning.Contains("没有找到对应词典义项", StringComparison.Ordinal);
            result[index] = unit with
            {
                TermConceptId = matched.ConceptId,
                EvidenceSource = matched.IsLocked ? "锁定术语" : "项目术语",
                ContextualMeaning = replaceGeneric ? termSummary : unit.ContextualMeaning,
                Rationale = string.IsNullOrWhiteSpace(unit.Rationale) || unit.Rationale == "本地分词"
                    ? (matched.IsLocked ? "命中项目锁定术语" : "命中项目确认术语")
                    : unit.Rationale
            };
        }
        return [.. result];

        static AnalysisTermHint? MatchTerm(AnalysisLexicalUnit unit, Dictionary<string, AnalysisToken> tokenById,
            IReadOnlyList<AnalysisTermHint> terms)
        {
            IEnumerable<string> forms = unit.TokenIds
                .Select(id => tokenById.TryGetValue(id, out AnalysisToken? t) ? t : null)
                .Where(t => t is not null)
                .SelectMany(t => new[] { t!.Surface, t.Lemma })
                .Append(unit.Lemma)
                .Where(form => !string.IsNullOrWhiteSpace(form));

            foreach (AnalysisTermHint term in terms)
            {
                foreach (string form in forms)
                {
                    if (string.Equals(form, term.SourceForm, StringComparison.OrdinalIgnoreCase) ||
                        (term.Aliases is { Count: > 0 } && term.Aliases.Any(alias =>
                            string.Equals(form, alias, StringComparison.OrdinalIgnoreCase))))
                        return term;
                }
            }
            return null;
        }
    }

    private static async Task<(AnalysisDictionaryCandidate[] Candidates, string Status)> LookupAsync(
        IAnalysisDictionarySession session, AnalysisToken[] tokens, CancellationToken token)
    {
        var queries = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisToken item in tokens)
        {
            foreach (string query in new[] { item.Surface, item.Lemma })
            {
                if (!string.IsNullOrWhiteSpace(query) && seen.Add(query) && queries.Count < MaxQueries)
                    queries.Add(query);
            }
        }

        var results = new List<(string Query, IReadOnlyList<DictionaryHit>? Hits, Exception? Error)>();
        using var gate = new SemaphoreSlim(LookupConcurrency);
        await Task.WhenAll(queries.Select(async query =>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                IReadOnlyList<DictionaryHit> hits = await session.LookupAsync(query, QueryLimit, token)
                    .ConfigureAwait(false);
                lock (results)
                    results.Add((query, hits, null));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception error)
            {
                lock (results)
                    results.Add((query, null, error));
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);

        int failed = results.Count(result => result.Error is not null);
        string status = failed == queries.Count && queries.Count > 0
            ? AnalysisDictionaryStatus.Error
            : failed > 0 ? AnalysisDictionaryStatus.Partial : AnalysisDictionaryStatus.Matched;

        var byForm = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (AnalysisToken item in tokens)
        {
            foreach (string form in new[] { item.Surface, item.Lemma })
            {
                string normalized = DictionaryLookup.Normalize(form);
                if (normalized.Length == 0)
                    continue;
                if (!byForm.TryGetValue(normalized, out List<string>? ids))
                    byForm[normalized] = ids = [];
                if (!ids.Contains(item.Id))
                    ids.Add(item.Id);
            }
        }

        var candidates = new List<AnalysisDictionaryCandidate>();
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var result in results.OrderBy(result => result.Query, StringComparer.Ordinal))
        {
            if (result.Hits is null)
                continue;
            string normalized = DictionaryLookup.Normalize(result.Query);
            string[] tokenIds = byForm.GetValueOrDefault(normalized)?.ToArray() ?? [];
            if (tokenIds.Length == 0)
                continue;
            foreach (DictionaryHit hit in result.Hits)
            {
                string identity = $"{hit.ProviderId}\u001f{session.Version}\u001f{hit.EntryId}\u001f{hit.SenseId}";
                if (known.TryGetValue(identity, out int prior))
                {
                    AnalysisDictionaryCandidate existing = candidates[prior];
                    candidates[prior] = existing with
                    {
                        TokenIds = [.. existing.TokenIds.Union(tokenIds, StringComparer.Ordinal)]
                    };
                    continue;
                }
                if (candidates.Count >= MaxCandidates)
                    break;
                known[identity] = candidates.Count;
                candidates.Add(new AnalysisDictionaryCandidate($"c{candidates.Count}", tokenIds, hit.ProviderId,
                    session.Version, hit.EntryId, hit.SenseId, hit.Lemma, hit.Pos, hit.Reading, hit.Gloss,
                    hit.MeaningLanguage, hit.SourceName, hit.License, hit.SourceLocator));
            }
        }

        if (candidates.Count == 0 && status == AnalysisDictionaryStatus.Matched)
            status = AnalysisDictionaryStatus.NotFound;
        return ([.. candidates], status);
    }

    private static string DictionaryStageStatus(string dictionaryStatus) => dictionaryStatus switch
    {
        AnalysisDictionaryStatus.Matched or AnalysisDictionaryStatus.NotFound or AnalysisDictionaryStatus.Partial =>
            AnalysisStageStatus.Complete,
        AnalysisDictionaryStatus.Unsupported or AnalysisDictionaryStatus.NotQueried => AnalysisStageStatus.Skipped,
        _ => AnalysisStageStatus.Error
    };

    private static (AnalysisToken[] Tokens, AnalysisMorpheme[] Morphemes, AnalysisGroup[] Groups,
        AnalysisLexicalUnit[] Units) ValidateDisambiguation(DisambiguationStageResponse response,
        AnalysisToken[] tokens, AnalysisDictionaryCandidate[] candidates)
    {
        var byId = tokens.Select((token, index) => (token.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index,
            StringComparer.Ordinal);
        AnalysisToken[] updated = [.. tokens];
        foreach (TokenUpdate update in response.Tokens ?? [])
        {
            if (string.IsNullOrWhiteSpace(update.Id) || !byId.TryGetValue(update.Id, out int index))
                throw new AnalysisValidationException("模型引用了不存在的词块。");
            AnalysisToken prior = updated[index];
            string lemma = string.IsNullOrWhiteSpace(update.Lemma) ? prior.Lemma : update.Lemma.Trim();
            string upos = string.IsNullOrWhiteSpace(update.Upos) ? prior.Upos : AnalysisUpos.Normalize(update.Upos);
            Dictionary<string, string> features = AnalysisFeatures.Text(update.Features) ?? prior.Features;
            updated[index] = prior with
            {
                Lemma = lemma,
                Upos = upos,
                Xpos = string.IsNullOrWhiteSpace(update.Xpos) ? prior.Xpos : update.Xpos.Trim(),
                Features = features
            };
        }

        var morphemeIds = new HashSet<string>(StringComparer.Ordinal);
        var morphemes = new List<AnalysisMorpheme>();
        foreach (MorphemeProposal item in response.Morphemes ?? [])
        {
            if (string.IsNullOrWhiteSpace(item.Id) || !morphemeIds.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.ParentTokenId) || string.IsNullOrWhiteSpace(item.Form) ||
                !byId.ContainsKey(item.ParentTokenId))
                throw new AnalysisValidationException("模型返回了无效的词素。");
            morphemes.Add(new AnalysisMorpheme(item.Id, item.ParentTokenId, item.Form, item.Kind ?? "",
                AnalysisMorphemeMapping.Values.Contains(item.Mapping ?? "") ? item.Mapping! :
                    AnalysisMorphemeMapping.Unknown, null, item.Meaning ?? ""));
        }
        AnalysisMorpheme[] normalizedMorphemes = AnalysisValidator.NormalizeMorphemes(updated, morphemes);

        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        var groups = new List<AnalysisGroup>();
        foreach (GroupProposal item in response.Groups ?? [])
        {
            string[] tokenIds = item.TokenIds ?? [];
            if (string.IsNullOrWhiteSpace(item.Id) || !groupIds.Add(item.Id) ||
                string.IsNullOrWhiteSpace(item.Kind) || tokenIds.Length == 0 ||
                tokenIds.Any(id => !byId.ContainsKey(id)))
                throw new AnalysisValidationException("模型返回了无效的词组。");
            groups.Add(new AnalysisGroup(item.Id, item.Kind, tokenIds, item.Label ?? ""));
        }

        var candidateSenses = candidates.Select(candidate => candidate.SenseId).ToHashSet(StringComparer.Ordinal);
        var candidateById = candidates.ToDictionary(candidate => candidate.Id, StringComparer.Ordinal);
        var unitIds = new HashSet<string>(StringComparer.Ordinal);
        var units = new List<AnalysisLexicalUnit>();
        foreach (LexicalUnitProposal item in response.LexicalUnits ?? [])
        {
            string[] tokenIds = item.TokenIds ?? [];
            string[] selected = [.. (item.SelectedSenseIds ?? []).Select(value =>
                candidateSenses.Contains(value) ? value :
                candidateById.TryGetValue(value, out AnalysisDictionaryCandidate? candidate) ? candidate.SenseId : value)];
            bool applicable = selected.Length == 0 || candidates.Any(candidate =>
                selected.Contains(candidate.SenseId, StringComparer.Ordinal) &&
                candidate.TokenIds.Intersect(tokenIds, StringComparer.Ordinal).Any());
            if (string.IsNullOrWhiteSpace(item.Id) || !unitIds.Add(item.Id) || tokenIds.Length == 0 ||
                tokenIds.Any(id => !byId.ContainsKey(id)) ||
                selected.Any(id => !candidateSenses.Contains(id)) || !applicable)
                throw new AnalysisValidationException("模型引用了不存在的词典义项或词块。");
            AnalysisToken first = updated[byId[tokenIds[0]]];
            string state = selected.Length > 0 ? AnalysisLexicalState.Matched :
                AnalysisLexicalState.Values.Contains(item.State ?? "") ? item.State! : AnalysisLexicalState.Inferred;
            if (state == AnalysisLexicalState.Matched && selected.Length == 0)
                state = AnalysisLexicalState.Inferred;
            units.Add(new AnalysisLexicalUnit(item.Id, tokenIds,
                string.IsNullOrWhiteSpace(item.Lemma) ? first.Lemma : item.Lemma.Trim(),
                string.IsNullOrWhiteSpace(item.Type) ? "word" : item.Type.Trim(), item.ContextualMeaning ?? "",
                selected, state, item.Rationale ?? "")
            {
                TermConceptId = string.IsNullOrWhiteSpace(item.TermConceptId) ? null : item.TermConceptId.Trim()
            });
        }

        return (updated, normalizedMorphemes, [.. groups], [.. units]);
    }
}
