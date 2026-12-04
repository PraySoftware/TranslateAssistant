using System.Security.Cryptography;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession
{
    private readonly SemaphoreSlim syncGate = new(1, 1);

    public async Task SyncGitAsync(string remote, string branch, bool push, CancellationToken token = default)
    {
        using var job = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
        if (!await syncGate.WaitAsync(0, job.Token).ConfigureAwait(false))
            throw new InvalidOperationException("正在同步此工程。");
        try
        {
            ProjectState local;
            long start;
            lock (gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                start = revision;
                local = State.Snapshot();
            }
            await using FileStream pdf = File.OpenRead(source.PdfPath);
            string digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(pdf, job.Token).ConfigureAwait(false));
            ProjectState result = await new GitProjectSync(remote, branch)
                .RunAsync(local, new(1, digest, Document.PageCount), push, job.Token).ConfigureAwait(false);
            lock (gate)
            {
                job.Token.ThrowIfCancellationRequested();
                if (revision != start)
                    throw new InvalidOperationException("工程在同步期间发生了变化，请重新同步。");
                State = result with { CurrentPage = State.CurrentPage, Zoom = State.Zoom, FitToWindow = State.FitToWindow, Dpi = State.Dpi };
                sentenceEditsByPage = null;
                regionOcrHistory.Clear();
                revision++;
            }
        }
        finally { syncGate.Release(); }
    }
}
