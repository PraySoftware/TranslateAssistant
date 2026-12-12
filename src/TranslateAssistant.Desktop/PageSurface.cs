using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public enum PageTool { Browse, Select, Lookup, Text, Ink, Picture }

public sealed class PageSurface : Control
{
    private static readonly IBrush Highlight = new SolidColorBrush(Color.FromArgb(58, 11, 87, 208));
    private static readonly IBrush SelectionOutline = new SolidColorBrush(Color.Parse("#0B57D0"));
    private static readonly IBrush AssistantContextFill = new SolidColorBrush(Color.FromArgb(49, 0, 106, 106));
    private static readonly IBrush AssistantContextOutline = new SolidColorBrush(Color.Parse("#006A6A"));
    private static readonly IBrush DifferenceFill = new SolidColorBrush(Color.FromArgb(53, 179, 38, 30));
    private static readonly IBrush DifferenceOutline = new SolidColorBrush(Color.Parse("#B3261E"));
    private static readonly IBrush OcrBoundsOutline = new SolidColorBrush(Color.Parse("#1A73E8"));
    private static readonly IBrush Ink = new SolidColorBrush(Color.Parse("#B63354"));
    private static readonly IBrush Note = new SolidColorBrush(Color.FromArgb(235, 255, 246, 193));
    private static readonly Cursor Crosshair = new(StandardCursorType.Cross);

    private WriteableBitmap? bitmap;
    private PixelRaster? raster;
    private PageAnnotations annotations = PageAnnotations.Empty;
    private IReadOnlyList<PageQuad> highlights = [];
    private IReadOnlyList<PageQuad> multiSelected = [];
    private IReadOnlyList<PageQuad> assistantContext = [];
    private IReadOnlyList<PageQuad> ocrBounds = [];
    private IReadOnlyList<PageQuad> disagreements = [];
    private IReadOnlyList<OcrHighlight> disagreementHints = [];
    private PageTool tool;
    private PagePoint? dragStart;
    private PagePoint? dragEnd;
    private KeyModifiers dragModifiers;
    private bool browseDragging;
    private PageRect? lookupSelection;
    private List<PagePoint>? stroke;

    internal bool PictureObjectsEnabled { get; set; }

    public PageSurface() => ClipToBounds = true;

    public event Action<PagePoint>? TextPositionClicked;
    public event Action<PagePoint, KeyModifiers>? PagePositionClicked;
    public event Action<PageRect, KeyModifiers>? BrowseAreaSelected;
    public event Action<PageRect>? AreaSelected;
    public event Action<PagePoint[]>? InkCompleted;

    public IReadOnlyList<PageRect> OcrSelections { get; private set; } = [];

    public PageTool Tool
    {
        get => tool;
        set
        {
            tool = value;
            if (tool != PageTool.Select)
                OcrSelections = [];
            Cursor = value == PageTool.Browse ? null : Crosshair;
            CancelDrag();
        }
    }

    public void ShowImage(WriteableBitmap? image, PixelRaster? displayedRaster = null)
    {
        WriteableBitmap? old = bitmap;
        bitmap = image;
        raster = displayedRaster;
        if (image is null)
            CancelDrag();
        FitDisagreements();
        InvalidateVisual();
        old?.Dispose();
    }

    public void ShowOverlays(PageAnnotations pageAnnotations, IReadOnlyList<PageQuad> regions)
    {
        annotations = pageAnnotations;
        highlights = regions;
        InvalidateVisual();
    }

    public void ShowLookupSelection(PageRect? area)
    {
        lookupSelection = area;
        InvalidateVisual();
    }

    public void ShowAssistantContext(IReadOnlyList<PageQuad> regions)
    {
        assistantContext = regions;
        InvalidateVisual();
    }

    public void ShowMultiSelected(IReadOnlyList<PageQuad> regions)
    {
        multiSelected = regions;
        InvalidateVisual();
    }

    public void ShowOcrBounds(IReadOnlyList<PageQuad> regions)
    {
        ocrBounds = regions;
        InvalidateVisual();
    }

    public void ShowOcrSelections(IReadOnlyList<PageRect> areas)
    {
        OcrSelections = areas;
        InvalidateVisual();
    }

    public void ShowDisagreements(IReadOnlyList<OcrHighlight> regions)
    {
        if (disagreementHints.SequenceEqual(regions))
            return;
        disagreementHints = regions;
        FitDisagreements();
        InvalidateVisual();
    }

    private void FitDisagreements() => disagreements = raster is { } pixels
        ? disagreementHints.Select(hint => hint.FitTo(pixels)).Distinct().ToArray() : [];

    public TextAnnotation? FindText(PagePoint point)
    {
        Point screen = ToScreen(point);
        return annotations.Text.LastOrDefault(note => NoteLayout(note).Bounds.Contains(screen));
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        Rect box = new(Bounds.Size);
        context.FillRectangle(Brushes.White, box);
        if (bitmap is not null)
            context.DrawImage(bitmap, new Rect(bitmap.Size), box);

        foreach (PageQuad region in ocrBounds)
            DrawRegion(context, region, Brushes.Transparent, OcrBoundsOutline, 1);
        // Keep the selection border visible around a red mark even when both use the same quad.
        foreach (PageQuad region in assistantContext)
            DrawRegion(context, region, AssistantContextFill, AssistantContextOutline, 1.5);
        foreach (PageQuad region in multiSelected)
            DrawRegion(context, region, Highlight, SelectionOutline, 2.2);
        foreach (PageQuad region in highlights)
            DrawRegion(context, region, Highlight, SelectionOutline, 2.5);
        foreach (PageQuad region in disagreements)
            DrawRegion(context, region, DifferenceFill, DifferenceOutline, 1);

        foreach (InkAnnotation item in annotations.Ink)
            DrawInk(context, item.Points, item.Width);
        foreach (TextAnnotation item in annotations.Text)
        {
            var layout = NoteLayout(item);
            context.DrawRectangle(Note, null, layout.Bounds, 3, 3);
            context.DrawText(layout.Text, layout.Origin);
        }

        if (stroke is not null)
            DrawInk(context, stroke, InkAnnotation.DefaultWidth);
        if (tool == PageTool.Select)
            foreach (PageRect selected in OcrSelections)
                DrawSelection(selected);
        PageRect? selection = (tool is PageTool.Select or PageTool.Lookup || (tool is PageTool.Browse or PageTool.Picture && browseDragging)) &&
            dragStart is { } start && dragEnd is { } end
            ? PageRect.Between(start, end) : lookupSelection;
        if (selection is { } area)
            DrawSelection(area);

        void DrawSelection(PageRect area)
        {
            var rect = new Rect(area.X * Bounds.Width, area.Y * Bounds.Height,
                area.Width * Bounds.Width, area.Height * Bounds.Height);
            context.DrawRectangle(Highlight, new Pen(SelectionOutline, 1.5), rect);
        }
    }

    private void DrawRegion(DrawingContext context, PageQuad region, IBrush fill, IBrush outline, double width)
    {
        var shape = new StreamGeometry();
        using (StreamGeometryContext geometry = shape.Open())
        {
            geometry.BeginFigure(ToScreen(region.A), isFilled: true);
            geometry.LineTo(ToScreen(region.B));
            geometry.LineTo(ToScreen(region.C));
            geometry.LineTo(ToScreen(region.D));
            geometry.EndFigure(isClosed: true);
        }
        context.DrawGeometry(fill, new Pen(outline, width), shape);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Bounds.Width <= 0 || Bounds.Height <= 0)
            return;
        PagePoint point = ToPage(e.GetPosition(this));
        switch (Tool)
        {
            case PageTool.Browse:
            case PageTool.Picture:
                dragStart = dragEnd = point;
                dragModifiers = e.KeyModifiers;
                browseDragging = false;
                e.Pointer.Capture(this);
                break;
            case PageTool.Text:
                TextPositionClicked?.Invoke(point);
                break;
            case PageTool.Select:
            case PageTool.Lookup:
            case PageTool.Ink:
                dragStart = dragEnd = point;
                dragModifiers = e.KeyModifiers;
                if (Tool == PageTool.Ink)
                    stroke = [point];
                e.Pointer.Capture(this);
                InvalidateVisual();
                break;
        }
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (dragStart is null)
            return;
        PagePoint point = ToPage(e.GetPosition(this));
        dragEnd = point;
        if (Tool is PageTool.Browse or PageTool.Picture)
        {
            if (Tool == PageTool.Picture && PictureObjectsEnabled && dragModifiers.HasFlag(KeyModifiers.Alt)) return;
            PageRect area = PageRect.Between(dragStart.Value, point);
            if (!browseDragging && (area.Width * Bounds.Width >= 6 || area.Height * Bounds.Height >= 6))
                browseDragging = true;
            if (browseDragging)
                InvalidateVisual();
            return;
        }
        if (stroke is not null && stroke[^1] != point)
            stroke.Add(point);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (dragStart is not { } start)
            return;
        PagePoint point = ToPage(e.GetPosition(this));
        KeyModifiers modifiers = Tool == PageTool.Picture ? dragModifiers : e.KeyModifiers | dragModifiers;
        bool wasBrowseDrag = Tool is PageTool.Browse or PageTool.Picture && browseDragging;
        bool wasBrowseClick = Tool is PageTool.Browse or PageTool.Picture && !browseDragging;
        PagePoint[]? points = stroke is null ? null : [.. stroke, point];
        CancelDrag();
        e.Pointer.Capture(null);
        if (wasBrowseClick)
            PagePositionClicked?.Invoke(point, modifiers);
        else if (wasBrowseDrag)
        {
            PageRect region = PageRect.Between(start, point);
            if (region.Width * Bounds.Width >= 6 && region.Height * Bounds.Height >= 6)
                BrowseAreaSelected?.Invoke(region, modifiers);
            else if (Tool == PageTool.Browse)
                PagePositionClicked?.Invoke(point, modifiers);
        }
        else if (points is not null)
            InkCompleted?.Invoke(points);
        else
        {
            PageRect region = PageRect.Between(start, point);
            if (region.Width * Bounds.Width >= 5 && region.Height * Bounds.Height >= 5)
                AreaSelected?.Invoke(region);
        }
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        CancelDrag();
    }

    private void CancelDrag()
    {
        dragStart = dragEnd = null;
        dragModifiers = KeyModifiers.None;
        browseDragging = false;
        stroke = null;
        InvalidateVisual();
    }

    private void DrawInk(DrawingContext context, IReadOnlyList<PagePoint> points, double width)
    {
        if (points.Count == 0)
            return;
        var pen = new Pen(Ink, Math.Max(1, Bounds.Width * width), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        if (points.All(point => point == points[0]))
        {
            context.DrawEllipse(Ink, null, ToScreen(points[0]), pen.Thickness / 2, pen.Thickness / 2);
            return;
        }
        var line = new StreamGeometry();
        using (StreamGeometryContext geometry = line.Open())
        {
            geometry.BeginFigure(ToScreen(points[0]), isFilled: false);
            for (int index = 1; index < points.Count; index++)
                geometry.LineTo(ToScreen(points[index]));
            geometry.EndFigure(isClosed: false);
        }
        context.DrawGeometry(null, pen, line);
    }

    private (FormattedText Text, Point Origin, Rect Bounds) NoteLayout(TextAnnotation note)
    {
        double padding = Math.Max(2, Bounds.Width * .006);
        var text = new FormattedText(note.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Typeface.Default, Math.Max(5, Bounds.Width * .022), Brushes.Black)
        {
            MaxTextWidth = Math.Max(1, Bounds.Width * .55)
        };
        double width = text.Width + padding * 2;
        double height = text.Height + padding * 2;
        Point at = ToScreen(note.Anchor);
        double x = Math.Clamp(at.X, 0, Math.Max(0, Bounds.Width - width));
        double y = Math.Clamp(at.Y, 0, Math.Max(0, Bounds.Height - height));
        return (text, new Point(x + padding, y + padding), new Rect(x, y, width, height));
    }

    private PageViewport Viewport => new(new PageRect(0, 0, Bounds.Width, Bounds.Height));

    private Point ToScreen(PagePoint point)
    {
        PagePoint screen = Viewport.ToScreen(point);
        return new Point(screen.X, screen.Y);
    }

    private PagePoint ToPage(Point point)
    {
        PagePoint page = Viewport.ToPage(new PagePoint(point.X, point.Y));
        return new PagePoint(Math.Clamp(page.X, 0, 1), Math.Clamp(page.Y, 0, 1));
    }
}
