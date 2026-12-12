using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Diagnostics;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private SourceTool sourceTool;
    private IReadOnlyList<PdfImageRegion> sourceImages = [];
    private PageSize sourceSize;
    private double sourceZoom = 1;
    private bool placingPicture;
    private bool sourceReady;
    private CancellationTokenSource? sourceRender;

    private void ConnectSource()
    {
        SourcePage.PagePositionClicked += async (point, _) =>
        {
            if (!sourceReady) return;
            if (sourceTool == SourceTool.Picture)
            {
                if (ImageAt(point) is { } image) await PlacePicture(image.Bounds, image);
                else SourceHint.Text = Ui.Text("未找到独立图片，请拖框选择");
            }
            else if (CurrentOutline()?.Find(CurrentPage, point) is { } entry)
                PlaceSentence(entry);
            else SourceHint.Text = Ui.Text("这里没有可选的 OCR 句子，请点击已识别的文字");
        };
        SourcePage.BrowseAreaSelected += async (area, _) =>
        {
            if (sourceReady && sourceTool == SourceTool.Picture) await PlacePicture(area, null);
        };
        SourcePage.AddHandler(PointerPressedEvent, (_, _) => HighlightSource(null), RoutingStrategies.Tunnel);
        SourcePage.PointerMoved += (_, e) =>
        {
            if (!sourceReady || e.GetCurrentPoint(SourcePage).Properties.IsLeftButtonPressed) return;
            var p = e.GetPosition(SourcePage);
            var point = new PagePoint(p.X / SourcePage.Bounds.Width, p.Y / SourcePage.Bounds.Height);
            if (sourceTool == SourceTool.Picture)
                SourcePage.ShowMultiSelected(ImageAt(point) is { } image ? [image.Quad] : []);
            else HighlightSource(CurrentOutline()?.Find(CurrentPage, point));
        };
        SourcePage.PointerExited += (_, _) => HighlightSource(null);
        SourceScroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!HasCommandModifier(e.KeyModifiers) || e.Delta.Y == 0) return;
            e.Handled = true;
            SetSourceZoom(sourceZoom * (e.Delta.Y > 0 ? 1.25 : .8));
        }, RoutingStrategies.Tunnel);
    }

    private PdfImageRegion? ImageAt(PagePoint point) =>
        sourceImages.LastOrDefault(image => image.Quad.Contains(point));

    private void HighlightSource(SentenceOutlineEntry? entry) =>
        SourcePage.ShowMultiSelected(entry?.Locations.FirstOrDefault(l => l.Page == CurrentPage)?.Regions ?? []);

    private async void OpenSourceClicked(object? sender, RoutedEventArgs e)
    {
        if (wordCommandRunning || busyWithFile) return;
        var before = session;
        var message = StatusText.Text;
        await PickFile();
        if (before == session && message != StatusText.Text) SourceHint.Text = StatusText.Text;
    }

    private async void SourceNumberKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (int.TryParse(SourceNumber.Text, out int number)) await GoTo(number - 1);
        SourceNumber.Text = (CurrentPage + 1).ToString();
    }

    private void SourceZoomIn(object? sender, RoutedEventArgs e) => SetSourceZoom(sourceZoom * 1.25);
    private void SourceZoomOut(object? sender, RoutedEventArgs e) => SetSourceZoom(sourceZoom * .8);
    private void SourceFit(object? sender, RoutedEventArgs e) => SetSourceZoom(1);
    private void SourceResized(object? sender, SizeChangedEventArgs e) => SetSourceZoom(sourceZoom);

    private void SetSourceZoom(double zoom)
    {
        sourceZoom = Math.Clamp(zoom, .5, 4);
        if (sourceSize.Width <= 0 || SourceScroll.Bounds.Width < 1) return;
        SourcePage.Width = Math.Max(1, SourceScroll.Bounds.Width - 32) * sourceZoom;
        SourcePage.Height = SourcePage.Width * sourceSize.Height / sourceSize.Width;
        SourceZoom.Content = sourceZoom.ToString("P0");
    }

    private void ToggleSourceOutline(object? sender, RoutedEventArgs e)
    {
        SourceOutline.IsVisible = !SourceOutline.IsVisible;
        SourceOutlineToggle.Classes.Set("tonal", SourceOutline.IsVisible);
        SourceOutlineToggle.Classes.Set("quiet", !SourceOutline.IsVisible);
        if (SourceOutline.IsVisible && sourceTool == SourceTool.Picture)
            SourceToolClicked(SourceOriginal, e);
        else RefreshSourceOutline();
    }

    private void SourceToolClicked(object? sender, RoutedEventArgs e)
    {
        sourceTool = sender == SourcePictureTool ? SourceTool.Picture :
            sender == SourceTranslation ? SourceTool.Translation : SourceTool.Original;
        foreach (var button in new[] { SourceOriginal, SourceTranslation, SourcePictureTool })
        {
            button.Classes.Set("tonal", button == sender);
            button.Classes.Set("quiet", button != sender);
        }
        if (sourceTool == SourceTool.Picture && SourceOutline.IsVisible)
            ToggleSourceOutline(sender, e);
        SourcePage.Tool = sourceTool == SourceTool.Picture ? PageTool.Picture : PageTool.Browse;
        HighlightSource(null);
        SourceHint.Text = SourceInstruction();
        RefreshSourceOutline();
    }

    private string SourceInstruction() => session is null ? "" : sourceTool switch
    {
        SourceTool.Picture => Ui.Text("框选图片或点击高亮图片"),
        SourceTool.Translation => Ui.Text("点击句子插入已确认译文"),
        _ => Ui.Text("点击句子插入已确认原文")
    };

    private void RefreshSourceOutline()
    {
        if (!WordWorkspace.IsVisible || !SourceOutline.IsVisible) return;
        SourceList.Children.Clear();
        if (session is null || CurrentOutline() is not { } outline) return;
        foreach (var entry in outline.Entries.Where(e => e.Locations.Any(l => l.Page == CurrentPage)))
        {
            var edit = session.GetSentenceEdit(entry);
            if (edit?.IsDeleted == true) continue;
            var text = WordEditor.ConfirmedText(entry, edit, sourceTool);
            var item = new Button
            {
                Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 5),
                Content = new TextBlock
                {
                    Text = text ?? edit?.OriginalText ?? entry.Text, MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.Wrap,
                    Opacity = text is null ? .55 : 1
                }
            };
            if (text is null) ToolTip.SetTip(item, MissingSource());
            item.PointerEntered += (_, _) => HighlightSource(entry);
            item.PointerExited += (_, _) => HighlightSource(null);
            item.Click += (_, _) => PlaceSentence(entry);
            SourceList.Children.Add(item);
        }
        if (SourceList.Children.Count == 0)
            SourceList.Children.Add(new TextBlock { Text = Ui.Text("本页暂无 OCR 条目"), Margin = new Thickness(8) });
    }

    private string MissingSource() => sourceTool == SourceTool.Translation
        ? Ui.Text("请先在翻译工作区确认译文") : Ui.Text("请先在翻译工作区确认原文");

    private void PlaceSentence(SentenceOutlineEntry entry)
    {
        if (word is null || !WordWorkspace.IsVisible || wordCommandRunning || busyWithFile || closing ||
            session is null || !entry.Locations.Any(l => l.Page == CurrentPage)) return;
        var value = WordEditor.ConfirmedText(entry, session.GetSentenceEdit(entry), sourceTool);
        if (value is null) { SourceHint.Text = MissingSource(); return; }
        try
        {
            SourceHint.Text = word.InsertText(value) ? Ui.Text("已插入文字") : Ui.Text("请先在右侧正文中放置光标");
        }
        catch (Exception error) { SourceError(error); }
    }

    private async Task PlacePicture(PageRect area, PdfImageRegion? image)
    {
        if (session is not { } owner || word is not { } target || wordCommandRunning || busyWithFile || closing) return;
        int page = CurrentPage;
        placingPicture = true;
        SetWordBusy(Ui.Text("正在插入图片…"));
        try
        {
            var picture = await Task.Run(() => SourcePicture.Read(owner.Document, page, area, image), owner.Lifetime);
            if (session != owner || !WordWorkspace.IsVisible || CurrentPage != page) return;
            SourceHint.Text = target.InsertPicture(picture) ? Ui.Text("已插入图片") : Ui.Text("请先在右侧正文中放置光标");
        }
        catch (Exception error) { SourceError(error); }
        finally
        {
            SetWordBusy(null);
            placingPicture = false;
            target.Focus();
        }
    }

    private void SourceError(Exception error)
    {
        App.Log.Write("排版", "读取或插入 PDF 内容", "失败", $"第 {CurrentPage + 1} 页", LogLevel.Error, error);
        SourceHint.Text = Ui.Text("操作失败，请查看应用日志");
    }

    private void ClearSource()
    {
        sourceRender?.Cancel();
        sourceReady = false;
        sourceImages = [];
        sourceSize = default;
        SourcePage.ShowImage(null);
        HighlightSource(null);
    }

    private async Task RenderSource()
    {
        ClearSource();
        SourceEmpty.IsVisible = session is null;
        SourceNavigation.IsVisible = session is not null;
        SourceScroll.IsVisible = session is not null;
        SourceHint.Text = SourceInstruction();
        SourceListScroll.Offset = SourceScroll.Offset = default;
        RefreshSourceOutline();
        if (session is not { } owner) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        sourceRender = request;
        int page = CurrentPage;
        SourceNumber.Text = (page + 1).ToString();
        SourceCount.Text = "/ " + owner.Document.PageCount;
        SourcePrevious.IsEnabled = page > 0;
        SourceNext.IsEnabled = page + 1 < owner.Document.PageCount;
        try
        {
            var (size, pixels, images) = await Task.Run(() =>
            {
                var pdf = owner.Document;
                var size = pdf.GetPageSize(page);
                var factor = Math.Min(3.0, 2800 / Math.Max(size.Width, size.Height));
                int w = Math.Max(1, (int)Math.Ceiling(size.Width * factor));
                int h = Math.Max(1, (int)Math.Ceiling(size.Height * factor));
                var pixels = pdf.Render(page, new RasterArea(w, h, 0, 0, w, h));
                request.Token.ThrowIfCancellationRequested();
                return (size, pixels, pdf.GetImages(page));
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            sourceSize = size;
            SetSourceZoom(sourceZoom);
            SourcePage.ShowImage(CreateBitmap(pixels));
            sourceImages = images;
            sourceReady = true;
        }
        catch (Exception) when (request.IsCancellationRequested) { }
        catch (Exception error) { SourceError(error); }
        finally { if (sourceRender == request) sourceRender = null; }
    }
}
