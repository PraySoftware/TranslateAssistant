using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia;
using ProEdit.Documents;
using ProEdit.Editing;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;
using ReactiveUI.Avalonia;
using SkiaSharp;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Core;
using TranslateAssistant.Desktop.Localization;
using TranslateAssistant.Desktop.Typesetting;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

// Ui.Initialize changes the process-wide interface language.
[CollectionDefinition("Word UI", DisableParallelization = true)]
public sealed class WordUiCollection : ICollectionFixture<WordUiFixture>;

// Keep one dispatcher across test classes because ProEdit caches thread-bound drawing resources.
public sealed class WordUiFixture : IDisposable
{
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(WordWorkspaceTests));
    public void Dispose() => Session.Dispose();
}

[Collection("Word UI")]
public sealed class WordWorkspaceTests(WordUiFixture ui)
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseReactiveUI(static _ => { })
        .With(TranslateAssistant.Desktop.Program.CreateFontOptions())
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });


    private static ContextMenu RightClick(Window window, DocumentView view, double x, double y)
    {
        var position = view.TranslatePoint(new Point(x * view.ZoomFactor - view.EffectiveScrollOffset.X,
            y * view.ZoomFactor - view.EffectiveScrollOffset.Y), window)!.Value;
        window.MouseMove(position);
        window.MouseDown(position, MouseButton.Right);
        window.MouseUp(position, MouseButton.Right);
        Dispatcher.UIThread.RunJobs();
        Assert.True(view.ContextMenu!.IsOpen);
        return view.ContextMenu;
    }

    [Fact]
    public async Task PaperTintsOnlyVisiblePagesAndLeavesDocxUnchanged()
    {
        await ui.Session.Dispatch(async () =>
        {
            var window = new Window { Width = 1050, Height = 690 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(editor.InsertText("MMMMM"));
                editor.MarkSaved(null);
                var original = await DocumentXml();
                var pageColor = WordCaret.Options(view).PageColor;
                using var initial = Frame();
                var origin = view.TranslatePoint(default, window)!.Value;
                int marginX = (int)origin.X + 6, marginY = (int)origin.Y + 60;
                var margin = initial.GetPixel(marginX, marginY);
                foreach (var mode in new[] { PaperAppearance.Sepia, PaperAppearance.Dimmed, PaperAppearance.Night, PaperAppearance.Original })
                {
                    editor.SetPaperAppearance(mode);
                    using var frame = Frame();
                    var page = view.Layout.Pages[0].Bounds;
                    var offset = view.EffectiveScrollOffset;
                    int x = (int)(origin.X + page.X * view.ZoomFactor - offset.X);
                    int y = (int)(origin.Y + page.Y * view.ZoomFactor - offset.Y);
                    var (r, g, b) = PaperToneFilter.PaperRgb(mode);
                    Assert.Equal(new SKColor(r, g, b), frame.GetPixel(x + 40, y + 40));
                    Assert.Equal(margin, frame.GetPixel(marginX, marginY));
                    Assert.Equal(pageColor, WordCaret.Options(view).PageColor);
                    Assert.False(editor.IsDirty);
                    if (mode == PaperAppearance.Night)
                    {
                        var line = view.Layout.Lines.First();
                        int left = (int)(origin.X + line.X * view.ZoomFactor - offset.X);
                        int top = (int)(origin.Y + line.Y * view.ZoomFactor - offset.Y);
                        Assert.Contains(Enumerable.Range(top, 32).SelectMany(row =>
                            Enumerable.Range(left, 48).Select(col => frame.GetPixel(col, row))),
                            pixel => pixel.Red >= 200 && pixel.Green >= 200 && pixel.Blue >= 200);
                        Assert.Equal(original, await DocumentXml());
                    }
                }
                Assert.Empty(editor.Control.GetVisualDescendants().OfType<WordPaperTone>());

                SKBitmap Frame()
                {
                    Dispatcher.UIThread.RunJobs();
                    using var bitmap = window.CaptureRenderedFrame()!;
                    using var stream = new MemoryStream();
                    bitmap.Save(stream);
                    return SKBitmap.Decode(stream.ToArray());
                }

                async Task<string> DocumentXml()
                {
                    using var bytes = new MemoryStream(await WordFiles.EncodeAsync(editor.Snapshot()));
                    using var zip = new System.IO.Compression.ZipArchive(bytes);
                    using var reader = new StreamReader(zip.GetEntry("word/document.xml")!.Open());
                    return reader.ReadToEnd();
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task BatchParagraphInsertionUsesOneUndoStepAndPreservesCaretText()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 760, Height = 610 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                Assert.True(editor.InsertText("left right"));
                view.GoToPosition(new(0, 5));
                Assert.True(editor.InsertParagraphs(["第一段", "", "第二段", "   ", "第三段"]));
                Assert.Equal(3, view.Document.ParagraphCount);
                Assert.Equal("left 第一段", view.Document.GetParagraph(0).Text);
                Assert.Equal("第二段", view.Document.GetParagraph(1).Text);
                Assert.Equal("第三段right", view.Document.GetParagraph(2).Text);
                Assert.True(view.TryGetService<IUndoRedoService>(out var history));
                Assert.True(history.UndoAsync().IsCompletedSuccessfully);
                Assert.Equal(1, view.Document.ParagraphCount);
                Assert.Equal("left right", view.Document.GetParagraph(0).Text);
                Assert.True(history.RedoAsync().IsCompletedSuccessfully);
                Assert.Equal(3, view.Document.ParagraphCount);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ContextMenuPreservesSelectionOpensDialogsAndMovesCaretOutside()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 820, Height = 660 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask)
                {
                    CanAssist = () => true,
                    AssistSelection = (source, polish) => Task.FromResult<string?>(polish ? source.ToUpperInvariant() : null)
                };
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                editor.InsertText("hello world");
                view.SelectRange(new(new(0, 0), new(0, 5)));
                var line = view.Layout.Lines.First();
                ContextMenu Open() => RightClick(window, view, line.X + 10, line.Y + 5);
                MenuItem Item(string id) => view.ContextMenu!.Items.OfType<MenuItem>().Single(m => m.Tag as string == id);
                void Click(string id)
                {
                    Item(id).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                    view.ContextMenu!.Close();
                    Dispatcher.UIThread.RunJobs();
                }

                foreach (var (action, type) in new[] { ("font-launcher", typeof(FontDialog)), ("paragraph-launcher", typeof(ParagraphDialog)) })
                {
                    Open();
                    Assert.Equal(0, view.Selection.Start.Offset);
                    Assert.Equal(5, view.Selection.End.Offset);
                    Assert.True(Item("copy").IsEnabled);
                    Click(action);
                    var dialog = Assert.Single(window.OwnedWindows);
                    Assert.Equal(type, dialog.GetType());
                    Assert.Contains("wordDialog", dialog.Classes);
                    dialog.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                Open();
                Click("assist-polish");
                Assert.Equal("HELLO world", view.Document.GetParagraph(0).Text);
                view.SelectRange(new(new(0, 0), new(0, 5)));
                var menu = RightClick(window, view, line.X + line.Width - 2, line.Y + 5);
                Assert.True(view.Selection.IsEmpty);
                Assert.True(view.Caret.Offset > 5);
                Assert.False(Item("cut").IsEnabled);
                Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => item.Tag as string == "assist-polish");
                menu.Close();
                view.SelectRange(new(new(0, 0), new(0, 5)));
                Open();
                Click("copy");
                RightClick(window, view, line.X + line.Width - 2, line.Y + 5);
                Assert.True(Item("paste-text-only").IsEnabled);
                var expected = "HELLO world".Insert(view.Caret.Offset, "HELLO");
                Click("paste-text-only");
                Assert.Equal(expected, view.Document.GetParagraph(0).Text);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task TableMenuEditsTheLoadedDocument()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 950, Height = 650 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                editor.Replace(null, null);
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                var ribbon = editor.Control.FindControl<RibbonControl>("Ribbon")!;
                var tables = ribbon.Model!.Tabs.SelectMany(tab => tab.Groups).SelectMany(group => group.Controls)
                    .OfType<ProEdit.Ribbon.RibbonSplitButton>().Single(button => button.Id == "insert-table");
                var create = tables.Menu!.Items.OfType<ProEdit.Ribbon.RibbonMenuItem>().Single(item => item.Id == "table-2x2");
                Assert.True(create.ExecuteAsync().IsCompletedSuccessfully);
                Dispatcher.UIThread.RunJobs();
                var line = view.Layout.Lines.First(l => view.Document.GetParagraphLocation(l.ParagraphIndex).IsInTable);
                var menu = RightClick(window, view, line.X + 3, line.Y + 5);
                var table = view.Document.GetParagraphLocation(view.Caret.ParagraphIndex).Table!;
                Assert.Equal(2, table.Rows.Count);
                var insert = menu.Items.OfType<MenuItem>().SelectMany(m => m.Items.OfType<MenuItem>())
                    .Single(item => item.Tag as string == EditorTableCommandIds.Rows.InsertBelow);
                Assert.True(insert.IsEnabled);
                insert.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                menu.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(3, view.Document.GetParagraphLocation(view.Caret.ParagraphIndex).Table!.Rows.Count);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RibbonAndCanvasFollowWindowThemeWithoutChangingContent()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 910, Height = 540 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                editor.InsertText("text");
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                var ribbon = editor.Control.FindControl<RibbonControl>("Ribbon")!;
                foreach (var variant in new[] { Avalonia.Styling.ThemeVariant.Dark, Avalonia.Styling.ThemeVariant.Light })
                {
                    window.RequestedThemeVariant = variant;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal(App.Palette[$"{variant.Key}.ReaderCanvas"].Brush.Color, view.SurfaceColor);
                    Assert.True(ribbon.TryFindResource("RibbonContentBrush", variant, out var brush));
                    Assert.Same(App.Palette[$"{variant.Key}.ReaderSurface"].Brush, brush);
                    Assert.Equal("text", view.Document.GetParagraph(0).Text);
                }
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task RulersFollowTheLivePaletteAndKeepTabStopInput()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 1000, Height = 570 };
            var saved = App.Palette["Dark.ReaderInset"].Brush.Color;
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var corner = editor.Control.FindControl<RulerCornerControl>("RulerCorner")!;
                var horizontal = editor.Control.FindControl<HorizontalRuler>("HorizontalRuler")!;
                var vertical = editor.Control.FindControl<VerticalRuler>("VerticalRuler")!;
                var layers = editor.Control.GetVisualDescendants().OfType<WordRuler>().ToArray();
                Assert.Equal(3, layers.Length);

                foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
                {
                    window.RequestedThemeVariant = theme;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    Color Role(string name) => App.Palette[$"{theme.Key}.{name}"].Brush.Color;
                    Assert.Equal(Role("ReaderInset"), horizontal.SurfaceColor);
                    Assert.Equal(horizontal.SurfaceColor, vertical.SurfaceColor);
                    Assert.Equal(horizontal.SurfaceColor, corner.SurfaceColor);
                    foreach (var layer in layers)
                    {
                        var drawing = new DrawingGroup();
                        using (var recorder = drawing.Open()) layer.Render(recorder);
                        var parts = BrushesIn(drawing).ToArray();
                        Assert.Contains(Role("ReaderInset"), parts);
                        Assert.Contains(Role("ReaderAccent"), parts);
                        Assert.Contains(Role("ReaderDivider"), parts);
                        if (layer.Bounds.Size == corner.Bounds.Size) continue;
                        Assert.Contains(Role("ReaderMuted"), parts);
                        Assert.Contains(Role("ReaderSecondaryInk"), parts);
                        Assert.Contains(Role("MdSurfaceHigh"), parts);
                    }
                }

                App.Palette["Dark.ReaderInset"].Brush.Color = Colors.DarkSlateGray;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(Colors.DarkSlateGray, corner.SurfaceColor);
                Assert.Equal(corner.SurfaceColor, horizontal.SurfaceColor);
                Assert.Equal(corner.SurfaceColor, vertical.SurfaceColor);
                var before = corner.SelectedAlignment;
                var point = corner.TranslatePoint(new Point(12, 12), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Assert.NotEqual(before, corner.SelectedAlignment);
                Assert.Equal(corner.SelectedAlignment, horizontal.DefaultTabAlignment);
                editor.ApplyPreferences(new AppSettings { WordRuler = false });
                Assert.All(layers, layer => Assert.False(layer.IsVisible));
            }
            finally
            {
                App.Palette["Dark.ReaderInset"].Brush.Color = saved;
                window.Close();
            }
        }, CancellationToken.None);

        static IEnumerable<Color> BrushesIn(DrawingGroup group)
        {
            foreach (var part in group.Children)
            {
                if (part is DrawingGroup nested)
                    foreach (var color in BrushesIn(nested)) yield return color;
                if (part is GlyphRunDrawing { Foreground: ISolidColorBrush text }) yield return text.Color;
                if (part is GeometryDrawing { Brush: ISolidColorBrush fill }) yield return fill.Color;
                if (part is GeometryDrawing { Pen.Brush: ISolidColorBrush line }) yield return line.Color;
            }
        }
    }

    [Fact]
    public async Task RepeatedSpacesSurviveTypingAndDocxRoundTrip()
    {
        const string text = "    A    B  ";
        var snapshot = await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 930, Height = 420 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                for (int i = 0; i < 2; i++)
                {
                    if (i > 0) editor.Replace(null, null);
                    editor.Focus();
                    foreach (var c in text) window.KeyTextInput(c.ToString());
                    Assert.Equal(text, editor.Snapshot().GetParagraph(0).Text);
                }
                return editor.Snapshot();
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        using var files = new TestFiles();
        var file = files.PathFor("spaces.docx");
        await WordFiles.SaveAsync(snapshot, file);
        Assert.Equal(text, (await WordFiles.LoadAsync(file)).GetParagraph(0).Text);
    }

    [Fact]
    public async Task FocusedCaretBlinksAndTypingResetsIt()
    {
        await ui.Session.Dispatch(async () =>
        {
            var window = new Window { Width = 930, Height = 420 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                var other = new Button();
                window.Content = new Grid { Children = { other, editor.Control } };
                window.Show();
                window.Activate();
                editor.Focus();
                bool Visible() => WordCaret.Options(view).CaretColor.A != 0;
                async Task WaitForCaret(bool expected)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
                    while (Visible() != expected) await Task.Delay(30, timeout.Token);
                }
                byte[] Frame()
                {
                    using var bitmap = window.CaptureRenderedFrame()!;
                    using var stream = new MemoryStream();
                    bitmap.Save(stream);
                    return stream.ToArray();
                }
                // A color change alone does not redraw a cached ProEdit page.
                await WaitForCaret(true);
                await WaitForCaret(false);
                var hidden = Frame();
                await WaitForCaret(true);
                Assert.False(hidden.AsSpan().SequenceEqual(Frame()));
                await WaitForCaret(false);
                window.KeyTextInput("A");
                Assert.True(Visible());
                other.Focus();
                Assert.False(Visible());
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task InsertAndLayoutDisplayBundledIconsAndParagraphLabels()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 1468, Height = 420 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var ribbon = editor.Control.FindControl<RibbonControl>("Ribbon")!;
                TextBlock[] SelectTab(string id)
                {
                    ribbon.Model!.SelectedTab = ribbon.Model.Tabs.Single(tab => tab.Id == id);
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    return ribbon.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
                }
                var insert = SelectTab("insert");
                Assert.True(Application.Current!.TryFindResource("RibbonIcon.Pictures", out var picture));
                Assert.Contains(insert, t => t.DataContext is ProEdit.Ribbon.IRibbonControl { Id: "insert-pictures" }
                    && t.Text == (string?)picture && t.FontFamily.Name == "Material Design Icons");
                var layout = SelectTab("layout");
                foreach (string key in new[] { "Indent Left", "Indent Right", "Spacing Before", "Spacing After" })
                    Assert.Contains(layout, t => t.Text == WordLanguage.Text(key) + " (pt)");
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task OpeningSettingsPreservesDisabledAndNamedTemplates()
    {
        await ui.Session.Dispatch(() =>
        {
            Ui.Initialize(InterfaceLanguage.Chinese);
            var preset = new WordTemplate { Latin = "Arial", Size = 12, Columns = 2 };
            foreach (var enabled in new[] { false, true })
            {
                var options = new WordOptions { Template = enabled ? preset : null, Presets = new() { ["Book"] = preset } };
                var window = new SettingsWindow(new AppSettings { Word = options }, null);
                try
                {
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    var use = window.FindControl<CheckBox>("UseTemplate")!;
                    var list = window.FindControl<ComboBox>("TemplateList")!;
                    Assert.Equal(enabled, use.IsChecked);
                    Assert.Equal(enabled ? "Book" : null, list.SelectedItem);
                    var size = window.FindControl<NumericUpDown>("FontPoints")!;
                    size.Value = 15;
                    Dispatcher.UIThread.RunJobs();
                    Assert.True(use.IsChecked);
                    Assert.Null(list.SelectedItem);
                    list.SelectedIndex = 0;
                    Dispatcher.UIThread.RunJobs();
                    Assert.Equal("Book", list.SelectedItem);
                    Assert.Equal(12m, size.Value);
                }
                finally { window.Close(); }
            }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task EditorViewPreferencesApplyToNewAndReplacedDocuments()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 760, Height = 610 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                var settings = new AppSettings { WordGrid = true, WordRuler = false, WordHorizontal = true, WordMarks = true };
                editor.ApplyPreferences(settings);
                void Verify()
                {
                    Assert.True(view.TryGetService<IEditorViewOptionsService>(out var options));
                    Assert.True(options.ShowGridlines);
                    Assert.False(options.ShowRuler);
                    Assert.False(editor.Control.FindControl<Control>("HorizontalRuler")!.IsVisible);
                    Assert.True(options.ShowInvisibles);
                    Assert.Equal(ProEdit.Layout.PageFlowDirection.Horizontal, options.PageMovement);
                }
                Verify();
                editor.Replace(null, null);
                Verify();
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SearchFindsEditorPreferencesAndClosingRestoresBothPalettes()
    {
        await ui.Session.Dispatch(() =>
        {
            Ui.Initialize(InterfaceLanguage.Chinese);
            var window = new SettingsWindow();
            var before = App.Palette.ToDictionary(p => p.Key, p => p.Value.Brush.Color);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var search = window.FindControl<TextBox>("SettingsSearch")!;
                search.Text = "标尺";
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("排版", window.FindControl<TextBlock>("PageTitle")!.Text);
                search.Text = "主题颜色";
                Dispatcher.UIThread.RunJobs();
                var picker = window.FindControl<StackPanel>("PaletteEditor")!.GetVisualDescendants().OfType<ComboBox>().Single();
                picker.SelectedIndex = 1;
                Dispatcher.UIThread.RunJobs();
                Assert.Equal("#006B5F", App.Hex(App.Palette["Light.ReaderAccent"].Brush.Color));
                Assert.Equal("#72DBC7", App.Hex(App.Palette["Dark.ReaderAccent"].Brush.Color));
            }
            finally { window.Close(); }
            Assert.All(before, pair => Assert.Equal(pair.Value, App.Palette[pair.Key].Brush.Color));
        }, CancellationToken.None);
    }

    [Fact]
    public void OnlyTheChosenConfirmedSentenceCanBeInserted()
    {
        var entry = new SentenceOutlineEntry("id", 0, "OCR", []);
        var edit = new SentenceEdit(0, default, "original", "translated");
        Assert.Equal("original", WordEditor.ConfirmedText(entry, edit, SourceText.Original));
        Assert.Equal("translated", WordEditor.ConfirmedText(entry, edit, SourceText.Translation));
        Assert.Null(WordEditor.ConfirmedText(entry, edit with { Translation = null }, SourceText.Translation));
        Assert.Null(WordEditor.ConfirmedText(entry, edit with { OriginalConfirmed = false }, SourceText.Original));
        Assert.Null(WordEditor.ConfirmedText(entry, edit with { IsDeleted = true }, SourceText.Translation));
        Assert.Null(WordEditor.ConfirmedText(entry, null, SourceText.Original));
    }

    [Fact]
    public async Task ImageToolLocksModeOnPressAndFallsBackToCropForScans()
    {
        await ui.Session.Dispatch(() =>
        {
            var page = new PageSurface { Tool = PageTool.Picture, PictureObjectsEnabled = true };
            var window = new Window { Width = 500, Height = 400, Content = page };
            int crops = 0;
            var clicks = new List<KeyModifiers>();
            page.BrowseAreaSelected += (_, _) => crops++;
            page.PagePositionClicked += (_, modifiers) => clicks.Add(modifiers);
            try
            {
                window.Show();
                Dispatcher.UIThread.RunJobs();
                void Drag(RawInputModifiers modifiers)
                {
                    window.MouseDown(new Point(100, 100), MouseButton.Left, modifiers);
                    window.MouseMove(new Point(200, 200));
                    window.MouseUp(new Point(200, 200), MouseButton.Left);
                }
                Drag(RawInputModifiers.None);
                Drag(RawInputModifiers.Alt);
                Assert.Equal(1, crops);
                Assert.Equal(KeyModifiers.Alt, Assert.Single(clicks));
                page.PictureObjectsEnabled = false;
                Drag(RawInputModifiers.Alt);
                Assert.Equal(2, crops);
                Assert.Single(clicks);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task SourceInsertsAtCaretWithTightWrappingAndUndo()
    {
        using var files = new TestFiles();
        using var pdf = PdfDocument.Open(files.WritePdf());
        Assert.Empty(pdf.GetImages(0));
        var picture = SourcePicture.Read(pdf, 0, new PageRect(.2, .1, .3, .2), null);
        var document = await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 760, Height = 610 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                Assert.True(view.HandleHostedTextInput("left right"));
                view.GoToPosition(new(0, 5));
                Assert.True(editor.InsertText("译文"));
                Assert.Equal("left 译文right", view.Document.GetParagraph(0).Text);
                Assert.True(editor.InsertPicture(picture));
                var anchor = Assert.Single(view.Document.GetParagraph(0).FloatingObjects).Anchor;
                Assert.Equal(7, anchor.AnchorOffset);
                Assert.Equal(FloatingWrapStyle.Tight, anchor.WrapStyle);
                Assert.True(view.TryGetService<IEditorBatchEdit>(out var service));
                var layout = Assert.IsAssignableFrom<IEditorMutableSession>(service).Layout;
                var pictureBox = Assert.Single(layout.FloatingObjects).Bounds;
                var menu = RightClick(window, view, pictureBox.Left + 3, pictureBox.Top + 3);
                Assert.Contains(menu.Items.OfType<MenuItem>(), item => item.Items.OfType<MenuItem>()
                    .Any(option => option.Tag as string == "arrange-wrap-tight"));
                menu.Close();
                Assert.All(layout.Lines, line => Assert.True(
                    line.Y >= pictureBox.Bottom || line.Y + line.LineHeight <= pictureBox.Top ||
                    line.X >= pictureBox.Right || line.X + line.Width <= pictureBox.Left));
                Assert.True(view.TryGetService<IUndoRedoService>(out var history));
                Assert.True(history.UndoAsync().IsCompletedSuccessfully);
                Assert.Empty(view.Document.GetParagraph(0).FloatingObjects);
                Assert.Equal("left 译文right", view.Document.GetParagraph(0).Text);
                Assert.True(history.RedoAsync().IsCompletedSuccessfully);
                return editor.Snapshot();
            }
            finally { window.Close(); }
        }, CancellationToken.None);
        var file = files.PathFor("layout.docx");
        await WordFiles.SaveAsync(document, file);
        using (var package = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(file, false))
        {
            var drawing = Assert.Single(package.MainDocumentPart!.Document!
                .Descendants<DocumentFormat.OpenXml.Drawing.Wordprocessing.WrapTight>());
            Assert.Equal(21600L, drawing.WrapPolygon!.Elements<DocumentFormat.OpenXml.Drawing.Wordprocessing.LineTo>()
                .Max(point => point.X!.Value));
        }
        var loaded = await WordFiles.LoadAsync(file);
        var paragraph = loaded.GetParagraph(0);
        Assert.Equal("left 译文right", paragraph.Text);
        var saved = Assert.Single(paragraph.FloatingObjects);
        Assert.IsType<ImageInline>(saved.Content);
        Assert.Equal(FloatingWrapStyle.Tight, saved.Anchor.WrapStyle);
        Assert.Equal(7, saved.Anchor.AnchorOffset);
        Assert.Null(saved.Anchor.WrapPolygon);
    }

    [Fact]
    public async Task LayoutCommandsUseTheActiveProEditHistory()
    {
        await ui.Session.Dispatch(() =>
        {
            var window = new Window { Width = 740, Height = 580 };
            try
            {
                var editor = new WordEditor(window, _ => Task.CompletedTask);
                window.Content = editor.Control;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.True(editor.InsertText("文字"));
                Assert.True(editor.InvokeShortcut(ShortcutAction.UndoProject).IsCompletedSuccessfully);
                Assert.Empty(editor.Snapshot().GetParagraph(0).Text);
                Assert.True(editor.InvokeShortcut(ShortcutAction.WordRedo).IsCompletedSuccessfully);
                Assert.Equal("文字", editor.Snapshot().GetParagraph(0).Text);
                Assert.False(editor.Forwarding);
                Assert.Equal(ShortcutAction.WordBold, WordEditor.ToolbarAction("font-bold"));
                Assert.Null(WordEditor.ToolbarAction("para-bullets"));
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task EditorUsesAppLanguageAndKeepsDocumentText()
    {
        await ui.Session.Dispatch(() =>
        {
            var previous = Ui.LanguageTag;
            try
            {
                foreach (var (language, file, font) in new[]
                {
                    (InterfaceLanguage.Chinese, "文件", "字体"),
                    (InterfaceLanguage.Japanese, "ファイル", "フォント"),
                    (InterfaceLanguage.Korean, "파일", "글꼴"),
                    (InterfaceLanguage.English, "File", "Font")
                })
                {
                    Ui.Initialize(language);
                    var window = new Window { Width = 930, Height = 610 };
                    try
                    {
                        var editor = new WordEditor(window, _ => Task.CompletedTask);
                        window.Content = editor.Control;
                        window.Show();
                        Dispatcher.UIThread.RunJobs();
                        var ribbon = editor.Control.FindControl<RibbonControl>("Ribbon")!;
                        Assert.Equal(file, ribbon.Model!.Tabs.First(t => t.Id == "file").Header);
                        Assert.DoesNotContain(ribbon.GetVisualDescendants().OfType<Border>(),
                            border => border.Classes.Contains("ribbon-topbar") && border.IsEffectivelyVisible);
                        var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                        const string original = "Font File Print 中文 日本語 한국어";
                        Assert.True(view.HandleHostedTextInput(original));
                        Assert.True(editor.IsDirty);
                        var dialog = new FontDialog();
                        dialog.Show(window);
                        Dispatcher.UIThread.RunJobs();
                        Assert.Equal(font, dialog.Title);
                        dialog.Close();
                        Assert.Equal(original, editor.Snapshot().GetParagraph(0).Text);
                    }
                    finally { window.Close(); }
                }
            }
            finally
            {
                Ui.Initialize(previous switch
                {
                    "en" => InterfaceLanguage.English, "ja" => InterfaceLanguage.Japanese,
                    "ko" => InterfaceLanguage.Korean, _ => InterfaceLanguage.Chinese
                });
            }
        }, CancellationToken.None);
    }
}
