using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public class OcrDocumentComparisonTests
{
    [Fact]
    public async Task ReportsPaddlePreparationFailureWhileSuryaIsStillWorking()
    {
        var reported = new TaskCompletionSource<(OcrEngine Engine, string Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishSurya = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        var compare = OcrProcessor.CompareDocumentAsync([0],
            _ => Task.FromException<bool>(new IOException("Model download interrupted")),
            _ => finishSurya.Task, timeout.Token, (engine, error) => reported.SetResult((engine, error)));
        try
        {
            Assert.Equal((OcrEngine.Paddle, "Model download interrupted"), await reported.Task.WaitAsync(timeout.Token));
            Assert.False(compare.IsCompleted);
        }
        finally
        {
            finishSurya.TrySetResult(true);
            await compare;
        }

        Assert.Equal(("Model download interrupted", null), await compare);
    }

    [Fact]
    public async Task PaddleAdvancesBeforeSuryaFinishesTheCurrentPage()
    {
        var suryaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishSurya = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paddleAdvanced = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var paddlePages = new List<int>();
        var suryaPages = new List<int>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task compare = OcrProcessor.CompareDocumentAsync([2, 0, 1], RecognizePaddle, RecognizeSurya, timeout.Token);
        try
        {
            await paddleAdvanced.Task.WaitAsync(timeout.Token);
            Assert.Equal([2], suryaPages);
        }
        finally
        {
            finishSurya.TrySetResult();
            await compare;
        }

        Assert.Equal([2, 0, 1], paddlePages);
        Assert.Equal([2, 0, 1], suryaPages);

        async Task<bool> RecognizePaddle(int page)
        {
            paddlePages.Add(page);
            if (page == 0)
            {
                await suryaStarted.Task.WaitAsync(timeout.Token);
                paddleAdvanced.SetResult();
            }
            return true;
        }

        async Task<bool> RecognizeSurya(int page)
        {
            suryaPages.Add(page);
            if (page == 2)
            {
                suryaStarted.SetResult();
                await finishSurya.Task.WaitAsync(timeout.Token);
            }
            return true;
        }
    }
}
