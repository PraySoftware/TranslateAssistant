using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using ProEdit.Word.Avalonia;
using SkiaSharp;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop.Typesetting;

// 在 ProEdit 的滚动视口上叠色。文档、渲染选项和打印管线均不参与纸色切换。
internal sealed class WordPaperTone : Control
{
    private readonly DocumentView view;
    private readonly Grid host;
    private PaperAppearance appearance;

    public WordPaperTone(DocumentView view)
    {
        this.view = view;
        var scroll = (ScrollViewer)view.Parent!;
        host = (Grid)scroll.Parent!;
        Grid.SetColumn(this, Grid.GetColumn(scroll));
        Grid.SetRow(this, Grid.GetRow(scroll));
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public void SetAppearance(PaperAppearance value)
    {
        if (appearance == value) return;
        if (value == PaperAppearance.Original)
        {
            view.EditorStateChanged -= Refresh;
            view.ZoomChanged -= Refresh;
            view.ScrollInvalidated -= Refresh;
            view.SizeChanged -= Refresh;
            host.Children.Remove(this);
        }
        else if (appearance == PaperAppearance.Original)
        {
            host.Children.Add(this);
            view.EditorStateChanged += Refresh;
            view.ZoomChanged += Refresh;
            view.ScrollInvalidated += Refresh;
            view.SizeChanged += Refresh;
        }
        appearance = value;
        InvalidateVisual();
    }

    private void Refresh(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var origin = view.TranslatePoint(default, this)!.Value;
        var viewport = new Rect(origin, view.Bounds.Size);
        var offset = view.EffectiveScrollOffset;
        float zoom = view.ZoomFactor;
        // 仅把可见矩形的快照交给渲染线程，避免从该线程读取实时排版数据。
        var visible = new List<SKRect>();
        foreach (var page in view.Layout.Pages)
        {
            var rect = page.Bounds;
            var paper = new Rect(origin.X + rect.X * zoom - offset.X, origin.Y + rect.Y * zoom - offset.Y,
                rect.Width * zoom, rect.Height * zoom).Intersect(viewport);
            if (paper.Width > 0 && paper.Height > 0)
                visible.Add(new SKRect((float)paper.Left, (float)paper.Top, (float)paper.Right, (float)paper.Bottom));
        }
        if (visible.Count > 0)
            context.Custom(new PaperOperation(viewport, visible, appearance));
    }

    private sealed class PaperOperation(Rect bounds, List<SKRect> pages, PaperAppearance appearance) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Dispose() { }

        public void Render(ImmediateDrawingContext context)
        {
            using var lease = context.TryGetFeature<ISkiaSharpApiLeaseFeature>()?.Lease()
                ?? throw new NotSupportedException(nameof(ISkiaSharpApiLeaseFeature));
            var (r, g, b) = PaperToneFilter.PaperRgb(appearance);
            bool night = appearance == PaperAppearance.Night;
            using var paint = new SKPaint
            {
                Color = night ? new SKColor((byte)(255 - r), (byte)(255 - g), (byte)(255 - b)) : new SKColor(r, g, b),
                BlendMode = night ? SKBlendMode.Difference : SKBlendMode.Multiply
            };
            foreach (var page in pages) lease.SkCanvas.DrawRect(page, paint);
        }
    }
}
