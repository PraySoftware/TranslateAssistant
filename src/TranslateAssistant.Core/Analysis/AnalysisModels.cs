using System.Text.Json.Serialization;

namespace TranslateAssistant.Core.Analysis;

public static class AnalysisStage
{
    public const string Morphology = "morphology";
    public const string Dictionary = "dictionary";
    public const string Syntax = "syntax";
    public const string Dependency = "dependency";
    public const string Semantics = "semantics";
    public const string Rhetoric = "rhetoric";
    public const string Alignment = "alignment";
}

public static class AnalysisStageStatus
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Complete = "complete";
    public const string Partial = "partial";
    public const string Error = "error";
    public const string Skipped = "skipped";

    public static readonly IReadOnlySet<string> Values =
        new HashSet<string>(StringComparer.Ordinal) { Pending, Running, Complete, Partial, Error, Skipped };
}

public static class AnalysisDictionaryStatus
{
    public const string NotQueried = "not_queried";
    public const string Matched = "matched";
    public const string NotFound = "not_found";
    public const string Unsupported = "unsupported";
    public const string Error = "error";
    public const string Partial = "partial";

    public static readonly IReadOnlySet<string> Values = new HashSet<string>(StringComparer.Ordinal)
    {
        NotQueried, Matched, NotFound, Unsupported, Error, Partial
    };
}

public static class AnalysisMorphemeMapping
{
    public const string Exact = "exact";
    public const string Shared = "shared";
    public const string Abstract = "abstract";
    public const string Unknown = "unknown";

    public static readonly IReadOnlySet<string> Values =
        new HashSet<string>(StringComparer.Ordinal) { Exact, Shared, Abstract, Unknown };
}

public static class AnalysisLexicalState
{
    public const string Matched = "matched";
    public const string Inferred = "inferred";
    public const string Ambiguous = "ambiguous";
    public const string Unresolved = "unresolved";

    public static readonly IReadOnlySet<string> Values =
        new HashSet<string>(StringComparer.Ordinal) { Matched, Inferred, Ambiguous, Unresolved };
}

public static class AnalysisDiagnosticSeverity
{
    public const string Info = "info";
    public const string Warning = "warning";
    public const string Error = "error";

    public static readonly IReadOnlySet<string> Values =
        new HashSet<string>(StringComparer.Ordinal) { Info, Warning, Error };
}

public static class AnalysisUpos
{
    private static readonly IReadOnlySet<string> Values = new HashSet<string>(StringComparer.Ordinal)
    {
        "ADJ", "ADP", "ADV", "AUX", "CCONJ", "DET", "INTJ", "NOUN", "NUM", "PART", "PRON", "PROPN",
        "PUNCT", "SCONJ", "SYM", "VERB", "X"
    };

    public static bool IsValid(string? value) => value is not null && Values.Contains(value);

    public static string Normalize(string? value) =>
        value is not null && Values.Contains(value.Trim().ToUpperInvariant()) ? value.Trim().ToUpperInvariant() : "X";
}

public sealed record AnalysisSpan(int Start, int End);

public sealed record AnalysisSegmentProposal(string Surface, string? Lemma, string? Upos, string? Xpos,
    Dictionary<string, string>? Features);

public sealed record AnalysisToken(string Id, string Surface, AnalysisSpan Span, string Lemma, string Upos,
    string? Xpos, Dictionary<string, string> Features);

public sealed record AnalysisMorpheme(string Id, string ParentTokenId, string Form, string Kind, string Mapping,
    AnalysisSpan? Span, string Meaning)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LexicalForm { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOov { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RawScore { get; init; }
}

public sealed record AnalysisGroup(string Id, string Kind, string[] TokenIds, string Label);

public sealed record AnalysisGrammarPattern(string Id, string Pattern, string Category, string[] TokenIds,
    string[] MorphemeIds, string Description);

public sealed record AnalysisOcrSuggestion(string Original, string Suggested, string Reason, string EvidenceSource = "AI");

public sealed record AnalysisLexicalUnit(string Id, string[] TokenIds, string Lemma, string Type,
    string ContextualMeaning, string[] SelectedSenseIds, string State, string Rationale)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TermConceptId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EvidenceSource { get; init; }
}

public sealed record AnalysisDictionaryCandidate(string Id, string[] TokenIds, string ProviderId,
    string DictionaryVersion, string EntryId, string SenseId, string Lemma, string? Pos, string Reading, string Gloss,
    string MeaningLanguage, string SourceName, string License, string SourceLocator);

public sealed record AnalysisConstituent(string Id, string Category, string Function, string[] TokenIds,
    string[] ChildIds, string Description);

public sealed record AnalysisDependency(string HeadId, string DependentId, string Relation, string Explanation);

public sealed record AnalysisParticipant(string Role, string[] TokenIds, bool Implicit, string Description);

public sealed record AnalysisSemanticFrame(string Id, string[] PredicateTokenIds, AnalysisParticipant[] Participants,
    string Description);

public sealed record AnalysisSemanticRelation(string FromFrameId, string ToFrameId, string Type, string[] EvidenceTokenIds,
    string Description);

public sealed record AnalysisRhetoricalDevice(string Id, string Type, string[] EvidenceTokenIds, string Description,
    string TranslationImpact);

public sealed record AnalysisAlignment(string Id, string[] SourceTokenIds, string[] TargetTokenIds, string Type,
    string Description)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TermConceptId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TermLabel { get; init; }
}

public sealed record AnalysisAlternative(string Id, string[] EvidenceTokenIds, string Description,
    string TranslationImpact);

public sealed record AnalysisSyntaxTree(string Label, AnalysisConstituent[] Constituents,
    AnalysisDependency[] Dependencies);

public static class AnalysisAlignmentType
{
    public const string Equivalent = "equivalent";
    public const string Explicitation = "explicitation";
    public const string Omission = "omission";
    public const string Addition = "addition";
    public const string StructuralShift = "structural_shift";
    public const string PunctuationAdjustment = "punctuation_adjustment";
    public const string Uncertain = "uncertain";

    public static readonly IReadOnlySet<string> Values = new HashSet<string>(StringComparer.Ordinal)
    {
        Equivalent, Explicitation, Omission, Addition, StructuralShift, PunctuationAdjustment, Uncertain
    };
}

public sealed record AnalysisDiagnostic(string Code, string Severity, string[] TokenIds, string Message);

public sealed record AnalysisDocument(
    string SchemaVersion,
    AnalysisLanguage Language,
    string TargetLanguage,
    string SourceText,
    string? TargetText,
    string[] ContextBefore,
    string[] ContextAfter,
    Dictionary<string, string> StageStatus,
    string DictionaryStatus,
    AnalysisToken[] Tokens,
    AnalysisToken[] TargetTokens,
    AnalysisMorpheme[] Morphemes,
    AnalysisGroup[] Groups,
    AnalysisLexicalUnit[] LexicalUnits,
    AnalysisDictionaryCandidate[] DictionaryCandidates,
    AnalysisConstituent[] Constituents,
    AnalysisDependency[] Dependencies,
    AnalysisSemanticFrame[] SemanticFrames,
    AnalysisSemanticRelation[] SemanticRelations,
    AnalysisRhetoricalDevice[] RhetoricalDevices,
    AnalysisAlignment[] TranslationAlignments,
    AnalysisAlternative[] Alternatives,
    AnalysisDiagnostic[] Diagnostics,
    string Model,
    string PromptVersion,
    string DictionaryVersion,
    DateTimeOffset CreatedAt)
{
    public AnalysisGrammarPattern[] GrammarPatterns { get; init; } = [];
    public AnalysisOcrSuggestion[] OcrSuggestions { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LocalNlpVersion { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LocalNlpScore { get; init; }
}

public sealed record AnalysisTermHint(string ConceptId, string SourceForm, string? PreferredTranslation,
    string Category, bool IsLocked, string? Definition = null, IReadOnlyList<string>? Aliases = null);

public sealed record AnalysisRequest(
    string SentenceId,
    AnalysisLanguage Language,
    string TargetLanguage,
    string SourceText,
    string? TargetText,
    string[] ContextBefore,
    string[] ContextAfter,
    IReadOnlyDictionary<string, string>? LockedSenses = null,
    AnalysisDocument? PreviousDocument = null)
{
    public bool Refresh { get; init; }
    public IReadOnlyList<AnalysisTermHint> ProjectTerms { get; init; } = [];
    public IReadOnlyList<string> KiwiUserWords { get; init; } = [];
}

public sealed record AnalysisOutcome(AnalysisDocument Document, bool FromCache);

public sealed record AnalysisProgress(string Stage, string Message);

public sealed class AnalysisException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class AnalysisDictionaryUnavailableException(string message, Exception? inner = null)
    : Exception(message, inner);
