using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;

namespace TranslateAssistant.Desktop;

internal enum BlenderHintKind
{
    Key,
    MouseLeft,
    MouseRight,
    MouseWheel
}

internal readonly record struct BlenderHint(
    string Keys,
    string Action,
    BlenderHintKind Kind = BlenderHintKind.Key,
    bool Lit = false);

internal static class BlenderShortcutBar
{
    private static readonly Geometry MouseOutline = Geometry.Parse("M 3,6 C 3,2.5 5.2,1 7.5,1 C 9.8,1 12,2.5 12,6 L 12,11.5 C 12,14.5 10,16 7.5,16 C 5,16 3,14.5 3,11.5 Z");
    private static readonly Geometry MouseLeftFill = Geometry.Parse("M 3.4,6 C 3.4,3.1 5.2,1.6 7.2,1.5 L 7.2,7.2 L 3.4,7.2 Z");
    private static readonly Geometry MouseRightFill = Geometry.Parse("M 7.8,1.5 C 9.8,1.6 11.6,3.1 11.6,6 L 11.6,7.2 L 7.8,7.2 Z");
    private static readonly Geometry MouseWheelFill = Geometry.Parse("M 6.7,3.0 L 8.3,3.0 L 8.3,6.6 L 6.7,6.6 Z");

    public static void Populate(Panel host, IReadOnlyList<BlenderHint> hints)
    {
        host.Children.Clear();
        for (int i = 0; i < hints.Count; i++)
        {
            if (i > 0)
            {
                host.Children.Add(new Border
                {
                    Width = 1,
                    Height = 13,
                    Margin = new Thickness(2, 0),
                    Background = App.Brush("ReaderDivider"),
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            host.Children.Add(BuildItem(hints[i]));
        }
    }

    public static Control BuildItem(BlenderHint hint)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (hint.Kind != BlenderHintKind.Key)
        {
            if (!string.IsNullOrWhiteSpace(hint.Keys))
            {
                foreach (string part in SplitChord(hint.Keys))
                {
                    if (part == "+")
                    {
                        row.Children.Add(MakePlus());
                        continue;
                    }
                    row.Children.Add(MakeKeycap(part, hint.Lit));
                }
                row.Children.Add(MakePlus());
            }
            row.Children.Add(MakeMouseBadge(hint.Kind, hint.Lit));
        }
        else
        {
            string[] tokens = SplitChord(hint.Keys);
            foreach (string token in tokens)
            {
                if (token == "+" || token == "/")
                {
                    row.Children.Add(new TextBlock
                    {
                        Text = token,
                        FontSize = 10,
                        Foreground = App.Brush("ReaderMuted"),
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(0, 0, 0, 1)
                    });
                }
                else
                {
                    bool highlight = hint.Lit && IsModifierToken(token);
                    row.Children.Add(MakeKeycap(token, highlight || (hint.Lit && tokens.Length == 1)));
                }
            }
        }

        row.Children.Add(new TextBlock
        {
            Text = hint.Action,
            Classes = { "shortcutLabel" },
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0)
        });

        AutomationProperties.SetName(row, $"{hint.Keys} {hint.Action}".Trim());
        return row;
    }

    public static Border MakeKeycap(string key, bool lit = false)
    {
        var border = new Border
        {
            Classes = { "shortcutKeycap" },
            Child = new TextBlock { Text = key, Classes = { "shortcutKey" } }
        };
        if (lit)
            border.Classes.Add("lit");
        return border;
    }

    private static Control MakeMouseBadge(BlenderHintKind kind, bool lit)
    {
        IBrush accent = App.Brush("ReaderAccent");
        IBrush stroke = lit ? accent : App.Brush("ReaderSecondaryInk");
        var canvas = new Canvas { Width = 15, Height = 17 };

        canvas.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = kind switch
            {
                BlenderHintKind.MouseLeft => MouseLeftFill,
                BlenderHintKind.MouseRight => MouseRightFill,
                _ => MouseWheelFill
            },
            Fill = accent
        });
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = MouseOutline,
            Stroke = stroke,
            StrokeThickness = 1.25
        });

        string tag = kind switch
        {
            BlenderHintKind.MouseLeft => Ui.Text("左键"),
            BlenderHintKind.MouseRight => Ui.Text("右键"),
            _ => Ui.Text("滚轮")
        };
        var badge = new Border
        {
            Classes = { "shortcutMouse" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 3,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    canvas,
                    new TextBlock
                    {
                        Text = tag,
                        FontSize = 10,
                        FontWeight = FontWeight.SemiBold,
                        Foreground = lit ? App.Brush("MdOnTonalContainer") : App.Brush("ReaderSecondaryInk"),
                        VerticalAlignment = VerticalAlignment.Center
                    }
                }
            }
        };
        if (lit)
        {
            badge.Background = App.Brush("MdTonalContainer");
            badge.BorderBrush = accent;
        }
        return badge;
    }

    private static TextBlock MakePlus() => new()
    {
        Text = "+",
        FontSize = 10,
        Foreground = App.Brush("ReaderMuted"),
        VerticalAlignment = VerticalAlignment.Center
    };

    private static bool IsModifierToken(string token) =>
        token is "Ctrl" or "Shift" or "Alt" or "⌘" or "⇧" or "⌥";

    private static string[] SplitChord(string keys)
    {
        if (string.IsNullOrWhiteSpace(keys))
            return [];
        var list = new List<string>();
        foreach (string slashPart in keys.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (list.Count > 0)
                list.Add("/");
            string trimmed = slashPart.Trim();
            if (trimmed.StartsWith("⌘", StringComparison.Ordinal) && trimmed.Length > 1 && !trimmed.Contains('+'))
            {
                list.Add("⌘");
                list.Add("+");
                list.Add(trimmed[1..]);
                continue;
            }
            string[] plusParts = trimmed.Split('+', StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < plusParts.Length; i++)
            {
                if (i > 0)
                    list.Add("+");
                list.Add(plusParts[i].Trim());
            }
        }
        return [.. list];
    }
}
