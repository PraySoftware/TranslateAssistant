using System.Net;
using TranslateAssistant.Core.Diagnostics;

namespace TranslateAssistant.Tests;

public sealed class ApplicationLogTests
{
    [Fact]
    public void OperationLinksStartProgressAndFailureWithoutWritingExceptionMessages()
    {
        using var files = new TestFiles();
        string directory = files.PathFor("logs");
        var log = new ApplicationLog(directory);
        using (var operation = log.Begin("AI", "辅助翻译", "工程 abc · 第 2 轮"))
        {
            operation.Note("正在请求");
            operation.Fail(new InvalidOperationException("private source text",
                new HttpRequestException("secret API key", null, HttpStatusCode.TooManyRequests)));
            operation.Complete();
        }

        var entries = new ApplicationLog(directory).Read().ToArray();
        Assert.Equal(["开始", "正在请求", "失败"], entries.Select(entry => entry.Result));
        Assert.Single(entries.Select(entry => entry.OperationId).Distinct());
        Assert.Single(entries.Select(entry => entry.Session).Distinct());
        Assert.Equal(LogLevel.Error, entries[^1].Level);
        Assert.Contains("HTTP 429", entries[^1].Error);
        Assert.NotNull(entries[^1].ElapsedMilliseconds);
        string saved = File.ReadAllText(Assert.Single(Directory.GetFiles(directory)));
        Assert.DoesNotContain("private source text", saved);
        Assert.DoesNotContain("secret API key", saved);
    }

    [Fact]
    public async Task RollingFilesAreBoundedAndIncompleteLinesDoNotHideOtherEvents()
    {
        using var files = new TestFiles();
        string directory = files.PathFor("logs");
        var log = new ApplicationLog(directory, maxFileBytes: 400, maxFiles: 3);
        await Parallel.ForEachAsync(Enumerable.Range(0, 40), async (number, _) =>
        {
            await Task.Yield();
            log.Write("工程", "保存工程", "完成", $"记录 {number}");
        });
        var paths = Directory.GetFiles(directory, "*.jsonl");
        Assert.Equal(3, paths.Length);
        Assert.Equal(3, log.Read().Count);
        File.AppendAllText(paths.Order(StringComparer.Ordinal).Last(), "{\"partial");
        Assert.Equal(3, log.Read().Count);
    }
}
