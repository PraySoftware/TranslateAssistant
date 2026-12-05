namespace TranslateAssistant.Core.Projects;

public sealed class GitProjectImport : IDisposable
{
    private readonly GitProjectRepository repository;
    private readonly GitProjectHeader header;
    private readonly GitSyncLink link;
    private readonly Dictionary<string, byte[]> files;

    private GitProjectImport(GitProjectRepository repository, GitProjectHeader header, GitSyncLink link,
        Dictionary<string, byte[]> files)
    {
        this.repository = repository;
        this.header = header;
        this.link = link;
        this.files = files;
    }

    public string? PdfUrl => header.PdfUrl;
    public int PageCount => header.PageCount;
    public string SuggestedName
    {
        get
        {
            string name = PdfUrl is null ? "" : Path.GetFileName(new Uri(PdfUrl).AbsolutePath);
            name = Uri.UnescapeDataString(name);
            return name.Length is > 0 and <= 120 && Path.GetExtension(name).Equals(".pdf", StringComparison.OrdinalIgnoreCase) &&
                name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('\\') ? name : "Git 文档.pdf";
        }
    }

    public static async Task<GitProjectImport> ReadAsync(string remote, string branch, CancellationToken token = default)
    {
        GitProjectSync.CheckRemote(remote);
        var repository = await GitProjectRepository.OpenAsync(null, branch, token).ConfigureAwait(false);
        try
        {
            string head = (await repository.FetchAsync(remote, branch, required: true, token).ConfigureAwait(false))!;
            Dictionary<string, byte[]> files = await repository.ReadTreeAsync(head, token).ConfigureAwait(false);
            if (!files.TryGetValue("project.json", out byte[]? manifest))
                throw new InvalidDataException("此 Git 分支没有 TranslateAssistant 工程清单。");
            GitProjectHeader header = GitProjectFormat.ReadHeader(manifest);
            GitProjectFormat.Read(files, ProjectState.Create("Git PDF"), header);
            await repository.AdvanceHeadAsync(head, null, token).ConfigureAwait(false);
            return new(repository, header, new(remote, branch, head), files);
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    public Task<DocumentSession> OpenAsync(Stream pdf, string name, CancellationToken token = default) =>
        OpenPdfAsync((output, ct) => pdf.CopyToAsync(output, ct), name, token);

    public Task<DocumentSession> DownloadAndOpenAsync(CancellationToken token = default) =>
        DownloadAndOpenAsync(GitPdfSource.Client, token);

    internal Task<DocumentSession> DownloadAndOpenAsync(HttpClient client, CancellationToken token)
    {
        if (PdfUrl is not { } url)
            throw new InvalidOperationException("此 Git 工程未附加 PDF 下载地址。");
        return OpenPdfAsync((output, ct) => GitPdfSource.DownloadAsync(client, url, output, ct), SuggestedName, token);
    }

    private async Task<DocumentSession> OpenPdfAsync(Func<Stream, CancellationToken, Task> copyPdf, string name,
        CancellationToken token)
    {
        var session = await DocumentSession.ImportPdfAsync(copyPdf, name, header.PdfSha256, token).ConfigureAwait(false);
        try
        {
            if (session.Document.PageCount != header.PageCount)
                throw new InvalidDataException("PDF 页数与 Git 工程不一致。");
            session.ApplyGitImport(files, header, link);
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    public async Task InstallHistoryAsync(DocumentSession project, CancellationToken token = default)
    {
        if (project.ProjectPath is not { } path || project.State.GitSync != link)
            throw new InvalidOperationException("请先保存从 Git 导入的工程。");
        using var local = await GitProjectRepository.OpenAsync(path + ".git", link.Branch, token).ConfigureAwait(false);
        if (await local.ReadTipAsync("HEAD", token).ConfigureAwait(false) is not null)
            throw new InvalidOperationException("目标路径已有本地 Git 历史。请选择新路径。");
        string tip = (await local.FetchAsync(repository.PathForLocalHistory, link.Branch, required: true, token).ConfigureAwait(false))!;
        await local.AdvanceHeadAsync(tip, null, token).ConfigureAwait(false);
    }

    public void Dispose() => repository.Dispose();
}
