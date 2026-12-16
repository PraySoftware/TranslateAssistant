using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private PageNavigatorItem[] navigatorPages = [];
    private PageNavigatorItem[] visibleNavigatorPages = [];
    private readonly Dictionary<Image, PageNavigatorItem> pendingThumbnails = [];
    private bool navigatorShown;
    private bool updatingNavigatorSelection;
    private bool navigatorSummaryDirty;
    private bool refreshingNavigator;
    private bool loadingThumbnails;

    private void TogglePageNavigatorClicked(object? sender, RoutedEventArgs e)
    {
        if (session is null || busyWithFile || closing)
            return;
        navigatorShown = !navigatorShown;
        UpdateInspectorLimit();
        if (!navigatorShown)
            pendingThumbnails.Clear();
        SetControls();
        if (navigatorShown)
        {
            MaterialMotion.SlideReveal(PageNavigatorPanel, dx: -16, dy: 0, durationMs: 185);
            foreach (Image image in PageNavigatorList.GetVisualDescendants().OfType<Image>())
                QueueThumbnail(image);
            UpdatePageNavigatorSelection(reveal: true);
            RefreshPageNavigatorWhenVisible();
        }
    }

    private void ResetPageNavigator(DocumentSession owner)
    {
        pendingThumbnails.Clear();
        navigatorPages = Enumerable.Range(0, owner.Document.PageCount).Select(page => new PageNavigatorItem(page)).ToArray();
        PageNavigatorFilter.SelectedIndex = 0;
        InvalidatePageNavigator();
        UpdatePageNavigatorItems();
    }

    private void InvalidatePageNavigator()
    {
        navigatorSummaryDirty = true;
        RefreshPageNavigatorWhenVisible();
    }

    private async void RefreshPageNavigatorWhenVisible()
    {
        if (refreshingNavigator || !navigatorShown || !navigatorSummaryDirty || session is not { } owner || closing)
            return;
        refreshingNavigator = true;
        try
        {
            while (navigatorShown && navigatorSummaryDirty && ReferenceEquals(session, owner) && !closing)
            {
                await Task.Delay(150, owner.Lifetime);
                if (!navigatorShown || closing || !ReferenceEquals(session, owner))
                    break;
                navigatorSummaryDirty = false;
                IReadOnlyList<PageReviewSummary> summaries =
                    await Task.Run(() => owner.GetPageReviewSummaries(owner.Lifetime), owner.Lifetime);
                if (!ReferenceEquals(session, owner) || closing)
                    break;
                for (int index = 0; index < summaries.Count; index++)
                    navigatorPages[index].Update(summaries[index]);
                UpdatePageNavigatorItems();
            }
        }
        catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
        finally
        {
            refreshingNavigator = false;
            RefreshPageNavigatorWhenVisible();
        }
    }

    private void PageNavigatorFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (session is not null)
            UpdatePageNavigatorItems();
    }

    private void UpdatePageNavigatorItems()
    {
        int filter = PageNavigatorFilter.SelectedIndex;
        PageNavigatorItem[] filtered = filter <= 0 ? navigatorPages :
            navigatorPages.Where(item => item.Matches(filter)).ToArray();
        if (!visibleNavigatorPages.SequenceEqual(filtered))
        {
            visibleNavigatorPages = filtered;
            updatingNavigatorSelection = true;
            PageNavigatorList.ItemsSource = filtered;
            updatingNavigatorSelection = false;
            UpdatePageNavigatorSelection(reveal: navigatorShown);
        }
        PageNavigatorEmpty.IsVisible = filtered.Length == 0;
    }

    private void UpdatePageNavigatorSelection(bool reveal)
    {
        PageNavigatorItem? current = visibleNavigatorPages.FirstOrDefault(item => item.Page == CurrentPage);
        updatingNavigatorSelection = true;
        PageNavigatorList.SelectedItem = current;
        updatingNavigatorSelection = false;
        if (current is not null && reveal && navigatorShown)
            PageNavigatorList.ScrollIntoView(current);
    }

    private async void NavigatorPageSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!updatingNavigatorSelection && !busyWithFile && !closing &&
            PageNavigatorList.SelectedItem is PageNavigatorItem item)
            await GoTo(item.Page);
    }

    private void ThumbnailLoaded(object? sender, RoutedEventArgs e) => QueueThumbnail((Image)sender!);

    private void RefreshPaperThumbnails()
    {
        pendingThumbnails.Clear();
        foreach (var image in PageNavigatorList.GetVisualDescendants().OfType<Image>())
        {
            ClearThumbnail(image);
            if (image.IsLoaded) QueueThumbnail(image);
        }
    }

    private void ThumbnailContextChanged(object? sender, EventArgs e)
    {
        var image = (Image)sender!;
        ClearThumbnail(image);
        if (image.IsLoaded)
            QueueThumbnail(image);
    }

    private void ThumbnailUnloaded(object? sender, RoutedEventArgs e) => ClearThumbnail((Image)sender!);

    private void ClearThumbnail(Image image)
    {
        pendingThumbnails.Remove(image);
        var bitmap = image.Source as WriteableBitmap;
        image.Source = null;
        bitmap?.Dispose();
        ToolTip.SetTip(image, null);
    }

    private void QueueThumbnail(Image image)
    {
        if (navigatorShown && image.Source is null && image.DataContext is PageNavigatorItem item)
        {
            pendingThumbnails[image] = item;
            LoadPageThumbnails();
        }
    }

    private async void LoadPageThumbnails()
    {
        if (loadingThumbnails)
            return;
        loadingThumbnails = true;
        try
        {
            while (pendingThumbnails.Count > 0 && session is { } owner && !closing)
            {
                var (image, item) = pendingThumbnails.First();
                pendingThumbnails.Remove(image);
                var options = settings;
                bool StillCurrent() => !owner.Lifetime.IsCancellationRequested && ReferenceEquals(session, owner) &&
                    navigatorShown && image.IsLoaded && ReferenceEquals(image.DataContext, item) && SamePdfPaper(options, settings);
                try
                {
                    var raster = await Task.Run(() => DisplayRaster(RenderPageThumbnail(owner.Document, item.Page),
                        options, owner.Document, item.Page, owner.Lifetime), owner.Lifetime);
                    if (StillCurrent())
                        image.Source ??= CreateBitmap(raster);
                }
                catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
                catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
                catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException)
                {
                    if (StillCurrent())
                        ToolTip.SetTip(image, Ui.Text("无法生成缩略图，仍可打开该页"));
                }
            }
        }
        finally
        {
            loadingThumbnails = false;
        }
    }

    private static PixelRaster RenderPageThumbnail(PdfDocument document, int page)
    {
        PageSize size = document.GetPageSize(page);
        double scale = Math.Min(120 / size.Width, 156 / size.Height);
        int width = Math.Clamp((int)Math.Round(size.Width * scale), 1, 120);
        int height = Math.Clamp((int)Math.Round(size.Height * scale), 1, 156);
        return document.Render(page, new RasterArea(width, height, 0, 0, width, height));
    }

    private sealed class PageNavigatorItem(int page) : INotifyPropertyChanged
    {
        private PageReviewSummary? summary;

        public int Page { get; } = page;
        public string Title => Ui.Format($"第 {Page + 1} 页");
        public string Correction => summary is { } value ? Ui.Format($"待修正 {value.NeedsCorrection}") : Ui.Text("正在统计…");
        public bool HasCorrections => summary?.NeedsCorrection > 0;
        public string Confirmation => summary is { } value ? Ui.Format($"待确认 {value.NeedsConfirmation}") : "";
        public string Translation => summary switch
        {
            { Recognized: true } value => Ui.Format($"未翻译 {value.Untranslated}"),
            { } => Ui.Text("未做 OCR"),
            _ => ""
        };
        public string Annotations => summary is { } value ? Ui.Format($"笔记 {value.Notes} · 批注 {value.InkAnnotations}") : "";

        public event PropertyChangedEventHandler? PropertyChanged;

        public void Update(PageReviewSummary value)
        {
            if (summary == value)
                return;
            summary = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        public bool Matches(int filter) => filter switch
        {
            1 => summary?.NeedsCorrection > 0,
            2 => summary?.NeedsConfirmation > 0,
            3 => summary?.Untranslated > 0,
            4 => summary?.Notes > 0,
            5 => summary?.InkAnnotations > 0,
            _ => true
        };
    }
}
