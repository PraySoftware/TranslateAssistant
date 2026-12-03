using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Projects;

public sealed class DocumentSession : IDisposable
{
    private readonly object gate = new();
    private readonly OpenedProject source;
    private readonly CancellationTokenSource lifetime = new();
    private long revision;
    private long savedRevision;
    private bool disposed;

    private DocumentSession(OpenedProject source, PdfDocument document, string? path)
    {
        this.source = source;
        Document = document;
        State = source.State;
        ProjectPath = path;
        Lifetime = lifetime.Token;
    }

    public PdfDocument Document { get; }
    public ProjectState State { get; private set; }
    public string? ProjectPath { get; private set; }
    public CancellationToken Lifetime { get; }
    public bool IsDirty => revision != savedRevision;

    public static async Task<DocumentSession> ImportAsync(Stream input, string name, CancellationToken token = default)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("translate-assistant-pdf-");
        string path = Path.Combine(directory.FullName, "document.pdf");
        try
        {
            await using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                await input.CopyToAsync(copy, token);
            return await LoadAsync(new OpenedProject(directory, path, ProjectState.Create(name)), null, token);
        }
        catch
        {
            ProjectArchive.DeleteTemporaryDirectory(directory);
            throw;
        }
    }

    public static async Task<DocumentSession> OpenProjectAsync(string path, CancellationToken token = default)
    {
        OpenedProject result = await ProjectArchive.OpenAsync(path, token);
        return await LoadAsync(result, path, token);
    }

    private static async Task<DocumentSession> LoadAsync(OpenedProject source, string? path, CancellationToken token)
    {
        PdfDocument? document = null;
        try
        {
            document = await Task.Run(() => PdfDocument.Open(source.PdfPath), token);
            token.ThrowIfCancellationRequested();
            source.State.Validate(document.PageCount);
            return new DocumentSession(source, document, path);
        }
        catch
        {
            document?.Dispose();
            source.Dispose();
            throw;
        }
    }

    public bool TryApplyOcr(int page, OcrLine[] lines, bool isSelection, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            if (isSelection && lines.Length == 0)
                return true;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            State.Ocr[page] = isSelection ? prior.WithSelection(lines) : prior with { Automatic = lines };
            revision++;
            return true;
        }
    }

    public void SetAnnotations(int page, PageAnnotations annotations)
    {
        lock (gate)
        {
            State.Annotations[page] = annotations;
            revision++;
        }
    }

    public void SetView(int page, double zoom, bool fit, int dpi)
    {
        lock (gate)
        {
            if (State.CurrentPage == page && State.Zoom == zoom && State.FitToWindow == fit && State.Dpi == dpi)
                return;
            if (ProjectPath is not null && State.Dpi != dpi)
                revision++;
            State = State with { CurrentPage = page, Zoom = zoom, FitToWindow = fit, Dpi = dpi };
        }
    }

    public async Task SaveAsync(string path, CancellationToken token = default)
    {
        ProjectState snapshot;
        long savingRevision;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
            savingRevision = revision;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, token);
        await ProjectArchive.SaveAsync(path, source.PdfPath, snapshot, cancellation.Token);
        lock (gate)
        {
            savedRevision = savingRevision;
            ProjectPath = path;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        lifetime.Cancel();
        Document.Dispose();
        source.Dispose();
        lifetime.Dispose();
    }
}
