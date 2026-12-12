using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private readonly Dictionary<string, string> editedShortcuts = new(StringComparer.Ordinal);

    internal void FocusShortcutSettings()
    {
        SettingsSearch.Text = "";
        SelectCategory(SettingsPages.Children.Count - 1);
    }

    private void ShowShortcutSettings(IReadOnlyDictionary<string, string> values)
    {
        editedShortcuts.Clear();
        ShortcutEditor.Children.Clear();
        ShortcutError.Text = "";
        foreach (string group in ReaderShortcuts.GroupOrder)
        {
            var actions = ReaderShortcuts.Actions.Where(item => ReaderShortcuts.Group(item.Id) == group).ToArray();
            if (actions.Length == 0)
                continue;
            ShortcutEditor.Children.Add(new TextBlock
            {
                Text = group, FontWeight = FontWeight.SemiBold, FontSize = 12, Margin = new Thickness(0, 8, 0, 2)
            });
            foreach (var (action, label, _) in actions)
            {
                var row = new Grid { Tag = label, ColumnDefinitions = new ColumnDefinitions("*,144,Auto"), ColumnSpacing = 6 };
                row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
                var input = new TextBox { Classes = { "outlineInput" }, IsReadOnly = true,
                    Text = ReaderShortcuts.Get(action, values).Label, Padding = new Thickness(7, 4) };
                var configured = ReaderShortcuts.Get(action, values);
                if (configured != ReaderShortcuts.Actions.First(a => a.Id == action).Default)
                    editedShortcuts[action.ToString()] = configured.Encode();
                AutomationProperties.SetName(input, Ui.Format($"按键设置{label}"));
                ToolTip.SetTip(input, Ui.Text("聚焦后按下组合键"));
                Grid.SetColumn(input, 1);
                row.Children.Add(input);
                input.AddHandler(KeyDownEvent, (_, args) =>
                {
                    if (args.Key is Key.Tab or Key.Escape)
                        return;
                    args.Handled = true;
                    var chord = new ReaderChord(args.Key, args.KeyModifiers);
                    if (ReaderShortcuts.InWorkspace(action, true) && !ReaderShortcuts.SafeForEditor(chord))
                    {
                        ShortcutError.Text = Ui.Text("排版快捷键请使用功能键或组合键");
                        return;
                    }
                    if (chord.CanAssign())
                        Update(chord);
                }, RoutingStrategies.Tunnel);
                var clear = new Button { Classes = { "quiet" }, Content = Ui.Text("清除"), Padding = new Thickness(5, 4) };
                clear.Click += (_, _) => Update(ReaderChord.None);
                var reset = new Button { Classes = { "quiet" }, Content = Ui.Text("还原"), Padding = new Thickness(5, 4) };
                reset.Click += (_, _) => Update(ReaderShortcuts.Actions.First(item => item.Id == action).Default);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, Children = { clear, reset } };
                Grid.SetColumn(buttons, 2);
                row.Children.Add(buttons);
                ShortcutEditor.Children.Add(row);

                void Update(ReaderChord chord)
                {
                    editedShortcuts[action.ToString()] = chord.Encode();
                    input.Text = chord.Label;
                    ValidateShortcutSettings();
                }
            }
        }
        ValidateShortcutSettings();
    }

    private Dictionary<string, string> ReadShortcutSettings() => ReaderShortcuts.Actions
        .Where(item => ReaderShortcuts.Get(item.Id, editedShortcuts) != item.Default)
        .ToDictionary(item => item.Id.ToString(), item => ReaderShortcuts.Get(item.Id, editedShortcuts).Encode(), StringComparer.Ordinal);

    private bool ValidateShortcutSettings()
    {
        var conflict = ReaderShortcuts.Conflict(editedShortcuts);
        ShortcutError.Text = conflict is null ? "" :
            Ui.Format($"{conflict.Key.Label} 同时用于 {string.Join("、", conflict)}");
        if (conflict is not null)
            ShortcutError.BringIntoView();
        return conflict is null;
    }
}
