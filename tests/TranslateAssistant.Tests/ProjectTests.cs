using System.IO.Compression;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class ProjectTests
{
    [Fact]
    public async Task PageReviewCountsFollowTheOutlineAndConfirmedEdits()
    {
        using var files = new TestFiles();
        using var source = File.OpenRead(files.WritePdf(pageCount: 3));
        using var session = await DocumentSession.ImportAsync(source, "review.pdf");
        OcrLine opening = Line("这是一个跨页的", .88);
        OcrLine continuation = Line("中文句子。另一个句子。", .14);
        session.TryApplyOcr(0, [opening], isSelection: false, default);
        session.TryApplyOcr(1, [continuation], isSelection: false, default);
        session.TryApplySurya(0, [opening with { Text = "这是一个跨天的", Engine = OcrEngine.Surya }], null, default);
        session.TryApplySurya(1, [continuation with { Engine = OcrEngine.Surya }], null, default);
        session.SetAnnotations(0, new([new(Guid.NewGuid(), new(.2, .3), "笔记")],
            [new(Guid.NewGuid(), [new(.1, .2), new(.3, .4)])]));

        Assert.Equal(new PageReviewSummary(true, 1, 0, 1, 1, 1), session.GetPageReviewSummaries()[0]);
        Assert.Equal(new PageReviewSummary(true, 0, 1, 1, 0, 0), session.GetPageReviewSummaries()[1]);
        Assert.Equal(default, session.GetPageReviewSummaries()[2]);

        var outline = session.CreateSentenceOutline();
        SentenceOutlineEntry first = Assert.Single(outline.GetPage(0));
        Assert.Equal(2, first.Locations.Count);
        session.ConfirmSentenceOriginal(first, first.Text);
        session.ConfirmSentenceTranslation(first, "A sentence spanning two pages.");
        session.SetSentenceDeleted(Assert.Single(outline.GetPage(1)), true);
        Assert.Equal(new PageReviewSummary(true, 0, 0, 0, 1, 1), session.GetPageReviewSummaries()[0]);
        Assert.Equal(new PageReviewSummary(true, 0, 0, 0, 0, 0), session.GetPageReviewSummaries()[1]);

        static OcrLine Line(string text, double y) => new(text, PageQuad.FromRect(new PageRect(.1, y, .65, .04)), .99, []);
    }

    [Fact]
    public async Task PortableProjectRestoresExactPdfAndEditableDataAfterOriginalIsDeleted()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        byte[] originalBytes = await File.ReadAllBytesAsync(original);
        string target = files.PathFor("标注.taproj");
        string moved = files.PathFor("moved.taproj");
        var line = new OcrLine("框选结果。", PageQuad.FromRect(new PageRect(.1, .2, .3, .08)), .94, []);
        var state = ProjectState.Create("扫描件.pdf") with { Dpi = 600, Zoom = 1.5, FitToWindow = false };
        state.Ocr[0] = PageOcr.Empty.WithSelection([line]);
        var text = new TextAnnotation(Guid.NewGuid(), new PagePoint(.2, .4), new string('字', 3000));
        var ink = new InkAnnotation(Guid.NewGuid(), [new PagePoint(.1, .1), new PagePoint(.3, .2)], .009);
        state.Annotations[0] = new PageAnnotations([text], [ink]);

        await ProjectArchive.SaveAsync(target, original, state);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(original));
        using (ZipArchive archive = ZipFile.OpenRead(target))
        {
            var data = archive.GetEntry("project.json")!;
            Assert.True(data.CompressedLength < data.Length / 2);
        }

        File.Move(target, moved);
        File.Delete(original);
        using var restored = await ProjectArchive.OpenAsync(moved);
        using var pdf = PdfDocument.Open(restored.PdfPath);
        Assert.Equal(1, pdf.PageCount);
        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(restored.PdfPath));
        Assert.Equal("扫描件.pdf", restored.State.OriginalName);
        Assert.Equal(1.5, restored.State.Zoom);
        Assert.False(restored.State.FitToWindow);
        Assert.Equal(600, restored.State.Dpi);
        Assert.Equal(text, Assert.Single(restored.State.Annotations[0].Text));
        Assert.Equal(ink.Points, Assert.Single(restored.State.Annotations[0].Ink).Points);
        Assert.Equal(ink.Width, Assert.Single(restored.State.Annotations[0].Ink).Width);
        Assert.Equal("框选结果。", SentenceMap.Create(restored.State.Ocr[0].VisibleLines()).Find(new PagePoint(.2, .24))!.Text);
    }

    [Fact]
    public async Task SavingStoresThePdfInsteadOfRecompressingIt()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        string target = files.PathFor("stored.taproj");
        var reports = new List<double>();

        await ProjectArchive.SaveAsync(target, original, ProjectState.Create("scan.pdf"),
            progress: new InlineProgress(reports.Add));

        using var archive = ZipFile.OpenRead(target);
        ZipArchiveEntry pdf = archive.GetEntry("document.pdf")!;
        Assert.Equal(pdf.Length, pdf.CompressedLength);
        Assert.NotEmpty(reports);
        Assert.All(reports, value => Assert.InRange(value, 0, 1));
        Assert.Equal(1, reports[^1]);
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task FailedSaveLeavesThePreviousArchiveReadable()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        string target = files.PathFor("document.taproj");
        await ProjectArchive.SaveAsync(target, original, ProjectState.Create("original.pdf"));
        byte[] previous = await File.ReadAllBytesAsync(target);

        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            ProjectArchive.SaveAsync(target, files.PathFor("missing.pdf"), ProjectState.Create("different.pdf")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProjectArchive.SaveAsync(target, original, ProjectState.Create("different.pdf"), new CancellationToken(true)));
        Assert.Equal(previous, await File.ReadAllBytesAsync(target));
        using var restored = await ProjectArchive.OpenAsync(target);
        Assert.Equal("original.pdf", restored.State.OriginalName);
    }

    [Fact]
    public async Task ArchiveCannotReplaceItsInputPdf()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        byte[] previous = await File.ReadAllBytesAsync(original);
        await Assert.ThrowsAsync<ArgumentException>(() => ProjectArchive.SaveAsync(original, original, ProjectState.Create("input.pdf")));
        Assert.Equal(previous, await File.ReadAllBytesAsync(original));
    }
}
