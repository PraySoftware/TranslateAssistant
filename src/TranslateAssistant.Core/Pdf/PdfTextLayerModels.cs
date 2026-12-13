using System.Text;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Pdf;

public readonly record struct PdfCharacterBox(Rune Character, PageRect Bounds);

public sealed record PdfTextLayerAssessment(
    bool HasUsableText,
    int CharacterCount,
    double InvalidRatio,
    string? Reason = null);

public sealed record PdfTextLayerExtraction(
    PageOcr PageOcr,
    PdfTextLayerAssessment Assessment);
