namespace TranslateAssistant.Core.Analysis;

public sealed class AnalysisValidationException(string message) : Exception(message);

public static class AnalysisValidator
{
    public static IReadOnlyList<string> ValidateDocument(AnalysisDocument document)
    {
        if (document.SchemaVersion != "1.0")
            throw new AnalysisValidationException("分析结果版本无法识别。");
        if (string.IsNullOrWhiteSpace(document.SourceText) || document.Tokens is null ||
            document.TargetTokens is null || document.Morphemes is null || document.Groups is null ||
            document.LexicalUnits is null || document.DictionaryCandidates is null || document.Constituents is null ||
            document.Dependencies is null || document.SemanticFrames is null || document.SemanticRelations is null ||
            document.RhetoricalDevices is null || document.TranslationAlignments is null ||
            document.Alternatives is null || document.Diagnostics is null || document.StageStatus is null)
            throw new AnalysisValidationException("分析结果缺少必要的字段。");
        if (document.Tokens.Length == 0)
            throw new AnalysisValidationException("分析结果没有分词。");

        var tokenIds = new HashSet<string>(StringComparer.Ordinal);
        int previousEnd = 0;
        foreach (AnalysisToken token in document.Tokens)
        {
            if (string.IsNullOrWhiteSpace(token.Id) || !tokenIds.Add(token.Id) ||
                token.Span.Start < previousEnd || token.Span.End <= token.Span.Start ||
                token.Span.End > document.SourceText.Length ||
                document.SourceText[token.Span.Start..token.Span.End] != token.Surface ||
                string.IsNullOrWhiteSpace(token.Lemma) || !AnalysisUpos.IsValid(token.Upos))
                throw new AnalysisValidationException("分词结果含有无效的词块或位置。");
            if (!IsWhitespace(document.SourceText.AsSpan(previousEnd, token.Span.Start - previousEnd)))
                throw new AnalysisValidationException("分词结果没有覆盖全部原文。");
            previousEnd = token.Span.End;
        }
        if (!IsWhitespace(document.SourceText.AsSpan(previousEnd)))
            throw new AnalysisValidationException("分词结果没有覆盖句末原文。");

        var targetTokenIds = new HashSet<string>(StringComparer.Ordinal);
        if (document.TargetTokens.Length > 0)
        {
            if (string.IsNullOrWhiteSpace(document.TargetText))
                throw new AnalysisValidationException("分析结果有目标词块，却没有译文。");
            int targetEnd = 0;
            foreach (AnalysisToken token in document.TargetTokens)
            {
                if (string.IsNullOrWhiteSpace(token.Id) || !targetTokenIds.Add(token.Id) ||
                    tokenIds.Contains(token.Id) || token.Span.Start < targetEnd || token.Span.End <= token.Span.Start ||
                    token.Span.End > document.TargetText.Length ||
                    document.TargetText[token.Span.Start..token.Span.End] != token.Surface ||
                    string.IsNullOrWhiteSpace(token.Lemma) || !AnalysisUpos.IsValid(token.Upos))
                    throw new AnalysisValidationException("目标词块含有无效的位置或类型。");
                if (!IsWhitespace(document.TargetText.AsSpan(targetEnd, token.Span.Start - targetEnd)))
                    throw new AnalysisValidationException("目标词块没有覆盖全部译文。");
                targetEnd = token.Span.End;
            }
            if (!IsWhitespace(document.TargetText.AsSpan(targetEnd)))
                throw new AnalysisValidationException("目标词块没有覆盖译文末尾。");
        }
        else if (!string.IsNullOrWhiteSpace(document.TargetText) && document.StageStatus.GetValueOrDefault(AnalysisStage.Alignment) != AnalysisStageStatus.Skipped)
        {
            throw new AnalysisValidationException("译文已存在，但没有目标词块。");
        }

        var tokensById = document.Tokens.ToDictionary(token => token.Id, StringComparer.Ordinal);
        var morphemeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisMorpheme morpheme in document.Morphemes)
        {
            if (string.IsNullOrWhiteSpace(morpheme.Id) || !morphemeIds.Add(morpheme.Id) ||
                !tokensById.TryGetValue(morpheme.ParentTokenId, out AnalysisToken? parent) ||
                string.IsNullOrWhiteSpace(morpheme.Form) || !AnalysisMorphemeMapping.Values.Contains(morpheme.Mapping))
                throw new AnalysisValidationException("词素结果引用了无效的词块或类型。");
            if (morpheme.Span is { } span)
            {
                if (span.Start < parent.Span.Start || span.End > parent.Span.End || span.End <= span.Start)
                    throw new AnalysisValidationException("词素位置超出了所属词块。");
                if (morpheme.Mapping == AnalysisMorphemeMapping.Exact &&
                    document.SourceText[span.Start..span.End] != morpheme.Form)
                    throw new AnalysisValidationException("词素的精确位置与原文不一致。");
            }
        }

        var groupIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisGroup group in document.Groups)
        {
            if (string.IsNullOrWhiteSpace(group.Id) || !groupIds.Add(group.Id) ||
                string.IsNullOrWhiteSpace(group.Kind) || group.TokenIds.Length == 0 ||
                group.TokenIds.Any(id => !tokensById.ContainsKey(id)))
                throw new AnalysisValidationException("词组结果引用了无效的词块。");
        }

        var candidateIds = new Dictionary<string, AnalysisDictionaryCandidate>(StringComparer.Ordinal);
        foreach (AnalysisDictionaryCandidate candidate in document.DictionaryCandidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Id) || candidateIds.ContainsKey(candidate.Id) ||
                string.IsNullOrWhiteSpace(candidate.ProviderId) || string.IsNullOrWhiteSpace(candidate.DictionaryVersion) ||
                string.IsNullOrWhiteSpace(candidate.EntryId) || string.IsNullOrWhiteSpace(candidate.SenseId) ||
                string.IsNullOrWhiteSpace(candidate.Lemma) || candidate.TokenIds.Length == 0 ||
                candidate.TokenIds.Any(id => !tokensById.ContainsKey(id)))
                throw new AnalysisValidationException("词典候选含有无效的来源或词块。");
            candidateIds.Add(candidate.Id, candidate);
        }
        var candidateSenses = document.DictionaryCandidates.Select(candidate => candidate.SenseId)
            .ToHashSet(StringComparer.Ordinal);

        var unitIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisLexicalUnit unit in document.LexicalUnits)
        {
            if (string.IsNullOrWhiteSpace(unit.Id) || !unitIds.Add(unit.Id) || unit.TokenIds.Length == 0 ||
                unit.TokenIds.Any(id => !tokensById.ContainsKey(id)) || string.IsNullOrWhiteSpace(unit.Lemma) ||
                !AnalysisLexicalState.Values.Contains(unit.State) ||
                unit.SelectedSenseIds.Any(id => !candidateSenses.Contains(id)))
                throw new AnalysisValidationException("词义结果引用了无效的词块或词典义项。");
            if (unit.State == AnalysisLexicalState.Matched && unit.SelectedSenseIds.Length == 0)
                throw new AnalysisValidationException("词义结果标为词典命中，却没有选择义项。");
            if (unit.State != AnalysisLexicalState.Matched && unit.SelectedSenseIds.Length > 0)
                throw new AnalysisValidationException("词义结果选择了词典义项，却没有标为命中。");
        }

        var dependencyWarnings = ValidateDependencies(document.Dependencies, document.Tokens);
        ValidateSemantics(document.SemanticFrames, document.SemanticRelations, document.RhetoricalDevices, document.Tokens);
        ValidateAlignments(document.TranslationAlignments, document.TargetTokens, document.Tokens);
        ValidateAlternatives(document.Alternatives, document.Tokens);

        foreach (AnalysisDiagnostic diagnostic in document.Diagnostics)
        {
            if (string.IsNullOrWhiteSpace(diagnostic.Code) || !AnalysisDiagnosticSeverity.Values.Contains(diagnostic.Severity) ||
                diagnostic.TokenIds.Any(id => !tokensById.ContainsKey(id)))
                throw new AnalysisValidationException("分析诊断含有无效的词块或级别。");
        }

        if (!AnalysisDictionaryStatus.Values.Contains(document.DictionaryStatus))
            throw new AnalysisValidationException("词典状态无法识别。");
        foreach (string stage in new[]
                 {
                     AnalysisStage.Morphology, AnalysisStage.Dictionary, AnalysisStage.Syntax,
                     AnalysisStage.Dependency, AnalysisStage.Semantics, AnalysisStage.Rhetoric, AnalysisStage.Alignment
                 })
        {
            if (!document.StageStatus.TryGetValue(stage, out string? status) || !AnalysisStageStatus.Values.Contains(status))
                throw new AnalysisValidationException("分析阶段状态无法识别。");
        }

        return [.. ValidateConstituents(document.Constituents, document.Tokens), .. dependencyWarnings];
    }

    public static IReadOnlyList<string> ValidateDependencies(AnalysisDependency[] dependencies,
        IReadOnlyList<AnalysisToken> tokens)
    {
        if (dependencies.Length == 0)
            return [];
        var tokenIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var headOf = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (AnalysisDependency dependency in dependencies)
        {
            if (string.IsNullOrWhiteSpace(dependency.HeadId) || string.IsNullOrWhiteSpace(dependency.DependentId) ||
                !tokenIds.Contains(dependency.HeadId) || !tokenIds.Contains(dependency.DependentId) ||
                dependency.HeadId == dependency.DependentId || string.IsNullOrWhiteSpace(dependency.Relation))
                throw new AnalysisValidationException("依存关系引用了无效的词块。");
            if (!headOf.TryAdd(dependency.DependentId, dependency.HeadId))
                throw new AnalysisValidationException("一个词块不能有多个依存头。");
        }

        foreach (string start in tokenIds)
        {
            string current = start;
            var path = new HashSet<string>(StringComparer.Ordinal);
            while (headOf.TryGetValue(current, out string? head))
            {
                if (!path.Add(current))
                    throw new AnalysisValidationException("依存关系存在循环。");
                current = head;
            }
        }

        var warnings = new List<string>();
        string[] roots = [.. tokenIds.Where(id => !headOf.ContainsKey(id))];
        if (roots.Length > 1)
            warnings.Add($"依存关系有 {roots.Length} 个根节点，可能不完整。");
        string[] uncovered = [.. roots.Skip(1)];
        if (uncovered.Length > 0)
            warnings.Add($"有 {uncovered.Length} 个词块没有依存头。");
        return warnings;
    }

    public static void ValidateSemantics(AnalysisSemanticFrame[] frames, AnalysisSemanticRelation[] relations,
        AnalysisRhetoricalDevice[] devices, IReadOnlyList<AnalysisToken> tokens)
    {
        var tokenIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var frameIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisSemanticFrame frame in frames)
        {
            if (string.IsNullOrWhiteSpace(frame.Id) || !frameIds.Add(frame.Id) ||
                frame.PredicateTokenIds.Length == 0 ||
                frame.PredicateTokenIds.Any(id => !tokenIds.Contains(id)))
                throw new AnalysisValidationException("语义框架引用了无效的词块。");
            foreach (AnalysisParticipant participant in frame.Participants)
            {
                if (string.IsNullOrWhiteSpace(participant.Role) ||
                    participant.TokenIds.Any(id => !tokenIds.Contains(id)) ||
                    (!participant.Implicit && participant.TokenIds.Length == 0))
                    throw new AnalysisValidationException("语义参与者缺少角色或词块。");
                if (participant.Implicit && participant.TokenIds.Length > 0)
                    throw new AnalysisValidationException("省略的语义参与者不能有原文位置。");
            }
        }
        foreach (AnalysisSemanticRelation relation in relations)
        {
            if (!frameIds.Contains(relation.FromFrameId) || !frameIds.Contains(relation.ToFrameId) ||
                string.IsNullOrWhiteSpace(relation.Type) ||
                relation.EvidenceTokenIds.Any(id => !tokenIds.Contains(id)))
                throw new AnalysisValidationException("语义关系引用了不存在的框架或词块。");
        }
        var deviceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisRhetoricalDevice device in devices)
        {
            if (string.IsNullOrWhiteSpace(device.Id) || !deviceIds.Add(device.Id) ||
                string.IsNullOrWhiteSpace(device.Type) || device.EvidenceTokenIds.Length == 0 ||
                device.EvidenceTokenIds.Any(id => !tokenIds.Contains(id)))
                throw new AnalysisValidationException("修辞分析缺少类型或原文证据。");
        }
    }

    public static void ValidateAlignments(AnalysisAlignment[] alignments, IReadOnlyList<AnalysisToken> targetTokens,
        IReadOnlyList<AnalysisToken> tokens)
    {
        var sourceIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var targetIds = targetTokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisAlignment alignment in alignments)
        {
            if (string.IsNullOrWhiteSpace(alignment.Id) || !ids.Add(alignment.Id) ||
                !AnalysisAlignmentType.Values.Contains(alignment.Type) ||
                (alignment.SourceTokenIds.Length == 0 && alignment.TargetTokenIds.Length == 0) ||
                alignment.SourceTokenIds.Any(id => !sourceIds.Contains(id)) ||
                alignment.TargetTokenIds.Any(id => !targetIds.Contains(id)))
                throw new AnalysisValidationException("对齐结果引用了无效的词块或类型。");
        }
    }

    public static void ValidateAlternatives(AnalysisAlternative[] alternatives, IReadOnlyList<AnalysisToken> tokens)
    {
        var tokenIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisAlternative alternative in alternatives)
        {
            if (string.IsNullOrWhiteSpace(alternative.Id) || !ids.Add(alternative.Id) ||
                alternative.Description.Length == 0 ||
                alternative.EvidenceTokenIds.Any(id => !tokenIds.Contains(id)))
                throw new AnalysisValidationException("候选解析缺少说明或引用了无效的词块。");
        }
    }

    public static (AnalysisConstituent[] Constituents, IReadOnlyList<string> Warnings) NormalizeConstituents(
        AnalysisConstituent[] constituents)
    {
        var warnings = new List<string>();
        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        var normalized = new List<AnalysisConstituent>(constituents.Length);
        foreach (AnalysisConstituent constituent in constituents)
        {
            var children = new List<string>(constituent.ChildIds.Length);
            foreach (string childId in constituent.ChildIds.Distinct(StringComparer.Ordinal))
            {
                if (parent.TryGetValue(childId, out string? other) && other != constituent.Id)
                {
                    warnings.Add($"子节点 {childId} 同时归属于 {other} 和 {constituent.Id}，已保留前者。");
                    continue;
                }
                parent[childId] = constituent.Id;
                children.Add(childId);
            }
            normalized.Add(constituent with { ChildIds = [.. children] });
        }
        return ([.. normalized], warnings);
    }

    public static IReadOnlyList<string> ValidateConstituents(AnalysisConstituent[] constituents,
        IReadOnlyList<AnalysisToken> tokens)
    {
        if (constituents.Length == 0)
            return [];
        var tokenIds = tokens.Select(token => token.Id).ToHashSet(StringComparer.Ordinal);
        var byId = new Dictionary<string, AnalysisConstituent>(StringComparer.Ordinal);
        foreach (AnalysisConstituent constituent in constituents)
        {
            if (string.IsNullOrWhiteSpace(constituent.Id) || byId.ContainsKey(constituent.Id) ||
                string.IsNullOrWhiteSpace(constituent.Category) ||
                constituent.TokenIds.Any(id => !tokenIds.Contains(id)) ||
                constituent.ChildIds.Distinct(StringComparer.Ordinal).Count() != constituent.ChildIds.Length)
                throw new AnalysisValidationException("成分树含有无效的节点或词块。");
            byId.Add(constituent.Id, constituent);
        }

        var parent = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (AnalysisConstituent constituent in constituents)
        {
            foreach (string childId in constituent.ChildIds)
            {
                if (!byId.ContainsKey(childId))
                    throw new AnalysisValidationException("成分树引用了不存在的子节点。");
                if (parent.TryGetValue(childId, out string? prior) && prior != constituent.Id)
                    throw new AnalysisValidationException("成分树的子节点有多个父节点。");
                parent[childId] = constituent.Id;
            }
        }

        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        var sets = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        HashSet<string> Collect(string id)
        {
            if (sets.TryGetValue(id, out HashSet<string>? cached))
                return cached;
            if (state.TryGetValue(id, out int visit) && visit == 1)
                throw new AnalysisValidationException("成分树存在循环引用。");
            state[id] = 1;
            var set = new HashSet<string>(byId[id].TokenIds, StringComparer.Ordinal);
            foreach (string childId in byId[id].ChildIds)
            {
                HashSet<string> child = Collect(childId);
                if (!set.IsSupersetOf(child))
                    throw new AnalysisValidationException("子成分的词块没有包含在父成分中。");
                set.UnionWith(child);
            }
            state[id] = 2;
            sets[id] = set;
            return set;
        }

        foreach (string id in byId.Keys)
            Collect(id);

        var roots = byId.Values.Where(item => !parent.ContainsKey(item.Id)).ToArray();
        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnalysisConstituent root in roots)
            foreach (string id in sets[root.Id])
                if (!covered.Add(id))
                    throw new AnalysisValidationException("成分树的不同根节点覆盖了同一个词块。");

        var warnings = new List<string>();
        string[] missing = [.. tokenIds.Where(id => !covered.Contains(id))];
        if (missing.Length > 0)
            warnings.Add($"有 {missing.Length} 个词块没有归入成分树。");
        return warnings;
    }

    public static AnalysisMorpheme[] NormalizeMorphemes(IReadOnlyList<AnalysisToken> tokens,
        IReadOnlyList<AnalysisMorpheme> morphemes)
    {
        var tokensById = tokens.ToDictionary(token => token.Id, StringComparer.Ordinal);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<AnalysisMorpheme>(morphemes.Count);
        foreach (AnalysisMorpheme morpheme in morphemes)
        {
            if (!tokensById.TryGetValue(morpheme.ParentTokenId, out AnalysisToken? parent) ||
                !ids.Add(morpheme.Id) || string.IsNullOrWhiteSpace(morpheme.Form))
                throw new AnalysisValidationException("模型返回了无效的词素。");
            string mapping = AnalysisMorphemeMapping.Values.Contains(morpheme.Mapping)
                ? morpheme.Mapping : AnalysisMorphemeMapping.Unknown;
            AnalysisSpan? span = morpheme.Span;
            if (mapping == AnalysisMorphemeMapping.Exact && span is null)
            {
                int offset = parent.Surface.IndexOf(morpheme.Form, StringComparison.Ordinal);
                if (offset >= 0)
                    span = new AnalysisSpan(parent.Span.Start + offset, parent.Span.Start + offset + morpheme.Form.Length);
                else
                    mapping = AnalysisMorphemeMapping.Unknown;
            }
            result.Add(morpheme with { Mapping = mapping, Span = span });
        }
        return [.. result];
    }

    private static bool IsWhitespace(ReadOnlySpan<char> span)
    {
        foreach (char character in span)
            if (!char.IsWhiteSpace(character))
                return false;
        return true;
    }
}
