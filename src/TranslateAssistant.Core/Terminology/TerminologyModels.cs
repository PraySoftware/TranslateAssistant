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
    string? TranslationExcerpt = null)
{
    // UTF-16 offsets into the original sentence. Older, sentence-only evidence has no offset.
    public int? Start { get; init; }
    public string? Surface { get; init; }
    public string? NativePos { get; init; }
    public string? Basis { get; init; }
}

public sealed record TermAssessment(double Validity, double Identity, double Matching, string SemanticRole);

public sealed record TermEvidence(
    string Source,
    string Summary,
    string? Detail = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TermAssessment? Assessment { get; init; }
}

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
    public double? Confidence { get; init; }
    [JsonIgnore]
    public string CanonicalName => KoreanTerms.Canonical(PrimaryForm);
    internal bool IsUnreviewedScan => Status == TermStatus.Candidate && Reviews.Length == 0 &&
        Labels.Length == 0 && CustomKind == null && Definition.Length == 0 &&
        Evidence.Length > 0 && Evidence.All(e => e.Source is "Scanner" or "Rule");

    public int Frequency => Occurrences.Length;
    public int ContextSampleCount => Occurrences.Count(o => o.Excerpt.Length != 0);

    public bool IsConfirmed => Status is TermStatus.Accepted or TermStatus.Locked;

    // Older readers still see Other when the project uses a custom category.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CustomKind { get; init; }

    [JsonIgnore]
    public string Category => string.IsNullOrWhiteSpace(CustomKind) ? TermDisplay.KindLabel(Kind) : CustomKind;

    public string? PreferredTranslation(string targetLanguageCode) =>
        Labels.FirstOrDefault(label => string.Equals(label.Language, targetLanguageCode, StringComparison.OrdinalIgnoreCase))?.PreferredLabel;

    public TermLabel[] EditLabels(IReadOnlyDictionary<string, string> edits, TermStatus status)
    {
        var result = Labels.ToList();
        foreach (var (language, value) in edits)
        {
            int index = result.FindIndex(label => label.Language.Equals(language, StringComparison.OrdinalIgnoreCase));
            string text = value.Trim();
            if (text.Length == 0)
                result.RemoveAll(label => label.Language.Equals(language, StringComparison.OrdinalIgnoreCase));
            else if (index < 0)
                result.Add(new TermLabel(language, text));
            else
                result[index] = result[index] with { PreferredLabel = text };
        }
        return [.. result.Select(label => label with { IsLocked = status == TermStatus.Locked })];
    }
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
