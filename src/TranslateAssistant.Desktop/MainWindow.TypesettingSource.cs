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
    private bool pictureTool;
    private bool overSource;
    private bool overOutline;
    private PagePoint? hoverPoint;
    private readonly Dictionary<string, Button> outlineButtons = [];
    private IReadOnlyList<PdfImageRegion> sourceImages = [];
    private PageSize sourceSize;
    private double sourceZoom = 1;
    private bool placingPicture;
    private bool sourceReady;
    private CancellationTokenSource? sourceRender;
    private bool AltImage => pictureTool && heldModifiers.HasFlag(KeyModifiers.Alt);

    private void ConnectSource()
    {
        ConnectDeck();
        SizeChanged += (_, _) => QueueShortcutHints();
        SourcePane.PointerEntered += (_, _) => { overSource = true; QueueShortcutHints(); };
        SourcePane.PointerExited += (_, _) => { overSource = false; QueueShortcutHints(); };
        SourceOutline.PointerEntered += (_, _) => { overOutline = true; SourceHint.Text = Ui.Text("点击已确认的句子插入文字"); QueueShortcutHints(); };
        SourceOutline.PointerExited += (_, _) => { overOutline = false; SourceHint.Text = SourceInstruction(); ClearSourceHover(); QueueShortcutHints(); };
        SourcePage.PagePositionClicked += async (point, modifiers) =>
        {
            if (!sourceReady) return;
            if (!pictureTool) PlaceAt(point, SourceText.Original);
            else if (modifiers.HasFlag(KeyModifiers.Alt))
            {
                if (ImageAt(point) is { } image) await PlacePicture(image.Bounds, image);
                else SourceHint.Text = Ui.Text("未找到独立图片，请拖框选择");
            }
        };
        SourcePage.BrowseAreaSelected += async (area, _) =>
        {
            if (sourceReady && pictureTool) await PlacePicture(area, null);
        };
        SourcePage.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!sourceReady) return;
            ClearSourceHover();
            if (!pictureTool && e.GetCurrentPoint(SourcePage).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
            {
                e.Handled = true;
                PlaceAt(SourcePoint(e), SourceText.Translation);
            }
        }, RoutingStrategies.Tunnel);
        SourcePage.PointerMoved += (_, e) =>
        {
            if (!sourceReady || e.GetCurrentPoint(SourcePage).Properties.IsLeftButtonPressed) return;
            hoverPoint = SourcePoint(e);
            UpdateSourceHover();
        };
        SourcePage.PointerExited += (_, _) => ClearSourceHover();
        SourceScroll.ScrollChanged += (_, _) => { if (hoverPoint.HasValue) ClearSourceHover(); };
        SourceScroll.AddHandler(PointerWheelChangedEvent, async (_, e) =>
        {
            if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
            {
                await TurnPageWithWheel(SourceScroll, sourceWheelGate, e);
                return;
            }
            if (!HasCommandModifier(e.KeyModifiers) || e.Delta.Y == 0) return;
            e.Handled = true;
            SetSourceZoom(sourceZoom * WheelZoomFactor(e.Delta.Y), e.GetPosition(SourceScroll));
        }, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => ClearSourceHover();
    }

    private void ConnectDeck()
    {
        // Keep the deck outside the scroller so zooming and scrolling never move it.
        var offset = new TranslateTransform();
        SourceDeck.RenderTransform = offset;
        double anchor = 0;
        void Move(double y)
        {
            double limit = Math.Max(0, (SourceScroll.Bounds.Height - SourceDeck.Bounds.Height) / 2 - 8);
            offset.Y = Math.Clamp(y, -limit, limit);
        }
        SourceDeckGrip.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(SourceDeckGrip).Properties.IsLeftButtonPressed) return;
            anchor = e.GetPosition(SourcePane).Y - offset.Y;
            e.Pointer.Capture(SourceDeckGrip);
            e.Handled = true;
        };
        SourceDeckGrip.PointerMoved += (_, e) =>
        {
            if (e.Pointer.Captured == SourceDeckGrip) Move(e.GetPosition(SourcePane).Y - anchor);
        };
        SourceDeckGrip.PointerReleased += (_, e) =>
        {
            if (e.Pointer.Captured == SourceDeckGrip) e.Pointer.Capture(null);
        };
        SourceScroll.SizeChanged += (_, _) => Move(offset.Y);
    }

    private PagePoint SourcePoint(PointerEventArgs e)
    {
        var p = e.GetPosition(SourcePage);
        return new PagePoint(p.X / SourcePage.Bounds.Width, p.Y / SourcePage.Bounds.Height);
    }

    private void PlaceAt(PagePoint point, SourceText kind)
    {
        if (CurrentOutline()?.Find(CurrentPage, point) is { } entry) PlaceSentence(entry, kind);
        else SourceHint.Text = Ui.Text("这里没有可选的 OCR 句子，请点击已识别的文字");
    }

    private PdfImageRegion? ImageAt(PagePoint point) =>
        sourceImages.LastOrDefault(image => image.Quad.Contains(point));

    private void UpdateSourceHover()
    {
        if (!sourceReady || hoverPoint is not { } point) return;
        if (!pictureTool) HighlightSource(CurrentOutline()?.Find(CurrentPage, point));
        else SourcePage.ShowMultiSelected(AltImage && ImageAt(point) is { } image ? [image.Quad] : []);
    }

    private Button? highlightedRow;

    private void HighlightSource(SentenceOutlineEntry? entry)
    {
        SourcePage.ShowMultiSelected(entry?.Locations.FirstOrDefault(l => l.Page == CurrentPage)?.Regions ?? []);
        var row = entry is null ? null : outlineButtons.GetValueOrDefault(entry.Id);
        if (row == highlightedRow) return;
        highlightedRow?.Classes.Remove("tonal");
        highlightedRow?.Classes.Add("quiet");
        highlightedRow = row;
        if (row is null) return;
        row.Classes.Remove("quiet");
        row.Classes.Add("tonal");
        if (!overOutline) row.BringIntoView();
    }

    private void ClearSourceHover()
    {
        hoverPoint = null;
        SourcePreviewCard.IsVisible = false;
        HighlightSource(null);
    }

    private void PreviewSource(SentenceOutlineEntry entry, string original, PointerEventArgs e)
    {
        if (!sourceReady) return;
        HighlightSource(entry);
        if (!SourcePreviewCard.IsVisible || SourcePreviewText.Text != original)
        {
            SourcePreviewText.Text = original;
            SourcePreviewCard.IsVisible = true;
            SourcePreviewCard.Measure(new Size(320, SourcePreview.Bounds.Height - 12));
        }
        var cursor = e.GetPosition(SourcePreview);
        var size = SourcePreviewCard.DesiredSize;
        Canvas.SetLeft(SourcePreviewCard, Math.Clamp(cursor.X + 16, 4, Math.Max(4, SourcePreview.Bounds.Width - size.Width - 6)));
        Canvas.SetTop(SourcePreviewCard, cursor.Y + size.Height + 20 < SourcePreview.Bounds.Height
            ? cursor.Y + 14 : Math.Max(4, cursor.Y - size.Height - 10));
    }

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

    private void SetSourceZoom(double zoom, Point? position = null)
    {
        double clamped = Math.Clamp(zoom, .5, 4);
        if (sourceSize.Width <= 0 || SourceScroll.Bounds.Width < 1)
        {
            sourceZoom = clamped;
            return;
        }
        Point focus = position ?? new Point(SourceScroll.Viewport.Width / 2, SourceScroll.Viewport.Height / 2);
        Point? onPage = position is not null ? SourceScroll.TranslatePoint(focus, SourcePage) : null;
        PagePoint? anchor = onPage is { } local && SourcePage.Bounds.Width > 0 && SourcePage.Bounds.Height > 0 &&
            new Rect(SourcePage.Bounds.Size).Contains(local)
            ? new PageViewport(new PageRect(0, 0, SourcePage.Bounds.Width, SourcePage.Bounds.Height))
                .ToPage(new PagePoint(local.X, local.Y)) : null;

        sourceZoom = clamped;
        SourcePage.Width = Math.Max(1, SourceScroll.Bounds.Width - 20) * sourceZoom;
        SourcePage.Height = SourcePage.Width * sourceSize.Height / sourceSize.Width;
        SourceZoom.Content = sourceZoom.ToString("P0");

        if (anchor is { } point)
        {
            SourceScroll.UpdateLayout();
            if (SourcePage.Bounds.Width > 0 && SourcePage.Bounds.Height > 0)
            {
                Point? moved = SourcePage.TranslatePoint(new Point(point.X * SourcePage.Bounds.Width,
                    point.Y * SourcePage.Bounds.Height), SourceScroll);
                if (moved is { } newPosition)
                    SourceScroll.Offset += newPosition - focus;
            }
        }
    }

    private void ToggleWordWidth(object? sender, RoutedEventArgs e) => SetWordWidth(SourcePane.IsVisible);

    private void SetWordWidth(bool expanded)
    {
        // Span the existing columns so splitter weights and the PDF scroll offset survive.
        ClearSourceHover();
        overOutline = overSource = false;
        SourcePane.IsVisible = SourceSplitter.IsVisible = !expanded;
        Grid.SetColumn(WordSurface, expanded ? 0 : 2);
        Grid.SetColumnSpan(WordSurface, expanded ? 3 : 1);
        WordExpand.Content = expanded ? Ui.Text("展开 PDF") : Ui.Text("收起 PDF");
        if (WordWorkspace.IsVisible)
        {
            SourceHint.Text = SourceInstruction();
            if (!expanded && !sourceReady && sourceRender == null) _ = RenderSource();
            MaterialMotion.Reveal(WordSurface);
            word?.Focus();
        }
        QueueShortcutHints();
    }

    private void ToggleSourceOutline(object? sender, RoutedEventArgs e) => SetSourceOutline(!SourceOutline.IsVisible);

    private void SetSourceOutline(bool visible)
    {
        ClearSourceHover();
        SourceOutline.IsVisible = visible;
        OutlineRail.IsVisible = !visible;
        RefreshSourceOutline();
        QueueShortcutHints();
    }

    private void SourceToolClicked(object? sender, RoutedEventArgs e) => SelectSourceTool(sender == SourcePictureTool);

    private void SelectSourceTool(bool picture)
    {
        pictureTool = picture;
        foreach (var button in new[] { SourceTextTool, SourcePictureTool })
        {
            bool selected = (button == SourcePictureTool) == picture;
            button.Classes.Set("tonal", selected);
            button.Classes.Set("quiet", !selected);
        }
        SourcePage.Tool = picture ? PageTool.Picture : PageTool.Browse;
        if (hoverPoint.HasValue)
        {
            HighlightSource(null);
            UpdateSourceHover();
        }
        SourceHint.Text = SourceInstruction();
        QueueShortcutHints();
    }

    private string SourceInstruction() => !SourcePane.IsVisible ? "" : session is null ? Ui.Text("打开 PDF 或工程") :
        !pictureTool ? Ui.Text("点击已确认的句子插入文字") :
        AltImage ? (sourceImages.Count == 0 ? Ui.Text("未找到独立图片，请拖框选择") : Ui.Text("点击高亮图片"))
        : Ui.Text("拖框截取图片");

    private void RefreshSourceOutline()
    {
        if (!WordWorkspace.IsVisible) return;
        ClearSourceHover();
        SourceList.Children.Clear();
        outlineButtons.Clear();
        if (!SourceOutline.IsVisible || session is null || CurrentOutline() is not { } outline) return;
        foreach (var entry in outline.Entries.Where(e => e.Locations.Any(l => l.Page == CurrentPage)))
        {
            var edit = session.GetSentenceEdit(entry);
            if (edit?.IsDeleted == true) continue;
            string original = edit?.OriginalText ?? entry.Text;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("22,*"), ColumnSpacing = 4 };
            row.Children.Add(new TextBlock
            {
                Text = (outlineButtons.Count + 1).ToString("D2"), FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center, Opacity = .65
            });
            var label = new TextBlock
            {
                Text = original, MaxLines = 1, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
                Opacity = edit?.OriginalConfirmed == true || edit?.Translation is not null ? 1 : .6
            };
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            var item = new Button
            {
                Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(7, 6), Content = row
            };
            Avalonia.Automation.AutomationProperties.SetName(item, original);
            item.PointerEntered += (_, e) =>
            {
                if (!sourceReady) return;
                var area = entry.Locations.First(l => l.Page == CurrentPage).Regions.FirstOrDefault().Bounds;
                SourcePage.BringIntoView(new Rect(area.X * SourcePage.Width, area.Y * SourcePage.Height,
                    area.Width * SourcePage.Width, area.Height * SourcePage.Height));
                PreviewSource(entry, original, e);
            };
            item.PointerMoved += (_, e) => PreviewSource(entry, original, e);
            item.PointerExited += (_, _) => ClearSourceHover();
            item.Click += (_, _) => PlaceSentence(entry, SourceText.Original);
            item.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(item).Properties.PointerUpdateKind != PointerUpdateKind.RightButtonPressed) return;
                e.Handled = true;
                PlaceSentence(entry, SourceText.Translation);
            }, RoutingStrategies.Tunnel);
            outlineButtons[entry.Id] = item;
            SourceList.Children.Add(item);
        }
        if (SourceList.Children.Count == 0)
            SourceList.Children.Add(new TextBlock { Text = Ui.Text("本页暂无 OCR 条目"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8) });
    }

    private static string MissingSource(SourceText kind) => kind == SourceText.Translation
        ? Ui.Text("请先在翻译工作区确认译文") : Ui.Text("请先在翻译工作区确认原文");

    private void PlaceSentence(SentenceOutlineEntry entry, SourceText kind)
    {
        if (word is null || !WordWorkspace.IsVisible || wordCommandRunning || busyWithFile || closing ||
            session is null || !entry.Locations.Any(l => l.Page == CurrentPage)) return;
        var value = WordEditor.ConfirmedText(entry, session.GetSentenceEdit(entry), kind);
        if (value is null) { SourceHint.Text = MissingSource(kind); return; }
        try
        {
            SourceHint.Text = word.InsertText(value) ? Ui.Text("已插入文字") : Ui.Text("请先在右侧正文中放置光标");
        }
        catch (Exception error) { SourceError(error, CurrentPage); }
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
        catch (Exception error) { SourceError(error, page, owner.Lifetime); }
        finally
        {
            SetWordBusy(null);
            placingPicture = false;
            QueueShortcutHints();
            target.Focus();
        }
    }

    private void SourceError(Exception error, int page, CancellationToken cancellationToken = default)
    {
        App.Log.Write("排版", "读取或插入 PDF 内容", "失败", $"第 {page + 1} 页", LogLevel.Error, error);
        if (!cancellationToken.IsCancellationRequested)
            SourceHint.Text = Ui.Text("操作失败，请查看应用日志");
    }

    private void ClearSource()
    {
        sourceRender?.Cancel();
        sourceRender = null;
        sourceReady = false;
        sourceImages = [];
        SourcePage.PictureObjectsEnabled = false;
        sourceSize = default;
        SourcePage.ShowImage(null);
        ClearSourceHover();
    }

    private async Task RenderSource(bool refreshPaper = false)
    {
        var cached = refreshPaper ? SourcePage.RawRaster : null;
        if (cached is null)
        {
            ClearSource();
            if (!SourcePane.IsVisible)
            {
                SourceHint.Text = "";
                return;
            }
            SourceEmpty.IsVisible = session is null;
            SourceNavigation.IsVisible = session is not null;
            SourceScroll.IsVisible = session is not null;
            SourceHint.Text = SourceInstruction();
            SourceListScroll.Offset = SourceScroll.Offset = default;
            RefreshSourceOutline();
        }
        else
            sourceRender?.Cancel();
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
            var options = settings;
            var (size, pixels, display, images) = await Task.Run(() =>
            {
                var pdf = owner.Document;
                var size = pdf.GetPageSize(page);
                request.Token.ThrowIfCancellationRequested();
                var factor = Math.Min(3.0, 2800 / Math.Max(size.Width, size.Height));
                int w = Math.Max(1, (int)Math.Ceiling(size.Width * factor));
                int h = Math.Max(1, (int)Math.Ceiling(size.Height * factor));
                var pixels = cached ?? pdf.Render(page, new RasterArea(w, h, 0, 0, w, h));
                request.Token.ThrowIfCancellationRequested();
                var images = pdf.GetImages(page);
                return (size, pixels, DisplayRaster(pixels, options, pdf, page, request.Token, images), images);
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            sourceSize = size;
            SetSourceZoom(sourceZoom);
            SourcePage.ShowImage(CreateBitmap(display), pixels);
            // A full-page scan is not an independently selectable illustration.
            sourceImages = images.Where(i => i.Bounds.Area < .995).ToArray();
            SourcePage.PictureObjectsEnabled = sourceImages.Count != 0;
            SourceHint.Text = SourceInstruction();
            sourceReady = true;
            QueueShortcutHints();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
        catch (Exception error) { SourceError(error, page, request.Token); }
        finally { if (sourceRender == request) sourceRender = null; }
    }
}
