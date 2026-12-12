using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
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
    private Task? startupTask;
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

        if (NeedsOcrStorageSelection(settings))
        {
            StartupAcceleration.IsChecked = settings.UseGpuAcceleration;
            StartupStorageOptions.IsVisible = true;
            return;
        }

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
        StartupStorageOptions.IsVisible = StartupStorageError.IsVisible = false;
        OcrStorage? storage = null;
        try
        {
            if (settings.OcrDataDirectory is { } directory)
            {
                storage = new OcrStorage(directory);
                await Task.Run(storage.Initialize, runtimeLifetime.Token);
            }
        }
        catch (OperationCanceledException) when (closing) { return; }
        catch (Exception error)
        {
            if (!closing)
                ShowStorageError(error.Message);
            return;
        }
        if (closing)
            return;

        string scripts = InstalledFiles.ResourceDirectory("ocr");
        var installer = storage is null ? new OcrRuntimeInstaller(scripts) : new OcrRuntimeInstaller(scripts, storage);
        installer.Diagnostics = ocrDiagnostics;
        runtimeInstaller = installer;
        worker.Storage = suryaWorker.Storage = storage;
        preferredPaddleDevice = settings.UseGpuAcceleration && OperatingSystem.IsWindows() ? OcrDevice.DirectMl : OcrDevice.Cpu;
        bool korean = settings.KoreanOcr;
        startupTask = Task.WhenAll(
            PrepareRuntime(paddleRuntime, OcrEngine.Paddle, worker, PaddleStartupRow, installer, korean),
            PrepareRuntime(suryaRuntime, OcrEngine.Surya, suryaWorker, SuryaStartupRow, installer));
        await startupTask;
        if (closing)
            return;
        if (!paddleRuntime.Ready || !suryaRuntime.Ready)
        {
            StartupRetry.IsVisible = true;
            return;
        }

        ShowReaderWorkspace();
        if (initialProjectPath is { } wordPath && Typesetting.WordFiles.Supports(wordPath))
            await OpenTypesetting(wordPath);
        else if (initialProjectPath is { } path)
            await OpenDocument(() => OpenPath(path));
    }

    private async Task PrepareRuntime(RuntimeSetup state, OcrEngine engine, OcrWorker target, StackPanel row,
        OcrRuntimeInstaller installer, bool korean = false)
    {
        if (state.Ready)
            return;

        using var trace = App.Log.Begin("OCR", "准备运行环境", state.Name);
        state.Error = null;
        state.Stage = Ui.Text("正在准备运行环境…");
        ShowRuntimeSetup(state, row);
        try
        {
            IProgress<string> progress = new Progress<string>(stage =>
            {
                if (state.Stage is null || closing)
                    return;
                state.Stage = stage;
                ShowRuntimeSetup(state, row);
            });
            if (engine == OcrEngine.Paddle)
                await EnsurePaddleProfileAsync(korean, progress, runtimeLifetime.Token);
            else
            {
                if (target.ConfiguredRuntime is null)
                    target.UseInstalledRuntime(await installer.EnsureAsync(engine, progress, runtimeLifetime.Token));
                target.UseDevice(settings.UseGpuAcceleration && OperatingSystem.IsMacOS() ? OcrDevice.Mps : OcrDevice.Cpu);
                progress.Report(Ui.Text("正在加载 Surya 模型，首次需要下载…"));
                await target.PrepareAsync(runtimeLifetime.Token, progress);
            }
            state.Device = target.Device;
            state.Ready = true;
            trace.Complete(DeviceLabel(target.Device));
        }
        catch (OperationCanceledException) when (runtimeLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            trace.Fail(error);
            state.Error = error.Message;
            ocrDiagnostics.Write(state.Name, $"启动准备失败 · {error.GetType().Name}");
        }
        finally
        {
            state.Stage = null;
            if (!closing)
                ShowRuntimeSetup(state, row);
        }
    }

    private async Task<OcrProcessor> GetPaddleProcessorAsync(bool korean, CancellationToken token, IProgress<string>? preparation = null)
    {
        preparation ??= new Progress<string>(stage =>
        {
            if (!closing && !token.IsCancellationRequested && runningOcr is not null)
                StatusText.Text = stage;
        });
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
        }
        finally
        {
            paddlePreparation.Release();
        }
    }

    private void ShowRuntimeSetup(RuntimeSetup state, StackPanel row)
    {
        string detail = state.Stage ?? (state.Ready ? Ui.Format($"已就绪 · {DeviceLabel(state.Device)}") : Ui.Text("准备失败"));
        var name = new TextBlock
        {
            Text = state.Name, Classes = { "engineName" }, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center
        };
        var status = new TextBlock
        {
            Text = detail, Classes = { "engineStatus" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        Grid.SetColumn(status, 1);
        heading.Children.Add(name);
        heading.Children.Add(status);
        row.Children.Clear();
        row.Children.Add(heading);
        if (state.Stage is not null)
            row.Children.Add(new ProgressBar { Classes = { "startupProgress" }, IsIndeterminate = true });
        if (state.Error is { } error)
        {
            var errorText = new TextBlock
            {
                Text = error, Classes = { "engineError" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis
            };
            ToolTip.SetTip(errorText, error);
            row.Children.Add(errorText);
        }
    }

    private async Task StopOcrSetup()
    {
        await runtimeLifetime.CancelAsync();
        if (startupTask is { } task)
            await task;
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
        public string? Stage { get; set; }
        public string? Error { get; set; }
    }
}
