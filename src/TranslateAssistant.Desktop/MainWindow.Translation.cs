using Avalonia.Interactivity;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private void SetTranslationControls()
    {
        ExportTranslationButton.IsEnabled = !busyWithFile && !closing && session?.HasConfirmedTranslations == true;
        BatchImportButton.IsEnabled = ExportTranslationButton.IsEnabled && !wordCommandRunning;
        QaMenu.IsEnabled = session is not null && !busyWithFile && !closing;
        BatchTranslateMenu.IsEnabled = QaMenu.IsEnabled && runningBatchTranslation is null;
        BatchTranslationStatus.IsVisible = runningBatchTranslation is not null;
        ShortcutStrip.IsVisible = runningBatchTranslation is null;
    }

    private async void ExportTranslationClicked(object? sender, RoutedEventArgs e) => await ExportTranslation();

    private async Task ExportTranslation()
    {
        if (session is not DocumentSession document || busyWithFile || closing || IsSaving)
            return;

        var options = await PickExportOptions(document);
        if (options is null || !ReferenceEquals(session, document)) return;
        string extension = options.Format is TranslationExportFormat.PlainText or TranslationExportFormat.BilingualText ? "txt" : "md";
        using var trace = App.Log.Begin("工程", "导出译文", $"工程 {document.DiagnosticId}");
        busyWithFile = true;
        SetControls();
        try
        {
            byte[] translations = await Task.Run(() => document.BuildTranslationExport(options), document.Lifetime);
            if (translations.Length == 0)
            {
                trace.Complete("没有已确认译文");
                StatusText.Text = Ui.Text("没有可导出的已确认译文。");
                return;
            }

            using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Ui.Text("导出已确认译文"),
                SuggestedFileName = Ui.Format($"{Path.GetFileNameWithoutExtension(document.State.OriginalName)}-译文"),
                DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(Ui.Text(ExportFormatLabels[(int)options.Format])) { Patterns = ["*." + extension] }],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;

            string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的译文保存位置。"));
            if (!Path.GetExtension(path).Equals("." + extension, StringComparison.OrdinalIgnoreCase))
                throw new IOException(Ui.Format($"译文文件需使用 .{extension} 扩展名。"));
            string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".translate-assistant-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllBytesAsync(temporary, translations, document.Lifetime);
                document.Lifetime.ThrowIfCancellationRequested();
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }

            trace.Complete($"{translations.Length} 字节");
            StatusText.Text = Ui.Format($"已导出 {Path.GetFileName(path)}");
        }
        catch (OperationCanceledException) when (document.Lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            trace.Fail(error);
            StatusText.Text = Ui.Format($"译文导出失败。{error.Message}");
        }
        finally
        {
            busyWithFile = false;
            SetControls();
        }
    }

    private static readonly string[] ExportFormatLabels = ["纯译文 (TXT)", "双语对照 (TXT)", "双语对照 (Markdown)", "纯译文 (Markdown)"];

    private async Task<TranslationExportOptions?> PickExportOptions(DocumentSession document)
    {
        var format = new ComboBox { ItemsSource = ExportFormatLabels.Select(Ui.Text).ToArray(), SelectedIndex = 0, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch };
        var headings = new CheckBox { Content = Ui.Text("包含页码标题") };
        var pages = new TextBox { PlaceholderText = Ui.Text("全部页面；如 1-5, 8") };
        var error = new TextBlock { Foreground = App.Brush("ReaderError"), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var content = new StackPanel { Spacing = 12, Children = { format, headings, pages, error } };
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" }, IsCancel = true };
        var save = new Button { Content = Ui.Text("导出"), Classes = { "primary" }, IsDefault = true };
        var dialog = MakeDialog(Ui.Text("导出译文"), content, cancel, save);
        TranslationExportOptions? result = null;
        cancel.Click += (_, _) => dialog.Close();
        save.Click += (_, _) =>
        {
            if (!PageRangeParser.TryParse(pages.Text, document.Document.PageCount, out var selected, out _))
            {
                error.Text = Ui.Format($"页码无效，请输入 1 到 {document.Document.PageCount} 之间的页码或范围。");
                return;
            }
            result = new((TranslationExportFormat)format.SelectedIndex, selected, headings.IsChecked == true);
            dialog.Close();
        };
        await dialog.ShowDialog(this);
        return result;
    }
}
