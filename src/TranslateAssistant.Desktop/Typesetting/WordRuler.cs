using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

// ProEdit 0.1 exposes SurfaceColor, but draws the rest with shared, fixed pens.
// Replay its vector drawing in the same grid cell so hit testing, scrolling and
// drag previews still use the editor's own layout and interaction code.
internal sealed class WordRuler : Control
{
    private readonly Control source;
    private readonly StyledProperty<Color> surfaceProperty;
    private IDisposable? surfaceBinding;

    public static void Attach(WordEditorControl editor, DocumentView view)
    {
        Add("HorizontalRuler", HorizontalRuler.SurfaceColorProperty);
        Add("VerticalRuler", VerticalRuler.SurfaceColorProperty);
        Add("RulerCorner", RulerCornerControl.SurfaceColorProperty);

        void Add(string name, StyledProperty<Color> property)
        {
            if (editor.FindControl<Control>(name) is not { Parent: Grid grid } ruler) return;
            var layer = new WordRuler(ruler, property);
            Grid.SetColumn(layer, Grid.GetColumn(ruler));
            Grid.SetRow(layer, Grid.GetRow(ruler));
            grid.Children.Add(layer);
            if (ruler is RulerCornerControl corner)
                corner.SelectedAlignmentChanged += (_, _) => layer.InvalidateVisual();
            else
            {
                view.EditorStateChanged += layer.Refresh;
                view.ZoomChanged += layer.Refresh;
                view.ScrollInvalidated += layer.Refresh;
                ruler.AddHandler(PointerPressedEvent, layer.Refresh, RoutingStrategies.Bubble, true);
                ruler.AddHandler(PointerMovedEvent, (_, e) =>
                {
                    if (e.Pointer.Captured == ruler) layer.InvalidateVisual();
                }, RoutingStrategies.Bubble, true);
                ruler.AddHandler(PointerReleasedEvent, layer.Refresh, RoutingStrategies.Bubble, true);
                ruler.PointerCaptureLost += layer.Refresh;
            }
        }
    }

    private WordRuler(Control source, StyledProperty<Color> property)
    {
        this.source = source;
        surfaceProperty = property;
        ClipToBounds = true;
        IsHitTestVisible = false;
        Bind(IsVisibleProperty, source.GetObservable(IsVisibleProperty));
        source.ActualThemeVariantChanged += (_, _) => UpdateSurface();
        source.PropertyChanged += (_, e) =>
        {
            if (e.Property == surfaceProperty) InvalidateVisual();
        };
        UpdateSurface();
    }

    private SolidColorBrush Brush(string role) =>
        App.Palette[(source.ActualThemeVariant == ThemeVariant.Dark ? "Dark." : "Light.") + role].Brush;

    private void UpdateSurface()
    {
        surfaceBinding?.Dispose();
        surfaceBinding = source.Bind(surfaceProperty, Brush("ReaderInset").GetObservable(SolidColorBrush.ColorProperty));
        InvalidateVisual();
    }

    private void Refresh(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var drawing = new DrawingGroup();
        using (var recorder = drawing.Open()) source.Render(recorder);

        // The native background uses parent-relative Bounds. Fill the entire
        // local cell, including the strip adjacent to the ruler corner.
        context.FillRectangle(Brush("ReaderInset"), new Rect(Bounds.Size));
        if (drawing.Children.Count == 0) return;
        drawing.Children.RemoveAt(0);
        var ticks = new Pen(Brush("ReaderMuted"));
        var edge = new Pen(Brush("ReaderDivider"));
        var marker = new Pen(Brush("ReaderAccent"));
        var margin = Brush("MdSurfaceHigh");
        var ink = Brush("ReaderSecondaryInk");
        Recolor(drawing);
        drawing.Draw(context);

        void Recolor(DrawingGroup group)
        {
            foreach (var part in group.Children)
            {
                switch (part)
                {
                    case DrawingGroup nested:
                        Recolor(nested);
                        break;
                    case GlyphRunDrawing label:
                        label.Foreground = ink;
                        break;
                    case GeometryDrawing geometry:
                        if (geometry.Pen?.Brush is ISolidColorBrush pen)
                            geometry.Pen = pen.Color.ToUInt32() switch
                            {
                                0xff5e5e5e => ticks,
                                0xffd0d4db => edge,
                                _ => marker
                            };
                        if (geometry.Brush is ISolidColorBrush fill)
                            geometry.Brush = fill.Color.ToUInt32() == 0xffe2e5ea ? margin : marker.Brush;
                        break;
                }
            }
        }
    }
}
