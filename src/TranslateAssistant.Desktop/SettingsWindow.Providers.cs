using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private readonly List<AiProvider> providers = [];

    internal void FocusProviderSettings() => SelectCategory(SettingsPages.Children.IndexOf(ProviderPage));

    private async void AddProvider(object? sender, RoutedEventArgs args) => await EditProvider(-1);

    private async Task EditProvider(int index)
    {
        var editor = new ProviderWindow(index < 0 ? null : providers[index]);
        var result = await editor.ShowDialog<AiProvider?>(this);
        if (editor.Deleted) providers.RemoveAt(index);
        else if (result == null) return;
        else if (index == -1) providers.Add(result);
        else providers[index] = result;
        RenderProviders();
    }

    private void RenderProviders()
    {
        ProviderRows.Children.Clear();
        for (int i = 0; i < providers.Count; i++)
        {
            int index = i;
            var item = providers[i];
            var grid = new Grid { ColumnDefinitions = new("Auto,Auto,*,Auto,Auto,Auto"), ColumnSpacing = 6 };
            void Put(Control control, int column)
            {
                Grid.SetColumn(control, column);
                control.VerticalAlignment = VerticalAlignment.Center;
                grid.Children.Add(control);
            }
            var active = new CheckBox { IsChecked = item.Enabled };
            Avalonia.Automation.AutomationProperties.SetName(active, item.Name);
            active.IsCheckedChanged += (_, _) => providers[index] = providers[index] with { Enabled = active.IsChecked == true };
            Put(active, 0);
            Put(new TextBlock { Text = (i + 1).ToString(), Foreground = App.Brush("ReaderMuted") }, 1);
            var info = new StackPanel { Spacing = 2 };
            info.Children.Add(new TextBlock { Text = item.Name, FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
            var configured = AiProvider.Resolve([item with { Enabled = true }]).Length > 0;
            info.Children.Add(new TextBlock { Text = item.Model + (configured ? "" : " · " + Ui.Text("缺少密钥")),
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12,
                Foreground = App.Brush(configured ? "ReaderMuted" : "ReaderError") });
            ToolTip.SetTip(info, item.BaseUrl);
            Put(info, 2);
            void Move(int delta, string title, int column)
            {
                int destination = index + delta;
                var button = new Button { Classes = { "quiet" }, Content = title, Padding = new(8, 4),
                    IsEnabled = destination >= 0 && destination < providers.Count };
                button.Click += (_, _) =>
                {
                    (providers[index], providers[destination]) = (providers[destination], providers[index]);
                    RenderProviders();
                    MaterialMotion.Reveal(ProviderRows.Children[destination]);
                };
                Put(button, column);
            }
            Move(-1, Ui.Text("上移"), 3);
            Move(1, Ui.Text("下移"), 4);
            var edit = new Button { Classes = { "quiet" }, Content = Ui.Text("编辑") };
            edit.Click += async (_, _) => await EditProvider(index);
            Put(edit, 5);
            ProviderRows.Children.Add(new Border { Child = grid, Padding = new(0, 6),
                BorderBrush = App.Brush("ReaderDivider"), BorderThickness = new(0, 0, 0, 1) });
        }
    }
}
