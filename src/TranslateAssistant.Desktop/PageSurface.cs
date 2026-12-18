using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public enum PageTool { Browse, Select, Lookup, Text, Ink, Picture }

public sealed class PageSurface : Control
{
    private sealed class OverlayBrushes(bool night, Color accent)
    {
        public IBrush SelectionFill { get; } = new SolidColorBrush(
            Color.FromArgb((byte)(night ? 0x45 : 0x3A), accent.R, accent.G, accent.B));
        public SolidColorBrush SelectionOutline { get; } = new(accent);
        public IBrush AssistantContextFill { get; } = Brush.Parse(night ? "#314DD0E1" : "#31006A6A");
        public IBrush AssistantContextOutline { get; } = Brush.Parse(night ? "#4DD0E1" : "#006A6A");
        public IBrush DifferenceFill { get; } = Brush.Parse(night ? "#42FF8A80" : "#35B3261E");
        public IBrush DifferenceOutline { get; } = Brush.Parse(night ? "#FF8A80" : "#B3261E");
        public IBrush OcrBoundsOutline { get; } = night ? Brush.Parse("#8AB4F8") : new SolidColorBrush(accent);
        public IBrush Ink { get; } = Brush.Parse(night ? "#FF80AB" : "#B63354");
        public IBrush Note { get; } = Brush.Parse(night ? "#3D3520" : "#EBFFF6C1");
        public IBrush NoteText { get; } = night ? Brush.Parse("#F5EED6") : Brushes.Black;
    }

    private static readonly OverlayBrushes NightOverlays = new(night: true, accent: Color.Parse("#64B5F6"));
    private static readonly Cursor Crosshair = new(StandardCursorType.Cross);

    private PaperAppearance paperAppearance = PaperAppearance.Original;
    private OverlayBrushes? brightOverlays;
    private IBrush paperBrush = CreatePaperBrush(PaperAppearance.Original);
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
    internal PixelRaster? RawRaster => raster;

    public PageSurface()
    {
        ClipToBounds = true;
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
    }

    public event Action<PagePoint>? TextPositionClicked;
    public event Action<PagePoint, KeyModifiers>? PagePositionClicked;
    public event Action<PageRect, KeyModifiers>? BrowseAreaSelected;
    public event Action<PageRect>? AreaSelected;
    public event Action<PagePoint[]>? InkCompleted;

    public IReadOnlyList<PageRect> OcrSelections { get; private set; } = [];

    public PaperAppearance PaperAppearance
    {
        get => paperAppearance;
        set
        {
            if (paperAppearance == value)
                return;
            paperBrush = CreatePaperBrush(value);
            paperAppearance = value;
            InvalidateVisual();
        }
    }

    private static IBrush CreatePaperBrush(PaperAppearance appearance)
    {
        var (r, g, b) = PaperToneFilter.PaperRgb(appearance);
        return new SolidColorBrush(Color.FromRgb(r, g, b));
    }

    private OverlayBrushes Overlays
    {
        get
        {
            if (PaperAppearance == PaperAppearance.Night)
                return NightOverlays;

            string key = ActualThemeVariant == ThemeVariant.Dark ? "Dark.ReaderAccent" : "Light.ReaderAccent";
            Color accent = App.Palette[key].Brush.Color;
            if (brightOverlays?.SelectionOutline.Color != accent)
                brightOverlays = new(night: false, accent: accent);
            return brightOverlays;
        }
    }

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

    public void ShowImage(WriteableBitmap? image, PixelRaster? rawRaster = null)
    {
        WriteableBitmap? old = bitmap;
        bitmap = image;
        raster = rawRaster;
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
        context.FillRectangle(paperBrush, box);
        if (bitmap is not null)
            context.DrawImage(bitmap, new Rect(bitmap.Size), box);

        OverlayBrushes brushes = Overlays;
        foreach (PageQuad region in ocrBounds)
            DrawRegion(context, region, Brushes.Transparent, brushes.OcrBoundsOutline, 1);
        // Keep the selection border visible around a red mark even when both use the same quad.
        foreach (PageQuad region in assistantContext)
            DrawRegion(context, region, brushes.AssistantContextFill, brushes.AssistantContextOutline, 1.5);
        foreach (PageQuad region in multiSelected)
            DrawRegion(context, region, brushes.SelectionFill, brushes.SelectionOutline, 2.2);
        foreach (PageQuad region in highlights)
            DrawRegion(context, region, brushes.SelectionFill, brushes.SelectionOutline, 2.5);
        foreach (PageQuad region in disagreements)
            DrawRegion(context, region, brushes.DifferenceFill, brushes.DifferenceOutline, 1);

        foreach (InkAnnotation item in annotations.Ink)
            DrawInk(context, item.Points, item.Width);
        foreach (TextAnnotation item in annotations.Text)
        {
            var layout = NoteLayout(item);
            context.DrawRectangle(brushes.Note, null, layout.Bounds, 3, 3);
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
            context.DrawRectangle(brushes.SelectionFill, new Pen(brushes.SelectionOutline, 1.5), rect);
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
        var pen = new Pen(Overlays.Ink, Math.Max(1, Bounds.Width * width), lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        if (points.All(point => point == points[0]))
        {
            context.DrawEllipse(Overlays.Ink, null, ToScreen(points[0]), pen.Thickness / 2, pen.Thickness / 2);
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
            Typeface.Default, Math.Max(5, Bounds.Width * .022), Overlays.NoteText)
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
