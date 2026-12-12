using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ProEdit.Documents;
using ProEdit.Layout;
using ProEdit.Printing;
using ProEdit.Printing.Documents;
using ProEdit.Printing.Skia;
using ProEdit.Printing.System;

namespace TranslateAssistant.Desktop.Typesetting;

internal sealed partial class WordEditor
{
    public DocumentPrintContext PrintSnapshot()
    {
        FinishEditing();
        view.UpdateFieldsForPrint();
        return WordPublishing.Context(Snapshot(), view.LayoutSettingsSnapshot, view.CurrentPageIndex);
    }
}

internal static class WordPublishing
{
    public static DocumentPrintContext Context(Document document, LayoutSettings? layout = null, int? page = null)
    {
        var section = document.GetSection(0).Properties;
        layout ??= new LayoutSettings();
        layout.PageWidth = section.PageWidth ?? layout.PageWidth;
        layout.PageHeight = section.PageHeight ?? layout.PageHeight;
        layout.MarginLeft = section.MarginLeft ?? layout.MarginLeft;
        layout.MarginRight = section.MarginRight ?? layout.MarginRight;
        layout.MarginTop = section.MarginTop ?? layout.MarginTop;
        layout.MarginBottom = section.MarginBottom ?? layout.MarginBottom;
        return new DocumentPrintContext(document, layout) { CurrentPageIndex = page };
    }

    internal static SkiaPrintService Service()
    {
        if (!OperatingSystem.IsWindows())
        {
            var cups = new CupsPrinter();
            return new SkiaPrintService(cups, cups);
        }
        var printers = new SystemPrintService();
        return new SkiaPrintService(printers, printers);
    }

    public static async Task ExportAsync(DocumentPrintContext context, string title, string path)
    {
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".ta-{Guid.NewGuid():N}.tmp");
        try
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".epub":
                    await Task.Run(() => EpubWriter.Write(context.Document, title, temp));
                    break;
                case ".pdf":
                    var job = await Service().PrintAsync(context, new PrintSettings
                    {
                        OutputKind = PrintOutputKind.Pdf, OutputPath = temp, RangeKind = PrintRangeKind.All
                    });
                    if (!job.Succeeded || !File.Exists(temp) || new FileInfo(temp).Length == 0)
                        throw new IOException(Ui.Text("无法导出 PDF。") + job.Message);
                    break;
                default: throw new InvalidDataException(Ui.Text("文件扩展名与导出格式不符。"));
            }
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public static Task PrintAsync(Window owner, DocumentPrintContext context, string title) =>
        new WordPrintWindow(context, title, Service()).ShowDialog(owner);

    internal static async Task<string?> PickOutput(Window owner, string title, string extension)
    {
        var format = extension == ".pdf" ? Ui.Text("导出 PDF") : Ui.Text("导出 EPUB");
        using var file = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = format, SuggestedFileName = title + extension, DefaultExtension = extension[1..],
            FileTypeChoices = [new FilePickerFileType(extension[1..].ToUpperInvariant()) { Patterns = ["*" + extension] }],
            ShowOverwritePrompt = true
        });
        if (file == null) return null;
        string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的文档。"));
        if (!Path.HasExtension(path))
        {
            path += extension;
            if (File.Exists(path)) throw new IOException(Ui.Text("文件已存在，请指定完整文件名。"));
        }
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new IOException(Ui.Text("文件扩展名与导出格式不符。"));
        return path;
    }
}
