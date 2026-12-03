using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource runtimeLifetime = new();
    private readonly RuntimeSetup paddleRuntime = new("PaddleOCR");
    private readonly RuntimeSetup suryaRuntime = new("Surya");
    private readonly string? initialProjectPath;
    private Task? startupTask;
    private bool openingWorkspace;

    private async void StartOcrSetup(object? sender, EventArgs args) => await OpenWorkspaceWhenReady();

    private async void StartupRetryClicked(object? sender, RoutedEventArgs args) => await OpenWorkspaceWhenReady();

    private async void SelectStartupStorageClicked(object? sender, RoutedEventArgs args)
    {
        StartupStorageOptions.IsEnabled = false;
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择 OCR 模型与 Python 环境存放目录"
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
        StartupAcceleration.IsChecked = settings.UseGpuAcceleration;
        StartupStorageOptions.IsVisible = StartupStorageError.IsVisible = true;
        StartupStorageError.Text = message;
    }

    private async Task OpenWorkspaceWhenReady()
    {
        if (closing || openingWorkspace)
            return;

        if (OperatingSystem.IsWindows() && settings.OcrDataDirectory is null && !settings.UseDefaultOcrStorage)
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

        string scripts = Path.Combine(AppContext.BaseDirectory, "ocr");
        var installer = storage is null ? new OcrRuntimeInstaller(scripts) : new OcrRuntimeInstaller(scripts, storage);
        worker.Storage = suryaWorker.Storage = storage;
        startupTask = Task.WhenAll(
            PrepareRuntime(paddleRuntime, OcrEngine.Paddle, worker, PaddleStartupRow, installer),
            PrepareRuntime(suryaRuntime, OcrEngine.Surya, suryaWorker, SuryaStartupRow, installer));
        await startupTask;
        if (closing)
            return;
        if (!paddleRuntime.Ready || !suryaRuntime.Ready)
        {
            StartupRetry.IsVisible = true;
            return;
        }

        StartupPanel.IsVisible = false;
        ReaderWorkspace.IsVisible = true;
        if (initialProjectPath is { } path)
            await OpenDocument(() => OpenPath(path));
    }

    private async Task PrepareRuntime(RuntimeSetup state, OcrEngine engine, OcrWorker target, StackPanel row,
        OcrRuntimeInstaller installer)
    {
        if (state.Ready)
            return;

        state.Error = null;
        state.Stage = "正在准备运行环境…";
        ShowRuntimeSetup(state, row);
        try
        {
            if (target.ConfiguredRuntime is null)
            {
                var progress = new Progress<string>(stage =>
                {
                    if (state.Stage is null || state.LoadingModels || closing)
                        return;
                    state.Stage = stage;
                    ShowRuntimeSetup(state, row);
                });
                target.UseInstalledRuntime(await installer.EnsureAsync(engine, progress, runtimeLifetime.Token));
            }
            target.UseDevice(!settings.UseGpuAcceleration ? OcrDevice.Cpu : engine switch
            {
                OcrEngine.Paddle when OperatingSystem.IsWindows() => OcrDevice.DirectMl,
                OcrEngine.Surya when OperatingSystem.IsMacOS() => OcrDevice.Mps,
                _ => OcrDevice.Cpu
            });
            state.LoadingModels = true;
            state.Stage = "正在加载模型，首次需要下载…";
            ShowRuntimeSetup(state, row);
            var modelProgress = new Progress<string>(stage =>
            {
                if (closing || !state.LoadingModels)
                    return;
                state.Stage = stage;
                ShowRuntimeSetup(state, row);
            });
            await target.PrepareAsync(runtimeLifetime.Token, modelProgress);
            state.Device = target.Device;
            state.Ready = true;
        }
        catch (OperationCanceledException) when (runtimeLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            state.Error = error.Message;
        }
        finally
        {
            state.Stage = null;
            state.LoadingModels = false;
            if (!closing)
                ShowRuntimeSetup(state, row);
        }
    }

    private void ShowRuntimeSetup(RuntimeSetup state, StackPanel row)
    {
        string detail = state.Stage ?? (state.Ready ? $"已就绪 · {DeviceLabel(state.Device)}" : "准备失败");
        var name = new TextBlock
        {
            Text = state.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center
        };
        var status = new TextBlock
        {
            Text = detail, Foreground = MutedText, FontSize = 12, VerticalAlignment = VerticalAlignment.Center
        };
        var heading = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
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
                Text = error, Foreground = OutlineDifference, FontSize = 12, TextWrapping = TextWrapping.Wrap,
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
        public bool LoadingModels { get; set; }
        public string? Stage { get; set; }
        public string? Error { get; set; }
    }
}
