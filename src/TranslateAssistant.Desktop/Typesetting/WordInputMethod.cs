using Avalonia;
using Avalonia.Input.TextInput;
using ProEdit.Editing;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

// DocumentView handles committed TextInput, but doesn't request a native IME itself.
// Keep composition in the OS so intermediate characters never enter the undo stack.
internal sealed class WordInputMethod : TextInputMethodClient
{
    private readonly DocumentView view;

    public WordInputMethod(DocumentView view)
    {
        this.view = view;
        view.TextInputMethodClientRequested += (_, e) => e.Client = this;
        view.EditorStateChanged += (_, _) =>
        {
            // Headers, footers and shapes each get a separate editing service.
            PreserveSpaces(view);
            RaiseCursorRectangleChanged();
        };
        view.ZoomChanged += (_, _) => RaiseCursorRectangleChanged();
        view.ScrollInvalidated += (_, _) => RaiseCursorRectangleChanged();
    }

    internal static void PreserveSpaces(DocumentView view)
    {
        if (view.TryGetService<IAutoCorrectService>(out var correction))
            correction.Options.FixDoubleSpace = false;
    }

    public override Visual TextViewVisual => view;
    public override bool SupportsPreedit => false;
    public override bool SupportsSurroundingText => false;
    public override string SurroundingText => string.Empty;
    public override TextSelection Selection { get => default; set { } }

    public override Rect CursorRectangle
    {
        get
        {
            var layout = view.Layout;
            var caret = view.Caret;
            if (layout.Lines.Count == 0 ||
                EditorSelectionService.FindLineIndexForPosition(layout, caret, out var line) < 0)
                return default;
            // Estimate the candidate window position within the current shaped run.
            float x = line.X;
            int remaining = Math.Clamp(caret.Offset - line.StartOffset, 0, line.Length);
            foreach (var run in line.Runs)
            {
                if (remaining <= 0) break;
                if (run.Length > 0) x += run.Width * Math.Min(remaining, run.Length) / run.Length;
                remaining -= run.Length;
            }
            var offset = view.EffectiveScrollOffset;
            float zoom = view.ZoomFactor;
            return new Rect(x * zoom - offset.X, line.Y * zoom - offset.Y, 1, line.LineHeight * zoom);
        }
    }
}
