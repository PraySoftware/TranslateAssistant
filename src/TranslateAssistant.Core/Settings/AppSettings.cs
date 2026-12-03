using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Settings;

public sealed record AppSettings
{
    public int PageOcrDpi { get; init; } = 300;
    public int SelectionOcrDpi { get; init; } = 600;
    public bool CompareWithSurya { get; init; }
    public DictionaryLanguage DictionaryLanguage { get; init; } = DictionaryLanguage.Auto;
    public bool FitPageOnOpen { get; init; } = true;
    public bool ShowInspectorOnOpen { get; init; } = true;
}
