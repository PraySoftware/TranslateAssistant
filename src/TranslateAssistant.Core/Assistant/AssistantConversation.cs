using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Assistant;

public enum AssistantTask { OcrReview, Translation, Chat, Agent, Polish }
public enum AssistantThinkingEffort { Off, Low, High, Max }

public static class AssistantDefaults
{
    public const AssistantThinkingEffort ThinkingEffort = AssistantThinkingEffort.High;
    public const string TargetLanguage = "简体中文";
    public const string ReviewInstructions = "你负责校对 OCR。以选区图像为准，比较 PaddleOCR 和 Surya，保持原语言和标点。给出最可能的正确原文与中文理由，指出看不清的字，不要凭空补写。";
    public const string TranslationInstructions = "给出忠于原文且措辞有区别的完整译文，分别用中文解释语气、用词或适用场景。";
    public const string ChatInstructions = "你是翻译和校对助手。按用户的要求回答，可讨论选中的参考句、术语或翻译风格。";
}

public sealed record AssistantOption(string Text, string Explanation);
public sealed record AssistantReply(string Answer, IReadOnlyList<AssistantOption> Options);
public sealed record AssistantTurn(string Question, AssistantReply Reply)
{
    public string? ProviderLabel { get; init; }
    public IReadOnlyList<string>? Attachments { get; init; }
    public AgentAccess? Access { get; init; }
    public int? AgentScopePage { get; init; }
}
public sealed record AssistantImage(int Page, byte[] Png);
public sealed record AssistantContextLine(int Page, string Text);
public sealed record AssistantGlossaryTerm(string Source, string Translation, string Kind, bool Locked,
    string? Note = null, IReadOnlyList<string>? Aliases = null);

public sealed record AssistantConversation(Guid Id, string SentenceId, AssistantTask Task, string Source,
    string Paddle, string Surya, string TargetLanguage, string Instructions,
    IReadOnlyList<SentenceLocation> ImageLocations, IReadOnlyList<AssistantTurn> Turns, DateTimeOffset UpdatedAt)
{
    public IReadOnlyList<AssistantContextLine> Context { get; init; } = [];
    public IReadOnlyList<AssistantGlossaryTerm> Glossary { get; init; } = [];
    public bool UseGlossary { get; init; } = true;

    public static AssistantConversation Start(string sentenceId, AssistantTask task, string source, string paddle, string surya,
        string targetLanguage, string instructions, IReadOnlyList<SentenceLocation> imageLocations) =>
        new(Guid.NewGuid(), sentenceId, task, source, paddle, surya, targetLanguage, instructions, imageLocations, [], DateTimeOffset.UtcNow);
}
