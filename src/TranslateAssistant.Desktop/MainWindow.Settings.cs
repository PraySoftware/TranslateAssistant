using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly AppSettingsStore settingsStore = new();
    private AppSettings settings = new();

    private async void SettingsClicked(object? sender, RoutedEventArgs e) => await ShowSettings();

    private async Task ShowSettings()
    {
        if (busyWithFile || closing)
            return;

        DocumentSession? document = session;
        int? projectDpi = document?.ProjectPath is not null ? document.State.Dpi : null;
        var dialog = new SettingsWindow(settings, projectDpi);
        if (await dialog.ShowDialog<SettingsResult?>(this) is not { } result)
            return;

        busyWithFile = true;
        SetControls();
        try
        {
            await settingsStore.SaveAsync(result.Defaults);
            settings = result.Defaults;
            if (document is not null && ReferenceEquals(document, session))
            {
                int dpi = result.ProjectDpi ?? settings.PageOcrDpi;
                ProjectState view = document.State;
                document.SetView(view.CurrentPage, view.Zoom, view.FitToWindow, dpi);
            }
            StatusText.Text = "设置已保存";
        }
        catch (Exception error)
        {
            StatusText.Text = $"设置保存失败。{error.Message}";
        }
        finally
        {
            busyWithFile = false;
            SetControls();
        }
    }
}
