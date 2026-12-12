using Avalonia.Threading;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private sealed partial class WordSession
    {
        private readonly DispatcherTimer saveTimer = new();
        private string DefaultExtension => host.settings.Word.Format switch { 1 => ".doc", 2 => ".odt", _ => ".docx" };

        private async Task Publish(WordAction action, ProjectDocument? selected = null)
        {
            string title = selected?.Name ?? Path.GetFileNameWithoutExtension(Editor.Title);
            string? target = null;
            if (action != WordAction.Print)
            {
                target = await WordPublishing.PickOutput(window, title, action == WordAction.Epub ? ".epub" : ".pdf");
                if (target == null) return;
            }

            // Never load a different edition into the editor to preview or export it.
            ProEdit.Printing.Documents.DocumentPrintContext context;
            if (selected != null && selected.Id != Editor.Embedded?.Id)
            {
                busy(Ui.Text("正在打开文档…"));
                context = await Task.Run(async () => WordPublishing.Context(await WordFiles.DecodeAsync(selected.Content)));
                busy(null);
            }
            else context = action == WordAction.Epub ? WordPublishing.Context(Editor.Snapshot()) : Editor.PrintSnapshot();
            if (target == null)
            {
                await WordPublishing.PrintAsync(window, context, title);
                return;
            }
            busy(Ui.Text("正在导出文档…"));
            using var trace = App.Log.Begin("排版", "导出", Path.GetExtension(target));
            await WordPublishing.ExportAsync(context, title, target);
            trace.Complete();
            if (host == window) host.SourceHint.Text = Ui.Format($"已保存 {Path.GetFileName(target)}");
        }

        private void ScheduleSave()
        {
            saveTimer.Stop();
            if (host.settings.Word.AutoSaveMinutes is not > 0) return;
            saveTimer.Interval = TimeSpan.FromMinutes(host.settings.Word.AutoSaveMinutes);
            saveTimer.Start();
        }

        private async void SaveTick(object? sender, EventArgs args)
        {
            if (Running || host.closing || host.IsSaving || host.busyWithFile || host.placingPicture ||
                !active() || window.OwnedWindows.Any(w => w.IsVisible && w.IsActive) ||
                !Editor.CanAutoSave || Editor.Embedded != null && host.session?.ProjectPath == null) return;
            Running = true;
            try
            {
                var version = Editor.Version;
                var copy = Editor.Snapshot();
                var backup = host.settings.Word.Backup;
                if (Editor.Embedded is { } item)
                {
                    var project = host.session!;
                    var path = project.ProjectPath!;
                    var bytes = await Task.Run(() => WordFiles.EncodeAsync(copy));
                    await Task.Run(() => WordFiles.Backup(path, backup));
                    var stored = project.PutDocument(item.Name, bytes, item.Id);
                    await project.SaveAsync(path);
                    Editor.AutoSaved(version, stored);
                    host.SetControls();
                }
                else if (Editor.Path is { } path)
                {
                    await Task.Run(() => WordFiles.SaveAsync(copy, path, backup));
                    Editor.AutoSaved(version, null);
                }
                App.Log.Write("排版", "自动保存", "完成");
            }
            catch (Exception error)
            {
                App.Log.Write("排版", "自动保存", "失败", error.GetType().Name);
                if (window == host) host.SourceHint.Text = Ui.Text("自动保存失败，请手动保存。");
                else await WordError(window, error);
            }
            finally { Running = false; }
        }
    }
}
