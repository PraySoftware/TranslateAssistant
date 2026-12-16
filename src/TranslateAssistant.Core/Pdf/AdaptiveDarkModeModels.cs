namespace TranslateAssistant.Core.Pdf;

public enum ContentRegionKind
{
    Background,
    Text,
    Graphics,
    Photo
}

public sealed record AdaptiveDarkModeOptions(
    bool ProtectPhotos = true,
    int AnalysisMaxDimension = 288,
    double DarkPaperLightness = 0.24,
    double DarkInkLightness = 0.87,
    double InversionGamma = 1.15,
    double PhotoHighlightScale = 0.78,
    double PhotoBaseLift = 0.04,
    double PhotoGamma = 1.08,
    int GuidedFilterRadius = 4,
    double GuidedFilterEpsilon = 0.01);

public sealed record AdaptiveDarkAnalysis(
    int Width,
    int Height,
    double BackgroundLightness,
    ContentRegionKind[] RegionMap,
    float[] PhotoConfidence,
    float[] GraphicsConfidence);
