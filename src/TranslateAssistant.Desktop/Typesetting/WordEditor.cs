using Avalonia.Controls;
using Avalonia.Threading;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Primitives;
using ProEdit.Ribbon;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop.Typesetting;

internal enum WordAction { New, Open, Save, SaveAs, Pdf, Epub, Print }

internal sealed partial class WordEditor
{
    public WordEditorControl Control { get; }
    private readonly DocumentView view;
    private readonly WordPaperTone paperTone;
    private readonly Document blank;
    private EditorCommandHistory? history;
    private int savedVersion;
    private bool checking;
    public string? Path { get; private set; }
    public event Action? Changed;

    public WordEditor(Window owner, Func<WordAction, Task> execute, Func<ShortcutAction, ReaderChord>? chord = null,
        AppSettings? defaults = null)
    {
        Control = new WordEditorControl { OwnerWindow = owner };
        view = Control.FindControl<DocumentView>("EditorView")!;
        _ = new WordInputMethod(view);
        _ = new WordCaret(view, owner);
        blank = DocumentClone.Clone(view.Document);
        ConfigureBlankFont(blank);
        var toolbar = Control.FindControl<RibbonControl>("Ribbon")!;
        toolbar.Model = CreateRibbon(toolbar.Model!, execute);
        paperTone = WordMaterial.Apply(Control, view);
        if (defaults != null) SetPaperAppearance(defaults.PaperAppearance);
        new WordChrome(chord).Apply(Control, toolbar, view);
        InstallContextMenu(toolbar, chord);
        preferences = defaults;
        Replace(null, null);
        view.EditorStateChanged += (_, _) =>
        {
            // ProEdit raises the view event before the command is added to the undo history.
            if (checking) return;
            checking = true;
            Dispatcher.UIThread.Post(() =>
            {
                checking = false;
                Changed?.Invoke();
            });
        };
    }

    internal int Version => history!.Version;
    internal bool CanAutoSave => IsDirty && (Path != null || Embedded != null) && !view.IsHeaderFooterEditing;

    internal void AutoSaved(int version, TranslateAssistant.Core.Projects.ProjectDocument? embedded)
    {
        // A slow save must not mark typing performed after the snapshot as saved.
        Embedded = embedded;
        savedVersion = version;
        Changed?.Invoke();
    }

    public bool IsDirty => history?.Version != savedVersion;
    public TranslateAssistant.Core.Projects.ProjectDocument? Embedded { get; private set; }
    public string Title => Embedded is { } doc ? doc.Name + ".docx" : Path is null ? Ui.Text("未命名文档") : System.IO.Path.GetFileName(Path);

    public void Focus() => view.Focus();

    public void SetPaperAppearance(PaperAppearance appearance) => paperTone.SetAppearance(appearance);

    public void FinishEditing()
    {
        view.EndShapeTextEdit();
        view.EndHeaderFooterEdit();
    }

    public Document Snapshot()
    {
        FinishEditing();
        var copy = DocumentClone.Clone(view.Document);
        // ProEdit 0.1 inserts drawings only between complete DOCX runs. Keep
        // the original styles and split only the export copy at caret anchors.
        foreach (var paragraph in DocumentEditHelpers.BuildParagraphList(copy))
        {
            if (paragraph.FloatingObjects.Count == 0) continue;
            DocumentEditHelpers.EnsureParagraphInlines(paragraph);
            var inlines = paragraph.Inlines;
            foreach (var offset in paragraph.FloatingObjects.Select(f => f.Anchor.AnchorOffset).OfType<int>().Distinct())
            {
                int remaining = offset;
                for (int i = 0; i < inlines.Count && remaining > 0; i++)
                {
                    if (inlines[i] is RunInline run && remaining < run.Length)
                    {
                        var text = run.GetText();
                        if (char.IsLowSurrogate(text[remaining])) break;
                        inlines[i] = new RunInline(text[..remaining], run.Style)
                            { StyleId = run.StyleId, Hyperlink = run.Hyperlink, NodeId = run.NodeId };
                        inlines.Insert(i + 1, new RunInline(text[remaining..], run.Style)
                            { StyleId = run.StyleId, Hyperlink = run.Hyperlink });
                        break;
                    }
                    remaining -= DocumentEditHelpers.GetInlineLength(inlines[i]);
                }
            }
        }
        return copy;
    }

    public void Replace(Document? document, string? path)
    {
        // Loading a document resets the service registry. Keep the host service that
        // actually controls the visible rulers and navigation pane, not just its flags.
        view.TryGetService<IEditorViewOptionsService>(out var options);
        Control.SetInitialDocument(document ?? WordTemplateBuilder.Create(blank, preferences?.Word.Template), path);
        WordInputMethod.PreserveSpaces(view);
        if (options is WordEditorViewOptionsService) view.RegisterService(options);
        if (preferences != null) ApplyPreferences(preferences);
        MarkSaved(path);
    }

    public void LoadCopy(Document document)
    {
        Replace(document, null);
        savedVersion = -1;
        Changed?.Invoke();
    }

    public void MarkSaved(string? path, TranslateAssistant.Core.Projects.ProjectDocument? embedded = null)
    {
        Embedded = embedded;
        Path = path;
        view.TryGetService<IUndoRedoService>(out var service);
        history = service as EditorCommandHistory ??
            throw new InvalidOperationException(Ui.Text("无法连接排版编辑器的撤销记录。"));
        savedVersion = history.Version;
        Changed?.Invoke();
    }

    private static void ConfigureBlankFont(Document document)
    {
        var families = SkiaSharp.SKFontManager.Default.FontFamilies.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (families.Contains("Calibri")) return;
        var family = new[] { "Carlito", "Liberation Sans", "Arial", "Noto Sans", "DejaVu Sans" }
            .FirstOrDefault(families.Contains);
        if (family is null) return;
        document.DefaultTextStyle.FontFamily = family;
        foreach (var key in new[] { DocThemeFont.MinorAscii, DocThemeFont.MinorHighAnsi, DocThemeFont.MajorAscii, DocThemeFont.MajorHighAnsi })
            document.Fonts.Theme.Set(key, family);
        foreach (var style in document.Styles.ParagraphStyles.Values.Select(s => s.RunProperties)
            .Concat(document.Styles.CharacterStyles.Values.Select(s => s.RunProperties)))
            if (style.FontFamily is "Calibri" or "Calibri Light") style.FontFamily = family;
    }

    private static RibbonModel CreateRibbon(RibbonModel original, Func<WordAction, Task> execute)
    {
        IRibbonControl[] controls =
        [
            new RibbonButton("new", Ui.Text("新建"), new Command(() => execute(WordAction.New)), "N"),
            new RibbonButton("open", Ui.Text("打开…"), new Command(() => execute(WordAction.Open)), "O"),
            new RibbonButton("save", Ui.Text("保存"), new Command(() => execute(WordAction.Save)), "S"),
            new RibbonButton("save-as", Ui.Text("另存为…"), new Command(() => execute(WordAction.SaveAs)), "A"),
            new RibbonButton("pdf", Ui.Text("导出 PDF"), new Command(() => execute(WordAction.Pdf)), "P"),
            new RibbonButton("epub", Ui.Text("导出 EPUB"), new Command(() => execute(WordAction.Epub)), "E"),
            new RibbonButton("print", Ui.Text("打印"), new Command(() => execute(WordAction.Print)), "T")
        ];
        var fileTab = new RibbonTab("file", Ui.Text("文件"),
            [new RibbonGroup("file", Ui.Text("文件"), controls, keyTip: "FI")], keyTip: "F");
        var tabs = original.Tabs.Select(tab => tab.Id == "file" ? fileTab : LocalizeTab(tab));
        var model = new RibbonModel(tabs, contextualSets: original.ContextualSets)
        {
            TopBarSearch = original.TopBarSearch
        };
        model.SelectedTab = model.Tabs.First(t => t.Id == "home");
        model.RefreshState();
        return model;
    }

    private static RibbonTab LocalizeTab(RibbonTab tab)
    {
        string? header = tab.Id switch
        {
            "home" => Ui.Text("主页"), "insert" => Ui.Text("插入"), "draw" => Ui.Text("绘图"),
            "design" => Ui.Text("设计"), "references" => Ui.Text("引用"), "layout" => Ui.Text("布局"),
            "mailings" => Ui.Text("邮件"), "review" => Ui.Text("审阅"), "view" => Ui.Text("视图"),
            "collaboration" => Ui.Text("协作"), _ => null
        };
        return header is null ? tab : new RibbonTab(tab.Id, header, tab.Groups, tab.ContextualSet, tab.KeyTip);
    }

    private sealed class Command(Func<Task> run) : IRibbonCommand
    {
        public bool CanExecute() => true;
        public ValueTask ExecuteAsync() => new(run());
    }
}
