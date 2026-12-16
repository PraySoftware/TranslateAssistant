using System.Net;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Desktop;
using TranslateAssistant.Desktop.Localization;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

[Collection("Word UI")]
public sealed class DesktopProductivityTests(WordUiFixture ui) : IClassFixture<WordUiFixture>
{
    [Fact]
    public void DropTargetMatchesOnlySupportedFileExtensions()
    {
        foreach (string path in new[] { "扫描件.PDF", "draft.TaProj" })
            Assert.Equal(MainWindow.DropTarget.Reader, MainWindow.GetDropTarget(path));
        foreach (string path in new[] { "notes.DOCX", "book.doc", "book.ODT" })
            Assert.Equal(MainWindow.DropTarget.Typesetting, MainWindow.GetDropTarget(path));
        foreach (string path in new[] { "pdf", "book.pdf.zip", "note.txt", "image.png" })
            Assert.Equal(MainWindow.DropTarget.None, MainWindow.GetDropTarget(path));
    }

    [Fact]
    public Task ReaderShowsOnboardingUntilDocumentOpens() => WithReader(async (window, session) =>
    {
        var card = window.FindControl<Border>("EmptyReaderCard")!;
        Assert.True(card.IsEffectivelyVisible);
        Assert.True(DragDrop.GetAllowDrop(window.FindControl<Grid>("WorkspaceShell")!));
        Assert.Equal(new[] { Ui.Text("打开 PDF 或工程"), Ui.Text("新建排版文档"), Ui.Text("配置 AI 服务") },
            card.GetLogicalDescendants().OfType<Button>().Select(button => button.Content));
        var batch = window.FindControl<MenuItem>("BatchTranslateMenu")!;
        Assert.False(batch.IsEnabled);
        await window.OpenDocument(() => Task.FromResult(session));
        Assert.False(card.IsVisible);
        Assert.True(batch.IsEnabled);
        Assert.True(window.FindControl<ScrollViewer>("PageScroll")!.IsVisible);
    });

    [Fact]
    public Task InspectorDragPersistsAndCollapseReclaimsBothColumns() => WithReader(async (window, session, store) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var inspector = window.FindControl<Border>("Inspector")!;
        var splitter = window.FindControl<GridSplitter>("InspectorSplitter")!;
        var toggle = window.FindControl<Button>("InspectorButton")!;
        var scroll = window.FindControl<ScrollViewer>("PageScroll")!;
        window.UpdateLayout();
        Assert.Equal(412, inspector.Bounds.Width);
        Assert.Equal(5, splitter.Bounds.Width);
        var point = splitter.TranslatePoint(new Point(2, 100), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseMove(point.WithX(point.X - 32));
        window.MouseUp(point.WithX(point.X - 32), MouseButton.Left);
        window.UpdateLayout();
        Assert.Equal(444, inspector.Bounds.Width);
        await WaitFor(() => splitter.IsEnabled && store.Load().InspectorWidth == 444);
        var width = scroll.Bounds.Width;
        Click(toggle);
        window.UpdateLayout();
        Assert.False(inspector.IsVisible);
        Assert.False(splitter.IsVisible);
        Assert.Equal(width + 449, scroll.Bounds.Width);
        Click(toggle);
        window.UpdateLayout();
        Assert.Equal(444, inspector.Bounds.Width);
        window.Width = window.MinWidth;
        Click(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("PageNavigatorToggle")!);
        window.UpdateLayout();
        Assert.True(scroll.Bounds.Width > 0);
        var paper = window.FindControl<Button>("ReaderPaperButton")!;
        var bar = window.FindControl<Border>("ReaderBar")!;
        Assert.True(paper.TranslatePoint(new Point(paper.Bounds.Width, 0), bar)!.Value.X <= bar.Bounds.Width);
        window.Width = 1280;
        window.UpdateLayout();
        Assert.Equal(444, inspector.Bounds.Width);
    }, new AppSettings { InspectorWidth = 412 });

    [Fact]
    public Task PaperButtonsAndMenuStayInSyncAcrossWorkspaces() => WithReader(async (window, session, store) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var reader = window.FindControl<PageSurface>("PageCanvas")!;
        var source = window.FindControl<PageSurface>("SourcePage")!;
        var readerButton = window.FindControl<Button>("ReaderPaperButton")!;
        var wordButton = window.FindControl<Button>("WordPaperButton")!;
        var preserve = window.FindControl<MenuItem>("PreservePdfImagesMenu")!;
        var navigator = window.FindControl<ListBox>("PageNavigatorList")!;
        Click(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("PageNavigatorToggle")!);
        Image Thumbnail() => navigator.GetVisualDescendants().OfType<Image>().First();
        await WaitFor(() => navigator.GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source != null);
        var thumbnail = Thumbnail().Source;
        foreach (var mode in new[] { PaperAppearance.Sepia, PaperAppearance.Dimmed, PaperAppearance.Night })
        {
            Click(readerButton);
            await WaitFor(() => reader.PaperAppearance == mode);
            Assert.Equal(mode, source.PaperAppearance);
            Assert.Equal(mode, store.Load().PaperAppearance);
            Assert.Equal(readerButton.Content, wordButton.Content);
            Assert.True(window.FindControl<MenuItem>($"{mode}PaperMenu")!.IsChecked);
        }
        await WaitFor(() => Thumbnail().Source != null);
        Assert.NotSame(thumbnail, Thumbnail().Source);
        thumbnail = Thumbnail().Source;
        Assert.True(preserve.IsChecked);
        preserve.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => readerButton.IsEnabled && !store.Load().PreservePdfImagesInNightPaper);
        Assert.False(preserve.IsChecked);
        await WaitFor(() => Thumbnail().Source != null);
        Assert.NotSame(thumbnail, Thumbnail().Source);
        Click(window.FindControl<Button>("TypesettingTab")!);
        await WaitFor(() => source.RawRaster != null);
        var raw = source.RawRaster;
        Assert.False(Assert.Single(window.GetVisualDescendants().OfType<WordPaperTone>()).IsHitTestVisible);
        Click(wordButton);
        await WaitFor(() => source.PaperAppearance == PaperAppearance.Original);
        Assert.Same(raw, source.RawRaster);
        Assert.Empty(window.GetVisualDescendants().OfType<WordPaperTone>());
        Assert.Equal(PaperAppearance.Original, store.Load().PaperAppearance);
        Click(window.FindControl<Button>("TranslationTab")!);
        window.FindControl<MenuItem>("DimmedPaperMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => reader.PaperAppearance == PaperAppearance.Dimmed);
        Assert.Equal(PaperAppearance.Dimmed, store.Load().PaperAppearance);
    }, new AppSettings());

    [Fact]
    public Task RapidNightPageTurnsCannotRepopulateTheHiddenWorkspace() => WithReader(async (window, session, _) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var reader = window.FindControl<PageSurface>("PageCanvas")!;
        var source = window.FindControl<PageSurface>("SourcePage")!;

        Click(window.FindControl<Button>("NextButton")!);
        Click(window.FindControl<Button>("PreviousButton")!);
        Click(window.FindControl<Button>("TypesettingTab")!);
        await WaitFor(() => source.RawRaster != null);
        Assert.Equal(0, session.State.CurrentPage);
        Assert.Null(reader.RawRaster);

        Click(window.FindControl<Button>("SourceNext")!);
        Click(window.FindControl<Button>("SourcePrevious")!);
        Click(window.FindControl<Button>("SourceNext")!);
        Click(window.FindControl<Button>("TranslationTab")!);
        await WaitFor(() => reader.RawRaster != null);
        Assert.Equal(1, session.State.CurrentPage);
        Assert.Null(source.RawRaster);
    }, new AppSettings { PaperAppearance = PaperAppearance.Night });

    [Fact]
    public Task NightPaperProtectsPdfIllustrationsWithoutChangingScanPixels() => WithReader(async (window, session, _) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var reader = window.FindControl<PageSurface>("PageCanvas")!;
        var navigator = window.FindControl<ListBox>("PageNavigatorList")!;
        Click(window.FindControl<Avalonia.Controls.Primitives.ToggleButton>("PageNavigatorToggle")!);
        var paperGreen = PaperToneFilter.PaperRgb(PaperAppearance.Night).G;
        await WaitFor(() => reader.RawRaster != null && ThumbnailGreen() is >= 140 and < 255);
        await WaitFor(() => PaperGreen(reader) is >= 140 and < 255);
        Assert.Equal(255, reader.RawRaster!.Pixels[1]);
        window.FindControl<MenuItem>("PreservePdfImagesMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => ThumbnailGreen() == paperGreen && PaperGreen(reader) == paperGreen);
        var raw = reader.RawRaster;
        Assert.Equal(255, raw.Pixels[raw.Height / 2 * raw.Stride + raw.Width / 2 * 4 + 1]);

        Click(window.FindControl<Button>("TypesettingTab")!);
        var source = window.FindControl<PageSurface>("SourcePage")!;
        await WaitFor(() => source.RawRaster != null);
        window.UpdateLayout();
        Assert.Equal(paperGreen, PaperGreen(source));
        Assert.Equal(255, source.RawRaster!.Pixels[1]);
        window.FindControl<MenuItem>("PreservePdfImagesMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => PaperGreen(source) is >= 140 and < 255);

        byte? ThumbnailGreen()
        {
            if (navigator.GetVisualDescendants().OfType<Image>().FirstOrDefault()?.Source is not WriteableBitmap bitmap)
                return null;
            using var frame = bitmap.Lock();
            return System.Runtime.InteropServices.Marshal.ReadByte(frame.Address,
                frame.Size.Height / 2 * frame.RowBytes + frame.Size.Width / 2 * 4 + 1);
        }

        static byte PaperGreen(PageSurface page)
        {
            using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(page.Bounds.Size, 1));
            bitmap.Render(page);
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            using var pixels = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            return pixels.GetPixel(pixels.Width / 2, pixels.Height / 2).Green;
        }
    }, new AppSettings { PaperAppearance = PaperAppearance.Night },
        "q 80 0 0 40 100 50 cm BI /W 1 /H 1 /BPC 8 /CS /RGB /F /AHx ID FFFFFF>\nEI Q\n");

    [Fact]
    public Task OutlineConfirmsEditedDraftAndRestoresItWithOneUndo() => WithReader(async (window, session) =>
    {
        var entry = Assert.Single(SeedPage(session, 0, "An example."));
        session.SetTranslationDraft(entry, "初稿");
        await window.OpenDocument(() => Task.FromResult(session));
        var list = window.FindControl<StackPanel>("OutlineList")!;
        bool HasBadge() => list.GetLogicalDescendants().OfType<TextBlock>().Any(text => text.Text == Ui.Text("AI 草稿"));
        TextBox Translation() => TranslationEditor(list)!;
        Button Action(string label) => list.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Ui.Text(label)));
        void Undo() => window.FindControl<MenuItem>("UndoProjectMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(HasBadge());
        Click(list.GetLogicalDescendants().OfType<Button>().Single(b => b.Classes.Contains("outlineToggle")));
        Assert.Equal("初稿", Translation().Text);
        Assert.True(Action("确认译文").IsEnabled);
        Click(Action("确认原文"));
        Assert.Equal("初稿", Translation().Text);
        Translation().Text = "审校后的译文";
        Click(Action("确认译文"));
        Assert.Equal("审校后的译文", session.GetSentenceEdit(entry)!.Translation);
        Assert.False(session.HasTranslationDrafts);
        Assert.False(HasBadge());
        Undo();
        Assert.True(session.GetSentenceEdit(entry)!.OriginalConfirmed);
        Assert.Null(session.GetSentenceEdit(entry)!.Translation);
        Assert.Equal("初稿", Translation().Text);
        Assert.True(HasBadge());
        Click(Action("丢弃草稿"));
        Assert.False(session.HasTranslationDrafts);
        Assert.False(HasBadge());
        Assert.True(string.IsNullOrEmpty(Translation().Text));
        Undo();
        Assert.Equal("初稿", Translation().Text);
        var input = Translation();
        Dispatcher.UIThread.RunJobs();
        Assert.True(input.Focus());
        PressShortcut(input, ShortcutAction.Confirm);
        Assert.Equal("初稿", session.GetSentenceEdit(entry)!.Translation);
        Assert.False(session.HasTranslationDrafts);
    });

    [Fact]
    public async Task ConfirmAndNextUsesPlatformCommandAndRoundTripsThroughSettings()
    {
        const ShortcutAction action = ShortcutAction.ConfirmAndNext;
        var command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        var chord = ReaderShortcuts.Get(action, new Dictionary<string, string>());
        Assert.Equal(new ReaderChord(Key.Enter, command | KeyModifiers.Shift), chord);
        Assert.True(ReaderShortcuts.InWorkspace(action, false));
        Assert.False(ReaderShortcuts.InWorkspace(action, true));
        Assert.Equal(ReaderShortcuts.Group(ShortcutAction.Confirm), ReaderShortcuts.Group(action));

        using var files = new TestFiles();
        var store = new AppSettingsStore(files.PathFor("settings.json"));
        var custom = new ReaderChord(Key.F8);
        await store.SaveAsync(new AppSettings
        {
            Shortcuts = new Dictionary<string, string> { [nameof(ShortcutAction.ConfirmAndNext)] = custom.Encode() }
        });
        Assert.Equal(custom, ReaderShortcuts.Get(action, store.Load().Shortcuts));
    }

    [Fact]
    public Task ConfirmAndNextFocusesTheNextPageDraftFromACollapsedRow() => WithReader(async (window, session) =>
    {
        var first = SeedPage(session, 0, "First.", "Second.");
        var last = Assert.Single(SeedPage(session, 1, "Third."));
        session.SetTranslationDraft(first[0], "第一句草稿");
        session.ConfirmSentenceTranslation(first[1], "已翻译");
        session.SetTranslationDraft(last, "第三句草稿");
        await window.OpenDocument(() => Task.FromResult(session));
        var list = window.FindControl<StackPanel>("OutlineList")!;
        Button FirstToggle() => list.GetLogicalDescendants().OfType<Button>().First(b => b.Classes.Contains("outlineToggle"));
        Click(FirstToggle());
        TranslationEditor(list)!.Text = "第一句定稿";
        Click(FirstToggle());
        Assert.Null(TranslationEditor(list));

        PressShortcut(FirstToggle(), ShortcutAction.ConfirmAndNext);
        await WaitFor(() => TranslationEditor(list)?.IsKeyboardFocusWithin == true);
        Assert.Equal("第一句定稿", session.GetSentenceEdit(first[0])!.Translation);
        Assert.Null(session.GetSentenceEdit(first[0])!.TranslationDraft);
        Assert.Equal(1, session.State.CurrentPage);
        var input = TranslationEditor(list)!;
        Assert.Equal("第三句草稿", input.Text);
        Assert.Equal("第三句草稿".Length, input.CaretIndex);

        PressShortcut(input, ShortcutAction.ConfirmAndNext);
        Assert.Equal("第三句草稿", session.GetSentenceEdit(last)!.Translation);
        Assert.False(session.HasTranslationDrafts);
        Assert.Equal(Ui.Text("本页及后续页面已无待译句子"), window.FindControl<TextBlock>("StatusText")!.Text);
        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.Equal("第三句草稿", session.GetSentenceEdit(last)!.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(last)!.Translation);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TranslationConfirmationHonorsAutoAdvanceAndStaysOnBlankInput(bool autoAdvance) => WithReader(async (window, session) =>
    {
        var entries = SeedPage(session, 0, "First.", "Second.");
        session.SetTranslationDraft(entries[1], "下一句");
        await window.OpenDocument(() => Task.FromResult(session));
        var list = window.FindControl<StackPanel>("OutlineList")!;
        Click(list.GetLogicalDescendants().OfType<Button>().First(b => b.Classes.Contains("outlineToggle")));
        Dispatcher.UIThread.RunJobs();
        var input = TranslationEditor(list)!;
        Assert.True(input.Focus());
        PressShortcut(input, ShortcutAction.ConfirmAndNext);
        Assert.Same(input, TranslationEditor(list));
        Assert.Null(session.GetSentenceEdit(entries[0]));

        input.Text = "第一句";
        PressShortcut(input, ShortcutAction.Confirm);
        Assert.Equal("第一句", session.GetSentenceEdit(entries[0])!.Translation);
        if (!autoAdvance)
        {
            Assert.Same(input, TranslationEditor(list));
            PressShortcut(input, ShortcutAction.ConfirmAndNext);
        }
        await WaitFor(() => TranslationEditor(list) is { IsKeyboardFocusWithin: true, Text: "下一句" });
        Assert.Null(session.GetSentenceEdit(entries[1])!.Translation);
    }, autoAdvance);

    [Fact]
    public Task BatchDialogValidatesCustomPagesAndUpdatesCandidateCount() => WithReader(async (window, session) =>
    {
        var first = SeedPage(session, 0, "First source.", "Second source.");
        session.ConfirmSentenceOriginal(first[0], first[0].Text);
        session.SetTranslationDraft(first[1], "已有草稿");
        SeedPage(session, 1, "Third source.");
        await window.OpenDocument(() => Task.FromResult(session));
        window.FindControl<MenuItem>("BatchTranslateMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        var dialog = Assert.Single(window.OwnedWindows);
        try
        {
            var controls = dialog.GetLogicalDescendants().OfType<Control>().ToArray();
            var start = controls.OfType<Button>().Single(b => Equals(b.Content, Ui.Text("开始生成")));
            var boxes = controls.OfType<CheckBox>().ToArray();
            var range = Assert.Single(controls.OfType<ComboBox>());
            var pages = Assert.Single(controls.OfType<TextBox>());
            async Task ExpectCount(int count)
            {
                var expected = Ui.Format($"预计生成 {count} 条译文草稿");
                await WaitFor(() => controls.OfType<TextBlock>().Any(b => b.Text == expected));
                Assert.Equal(count > 0, start.IsEnabled);
            }
            Assert.All(boxes, box => Assert.False(box.IsChecked));
            await ExpectCount(1);
            range.SelectedIndex = 1;
            boxes[0].IsChecked = true;
            await ExpectCount(2);
            boxes[1].IsChecked = true;
            await ExpectCount(3);
            range.SelectedIndex = 2;
            Assert.True(pages.IsVisible);
            Assert.False(start.IsEnabled);
            pages.Text = "3";
            Assert.False(start.IsEnabled);
            pages.Text = "2";
            await ExpectCount(1);
            boxes[0].IsChecked = false;
            await ExpectCount(0);
            boxes[0].IsChecked = true;
            await ExpectCount(1);
            Click(start);
            await WaitFor(() => window.OwnedWindows.Any(w => w.Title == Ui.Text("AI 服务")));
            var prompt = Assert.Single(window.OwnedWindows);
            Click(prompt.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Ui.Text("配置 AI 服务"))));
            await WaitFor(() => window.OwnedWindows.OfType<SettingsWindow>().Any());
            var settings = Assert.IsType<SettingsWindow>(Assert.Single(window.OwnedWindows));
            Assert.True(settings.FindControl<StackPanel>("ProviderPage")!.IsEffectivelyVisible);
            Assert.False(window.FindControl<StackPanel>("BatchTranslationStatus")!.IsVisible);
        }
        finally
        {
            foreach (var owned in window.OwnedWindows.ToArray())
                owned.Close();
        }
    });

    [Fact]
    public Task BatchSkipsReplacedOcrAndNewlyConfirmedTranslations() => WithReader(async (window, session) =>
    {
        var before = SeedPage(session, 0, "First.", "Second.");
        var request = new BatchTranslationRequest("中文", "", AssistantThinkingEffort.Off, IncludeUnconfirmedOriginals: true);
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        var after = SeedPage(session, 0, "Other.", "Second.");
        Assert.Equal(before[0].Id, after[0].Id);
        session.ConfirmSentenceTranslation(after[1], "人工翻译");
        await window.OpenDocument(() => Task.FromResult(session));
        using var http = new HttpClient(new PausingProvider());
        await window.RunBatchTranslation(session, [AiProvider.DeepSeek("test")], items, request, new BatchTranslationQueue(http));
        Assert.False(session.HasTranslationDrafts);
        Assert.Equal("人工翻译", session.GetSentenceEdit(after[1])!.Translation);
        Assert.Contains(Ui.Format($"另有 {2} 句因内容变更已跳过。"), window.FindControl<TextBlock>("StatusText")!.Text);
    });

    [Fact]
    public Task BatchReportsPartialFailureWithoutConfirmingDrafts() => WithReader(async (window, session) =>
    {
        var entries = SeedPage(session, 0, "One.", "Two.");
        await window.OpenDocument(() => Task.FromResult(session));
        var request = new BatchTranslationRequest("中文", "", AssistantThinkingEffort.Off, IncludeUnconfirmedOriginals: true);
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var http = new HttpClient(new ProviderTests.Handler((_, call) => call == 1
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = "第二句" } } } })
            }));
        await window.RunBatchTranslation(session, [AiProvider.DeepSeek("test")], items, request, new BatchTranslationQueue(http));
        Assert.Equal(Ui.Format($"已生成 {1} 条译文草稿，失败 {1} 条"), window.FindControl<TextBlock>("StatusText")!.Text);
        Assert.Null(session.GetSentenceEdit(entries[0]));
        Assert.Equal("第二句", session.GetSentenceEdit(entries[1])!.TranslationDraft);
        Assert.False(session.HasConfirmedTranslations);
    });

    [Fact]
    public Task CancelBatchKeepsCompletedDraftsInOneUndoStep() => WithReader(async (window, session) =>
    {
        var entries = SeedPage(session, 0, "One.", "Two.", "Three.");
        foreach (var entry in entries)
            session.ConfirmSentenceOriginal(entry, entry.Text);
        await window.OpenDocument(() => Task.FromResult(session));
        var request = new BatchTranslationRequest("中文", "", AssistantThinkingEffort.Off);
        var items = BatchTranslationQueue.CollectCandidates(session, request);
        using var http = new HttpClient(new PausingProvider());
        var status = window.FindControl<StackPanel>("BatchTranslationStatus")!;
        var progress = window.FindControl<ProgressBar>("BatchTranslationProgressBar")!;
        var run = window.RunBatchTranslation(session, [AiProvider.DeepSeek("test")], items, request, new BatchTranslationQueue(http));
        Assert.True(status.IsVisible);
        Assert.False(window.FindControl<MenuItem>("GitSyncButton")!.IsEnabled);
        Assert.True(window.FindControl<Control>("PageCanvas")!.IsEnabled);
        await WaitFor(() => progress.Value == 2);
        Click(window.FindControl<Button>("CancelBatchTranslationButton")!);
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(status.IsVisible);
        Assert.True(window.FindControl<MenuItem>("GitSyncButton")!.IsEnabled);
        Assert.Equal(Ui.Format($"批量预翻译已停止，已保留 {2} 条草稿"), window.FindControl<TextBlock>("StatusText")!.Text);
        Assert.Equal("草稿1", session.GetSentenceEdit(entries[0])!.TranslationDraft);
        Assert.Equal("草稿2", session.GetSentenceEdit(entries[1])!.TranslationDraft);
        Assert.Null(session.GetSentenceEdit(entries[2])!.TranslationDraft);
        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Assert.False(session.HasTranslationDrafts);
        Assert.All(entries, entry => Assert.True(session.GetSentenceEdit(entry)!.OriginalConfirmed));
    });

    private sealed class PausingProvider : HttpMessageHandler
    {
        private int calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await Task.Yield();
            if (++calls == 3)
                await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new { choices = new[] { new { message = new { content = $"草稿{calls}" } } } })
            };
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static TextBox? TranslationEditor(StackPanel list) => list.GetLogicalDescendants().OfType<TextBox>()
        .SingleOrDefault(box => box.PlaceholderText == Ui.Text("输入翻译文本"));

    private static void PressShortcut(Control control, ShortcutAction action)
    {
        var chord = ReaderShortcuts.Get(action, new Dictionary<string, string>());
        var args = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = chord.Key, KeyModifiers = chord.Modifiers };
        control.RaiseEvent(args);
        Assert.True(args.Handled);
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
            await Task.Delay(10, timeout.Token);
    }

    private static IReadOnlyList<SentenceOutlineEntry> SeedPage(DocumentSession session, int page, params string[] sources)
    {
        Assert.True(session.TryApplyOcr(page, [.. sources.Select((text, index) =>
            new OcrLine(text, PageQuad.FromRect(new PageRect(.1, .2 + .1 * index, .5, .03)), .98, []))], false, default));
        return session.CreateSentenceOutline().GetPage(page);
    }

    private Task WithReader(Func<MainWindow, DocumentSession, Task> check, bool autoAdvance = false) =>
        WithReader((window, session, _) => check(window, session), new AppSettings { AutoAdvanceAfterConfirmTranslation = autoAdvance });

    private async Task WithReader(Func<MainWindow, DocumentSession, AppSettingsStore, Task> check, AppSettings options,
        string? drawing = null)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(drawing == null ? files.WritePdf(pageCount: 2) : files.WritePdf(drawing: drawing, pageCount: 2));
        using var session = await DocumentSession.ImportAsync(input, "reader.pdf");
        var settings = new AppSettingsStore(files.PathFor("settings.json"));
        await settings.SaveAsync(options with
        {
            CheckUpdatesOnStartup = false, OcrDataDirectory = files.PathFor("ocr")
        });
        await ui.Session.Dispatch(async () =>
        {
            var window = new MainWindow(null, settings);
            try
            {
                window.Show();
                await check(window, session, settings);
            }
            finally
            {
                if (session.IsDirty)
                    await session.SaveAsync(files.PathFor("reader.taproj"));
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public void FindShortcutBelongsOnlyToReaderAndUsesPlatformCommand()
    {
        var chord = ReaderShortcuts.Get(ShortcutAction.FindReplace, new Dictionary<string, string>());
        Assert.Equal(Key.F, chord.Key);
        Assert.Equal(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control, chord.Modifiers);
        Assert.True(ReaderShortcuts.InWorkspace(ShortcutAction.FindReplace, false));
        Assert.False(ReaderShortcuts.InWorkspace(ShortcutAction.FindReplace, true));
        Assert.Null(ReaderShortcuts.Conflict(new Dictionary<string, string>()));
    }

    [Fact]
    public async Task QaWindowFiltersNavigatesAndRechecksAfterTranslationIsConfirmed()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "qa.pdf");
        Assert.True(session.TryApplyOcr(0, [new OcrLine("Unfinished sentence.",
            PageQuad.FromRect(new PageRect(.1, .2, .5, .05)), .98, [])], false, default));
        var entry = Assert.Single(session.CreateSentenceOutline().GetPage(0));
        session.ConfirmSentenceOriginal(entry, "Unfinished sentence.");
        await ui.Session.Dispatch(() =>
        {
            QaIssue? selected = null;
            var window = new QaWindow(session, issue => { selected = issue; return Task.CompletedTask; });
            try
            {
                window.Show();
                var rows = window.FindControl<StackPanel>("IssueList")!;
                var button = Assert.IsType<Button>(Assert.Single(rows.Children));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(entry.Id, selected!.Entry.Id);
                Assert.Equal(0, selected.Page);
                var filter = window.FindControl<ComboBox>("RuleFilter")!;
                filter.SelectedIndex = 1;
                Assert.Empty(rows.Children);
                filter.SelectedIndex = 2;
                Assert.Single(rows.Children);
                session.ConfirmSentenceTranslation(entry, "Finished sentence.");
                window.FindControl<Button>("RecheckButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(rows.Children);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
