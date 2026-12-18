using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Assistant;

public sealed record BatchContextLine(
    string SentenceId,
    int Page,
    string Original,
    string? Translation = null);

public sealed record BatchTranslationItem(
    SentenceOutlineEntry Entry,
    int Page,
    string SourceText,
    IReadOnlyList<AssistantContextLine> Context,
    IReadOnlyList<AssistantGlossaryTerm> Glossary)
{
    public IReadOnlyList<BatchContextLine> PrecedingContext { get; init; } = [];
    public IReadOnlyList<BatchContextLine> FollowingContext { get; init; } = [];
}

public sealed record BatchTranslationRequest(
    string TargetLanguage,
    string Instructions,
    AssistantThinkingEffort ThinkingEffort,
    bool UseGlossary = true,
    IReadOnlySet<int>? Pages = null,
    bool IncludeUnconfirmedOriginals = false,
    bool OverwriteExistingDrafts = false);

public sealed record BatchTranslationProgress(
    int Completed,
    int Total,
    int Succeeded,
    int Failed,
    int CurrentPage,
    string? LastMessage = null);

public sealed record BatchTranslationSummary(
    int Total,
    int Succeeded,
    int Failed,
    bool Canceled,
    string? FirstError = null);
