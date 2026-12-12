using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed partial class WordEditor
{
    private static readonly Dictionary<ShortcutAction, string> RibbonCommands = new()
    {
        [ShortcutAction.WordPrint] = "print", [ShortcutAction.WordBold] = "font-bold",
        [ShortcutAction.WordItalic] = "font-italic", [ShortcutAction.WordUnderline] = "font-underline",
        [ShortcutAction.WordStrike] = "font-strikethrough", [ShortcutAction.WordLeft] = "para-align-left",
        [ShortcutAction.WordCenter] = "para-align-center", [ShortcutAction.WordRight] = "para-align-right",
        [ShortcutAction.WordJustify] = "para-align-justify"
    };

    public static ShortcutAction? ToolbarAction(string id) => id switch
    {
        "undo" => ShortcutAction.UndoProject, "redo" => ShortcutAction.WordRedo,
        "pdf" => ShortcutAction.WordPdf, "epub" => ShortcutAction.WordEpub,
        "new" => ShortcutAction.WordNew, "open" => ShortcutAction.Open,
        "save" => ShortcutAction.Save, "save-as" => ShortcutAction.SaveAs,
        _ => RibbonCommands.Where(pair => pair.Value == id).Select(pair => (ShortcutAction?)pair.Key).FirstOrDefault()
    };

    public void FitWidth(bool fit)
    {
        if (fit) view.ZoomToPageWidth();
        else view.ZoomToDefault();
    }

    public bool Editing => view.IsKeyboardFocusWithin;
    public bool Forwarding { get; private set; }

    // Route the original ProEdit gestures through DocumentView so headers, text
    // boxes and the main story each use their own command history.
    public static ShortcutAction? NativeAction(KeyEventArgs e)
    {
        if (e.Key == Key.F9 && e.KeyModifiers == KeyModifiers.None) return ShortcutAction.WordFields;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 ||
            e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return null;
        return e.Key switch
        {
            Key.Z when !e.KeyModifiers.HasFlag(KeyModifiers.Shift) => ShortcutAction.UndoProject,
            Key.Z or Key.Y => ShortcutAction.WordRedo,
            Key.OemPlus or Key.Add => ShortcutAction.WordZoomIn,
            Key.OemMinus or Key.Subtract => ShortcutAction.WordZoomOut,
            Key.D0 or Key.NumPad0 => ShortcutAction.WordZoomReset,
            _ => null
        };
    }

    public async Task InvokeShortcut(ShortcutAction action)
    {
        Focus();
        if (action == ShortcutAction.WordWidth) { FitWidth(true); return; }
        if (!RibbonCommands.TryGetValue(action, out string? id))
        {
            var chord = ReaderShortcuts.Actions.First(a => a.Id == action).Default;
            try
            {
                Forwarding = true;
                view.RaiseEvent(new KeyEventArgs
                {
                    RoutedEvent = InputElement.KeyDownEvent, Key = chord.Key, KeyModifiers = chord.Modifiers
                });
            }
            finally { Forwarding = false; }
            return;
        }
        var ribbon = Control.FindControl<RibbonControl>("Ribbon")!;
        ribbon.RefreshState();
        var controls = ribbon.Model!.Tabs.SelectMany(tab => tab.Groups).SelectMany(group => group.Controls);
        var command = controls.Concat(controls.OfType<RibbonToggleGroup>().SelectMany(group => group.Items))
            .FirstOrDefault(c => c.Id == id);
        if (command is not { IsEnabled: true }) return;
        switch (command)
        {
            case RibbonToggleButton toggle: await toggle.ToggleAsync(!toggle.IsChecked); break;
            case RibbonSplitToggleButton split: await split.ToggleAsync(!split.IsChecked); break;
            case RibbonButton button: await button.ExecuteAsync(); break;
        }
        ribbon.RefreshState();
    }
}
