using System.Text.Json.Serialization;

namespace TranslateAssistant.Core.Terminology;

public enum TermKind
{
    Person,
    Place,
    Organization,
    Item,
    Species,
    WorldConcept,
    RoleTitle,
    Ability,
    FixedExpression,
    ControlledVocabulary,
    Other
}

public enum TermStatus
{
    Candidate,
    Accepted,
    Rejected,
    NeedsContext,
    Locked,
    Deprecated
}

public enum TermScopeMode
{
    CurrentPageAndPrevious,
    CurrentPage,
    EntireProject
}

public sealed record TermForm(
    string Language,
    string Surface,
    string? Lemma = null,
    string? NativePos = null,
    string? Upos = null,
    string[]? Aliases = null,
    string[]? Variants = null)
{
    public string[] SafeAliases => Aliases ?? [];
    public string[] SafeVariants => Variants ?? [];
}

public sealed record TermLabel(
    string Language,
    string PreferredLabel,
    string[]? AlternativeLabels = null,
    bool IsLocked = false,
    string? Scope = null,
    string? Notes = null)
{
    public string[] SafeAlternatives => AlternativeLabels ?? [];
}

public sealed record TermOccurrence(
    int Page,
    string SentenceId,
    string Excerpt,
    string? TranslationExcerpt = null);

public sealed record TermEvidence(
    string Source,
    string Summary,
    string? Detail = null);

public sealed record TermReview(
    TermStatus Status,
    DateTimeOffset ReviewedAt,
    string? Note = null);

public sealed record GlossaryRule(
    string Scope = "entire_project",
    string? StyleNote = null,
    bool SyncToKiwiUserDict = false);

public sealed record TermConcept(
    string Id,
    TermKind Kind,
    TermStatus Status,
    TermForm PrimaryForm,
    TermLabel[] Labels,
    TermOccurrence[] Occurrences,
    TermEvidence[] Evidence,
    TermReview[] Reviews,
    GlossaryRule Rule,
    string Definition,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    public bool IsConfirmed => Status is TermStatus.Accepted or TermStatus.Locked;

    public string? PreferredTranslation(string targetLanguageCode) =>
        Labels.FirstOrDefault(label => string.Equals(label.Language, targetLanguageCode, StringComparison.OrdinalIgnoreCase))?.PreferredLabel
        ?? Labels.FirstOrDefault()?.PreferredLabel;

    public TermOccurrence[] VisibleOccurrences(int? maxPage) =>
        maxPage is not { } limit
            ? Occurrences
            : [.. Occurrences.Where(item => item.Page <= limit)];

    public bool IsVisibleAt(int? maxPage) =>
        maxPage is not { } limit
        || Occurrences.Length == 0
        || Occurrences.Any(item => item.Page <= limit);
}

public sealed record TerminologyExportBundle(
    string SchemaVersion,
    string ProjectName,
    DateTimeOffset ExportedAt,
    TermConcept[] Entries);

public static class TermDisplay
{
    public static string KindLabel(TermKind kind) => kind switch
    {
        TermKind.Person => "人物",
        TermKind.Place => "地点",
        TermKind.Organization => "组织",
        TermKind.Item => "物品 / 道具",
        TermKind.Species => "种族",
        TermKind.WorldConcept => "世界观概念",
        TermKind.RoleTitle => "身份 / 称号",
        TermKind.Ability => "能力 / 技能",
        TermKind.FixedExpression => "固定表达",
        TermKind.ControlledVocabulary => "受控词汇",
        _ => "其他"
    };

    public static string StatusLabel(TermStatus status) => status switch
    {
        TermStatus.Candidate => "待审核",
        TermStatus.Accepted => "已确认",
        TermStatus.Locked => "已锁定",
        TermStatus.NeedsContext => "需上下文",
        TermStatus.Rejected => "已排除",
        TermStatus.Deprecated => "已弃用",
        _ => "待审核"
    };
}
