using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private int selectedCategory;

    private void InitializeNavigation()
    {
        string[] paths =
        [
            "M2,3H22V18H13V20H18V22H6V20H11V18H2Z M4,5V16H20V5Z",
            "M12,2A10,10 0 1 0 12,22H14Q17,22 16,19Q14,15 18,15Q23,15 22,10Q21,2 12,2Z M6,10a2,2 0 1 0 0,4a2,2 0 1 0 0,-4 M10,5a2,2 0 1 0 0,4a2,2 0 1 0 0,-4 M16,6a2,2 0 1 0 0,4a2,2 0 1 0 0,-4",
            "M2,2H9V4H4V9H2Z M15,2H22V9H20V4H15Z M2,15H4V20H9V22H2Z M15,20H20V15H22V22H15Z M7,7H17V9H13V17H11V9H7Z",
            "M2,4H11V21H2Z M13,4H22V21H13Z M4,6V19H9V6Z M15,6V19H20V6Z",
            "M2,3H22V18H9L2,23Z M4,5V19L8,16H20V5Z M7,8H17V10H7Z M7,12H14V14H7Z",
            "M4,2H15L21,8V22H4Z M6,4V20H19V9H14V4Z M8,12H17V14H8Z M8,16H15V18H8Z",
            "M3,2H21V22H3Z M5,4V20H19V4Z M7,6H17V8H7Z M7,10H11V18H7Z M13,10H17V18H13Z",
            "M1,5H23V20H1Z M3,7V18H21V7Z M5,9H8V12H5Z M10,9H14V12H10Z M16,9H19V12H16Z M7,14H17V16H7Z"
        ];
        for (int i = 0; i < SettingsPages.Children.Count; i++)
        {
            int index = i;
            var title = (string)SettingsPages.Children[i].Tag!;
            var caption = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(caption, 1);
            var button = new Button
            {
                Classes = { "quiet" }, Padding = new Thickness(10, 11), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new Grid
                {
                    ColumnDefinitions = new("Auto,*"), ColumnSpacing = 9, Children =
                    {
                        new PathIcon { Data = Geometry.Parse(paths[i]), Width = 17, Height = 17 },
                        caption
                    }
                }
            };
            Avalonia.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) => SelectCategory(index);
            Categories.Children.Add(button);
        }
        SettingsSearch.TextChanged += (_, _) => SearchSettings();
        SelectCategory(0);
    }

    private void SelectCategory(int index)
    {
        for (int i = 0; i < SettingsPages.Children.Count; i++)
        {
            SettingsPages.Children[i].IsVisible = index == i;
            Categories.Children[i].Classes.Set("quiet", index != i);
            Categories.Children[i].Classes.Set("tonal", index == i);
        }
        SettingsScroll.Offset = default;
        PageTitle.Text = index < 0 ? Ui.Text("未找到匹配的设置") : (string)SettingsPages.Children[index].Tag!;
        if (index >= 0 && selectedCategory != index)
            MaterialMotion.SlideReveal(SettingsPages.Children[index], dx: 0, dy: 8, durationMs: 165);
        selectedCategory = index;
    }

    private void SearchSettings()
    {
        string query = SettingsSearch.Text?.Trim() ?? "";
        bool Match(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var editor = ShortcutEditor.Children;
        bool groupMatch = false;
        TextBlock? header = null;
        foreach (var row in editor)
        {
            if (row is TextBlock label)
            {
                header = label;
                groupMatch = Match(label.Text) || Match(Ui.Text("快捷键"));
                label.IsVisible = groupMatch;
            }
            else
            {
                row.IsVisible = groupMatch || Match(row.Tag as string) || Match(row.GetLogicalDescendants().OfType<TextBox>().FirstOrDefault()?.Text);
                if (row.IsVisible && header != null) header.IsVisible = true;
            }
        }
        for (int i = 0; i < SettingsPages.Children.Count; i++)
        {
            var page = SettingsPages.Children[i];
            Categories.Children[i].IsVisible = query.Length == 0 || Match(page.Tag as string) ||
                (i == SettingsPages.Children.Count - 1 ? editor.Any(c => c.IsVisible) :
                page.GetLogicalDescendants().Any(c => c switch
                {
                    TextBlock b => Match(b.Text),
                    CheckBox box => Match(box.Content as string),
                    Button b => Match(b.Content as string),
                    TextBox box => Match(box.PlaceholderText),
                    _ => false
                }));
        }
        var match = Categories.Children.FirstOrDefault(c => c.IsVisible);
        SelectCategory(selectedCategory >= 0 && Categories.Children[selectedCategory].IsVisible
            ? selectedCategory : match == null ? -1 : Categories.Children.IndexOf(match));
    }
}
