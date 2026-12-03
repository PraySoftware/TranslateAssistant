using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource runtimeLifetime = new();
    private readonly RuntimeSetup paddleRuntime = new("PaddleOCR");
    private readonly RuntimeSetup suryaRuntime = new("Surya");
    private readonly string? initialProjectPath;
    private Task? startupTask;

    private async void StartOcrSetup(object? sender, EventArgs args) => await OpenWorkspaceWhenReady();

    private async void StartupRetryClicked(object? sender, RoutedEventArgs args) => await OpenWorkspaceWhenReady();

    private async Task OpenWorkspaceWhenReady()
    {
        if (closing || startupTask is { IsCompleted: false })
            return;

        StartupRetry.IsVisible = false;
        startupTask = Task.WhenAll(
            PrepareRuntime(paddleRuntime, OcrEngine.Paddle, worker, PaddleStartupRow),
            PrepareRuntime(suryaRuntime, OcrEngine.Surya, suryaWorker, SuryaStartupRow));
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

    private async Task PrepareRuntime(RuntimeSetup state, OcrEngine engine, OcrWorker target, StackPanel row)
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
                var installer = new OcrRuntimeInstaller(Path.Combine(AppContext.BaseDirectory, "ocr"));
                target.UseInstalledRuntime(await installer.EnsureAsync(engine, progress, runtimeLifetime.Token));
            }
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
        string detail = state.Stage ?? (state.Ready ? "已就绪" : "准备失败");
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

    private sealed class RuntimeSetup(string name)
    {
        public string Name { get; } = name;
        public bool Ready { get; set; }
        public bool LoadingModels { get; set; }
        public string? Stage { get; set; }
        public string? Error { get; set; }
    }
}
