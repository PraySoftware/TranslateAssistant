using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class DocumentSessionTests
{
    [Fact]
    public async Task TextLayerExtractionIsUndoableAndDoesNotReplaceExistingEdits()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf(pageCount: 2));
        using var session = await DocumentSession.ImportAsync(input, "text.pdf");
        var line = new OcrLine("Native text", PageQuad.FromRect(new(.1, .1, .3, .1)), 1, []);
        var extracted = new PageOcr([line], []);
        Assert.False(session.TryApplyTextLayer(0, extracted, new CancellationToken(true), Guid.NewGuid()));
        Assert.False(session.CanUndo);
        Guid operation = Guid.NewGuid();
        Assert.True(session.TryApplyTextLayer(0, extracted, CancellationToken.None, operation));
        Assert.True(session.TryApplyTextLayer(1, extracted, CancellationToken.None, operation));
        Assert.Equal(extracted, session.State.Ocr[0]);
        Assert.True(session.IsDirty);
        Assert.False(session.TryApplyTextLayer(0, PageOcr.Empty, CancellationToken.None, Guid.NewGuid()));
        Assert.Equal(extracted, session.State.Ocr[0]);
        Assert.Equal(ProjectUndoKind.Ocr, session.UndoLastChange());
        Assert.Empty(session.State.Ocr);
        Assert.False(session.CanUndo);

        session.TryApplyOcr(0, [line with { IsManual = true }], true, CancellationToken.None);
        var existing = session.State.Ocr[0];
        Assert.False(session.TryApplyTextLayer(0, extracted, CancellationToken.None, Guid.NewGuid()));
        Assert.Same(existing, session.State.Ocr[0]);
    }

    [Fact]
    public async Task ClosedDocumentRejectsLateOcrResults()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        using var input = File.OpenRead(original);
        using var session = await DocumentSession.ImportAsync(input, "扫描件.pdf");
        CancellationToken lifetime = session.Lifetime;
        session.Dispose();

        Assert.True(lifetime.IsCancellationRequested);
        Assert.False(session.TryApplyOcr(0, [], false, CancellationToken.None));
        Assert.Empty(session.State.Ocr);
    }

    [Fact]
    public async Task ImportCapturesThePdfThatWasActuallyViewed()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        byte[] bytes = await File.ReadAllBytesAsync(original);
        using var input = new MemoryStream(bytes);
        using var session = await DocumentSession.ImportAsync(input, "扫描件.pdf");
        File.WriteAllText(original, "Original location was replaced");

        string project = files.PathFor("portable.taproj");
        await session.SaveAsync(project);
        using var restored = await ProjectArchive.OpenAsync(project);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(restored.PdfPath));
    }

    [Fact]
    public async Task ZoomDoesNotRequireSavingButIsIncludedWhenTheProjectIsSaved()
    {
        using var files = new TestFiles();
        string original = files.WritePdf();
        string project = files.PathFor("reading.taproj");
        await ProjectArchive.SaveAsync(project, original, ProjectState.Create("scan.pdf"));
        using var session = await DocumentSession.OpenProjectAsync(project);

        session.SetView(0, 1.75, false, 300);
        Assert.False(session.IsDirty);

        await session.SaveAsync(project);
        using var restored = await ProjectArchive.OpenAsync(project);
        Assert.Equal(1.75, restored.State.Zoom);
        Assert.False(restored.State.FitToWindow);
    }

    [Fact]
    public void OffsetAndZoomStillMapTheSameScreenPositionToItsPageLocation()
    {
        var viewport = new PageViewport(new PageRect(-175, 40, 900, 1200));
        PagePoint page = viewport.ToPage(new PagePoint(50, 940));
        Assert.Equal(new PagePoint(.25, .75), page);
        Assert.Equal(new PagePoint(50, 940), viewport.ToScreen(page));
    }
}
