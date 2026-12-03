using System.IO.Compression;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class ProjectTests
{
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
