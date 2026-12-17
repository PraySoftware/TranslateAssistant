using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly AppSettingsStore settingsStore;
    private readonly AssistantCredentialStore credentialStore = new();
    private AppSettings settings = new();
    private AiProvider[] configured = [];
    private bool useCredentialStore;
    private bool assistantKeyLoaded;
    private string? credentialError;
    private AiProvider[] ActiveProviders()
    {
        EnsureAssistantKeyLoaded();
        return AiProvider.Resolve(configured);
    }
    internal static void ReportProviderFailure(string details) => App.Log.Write("AI", "服务请求", "失败", details);

    private void EnsureAssistantKeyLoaded()
    {
        if (!useCredentialStore || assistantKeyLoaded)
            return;
        assistantKeyLoaded = true;
        LoadAssistantKey();
    }

    private void LoadAssistantKey()
    {
        try { configured = credentialStore.LoadProviders(); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            App.Log.Write("设置", "读取 AI 凭据", "失败", level: LogLevel.Error, error: error);
            credentialError = error.Message;
        }
    }

    private async void SettingsClicked(object? sender, RoutedEventArgs e) => await ShowSettings();

    private async void ProviderSettingsClicked(object? sender, RoutedEventArgs e) =>
        await ShowSettings(window => window.FocusProviderSettings());

    private async Task ShowSettings(Action<SettingsWindow>? focus = null)
    {
        if (busyWithFile || closing)
            return;

        EnsureAssistantKeyLoaded();
        DocumentSession? document = session;
        int? projectDpi = document?.ProjectPath is not null ? document.State.Dpi : null;
        string paddleDevice = $"PaddleOCR {RuntimeDeviceStatus(paddleRuntime, worker)}";
        var dialog = new SettingsWindow(settings, projectDpi,
            Ui.Format($"当前设备 · {paddleDevice} · Surya {RuntimeDeviceStatus(suryaRuntime, suryaWorker)}"), configured, credentialError);
        if (focus is not null)
            dialog.Opened += (_, _) => focus(dialog);
        if (await dialog.ShowDialog<SettingsResult?>(this) is not { } result)
            return;

        using var trace = App.Log.Begin("设置", "保存偏好");
        busyWithFile = true;
        SetControls();
        try
        {
            bool needsRestart = result.Defaults.UseGpuAcceleration != settings.UseGpuAcceleration ||
                result.Defaults.OcrDataDirectory != settings.OcrDataDirectory;
            bool languageChanged = result.Defaults.UiLanguage != settings.UiLanguage;
            if (!result.Providers.SequenceEqual(configured))
            {
                await Task.Run(() => credentialStore.SaveProviders(result.Providers));
                configured = result.Providers;
                credentialError = null;
            }
            await settingsStore.SaveAsync(result.Defaults);
            bool layerDefaultsChanged = settings.ShowOcrBounds != result.Defaults.ShowOcrBounds ||
                settings.ShowHoverTranslation != result.Defaults.ShowHoverTranslation;
            var previous = settings;
            settings = result.Defaults;
            if (previous.WheelPageTurn != settings.WheelPageTurn)
                ResetWheelGates();
            if (word is not null)
            {
                typesetting!.ApplyPreferences(previous);
                if (previous.Word.FullWidth != settings.Word.FullWidth) SetWordWidth(settings.Word.FullWidth);
                if (previous.WordOutlineOnOpen != settings.WordOutlineOnOpen) SetSourceOutline(settings.WordOutlineOnOpen);
                typesetting!.RefreshBindings();
            }
            ApplyAppearance();
            ApplyPaperAppearance(previous);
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
            trace.Complete($"需要重启 {needsRestart || languageChanged}");
            StatusText.Text = languageChanged
                ? Ui.Text("设置已保存。重启应用以切换界面语言。")
                : needsRestart ? Ui.Text("设置已保存，设备和存储位置将在重启后应用") : Ui.Text("设置已保存");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            StatusText.Text = Ui.Format($"设置保存失败。{error.Message}");
        }
        finally
        {
            if (WordWorkspace.IsVisible) SourceHint.Text = StatusText.Text;
            busyWithFile = false;
            SetControls();
        }
    }
    private static string RuntimeDeviceStatus(RuntimeSetup runtime, TranslateAssistant.Core.Ocr.OcrWorker target) =>
        runtime.Ready && target.IsProcessRunning ? DeviceLabel(target.Device) : Ui.Text("未加载（按需准备）");

    private void WatchPdfAccent()
    {
        // 设置窗口预览和取消配色时会直接更新共享笔刷，不一定会切换明暗主题。
        foreach (var key in new[] { "Light.ReaderAccent", "Dark.ReaderAccent" })
        {
            var accent = App.Palette[key].Brush;
            accent.PropertyChanged += AccentChanged;
            Closed += (_, _) => accent.PropertyChanged -= AccentChanged;
        }

        void AccentChanged(object? sender, Avalonia.AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == SolidColorBrush.ColorProperty)
                InvalidatePdfOverlays();
        }
    }

    private void InvalidatePdfOverlays()
    {
        PageCanvas.InvalidateVisual();
        SourcePage.InvalidateVisual();
    }

    private void ApplyAppearance()
    {
        MaterialMotion.Reduced = settings.ReduceMotion;
        MaterialMotion.ApplyReducedMotionClass(this);
        App.SetAppearance(settings.Appearance);
        App.ApplyPalette(settings.PaletteColors);
        SystemAppearanceMenu.IsChecked = settings.Appearance == AppAppearance.System;
        LightAppearanceMenu.IsChecked = settings.Appearance == AppAppearance.Light;
        DarkAppearanceMenu.IsChecked = settings.Appearance == AppAppearance.Dark;
    }

    private async void AppearanceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string name } || !Enum.TryParse(name, out AppAppearance appearance) ||
            appearance == settings.Appearance || busyWithFile || closing)
        {
            ApplyAppearance();
            return;
        }

        await SaveDisplaySettings(settings with { Appearance = appearance });
    }

    private async Task SaveDisplaySettings(AppSettings next)
    {
        var previous = settings;
        busyWithFile = true;
        SetControls();
        try
        {
            await settingsStore.SaveAsync(next);
            settings = next;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            (WordWorkspace.IsVisible ? SourceHint : StatusText).Text = Ui.Format($"设置保存失败。{error.Message}");
        }
        finally
        {
            busyWithFile = false;
            if (next.Appearance != previous.Appearance) ApplyAppearance();
            if (next.InspectorWidth != previous.InspectorWidth && Inspector.IsVisible)
                InspectorColumn.Width = new GridLength(settings.InspectorWidth);
            ApplyPaperAppearance(previous);
            SetControls();
        }
    }

    private MenuItem[] PaperMenuItems => [OriginalPaperMenu, SepiaPaperMenu, DimmedPaperMenu, NightPaperMenu];

    private async void PaperClicked(object? sender, RoutedEventArgs e) =>
        await ChangePaper((PaperAppearance)Array.IndexOf(PaperMenuItems, (MenuItem)sender!));

    private async void CyclePaperClicked(object? sender, RoutedEventArgs e) =>
        await ChangePaper((PaperAppearance)(((int)settings.PaperAppearance + 1) % PaperMenuItems.Length));

    private async Task ChangePaper(PaperAppearance appearance)
    {
        if (busyWithFile || closing || appearance == settings.PaperAppearance)
        {
            ApplyPaperAppearance(settings);
            return;
        }
        await SaveDisplaySettings(settings with { PaperAppearance = appearance });
    }

    private async void PreservePdfImagesClicked(object? sender, RoutedEventArgs e)
    {
        if (busyWithFile || closing) return;
        await SaveDisplaySettings(settings with { PreservePdfImagesInNightPaper = !settings.PreservePdfImagesInNightPaper });
    }

    private void ApplyPaperAppearance(AppSettings? previous = null)
    {
        var appearance = settings.PaperAppearance;
        var items = PaperMenuItems;
        var selected = items[(int)appearance];
        foreach (var item in items) item.IsChecked = item == selected;
        PreservePdfImagesMenu.IsChecked = settings.PreservePdfImagesInNightPaper;
        if (SamePdfPaper(previous, settings)) return;

        if (previous?.PaperAppearance != appearance)
        {
            var label = appearance == PaperAppearance.Night ? Ui.Text("夜间") : (string)selected.Header!;
            ReaderPaperButton.Content = WordPaperButton.Content = Ui.Format($"纸面：{label}");
            PageCanvas.PaperAppearance = SourcePage.PaperAppearance = appearance;
            var (r, g, b) = PaperToneFilter.PaperRgb(appearance);
            ((SolidColorBrush)Resources["PaperBackground"]!).Color = Color.FromRgb(r, g, b);
            typesetting?.ApplyPaperAppearance();
        }

        if (session is null) return;
        RefreshPaperThumbnails();
        if (WordWorkspace.IsVisible)
            _ = RenderSource(refreshPaper: true);
        if (!WordWorkspace.IsVisible || PageCanvas.RawRaster != null)
            _ = RenderPage(refreshPaper: true);
    }

    private static bool SamePdfPaper(AppSettings? previous, AppSettings current) =>
        previous?.PaperAppearance == current.PaperAppearance &&
        (current.PaperAppearance != PaperAppearance.Night ||
         previous.PreservePdfImagesInNightPaper == current.PreservePdfImagesInNightPaper);
}
