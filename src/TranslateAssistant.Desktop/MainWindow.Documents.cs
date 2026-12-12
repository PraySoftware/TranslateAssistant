using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    // Translation owns Git and project undo. Never let a cached editor overwrite
    // a version restored while the editor was hidden.
    private void InvalidateEmbedded()
    {
        if (word?.Embedded is not { } doc) return;
        var current = session?.State.Documents?.GetValueOrDefault(doc.Id);
        if (current == null || doc.Sha256 != current.Sha256) word.Replace(null, null);
        else if (doc.Name != current.Name) word.MarkSaved(null, current);
    }

    private async Task<bool> StageEmbedded()
    {
        if (wordCommandRunning || busyWithFile) return false;
        if (word?.Embedded is null) return true;
        try { await typesetting!.Stage(); return true; }
        catch (Exception error) { await WordError(this, error); return false; }
    }

    private async Task StoreEmbedded(string? newName = null)
    {
        var editor = word!;
        var project = session!;
        editor.FinishEditing();
        if (newName is null && !editor.IsDirty) return;
        var prior = newName is null ? editor.Embedded! : null;
        var snapshot = editor.Snapshot();
        SetWordBusy(Ui.Text("正在保存文档…"));
        var stored = await Task.Run(async () => project.PutDocument(newName ?? prior!.Name,
            await WordFiles.EncodeAsync(snapshot), prior?.Id));
        editor.MarkSaved(null, stored);
        SetControls();
    }

    private async Task<bool> PersistDocuments(Window owner)
    {
        SetWordBusy(Ui.Text("正在保存工程…"));
        bool saved = await SaveProject(false, owner);
        SourceHint.Text = saved || session?.ProjectPath != null ? StatusText.Text : Ui.Text("工程尚未保存");
        RefreshWordHeading();
        return saved;
    }

    private async void ProjectDocumentsClicked(object? sender, RoutedEventArgs e)
    {
        if (typesetting == null || wordCommandRunning || busyWithFile || IsSaving || session is null) return;
        var dialog = new ProjectDocumentsWindow((session.State.Documents ?? []).Values, word?.Embedded?.Id);
        if (await dialog.ShowDialog<DocumentChoice?>(this) is { Action: not DocumentAction.Cancel } choice)
            await typesetting.Manage(choice);
    }

    private async Task<string?> AskDocumentName(string initial, Guid? except)
    {
        var input = new TextBox { Text = initial, MaxLength = 120, Classes = { "outlineInput" } };
        var error = new TextBlock { Foreground = App.Brush("ReaderError"), IsVisible = false };
        var cancel = new Button { Content = Ui.Text("取消") };
        var ok = new Button { Content = Ui.Text("确定"), Classes = { "primary" }, IsDefault = true };
        var dialog = MakeDialog(Ui.Text("文档名称"), new StackPanel { Spacing = 8, Children = { input, error } }, cancel, ok);
        dialog.Opened += (_, _) => { input.Focus(); input.SelectAll(); };
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) =>
        {
            string name = input.Text?.Trim() ?? "";
            if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)) name = name[..^5].Trim();
            if (name.Length == 0 || session?.State.Documents?.Values.Any(d => d.Id != except &&
                    d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) == true)
            {
                error.Text = Ui.Text("请输入未被占用的文档名称"); error.IsVisible = true;
                return;
            }
            dialog.Close(name);
        };
        return await dialog.ShowDialog<string?>(this);
    }

    private sealed partial class WordSession
    {
        public async Task Stage()
        {
            Running = true;
            try { await host.StoreEmbedded(); }
            finally { busy(null); Running = false; }
        }

        public async Task Manage(DocumentChoice choice)
        {
            if (Running || host.session is not { } project) return;
            Running = true;
            var item = choice.Item;
            try
            {
                if (item != null && choice.Action is DocumentAction.Pdf or DocumentAction.Epub or DocumentAction.Print)
                {
                    await Publish(choice.Action switch
                    {
                        DocumentAction.Pdf => WordAction.Pdf, DocumentAction.Epub => WordAction.Epub, _ => WordAction.Print
                    }, item);
                    return;
                }
                if (choice.Action == DocumentAction.Export && item != null)
                {
                    var picker = await window.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
                    {
                        Title = Ui.Text("导出所选文档"), SuggestedFileName = item.Name, DefaultExtension = DefaultExtension[1..],
                        FileTypeChoices = WordTypes.OrderByDescending(t => t.Patterns!.Contains("*" + DefaultExtension)).ToArray(), ShowOverwritePrompt = true
                    });
                    using var file = picker.File;
                    if (file == null) return;
                    string target = LocalWordPath(file);
                    if (!Path.HasExtension(target))
                    {
                        target += picker.SelectedFileType?.Patterns?.FirstOrDefault()?.TrimStart('*') ?? DefaultExtension;
                        if (File.Exists(target)) throw new IOException(Ui.Text("文件已存在，请指定完整文件名。"));
                    }
                    if (!WordFiles.Supports(target)) throw new InvalidDataException(Ui.Text("请选择 DOCX、DOC 或 ODT 文档。"));
                    busy(Ui.Text("正在保存文档…"));
                    Editor.FinishEditing();
                    if (Editor.Embedded?.Id == item.Id && Editor.IsDirty)
                    {
                        var snapshot = Editor.Snapshot();
                        await Task.Run(() => WordFiles.SaveAsync(snapshot, target));
                    }
                    else await Task.Run(() => WordFiles.ExportAsync(item.Content, target));
                    host.SourceHint.Text = Ui.Format($"已保存 {Path.GetFileName(target)}");
                    return;
                }
                if (choice.Action == DocumentAction.Open && item != null)
                {
                    if (Editor.Embedded?.Id == item.Id || !await ConfirmLeave(window)) return;
                    busy(Ui.Text("正在打开文档…"));
                    var document = await Task.Run(() => WordFiles.DecodeAsync(item.Content));
                    Editor.Replace(document, null);
                    Editor.MarkSaved(null, item);
                    return;
                }
                if (choice.Action == DocumentAction.Delete && item != null)
                {
                    if (Editor.Embedded?.Id == item.Id && !await ConfirmLeave(window)) return;
                    var cancel = new Button { Content = Ui.Text("取消") };
                    var remove = new Button { Content = Ui.Text("删除") };
                    var confirm = MakeDialog(Ui.Text("从工程中删除文档"), new TextBlock { Text = item.Name + ".docx", TextWrapping = Avalonia.Media.TextWrapping.Wrap }, cancel, remove);
                    cancel.Click += (_, _) => confirm.Close(false);
                    remove.Click += (_, _) => confirm.Close(true);
                    if (!await confirm.ShowDialog<bool>(window)) return;
                    project.RemoveDocument(item.Id);
                    if (Editor.Embedded?.Id == item.Id) Editor.Replace(null, null);
                }
                else if (choice.Action == DocumentAction.Rename && item != null)
                {
                    if (await host.AskDocumentName(item.Name, item.Id) is not { } name || item.Name == name) return;
                    if (Editor.Embedded?.Id == item.Id) await host.StoreEmbedded();
                    project.RenameDocument(item.Id, name);
                    if (Editor.Embedded?.Id == item.Id) Editor.MarkSaved(null, project.State.Documents![item.Id]);
                }
                else if (choice.Action is DocumentAction.Embed or DocumentAction.New)
                {
                    string initial = choice.Action == DocumentAction.New ? Ui.Text("未命名文档") :
                        Editor.Embedded?.Name ?? Path.GetFileNameWithoutExtension(Editor.Title);
                    if (await host.AskDocumentName(initial, null) is not { } name) return;
                    if (choice.Action == DocumentAction.New)
                    {
                        if (!await ConfirmLeave(window)) return;
                        Editor.Replace(null, null);
                    }
                    await host.StoreEmbedded(name);
                }
                else return;
                await host.PersistDocuments(window);
            }
            catch (Exception error) { await WordError(window, error); }
            finally { Running = false; busy(null); Editor.Focus(); }
        }
    }
}
