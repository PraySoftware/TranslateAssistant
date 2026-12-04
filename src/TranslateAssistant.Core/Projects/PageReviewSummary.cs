namespace TranslateAssistant.Core.Projects;

public readonly record struct PageReviewSummary(bool Recognized, int NeedsCorrection, int NeedsConfirmation,
    int Untranslated, int Notes, int InkAnnotations);
