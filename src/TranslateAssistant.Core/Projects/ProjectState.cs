using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Projects;

public sealed record TextAnnotation(Guid Id, PagePoint Anchor, string Text);

public sealed record InkAnnotation(Guid Id, PagePoint[] Points, double Width = .0034)
{
    public const double DefaultWidth = .0034;
}

public sealed record PageAnnotations(TextAnnotation[] Text, InkAnnotation[] Ink)
{
    public static PageAnnotations Empty { get; } = new([], []);
}

public sealed record ProjectState(string OriginalName, int CurrentPage, double Zoom, bool FitToWindow, int Dpi,
    Dictionary<int, PageOcr> Ocr, Dictionary<int, PageAnnotations> Annotations)
{
    public const double MinZoom = .15;
    public const double MaxZoom = 8;

    public static ProjectState Create(string originalName) => new(originalName, 0, 1, true, 300, [], []);

    public ProjectState Snapshot() => this with { Ocr = new(Ocr), Annotations = new(Annotations) };

    public void Validate(int pageCount)
    {
        if (string.IsNullOrWhiteSpace(OriginalName) || !ValidPage(CurrentPage) || !double.IsFinite(Zoom) ||
            Zoom < MinZoom || Zoom > MaxZoom || Dpi is not (300 or 600) ||
            Ocr.Keys.Any(page => !ValidPage(page)) || Annotations.Keys.Any(page => !ValidPage(page)))
            throw new InvalidDataException("工程中的页码、缩放或识别设置无效。");

        foreach (PageAnnotations page in Annotations.Values)
        {
            if (page is null || page.Text.Any(text => text is null || !ValidPoint(text.Anchor)) ||
                page.Ink.Any(ink => ink is null || ink.Width is <= 0 or > 1 || !double.IsFinite(ink.Width) ||
                    ink.Points.Length == 0 || ink.Points.Any(point => !ValidPoint(point))))
                throw new InvalidDataException("工程中含有无效的批注坐标。");
        }

        foreach (PageOcr page in Ocr.Values)
        {
            if (page is null || page.Automatic.Concat(page.Manual).Any(line => line is null || !ValidQuad(line.Region) ||
                line.Words.Any(word => word is null || !ValidQuad(word.Region))))
                throw new InvalidDataException("工程中含有无效的 OCR 坐标。");
        }

        bool ValidPage(int page) => page >= 0 && page < pageCount;
        static bool ValidPoint(PagePoint point) => point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1;
        static bool ValidQuad(PageQuad quad) => ValidPoint(quad.A) && ValidPoint(quad.B) && ValidPoint(quad.C) && ValidPoint(quad.D);
    }
}
