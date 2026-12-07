using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Analysis;

public enum AnalysisLanguage
{
    Chinese,
    Japanese,
    English,
    Korean
}

public static class AnalysisLanguages
{
    public static string Code(this AnalysisLanguage language) => language switch
    {
        AnalysisLanguage.Chinese => "zh",
        AnalysisLanguage.Japanese => "ja",
        AnalysisLanguage.English => "en",
        AnalysisLanguage.Korean => "ko",
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    public static string DisplayName(this AnalysisLanguage language) => language switch
    {
        AnalysisLanguage.Chinese => "中文",
        AnalysisLanguage.Japanese => "日文",
        AnalysisLanguage.English => "英文",
        AnalysisLanguage.Korean => "韩文",
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    public static DictionaryLanguage ToDictionaryLanguage(this AnalysisLanguage language) => language switch
    {
        AnalysisLanguage.Chinese => DictionaryLanguage.Chinese,
        AnalysisLanguage.Japanese => DictionaryLanguage.Japanese,
        AnalysisLanguage.English => DictionaryLanguage.English,
        AnalysisLanguage.Korean => DictionaryLanguage.Korean,
        _ => throw new ArgumentOutOfRangeException(nameof(language))
    };

    public static AnalysisLanguage FromCode(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "zh" => AnalysisLanguage.Chinese,
        "ja" => AnalysisLanguage.Japanese,
        "en" => AnalysisLanguage.English,
        "ko" => AnalysisLanguage.Korean,
        _ => AnalysisLanguage.Chinese
    };

    public static AnalysisLanguage Detect(string text, bool koreanPreferred = false)
    {
        IReadOnlyList<DictionaryLanguage> detected = DictionaryLookup.DetectLanguages(text);
        if (detected.Contains(DictionaryLanguage.Korean))
            return AnalysisLanguage.Korean;
        if (detected.Contains(DictionaryLanguage.Japanese) && !detected.Contains(DictionaryLanguage.Chinese))
            return AnalysisLanguage.Japanese;
        if (detected.Contains(DictionaryLanguage.Chinese))
            return AnalysisLanguage.Chinese;
        if (detected.Contains(DictionaryLanguage.English))
            return AnalysisLanguage.English;
        return koreanPreferred ? AnalysisLanguage.Korean : AnalysisLanguage.Chinese;
    }
}
