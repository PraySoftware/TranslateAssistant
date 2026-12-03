using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType ProjectFileType = new("TranslateAssistant 工程") { Patterns = ["*.taproj"] };
    private static readonly FilePickerFileType PdfFileType = new("PDF 文档") { Patterns = ["*.pdf"] };

    private readonly OcrWorker worker = new(Path.Combine(AppContext.BaseDirectory, "ocr", "worker.py"));
    private readonly OcrProcessor ocr;
    private DocumentSession? session;
    private CancellationTokenSource? rendering;
    private CancellationTokenSource? runningOcr;
    private SentenceMap? sentenceMap;
    private IReadOnlyList<PageQuad> highlight = [];
    private bool busyWithFile;
    private bool updatingControls;
    private bool closing;
    private bool canClose;
    private double displayedZoom = 1;

    public MainWindow() : this(null) { }

    public MainWindow(string? initialPath)
    {
        InitializeComponent();
        ocr = new OcrProcessor(worker);
        PageCanvas.PagePositionClicked += InspectPosition;
        PageCanvas.AreaSelected += RecognizeSelection;
        PageCanvas.TextPositionClicked += AddOrEditText;
        PageCanvas.InkCompleted += AddInk;
        Closing += WindowClosing;
        SetControls();
        RebuildOverlays();
        if (initialPath is not null)
            Opened += async (_, _) => await OpenDocument(() => OpenPath(initialPath));
    }

    private int CurrentPage => session?.State.CurrentPage ?? 0;

    private PageAnnotations CurrentAnnotations =>
        session?.State.Annotations.GetValueOrDefault(CurrentPage, PageAnnotations.Empty) ?? PageAnnotations.Empty;

    private async void OpenFileClicked(object? sender, RoutedEventArgs e) => await PickFile();
    private async void SaveClicked(object? sender, RoutedEventArgs e) => await SaveProject(saveAs: false);
    private async void SaveAsClicked(object? sender, RoutedEventArgs e) => await SaveProject(saveAs: true);

    private async Task PickFile()
    {
        if (busyWithFile || closing)
            return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开 PDF 或工程",
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("PDF 和工程") { Patterns = ["*.pdf", "*.taproj"] }, PdfFileType, ProjectFileType]
            });
            if (files.Count == 0)
                return;
            using IStorageFile file = files[0];
            await OpenDocument(async () =>
            {
                if (IsProject(file.Name))
                {
                    string path = file.TryGetLocalPath() ?? throw new IOException("请从本机磁盘打开工程文件。");
                    return await DocumentSession.OpenProjectAsync(path);
                }
                await using Stream input = await file.OpenReadAsync();
                return await DocumentSession.ImportAsync(input, file.Name);
            });
        }
        catch (Exception error)
        {
            StatusText.Text = $"打开失败。{error.Message}";
        }
    }

    private static bool IsProject(string path) => Path.GetExtension(path).Equals(ProjectArchive.Extension, StringComparison.OrdinalIgnoreCase);

    private static async Task<DocumentSession> OpenPath(string path)
    {
        if (IsProject(path))
            return await DocumentSession.OpenProjectAsync(path);
        await using Stream input = File.OpenRead(path);
        return await DocumentSession.ImportAsync(input, Path.GetFileName(path));
    }

    private async Task OpenDocument(Func<Task<DocumentSession>> load)
    {
        if (busyWithFile || !await ConfirmLeave())
            return;
        runningOcr?.Cancel();
        busyWithFile = true;
        StatusText.Text = "正在打开文件…";
        SetControls();
        try
        {
            DocumentSession next = await load();
            DocumentSession? previous = session;
            rendering?.Cancel();
            runningOcr?.Cancel();
            runningOcr = null;
            session = next;
            previous?.Dispose();
            PageCanvas.Tool = PageTool.Browse;
            StatusText.Text = next.ProjectPath is null ? "PDF 已打开" : "工程已打开";
            SetControls();
            await RenderPage(resetPage: true);
        }
        catch (Exception error)
        {
            StatusText.Text = $"打开失败。{error.Message}";
        }
        finally
        {
            busyWithFile = false;
            SetControls();
        }
    }

    private async Task<bool> SaveProject(bool saveAs)
    {
        if (session is not { } document || busyWithFile)
            return false;
        busyWithFile = true;
        SetControls();
        try
        {
            string? path = saveAs ? null : document.ProjectPath;
            if (path is null)
            {
                using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = "保存压缩工程",
                    SuggestedFileName = Path.GetFileNameWithoutExtension(document.State.OriginalName),
                    DefaultExtension = "taproj",
                    FileTypeChoices = [ProjectFileType],
                    ShowOverwritePrompt = true
                });
                if (file is null)
                    return false;
                path = file.TryGetLocalPath() ?? throw new IOException("请选择本机磁盘上的工程保存位置。");
            }
            StatusText.Text = "正在压缩并保存工程…";
            await document.SaveAsync(path);
            StatusText.Text = $"已保存 {Path.GetFileName(path)}";
            return true;
        }
        catch (Exception error)
        {
            StatusText.Text = $"保存失败。{error.Message}";
            return false;
        }
        finally
        {
            busyWithFile = false;
            SetControls();
        }
    }

    private async void PreviousClicked(object? sender, RoutedEventArgs e) => await GoTo(CurrentPage - 1);
    private async void NextClicked(object? sender, RoutedEventArgs e) => await GoTo(CurrentPage + 1);

    private async void PageNumberKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || session is null)
            return;
        e.Handled = true;
        if (int.TryParse(PageNumber.Text, out int number) && number > 0 && number <= session.Document.PageCount)
            await GoTo(number - 1);
        else
            PageNumber.Text = (CurrentPage + 1).ToString(CultureInfo.CurrentCulture);
    }

    private async Task GoTo(int index)
    {
        if (session is not { } owner || index < 0 || index >= owner.Document.PageCount || index == CurrentPage)
            return;
        owner.SetView(index, owner.State.Zoom, owner.State.FitToWindow, owner.State.Dpi);
        SetControls();
        await RenderPage(resetPage: true);
    }

    private async void ZoomInClicked(object? sender, RoutedEventArgs e) => await ZoomBy(1.25);
    private async void ZoomOutClicked(object? sender, RoutedEventArgs e) => await ZoomBy(.8);

    private async Task ZoomBy(double factor)
    {
        if (session is not { } owner)
            return;
        double zoom = Math.Clamp(displayedZoom * factor, ProjectState.MinZoom, ProjectState.MaxZoom);
        owner.SetView(CurrentPage, zoom, false, owner.State.Dpi);
        await RenderPage();
        SetControls();
    }

    private async void FitClicked(object? sender, RoutedEventArgs e)
    {
        if (session is not { } owner)
            return;
        owner.SetView(CurrentPage, owner.State.Zoom, true, owner.State.Dpi);
        PageScroll.Offset = default;
        await RenderPage();
        SetControls();
    }

    private async void PageScrollResized(object? sender, SizeChangedEventArgs e)
    {
        if (session?.State.FitToWindow == true)
            await RenderPage();
    }

    private void DpiChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!updatingControls && session is { } owner)
        {
            owner.SetView(CurrentPage, owner.State.Zoom, owner.State.FitToWindow, DpiChoice.SelectedIndex == 1 ? 600 : 300);
            SetControls();
        }
    }

    private async Task RenderPage(bool resetPage = false)
    {
        if (session is not { } owner)
            return;
        rendering?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        rendering = request;
        int page = CurrentPage;
        if (resetPage)
        {
            PageCanvas.ShowImage(null);
            PageScroll.Offset = default;
            ClearSelection();
            RebuildOverlays();
        }

        try
        {
            PageSize size = await Task.Run(() => owner.Document.GetPageSize(page), request.Token);
            request.Token.ThrowIfCancellationRequested();
            double width = size.Width * 96 / 72;
            double height = size.Height * 96 / 72;
            double fit = Math.Min(Math.Max(1, PageScroll.Bounds.Width - 48) / width,
                Math.Max(1, PageScroll.Bounds.Height - 48) / height);
            displayedZoom = owner.State.FitToWindow ? fit : owner.State.Zoom;
            PageCanvas.Width = width * displayedZoom;
            PageCanvas.Height = height * displayedZoom;
            ZoomValue.Text = displayedZoom.ToString("P0", CultureInfo.CurrentCulture);
            double bitmapScale = Math.Min(RenderScaling, 3600 / Math.Max(PageCanvas.Width, PageCanvas.Height));
            int pixelWidth = Math.Max(1, (int)Math.Ceiling(PageCanvas.Width * bitmapScale));
            int pixelHeight = Math.Max(1, (int)Math.Ceiling(PageCanvas.Height * bitmapScale));
            await Task.Delay(30, request.Token);
            var area = new RasterArea(pixelWidth, pixelHeight, 0, 0, pixelWidth, pixelHeight);
            PixelRaster raster = await Task.Run(() => owner.Document.Render(page, area), request.Token);
            request.Token.ThrowIfCancellationRequested();
            PageCanvas.ShowImage(CreateBitmap(raster));
        }
        catch (Exception error) when (request.IsCancellationRequested || error is OperationCanceledException) { }
        catch (Exception error)
        {
            StatusText.Text = $"页面渲染失败。{error.Message}";
        }
        finally
        {
            if (ReferenceEquals(rendering, request))
                rendering = null;
        }
    }

    private static WriteableBitmap CreateBitmap(PixelRaster raster)
    {
        var bitmap = new WriteableBitmap(new PixelSize(raster.Width, raster.Height), new Vector(96, 96),
            PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer buffer = bitmap.Lock();
        for (int row = 0; row < raster.Height; row++)
            Marshal.Copy(raster.Pixels, row * raster.Stride, IntPtr.Add(buffer.Address, row * buffer.RowBytes), raster.Width * 4);
        return bitmap;
    }

    private void ModeClicked(object? sender, RoutedEventArgs e)
    {
        PageCanvas.Tool = ReferenceEquals(sender, SelectMode) ? PageTool.Select :
            ReferenceEquals(sender, TextMode) ? PageTool.Text : ReferenceEquals(sender, InkMode) ? PageTool.Ink : PageTool.Browse;
        StatusText.Text = PageCanvas.Tool switch
        {
            PageTool.Select => "拖动框选要识别的区域（600 DPI）",
            PageTool.Text => "点击页面以添加或编辑文本批注",
            PageTool.Ink => "在页面上拖动以绘制笔迹",
            _ => "点击已识别的文字以查看对应句子"
        };
        SetControls();
    }

    private async void RecognizeClicked(object? sender, RoutedEventArgs e) => await Recognize(null);
    private async void RecognizeSelection(PageRect area) => await Recognize(area);
    private void CancelOcrClicked(object? sender, RoutedEventArgs e) => runningOcr?.Cancel();

    private async Task Recognize(PageRect? selection)
    {
        if (session is not { } owner || runningOcr is not null)
            return;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        runningOcr = job;
        if (selection is null && PageCanvas.Tool == PageTool.Select)
            PageCanvas.Tool = PageTool.Browse;
        SetControls();
        int first = CurrentPage;
        int[] pages = selection.HasValue ? [first] :
            [first, .. Enumerable.Range(0, owner.Document.PageCount).Where(page => page != first)];
        int dpi = selection.HasValue ? 600 : owner.State.Dpi;
        try
        {
            for (int index = 0; index < pages.Length; index++)
            {
                int page = pages[index];
                StatusText.Text = $"正在识别第 {page + 1} 页（{index + 1}/{pages.Length}，{dpi} DPI）…";
                OcrLine[] lines = await ocr.RecognizeAsync(owner.Document, page, selection ?? PageRect.FullPage, dpi, job.Token);
                if (!ReferenceEquals(session, owner) || !owner.TryApplyOcr(page, lines, selection.HasValue, job.Token))
                    break;
                if (page != CurrentPage)
                    continue;
                if (selection is not null)
                {
                    highlight = lines.Select(line => line.Region).ToArray();
                    OcrResultText.Text = lines.Length == 0 ? "选区内未识别到文字。" :
                        string.Join(Environment.NewLine, lines.OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X).Select(line => line.Text));
                }
                else
                    ClearSelection();
                RebuildOverlays();
                SetControls();
            }
            if (ReferenceEquals(session, owner))
                StatusText.Text = job.IsCancellationRequested ? "识别已停止，已完成的结果已保留" :
                    selection.HasValue ? "框选识别完成" : $"整份识别完成，共 {pages.Length} 页";
        }
        catch (Exception error) when (job.IsCancellationRequested || error is OperationCanceledException)
        {
            if (ReferenceEquals(session, owner))
                StatusText.Text = "识别已停止，已完成的结果已保留";
        }
        catch (Exception error)
        {
            if (ReferenceEquals(session, owner))
                StatusText.Text = $"识别失败。{error.Message}";
        }
        finally
        {
            if (ReferenceEquals(runningOcr, job))
                runningOcr = null;
            SetControls();
        }
    }

    private void InspectPosition(PagePoint position)
    {
        OcrSentence? sentence = sentenceMap?.Find(position);
        highlight = sentence?.Regions ?? [];
        OcrResultText.Text = sentence?.Text;
        PageCanvas.ShowOverlays(CurrentAnnotations, highlight);
    }

    private void ClearSelection()
    {
        highlight = [];
        OcrResultText.Text = null;
    }

    private void RebuildOverlays()
    {
        var annotations = CurrentAnnotations;
        sentenceMap = session?.State.Ocr.TryGetValue(CurrentPage, out PageOcr? page) == true
            ? SentenceMap.Create(page.VisibleLines()) : null;
        PageCanvas.ShowOverlays(annotations, highlight);
        ListAnnotations(annotations);
    }

    private void SetControls()
    {
        updatingControls = true;
        try
        {
            bool hasDocument = session is not null;
            bool hasJob = runningOcr is not null;
            bool editable = hasDocument && !busyWithFile && !closing;
            int page = CurrentPage;
            int pages = session?.Document.PageCount ?? 0;
            PageScroll.IsVisible = hasDocument;
            PageCanvas.IsEnabled = editable;
            EmptyState.IsVisible = !hasDocument;
            OpenFileButton.IsEnabled = !busyWithFile && !closing;
            SaveButton.IsEnabled = SaveAsButton.IsEnabled = editable;
            PreviousButton.IsEnabled = hasDocument && page > 0;
            NextButton.IsEnabled = hasDocument && page + 1 < pages;
            PageNumber.IsEnabled = ZoomInButton.IsEnabled = ZoomOutButton.IsEnabled = FitButton.IsEnabled = hasDocument;
            OcrButton.IsEnabled = SelectMode.IsEnabled = DpiChoice.IsEnabled = editable && !hasJob;
            CancelOcrButton.IsVisible = hasJob;
            BrowseMode.IsEnabled = TextMode.IsEnabled = InkMode.IsEnabled = editable;
            BrowseMode.IsChecked = PageCanvas.Tool == PageTool.Browse;
            SelectMode.IsChecked = PageCanvas.Tool == PageTool.Select;
            TextMode.IsChecked = PageCanvas.Tool == PageTool.Text;
            InkMode.IsChecked = PageCanvas.Tool == PageTool.Ink;
            DpiChoice.SelectedIndex = session?.State.Dpi == 600 ? 1 : 0;
            PageNumber.Text = hasDocument ? (page + 1).ToString(CultureInfo.CurrentCulture) : "—";
            PageCount.Text = $"/ {pages}";
            DocumentName.Text = (session?.State.OriginalName ?? "TranslateAssistant") + (session?.IsDirty == true ? " •" : "");
        }
        finally
        {
            updatingControls = false;
        }
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
            return;
        if (e.Key == Key.O)
        {
            e.Handled = true;
            await PickFile();
        }
        else if (e.Key == Key.S)
        {
            e.Handled = true;
            await SaveProject((e.KeyModifiers & KeyModifiers.Shift) != 0);
        }
    }

    private async void WindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (canClose)
            return;
        e.Cancel = true;
        if (busyWithFile || closing)
            return;
        closing = true;
        if (!await ConfirmLeave())
        {
            closing = false;
            SetControls();
            return;
        }
        runningOcr?.Cancel();
        rendering?.Cancel();
        session?.Dispose();
        session = null;
        PageCanvas.ShowImage(null);
        await worker.DisposeAsync();
        canClose = true;
        Close();
    }
}
