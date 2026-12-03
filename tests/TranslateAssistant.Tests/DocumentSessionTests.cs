using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class DocumentSessionTests
{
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
