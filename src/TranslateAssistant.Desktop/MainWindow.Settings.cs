using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly AppSettingsStore settingsStore = new();
    private AppSettings settings = new();
    private string deepSeekKey = string.Empty;

    private async void SettingsClicked(object? sender, RoutedEventArgs e) => await ShowSettings();

    private async Task ShowSettings()
    {
        if (busyWithFile || closing)
            return;

        DocumentSession? document = session;
        int? projectDpi = document?.ProjectPath is not null ? document.State.Dpi : null;
        string paddleDevice = $"PaddleOCR {DeviceLabel(worker.Device)}";
        var dialog = new SettingsWindow(settings, projectDpi,
            $"当前设备 · {paddleDevice} · Surya {DeviceLabel(suryaWorker.Device)}", deepSeekKey);
        if (await dialog.ShowDialog<SettingsResult?>(this) is not { } result)
            return;

        busyWithFile = true;
        SetControls();
        try
        {
            bool needsRestart = result.Defaults.UseGpuAcceleration != settings.UseGpuAcceleration ||
                result.Defaults.OcrDataDirectory != settings.OcrDataDirectory;
            await settingsStore.SaveAsync(result.Defaults);
            settings = result.Defaults;
            deepSeekKey = result.DeepSeekKey;
            if (document is not null && ReferenceEquals(document, session))
            {
                int dpi = result.ProjectDpi ?? settings.PageOcrDpi;
                ProjectState view = document.State;
                document.SetView(view.CurrentPage, view.Zoom, view.FitToWindow, dpi);
            }
            StatusText.Text = needsRestart ? "设置已保存，设备和存储位置将在重启后应用" : "设置已保存";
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
