using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordMaterial
{
    // ProEdit looks up these brushes by name. Reuse the mutable Material brushes so
    // preset changes and live palette edits propagate without rebuilding the editor.
    private static readonly (string Role, string[] Parts)[] Roles =
    [
        ("ReaderCanvas", ["Surface"]),
        ("ReaderSurface", ["TabStrip", "Content", "Group", "ToolTipBackground"]),
        ("ReaderDivider", ["Border", "TabStripBorder", "GroupBorder", "ToolTipBorder", "ButtonBorderDisabled"]),
        ("ReaderAccent", ["Accent", "FocusBorder", "ToolTipShortcutForeground"]),
        ("ReaderInk", ["ButtonForeground", "ToolTipTitleForeground"]),
        ("ReaderSecondaryInk", ["TabForeground", "GroupHeaderForeground", "ToolTipBodyForeground", "GalleryLabelForeground"]),
        ("ReaderMuted", ["ButtonForegroundDisabled", "TabForegroundDisabled"]),
        ("ReaderHover", ["ButtonBackgroundPointerOver", "ButtonBorderPointerOver"]),
        ("MdTonalContainer", ["ButtonBackgroundChecked", "ButtonBorderChecked"]),
        ("MdTonalHover", ["ButtonBackgroundPressed", "ButtonBorderPressed"]),
        ("MdOnTonalContainer", ["TabForegroundSelected"])
    ];

    public static void Apply(WordEditorControl control, DocumentView view)
    {
        control.Classes.Add("wordEditor");
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var resources = new ResourceDictionary();
            foreach (var (role, parts) in Roles)
                foreach (string part in parts)
                    resources["Ribbon" + part + "Brush"] = App.Palette[$"{variant.Key}.{role}"].Brush;
            // The ruler draws its own dark tick marks, independently of document colors.
            resources["RibbonSurfaceColor"] = App.Palette["Light.ReaderInset"].Brush.Color;
            control.Resources.ThemeDictionaries[variant] = resources;
        }
        foreach (string part in new[] { "Combo", "TextBox", "Spinner", "Segmented", "ToolTip", "GalleryItem" })
            control.Resources["Ribbon" + part + "CornerRadius"] = new CornerRadius(8);

        IDisposable? binding = null;
        void Surface()
        {
            var variant = control.ActualThemeVariant == ThemeVariant.Dark ? "Dark" : "Light";
            var brush = App.Palette[$"{variant}.ReaderCanvas"].Brush;
            binding?.Dispose();
            binding = view.Bind(DocumentView.SurfaceColorProperty, brush.GetObservable(SolidColorBrush.ColorProperty));
        }
        control.ActualThemeVariantChanged += (_, _) => Surface();
        Surface();
        control.FindControl<TextBlock>("StatusPageText")!.Classes.Add("wordPage");
        var status = control.FindControl<Border>("StatusBar")!;
        status.Classes.Add("wordStatus");
        status.ClearValue(Border.BackgroundProperty);
        status.ClearValue(Border.BorderBrushProperty);
        control.FindControl<TextBlock>("StatusPageText")!.ClearValue(TextBlock.ForegroundProperty);
        foreach (string id in new[] { "NavigationPane", "ReviewPane", "StylesPane" })
        {
            if (control.FindControl<Border>(id) is not { } pane) continue;
            pane.Classes.Add("wordPane");
            pane.ClearValue(Border.BackgroundProperty);
            pane.ClearValue(Border.BorderBrushProperty);
        }
    }

    public static void InstallDialogs()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
        {
            if (window.GetType().Assembly != typeof(WordEditorControl).Assembly) return;
            window.Classes.Add("material");
            window.Classes.Add("wordDialog");
            if (window is FontDialog or ParagraphDialog or TablePropertiesDialog)
            {
                window.Width = window is TablePropertiesDialog ? 560 : 640;
                window.Height = window is TablePropertiesDialog ? 500 : 680;
                window.MinWidth = 510;
                window.MinHeight = 380;
            }
        });

        Control.LoadedEvent.AddClassHandler<Border>((border, _) =>
        {
            if (border.TemplatedParent != null || border.BorderBrush is not ISolidColorBrush brush ||
                TopLevel.GetTopLevel(border) is not (FontDialog or ParagraphDialog or TablePropertiesDialog)) return;
            if (brush.Color == Color.FromRgb(200, 200, 200))
            {
                // ProEdit draws previews on white paper even with a dark window.
                border.Classes.Add("wordPreview");
                return;
            }
            if (brush.Color != Color.FromRgb(208, 208, 208)) return;
            border.ClearValue(Border.BorderBrushProperty);
            border.ClearValue(Border.CornerRadiusProperty);
            border.ClearValue(Border.PaddingProperty);
            border.Classes.Add("wordSection");
        });
    }
}
