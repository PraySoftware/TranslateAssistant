using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private NativeMenu? readerNativeMenu;

    private void ConfigureNativeReaderMenu()
    {
        if (!OperatingSystem.IsMacOS())
            return;

        // Keep one set of commands, enablement rules, and customized shortcuts for both menu presenters.
        readerNativeMenu = CreateNativeMenu(ReaderMenu, null);
        NativeMenu.SetMenu(this, readerNativeMenu);
        ReaderMenu.IsVisible = false;
    }

    private NativeMenu CreateNativeMenu(ItemsControl source, MenuItem? parent)
    {
        var menu = new NativeMenu();
        foreach (object? entry in source.Items)
        {
            if (entry is Separator)
            {
                menu.Items.Add(new NativeMenuItemSeparator());
                continue;
            }
            if (entry is not MenuItem item)
                continue;

            var native = new NativeMenuItem();
            menu.Items.Add(native);
            if (item.Items.Count > 0)
                native.Menu = CreateNativeMenu(item, item);
            else
                native.Click += (_, _) => item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

            item.PropertyChanged += (_, _) => UpdateItem();
            if (parent is not null)
                parent.PropertyChanged += (_, _) => UpdateItem();
            ReaderWorkspace.PropertyChanged += (_, args) =>
            {
                if (args.Property == IsVisibleProperty)
                    UpdateItem();
            };
            UpdateItem();

            void UpdateItem()
            {
                native.Header = item.Header as string ?? "";
                bool availableDuringStartup = item == HelpMenu || item == ManualMenu || item == ApplicationLogMenu;
                native.IsEnabled = (ReaderWorkspace.IsVisible || availableDuringStartup) && item.IsEnabled && (parent?.IsEnabled ?? true);
                native.IsChecked = item.IsChecked;
                native.ToggleType = item.ToggleType;
                native.Gesture = item.InputGesture is { } gesture &&
                    (gesture.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) != 0
                        ? gesture : null;
            }
        }
        return menu;
    }
}
