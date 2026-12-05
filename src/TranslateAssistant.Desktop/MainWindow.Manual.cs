using Avalonia.Interactivity;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private ManualWindow? manualWindow;

    private void ManualClicked(object? sender, RoutedEventArgs e)
    {
        if (closing)
            return;
        if (manualWindow is { } open)
        {
            open.Activate();
            return;
        }

        var window = new ManualWindow(StartupPanel.IsVisible ? "startup" : "start");
        manualWindow = window;
        window.Closed += (_, _) => manualWindow = null;
        window.Show(this);
    }
}
