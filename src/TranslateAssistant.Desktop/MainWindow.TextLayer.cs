using Avalonia.Interactivity;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void ExtractTextLayerClicked(object? sender, RoutedEventArgs e)
    {
        if (session is not { } owner || runningOcr is not null || busyWithFile || closing)
            return;

        int first = CurrentPage;
        int[] pages = [.. Enumerable.Range(0, owner.Document.PageCount)
            .Where(page => !owner.State.Ocr.ContainsKey(page)).OrderBy(page => page == first ? -1 : page)];
        if (pages.Length == 0)
        {
            StatusText.Text = Ui.Text("所有页面均已有识别结果，无需提取文本层");
            return;
        }
        using var job = CancellationTokenSource.CreateLinkedTokenSource(owner.Lifetime, runtimeLifetime.Token);
        runningOcr = job;
        Guid operation = Guid.NewGuid();
        int extracted = 0, scanned = 0;
        OcrProgress.Maximum = pages.Length;
        OcrProgress.Value = 0;
        OcrProgress.IsIndeterminate = false;
        SetControls();
        using var trace = App.Log.Begin("PDF", "提取文本层");
        try
        {
            foreach (int page in pages)
            {
                job.Token.ThrowIfCancellationRequested();
                StatusText.Text = Ui.Format($"正在提取第 {page + 1} 页原生文字层…");
                var extraction = await Task.Run(() => PdfTextLayerExtractor.Extract(owner.Document.GetPageCharacters(page)), job.Token);
                if (!ReferenceEquals(session, owner))
                    break;
                job.Token.ThrowIfCancellationRequested();
                if (!extraction.Assessment.HasUsableText)
                    scanned++;
                else if (owner.TryApplyTextLayer(page, extraction.PageOcr, job.Token, operation))
                {
                    extracted++;
                    outlineDirty = true;
                    InvalidatePageNavigator();
                    RefreshOutlineDuringRecognition();
                    SetControls();
                }
                OcrProgress.Value++;
            }
            if (ReferenceEquals(session, owner))
                StatusText.Text = extracted == 0 ? Ui.Text("未检测到可用原生文字层，请使用文字识别") :
                    scanned == 0 ? Ui.Format($"已从原生文字层提取 {extracted} 页") :
                    Ui.Format($"已从原生文字层提取 {extracted} 页，{scanned} 页为扫描页需 OCR");
            trace.Complete($"提取 {extracted} 页 · 无可用文字层 {scanned} 页");
        }
        catch (OperationCanceledException)
        {
            trace.Cancel();
            if (ReferenceEquals(session, owner))
                StatusText.Text = Ui.Text("文本层提取已停止，已完成的结果已保留");
        }
        catch (Exception error)
        {
            trace.Fail(error);
            ocrDiagnostics.Write("PDF 文本层", error.ToString());
            if (ReferenceEquals(session, owner))
                StatusText.Text = Ui.Format($"文本层提取失败，请查看 OCR 日志。{error.Message}");
        }
        finally
        {
            if (ReferenceEquals(runningOcr, job))
                runningOcr = null;
            if (ReferenceEquals(session, owner) && !closing)
            {
                RefreshOutlineDuringRecognition();
                ListAnnotations(CurrentAnnotations);
            }
            SetControls();
        }
    }
}
