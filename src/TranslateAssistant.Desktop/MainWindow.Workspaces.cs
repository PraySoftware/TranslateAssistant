using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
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

    internal enum DropTarget { None, Reader, Typesetting }

    internal static DropTarget GetDropTarget(string path)
    {
        if (IsProject(path) || Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return DropTarget.Reader;
        return WordFiles.Supports(path) ? DropTarget.Typesetting : DropTarget.None;
    }

    private async void WorkspaceFileDrag(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(DataFormat.File)) return;
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (closing || busyWithFile || IsSaving || wordCommandRunning ||
            e.DataTransfer.TryGetFiles() is not { } items) return;

        foreach (var item in items)
        {
            if (item is not IStorageFile file || file.TryGetLocalPath() is not { } path) continue;
            var target = GetDropTarget(path);
            if (target == DropTarget.None) continue;
            e.DragEffects = DragDropEffects.Copy;
            if (e.RoutedEvent != DragDrop.DropEvent) return;

            if (target == DropTarget.Typesetting)
                await OpenTypesetting(path);
            else
            {
                var previous = session;
                string? message = StatusText.Text;
                await OpenDocument(() => OpenPath(path));
                if (!ReferenceEquals(session, previous))
                    SwitchWorkspace(false);
                else if (WordWorkspace.IsVisible && message != StatusText.Text)
                    SourceHint.Text = StatusText.Text;
            }
            return;
        }
    }

    private async void ShowTranslation(object? sender, RoutedEventArgs e)
    {
        if (WordWorkspace.IsVisible && await StageEmbedded()) SwitchWorkspace(false);
    }
    private async void ShowTypesetting(object? sender, RoutedEventArgs e) => await OpenTypesetting();

    private async void NewTypesettingClicked(object? sender, RoutedEventArgs e)
    {
        if (typesetting is null)
        {
            await OpenTypesetting();
            return;
        }
        SwitchWorkspace(true);
        await typesetting.Run(WordAction.New);
    }

    private async Task OpenTypesetting(string? path = null)
    {
        try
        {
            if (word is null)
            {
                typesetting = new WordSession(this, this, SetWordBusy, () => WordWorkspace.IsVisible && !placingPicture && !closing);
                SetSourceOutline(settings.WordOutlineOnOpen);
                SetWordWidth(settings.Word.FullWidth);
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
        WordWorkspace.IsVisible = WordHeading.IsVisible = SourceHint.IsVisible = typeset;
        StatusText.IsVisible = !typeset;
        QueueShortcutHints();
        if (OperatingSystem.IsMacOS())
            NativeMenu.SetMenu(this, typeset ? typesetting!.FileMenu : readerNativeMenu);
        TranslationTab.Classes.Set("tonal", !typeset);
        TranslationTab.Classes.Set("quiet", typeset);
        TypesettingTab.Classes.Set("tonal", typeset);
        TypesettingTab.Classes.Set("quiet", !typeset);
        if (typeset)
        {
            MaterialMotion.SlideReveal(WordWorkspace, dx: 16, dy: 0, durationMs: 185);
            HideHoverTranslation();
            DismissDictionary();
            RefreshWordHeading();
            rendering?.Cancel();
            _ = RenderSource();
            word!.Focus();
        }
        else
        {
            MaterialMotion.SlideReveal(ReaderWorkspace, dx: -16, dy: 0, durationMs: 185);
            overSource = overOutline = false;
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
        WordStatus.Text = word.IsDirty || (word.Embedded != null && session?.IsDirty == true)
            ? Ui.Text("有未保存的更改") : word.Embedded != null ? Ui.Text("工程文档") : "";
        if (WordWorkspace.IsVisible) Title = word.Title + " — TranslateAssistant";
    }

    private void SetWordBusy(string? message)
    {
        QueueShortcutHints();
        WordProgress.Text = message;
        bool wasVisible = WordBusy.IsVisible;
        WordBusy.IsVisible = message is not null;
        if (!wasVisible && WordBusy.IsVisible)
            MaterialMotion.Reveal(WordBusy, 140);
        WordHost.IsEnabled = message is null;
        BatchImportButton.IsEnabled = message is null && !busyWithFile && !closing && session?.HasConfirmedTranslations == true;
    }

    private Task<bool> ConfirmTypesettingLeave(Window owner) =>
        typesetting?.ConfirmTree(owner) ?? Task.FromResult(true);

    private sealed partial class WordSession
    {
        private readonly MainWindow host;
        private readonly Window window;
        private readonly Action<string?> busy;
        private readonly Func<bool> active;
        private readonly List<WordSession> copies = [];
        public bool Running { get; private set; }
        public WordEditor Editor { get; }
        public NativeMenu? FileMenu { get; }

        public WordSession(MainWindow host, Window window, Action<string?> busy, Func<bool> active)
        {
            this.host = host;
            this.window = window;
            this.busy = busy;
            this.active = active;
            Editor = new WordEditor(window, action => Run(action), host.Chord, host.settings)
            {
                CanAssist = () => host.session != null && !host.busyWithFile && !host.closing,
                AssistSelection = (text, polish) => host.AssistWordText(window, text, polish)
            };
            Editor.Control.Loaded += (_, _) => Editor.ApplyPreferences(host.settings);
            Editor.Control.WindowFactory = OpenCopy;
            saveTimer.Tick += SaveTick;
            window.Closed += (_, _) => saveTimer.Stop();
            ScheduleSave();
            window.AddHandler(KeyDownEvent, WordShortcut, RoutingStrategies.Tunnel);
            if (OperatingSystem.IsMacOS())
            {
                var menu = new NativeMenu();
                Add("新建", WordAction.New, ShortcutAction.WordNew);
                Add("打开…", WordAction.Open, ShortcutAction.Open);
                Add("保存", WordAction.Save, ShortcutAction.Save);
                Add("另存为…", WordAction.SaveAs, ShortcutAction.SaveAs);
                Add("导出 PDF", WordAction.Pdf, ShortcutAction.WordPdf);
                Add("导出 EPUB", WordAction.Epub, ShortcutAction.WordEpub);
                Add("打印", WordAction.Print, ShortcutAction.WordPrint);
                FileMenu = new NativeMenu { Items = { new NativeMenuItem(Ui.Text("文件")) { Menu = menu } } };
                RefreshBindings();
                void Add(string title, WordAction action, ShortcutAction shortcut)
                {
                    var item = new NativeMenuItem(Ui.Text(title));
                    menuItems[shortcut] = item;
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
                Icon = window.Icon
            };
            bool checking = false, accepted = false;
            var copy = new WordSession(host, child, message => child.IsEnabled = message is null, () => !checking);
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

        private readonly Dictionary<ShortcutAction, NativeMenuItem> menuItems = [];

        public void ApplyPaperAppearance()
        {
            Editor.SetPaperAppearance(host.settings.PaperAppearance);
            foreach (var copy in copies) copy.ApplyPaperAppearance();
        }

        public void ApplyPreferences(TranslateAssistant.Core.Settings.AppSettings prior)
        {
            Editor.ApplyPreferences(host.settings, prior);
            ScheduleSave();
            foreach (var copy in copies) copy.ApplyPreferences(prior);
        }

        public void RefreshBindings()
        {
            foreach (var (action, item) in menuItems)
            {
                var binding = host.Chord(action);
                item.Gesture = binding.IsBound ? new KeyGesture(binding.Key, binding.Modifiers) : null;
            }
            foreach (var copy in copies) copy.RefreshBindings();
        }

        private async void WordShortcut(object? sender, KeyEventArgs e)
        {
            if (!active() || Running || e.Handled || Editor.Forwarding || host.busyWithFile) return;
            if (window == host && host.pictureTool && host.overSource && e.Key is Key.LeftAlt or Key.RightAlt)
            {
                e.Handled = true;
                return;
            }
            if (e.Source is TextBox && !Editor.Editing && !HasCommandModifier(e.KeyModifiers) &&
                e.Key is not (>= Key.F1 and <= Key.F24)) return;
            var native = WordEditor.NativeAction(e);
            foreach (var (action, _, _) in ReaderShortcuts.Actions)
            {
                if (!ReaderShortcuts.InWorkspace(action, true)) continue;
                var chord = host.Chord(action);
                if (!chord.Matches(e) || !ReaderShortcuts.SafeForEditor(chord)) continue;
                if (native == action && Editor.Editing) return;
                if (e.Source is TextBox && !Editor.Editing &&
                    action is ShortcutAction.UndoProject or ShortcutAction.WordRedo) return;
                if (window != host && action is >= ShortcutAction.WordText and <= ShortcutAction.WordExpand) return;
                e.Handled = true;
                try
                {
                    if (action is >= ShortcutAction.WordText and <= ShortcutAction.WordNext && !host.SourcePane.IsVisible)
                        host.SetWordWidth(false);
                    switch (action)
                    {
                        case ShortcutAction.Settings: await host.ShowSettings(); break;
                        case ShortcutAction.Help: await host.ShowShortcutHelp(); break;
                        case ShortcutAction.Manual: host.ManualClicked(null, new RoutedEventArgs()); break;
                        case ShortcutAction.Terminology: host.OpenTerminologyWorkbench(); break;
                        case ShortcutAction.SwitchWorkspace:
                            if (await host.StageEmbedded()) host.SwitchWorkspace(false);
                            break;
                        case ShortcutAction.WordPdf: await Run(WordAction.Pdf); break;
                        case ShortcutAction.WordEpub: await Run(WordAction.Epub); break;
                        case ShortcutAction.WordPrint: await Run(WordAction.Print); break;
                        case ShortcutAction.WordNew: await Run(WordAction.New); break;
                        case ShortcutAction.Open: await Run(WordAction.Open); break;
                        case ShortcutAction.Save: await Run(WordAction.Save); break;
                        case ShortcutAction.SaveAs: await Run(WordAction.SaveAs); break;
                        case ShortcutAction.WordExpand: host.SetWordWidth(host.SourcePane.IsVisible); break;
                        case ShortcutAction.WordText: host.SelectSourceTool(false); break;
                        case ShortcutAction.WordPicture: host.SelectSourceTool(true); break;
                        case ShortcutAction.WordOutline: host.SetSourceOutline(!host.SourceOutline.IsVisible); break;
                        case ShortcutAction.WordSource: host.OpenSourceClicked(null, new RoutedEventArgs()); break;
                        case ShortcutAction.WordPrevious: await host.GoTo(host.CurrentPage - 1); break;
                        case ShortcutAction.WordNext: await host.GoTo(host.CurrentPage + 1); break;
                        default: await Editor.InvokeShortcut(action); break;
                    }
                }
                catch (Exception error) { await WordError(window, error); }
                return;
            }
            // Do not leave a second, hidden shortcut active after changing or clearing it.
            if (Editor.Editing && native is { } original &&
                host.Chord(original) != ReaderShortcuts.Actions.First(a => a.Id == original).Default)
                e.Handled = true;
        }

        public async Task Run(WordAction action, string? path = null)
        {
            if (!active() || Running) return;
            Running = true;
            try
            {
                if (action is WordAction.Pdf or WordAction.Epub or WordAction.Print)
                {
                    await Publish(action);
                    return;
                }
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
                if (Editor.Embedded != null && !saveAs)
                {
                    await host.StoreEmbedded();
                    return await host.PersistDocuments(owner);
                }
                string? path = Editor.Path;
                if (saveAs || path is null)
                {
                    string ext = path is null ? DefaultExtension : Path.GetExtension(path).ToLowerInvariant();
                    var result = await owner.StorageProvider.SaveFilePickerWithResultAsync(new FilePickerSaveOptions
                    {
                        Title = Ui.Text("保存排版文档"),
                        SuggestedFileName = path is null ? Editor.Embedded?.Name ?? Ui.Text("未命名文档") : Path.GetFileNameWithoutExtension(path),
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
                await Task.Run(() => WordFiles.SaveAsync(copy, path, host.settings.Word.Backup));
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

    internal static async Task WordError(Window owner, Exception error)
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
