using System.Net;
using System.Net.Http.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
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
public sealed class DesktopProductivityTests(WordUiFixture ui)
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
    public Task MaterialMotionInterruptsAndResetsOnTheRenderClock() => ui.Session.Dispatch(async () =>
    {
        bool previous = MaterialMotion.Reduced;
        var target = new Border();
        var window = new Window { Content = target };
        try
        {
            MaterialMotion.Reduced = false;
            window.Show();
            MaterialMotion.Reveal(target);
            await WaitFor(() => target.Opacity is >= 0.35 and < 1);
            MaterialMotion.SlideReveal(target, dx: -16, dy: 8);
            await WaitFor(() => target.RenderTransform?.Value is { M31: < 0, M32: > 0 });
            MaterialMotion.PopIn(target);
            await WaitFor(() => target.RenderTransform?.Value is { M11: < 1, M22: < 1, M32: > 0 });
            Assert.Equal(RelativePoint.Center, target.RenderTransformOrigin);

            MaterialMotion.PageTurn(target, -1);
            await WaitFor(() => target.RenderTransform?.Value.M31 < 0);
            MaterialMotion.PageTurn(target, 0);
            await WaitFor(() => target.Opacity is >= 0.78 and < 1);
            Assert.Null(target.RenderTransform);
            for (int i = 0; i < 20; i++)
            {
                MaterialMotion.Reveal(target);
                MaterialMotion.SlideReveal(target);
                MaterialMotion.PopIn(target);
                MaterialMotion.PageTurn(target, 1);
            }
            await WaitFor(() => target.RenderTransform?.Value.M31 > 0 && target.Opacity is >= 0.72 and < 1);
            await WaitFor(() => target.RenderTransform is null && target.Opacity == 1);

            MaterialMotion.PopIn(target);
            await WaitFor(() => target.RenderTransform is not null);
            MaterialMotion.Reduced = true;
            AssertSettled();
            MaterialMotion.Reveal(target);
            AssertSettled();
            MaterialMotion.SlideReveal(target);
            AssertSettled();
            MaterialMotion.PopIn(target);
            AssertSettled();
            MaterialMotion.PageTurn(target, -1);
            AssertSettled();
            return true;

            void AssertSettled()
            {
                Assert.Equal(1, target.Opacity);
                Assert.Null(target.RenderTransform);
                Assert.False(target.IsAnimating(Visual.OpacityProperty));
                Assert.False(target.IsAnimating(Visual.RenderTransformProperty));
            }
        }
        finally
        {
            window.Close();
            MaterialMotion.Reduced = previous;
        }
    }, CancellationToken.None);

    [Fact]
    public Task SettingsLoadAndSaveReduceMotionAndUpdateReaderTransitions() => WithReader(async (window, _, store) =>
    {
        var button = window.FindControl<Button>("TranslationTab")!;
        var bar = window.FindControl<ProgressBar>("TranslationProgressBar")!;
        Assert.True(MaterialMotion.Reduced);
        Assert.Contains("reduced-motion", window.Classes);
        Assert.Null(button.Transitions);
        Assert.Null(bar.Transitions);
        bar.IsVisible = true;
        bar.Value = 0.5;
        Assert.Equal(0.5, bar.Value);
        window.UpdateLayout();
        var borders = bar.GetVisualDescendants().OfType<Border>().ToList();
        var indicator = borders.Single(b => b.Name == "PART_Indicator");
        var fill = Assert.Single(borders.Select(b => b.RenderTransform).OfType<ScaleTransform>());
        Assert.Equal(0.5, fill.ScaleX);
        await ChangePreference(false);
        Assert.NotNull(button.Transitions);
        Assert.NotNull(bar.Transitions);
        int widthChanges = 0;
        indicator.PropertyChanged += (_, e) =>
        {
            if (e.Property == Control.WidthProperty) widthChanges++;
        };
        bar.Value = 1;
        await WaitFor(() => fill.ScaleX is > 0.5 and < 1);
        bar.Value = 0.25;
        await WaitFor(() => fill.ScaleX == 0.25);
        Assert.Equal(0, widthChanges);
        await ChangePreference(true);
        Assert.Null(button.Transitions);
        Assert.Null(bar.Transitions);
        bar.Value = 1;
        Assert.Equal(1, fill.ScaleX);

        async Task ChangePreference(bool enabled)
        {
            window.FindControl<MenuItem>("SettingsButton")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var dialog = Assert.IsType<SettingsWindow>(Assert.Single(window.OwnedWindows));
            await WaitFor(() => dialog.IsLoaded);
            Assert.Equal(!enabled, dialog.Classes.Contains("reduced-motion"));
            var reduceMotion = dialog.FindControl<CheckBox>("ReduceMotion")!;
            Assert.Equal(!enabled, reduceMotion.IsChecked);
            reduceMotion.IsChecked = enabled;
            Click(dialog.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Content, Ui.Text("保存"))));
            await WaitFor(() => MaterialMotion.Reduced == enabled);
            Assert.Equal(enabled, window.Classes.Contains("reduced-motion"));
            Assert.Equal(enabled, store.Load().ReduceMotion);
        }
    }, new AppSettings { ReduceMotion = true });

    [Fact]
    public Task PageMotionFollowsTheLastNavigationAndSettles() => WithReader(async (window, session) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var canvas = window.FindControl<PageSurface>("PageCanvas")!;
        var next = window.FindControl<Button>("NextButton")!;
        var previous = window.FindControl<Button>("PreviousButton")!;
        Click(next);
        Click(previous);
        Click(next);
        await WaitFor(() => canvas.RawRaster != null && canvas.RenderTransform?.Value.M31 > 0);
        Click(previous);
        await WaitFor(() => canvas.RawRaster != null && canvas.RenderTransform?.Value.M31 < 0);
        await WaitFor(() => canvas.RenderTransform is null && canvas.Opacity == 1);
        Assert.Equal(0, session.State.CurrentPage);
    });

    [Fact]
    public Task OutlineMotionOnlyRunsWhenOpeningAnEditor() => WithReader(async (window, session) =>
    {
        SeedPage(session, 0, "First.");
        await window.OpenDocument(() => Task.FromResult(session));
        var outline = window.FindControl<StackPanel>("OutlineList")!;
        Button Locate() => outline.GetLogicalDescendants().OfType<Button>().Single(b => b.Classes.Contains("outlineLocate"));
        Border Editor() => outline.GetLogicalDescendants().OfType<Border>().Single(b => b.Classes.Contains("outlineEditor"));
        Click(Locate());
        await WaitFor(() => Editor().RenderTransform?.Value.M32 > 0);
        Click(Locate());
        Assert.False(Editor().IsAnimating(Visual.RenderTransformProperty));
        TranslationEditor(outline)!.Text = "第一句";
        Assert.Equal(1, Editor().Opacity);
        Assert.Null(Editor().RenderTransform);
    });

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
        Assert.False(window.FindControl<Button>("QuickSaveButton")!.IsVisible);
        Assert.False(window.FindControl<Button>("QuickFindButton")!.IsVisible);
        Assert.False(window.FindControl<Button>("QuickQaButton")!.IsVisible);
        await window.OpenDocument(() => Task.FromResult(session));
        Assert.False(card.IsVisible);
        Assert.True(batch.IsEnabled);
        Assert.True(window.FindControl<ScrollViewer>("PageScroll")!.IsVisible);
        Assert.False(window.FindControl<ProgressBar>("TranslationProgressBar")!.IsVisible);
    });

    [Fact]
    public Task ReaderHeadingTracksBookProgressDirtyEditsUndoAndQuickSave() => WithReader(async (window, session) =>
    {
        using var files = new TestFiles();
        SeedPage(session, 0, "First.");
        var second = Assert.Single(SeedPage(session, 1, "Second."));
        session.ConfirmSentenceTranslation(second, "第二句");
        await session.SaveAsync(files.PathFor("reader.taproj"));
        await window.OpenDocument(() => Task.FromResult(session));
        var title = window.FindControl<TextBlock>("DocumentName")!;
        var bar = window.FindControl<ProgressBar>("TranslationProgressBar")!;
        var progress = window.FindControl<TextBlock>("TranslationProgressText")!;
        var save = window.FindControl<Button>("QuickSaveButton")!;
        var outline = window.FindControl<StackPanel>("OutlineList")!;
        Assert.Equal("reader.pdf", title.Text);
        await WaitFor(() => bar.IsVisible && bar.Value == .5);
        Assert.Equal(Ui.Format($"已译 {1}/{2} · {50}%"), progress.Text);
        Click(outline.GetLogicalDescendants().OfType<Button>().Single(b => b.Classes.Contains("outlineToggle")));
        TranslationEditor(outline)!.Text = "第一句";
        Click(outline.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Ui.Text("确认译文"))));
        Assert.Equal("• reader.pdf", title.Text);
        await WaitFor(() => bar.Value == 1);
        Assert.Equal(Ui.Format($"已译 {2}/{2} · {100}%"), progress.Text);
        Click(save);
        await WaitFor(() => save.IsEnabled && !session.IsDirty);
        Assert.Equal("reader.pdf", title.Text);
        window.FindControl<MenuItem>("UndoProjectMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal("• reader.pdf", title.Text);
        await WaitFor(() => bar.Value == .5);
        Assert.Equal(Ui.Format($"已译 {1}/{2} · {50}%"), progress.Text);
        Click(window.FindControl<Button>("QuickFindButton")!);
        Assert.True(window.FindControl<Border>("FindReplaceBar")!.IsVisible);
    });

    [Theory]
    [InlineData(InterfaceLanguage.Chinese)]
    [InlineData(InterfaceLanguage.English)]
    [InlineData(InterfaceLanguage.Japanese)]
    [InlineData(InterfaceLanguage.Korean)]
    public Task ReaderActionsFitWithInlineMenuAtMinimumWidth(InterfaceLanguage language) =>
        WithReader(async (window, session, _) =>
        {
            var entry = Assert.Single(SeedPage(session, 0, "First."));
            session.ConfirmSentenceOriginal(entry, entry.Text);
            await window.OpenDocument(() => Task.FromResult(session));
            window.Width = 850;
            // 在 macOS 无头环境中也测量内嵌菜单。
            var menu = window.FindControl<Menu>("ReaderMenu")!;
            menu.IsVisible = true;
            var update = window.FindControl<Button>("UpdateBadgeButton")!;
            const string version = "v1.0.0";
            update.Content = Ui.Format($"↑ 新版本 {version}");
            update.IsVisible = true;
            var progress = window.FindControl<TextBlock>("TranslationProgressText")!;
            await WaitFor(() => progress.IsVisible && window.ClientSize.Width == 850);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var heading = window.FindControl<Grid>("ReaderHeading")!;
            double edge = heading.TranslatePoint(new Point(heading.Bounds.Width, 0), window)!.Value.X;
            Assert.True(progress.TranslatePoint(new Point(progress.Bounds.Width, 0), window)!.Value.X <= edge);
            foreach (var name in new[] { "ReaderMenu", "UpdateBadgeButton", "QuickSaveButton", "QuickFindButton",
                "QuickQaButton", "InspectorButton" })
            {
                var control = window.FindControl<Control>(name)!;
                Assert.True(control.IsEffectivelyVisible && control.Bounds.Width > 0, name);
                var left = control.TranslatePoint(default, window)!.Value.X;
                Assert.True(left >= edge, name);
                edge = left + control.Bounds.Width;
            }
            Assert.True(edge <= window.ClientSize.Width);
            var qa = window.FindControl<TabItem>("QaTab")!;
            var tabs = window.FindControl<TabControl>("InspectorTabs")!;
            Assert.True(qa.TranslatePoint(new Point(qa.Bounds.Width, 0), tabs)!.Value.X <= tabs.Bounds.Width);
            tabs.SelectedItem = qa;
            var issues = window.FindControl<ListBox>("QaTabList")!;
            await WaitFor(() => issues.ItemCount == 1);
            var issue = Assert.IsType<QaIssue>(issues.Items[0]);
            Assert.Equal(Ui.Text("原文已确认但缺少译文"), issue.Summary);
            Assert.Equal(Ui.Format($"原文：{entry.Text}"), issue.Detail);
            if (language != InterfaceLanguage.Chinese)
                Assert.NotEqual("原文已确认但缺少译文", issue.Summary);
        }, new AppSettings { UiLanguage = language, InspectorWidth = AppSettingsStore.MinInspectorWidth });

    [Fact]
    public Task InspectorQaFiltersNavigatesAndRefreshesOnReselectAndRecheck() => WithReader(async (window, session, _) =>
    {
        var entry = Assert.Single(SeedPage(session, 1, "Unfinished sentence."));
        session.ConfirmSentenceOriginal(entry, entry.Text);
        await window.OpenDocument(() => Task.FromResult(session));
        var inspector = window.FindControl<Border>("Inspector")!;
        var tabs = window.FindControl<TabControl>("InspectorTabs")!;
        var qa = window.FindControl<TabItem>("QaTab")!;
        var filter = window.FindControl<ComboBox>("QaTabFilter")!;
        var issues = window.FindControl<ListBox>("QaTabList")!;
        var summary = window.FindControl<TextBlock>("QaTabSummary")!;
        var recheck = window.FindControl<Button>("QaTabRecheck")!;
        Assert.False(inspector.IsVisible);
        Click(window.FindControl<Button>("QuickQaButton")!);
        Assert.True(inspector.IsVisible);
        Assert.Same(qa, tabs.SelectedItem);
        Assert.Empty(window.OwnedWindows);
        await WaitFor(() => recheck.IsEnabled && issues.ItemCount == 1);
        Assert.Equal(Ui.Format($"{1}/{1} 项"), summary.Text);
        Assert.Equal(entry.Id, Assert.IsType<QaIssue>(issues.Items[0]).Entry.Id);
        filter.SelectedIndex = 1;
        Assert.Empty(issues.Items);
        filter.SelectedIndex = 2;
        Assert.Single(issues.Items);
        issues.SelectedIndex = 0;
        var outline = window.FindControl<StackPanel>("OutlineList")!;
        await WaitFor(() => tabs.SelectedIndex == 0 && TranslationEditor(outline) != null);
        Assert.Equal(1, session.State.CurrentPage);
        TranslationEditor(outline)!.Text = "已完成。";
        Click(outline.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, Ui.Text("确认译文"))));
        tabs.SelectedItem = qa;
        await WaitFor(() => recheck.IsEnabled && summary.Text == Ui.Format($"{0}/{0} 项"));
        Assert.Empty(issues.Items);
        Assert.Equal(ProjectUndoKind.Sentence, session.UndoLastChange());
        Click(recheck);
        await WaitFor(() => recheck.IsEnabled && issues.ItemCount == 1);
        Click(window.FindControl<Button>("InspectorButton")!);
        session.ConfirmSentenceTranslation(entry, "Finished.");
        window.FindControl<MenuItem>("QaMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => recheck.IsEnabled && issues.ItemCount == 0);
        Assert.True(inspector.IsVisible);
        Assert.Same(qa, tabs.SelectedItem);
        Assert.Empty(window.OwnedWindows);
    }, new AppSettings { ShowInspectorOnOpen = false });

    [Fact]
    public Task ReselectingQaAfterEditingUsesLatestSnapshot() => WithReader(async (window, session) =>
    {
        var entry = Assert.Single(SeedPage(session, 0, "Example 17."));
        session.ConfirmSentenceOriginal(entry, entry.Text);
        await window.OpenDocument(() => Task.FromResult(session));
        var tabs = window.FindControl<TabControl>("InspectorTabs")!;
        var qa = window.FindControl<TabItem>("QaTab")!;
        tabs.SelectedItem = qa;
        tabs.SelectedIndex = 0;
        session.ConfirmSentenceTranslation(entry, "示例。");
        tabs.SelectedItem = qa;
        await WaitFor(() => window.FindControl<Button>("QaTabRecheck")!.IsEnabled);
        var issues = window.FindControl<ListBox>("QaTabList")!;
        Assert.Equal(QaRuleKind.MissingNumber, Assert.IsType<QaIssue>(Assert.Single(issues.Items)).Rule);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task WheelAtTopLandsAtPreviousPageBottomInBothWorkspaces(bool typesetting) =>
        WithReader(async (window, session) =>
        {
            using var files = new TestFiles();
            session.SetView(1, 4, false, 300);
            await session.SaveAsync(files.PathFor("reader.taproj"));
            await window.OpenDocument(() => Task.FromResult(session));
            if (typesetting)
                Click(window.FindControl<Button>("TypesettingTab")!);
            var canvas = window.FindControl<PageSurface>(typesetting ? "SourcePage" : "PageCanvas")!;
            var scroll = window.FindControl<ScrollViewer>(typesetting ? "SourceScroll" : "PageScroll")!;
            await WaitFor(() => canvas.RawRaster != null);
            window.UpdateLayout();
            Assert.True(scroll.ScrollBarMaximum.Y > 0);
            var point = scroll.TranslatePoint(new Point(20, 20), window)!.Value;
            window.MouseWheel(point, new Vector(0, 1));
            await WaitFor(() => session.State.CurrentPage == 0 && canvas.RawRaster != null);
            Assert.Equal(scroll.ScrollBarMaximum.Y, scroll.Offset.Y, 1);
            await Task.Delay(270);
            window.MouseWheel(point, new Vector(0, -1));
            await WaitFor(() => session.State.CurrentPage == 1 && canvas.RawRaster != null);
            Assert.Equal(0, scroll.Offset.Y);
        });

    [Fact]
    public Task DisabledWheelTurningStillAllowsCommandZoom() => WithReader(async (window, session, _) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var scroll = window.FindControl<ScrollViewer>("PageScroll")!;
        window.UpdateLayout();
        var point = scroll.TranslatePoint(new Point(20, 20), window)!.Value;
        window.MouseWheel(point, new Vector(0, -1));
        Assert.Equal(0, session.State.CurrentPage);
        window.MouseWheel(point, new Vector(0, 1), RawInputModifiers.Control);
        Assert.False(session.State.FitToWindow);
        Assert.Equal(0, session.State.CurrentPage);
    }, new AppSettings { WheelPageTurn = false });

    [Fact]
    public Task PdfSelectionAndOcrBoundsFollowAccentExceptOnNightPaper() => WithReader(async (window, session) =>
    {
        await window.OpenDocument(() => Task.FromResult(session));
        var page = window.FindControl<PageSurface>("PageCanvas")!;
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        await WaitFor(() => page.RawRaster != null);
        window.UpdateLayout();
        page.ShowLookupSelection(new PageRect(.2, .2, .2, .2));
        page.ShowOcrBounds([PageQuad.FromRect(new PageRect(.6, .2, .2, .2))]);
        try
        {
            foreach (var paper in new[] { PaperAppearance.Original, PaperAppearance.Sepia, PaperAppearance.Dimmed, PaperAppearance.Night })
            {
                page.PaperAppearance = paper;
                App.ApplyPalette(new() { ["Light.ReaderAccent"] = "#FF0000" });
                var before = Colors();
                App.ApplyPalette(new() { ["Light.ReaderAccent"] = "#00FF00", ["Dark.ReaderAccent"] = "#FF0000" });
                var after = Colors();
                if (paper == PaperAppearance.Night)
                    Assert.Equal(before, after);
                else
                {
                    Assert.True(after.Fill.Green > before.Fill.Green);
                    Assert.True(after.Bounds.Green > before.Bounds.Green);
                }
            }
            page.PaperAppearance = PaperAppearance.Original;
            var light = Colors().Fill;
            window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            Assert.True(Colors().Fill.Green < light.Green);
        }
        finally { App.ApplyPalette(null); }

        (SkiaSharp.SKColor Fill, SkiaSharp.SKColor Bounds) Colors()
        {
            Dispatcher.UIThread.RunJobs();
            using var bitmap = window.CaptureRenderedFrame()!;
            using var stream = new MemoryStream();
            bitmap.Save(stream);
            using var pixels = SkiaSharp.SKBitmap.Decode(stream.ToArray());
            var origin = page.TranslatePoint(default, window)!.Value;
            int y = (int)(origin.Y + .3 * page.Bounds.Height);
            int edge = (int)(origin.X + .6 * page.Bounds.Width);
            return (pixels.GetPixel((int)(origin.X + .3 * page.Bounds.Width), y),
                Enumerable.Range(edge - 1, 3).Select(x => pixels.GetPixel(x, y)).MaxBy(color => color.Green));
        }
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
        var deck = window.FindControl<Border>("SourceDeck")!;
        var offset = Assert.IsType<TranslateTransform>(deck.RenderTransform);

        Click(window.FindControl<Button>("NextButton")!);
        Click(window.FindControl<Button>("PreviousButton")!);
        Click(window.FindControl<Button>("TypesettingTab")!);
        await WaitFor(() => source.RawRaster != null);
        Assert.Equal(0, session.State.CurrentPage);
        Assert.Null(reader.RawRaster);
        Assert.Same(offset, deck.RenderTransform);

        Click(window.FindControl<Button>("SourceNext")!);
        Click(window.FindControl<Button>("SourcePrevious")!);
        Click(window.FindControl<Button>("SourceNext")!);
        Click(window.FindControl<Button>("TranslationTab")!);
        await WaitFor(() => reader.RawRaster != null);
        Assert.Equal(1, session.State.CurrentPage);
        Assert.Null(source.RawRaster);
        Assert.Same(offset, deck.RenderTransform);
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
            var range = controls.OfType<ComboBox>().Single(cb => Avalonia.Automation.AutomationProperties.GetName(cb) == Ui.Text("页码或页码范围"));
            var pages = Assert.Single(controls.OfType<TextBox>());
            async Task ExpectCount(int count)
            {
                var expected = Ui.Format($"预计生成 {count} 条译文草稿");
                await WaitFor(() => controls.OfType<TextBlock>().Any(b => b.Text is { } text && text.StartsWith(expected, StringComparison.Ordinal)));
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
        using var http = new HttpClient(new ProviderTests.Handler((_, call) => call <= 3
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
            var previous = Ui.LanguageTag;
            bool previousMotion = MaterialMotion.Reduced;
            Ui.Initialize(options.UiLanguage);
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
                MaterialMotion.Reduced = previousMotion;
                Ui.Initialize(previous switch
                {
                    "en" => InterfaceLanguage.English, "ja" => InterfaceLanguage.Japanese,
                    "ko" => InterfaceLanguage.Korean, _ => InterfaceLanguage.Chinese
                });
            }
            return true;
        }, CancellationToken.None);
    }

    [Fact]
    public void WheelZoomFactorScalesProportionallyAndSkipsRedundantRerenders()
    {
        Assert.Equal(1.0, MainWindow.WheelZoomFactor(0));
        Assert.Equal(1.12, MainWindow.WheelZoomFactor(1.0), 6);
        Assert.Equal(1.0 / 1.12, MainWindow.WheelZoomFactor(-1.0), 6);
        double fine = MainWindow.WheelZoomFactor(0.1);
        Assert.InRange(fine, 1.005, 1.02);
        // Clamps huge trackpad/wheel spikes without inertia.
        Assert.Equal(Math.Pow(1.12, 3), MainWindow.WheelZoomFactor(10), 6);
        Assert.Equal(Math.Pow(1.12, -3), MainWindow.WheelZoomFactor(-10), 6);

        Assert.True(MainWindow.ShouldSkipRerender(1000, 1400, 950, 1330));
        Assert.True(MainWindow.ShouldSkipRerender(1000, 1400, 1050, 1470));
        Assert.False(MainWindow.ShouldSkipRerender(1000, 1400, 1250, 1750));
        Assert.False(MainWindow.ShouldSkipRerender(1000, 1400, 600, 840));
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
