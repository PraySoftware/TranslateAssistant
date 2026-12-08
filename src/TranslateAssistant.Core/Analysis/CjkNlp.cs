namespace TranslateAssistant.Core.Analysis;

/// <summary>Optional local tokenizer for Chinese, Japanese and Korean.</summary>
public interface ICjkNlpSegmenter
{
    string Version { get; }

    Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
        IProgress<string>? progress, CancellationToken token);
}

public sealed record CjkNlpResult(AnalysisToken[] Tokens, AnalysisMorpheme[] Morphemes, string Version, double? Score = null);
