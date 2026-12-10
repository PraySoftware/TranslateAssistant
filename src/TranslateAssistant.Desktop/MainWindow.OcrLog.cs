using System.Runtime.InteropServices;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private OcrDiagnosticLog ocrDiagnostics;
    private OcrLogWindow? ocrLogWindow;

    private OcrDiagnosticLog OpenOcrDiagnostics(AppSettings configuration)
    {
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(localData))
            localData = Path.GetTempPath();
        string root = configuration.OcrDataDirectory ?? Path.Combine(localData, "TranslateAssistant", "ocr");
        var diagnostics = new OcrDiagnosticLog(Path.Combine(root, "logs", "ocr.log"));
        worker.Diagnostics = suryaWorker.Diagnostics = diagnostics;
        StartupLogButton.IsEnabled = !NeedsOcrStorageSelection(configuration);
        if (StartupLogButton.IsEnabled)
        {
            var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3);
            diagnostics.Write(Ui.Text("应用"), $"TranslateAssistant {version} · {RuntimeInformation.OSDescription.Trim()} " +
                Ui.Format($"({RuntimeInformation.OSArchitecture}) · 逻辑处理器 {Environment.ProcessorCount}"));
        }
        return diagnostics;
    }

    private void OcrLogClicked(object? sender, RoutedEventArgs e)
    {
        if (closing)
            return;
        if (ocrLogWindow is { } open)
        {
            open.Activate();
            return;
        }
        var viewer = new OcrLogWindow(ocrDiagnostics);
        ocrLogWindow = viewer;
        viewer.Closed += (_, _) => ocrLogWindow = null;
        viewer.Show(this);
    }
}
