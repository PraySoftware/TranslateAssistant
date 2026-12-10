using Avalonia.Interactivity;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private ApplicationLogWindow? applicationLogWindow;

    private void ApplicationLogClicked(object? sender, RoutedEventArgs e)
    {
        if (closing)
            return;
        if (applicationLogWindow is { } open)
        {
            open.Activate();
            return;
        }
        var viewer = new ApplicationLogWindow(App.Log);
        applicationLogWindow = viewer;
        viewer.Closed += (_, _) => applicationLogWindow = null;
        viewer.Show(this);
    }
}
