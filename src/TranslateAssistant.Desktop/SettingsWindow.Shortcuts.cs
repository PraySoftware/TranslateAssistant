using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private readonly Dictionary<string, string> editedShortcuts = new(StringComparer.Ordinal);

    internal void FocusShortcutSettings() => ShortcutEditor.Children.FirstOrDefault()?.BringIntoView();

    private void ShowShortcutSettings(IReadOnlyDictionary<string, string> values)
    {
        editedShortcuts.Clear();
        ShortcutEditor.Children.Clear();
        ShortcutError.Text = "";
        foreach (var (action, label, _) in ReaderShortcuts.Actions)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,112,Auto"), ColumnSpacing = 6 };
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var input = new TextBox { Classes = { "outlineInput" }, IsReadOnly = true,
                Text = ReaderShortcuts.Get(action, values).Label, Padding = new Thickness(7, 4) };
            if (values.TryGetValue(action.ToString(), out string? value) && ReaderChord.TryDecode(value, out _))
                editedShortcuts[action.ToString()] = value;
            AutomationProperties.SetName(input, $"按键设置{label}");
            ToolTip.SetTip(input, "聚焦后按下组合键");
            Grid.SetColumn(input, 1);
            row.Children.Add(input);
            input.AddHandler(KeyDownEvent, (_, args) =>
            {
                if (args.Key is Key.Tab or Key.Escape)
                    return;
                args.Handled = true;
                var chord = new ReaderChord(args.Key, args.KeyModifiers);
                if (chord.CanAssign())
                    Update(chord);
            }, RoutingStrategies.Tunnel);
            var reset = new Button { Classes = { "quiet" }, Content = "还原", Padding = new Thickness(5, 4) };
            reset.Click += (_, _) => Update(ReaderShortcuts.Actions.First(item => item.Id == action).Default);
            Grid.SetColumn(reset, 2);
            row.Children.Add(reset);
            ShortcutEditor.Children.Add(row);

            void Update(ReaderChord chord)
            {
                editedShortcuts[action.ToString()] = chord.Encode();
                input.Text = chord.Label;
                ValidateShortcutSettings();
            }
        }
    }

    private Dictionary<string, string> ReadShortcutSettings() => ReaderShortcuts.Actions
        .Where(item => ReaderShortcuts.Get(item.Id, editedShortcuts) != item.Default)
        .ToDictionary(item => item.Id.ToString(), item => ReaderShortcuts.Get(item.Id, editedShortcuts).Encode(), StringComparer.Ordinal);

    private bool ValidateShortcutSettings()
    {
        var conflict = ReaderShortcuts.Actions.GroupBy(item => ReaderShortcuts.Get(item.Id, editedShortcuts))
            .FirstOrDefault(group => group.Count() > 1);
        ShortcutError.Text = conflict is null ? "" : $"{conflict.Key.Label} 同时用于 {string.Join("、", conflict.Select(item => item.Label))}";
        if (conflict is not null)
            ShortcutError.BringIntoView();
        return conflict is null;
    }
}
