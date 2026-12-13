using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordRibbonStyle
{
    private static readonly FontFamily Symbols = new("avares://TranslateAssistant.Desktop/Assets/Fonts#Material Design Icons");

    internal static void Install()
    {
        WordMaterial.InstallDialogs();
        Control.LoadedEvent.AddClassHandler<TextBlock>((text, _) =>
        {
            // The upstream templates hard-code the font. Limit replacement to the private
            // glyphs in ribbon controls and popup menus, leaving document fonts alone.
            if (text.Text is not { Length: 2 } glyph || !char.IsSurrogatePair(glyph, 0) ||
                char.ConvertToUtf32(glyph, 0) is < 0xF0000 or > 0xF1FFF ||
                text.DataContext is not (IRibbonControl or IRibbonMenuEntry or RibbonGroup or RibbonGroupLauncher)
                    && !text.FontFamily.Name.Contains("Emoji", StringComparison.Ordinal)) return;
            text.FontFamily = Symbols;
            text.Classes.Add("wordSymbol");
            if (text.DataContext is IRibbonControl action && glyph != Symbol("RibbonIcon.Dropdown"))
            {
                // Several otherwise unrelated page and arrange commands share one upstream icon.
                if (Symbol("WordCommand." + action.Id) is { } specific)
                    text.SetCurrentValue(TextBlock.TextProperty, specific);
                text.FontSize = action.LayoutSize switch
                {
                    RibbonControlSize.Large => 26, RibbonControlSize.Medium => 19, _ => 16
                };
            }
        });
        Control.LoadedEvent.AddClassHandler<Button>((button, _) =>
        {
            if (button.DataContext is not IRibbonControl action || !button.Classes.Contains("ribbon-button")) return;
            if (button.Classes.Contains("ribbon-split-arrow"))
            {
                button.Padding = new Thickness(0);
                button.Content = Glyph("RibbonIcon.Dropdown", 15);
                button.MinWidth = 0;
            }
            else if (!button.Classes.Contains("ribbon-spinner-arrow"))
            {
                if (button.Classes.Contains("ribbon-split-primary") && action.LayoutSize == RibbonControlSize.Large)
                    button.MinWidth = 60;
                button.VerticalContentAlignment = VerticalAlignment.Center;
                button.HorizontalContentAlignment = HorizontalAlignment.Center;
                button.Padding = action.LayoutSize == RibbonControlSize.Small ? new Thickness(4, 1) : new Thickness(6, 2);
            }
        });
        Control.LoadedEvent.AddClassHandler<Border>((border, _) =>
        {
            if (border.DataContext is RibbonSpinner spinner && border.Classes.Contains("ribbon-spinner") &&
                border.Child is Grid { RowDefinitions.Count: 0 } grid)
                LabelSpinner(grid, spinner);
        });
    }

    private static string? Symbol(string key) =>
        Application.Current!.TryFindResource(key, out var value) ? value as string : null;

    public static TextBlock Glyph(string key, double size) => new()
    {
        Text = Symbol(key), FontFamily = Symbols, FontSize = size, Classes = { "wordSymbol" },
        VerticalAlignment = VerticalAlignment.Center
    };

    // Keep ProEdit's own edit, increment and undo handlers on the original controls.
    private static void LabelSpinner(Grid grid, RibbonSpinner spinner)
    {
        var input = grid.Children.OfType<TextBox>().Single();
        var arrows = grid.Children.OfType<StackPanel>().Single();
        string name = WordLanguage.Text(spinner.Label) + " (pt)";
        AutomationProperties.SetName(input, name);
        input.PlaceholderText = WordLanguage.Text("Auto");
        input.VerticalContentAlignment = VerticalAlignment.Center;
        input.Padding = new Thickness(7, 0);
        input.MinHeight = 24;
        input.MinWidth = 64;
        arrows.VerticalAlignment = VerticalAlignment.Center;
        foreach (var button in arrows.Children.OfType<Button>())
        {
            button.MinHeight = button.MinWidth = 0;
            button.Width = 18;
            button.Height = 13;
            button.Content = new PathIcon
            {
                Width = 8, Height = 5, Classes = { "wordSymbol" },
                Data = Geometry.Parse(button.Content is "▲" ? "M0,5 L4,0 L8,5 Z" : "M0,0 L4,5 L8,0 Z")
            };
        }
        grid.RowDefinitions = new RowDefinitions("Auto,*");
        Grid.SetRow(input, 1);
        Grid.SetRow(arrows, 1);
        var label = new TextBlock
        {
            Text = name, FontSize = 12, Classes = { "wordSymbol" }, Margin = new Thickness(7, 2, 5, 0)
        };
        Grid.SetColumnSpan(label, 2);
        grid.Children.Add(label);
        // Recompute column widths after adding the localized labels to the loaded template.
        grid.FindAncestorOfType<RibbonGroupPanel>()?.InvalidateMeasure();
    }
}
