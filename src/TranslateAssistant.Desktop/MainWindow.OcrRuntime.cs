using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Core.Platform;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource runtimeLifetime = new();
    private readonly RuntimeSetup paddleRuntime = new("PaddleOCR");
    private readonly RuntimeSetup suryaRuntime = new("Surya");
    private readonly SemaphoreSlim paddlePreparation = new(1);
    private readonly string? initialProjectPath;
    private OcrRuntimeInstaller? runtimeInstaller;
    private bool? preparedPaddleProfile;
    private OcrDevice preferredPaddleDevice;
    private readonly SemaphoreSlim runtimeInstallation = new(1);
    private readonly SemaphoreSlim suryaPreparation = new(1);
    private bool openingWorkspace;

    private async void StartOcrSetup(object? sender, EventArgs args)
    {
        StartupVersion.Text = $"v{AppUpdateService.GetCurrentVersion().ToString(3)}";
        await OpenWorkspaceWhenReady();
    }

    private void DragStartup(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private void CloseStartup(object? sender, RoutedEventArgs args) => Close();

    private void ShowReaderWorkspace()
    {
        StartupPanel.IsVisible = false;
        StartupArtwork.Source = null;
        TransparencyLevelHint = [WindowTransparencyLevel.None];
        WindowDecorations = WindowDecorations.Full;
        CanResize = true;
        MinWidth = 850;
        MinHeight = 560;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        double scale = screen?.Scaling ?? 1;
        Width = Math.Clamp((screen?.WorkingArea.Width ?? 1280) / scale, MinWidth, 1280);
        Height = Math.Clamp((screen?.WorkingArea.Height ?? 880) / scale - 40, MinHeight, 840);
        if (screen is not null)
        {
            var area = screen.WorkingArea;
            Position = new PixelPoint(area.X + (int)((area.Width - Width * scale) / 2),
                area.Y + Math.Max(0, (int)((area.Height - Height * scale) / 2)));
        }
        WorkspaceShell.IsVisible = true;
        ReaderWorkspace.IsVisible = true;
    }

    private async void StartupRetryClicked(object? sender, RoutedEventArgs args) => await OpenWorkspaceWhenReady();

    private async void SelectStartupStorageClicked(object? sender, RoutedEventArgs args)
    {
        StartupStorageOptions.IsEnabled = false;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Ui.Text("选择 OCR 模型与 Python 环境存放目录")
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
                await SaveStartupStorage(new OcrStorage(path).Root);
        }
        catch (Exception error)
        {
            if (!closing)
                ShowStorageError(error.Message);
        }
        finally
        {
            StartupStorageOptions.IsEnabled = true;
        }
    }

    private async void DefaultStartupStorageClicked(object? sender, RoutedEventArgs args) => await SaveStartupStorage(null);

    private async Task SaveStartupStorage(string? path)
    {
        StartupStorageOptions.IsEnabled = false;
        try
        {
            if (path is not null)
                await Task.Run(new OcrStorage(path).Initialize, runtimeLifetime.Token);
            var selected = settings with
            {
                OcrDataDirectory = path,
                UseDefaultOcrStorage = path is null,
                UseGpuAcceleration = StartupAcceleration.IsChecked == true
            };
            await settingsStore.SaveAsync(selected, runtimeLifetime.Token);
            if (NeedsOcrStorageSelection(settings) || selected.OcrDataDirectory != settings.OcrDataDirectory)
            {
                ocrLogWindow?.Close();
                ocrDiagnostics = OpenOcrDiagnostics(selected);
            }
            settings = selected;
            await OpenWorkspaceWhenReady();
        }
        catch (Exception error)
        {
            if (!closing)
                ShowStorageError(error.Message);
        }
        finally
        {
            StartupStorageOptions.IsEnabled = true;
        }
    }

    private void ShowStorageError(string message)
    {
        if (!NeedsOcrStorageSelection(settings))
            ocrDiagnostics.Write("OCR 存储", message);
        StartupAcceleration.IsChecked = settings.UseGpuAcceleration;
        StartupStorageOptions.IsVisible = StartupStorageError.IsVisible = true;
        StartupStorageError.Text = message;
    }

    private static bool NeedsOcrStorageSelection(AppSettings configuration) =>
        OperatingSystem.IsWindows() && configuration.OcrDataDirectory is null && !configuration.UseDefaultOcrStorage;

    private async Task OpenWorkspaceWhenReady()
    {
        if (closing || openingWorkspace)
            return;

        openingWorkspace = true;
        StartupRetry.IsVisible = false;
        try
        {
            await PrepareWorkspace();
        }
        finally
        {
            openingWorkspace = false;
        }
    }

    private async Task PrepareWorkspace()
    {
        ShowReaderWorkspace();
        if (initialProjectPath is { } wordPath && Typesetting.WordFiles.Supports(wordPath))
            await OpenTypesetting(wordPath);
        else if (initialProjectPath is { } path)
            await OpenDocument(() => OpenPath(path));
    }

    private async Task<OcrRuntimeInstaller> EnsureRuntimeInstaller(CancellationToken token)
    {
        await runtimeInstallation.WaitAsync(token);
        try
        {
            if (runtimeInstaller is { } existing)
                return existing;
            bool storageChanged = false;
            if (NeedsOcrStorageSelection(settings))
            {
                var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                {
                    Title = Ui.Text("选择 OCR 模型与 Python 环境存放目录")
                });
                token.ThrowIfCancellationRequested();
                if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } selected)
                    throw new OperationCanceledException();
                var configuration = settings with { OcrDataDirectory = new OcrStorage(selected).Root };
                await settingsStore.SaveAsync(configuration, token);
                storageChanged = configuration.OcrDataDirectory != settings.OcrDataDirectory;
                settings = configuration;
            }
            if (storageChanged)
            {
                ocrLogWindow?.Close();
                ocrDiagnostics = OpenOcrDiagnostics(settings);
            }
            OcrStorage? storage = settings.OcrDataDirectory is { } directory ? new OcrStorage(directory) : null;
            if (storage is not null)
                await Task.Run(storage.Initialize, token);
            string scripts = InstalledFiles.ResourceDirectory("ocr");
            var installer = storage is null ? new OcrRuntimeInstaller(scripts) : new OcrRuntimeInstaller(scripts, storage);
            installer.Diagnostics = ocrDiagnostics;
            worker.Storage = suryaWorker.Storage = storage;
            preferredPaddleDevice = settings.UseGpuAcceleration && OperatingSystem.IsWindows() ? OcrDevice.DirectMl : OcrDevice.Cpu;
            runtimeInstaller = installer;
            return installer;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ocrDiagnostics.Write("OCR 存储", error.ToString());
            throw new InvalidOperationException(Ui.Format($"OCR 准备失败，请查看 OCR 日志。{error.Message}"), error);
        }
        finally
        {
            runtimeInstallation.Release();
        }
    }

    private IProgress<string> RuntimePreparationProgress(CancellationToken token) => new Progress<string>(stage =>
    {
        if (!closing && !token.IsCancellationRequested)
            StatusText.Text = stage;
    });

    private async Task<OcrProcessor> EnsureSuryaProcessorAsync(CancellationToken token, IProgress<string>? preparation = null)
    {
        preparation ??= RuntimePreparationProgress(token);
        preparation.Report(Ui.Text("检查运行环境"));
        var installer = await EnsureRuntimeInstaller(token);
        await suryaPreparation.WaitAsync(token);
        try
        {
            if (suryaRuntime.Ready && suryaWorker.IsProcessRunning)
                return surya;
            suryaRuntime.Ready = false;
            if (suryaWorker.ConfiguredRuntime is null)
                suryaWorker.UseInstalledRuntime(await installer.EnsureAsync(OcrEngine.Surya, preparation, token));
            suryaWorker.UseDevice(settings.UseGpuAcceleration && OperatingSystem.IsMacOS() ? OcrDevice.Mps : OcrDevice.Cpu);
            preparation.Report(Ui.Text("正在加载 Surya 模型，首次需要下载…"));
            await suryaWorker.PrepareAsync(token, preparation);
            suryaRuntime.Device = suryaWorker.Device;
            suryaRuntime.Ready = true;
            return surya;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ocrDiagnostics.Write("Surya", error.ToString());
            throw new InvalidOperationException(Ui.Format($"OCR 准备失败，请查看 OCR 日志。{error.Message}"), error);
        }
        finally
        {
            suryaPreparation.Release();
        }
    }

    private async Task<OcrProcessor> GetPaddleProcessorAsync(bool korean, CancellationToken token, IProgress<string>? preparation = null)
    {
        preparation ??= RuntimePreparationProgress(token);
        preparation.Report(Ui.Text("检查运行环境"));
        await EnsureRuntimeInstaller(token);
        await EnsurePaddleProfileAsync(korean, preparation, token);
        return ocr;
    }

    private async Task EnsurePaddleProfileAsync(bool korean, IProgress<string> progress, CancellationToken token)
    {
        await paddlePreparation.WaitAsync(token);
        try
        {
            if (preparedPaddleProfile == korean && worker.IsProcessRunning)
                return;
            paddleRuntime.Ready = false;

            if (preparedPaddleProfile is null)
            {
                if (worker.ConfiguredRuntime is null)
                {
                    var installer = runtimeInstaller ?? throw new InvalidOperationException(Ui.Text("OCR 存储尚未准备好。"));
                    worker.UseInstalledRuntime(await installer.EnsureAsync(OcrEngine.Paddle, progress, token));
                }
            }
            else if (preparedPaddleProfile != korean)
            {
                await worker.ReleaseProcessAsync(token);
            }
            if (preparedPaddleProfile != korean)
                worker.UseDevice(preferredPaddleDevice);
            progress.Report(korean ? Ui.Text("正在准备 PP-OCRv5 韩文模型…") : Ui.Text("正在准备 PP-OCRv5 模型…"));
            await worker.PrepareAsync(token, progress, korean: korean);
            preparedPaddleProfile = korean;
            paddleRuntime.Device = worker.Device;
            paddleRuntime.Ready = true;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            ocrDiagnostics.Write("PaddleOCR", error.ToString());
            throw new InvalidOperationException(Ui.Format($"OCR 准备失败，请查看 OCR 日志。{error.Message}"), error);
        }
        finally
        {
            paddlePreparation.Release();
        }
    }

    private async Task StopOcrSetup()
    {
        await runtimeLifetime.CancelAsync();
        runtimeLifetime.Dispose();
    }

    private static string DeviceLabel(OcrDevice device) => device switch
    {
        OcrDevice.DirectMl => "GPU / DirectML",
        OcrDevice.Mps => "GPU / Metal",
        _ => "CPU"
    };

    private sealed class RuntimeSetup(string name)
    {
        public string Name { get; } = name;
        public bool Ready { get; set; }
        public OcrDevice Device { get; set; }
    }
}
