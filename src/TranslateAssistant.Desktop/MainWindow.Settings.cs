using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly AppSettingsStore settingsStore = new();
    private readonly AssistantCredentialStore credentialStore = new();
    private AppSettings settings = new();
    private string deepSeekKey = string.Empty;
    private string? credentialError;
    private string AssistantApiKey => string.IsNullOrWhiteSpace(deepSeekKey)
        ? Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY") ?? "" : deepSeekKey;

    private void LoadAssistantKey()
    {
        try { deepSeekKey = credentialStore.Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        { credentialError = error.Message; }
    }

    private async void SettingsClicked(object? sender, RoutedEventArgs e) => await ShowSettings();

    private async Task ShowSettings(bool focusShortcuts = false)
    {
        if (busyWithFile || closing)
            return;

        DocumentSession? document = session;
        int? projectDpi = document?.ProjectPath is not null ? document.State.Dpi : null;
        string paddleDevice = $"PaddleOCR {DeviceLabel(worker.Device)}";
        var dialog = new SettingsWindow(settings, projectDpi,
            $"当前设备 · {paddleDevice} · Surya {DeviceLabel(suryaWorker.Device)}", deepSeekKey, credentialError);
        if (focusShortcuts)
            dialog.Opened += (_, _) => dialog.FocusShortcutSettings();
        if (await dialog.ShowDialog<SettingsResult?>(this) is not { } result)
            return;

        busyWithFile = true;
        SetControls();
        try
        {
            bool needsRestart = result.Defaults.UseGpuAcceleration != settings.UseGpuAcceleration ||
                result.Defaults.OcrDataDirectory != settings.OcrDataDirectory;
            if (result.DeepSeekKey != deepSeekKey)
            {
                await Task.Run(() => credentialStore.Save(result.DeepSeekKey));
                deepSeekKey = result.DeepSeekKey;
                credentialError = null;
            }
            await settingsStore.SaveAsync(result.Defaults);
            bool layerDefaultsChanged = settings.ShowOcrBounds != result.Defaults.ShowOcrBounds ||
                settings.ShowHoverTranslation != result.Defaults.ShowHoverTranslation;
            settings = result.Defaults;
            if (layerDefaultsChanged)
                LoadLayerDefaults();
            UpdateShortcutToolTips();
            RefreshReaderLayers();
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
