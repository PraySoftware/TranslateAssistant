using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private WordSession? typesetting;
    private WordEditor? word => typesetting?.Editor;
    private bool wordCommandRunning => placingPicture || typesetting?.Running == true;
    private static readonly FilePickerFileType[] WordTypes =
    [
        new("Word (.docx)") { Patterns = ["*.docx"], AppleUniformTypeIdentifiers = ["org.openxmlformats.wordprocessingml.document"] },
        new("Word 97–2003 (.doc)") { Patterns = ["*.doc"], AppleUniformTypeIdentifiers = ["com.microsoft.word.doc"] },
        new("OpenDocument (.odt)") { Patterns = ["*.odt"], AppleUniformTypeIdentifiers = ["org.oasis-open.opendocument.text"] }
    ];

    private void ShowTranslation(object? sender, RoutedEventArgs e) => SwitchWorkspace(false);
    private async void ShowTypesetting(object? sender, RoutedEventArgs e) => await OpenTypesetting();

    private async Task OpenTypesetting(string? path = null)
    {
        try
        {
            if (word is null)
            {
                typesetting = new WordSession(this, SetWordBusy, () => WordWorkspace.IsVisible && !placingPicture && !closing);
                WordHost.Content = typesetting.Editor.Control;
                typesetting.Editor.Changed += RefreshWordHeading;
            }
            SwitchWorkspace(true);
            if (path is not null)
                await typesetting!.Run(WordAction.Open, path);
        }
        catch (Exception error)
        {
            SwitchWorkspace(false);
            await WordError(this, error);
        }
    }

    private void SwitchWorkspace(bool typeset)
    {
        if (closing || wordCommandRunning || busyWithFile) return;
        if (WordWorkspace.IsVisible == typeset) return;
        ReaderWorkspace.IsVisible = ReaderHeading.IsVisible = ReaderActions.IsVisible = !typeset;
        WordWorkspace.IsVisible = WordTitle.IsVisible = WordStatus.IsVisible = typeset;
        if (OperatingSystem.IsMacOS())
            NativeMenu.SetMenu(this, typeset ? typesetting!.FileMenu : readerNativeMenu);
        TranslationTab.Classes.Set("tonal", !typeset);
        TranslationTab.Classes.Set("quiet", typeset);
        TypesettingTab.Classes.Set("tonal", typeset);
        TypesettingTab.Classes.Set("quiet", !typeset);
        if (typeset)
        {
            HideHoverTranslation();
            DismissDictionary();
            RefreshWordHeading();
            rendering?.Cancel();
            _ = RenderSource();
            word!.Focus();
        }
        else
        {
            ClearSource();
            Title = "TranslateAssistant";
            _ = RenderPage();
            SetControls();
            PageCanvas.Focus();
        }
    }

    private void RefreshWordHeading()
    {
        if (word is null) return;
        WordTitle.Text = word.Title;
        WordStatus.Text = word.IsDirty ? Ui.Text("有未保存的更改") : "";
        if (WordWorkspace.IsVisible) Title = word.Title + " — TranslateAssistant";
    }

    private void SetWordBusy(string? message)
    {
        WordProgress.Text = message;
        WordBusy.IsVisible = message is not null;
        WordHost.IsEnabled = message is null;
    }

    private Task<bool> ConfirmTypesettingLeave(Window owner) =>
        typesetting?.ConfirmTree(owner) ?? Task.FromResult(true);

    private sealed class WordSession
    {
        private readonly Window window;
        private readonly Action<string?> busy;
        private readonly Func<bool> active;
        private readonly List<WordSession> copies = [];
        public bool Running { get; private set; }
        public WordEditor Editor { get; }
        public NativeMenu? FileMenu { get; }

        public WordSession(Window window, Action<string?> busy, Func<bool> active)
        {
            this.window = window;
            this.busy = busy;
            this.active = active;
            Editor = new WordEditor(window, action => Run(action));
            Editor.Control.WindowFactory = OpenCopy;
            window.AddHandler(KeyDownEvent, WordShortcut, RoutingStrategies.Tunnel);
            if (OperatingSystem.IsMacOS())
            {
                var menu = new NativeMenu();
                Add("新建", WordAction.New, Key.N);
                Add("打开…", WordAction.Open, Key.O);
                Add("保存", WordAction.Save, Key.S);
                Add("另存为…", WordAction.SaveAs, Key.S, KeyModifiers.Shift);
                FileMenu = new NativeMenu { Items = { new NativeMenuItem(Ui.Text("文件")) { Menu = menu } } };
                void Add(string title, WordAction action, Key key, KeyModifiers extra = KeyModifiers.None)
                {
                    var item = new NativeMenuItem(Ui.Text(title)) { Gesture = new KeyGesture(key, KeyModifiers.Meta | extra) };
                    item.Click += async (_, _) => await Run(action);
                    menu.Items.Add(item);
                }
            }
        }

        private Window OpenCopy(ProEdit.Documents.Document? document)
        {
            var child = new Window
            {
                Width = window.Width, Height = window.Height, MinWidth = 850, MinHeight = 560,
                Icon = window.Icon, RequestedThemeVariant = ThemeVariant.Light
            };
            bool checking = false, accepted = false;
            var copy = new WordSession(child, message => child.IsEnabled = message is null, () => !checking);
            child.Content = copy.Editor.Control;
            if (copy.FileMenu is not null) NativeMenu.SetMenu(child, copy.FileMenu);
            copy.Editor.Changed += () => child.Title = copy.Editor.Title + " — TranslateAssistant";
            if (document is not null) copy.Editor.LoadCopy(document);
            copies.Add(copy);
            child.Closed += (_, _) => copies.Remove(copy);
            child.Closing += async (_, args) =>
            {
                // The owner prompts once for all descendants before it closes.
                if (accepted || args.CloseReason == WindowCloseReason.OwnerWindowClosing) return;
                args.Cancel = true;
                if (checking || copy.Running) return;
                checking = true;
                accepted = await copy.ConfirmTree(child);
                checking = false;
                if (accepted) Avalonia.Threading.Dispatcher.UIThread.Post(child.Close);
            };
            return child;
        }

        public async Task<bool> ConfirmTree(Window owner)
        {
            if (Running) return false;
            foreach (var copy in copies.ToArray())
                if (!await copy.ConfirmTree(owner)) return false;
            return await ConfirmLeave(owner);
        }

        private async void WordShortcut(object? sender, KeyEventArgs e)
        {
            if (!active() || e.Handled || !HasCommandModifier(e.KeyModifiers) ||
                e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
            bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            WordAction? action = e.Key switch
            {
                Key.N when !shift => WordAction.New,
                Key.O when !shift => WordAction.Open,
                Key.S => shift ? WordAction.SaveAs : WordAction.Save,
                _ => null
            };
            if (action is null) return;
            e.Handled = true;
            await Run(action.Value);
        }

        public async Task Run(WordAction action, string? path = null)
        {
            if (!active() || Running) return;
            Running = true;
            try
            {
                if (action is WordAction.Save or WordAction.SaveAs)
                {
                    await SaveWord(window, action == WordAction.SaveAs);
                    return;
                }
                if (action == WordAction.Open && path is null)
                {
                    var files = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
                    {
                        Title = Ui.Text("打开排版文档"), FileTypeFilter = WordTypes, AllowMultiple = false
                    });
                    using var file = files.FirstOrDefault();
                    if (file is null) return;
                    path = LocalWordPath(file);
                }
                if (!await ConfirmLeave(window)) return;
                if (path is null) Editor.Replace(null, null);
                else
                {
                    busy(Ui.Text("正在打开文档…"));
                    using var trace = App.Log.Begin("排版", "打开", Path.GetExtension(path));
                    var document = await Task.Run(() => WordFiles.LoadAsync(path));
                    Editor.Replace(document, path);
                    trace.Complete();
                }
            }
            catch (Exception error) { await WordError(window, error); }
            finally
            {
                busy(null);
                Running = false;
                Editor.Focus();
            }
        }

        private static string LocalWordPath(IStorageFile file) =>
            file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的文档。"));

        private async Task<bool> SaveWord(Window owner, bool saveAs)
        {
            try
            {
                string? path = Editor.Path;
                if (saveAs || path is null)
                {
                    string ext = path is null ? ".docx" : Path.GetExtension(path).ToLowerInvariant();
                    var result = await owner.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
                    {
                        Title = Ui.Text("保存排版文档"),
                        SuggestedFileName = path is null ? Ui.Text("未命名文档") : Path.GetFileNameWithoutExtension(path),
                        DefaultExtension = ext.TrimStart('.'),
                        FileTypeChoices = WordTypes.OrderByDescending(t => t.Patterns!.Contains("*" + ext)).ToArray(),
                        ShowOverwritePrompt = true
                    });
                    using var file = result.File;
                    if (file is null) return false;
                    path = LocalWordPath(file);
                    if (string.IsNullOrEmpty(Path.GetExtension(path)))
                    {
                        string suffix = result.SelectedFileType?.Patterns?.FirstOrDefault()?.TrimStart('*') ?? ext;
                        path += suffix;
                        if (File.Exists(path)) throw new IOException(Ui.Text("文件已存在，请指定完整文件名。"));
                    }
                }
                busy(Ui.Text("正在保存文档…"));
                using var trace = App.Log.Begin("排版", "保存", Path.GetExtension(path));
                var copy = Editor.Snapshot();
                await Task.Run(() => WordFiles.SaveAsync(copy, path));
                Editor.MarkSaved(path);
                trace.Complete();
                return true;
            }
            catch (Exception error) { await WordError(owner, error); return false; }
            finally { busy(null); }
        }

        private async Task<bool> ConfirmLeave(Window owner)
        {
            Editor.FinishEditing();
            if (!Editor.IsDirty) return true;
            var cancel = new Button { Content = Ui.Text("取消") };
            var discard = new Button { Content = Ui.Text("放弃更改") };
            var save = new Button { Content = Ui.Text("保存"), Classes = { "primary" } };
            var dialog = MakeDialog(Ui.Text("保存排版文档"), new TextBlock
            {
                Text = Editor.Title + "\n" + Ui.Text("排版文档有未保存的更改。"), TextWrapping = TextWrapping.Wrap
            }, cancel, discard, save);
            cancel.Click += (_, _) => dialog.Close(LeaveChoice.Cancel);
            discard.Click += (_, _) => dialog.Close(LeaveChoice.Discard);
            save.Click += (_, _) => dialog.Close(LeaveChoice.Save);
            var choice = await dialog.ShowDialog<LeaveChoice>(owner);
            return choice == LeaveChoice.Discard || choice == LeaveChoice.Save && await SaveWord(owner, false);
        }

    }

    private static async Task WordError(Window owner, Exception error)
    {
        App.Log.Write("排版", "文档操作", "失败", level: TranslateAssistant.Core.Diagnostics.LogLevel.Error, error: error);
        var close = new Button { Content = Ui.Text("关闭") };
        var dialog = MakeDialog(Ui.Text("文档操作失败"), new TextBlock
        {
            Text = error.Message, TextWrapping = TextWrapping.Wrap
        }, close);
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(owner);
    }
}
