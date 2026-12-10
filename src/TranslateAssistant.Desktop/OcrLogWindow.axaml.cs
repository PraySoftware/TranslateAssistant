using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Desktop;

public sealed partial class OcrLogWindow : Window
{
    private readonly OcrDiagnosticLog? diagnostics;

    public OcrLogWindow() => InitializeComponent();

    public OcrLogWindow(OcrDiagnosticLog diagnostics) : this()
    {
        this.diagnostics = diagnostics;
        LogLocation.Text = diagnostics.Path;
        ToolTip.SetTip(LogLocation, diagnostics.Path);
        Opened += async (_, _) => await Refresh();
    }

    private async void RefreshClicked(object? sender, RoutedEventArgs e) => await Refresh();

    private async Task Refresh()
    {
        if (diagnostics is null)
            return;
        RefreshButton.IsEnabled = false;
        try
        {
            string text = await Task.Run(diagnostics.Read);
            if (LogText.Text != text)
            {
                LogText.Text = text;
                LogText.CaretIndex = text.Length;
            }
            ExportButton.IsEnabled = text.Length > 0;
            LogStatus.Text = text.Length == 0 ? Ui.Text("暂无 OCR 日志。") : Ui.Format($"已刷新 · {DateTime.Now:T}");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (diagnostics is null)
            return;
        ExportButton.IsEnabled = RefreshButton.IsEnabled = false;
        try
        {
            using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Ui.Text("导出 OCR 日志"),
                SuggestedFileName = $"TranslateAssistant-OCR-{DateTime.Now:yyyyMMdd-HHmmss}.txt",
                DefaultExtension = "txt",
                FileTypeChoices = [new FilePickerFileType(Ui.Text("纯文本 (TXT)")) { Patterns = ["*.txt"] }],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的日志保存位置。"));
            if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Ui.Text("请选择 .txt 文件。"));
            string text = await Task.Run(diagnostics.Read);
            await File.WriteAllTextAsync(path, text, Encoding.UTF8);
            LogStatus.Text = Ui.Format($"已导出 {file.Name}");
        }
        catch (Exception error)
        {
            LogStatus.Text = Ui.Format($"导出失败。{error.Message}");
        }
        finally
        {
            ExportButton.IsEnabled = RefreshButton.IsEnabled = true;
        }
    }
}
