using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public enum TranslationExportFormat
{
    PlainText,
    BilingualText,
    BilingualMarkdown,
    TranslationMarkdown
}

public sealed record ExportedSentence(
    int Page,
    int Order,
    string SentenceId,
    string SourceText,
    string TranslationText,
    bool OriginalConfirmed,
    bool HasTranslation,
    IReadOnlyList<string> Tags);

public sealed record TranslationExportOptions(
    TranslationExportFormat Format = TranslationExportFormat.PlainText,
    IReadOnlySet<int>? Pages = null,
    bool IncludePageHeadings = false,
    bool OnlyConfirmedTranslations = true);

public enum SearchField
{
    Original,
    Translation,
    Both
}

public sealed record ProjectSearchQuery(
    string Pattern,
    SearchField Field = SearchField.Both,
    bool CaseSensitive = false,
    bool UseRegex = false,
    IReadOnlySet<int>? Pages = null);

public readonly record struct TextMatchSpan(int Start, int Length);

public sealed record ProjectSearchHit(
    int Page,
    string SentenceId,
    SearchField Field,
    string Text,
    IReadOnlyList<TextMatchSpan> Matches,
    SentenceOutlineEntry Entry);

public sealed record ProjectReplaceResult(
    int ReplacedSentences,
    int ReplacedOccurrences);

public enum QaSeverity
{
    Warning,
    Error
}

public enum QaRuleKind
{
    MissingLockedTerm,
    EmptyTranslation,
    UnresolvedOcrDiscrepancy,
    MissingNumber,
    UnbalancedBrackets
}

public sealed record QaIssue(
    QaRuleKind Rule,
    QaSeverity Severity,
    int Page,
    string SentenceId,
    string Summary,
    string Detail,
    SentenceOutlineEntry Entry);

public sealed record QaOptions(
    string? TargetLanguageCode = null,
    bool CheckLockedTerms = true,
    bool CheckEmptyTranslations = true,
    bool CheckOcrDiscrepancies = true,
    bool CheckNumbers = true,
    bool CheckBrackets = true,
    IReadOnlySet<int>? Pages = null)
{
    public Func<FormattableString, string> Format { get; init; } = static message => message.ToString();
}
