using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private static readonly FilePickerFileType TranslationFileType = new(Ui.Text("纯文本 (TXT)")) { Patterns = ["*.txt"] };

    private void SetTranslationControls() =>
        ExportTranslationButton.IsEnabled = !busyWithFile && !closing && session?.HasConfirmedTranslations == true;

    private async void ExportTranslationClicked(object? sender, RoutedEventArgs e) => await ExportTranslation();

    private async Task ExportTranslation()
    {
        if (session is not DocumentSession document || busyWithFile || closing || IsSaving)
            return;

        using var trace = App.Log.Begin("工程", "导出译文", $"工程 {document.DiagnosticId}");
        busyWithFile = true;
        SetControls();
        try
        {
            byte[] translations = await Task.Run(document.BuildConfirmedTranslationExport, document.Lifetime);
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
                DefaultExtension = "txt",
                FileTypeChoices = [TranslationFileType],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;

            string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的译文保存位置。"));
            if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                throw new IOException(Ui.Text("译文文件需使用 .txt 扩展名。"));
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
}
