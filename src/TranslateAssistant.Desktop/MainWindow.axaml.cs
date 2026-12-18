using Avalonia.Input.Platform;
using TranslateAssistant.Core.Diagnostics;
using System.Diagnostics;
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
using Avalonia.Threading;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Platform;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow : Window
{
    private static readonly FilePickerFileType ProjectFileType = new(Ui.Text("TranslateAssistant 工程")) { Patterns = ["*.taproj"] };
    private static readonly FilePickerFileType PdfFileType = new(Ui.Text("PDF 文档")) { Patterns = ["*.pdf"] };

    private readonly OcrWorker worker = new(Path.Combine(InstalledFiles.ResourceDirectory("ocr"), "worker.py"));
    private readonly OcrWorker suryaWorker = new(Path.Combine(InstalledFiles.ResourceDirectory("ocr"), "surya_worker.py"),
        engineName: "Surya OCR", pythonVariable: "TRANSLATE_ASSISTANT_SURYA_PYTHON", environmentDirectory: ".surya-venv");
    private readonly OcrProcessor ocr;
    private readonly OcrProcessor surya;
    private DocumentSession? session;
    private readonly WheelPageTurnGate readerWheelGate = new();
    private readonly WheelPageTurnGate sourceWheelGate = new();
    private CancellationTokenSource? rendering;
    private CancellationTokenSource? runningOcr;
    private IReadOnlyList<PageQuad> highlight = [];
    private bool busyWithFile;
    private Task<bool>? saveTask;
    private long saveGeneration;
    private bool inspectorShown = true;
    private bool closing;
    private bool canClose;
    private double displayedZoom = 1;
    private DocumentSession? renderedPageSession;
    private int renderedPageIndex = -1;
    private PageSize? renderedPageSize;
    private int renderedPixelWidth;
    private int renderedPixelHeight;

    public MainWindow() : this(null) { }

    public MainWindow(string? initialPath) : this(initialPath, new AppSettingsStore()) => useCredentialStore = true;

    internal MainWindow(string? initialPath, AppSettingsStore settingsStore)
    {
        this.settingsStore = settingsStore;
        InitializeComponent();
        WorkspaceShell.AddHandler(DragDrop.DragEnterEvent, WorkspaceFileDrag, handledEventsToo: true);
        WorkspaceShell.AddHandler(DragDrop.DragOverEvent, WorkspaceFileDrag, handledEventsToo: true);
        WorkspaceShell.AddHandler(DragDrop.DropEvent, WorkspaceFileDrag, handledEventsToo: true);
        AddHandler(KeyDownEvent, FindReplaceShortcut, RoutingStrategies.Tunnel);
        settings = settingsStore.Load();
        WorkspaceShell.SizeChanged += (_, e) => UpdateBadgeButton.Classes.Set("compact", e.NewSize.Width < 1000);
        ReaderHeading.SizeChanged += (_, e) => ReaderIcon.IsVisible = e.NewSize.Width >= 240;
        ReaderLayout.SizeChanged += (_, _) => UpdateInspectorLimit();
        ReaderBar.SizeChanged += (_, e) =>
        {
            // 右侧至少留出紧凑 OCR 操作按钮的位置。
            ReaderNavigation.MaxWidth = Math.Max(0, e.NewSize.Width - ReaderBar.Padding.Left - ReaderBar.Padding.Right - 28);
        };
        ApplyAppearance();
        ApplyPaperAppearance();
        WatchPdfAccent();
        ActualThemeVariantChanged += (_, _) =>
        {
            InvalidatePdfOverlays();
            RefreshSentenceOutline();
            ListAnnotations(CurrentAnnotations);
            visibleShortcutMode = "";
            QueueShortcutHints();
        };
        ConnectSource();
        BindReaderContextMenu();
        ConfigureNativeReaderMenu();
        LoadLayerDefaults();
        ocrDiagnostics = OpenOcrDiagnostics(settings);
        initialProjectPath = initialPath;
        ocr = new OcrProcessor(worker);
        surya = new OcrProcessor(suryaWorker);
        PageCanvas.PagePositionClicked += InspectPosition;
        PageCanvas.BrowseAreaSelected += SelectSentencesInArea;
        PageCanvas.AreaSelected += RegionSelected;
        PageCanvas.TextPositionClicked += AddOrEditText;
        PageCanvas.InkCompleted += AddInk;
        PageCanvas.PointerMoved += TrackHoverTranslation;
        PageCanvas.PointerExited += (_, _) => HideHoverTranslation();
        PageScroll.ScrollChanged += (_, _) => { PositionDictionaryPanel(); HideHoverTranslation(); };
        PageScroll.AddHandler(PointerWheelChangedEvent, ZoomWithWheel, RoutingStrategies.Tunnel);
        AddHandler(GotFocusEvent, (_, _) => QueueShortcutHints(), handledEventsToo: true);
        AddHandler(LostFocusEvent, (_, _) => QueueShortcutHints(), handledEventsToo: true);
        AddHandler(KeyDownEvent, TrackLiveModifierDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyUpEvent, TrackLiveModifierUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => ClearLiveModifiers();
        Activated += (_, _) => RestoreBackgroundBoxedOutline();
        AddHandler(KeyDownEvent, ConfirmSentenceShortcut, RoutingStrategies.Tunnel);
        ConnectProjectUndo(this);
        UpdateShortcutToolTips();
        Closing += WindowClosing;
        SetControls();
        RebuildOverlays();
        Opened += StartOcrSetup;
        Opened += (_, _) => StartBackgroundUpdateCheck();
        Opened += (_, _) => _ = PlayLaunchSplashAsync();
    }

    private CancellationTokenSource? launchSplashCts;
    private bool launchSplashShown;

    private async Task PlayLaunchSplashAsync()
    {
        if (launchSplashShown || MaterialMotion.Reduced || StartupPanel.IsVisible || session is not null || busyWithFile || closing ||
            Application.Current?.ApplicationLifetime is not Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)
            return;
        launchSplashShown = true;
        var okBrush = SolidColorBrush.Parse("#2E7D32");
        var pendingBrush = SolidColorBrush.Parse("#B06000");
        var mutedBrush = SolidColorBrush.Parse("#9AA892");

        LaunchSplashVersion.Text = $"v{TranslateAssistant.Core.Updates.AppUpdateService.GetCurrentVersion().ToString(3)}";
        CheckDotCore.Background = CheckDotOcr.Background = CheckDotAgent.Background = CheckDotUpdate.Background = mutedBrush;
        CheckTextCore.Text = CheckTextOcr.Text = CheckTextAgent.Text = Ui.Text("检测中…");
        CheckTextUpdate.Text = settings.CheckUpdatesOnStartup ? Ui.Text("检查中…") : Ui.Text("已关闭");
        LaunchSplashProgress.Value = 15;
        LaunchSplashPercent.Text = "15%";
        LaunchSplashOverlay.Opacity = 1;
        LaunchSplashOverlay.IsVisible = true;
        MaterialMotion.PopIn(LaunchSplashCard, startScale: 0.95, dy: 14, durationMs: 240);

        launchSplashCts?.Cancel();
        launchSplashCts = new CancellationTokenSource();
        var token = launchSplashCts.Token;

        try
        {
            // 1. Core & PDFium native library check (fast, local, zero Keychain access)
            bool pdfReady = await Task.Run(() =>
            {
                string libName = OperatingSystem.IsWindows() ? "pdfium.dll"
                    : OperatingSystem.IsMacOS() ? "libpdfium.dylib" : "libpdfium.so";
                return File.Exists(Path.Combine(AppContext.BaseDirectory, libName)) ||
                       Directory.EnumerateFiles(AppContext.BaseDirectory, libName, SearchOption.AllDirectories).Any();
            }, token);
            if (token.IsCancellationRequested) return;
            CheckDotCore.Background = pdfReady ? okBrush : pendingBrush;
            CheckTextCore.Text = pdfReady ? Ui.Text("就绪") : Ui.Text("开发运行时");
            LaunchSplashProgress.Value = 45;
            LaunchSplashPercent.Text = "45%";

            // 2. Local OCR cache check (non-blocking, never downloads on startup)
            var (hasPaddle, hasSurya) = await Task.Run(() =>
            {
                string root = string.IsNullOrWhiteSpace(settings.OcrDataDirectory)
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TranslateAssistant")
                    : new OcrStorage(settings.OcrDataDirectory).Root;
                bool paddle = Directory.Exists(Path.Combine(root, "ocr-venv")) || Directory.Exists(Path.Combine(root, "models"))
                    || Directory.Exists(Path.Combine(root, "paddle"));
                bool surya = Directory.Exists(Path.Combine(root, "surya-venv")) || Directory.Exists(Path.Combine(root, "surya-models"))
                    || Directory.Exists(Path.Combine(root, "surya"));
                return (paddle, surya);
            }, token);
            if (token.IsCancellationRequested) return;
            CheckDotOcr.Background = hasPaddle || hasSurya ? okBrush : pendingBrush;
            CheckTextOcr.Text = hasPaddle && hasSurya ? Ui.Text("双引擎已缓存")
                : hasPaddle || hasSurya ? Ui.Text("单引擎已缓存") : Ui.Text("按需准备");
            LaunchSplashProgress.Value = 70;
            LaunchSplashPercent.Text = "70%";

            // 3. Pi Agent runtime check
            bool agentReady = await Task.Run(() =>
                Directory.Exists(Path.Combine(AppContext.BaseDirectory, "agent")) ||
                File.Exists(Path.Combine(AppContext.BaseDirectory, "agent", "package.json")), token);
            if (token.IsCancellationRequested) return;
            CheckDotAgent.Background = agentReady ? okBrush : pendingBrush;
            CheckTextAgent.Text = agentReady ? Ui.Text("已就绪") : Ui.Text("按需加载");
            LaunchSplashProgress.Value = 88;
            LaunchSplashPercent.Text = "88%";

            // 4. Non-blocking update status peek (capped at 750ms so slow network never delays launch)
            if (settings.CheckUpdatesOnStartup)
            {
                try
                {
                    using var updateTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    updateTimeout.CancelAfter(750);
                    var info = await updateService.CheckForUpdateAsync(token: updateTimeout.Token);
                    if (!token.IsCancellationRequested)
                    {
                        CheckDotUpdate.Background = info.IsUpdateAvailable ? pendingBrush : okBrush;
                        CheckTextUpdate.Text = info.IsUpdateAvailable
                            ? Ui.Format($"发现 {info.TagName}")
                            : Ui.Text("已是最新");
                    }
                }
                catch
                {
                    if (!token.IsCancellationRequested)
                    {
                        CheckDotUpdate.Background = mutedBrush;
                        CheckTextUpdate.Text = Ui.Text("后台继续");
                    }
                }
            }

            if (token.IsCancellationRequested) return;
            LaunchSplashProgress.Value = 100;
            LaunchSplashPercent.Text = "100%";
            await Task.Delay(520, token);
        }
        catch (OperationCanceledException) { }
        await MaterialMotion.FadeOutAndHideAsync(LaunchSplashOverlay, 240, CancellationToken.None);
    }

    private void CancelLaunchSplash()
    {
        launchSplashCts?.Cancel();
        LaunchSplashOverlay.IsVisible = false;
    }

    private void SkipLaunchSplash(object? sender, PointerPressedEventArgs e) => CancelLaunchSplash();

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
                Title = Ui.Text("打开 PDF 或工程"),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Ui.Text("PDF 和工程")) { Patterns = ["*.pdf", "*.taproj"] }, PdfFileType, ProjectFileType]
            });
            if (files.Count == 0)
                return;
            using IStorageFile file = files[0];
            await OpenDocument(async () =>
            {
                if (IsProject(file.Name))
                {
                    string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请从本机磁盘打开工程文件。"));
                    return await DocumentSession.OpenProjectAsync(path);
                }
                await using Stream input = await file.OpenReadAsync();
                return await DocumentSession.ImportAsync(input, file.Name);
            });
        }
        catch (Exception error)
        {
            App.Log.Write("工程", "选择文件", "失败", level: LogLevel.Error, error: error);
            StatusText.Text = Ui.Format($"打开失败。{error.Message}");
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

    internal async Task OpenDocument(Func<Task<DocumentSession>> load)
    {
        if (busyWithFile)
            return;
        if (saveTask is { } pending)
            await pending;
        if (wordCommandRunning || !await StageEmbedded() || !await ConfirmLeave())
            return;
        using var trace = App.Log.Begin("工程", "打开文件");
        DismissDictionary();
        CancelLaunchSplash();
        runningOcr?.Cancel();
        busyWithFile = true;
        StatusText.Text = Ui.Text("正在打开文件…");
        SetControls();
        try
        {
            DocumentSession next = await load();
            DocumentSession? previous = session;
            CloseAssistantWindows();
            rendering?.Cancel();
            runningOcr?.Cancel();
            runningOcr = null;
            sentenceDrafts.Clear();
            assistantContextIds.Clear();
            selectingAssistantContext = false;
            ResetMergeSelection();
            if (next.ProjectPath is null)
                next.SetView(0, 1, settings.FitPageOnOpen, settings.PageOcrDpi);
            if (word?.Embedded != null) word.Replace(null, null);
            session = next;
            ResetWheelGates();
            TranslationProgressBar.IsVisible = TranslationProgressText.IsVisible = false;
            ResetPageNavigator(next);
            outlineFilter = PageOutlineFilter;
            inspectorShown = settings.ShowInspectorOnOpen;
            outlineDirty = true;
            backgroundBoxedOutline = null;
            InspectorTabs.SelectedIndex = 0;
            previous?.Dispose();
            PageCanvas.Tool = PageTool.Browse;
            StatusText.Text = next.ProjectPath is null ? Ui.Text("PDF 已打开") : Ui.Text("工程已打开");
            SetControls();
            await RenderPage(resetPage: true);
            trace.Complete($"工程 {next.DiagnosticId} · {(next.ProjectPath is null ? "PDF" : "TAPROJ")} · {next.Document.PageCount} 页");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            StatusText.Text = Ui.Format($"打开失败。{error.Message}");
        }
        finally
        {
            busyWithFile = false;
            SetControls();
        }
    }

    private bool IsSaving => saveTask is not null;

    private async Task<bool> SaveProject(bool saveAs, Window? pickerOwner = null)
    {
        if (session is not { } document || busyWithFile || IsSaving)
        {
            if (IsSaving)
                StatusText.Text = Ui.Text("正在保存工程，请稍候…");
            return false;
        }

        // Saving runs on the thread pool and leaves the reader interactive. Keep one save at a
        // time; the window's close and open paths wait for it, then check for newer changes.
        Task<bool> work = SaveProjectAsync(document, saveAs, pickerOwner?.StorageProvider ?? StorageProvider);
        saveTask = work;
        SetControls();
        try
        {
            return await work;
        }
        finally
        {
            saveTask = null;
            SetControls();
        }
    }

    private async Task<bool> SaveProjectAsync(DocumentSession document, bool saveAs, IStorageProvider storageProvider)
    {
        using var trace = App.Log.Begin("工程", saveAs ? "另存工程" : "保存工程", $"工程 {document.DiagnosticId}");
        try
        {
            string? path = saveAs ? null : document.ProjectPath;
            if (path is null)
            {
                using IStorageFile? file = await storageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = Ui.Text("保存压缩工程"),
                    SuggestedFileName = Path.GetFileNameWithoutExtension(document.State.OriginalName),
                    DefaultExtension = "taproj",
                    FileTypeChoices = [ProjectFileType],
                    ShowOverwritePrompt = true
                });
                if (file is null)
                    return false;
                path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的工程保存位置。"));
            }
            long generation = ++saveGeneration;
            var progress = new Progress<double>(fraction =>
            {
                if (saveGeneration == generation && IsSaving)
                    StatusText.Text = Ui.Format($"正在保存工程… {Math.Min(fraction, .99):P0}");
            });
            StatusText.Text = Ui.Text("正在保存工程…");
            if (settings.Word.Backup && document.State.Documents?.Count > 0)
                await Task.Run(() => Typesetting.WordFiles.Backup(path, true));
            await document.SaveAsync(path, progress: progress);
            trace.Complete($"{document.Document.PageCount} 页 · 仍有更改 {document.IsDirty}");
            if (!ReferenceEquals(session, document))
                return true;
            StatusText.Text = Ui.Format($"已保存 {Path.GetFileName(path)}");
            if (sentenceDrafts.Count > 0)
                StatusText.Text += Ui.Text("。还有原文或译文待确认。");
            return true;
        }
        catch (OperationCanceledException)
        {
            // The document was closed or replaced while the archive was being written.
            return false;
        }
        catch (Exception error)
        {
            trace.Fail(error);
            if (ReferenceEquals(session, document))
                StatusText.Text = Ui.Format($"保存失败。{error.Message}");
            return false;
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
        {
            PageNumber.Text = (CurrentPage + 1).ToString(CultureInfo.CurrentCulture);
            ResetTextUndo(PageNumber);
        }
    }

    private async Task GoTo(int index)
    {
        if (session is not { } owner || index < 0 || index >= owner.Document.PageCount || index == CurrentPage)
            return;
        int direction = Math.Sign(index - CurrentPage);
        owner.SetView(index, owner.State.Zoom, owner.State.FitToWindow, owner.State.Dpi);
        SetControls();
        UpdatePageNavigatorSelection(reveal: true);
        await RenderPage(resetPage: true, pageDirection: direction);
    }

    private async void ZoomInClicked(object? sender, RoutedEventArgs e) => await ZoomBy(1.25);
    private async void ZoomOutClicked(object? sender, RoutedEventArgs e) => await ZoomBy(.8);

    internal static double WheelZoomFactor(double deltaY)
    {
        if (double.IsNaN(deltaY) || double.IsInfinity(deltaY) || deltaY == 0)
            return 1;
        double clamped = Math.Clamp(deltaY, -3, 3);
        return Math.Pow(1.12, clamped);
    }

    internal static bool ShouldSkipRerender(int currentWidth, int currentHeight, int targetWidth, int targetHeight) =>
        currentWidth > 0 && currentHeight > 0 &&
        currentWidth >= targetWidth * 0.92 && currentWidth <= targetWidth * 1.45 &&
        currentHeight >= targetHeight * 0.92 && currentHeight <= targetHeight * 1.45;

    private async void ZoomWithWheel(object? sender, PointerWheelEventArgs e)
    {
        if (session is null || e.Delta.Y == 0)
            return;
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0)
        {
            await TurnPageWithWheel(PageScroll, readerWheelGate, e);
            return;
        }
        e.Handled = true;
        await ZoomBy(WheelZoomFactor(e.Delta.Y), e.GetPosition(PageScroll), fromWheel: true);
    }

    private void ResetWheelGates()
    {
        readerWheelGate.Reset();
        sourceWheelGate.Reset();
    }

    private async Task TurnPageWithWheel(ScrollViewer scroll, WheelPageTurnGate gate, PointerWheelEventArgs e)
    {
        if (session is not { } owner || busyWithFile || closing)
            return;
        int step = gate.Evaluate(e.Delta.Y, scroll.Offset.Y, scroll.ScrollBarMaximum.Y,
            Environment.TickCount64, settings.WheelPageTurn);
        int page = CurrentPage + step;
        if (step == 0 || page < 0 || page >= owner.Document.PageCount)
            return;

        e.Handled = true;
        await GoTo(page);
        if (session != owner || CurrentPage != page || !scroll.IsEffectivelyVisible)
            return;
        // 两个视图在切页时都回到页首。向前翻时需等新页面完成布局才能得到页底。
        if (step < 0)
        {
            scroll.UpdateLayout();
            scroll.Offset = scroll.Offset.WithY(scroll.ScrollBarMaximum.Y);
        }
    }

    private async Task ZoomBy(double factor, Point? position = null, bool fromWheel = false)
    {
        if (session is not { } owner)
            return;
        int page = CurrentPage;
        double initialZoom = owner.State.FitToWindow ? displayedZoom : owner.State.Zoom;
        double zoom = Math.Clamp(initialZoom * factor, ProjectState.MinZoom, ProjectState.MaxZoom);
        if (Math.Abs(zoom - initialZoom) < 1e-6)
            return;

        Point focus = position ?? new Point(PageScroll.Viewport.Width / 2, PageScroll.Viewport.Height / 2);
        Point? onPage = PageScroll.TranslatePoint(focus, PageCanvas);
        PagePoint? anchor = onPage is { } local && PageCanvas.Bounds.Width > 0 && PageCanvas.Bounds.Height > 0 &&
            new Rect(PageCanvas.Bounds.Size).Contains(local)
            ? new PageViewport(new PageRect(0, 0, PageCanvas.Bounds.Width, PageCanvas.Bounds.Height))
                .ToPage(new PagePoint(local.X, local.Y)) : null;

        bool wasFit = owner.State.FitToWindow;
        owner.SetView(page, zoom, false, owner.State.Dpi);

        if (ReferenceEquals(renderedPageSession, owner) && renderedPageIndex == page && renderedPageSize is { } cachedSize)
        {
            // Synchronous GPU-scaled resize + cursor anchor in the same frame; crisp PDFium raster runs on settle.
            ApplyPageLayout(cachedSize, zoom, fitToWindow: false);
            PageScroll.UpdateLayout();
            AnchorScrollToPoint(anchor, focus);
            if (wasFit)
                FitButton.Classes.Set("active", false);
            await RenderPage(debounceMs: fromWheel ? 140 : 30);
            return;
        }

        await RenderPage(debounceMs: fromWheel ? 140 : 30);
        if (ReferenceEquals(owner, session) && CurrentPage == page && owner.State.Zoom == zoom)
        {
            PageScroll.UpdateLayout();
            AnchorScrollToPoint(anchor, focus);
        }
        SetControls();
    }

    private void AnchorScrollToPoint(PagePoint? anchor, Point focus)
    {
        if (anchor is not { } point || PageCanvas.Bounds.Width <= 0 || PageCanvas.Bounds.Height <= 0)
            return;
        Point? moved = PageCanvas.TranslatePoint(new Point(point.X * PageCanvas.Bounds.Width,
            point.Y * PageCanvas.Bounds.Height), PageScroll);
        if (moved is { } newPosition)
            PageScroll.Offset += newPosition - focus;
    }

    private (int PixelWidth, int PixelHeight) ApplyPageLayout(PageSize size, double zoom, bool fitToWindow)
    {
        double width = size.Width * 96 / 72;
        double height = size.Height * 96 / 72;
        double fit = Math.Min(Math.Max(1, PageScroll.Bounds.Width - 48) / width,
            Math.Max(1, PageScroll.Bounds.Height - 48) / height);
        displayedZoom = fitToWindow ? fit : zoom;
        PageCanvas.Width = width * displayedZoom;
        PageCanvas.Height = height * displayedZoom;
        ZoomValue.Text = displayedZoom.ToString("P0", CultureInfo.CurrentCulture);
        double bitmapScale = Math.Min(RenderScaling, 3600 / Math.Max(PageCanvas.Width, PageCanvas.Height));
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(PageCanvas.Width * bitmapScale));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(PageCanvas.Height * bitmapScale));
        return (pixelWidth, pixelHeight);
    }

    private void ResetRenderedPageCache()
    {
        renderedPageSession = null;
        renderedPageIndex = -1;
        renderedPageSize = null;
        renderedPixelWidth = 0;
        renderedPixelHeight = 0;
    }

    private async void FitClicked(object? sender, RoutedEventArgs e) => await FitPage();

    private async Task FitPage()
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
        if (ReaderWorkspace.IsVisible && session?.State.FitToWindow == true)
            await RenderPage();
    }

    private async Task RenderPage(bool resetPage = false, bool refreshPaper = false, int pageDirection = 0, int debounceMs = 30)
    {
        if (session is not { } owner)
            return;
        var cached = refreshPaper && (rendering is null || WordWorkspace.IsVisible) ? PageCanvas.RawRaster : null;
        rendering?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        rendering = request;
        int page = CurrentPage;
        if (resetPage)
        {
            ResetRenderedPageCache();
            DismissDictionary();
            PageCanvas.ShowImage(null);
            PageScroll.Offset = default;
            ClearSelection();
            RebuildOverlays();
        }

        try
        {
            var options = settings;
            if (cached != null)
            {
                var tinted = await Task.Run(() => DisplayRaster(cached, options, owner.Document, page, request.Token),
                    request.Token);
                request.Token.ThrowIfCancellationRequested();
                PageCanvas.ShowImage(CreateBitmap(tinted), cached);
                return;
            }
            if (WordWorkspace.IsVisible)
            {
                await RenderSource();
                return;
            }
            PageSize size;
            if (ReferenceEquals(renderedPageSession, owner) && renderedPageIndex == page && renderedPageSize is { } cachedSize)
            {
                size = cachedSize;
            }
            else
            {
                size = await Task.Run(() => owner.Document.GetPageSize(page), request.Token);
                request.Token.ThrowIfCancellationRequested();
                renderedPageSession = owner;
                renderedPageIndex = page;
                renderedPageSize = size;
            }
            (int pixelWidth, int pixelHeight) = ApplyPageLayout(size, owner.State.Zoom, owner.State.FitToWindow);
            if (!resetPage && !refreshPaper && PageCanvas.RawRaster is not null &&
                ShouldSkipRerender(renderedPixelWidth, renderedPixelHeight, pixelWidth, pixelHeight))
                return;
            if (debounceMs > 0)
                await Task.Delay(debounceMs, request.Token);
            var area = new RasterArea(pixelWidth, pixelHeight, 0, 0, pixelWidth, pixelHeight);
            var (raster, display) = await Task.Run(() =>
            {
                var raw = owner.Document.Render(page, area);
                return (raw, DisplayRaster(raw, options, owner.Document, page, request.Token));
            }, request.Token);
            request.Token.ThrowIfCancellationRequested();
            renderedPixelWidth = pixelWidth;
            renderedPixelHeight = pixelHeight;
            PageCanvas.ShowImage(CreateBitmap(display), raster);
            if (pageDirection != 0)
                MaterialMotion.PageTurn(PageCanvas, pageDirection);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            App.Log.Write("阅读", "渲染页面", "失败", $"工程 {owner.DiagnosticId} · 第 {page + 1} 页",
                LogLevel.Error, error);
            if (!request.IsCancellationRequested)
                StatusText.Text = Ui.Format($"页面渲染失败。{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(rendering, request))
                rendering = null;
        }
    }

    private static PixelRaster DisplayRaster(PixelRaster raw, AppSettings options, PdfDocument pdf, int page,
        CancellationToken cancellationToken, IReadOnlyList<PdfImageRegion>? images = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PageRect[]? priorPhotoRegions = null;
        if (options.PaperAppearance == PaperAppearance.Night && options.PreservePdfImagesInNightPaper)
        {
            priorPhotoRegions = (images ?? pdf.GetImages(page)).Select(image => image.Bounds).ToArray();
            cancellationToken.ThrowIfCancellationRequested();
        }
        return PaperToneFilter.Apply(raw, options.PaperAppearance, priorPhotoRegions,
            protectPhotos: options.PreservePdfImagesInNightPaper);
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
        SetTool(ReferenceEquals(sender, SelectMode) ? PageTool.Select : ReferenceEquals(sender, DictionaryMode) ? PageTool.Lookup :
            ReferenceEquals(sender, TextMode) ? PageTool.Text :
            ReferenceEquals(sender, InkMode) ? PageTool.Ink : PageTool.Browse);
    }

    private void SetTool(PageTool tool)
    {
        if (session is null || busyWithFile || closing || (tool == PageTool.Select && runningOcr is not null))
            return;
        if (tool != PageTool.Lookup)
            DismissDictionary();
        bool leavingContext = tool != PageTool.Browse && selectingAssistantContext;
        if (leavingContext)
            selectingAssistantContext = false;
        PageCanvas.Tool = tool;
        HideHoverTranslation();
        StatusText.Text = tool switch
        {
            PageTool.Select => OcrSelectionHint,
            PageTool.Lookup => Ui.Text("拖动框选单词或短语，在浮动面板中查词"),
            PageTool.Text => Ui.Text("点击页面以添加或编辑文本批注"),
            PageTool.Ink => Ui.Text("在页面上拖动以绘制笔迹"),
            _ => session.State.Ocr.ContainsKey(CurrentPage) ? Ui.Text("点击页面上的文字或选择右侧大纲") : Ui.Text("识别文档后可点击文字查看原句")
        };
        SetControls();
        if (leavingContext)
            RefreshSentenceOutline();
    }

    private async void RecognizeClicked(object? sender, RoutedEventArgs e) => await Recognize(null);
    private async void ComparePageClicked(object? sender, RoutedEventArgs e) => await Recognize(null, currentPageOnly: true);
    private async void RegionSelected(PageRect area)
    {
        if (PageCanvas.Tool == PageTool.Lookup)
            await LookupRegion(area);
        else if (PageCanvas.Tool == PageTool.Select && runningOcr is null)
        {
            PageCanvas.ShowOcrSelections([.. PageCanvas.OcrSelections, area]);
            PageCanvas.Focus();
            StatusText.Text = Ui.Format($"已框选 {PageCanvas.OcrSelections.Count} 处，可继续拖框，按 Enter 一起识别");
            SetControls();
        }
    }

    private string OcrSelectionHint => Ui.Format($"拖动添加选区，可以连续框选多处（{settings.SelectionOcrDpi} DPI）");

    private async void RecognizeSelectionClicked(object? sender, RoutedEventArgs e) => await RecognizeSelection();

    private Task RecognizeSelection() => PageCanvas.OcrSelections.Count > 0 && !busyWithFile && !closing
        ? Recognize(PageCanvas.OcrSelections.ToArray()) : Task.CompletedTask;

    private void ClearOcrSelectionClicked(object? sender, RoutedEventArgs e) => ClearOcrSelection();
    private void RemoveLastOcrSelectionClicked(object? sender, RoutedEventArgs e) => RemoveLastOcrSelection();
    private void UndoRegionOcrClicked(object? sender, RoutedEventArgs e) => UndoRegionOcr();
    private void OcrToolbarResized(object? sender, SizeChangedEventArgs e) => RefreshOcrToolbar();

    private void RefreshOcrToolbar()
    {
        const double FullSelectionActionsWidth = 228;
        const double FullUndoActionWidth = 122;
        int selectedRegions = PageCanvas.OcrSelections.Count;
        bool canRecognize = PageCanvas.Tool == PageTool.Select && selectedRegions > 0;
        bool canUndo = selectedRegions == 0 && session?.CanUndoRegionOcr(CurrentPage) == true;
        bool editable = session is not null && !busyWithFile && !closing && runningOcr is null;
        double width = OcrToolbarSlot.Bounds.Width;

        OcrSelectionActions.IsVisible = canRecognize && width >= FullSelectionActionsWidth;
        CompactOcrSelection.IsVisible = canRecognize && !OcrSelectionActions.IsVisible;
        UndoRegionOcrButton.IsVisible = canUndo && width >= FullUndoActionWidth;
        CompactUndoRegionOcr.IsVisible = canUndo && !UndoRegionOcrButton.IsVisible;
        OcrSelectionActions.IsEnabled = CompactOcrSelection.IsEnabled = editable;
        UndoRegionOcrButton.IsEnabled = CompactUndoRegionOcr.IsEnabled = editable;
        RecognizeSelectionButton.Content = selectedRegions > 1 ? Ui.Format($"识别 {selectedRegions} 个选区") : Ui.Text("识别选区");
    }

    private void ClearOcrSelection()
    {
        PageCanvas.ShowOcrSelections([]);
        PageCanvas.Focus();
        StatusText.Text = OcrSelectionHint;
        SetControls();
    }

    private void RemoveLastOcrSelection()
    {
        if (PageCanvas.OcrSelections.Count == 0)
            return;
        PageCanvas.ShowOcrSelections([.. PageCanvas.OcrSelections.Take(PageCanvas.OcrSelections.Count - 1)]);
        PageCanvas.Focus();
        StatusText.Text = PageCanvas.OcrSelections.Count == 0 ? OcrSelectionHint :
            Ui.Format($"已撤回一框，剩余 {PageCanvas.OcrSelections.Count} 处选区");
        SetControls();
    }

    private bool UndoRegionOcr()
    {
        if (runningOcr is not null || session is not { } owner || !owner.TryUndoRegionOcr(CurrentPage))
            return false;
        App.Log.Write("OCR", "撤销框选", "完成", $"工程 {owner.DiagnosticId} · 第 {CurrentPage + 1} 页");
        ClearSelection();
        outlineDirty = true;
        InvalidatePageNavigator();
        RefreshSentenceOutline();
        StatusText.Text = Ui.Text("已撤销本页上一次框选 OCR");
        SetControls();
        return true;
    }

    private void CancelOcrClicked(object? sender, RoutedEventArgs e) => runningOcr?.Cancel();

    private void ToggleInspectorClicked(object? sender, RoutedEventArgs e)
    {
        inspectorShown = !inspectorShown;
        SetControls();
    }

    private ColumnDefinition InspectorColumn => ReaderLayout.ColumnDefinitions[Grid.GetColumn(Inspector)];

    private void UpdateInspectorLimit()
    {
        // 窗口变窄时仍要能看到 PDF 和工具栏。临时限制不覆盖用户保存的宽度。
        double readerWidth = navigatorShown ? PageNavigatorPanel.Width + 180 : 340;
        double available = ReaderLayout.Bounds.Width - ToolRail.Width - InspectorSplitter.Width - readerWidth;
        InspectorColumn.MaxWidth = Math.Clamp(available, AppSettingsStore.MinInspectorWidth, AppSettingsStore.MaxInspectorWidth);
    }

    private void SetInspectorVisible(bool visible)
    {
        if (Inspector.IsVisible == visible) return;
        Inspector.IsVisible = InspectorSplitter.IsVisible = visible;
        InspectorColumn.MinWidth = visible ? AppSettingsStore.MinInspectorWidth : 0;
        InspectorColumn.Width = new GridLength(visible
            ? Math.Clamp(settings.InspectorWidth, AppSettingsStore.MinInspectorWidth, AppSettingsStore.MaxInspectorWidth)
            : 0);
        if (visible)
            MaterialMotion.SlideReveal(Inspector, dx: 16, dy: 0, durationMs: 185);
    }

    private async void InspectorDragCompleted(object? sender, VectorEventArgs e)
    {
        double width = Math.Clamp(InspectorColumn.Width.Value, AppSettingsStore.MinInspectorWidth, AppSettingsStore.MaxInspectorWidth);
        if (width != settings.InspectorWidth)
            await SaveDisplaySettings(settings with { InspectorWidth = width });
    }

    private async void CopyResultClicked(object? sender, RoutedEventArgs e) => await CopyText(OcrResultText.Text);

    private async Task CopyText(string? text)
    {
        if (string.IsNullOrEmpty(text) || Clipboard is not { } clipboard)
            return;
        try
        {
            await clipboard.SetTextAsync(text);
            StatusText.Text = Ui.Text("识别结果已复制");
        }
        catch (Exception error)
        {
            StatusText.Text = Ui.Format($"复制失败。{error.Message}");
        }
    }

    private async Task Recognize(IReadOnlyList<PageRect>? selection, bool currentPageOnly = false)
    {
        if (session is not { } owner || runningOcr is not null)
            return;
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime);
        runningOcr = job;
        PageCanvas.ShowOcrSelections([]);
        bool boxed = selection is not null;
        Guid selectionId = boxed ? Guid.NewGuid() : default;
        Guid undoOperation = Guid.NewGuid();
        bool korean = settings.KoreanOcr;
        bool compareCurrentPage = currentPageOnly && !boxed;
        bool compareWithSurya = korean || compareCurrentPage || settings.CompareWithSurya;
        bool compareIndependently = korean || (!compareCurrentPage && compareWithSurya);
        int first = CurrentPage;
        if (selection is null && PageCanvas.Tool == PageTool.Select)
            PageCanvas.Tool = PageTool.Browse;
        SetControls();

        string? previousResult = OcrResultText.Text;
        string? previousSentence = selectedSentenceId;
        bool previousExpansion = sentenceExpanded;
        IReadOnlyList<PageQuad> previousHighlight = highlight;
        bool publishedSelection = false;
        bool foundSelection = false;
        string? comparisonFailure = null;
        if (selection is not null)
        {
            ClearSentenceSelection();
            highlight = [.. selection.Select(PageQuad.FromRect)];
            SetResult(null);
            RefreshSentenceOutline();
        }
        int[] pages = boxed || currentPageOnly ? [first] :
            [first, .. Enumerable.Range(0, owner.Document.PageCount).Where(page => page != first)];
        int dpi = boxed ? settings.SelectionOcrDpi : owner.State.Dpi;
        var jobClock = Stopwatch.StartNew();
        string scope = selection is not null ? Ui.Format($"框选 {selection.Count} 处") : currentPageOnly ? Ui.Text("本页") : Ui.Text("整份文档");
        using var trace = App.Log.Begin("OCR", "识别", $"工程 {owner.DiagnosticId} · {scope} · 第 {first + 1} 页起 · " +
            $"{pages.Length} 页 · {dpi} DPI · {(compareWithSurya ? "PaddleOCR + Surya" : "PaddleOCR")}");
        ocrDiagnostics.Write("识别任务", $"{scope} · 起始页 {first + 1} · {pages.Length} 页 · {dpi} DPI · " +
            $"{(korean ? "韩文" : "中、日、英")} · {(compareWithSurya ? "PaddleOCR + Surya" : "PaddleOCR")} · 追踪编号 {trace.Id}");
        if (boxed)
            backgroundBoxedOutline = null;
        OcrProgress.Maximum = pages.Length;
        OcrProgress.Value = 0;
        OcrProgress.IsIndeterminate = pages.Length == 1;
        try
        {
            await EnsureRuntimeInstaller(job.Token);
            if (compareIndependently)
            {
                await RecognizeWithBothEngines();
                return;
            }
            for (int index = 0; index < pages.Length; index++)
            {
                int page = pages[index];
                OcrLine[] primaryLines = compareCurrentPage
                    ? owner.State.Ocr.GetValueOrDefault(page)?.Automatic.Where(line => line.Engine == OcrEngine.Paddle).ToArray() ?? []
                    : [];
                if (primaryLines.Length == 0)
                {
                    StatusText.Text = Ui.Format($"PaddleOCR 正在识别第 {page + 1} 页（{index + 1}/{pages.Length}，{dpi} DPI）…");
                    OcrProcessor paddle = await GetPaddleProcessorAsync(korean: false, job.Token);
                    primaryLines = selection is null ? await paddle.RecognizeAsync(owner.Document, page, PageRect.FullPage, dpi, job.Token) :
                        await paddle.RecognizeRegionsAsync(owner.Document, page, selection, dpi, job.Token,
                            regionStarted: number => StatusText.Text = Ui.Format($"PaddleOCR 正在识别选区 {number}/{selection.Count}（{dpi} DPI）…"));
                    if (!ReferenceEquals(session, owner) || !(selection is null
                        ? owner.TryApplyOcr(page, primaryLines, isSelection: false, job.Token, undoOperation: undoOperation)
                        : owner.TryApplyRegionOcr(page, selectionId, primaryLines, OcrEngine.Paddle, selection, job.Token)))
                        break;
                    if (boxed)
                    {
                        foundSelection = primaryLines.Length > 0;
                        LogBoxedResult(OcrEngine.Paddle, primaryLines.Length);
                    }
                    PublishOutlineChange(page);
                }

                OcrLine[]? alternateLines = null;
                if (!boxed && compareWithSurya && comparisonFailure is null)
                {
                    try
                    {
                        StatusText.Text = Ui.Format($"Surya 正在比对第 {page + 1} 页（{index + 1}/{pages.Length}，{dpi} DPI）…");
                        OcrProcessor alternate = await EnsureSuryaProcessorAsync(job.Token);
                        alternateLines = await alternate.RecognizeAsync(owner.Document, page, PageRect.FullPage, dpi, job.Token);
                        if (!ReferenceEquals(session, owner) || !owner.TryApplySurya(page, alternateLines, null, job.Token, undoOperation: undoOperation))
                            break;
                        PublishOutlineChange(page);
                    }
                    catch (Exception error) when (!job.IsCancellationRequested && error is not OperationCanceledException)
                    {
                        comparisonFailure = error.Message;
                        trace.Note("Surya 比对失败", $"第 {page + 1} 页", LogLevel.Warning, error);
                        ocrDiagnostics.Write("Surya OCR", $"第 {page + 1} 页比对失败 · {error.GetType().Name}");
                    }
                }
                OcrProgress.Value = index + 1;
                OcrLine[] shownLines = primaryLines.Length != 0 ? primaryLines : alternateLines ?? [];
                if (page != CurrentPage)
                    continue;
                if (selection is not null)
                {
                    publishedSelection = true;
                    highlight = shownLines.Select(line => line.Region).ToArray();
                    inspectorShown = true;
                    InspectorTabs.SelectedIndex = 0;
                    if (foundSelection && PageCanvas.Tool == PageTool.Select)
                        PageCanvas.Tool = PageTool.Browse;
                    SetResult(foundSelection ? OcrSelectionText.FormatRows(shownLines) : null);
                    RefreshSentenceOutline();
                }
                SetControls();
            }
            if (ReferenceEquals(session, owner))
                StatusText.Text = job.IsCancellationRequested ? Ui.Text("识别已停止，已完成的结果已保留") :
                    comparisonFailure is not null ? Ui.Format($"PaddleOCR 结果已保留，Surya 比对失败。{comparisonFailure}") :
                    compareCurrentPage ? Ui.Text("本页双引擎比对完成") :
                    currentPageOnly ? Ui.Text("本页识别完成") :
                    !boxed ? Ui.Format($"整份识别完成，共 {pages.Length} 页") :
                    foundSelection ? Ui.Text("框选识别完成") : Ui.Text("选区内未识别到文字，可以重新框选");
            FinishOcrTrace(comparisonFailure is not null, $"已处理 {OcrProgress.Value:0}/{pages.Length} 页");
        }
        catch (Exception error) when (job.IsCancellationRequested || error is OperationCanceledException)
        {
            if (ReferenceEquals(session, owner))
                StatusText.Text = Ui.Text("识别已停止，已完成的结果已保留");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            ocrDiagnostics.Write("识别任务", $"失败 · {error.GetType().Name}");
            if (ReferenceEquals(session, owner))
                StatusText.Text = Ui.Format($"识别失败。{error.Message}");
        }
        finally
        {
            ocrDiagnostics.Write("识别任务", $"{(job.IsCancellationRequested ? "已停止" : "已结束")} · {jobClock.Elapsed.TotalSeconds:F1} 秒");
            if (ReferenceEquals(runningOcr, job))
            {
                runningOcr = null;
                if (boxed && ReferenceEquals(session, owner) && CurrentPage == first && foundSelection)
                {
                    if (!IsActive)
                        backgroundBoxedOutline = (first, selectionId);
                    RevealBoxedOutline(first, selectionId);
                }
                else if (boxed && !publishedSelection && ReferenceEquals(session, owner) && CurrentPage == first)
                {
                    selectedSentenceId = previousSentence;
                    sentenceExpanded = previousExpansion;
                    highlight = previousHighlight;
                    SetResult(previousResult);
                    RefreshSentenceOutline();
                }
                else if (outlineDirty && outlineFilter.Scope != OutlineScope.Page && ReferenceEquals(session, owner))
                    RefreshOutlineDuringRecognition();
                if (!foundSelection && selection is { } areaToRetry && ReferenceEquals(session, owner) &&
                    CurrentPage == first && PageCanvas.Tool == PageTool.Select)
                    PageCanvas.ShowOcrSelections(areaToRetry);
            }
            SetControls();
        }

        async Task RecognizeWithBothEngines()
        {
            var paddlePages = new HashSet<int>();
            var suryaPages = new HashSet<int>();
            var paddleActivity = new OcrPassActivity();
            var suryaActivity = new OcrPassActivity();
            var paddlePreparationStatus = PreparationStatus(paddleActivity);
            var suryaPreparationStatus = PreparationStatus(suryaActivity);
            Progress<string> PreparationStatus(OcrPassActivity activity) => new(stage =>
            {
                if (activity.Preparing && !job.IsCancellationRequested && ReferenceEquals(runningOcr, job))
                {
                    activity.Begin(stage);
                    UpdateProgress();
                }
            });
            Task<OcrProcessor>? paddleProcessor = null;
            OcrLine[]? boxedPaddle = null;
            OcrLine[]? boxedSurya = null;
            OcrProgress.Maximum = pages.Length * 2;
            OcrProgress.IsIndeterminate = false;
            OcrPassDetails.IsVisible = true;
            UpdateProgress();
            var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            clock.Tick += (_, _) => UpdateProgress(updateFooter: false);
            (string? paddleFailure, string? suryaFailure) failures;
            clock.Start();
            try
            {
                failures = await OcrProcessor.CompareDocumentAsync(pages,
                    page => RecognizePage(page, alternate: false), page => RecognizePage(page, alternate: true), job.Token,
                    (engine, error) =>
                    {
                        trace.Note("引擎处理失败", engine.ToString(), LogLevel.Error);
                        ocrDiagnostics.Write(engine == OcrEngine.Paddle ? "PaddleOCR" : "Surya OCR", "识别中断");
                        OcrPassActivity activity = engine == OcrEngine.Paddle ? paddleActivity : suryaActivity;
                        activity.Fail(error);
                        UpdateProgress();
                    });
            }
            finally
            {
                clock.Stop();
                OcrPassDetails.IsVisible = false;
                ToolTip.SetTip(StatusText, null);
            }
            if (!ReferenceEquals(session, owner))
                return;

            var (paddleFailure, suryaFailure) = failures;
            ocrDiagnostics.Write("识别任务", $"双引擎完成页数 · PaddleOCR {paddlePages.Count}/{pages.Length} · " +
                $"Surya {suryaPages.Count}/{pages.Length}");
            if (boxed && CurrentPage == first && (publishedSelection || foundSelection))
                ShowBoxedReadings(paddleFailure, suryaFailure);
            StatusText.Text = (job.IsCancellationRequested, paddleFailure, suryaFailure) switch
            {
                (true, _, _) => Ui.Text("识别已停止，已完成的结果已保留"),
                (_, { } paddleError, { } suryaError) => Ui.Format($"双引擎识别中断，已完成的结果已保留。PaddleOCR：{paddleError}；Surya：{suryaError}"),
                (_, { } paddleError, _) => Ui.Format($"Surya 结果已保留，PaddleOCR 识别失败。{paddleError}"),
                (_, _, { } suryaError) => Ui.Format($"PaddleOCR 结果已保留，Surya 比对失败。{suryaError}"),
                _ when boxed => foundSelection ? Ui.Text("框选双引擎比对完成") : Ui.Text("选区内未识别到文字，可以重新框选"),
                _ when currentPageOnly => Ui.Text("本页双引擎比对完成"),
                _ => Ui.Format($"双引擎识别与比对完成，共 {pages.Length} 页")
            };
            FinishOcrTrace(paddleFailure is not null || suryaFailure is not null,
                $"PaddleOCR {paddlePages.Count}/{pages.Length} 页 · Surya {suryaPages.Count}/{pages.Length} 页");

            async Task<bool> RecognizePage(int page, bool alternate)
            {
                OcrPassActivity activity = alternate ? suryaActivity : paddleActivity;
                if (!alternate && paddleProcessor is null)
                {
                    activity.Preparing = true;
                    activity.Begin(Ui.Text("检查运行环境"));
                    UpdateProgress();
                    paddleProcessor = GetPaddleProcessorAsync(korean, job.Token, paddlePreparationStatus);
                }
                OcrProcessor processor;
                try
                {
                    if (alternate)
                    {
                        activity.Preparing = true;
                        activity.Begin(Ui.Text("正在加载 Surya 模型"));
                        UpdateProgress();
                    }
                    processor = alternate ? await EnsureSuryaProcessorAsync(job.Token, suryaPreparationStatus) : await paddleProcessor!;
                }
                finally
                {
                    activity.Preparing = false;
                }

                activity.Begin(Ui.Format($"准备第 {page + 1} 页图像"), page);
                UpdateProgress();
                var tileProgress = new Progress<OcrTileProgress>(tile =>
                {
                    if (!job.IsCancellationRequested && ReferenceEquals(runningOcr, job) && activity.Page == page)
                    {
                        activity.Detail = tile.Total > 1
                            ? Ui.Format($"识别第 {page + 1} 页 · 区块 {tile.Current}/{tile.Total}")
                            : Ui.Format($"识别第 {page + 1} 页");
                        UpdateProgress();
                    }
                });
                OcrLine[] lines = selection is null ? await processor.RecognizeAsync(owner.Document, page, PageRect.FullPage, dpi, job.Token,
                    korean: korean && !alternate, tileProgress: tileProgress) :
                    await processor.RecognizeRegionsAsync(owner.Document, page, selection, dpi, job.Token, korean: korean && !alternate,
                        regionStarted: number =>
                        {
                            activity.Detail = Ui.Format($"识别选区 {number}/{selection.Count}");
                            UpdateProgress();
                        });
                if (!ReferenceEquals(session, owner))
                    return false;
                bool pending = !(alternate ? paddlePages : suryaPages).Contains(page);
                OcrEngine engine = alternate ? OcrEngine.Surya : OcrEngine.Paddle;
                bool applied = selection is not null ? owner.TryApplyRegionOcr(page, selectionId, lines, engine, selection, job.Token, pending) :
                    korean ? owner.TryApplyKoreanComparison(page, lines, engine, null, pending, job.Token, undoOperation) :
                    alternate ? owner.TryApplySurya(page, lines, null, job.Token, comparisonPending: pending, undoOperation: undoOperation) :
                    owner.TryApplyOcr(page, lines, isSelection: false, job.Token, comparisonPending: pending, undoOperation: undoOperation);
                if (!applied)
                    return false;

                if (alternate)
                    suryaPages.Add(page);
                else
                    paddlePages.Add(page);
                if (boxed)
                {
                    if (alternate)
                        boxedSurya = lines;
                    else
                        boxedPaddle = lines;
                    foundSelection |= lines.Length > 0;
                    LogBoxedResult(engine, lines.Length);
                }
                activity.End((alternate ? suryaPages.Count : paddlePages.Count) == pages.Length ? Ui.Text("已完成") : Ui.Text("等待下一页"));
                UpdateProgress();
                PublishOutlineChange(page);
                if (page == CurrentPage)
                {
                    if (boxed)
                        ShowBoxedReadings();
                    SetControls();
                }
                return true;
            }

            void ShowBoxedReadings(string? paddleFailure = null, string? suryaFailure = null)
            {
                publishedSelection = true;
                OcrLine[] shownLines = boxedPaddle is { Length: > 0 } ? boxedPaddle : boxedSurya ?? [];
                highlight = shownLines.Select(line => line.Region).ToArray();
                inspectorShown = true;
                InspectorTabs.SelectedIndex = 0;
                if (foundSelection && PageCanvas.Tool == PageTool.Select)
                    PageCanvas.Tool = PageTool.Browse;
                SetResult($"PaddleOCR\n{BoxedText(boxedPaddle, paddleFailure)}\n\nSurya\n{BoxedText(boxedSurya, suryaFailure)}");
                RefreshSentenceOutline();

                static string BoxedText(OcrLine[]? lines, string? failure) => lines switch
                {
                    null => failure is null ? Ui.Text("尚无结果") : Ui.Text("识别失败"),
                    { Length: 0 } => Ui.Text("未识别到文字"),
                    _ => OcrSelectionText.FormatRows(lines)
                };
            }

            void UpdateProgress(bool updateFooter = true)
            {
                OcrProgress.Value = paddlePages.Count + suryaPages.Count;
                string paddle = Ui.Format($"PaddleOCR {paddlePages.Count}/{pages.Length} 页");
                string suryaLabel = Ui.Format($"Surya {suryaPages.Count}/{pages.Length} 页");
                PaddlePassText.Text = $"{paddle} · {paddleActivity.Caption}";
                SuryaPassText.Text = $"{suryaLabel} · {suryaActivity.Caption}";
                if (!updateFooter)
                    return;
                ToolTip.SetTip(PaddlePassText, paddleActivity.Error);
                ToolTip.SetTip(SuryaPassText, suryaActivity.Error);
                ToolTip.SetTip(StatusText, $"{PaddlePassText.Text}\n{SuryaPassText.Text}");
                StatusText.Text = $"{paddle} · {paddleActivity.Detail}  |  {suryaLabel} · {suryaActivity.Detail}";
            }
        }

        void PublishOutlineChange(int page)
        {
            outlineDirty = true;
            InvalidatePageNavigator();
            if (Math.Abs(CurrentPage - page) <= 1 || sentenceOutline?.Entries.Any(entry =>
                entry.Id == selectedSentenceId && entry.Locations.Any(location => location.Page == page)) == true)
                RefreshOutlineDuringRecognition();
        }

        void FinishOcrTrace(bool partial, string counts)
        {
            if (job.IsCancellationRequested || !ReferenceEquals(session, owner))
                trace.Cancel();
            else if (partial)
                trace.Warn(counts);
            else
                trace.Complete(boxed && !foundSelection ? $"{counts} · 选区无文字" : counts);
        }

        void LogBoxedResult(OcrEngine engine, int lines)
        {
            string detail = Ui.Format($"第 {first + 1} 页 · {engine} · 已应用 {lines} 行 · 窗口{(IsActive ? Ui.Text("在前台") : Ui.Text("在后台"))}");
            ocrDiagnostics.Write("框选 OCR", detail);
            trace.Note("应用选区结果", detail);
        }
    }

    private sealed class OcrPassActivity
    {
        private readonly Stopwatch clock = new();

        public string Detail { get; set; } = Ui.Text("等待开始");
        public bool Preparing { get; set; }
        public int? Page { get; private set; }
        public string? Error { get; private set; }
        public string Caption => clock.IsRunning ?
            Ui.Format($"{Detail.TrimEnd('…')} · 已用时 {TimeSpan.FromSeconds((long)clock.Elapsed.TotalSeconds):g}") : Detail;

        public void Begin(string detail, int? page = null)
        {
            Detail = detail;
            Page = page;
            clock.Restart();
        }

        public void End(string detail)
        {
            Detail = detail;
            Page = null;
            clock.Stop();
        }

        public void Fail(string error)
        {
            End(Ui.Text("处理失败"));
            Error = error;
        }
    }

    private void InspectPosition(PagePoint position, KeyModifiers modifiers)
    {
        SentenceOutlineEntry? sentence = CurrentOutline()?.Find(CurrentPage, position);
        if (selectingSentenceMerge || HasCommandModifier(modifiers))
        {
            if (sentence is not null)
                ToggleMergeSentence(sentence, seedWithActive: true);
        }
        else if (selectingAssistantContext)
        {
            if (sentence is not null)
                ToggleAssistantContext(sentence);
            else
                StatusText.Text = Ui.Text("这里没有可选的 OCR 句子，请点击已识别的文字");
        }
        else if (sentence is not null)
        {
            ResetMergeSelection();
            SelectSentence(sentence, expand: true);
        }
        else
        {
            ResetMergeSelection();
            ClearSelection();
            RefreshSentenceOutline();
        }
    }

    private void ClearSelection()
    {
        ClearSentenceSelection();
        PageCanvas.ShowOcrSelections([]);
        SetResult(null);
    }

    private void SetResult(string? text)
    {
        OcrResultText.Text = text;
        bool hasResult = !string.IsNullOrWhiteSpace(text);
        RegionResult.IsVisible = hasResult;
        OcrResultText.IsVisible = hasResult;
        CopyResultButton.IsVisible = hasResult;
    }

    private void RebuildOverlays()
    {
        RefreshSentenceOutline();
        ListAnnotations(CurrentAnnotations);
    }

    private void SetControls()
    {
        bool hasDocument = session is not null;
        ProjectDocuments.IsEnabled = hasDocument && !busyWithFile && !IsSaving && !closing;
        RefreshWordHeading();
        bool hasJob = runningOcr is not null;
        bool editable = hasDocument && !busyWithFile && !closing;
        int page = CurrentPage;
        int pages = session?.Document.PageCount ?? 0;
        PageScroll.IsVisible = hasDocument;
        ToolRail.IsVisible = ReaderBar.IsVisible = hasDocument;
        PageNavigatorPanel.IsVisible = hasDocument && navigatorShown;
        PageNavigatorToggle.IsChecked = navigatorShown;
        PageNavigatorToggle.IsEnabled = PageNavigatorList.IsEnabled = editable;
        SetInspectorVisible(hasDocument && inspectorShown);
        Inspector.IsEnabled = InspectorSplitter.IsEnabled = editable;
        ReaderPaperButton.IsEnabled = WordPaperButton.IsEnabled = !busyWithFile && !closing;
        InspectorButton.IsEnabled = hasDocument;
        string inspectorTip = inspectorShown ? Ui.Text("隐藏右侧栏") : Ui.Text("显示右侧栏");
        ToolTip.SetTip(InspectorButton, Chord(ShortcutAction.ToggleInspector).IsBound
            ? $"{inspectorTip} · {Chord(ShortcutAction.ToggleInspector).Label}" : inspectorTip);
        PageCanvas.IsEnabled = editable;
        bool showEmptyCard = !hasDocument && !EmptyReaderCard.IsVisible;
        EmptyReaderCard.IsVisible = !hasDocument;
        if (showEmptyCard)
            MaterialMotion.PopIn(EmptyReaderCard, startScale: 0.97, dy: 10, durationMs: 200);
        EmptyReaderCard.IsEnabled = OpenFileButton.IsEnabled = ImportGitMenu.IsEnabled = !busyWithFile && !closing && !IsSaving;
        SettingsButton.IsEnabled = !busyWithFile && !closing && !IsSaving;
        GitSyncButton.IsEnabled = CanSyncGit;
        AssistantHubButton.IsEnabled = PiAgentMenu.IsEnabled = TerminologyMenu.IsEnabled = editable;
        ReaderLayersButton.IsEnabled = !busyWithFile && !closing;
        OcrLayerMenu.IsEnabled = TranslationLayerMenu.IsEnabled = editable;
        QuickSaveButton.IsVisible = QuickFindButton.IsVisible = QuickQaButton.IsVisible = hasDocument;
        QuickFindButton.IsEnabled = QuickQaButton.IsEnabled = editable;
        QuickSaveButton.IsEnabled = SaveButton.IsEnabled = SaveAsButton.IsEnabled = editable && !IsSaving;
        SetTranslationControls();
        PreviousButton.IsEnabled = hasDocument && page > 0;
        NextButton.IsEnabled = hasDocument && page + 1 < pages;
        PageNumber.IsEnabled = ZoomInButton.IsEnabled = ZoomOutButton.IsEnabled = FitButton.IsEnabled = hasDocument;
        FitButton.Classes.Set("active", session?.State.FitToWindow == true);
        ExtractTextLayerButton.IsEnabled = editable && !hasJob;
        OcrButton.IsEnabled = SelectMode.IsEnabled = editable && !hasJob;
        if (session is { } document)
            ToolTip.SetTip(OcrButton, $"{document.State.Dpi} DPI，{(settings.KoreanOcr ? Ui.Text("使用 PaddleOCR 和 Surya 识别并比对韩文") :
                settings.CompareWithSurya ? Ui.Text("识别并比对 Surya") : Ui.Text("使用 PaddleOCR"))}");
        ComparePageButton.Content = Ui.Text("比对本页");
        ToolTip.SetTip(ComparePageButton, settings.KoreanOcr ? Ui.Text("用 PaddleOCR 和 Surya 重新识别并比对本页韩文") : Ui.Text("用 Surya 比对本页已有识别结果"));
        ComparePageButton.IsEnabled = editable && !hasJob && (settings.KoreanOcr || session?.State.Ocr.ContainsKey(page) == true);
        ComparePageButton.IsVisible = !hasJob;
        CancelOcrButton.IsVisible = hasJob;
        OcrButton.IsVisible = !hasJob;
        OcrProgress.IsVisible = hasJob;
        RefreshOcrToolbar();
        UndoProjectMenu.IsEnabled = CanUndoProject;
        BrowseMode.IsEnabled = TextMode.IsEnabled = InkMode.IsEnabled = editable;
        DictionaryMode.IsEnabled = editable;
        AssistantContextMode.IsEnabled = AssistantContextClear.IsEnabled = editable;
        BrowseMode.IsChecked = PageCanvas.Tool == PageTool.Browse;
        SelectMode.IsChecked = PageCanvas.Tool == PageTool.Select;
        DictionaryMode.IsChecked = PageCanvas.Tool == PageTool.Lookup;
        TextMode.IsChecked = PageCanvas.Tool == PageTool.Text;
        InkMode.IsChecked = PageCanvas.Tool == PageTool.Ink;
        string displayedPage = hasDocument ? (page + 1).ToString(CultureInfo.CurrentCulture) : "—";
        if (PageNumber.Text != displayedPage)
        {
            PageNumber.Text = displayedPage;
            ResetTextUndo(PageNumber);
        }
        PageCount.Text = $"/ {pages}";
        DocumentName.Text = session is { } owner
            ? TranslationProgressFormatter.FormatDirtyTitle(owner.State.OriginalName, owner.IsDirty)
            : "TranslateAssistant";
        ToolTip.SetTip(DocumentName, DocumentName.Text);
        DocumentStatus.IsVisible = hasDocument;
        DocumentStatus.Text = IsSaving ? Ui.Text("正在保存工程…") : session?.IsDirty == true ? Ui.Text("有未保存的更改") :
            session?.ProjectPath is { } project ? Path.GetFileName(project) : Ui.Text("PDF 文档");
        PageOcr? pageOcr = session?.State.Ocr.GetValueOrDefault(page);
        OcrPageState.Text = hasJob ? Ui.Text("识别中") : pageOcr is null ? Ui.Text("本页未识别") :
            pageOcr.Surya is not null && !pageOcr.ComparisonPending ?
                (pageOcr.SuryaCoverage is null ? Ui.Text("本页已比对") : Ui.Text("部分区域已比对")) :
            pageOcr.Automatic.Length + pageOcr.Manual.Length + (pageOcr.Surya?.Length ?? 0) > 0 ? Ui.Text("本页有识别结果") : Ui.Text("本页未找到文字");
        RefreshShortcutHints();
        UpdateSentenceLayoutControls();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || !ReaderWorkspace.IsVisible || busyWithFile || closing)
            return;
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && (DictionaryPanel.IsVisible || runningOcr is not null))
        {
            if (DictionaryPanel.IsVisible)
                DismissDictionary();
            else
                runningOcr?.Cancel();
            e.Handled = true;
            return;
        }
        bool editing = e.Source is TextBox { IsReadOnly: false };
        foreach (var (action, _, _) in ReaderShortcuts.Actions)
        {
            if (!ReaderShortcuts.InWorkspace(action, false)) continue;
            // While a text box has focus, only command chords may run; the sentence editors keep
            // F2/F3 and the explicit confirm shortcut so review can start without leaving the field.
            bool blockedWhileEditing = editing &&
                !HasCommandModifier(e.KeyModifiers) &&
                action is not (ShortcutAction.AssistReview or ShortcutAction.AssistTranslation);
            if (action is ShortcutAction.Confirm or ShortcutAction.ConfirmAndNext or ShortcutAction.UndoProject ||
                blockedWhileEditing || !Chord(action).Matches(e))
                continue;
            e.Handled = true;
            await RunShortcut(action);
            return;
        }
        if (session is null || e.KeyModifiers != KeyModifiers.None || editing)
            return;
        if (e.Key == Key.Delete && mergeSentenceIds.Count > 0)
        {
            e.Handled = true;
            DeleteSelectedSentences();
        }
        else if (e.Key == Key.Enter && mergeSentenceIds.Count >= 2)
        {
            e.Handled = true;
            MergeSpecificSentences([.. mergeSentenceIds]);
        }
        else if (e.Key == Key.Enter && PageCanvas.OcrSelections.Count > 0)
        {
            e.Handled = true;
            await RecognizeSelection();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (HasMultiSelection)
                CancelMergeClicked(null, new RoutedEventArgs());
            else if (PageCanvas.OcrSelections.Count > 0)
                ClearOcrSelection();
            else
                SetTool(PageTool.Browse);
        }
    }

    private async Task<bool> RunShortcut(ShortcutAction action)
    {
        switch (action)
        {
            case ShortcutAction.Open: await PickFile(); return true;
            case ShortcutAction.Settings: await ShowSettings(); return true;
            case ShortcutAction.Help: await ShowShortcutHelp(); return true;
            case ShortcutAction.Manual: ManualClicked(null, new RoutedEventArgs()); return true;
            case ShortcutAction.SwitchWorkspace:
                if (WordWorkspace.IsVisible)
                {
                    if (await StageEmbedded()) SwitchWorkspace(false);
                }
                else
                    await OpenTypesetting();
                return true;
        }
        if (session is null)
            return false;
        switch (action)
        {
            case ShortcutAction.Save: await SaveProject(saveAs: false); break;
            case ShortcutAction.SaveAs: await SaveProject(saveAs: true); break;
            case ShortcutAction.Previous: await GoTo(CurrentPage - 1); break;
            case ShortcutAction.Next: await GoTo(CurrentPage + 1); break;
            case ShortcutAction.Browse: SetTool(PageTool.Browse); break;
            case ShortcutAction.Select: SetTool(PageTool.Select); break;
            case ShortcutAction.Lookup: SetTool(PageTool.Lookup); break;
            case ShortcutAction.Text: SetTool(PageTool.Text); break;
            case ShortcutAction.Ink: SetTool(PageTool.Ink); break;
            case ShortcutAction.Pages: TogglePageNavigatorClicked(this, new RoutedEventArgs()); break;
            case ShortcutAction.OcrBounds: ToggleOcrLayer(); break;
            case ShortcutAction.HoverTranslation: ToggleTranslationLayer(); break;
            case ShortcutAction.Assistant: OpenAssistantHub(); break;
            case ShortcutAction.Sync: await ShowGitSync(); break;
            case ShortcutAction.Split: await ShowSplitSelectedSentence(); break;
            case ShortcutAction.Merge: BeginMergeSelectedSentence(); break;
            case ShortcutAction.QuickConfirm: QuickConfirmSentence(); break;
            case ShortcutAction.AssistReview: TriggerAssistantShortcut(review: true); break;
            case ShortcutAction.AssistTranslation: TriggerAssistantShortcut(review: false); break;
            case ShortcutAction.SelectContext: ToggleAssistantContextClicked(null, new RoutedEventArgs()); break;
            case ShortcutAction.DeleteSentence: ToggleSelectedSentenceDeletion(); break;
            case ShortcutAction.ReviewTag: ToggleSelectedReviewTag(); break;
            case ShortcutAction.CopyOriginal: await CopySelectedOriginal(); break;
            case ShortcutAction.FindReplace: OpenFindReplace(); break;
            case ShortcutAction.ExportTranslation: await ExportTranslation(); break;
            case ShortcutAction.ZoomIn: await ZoomBy(1.25); break;
            case ShortcutAction.ZoomOut: await ZoomBy(.8); break;
            case ShortcutAction.FitPage: await FitPage(); break;
            case ShortcutAction.ToggleInspector: ToggleInspectorClicked(null, new RoutedEventArgs()); break;
            case ShortcutAction.RecognizeDocument: await Recognize(null); break;
            case ShortcutAction.ComparePage: await Recognize(null, currentPageOnly: true); break;
            case ShortcutAction.UndoLayout: UndoLayoutClicked(null, new RoutedEventArgs()); break;
            case ShortcutAction.LanguageAnalysis: OpenLanguageAnalysis(); break;
            case ShortcutAction.Terminology: OpenTerminologyWorkbench(); break;
            case ShortcutAction.QualityCheck: QaClicked(null, new RoutedEventArgs()); break;
            case ShortcutAction.PiAgent:
                if (session is { } agentOwner)
                    OpenPiAgent(agentOwner, null);
                break;
            default: return false;
        }
        return true;
    }

    private async void WindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (canClose)
            return;
        e.Cancel = true;
        if (busyWithFile || closing || wordCommandRunning)
            return;
        closing = true;
        // Finish any background write first so the document is not disposed mid-save.
        if (saveTask is { } pending)
            await pending;
        if (!restartingForUpdate && (!await ConfirmTypesettingLeave(this) || !await ConfirmLeave()))
        {
            closing = false;
            SetControls();
            return;
        }
        Task cleanup = StopApplicationResources();
        if (restartingForUpdate)
        {
            try { await cleanup.WaitAsync(TimeSpan.FromSeconds(12)); }
            catch (Exception error)
            {
                App.Log.Write("更新", "退出应用", "后台任务未正常退出", level: LogLevel.Warning, error: error);
                // The user's save/discard decision has already completed and the installer is waiting.
                Environment.Exit(0);
            }
        }
        else
            await cleanup;
        canClose = true;
        Close();

        async Task StopApplicationResources()
        {
            runningOcr?.Cancel();
            rendering?.Cancel();
            DismissDictionary();
            await StopDictionary();
            await StopOcrSetup();
            CloseAssistantWindows();
            session?.Dispose();
            session = null;
            ResetWheelGates();
            ResetRenderedPageCache();
            ClearSource();
            PageCanvas.ShowImage(null);
            await worker.DisposeAsync();
            await suryaWorker.DisposeAsync();
        }
    }
}
