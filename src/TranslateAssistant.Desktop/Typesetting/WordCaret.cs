using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using ProEdit.Primitives;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed class WordCaret
{
    // ProEdit.Word.Avalonia 0.1.0 overwrites ShowCaret on every draw and exposes no
    // blink setting. Use the native caret geometry for body, shape and header text.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_renderOptions")]
    internal static extern ref ProEdit.Rendering.RenderOptions Options(DocumentView view);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "UpdateDirtyPages")]
    private static extern void UpdateDirtyPages(DocumentView view, IReadOnlyList<int> pages);

    private readonly DocumentView view;
    private readonly Window owner;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(530) };
    private readonly DocColor color;

    public WordCaret(DocumentView view, Window owner)
    {
        this.view = view;
        this.owner = owner;
        color = Options(view).CaretColor;
        timer.Tick += (_, _) => Show(Options(view).CaretColor == DocColor.Transparent, blink: true);
        view.GotFocus += (_, _) => Reset();
        view.LostFocus += (_, _) => Reset();
        view.EditorStateChanged += (_, _) => Reset();
        view.AttachedToVisualTree += (_, _) =>
        {
            owner.Activated += WindowChanged;
            owner.Deactivated += WindowChanged;
            Reset();
        };
        view.DetachedFromVisualTree += (_, _) =>
        {
            owner.Activated -= WindowChanged;
            owner.Deactivated -= WindowChanged;
            timer.Stop();
        };
        Show(false);
    }

    private void WindowChanged(object? sender, EventArgs args) => Reset();

    private void Reset()
    {
        timer.Stop();
        bool active = view.IsFocused && view.IsEffectivelyVisible && owner.IsActive && !view.IsReadOnly;
        Show(active);
        if (active) timer.Start();
    }

    private void Show(bool visible, bool blink = false)
    {
        var options = Options(view);
        var next = visible ? color : DocColor.Transparent;
        if (options.CaretColor == next) return;
        options.CaretColor = next;
        // ProEdit caches the caret in its page picture. UI invalidation alone replays
        // that picture. On focus changes retain any pages pending from the last edit.
        if (options.UsePictureCache)
        {
            var page = view.CurrentPageIndex;
            var pending = options.DirtyPages;
            if ((!blink || view.IsHeaderFooterEditing || options.ShapeTextEditingShapeId.HasValue)
                && pending is { Count: > 0 })
                UpdateDirtyPages(view, pending.Contains(page) ? pending : [.. pending, page]);
            else
                UpdateDirtyPages(view, [page]);
        }
        view.InvalidateVisual();
    }
}
