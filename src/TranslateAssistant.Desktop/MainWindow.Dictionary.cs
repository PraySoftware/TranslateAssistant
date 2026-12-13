using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Platform;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly CancellationTokenSource dictionaryLifetime = new();
    private readonly Dictionary<DictionaryLanguage, Task<string>> dictionaryPacks = [];
    private CancellationTokenSource? dictionaryRequest;
    private IReadOnlyList<DictionaryLanguage> loadingDictionaryLanguages = [];
    private PageRect? dictionarySelection;
    private Point? dictionaryDragStart;
    private Point dictionaryDragOrigin;
    private Point? dictionaryMovedTo;

    private DictionaryLanguage SelectedDictionaryLanguage => DictionaryLanguageChoice.SelectedIndex switch
    {
        1 => DictionaryLanguage.Chinese,
        2 => DictionaryLanguage.Japanese,
        3 => DictionaryLanguage.Korean,
        4 => DictionaryLanguage.English,
        _ => DictionaryLanguage.Auto
    };

    private async Task LookupRegion(PageRect area)
    {
        if (session is not { } owner || closing)
            return;

        int page = CurrentPage;
        int dpi = settings.SelectionOcrDpi;
        PageOcr? savedOcr = owner.State.Ocr.GetValueOrDefault(page);
        dictionarySelection = area;
        dictionaryMovedTo = null;
        PageCanvas.ShowLookupSelection(area);
        DictionaryQuery.Text = string.Empty;
        DictionaryLanguageChoice.SelectedIndex = settings.DictionaryLanguage switch
        {
            DictionaryLanguage.Chinese => 1,
            DictionaryLanguage.Japanese => 2,
            DictionaryLanguage.Korean => 3,
            DictionaryLanguage.English => 4,
            _ => 0
        };
        await LookupDictionary(async (language, token) =>
        {
            SetDictionaryStatus(Ui.Text("正在读取选区文字…"), busy: true);
            string text = await Task.Run(() => owner.Document.GetTextInRegion(page, area), token);
            if (DictionaryLookup.DetectLanguages(text).Count > 0)
                return text;
            if (savedOcr is not null)
            {
                string alternate = OcrSelectionText.Read(savedOcr, area, preferSurya: true);
                string primary = OcrSelectionText.Read(savedOcr, area);
                string cached = language == DictionaryLanguage.Korean || string.IsNullOrWhiteSpace(primary) ||
                    (language == DictionaryLanguage.Auto && DictionaryLookup.DetectLanguages(alternate).Contains(DictionaryLanguage.Korean))
                    ? alternate : primary;
                if (!string.IsNullOrWhiteSpace(cached))
                    return cached;
            }

            SetDictionaryStatus(Ui.Text("正在识别选区…"), busy: true);
            // Leave room for surrounding strokes, then keep only words overlapping the original selection.
            PageRect crop = new PageRect(area.X - .004, area.Y - .005, area.Width + .008, area.Height + .010)
                .Intersect(PageRect.FullPage);
            IProgress<string> preparation = new Progress<string>(stage =>
            {
                if (!token.IsCancellationRequested && !closing)
                {
                    SetDictionaryStatus(stage, busy: true);
                    StatusText.Text = stage;
                }
            });
            OcrProcessor processor = language is DictionaryLanguage.Auto or DictionaryLanguage.Korean
                ? await EnsureSuryaProcessorAsync(token, preparation)
                : await GetPaddleProcessorAsync(korean: false, token, preparation);
            OcrLine[] lines = await processor.RecognizeAsync(owner.Document, page, crop, dpi, token);
            return OcrSelectionText.Read(new PageOcr(lines, []), area);
        });
    }

    internal async Task ShowDictionaryQuery(string query)
    {
        if (session is null || busyWithFile || closing || string.IsNullOrWhiteSpace(query))
            return;
        await LookupDictionary((_, _) => Task.FromResult(query.Trim()));
        Activate();
    }

    private async Task LookupDictionary(Func<DictionaryLanguage, CancellationToken, Task<string>> querySource)
    {        dictionaryRequest?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(dictionaryLifetime.Token);
        dictionaryRequest = request;
        loadingDictionaryLanguages = [];
        bool wasHidden = !DictionaryPanel.IsVisible;
        if (wasHidden)
        {
            DictionaryPanel.Opacity = 0;
            DictionaryPanel.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(8px) scale(0.98)");
        }
        DictionaryPanel.IsVisible = true;
        if (wasHidden)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (DictionaryPanel.IsVisible)
                {
                    DictionaryPanel.Opacity = 1;
                    DictionaryPanel.RenderTransform = Avalonia.Media.Transformation.TransformOperations.Parse("translateY(0px) scale(1)");
                }
            }, Avalonia.Threading.DispatcherPriority.Render);
        }
        QueueShortcutHints();
        PositionDictionaryPanel();
        DictionaryEntries.Children.Clear();
        DictionaryEntryScroll.Offset = default;
        SetDictionaryStatus(null);
        var preferred = SelectedDictionaryLanguage;
        using var trace = App.Log.Begin("词典", "查询", $"工程 {session?.DiagnosticId} · 第 {CurrentPage + 1} 页 · {preferred}");
        try
        {
            string query = (await querySource(preferred, request.Token)).Trim();
            request.Token.ThrowIfCancellationRequested();
            if (query.Length == 0)
            {
                trace.Complete("未取得文字");
                SetDictionaryStatus(Ui.Text("没有读到选区文字，可以手动输入单词。"));
                DictionaryQuery.Focus();
                return;
            }
            if (query.Length > DictionaryQuery.MaxLength)
            {
                trace.Warn("选区文字超过查词长度上限");
                SetDictionaryStatus(Ui.Text("选区文字太长，请缩小选区或输入要查的短语。"));
                return;
            }

            DictionaryQuery.Text = query;
            IReadOnlyList<DictionaryLanguage> languages = preferred == DictionaryLanguage.Auto
                ? DictionaryLookup.DetectLanguages(query) : [preferred];
            if (languages.Count == 0)
            {
                trace.Complete("未匹配词典语言");
                SetDictionaryStatus(Ui.Text("请输入中文、日文、韩文或英文单词。"));
                return;
            }

            loadingDictionaryLanguages = languages;
            SetDictionaryStatus(Ui.Text("正在查词…"), busy: true);
            var packs = await Task.WhenAll(languages.Select(language => ReadDictionaryPack(language, request.Token)));
            request.Token.ThrowIfCancellationRequested();
            var databases = packs.Where(pack => pack.Path is not null).ToDictionary(pack => pack.Language, pack => pack.Path!);
            var entries = await DictionaryLookup.LookupAsync(databases, query, preferred, request.Token);
            request.Token.ThrowIfCancellationRequested();

            foreach (DictionaryEntry entry in entries)
                DictionaryEntries.Children.Add(CreateDictionaryEntry(entry));
            var failed = packs.Where(pack => pack.Error is not null).ToArray();
            if (failed.Length > 0)
                trace.Warn($"词库准备失败 {failed.Length} 个 · 命中 {entries.Count} 条");
            else
                trace.Complete($"命中 {entries.Count} 条");
            string? status = failed.Length > 0
                ? Ui.Format($"{string.Join("、", failed.Select(pack => DictionaryLanguageLabel(pack.Language)))}词库准备失败。点击「查找」重试。")
                : entries.Count == 0 ? Ui.Text("未找到词条。可修改选中的文字或切换查词语言。") : null;
            SetDictionaryStatus(status, details: failed.Length > 0 ? string.Join(Environment.NewLine, failed.Select(pack => pack.Error)) : null);
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(dictionaryRequest, request))
                SetDictionaryStatus(null);
        }
        catch (Exception error)
        {
            trace.Fail(error);
            if (!request.IsCancellationRequested)
                SetDictionaryStatus(Ui.Text("查词失败。点击「查找」重试。"), details: error.Message);
        }
        finally
        {
            if (ReferenceEquals(dictionaryRequest, request))
            {
                dictionaryRequest = null;
                loadingDictionaryLanguages = [];
            }
        }
    }

    private async Task<DictionaryPack> ReadDictionaryPack(DictionaryLanguage language, CancellationToken token)
    {
        try
        {
            if (!dictionaryPacks.TryGetValue(language, out var task) || task.IsFaulted || task.IsCanceled)
            {
                var provider = new LexiconPackProvider(InstalledFiles.ResourceDirectory("dictionaries"));
                var progress = new Progress<string>(stage =>
                {
                    if (DictionaryPanel.IsVisible && loadingDictionaryLanguages.Contains(language) && !closing)
                        SetDictionaryStatus(stage, busy: true);
                });
                dictionaryPacks[language] = task = provider.EnsureAsync(language, progress, dictionaryLifetime.Token);
            }

            return new DictionaryPack(language, await task.WaitAsync(token), null);
        }
        catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
        {
            return new DictionaryPack(language, null, error.Message);
        }
    }

    private void SetDictionaryStatus(string? message, bool busy = false, string? details = null)
    {
        DictionaryProgress.IsVisible = busy;
        DictionaryStatus.Text = message;
        DictionaryStatus.IsVisible = !string.IsNullOrWhiteSpace(message);
        ToolTip.SetTip(DictionaryStatus, details);
    }

    private static Border CreateDictionaryEntry(DictionaryEntry entry)
    {
        var title = new SelectableTextBlock { Text = entry.Headword, FontSize = 16, FontWeight = FontWeight.SemiBold };
        var meta = new List<string> { DictionaryLanguageLabel(entry.Language) };
        if (!string.IsNullOrWhiteSpace(entry.Reading) && !entry.Reading.Equals(entry.Headword, StringComparison.Ordinal))
            meta.Add(entry.Reading);
        if (entry.IsAlternateForm)
            meta.Add(Ui.Text("词形匹配"));

        string meaningLabel = entry.MeaningLanguage switch
        {
            "zh" => Ui.Text("中文释义"),
            "ja" => Ui.Text("日文释义"),
            "ko" => Ui.Text("韩文释义"),
            "en" => Ui.Text("英文释义"),
            _ => Ui.Text("释义")
        };
        string source = string.IsNullOrWhiteSpace(entry.License) ? entry.Source : $"{entry.Source} · {entry.License}";
        return new Border
        {
            Classes = { "outlineReadings" }, Padding = new Thickness(9, 7),
            Child = new StackPanel
            {
                Spacing = 3,
                Children =
                {
                    title,
                    new TextBlock { Text = string.Join(" · ", meta), Foreground = MutedText, FontSize = 11, TextWrapping = TextWrapping.Wrap },
                    new SelectableTextBlock { Text = entry.Meaning, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 19 },
                    new TextBlock { Text = $"{meaningLabel} · {source}", Foreground = MutedText, FontSize = 10,
                        TextWrapping = TextWrapping.Wrap }
                }
            }
        };
    }

    private static string DictionaryLanguageLabel(DictionaryLanguage language) => language switch
    {
        DictionaryLanguage.Chinese => Ui.Text("中文"),
        DictionaryLanguage.Japanese => Ui.Text("日文"),
        DictionaryLanguage.Korean => Ui.Text("韩文"),
        DictionaryLanguage.English => Ui.Text("英文"),
        _ => Ui.Text("自动")
    };

    private async void DictionarySearchClicked(object? sender, RoutedEventArgs e) => await LookupTypedDictionaryQuery();

    private async void DictionaryQueryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DismissDictionary();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LookupTypedDictionaryQuery();
        }
    }

    private Task LookupTypedDictionaryQuery()
    {
        string query = DictionaryQuery.Text ?? string.Empty;
        return LookupDictionary((_, _) => Task.FromResult(query));
    }

    private void CloseDictionaryClicked(object? sender, RoutedEventArgs e) => DismissDictionary();

    private void DismissDictionary()
    {
        if (!DictionaryPanel.IsVisible)
            return;
        dictionaryRequest?.Cancel();
        dictionaryRequest = null;
        loadingDictionaryLanguages = [];
        dictionarySelection = null;
        dictionaryDragStart = null;
        dictionaryMovedTo = null;
        DictionaryPanel.IsVisible = false;
        PageCanvas.ShowLookupSelection(null);
        QueueShortcutHints();
    }

    private void DictionaryBoundsChanged(object? sender, SizeChangedEventArgs e) => PositionDictionaryPanel();

    private void PositionDictionaryPanel()
    {
        if (!DictionaryPanel.IsVisible || DictionaryLayer.Bounds.Width == 0)
            return;
        double width = DictionaryPanel.Width;
        double height = DictionaryPanel.Bounds.Height > 0 ? DictionaryPanel.Bounds.Height : 138;
        Point position = new(88, 16);
        if (dictionaryMovedTo is { } moved)
            position = moved;
        else if (dictionarySelection is { } area &&
            PageCanvas.TranslatePoint(new Point(area.X * PageCanvas.Bounds.Width, area.Y * PageCanvas.Bounds.Height), DictionaryLayer) is { } top &&
            PageCanvas.TranslatePoint(new Point(area.Right * PageCanvas.Bounds.Width, area.Bottom * PageCanvas.Bounds.Height), DictionaryLayer) is { } bottom)
        {
            const double gap = 10;
            double x = bottom.X + gap + width <= DictionaryLayer.Bounds.Width ? bottom.X + gap : top.X - width - gap;
            double y = bottom.Y + gap + height <= DictionaryLayer.Bounds.Height ? bottom.Y + gap : top.Y - height - gap;
            if (x < gap || y < gap)
                position = new Point(x < gap ? top.X : x, y < gap ? top.Y : y);
            else
                position = new Point(x, y);
        }

        Canvas.SetLeft(DictionaryPanel, Math.Clamp(position.X, 8, Math.Max(8, DictionaryLayer.Bounds.Width - width - 8)));
        Canvas.SetTop(DictionaryPanel, Math.Clamp(position.Y, 8, Math.Max(8, DictionaryLayer.Bounds.Height - height - 8)));
    }

    private void DictionaryHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
            return;
        dictionaryDragStart = e.GetPosition(DictionaryLayer);
        dictionaryDragOrigin = new Point(Canvas.GetLeft(DictionaryPanel), Canvas.GetTop(DictionaryPanel));
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void DictionaryHeaderMoved(object? sender, PointerEventArgs e)
    {
        if (dictionaryDragStart is not { } start)
            return;
        dictionaryMovedTo = dictionaryDragOrigin + (e.GetPosition(DictionaryLayer) - start);
        PositionDictionaryPanel();
        e.Handled = true;
    }

    private void DictionaryHeaderReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (dictionaryDragStart is null)
            return;
        dictionaryDragStart = null;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void DictionaryHeaderCaptureLost(object? sender, PointerCaptureLostEventArgs e) => dictionaryDragStart = null;

    private async Task StopDictionary()
    {
        await dictionaryLifetime.CancelAsync();
        try { await Task.WhenAll(dictionaryPacks.Values); }
        catch (Exception) { }
        dictionaryLifetime.Dispose();
    }

    private sealed record DictionaryPack(DictionaryLanguage Language, string? Path, string? Error);
}
