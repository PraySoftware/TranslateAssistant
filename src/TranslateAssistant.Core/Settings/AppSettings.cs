using System.Collections.ObjectModel;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Settings;

public enum AppAppearance { System, Light, Dark }
public enum PaperAppearance { Original, Sepia, Dimmed, Night }
public enum InterfaceLanguage { Chinese, Japanese, Korean, English, System }

public sealed record AppSettings
{
    internal static readonly IReadOnlyDictionary<string, string> EmptyShortcuts =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(StringComparer.Ordinal));
    public int PageOcrDpi { get; init; } = 300;
    public int SelectionOcrDpi { get; init; } = 600;
    public bool CompareWithSurya { get; init; }
    public bool UseGpuAcceleration { get; init; }
    public bool KoreanOcr { get; init; }
    public string? OcrDataDirectory { get; init; }
    public bool UseDefaultOcrStorage { get; init; }
    public DictionaryLanguage DictionaryLanguage { get; init; } = DictionaryLanguage.Auto;
    public AppAppearance Appearance { get; init; }
    public bool ReduceMotion { get; init; }
    public PaperAppearance PaperAppearance { get; init; }
    public bool PreservePdfImagesInNightPaper { get; init; } = true;
    public double InspectorWidth { get; init; } = 356;
    public bool AutoAdvanceAfterConfirmTranslation { get; init; }
    public bool WheelPageTurn { get; init; } = true;
    public InterfaceLanguage UiLanguage { get; init; }
    public bool FitPageOnOpen { get; init; } = true;
    public bool ShowInspectorOnOpen { get; init; } = true;
    public string PaletteName { get; init; } = "default";
    public Dictionary<string, string>? PaletteColors { get; init; }
    public Dictionary<string, Dictionary<string, string>>? CustomPalettes { get; init; }
    public WordOptions Word { get; init; } = new();
    public bool WordRuler { get; init; } = true;
    public bool WordGrid { get; init; }
    public bool WordMarks { get; init; }
    public bool WordNavigation { get; init; }
    public bool WordHorizontal { get; init; }
    public bool WordSpell { get; init; }
    public bool WordGrammar { get; init; }
    public bool WordStyle { get; init; }
    public bool WordOutlineOnOpen { get; init; }
    public bool WordFitWidth { get; init; } = true;
    public bool ShowOcrBounds { get; init; }
    public bool ShowHoverTranslation { get; init; }
    public IReadOnlyDictionary<string, string> Shortcuts { get; init; } = EmptyShortcuts;
    public string AssistantTargetLanguage { get; init; } = AssistantDefaults.TargetLanguage;
    public string AssistantReviewInstructions { get; init; } = AssistantDefaults.ReviewInstructions;
    public string AssistantTranslationInstructions { get; init; } = AssistantDefaults.TranslationInstructions;
    public AssistantThinkingEffort TerminologyThinkingEffort { get; init; } = AssistantDefaults.ThinkingEffort;
    public AssistantThinkingEffort AssistantReviewThinkingEffort { get; init; } = AssistantDefaults.ThinkingEffort;
    public AssistantThinkingEffort AssistantTranslationThinkingEffort { get; init; } = AssistantDefaults.ThinkingEffort;
    public bool UseGlossaryInTranslation { get; init; } = true;
    public bool UseGlossaryInAnalysis { get; init; } = true;
    public bool CheckUpdatesOnStartup { get; init; } = true;

    public AssistantThinkingEffort ThinkingEffortFor(AssistantTask task) => task switch
    {
        AssistantTask.OcrReview => AssistantReviewThinkingEffort,
        AssistantTask.Translation or AssistantTask.Polish => AssistantTranslationThinkingEffort,
        _ => AssistantThinkingEffort.Off
    };
}
