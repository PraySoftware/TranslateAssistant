using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed class WordChrome(Func<ShortcutAction, ReaderChord>? chord)
{
    public void Apply(WordEditorControl control, RibbonControl ribbon, DocumentView view)
    {
        foreach (string key in new[] { "RibbonIcon.Dropdown", "RibbonIcon.Launcher" })
            if (Application.Current!.TryFindResource(key, out var symbol)) control.Resources[key] = symbol;
        foreach (var id in new[] { "ZoomIn", "ZoomOut" })
        {
            var button = control.FindControl<Button>(id + "Button")!;
            button.Content = Icon(id == "ZoomIn" ? "M1,7 H7 V1 H9 V7 H15 V9 H9 V15 H7 V9 H1 Z" : "M1,7 H15 V9 H1 Z");
            button.Classes.Add("quiet");
            button.Padding = new Thickness(4);
            button.BorderThickness = new Thickness(0);
            button.Height = 30;
            button.MinWidth = 28;
            button.MinHeight = 28;
            Label(button, id == "ZoomIn" ? "Zoom In" : "Zoom Out",
                id == "ZoomIn" ? ShortcutAction.WordZoomIn : ShortcutAction.WordZoomOut);
        }
        control.FindControl<Button>("ZoomResetButton")!.Classes.Add("quiet");
        WordLanguage.Attach(control);
        // TranslateAssistant owns the only document title and save status.
        ribbon.Styles.Add(new Style(x => x.OfType<Border>().Class("ribbon-topbar"))
        {
            Setters = { new Setter(Visual.IsVisibleProperty, false) }
        });
        // The upstream context menu only manages the standalone window's hidden quick-access bar.
        ribbon.AddHandler(Control.ContextRequestedEvent, (_, e) =>
        {
            if (e.Source is Control { DataContext: IRibbonControl }) e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Disable automatic group collapse before ProEdit first measures its tabs.
        ribbon.OverflowCollapseThreshold = double.PositiveInfinity;
        ribbon.Loaded += InstallToolbar;
        void InstallToolbar(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            ribbon.Loaded -= InstallToolbar;
            var tabs = ribbon.GetVisualDescendants().OfType<TabControl>().First();
            tabs.ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal });
            void FitTabStrip()
            {
                double padding = tabs.Bounds.Width switch { < 600 => 4, < 740 => 7, _ => 11 };
                foreach (var tab in tabs.GetRealizedContainers().OfType<TabItem>())
                {
                    tab.Padding = new Thickness(padding, 4);
                    tab.Margin = new Thickness(0, 0, padding < 11 ? 2 : 6, 0);
                }
            }
            tabs.SizeChanged += (_, _) => FitTabStrip();
            FitTabStrip();
            // ProEdit reserves 100 px for its multiline layout even for single-row tabs.
            if (tabs.GetVisualDescendants().OfType<ContentPresenter>()
                .FirstOrDefault(c => c.Name == "PART_SelectedContentHost")?.GetVisualParent() is Border frame)
            {
                frame.MinHeight = 0;
                frame.Padding = new Thickness(0);
            }
            var standard = tabs.ContentTemplate!;
            tabs.ContentTemplate = new FuncDataTemplate<RibbonTab>((tab, _) => tab.Id switch
            {
                "home" => Home(tab, standard, ribbon, view),
                "file" => FileBar(tab, ribbon, view),
                _ => standard.Build(tab)
            });
        }
    }

    private static PathIcon Icon(string data) => new()
    {
        Data = Geometry.Parse(data), Width = 16, Height = 16
    };

    private void Label(Control control, string label, ShortcutAction? action = null)
    {
        var text = WordLanguage.Text(label);
        AutomationProperties.SetName(control, text);
        ToolTip.SetTip(control, text);
        if (action is not { } key || chord is null) return;
        control.PointerEntered += (_, _) =>
        {
            var binding = chord(key);
            ToolTip.SetTip(control, binding.IsBound ? $"{text} · {binding.Label}" : text);
        };
    }

    private static StackPanel Row() => new()
    {
        Spacing = 4, Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center
    };

    private static Border Bar(Control content) => new()
    {
        Background = Brushes.White, Padding = new Thickness(10, 6),
        BorderBrush = Brush.Parse("#DFE4EC"), BorderThickness = new Thickness(0, 1, 0, 1), Child = content
    };

    private Control FileBar(RibbonTab tab, RibbonControl ribbon, DocumentView view)
    {
        var row = new WrapPanel { ItemSpacing = 3, LineSpacing = 4 };
        foreach (var command in tab.Groups[0].Controls.OfType<RibbonButton>())
        {
            var key = command.Id switch
            {
                "pdf" or "epub" => "WordCommand." + command.Id,
                "save-as" => "RibbonIcon.SaveAs",
                _ => "RibbonIcon." + char.ToUpperInvariant(command.Id[0]) + command.Id[1..]
            };
            var content = Row();
            content.Children.Add(WordRibbonStyle.Glyph(key, 18));
            content.Children.Add(new TextBlock { Text = WordLanguage.Text(command.Label) });
            var button = new Button { Classes = { "quiet" }, Content = content, Padding = new Thickness(8, 7) };
            Label(button, command.Label, WordEditor.ToolbarAction(command.Id));
            button.Click += async (_, _) =>
            {
                await command.ExecuteAsync();
                ribbon.Model!.SelectedTab = ribbon.Model.Tabs.First(t => t.Id == "home");
                view.Focus();
            };
            row.Children.Add(button);
        }
        return Bar(row);
    }

    private Control Home(RibbonTab tab, IDataTemplate standard, RibbonControl ribbon, DocumentView view)
    {
        var row = Row();
        var commands = tab.Groups.SelectMany(g => g.Controls).ToDictionary(c => c.Id);
        foreach (var group in commands.Values.OfType<RibbonToggleGroup>().ToArray())
            foreach (var item in group.Items) commands.Add(item.Id, item);

        void Divider() => row.Children.Add(new Border
        {
            Width = 1, Height = 22, Background = Brush.Parse("#DBE1EA"), Margin = new Thickness(6, 0)
        });

        void Tool(string id, string path)
        {
            var command = commands[id];
            Button button;
            if (command is RibbonButton action)
            {
                button = new Button();
                button.Click += async (_, _) => { await action.ExecuteAsync(); Refresh(); };
            }
            else
            {
                var toggle = new ToggleButton();
                toggle.Bind(ToggleButton.IsCheckedProperty, new Binding("IsChecked") { Source = command, Mode = BindingMode.OneWay });
                toggle.Click += async (_, _) =>
                {
                    if (command is RibbonToggleButton t) await t.ToggleAsync(toggle.IsChecked == true);
                    if (command is RibbonSplitToggleButton split) await split.ToggleAsync(toggle.IsChecked == true);
                    Refresh();
                };
                button = toggle;
            }
            button.Classes.Add("wordTool");
            button.DataContext = command;
            button.Bind(InputElement.IsEnabledProperty, new Binding("IsEnabled") { Source = command, Mode = BindingMode.OneWay });
            button.Content = Icon(path);
            button.Padding = new Thickness(6);
            button.Width = 30;
            button.Height = 30;
            button.CornerRadius = new CornerRadius(6);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Focusable = false;
            Label(button, command.Label, WordEditor.ToolbarAction(id));
            row.Children.Add(button);
        }

        void Refresh()
        {
            ribbon.RefreshState();
            view.Focus();
        }

        void Combo(string id, double width)
        {
            var command = (RibbonComboBox)commands[id];
            var combo = new ComboBox
            {
                IsEditable = true, Width = width, Height = 32, BorderBrush = Brush.Parse("#CBD3E0"), CornerRadius = new CornerRadius(6), ItemsSource = command.Items,
                MaxDropDownHeight = 320, FontSize = 13, Padding = new Thickness(8, 4, 2, 4)
            };
            combo.Bind(ComboBox.TextProperty, new Binding("Text") { Source = command, Mode = BindingMode.OneWay });
            combo.Bind(ComboBox.SelectedItemProperty, new Binding("SelectedItem") { Source = command, Mode = BindingMode.OneWay });
            combo.SelectionChanged += async (_, _) =>
            {
                if (combo.SelectedItem is RibbonComboBoxItem choice && choice != command.SelectedItem)
                {
                    await command.SelectAsync(choice);
                    Refresh();
                }
            };
            combo.KeyDown += async (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                e.Handled = true;
                await command.UpdateTextAsync(combo.Text);
                Refresh();
            };
            Label(combo, command.Label);
            row.Children.Add(combo);
        }

        Tool("undo", "M7,2 L1,7 L7,12 V8 H9 Q13,8 15,14 Q15,6 9,6 H7 Z");
        Tool("redo", "M9,2 L15,7 L9,12 V8 H7 Q3,8 1,14 Q1,6 7,6 H9 Z");
        Divider();
        Combo("font-family", 157);
        Combo("font-size", 76);
        Divider();
        Tool("font-bold", "M3,1 H9 C14,1 14,6 11,8 C15,9 14,15 9,15 H3 Z M6,3 V7 H9 C11,7 11,3 9,3 Z M6,9 V13 H9 C12,13 12,9 9,9 Z");
        Tool("font-italic", "M6,1 H14 V3 H11 L7,13 H10 V15 H2 V13 H5 L9,3 H6 Z");
        Tool("font-underline", "M3,1 H5 V7 C5,11 11,11 11,7 V1 H13 V7 C13,14 3,14 3,7 Z M2,14 H14 V15.5 H2 Z");
        Tool("font-strikethrough", "M3,6 C1,0 12,-1 13,5 H11 C10,2 4,2 5,6 Z M1,7 H15 V9 H1 Z M13,10 C15,16 4,17 3,11 H5 C6,14 12,14 11,10 Z");
        Divider();
        Tool("para-align-left", "M1,2H15V3.6H1Z M1,6H11V7.6H1Z M1,10H15V11.6H1Z M1,14H10V15.6H1Z");
        Tool("para-align-center", "M1,2H15V3.6H1Z M3,6H13V7.6H3Z M1,10H15V11.6H1Z M3,14H13V15.6H3Z");
        Tool("para-align-right", "M1,2H15V3.6H1Z M5,6H15V7.6H5Z M1,10H15V11.6H1Z M6,14H15V15.6H6Z");
        Tool("para-align-justify", "M1,2H15V3.6H1Z M1,6H15V7.6H1Z M1,10H15V11.6H1Z M1,14H15V15.6H1Z");
        Divider();
        Tool("para-bullets", "M0,2H3V5H0Z M5,2.5H16V4H5Z M0,7H3V10H0Z M5,7.5H16V9H5Z M0,12H3V15H0Z M5,12.5H16V14H5Z");
        Tool("para-indent-decrease", "M1,1H15V2.5H1Z M1,14H15V15.5H1Z M8,5H15V6.5H8Z M8,10H15V11.5H8Z M1,8L6,4V12Z");
        Tool("para-indent-increase", "M1,1H15V2.5H1Z M1,14H15V15.5H1Z M8,5H15V6.5H8Z M8,10H15V11.5H8Z M6,8L1,4V12Z");
        Divider();
        var dialogs = Row();
        foreach (var group in tab.Groups.Where(g => g.Launcher is not null))
        {
            var button = new Button { Classes = { "quiet" }, Content = WordLanguage.Text(group.Header), Padding = new Thickness(9, 5) };
            button.Click += async (_, _) => { await group.Launcher!.ExecuteAsync(); Refresh(); };
            dialogs.Children.Add(button);
        }
        row.Children.Add(dialogs);
        var more = new ToggleButton { Classes = { "wordTool" }, Padding = new Thickness(10, 5), Content = WordLanguage.Text("More"), Margin = new Thickness(8, 0, 0, 0) };
        var scroll = new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            AllowAutoHide = false, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled };
        scroll.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            dialogs.IsVisible = width >= 970;
            bool compact = width < 790;
            row.Spacing = compact ? 1 : 4;
            foreach (var divider in row.Children.OfType<Border>())
                divider.Margin = new Thickness(compact ? 2 : 6, 0);
            foreach (var button in row.Children.OfType<Button>())
            {
                button.Width = compact ? 26 : 30;
                button.Padding = new Thickness(compact ? 4 : 6);
            }
            row.Children.OfType<ComboBox>().First().Width = Math.Clamp(width - 470, 95, 157);
        };
        var dock = new DockPanel();
        DockPanel.SetDock(more, Dock.Right);
        dock.Children.Add(more);
        dock.Children.Add(scroll);
        var panel = new StackPanel { Children = { Bar(dock) } };
        more.Click += (_, _) =>
        {
            if (panel.Children.Count > 1) panel.Children.RemoveAt(1);
            else if (standard.Build(tab) is { } full) panel.Children.Add(full);
        };
        return panel;
    }
}
