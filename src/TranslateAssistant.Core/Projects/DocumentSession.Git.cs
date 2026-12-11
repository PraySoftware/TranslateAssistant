using System.Security.Cryptography;

namespace TranslateAssistant.Core.Projects;

public enum GitLocalAction { Commit, CreateBranch, SwitchBranch, MergeBranch, RestoreCommit }
public sealed record GitLocalInfo(string RepositoryPath, string Branch);
public sealed record GitLocalResult(string Message, bool ProjectChanged);
public sealed record GitSyncResult(string? Commit, bool CreatedCommit, bool Pushed);

public sealed partial class DocumentSession
{
    private readonly SemaphoreSlim syncGate = new(1, 1);
    private string? gitPdfSha256;

    public Task<GitSyncResult> SyncGitAsync(string remote, string branch, bool push, CancellationToken token = default) =>
        SyncGitAsync(remote, branch, push, "Update TranslateAssistant project", token);

    public async Task<GitSyncResult> SyncGitAsync(string remote, string branch, bool push, string message, CancellationToken token = default)
    {
        GitProjectSync.CheckRemote(remote);
        message = GitProjectRepository.ValidateMessage(message);
        using var job = await EnterGitAsync(token).ConfigureAwait(false);
        try
        {
            var (local, start, path) = CaptureGitState();
            using var repository = await GitProjectRepository.OpenAsync(path, branch, job.Token).ConfigureAwait(false);
            GitProjectHeader header = await ReadGitHeader(job.Token).ConfigureAwait(false);
            var (result, previous, sync) = await new GitProjectSync(remote, branch)
                .RunAsync(repository, local, header, push, message, job.Token).ConfigureAwait(false);
            await ApplyGitChangeAsync(start, () => sync.Commit is { } commit && commit != previous
                ? repository.AdvanceHeadAsync(commit, previous, CancellationToken.None) : Task.CompletedTask,
                result, job.Token).ConfigureAwait(false);
            return sync;
        }
        finally { syncGate.Release(); }
    }

    public async Task<GitLocalInfo> GetLocalGitAsync(CancellationToken token)
    {
        using var job = await EnterGitAsync(token).ConfigureAwait(false);
        try
        {
            var (local, _, path) = CaptureGitState();
            using var repository = await GitProjectRepository.OpenAsync(RequireLocalPath(path),
                local.GitSync?.Branch ?? GitProjectRepository.DefaultBranch, job.Token).ConfigureAwait(false);
            return new(repository.PathForLocalHistory, await repository.ActiveBranchAsync(job.Token).ConfigureAwait(false));
        }
        finally { syncGate.Release(); }
    }

    public async Task<GitLocalResult> EditLocalGitAsync(GitLocalAction action, string value, CancellationToken token)
    {
        using var job = await EnterGitAsync(token).ConfigureAwait(false);
        try
        {
            var (local, start, path) = CaptureGitState();
            string location = RequireLocalPath(path);
            CancellationToken ct = job.Token;
            using var repository = await GitProjectRepository.OpenAsync(location,
                local.GitSync?.Branch ?? GitProjectRepository.DefaultBranch, ct).ConfigureAwait(false);
            string branch = await repository.ActiveBranchAsync(ct).ConfigureAwait(false);
            string? head = await repository.ReadTipAsync("HEAD", ct).ConfigureAwait(false);
            GitProjectHeader header = await ReadGitHeader(ct).ConfigureAwait(false);
            var files = GitProjectFormat.Write(local, header);
            if (head is not null)
            {
                var headFiles = await repository.ReadTreeAsync(head, ct).ConfigureAwait(false);
                ReadGitProject(headFiles, local, header);
                if (headFiles.TryGetValue(GitProjectFormat.ReadmePath, out byte[]? readme))
                    files[GitProjectFormat.ReadmePath] = readme;
            }
            string tree = await repository.WriteTreeAsync(files, ct).ConfigureAwait(false);
            bool dirty = head is null || tree != await repository.ReadTreeIdAsync(head, ct).ConfigureAwait(false);
            if (action == GitLocalAction.Commit)
            {
                string message = GitProjectRepository.ValidateMessage(value);
                if (!dirty)
                    return new("工程内容已提交。", false);
                string commit = await repository.CommitAsync(tree, head is null ? [] : [head], message, ct).ConfigureAwait(false);
                await ApplyGitChangeAsync(start, () => repository.AdvanceHeadAsync(commit, head, CancellationToken.None), null, ct).ConfigureAwait(false);
                return new($"已本地提交 {commit[..9]} · {branch}", false);
            }
            if (head is null)
                throw new InvalidOperationException("请先创建本地提交。");

            if (action == GitLocalAction.CreateBranch)
            {
                string created = GitProjectRepository.ValidateBranch(value);
                await ApplyGitChangeAsync(start, () => repository.CreateBranchAsync(created, head, CancellationToken.None), null, ct).ConfigureAwait(false);
                return new($"已从 {branch} 创建分支 {created}。", false);
            }
            if (action == GitLocalAction.RestoreCommit)
            {
                string target = GitProjectRepository.ValidateCommit(value);
                if (!await repository.IsAncestorAsync(target, head, ct).ConfigureAwait(false))
                    throw new InvalidOperationException("请选择当前分支历史中的提交。");
                string targetTree = await repository.ReadTreeIdAsync(target, ct).ConfigureAwait(false);
                if (tree == targetTree)
                    return new("当前工程已经是此版本。", false);
                ProjectState result = ReadGitProject(await repository.ReadTreeAsync(target, ct).ConfigureAwait(false), local, header);
                string parent = dirty ? await repository.CommitAsync(tree, [head], "回退前保存工程快照", ct).ConfigureAwait(false) : head;
                string restored = await repository.CommitAsync(targetTree, [parent], $"恢复工程至 {target[..9]}", ct).ConfigureAwait(false);
                await ApplyGitChangeAsync(start, () => repository.AdvanceHeadAsync(restored, head, CancellationToken.None), result, ct).ConfigureAwait(false);
                return new($"已恢复到 {target[..9]}，已保留原有提交。", true);
            }

            string other = GitProjectRepository.ValidateBranch(value);
            if (other == branch)
                return new($"当前分支为 {branch}。", false);
            if (dirty)
                throw new InvalidOperationException("请先提交当前分支的改动，再切换或合并分支。");
            string tip = await repository.ReadTipAsync("refs/heads/" + other, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("找不到选定的本地分支。");
            var incoming = await repository.ReadTreeAsync(tip, ct).ConfigureAwait(false);
            ProjectState selected = ReadGitProject(incoming, local, header);
            if (action == GitLocalAction.SwitchBranch)
            {
                await ApplyGitChangeAsync(start, () => repository.SwitchAsync(other, CancellationToken.None), selected, ct).ConfigureAwait(false);
                return new($"已切换至 {other}。", true);
            }
            if (action != GitLocalAction.MergeBranch)
                throw new ArgumentOutOfRangeException(nameof(action));
            if (await repository.IsAncestorAsync(tip, head, ct).ConfigureAwait(false))
                return new($"{branch} 已包含 {other} 的所有提交。", false);
            string basis = await repository.FindMergeBaseAsync(head, tip, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("两个分支没有共同的工程提交。");
            var baseline = await repository.ReadTreeAsync(basis, ct).ConfigureAwait(false);
            var merged = GitProjectFormat.Merge(baseline, files, incoming);
            ProjectState combined = ReadGitProject(merged, local, header);
            string commitId = (await repository.IntegrateAsync(head, tip, merged, $"合并 {other} 至 {branch}", ct).ConfigureAwait(false))!;
            await ApplyGitChangeAsync(start, () => repository.AdvanceHeadAsync(commitId, head, CancellationToken.None), combined, ct).ConfigureAwait(false);
            return new($"已将 {other} 合并到 {branch}。", true);

        }
        finally { syncGate.Release(); }
    }

    public void SetGitPdfUrl(string? value)
    {
        string? url = string.IsNullOrWhiteSpace(value) ? null : GitPdfSource.ValidateUrl(value.Trim()).AbsoluteUri;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (State.GitPdfUrl == url)
                return;
            string? prior = State.GitPdfUrl;
            RecordUndo(ProjectUndoKind.PdfLink, () => State = State with { GitPdfUrl = prior });
            State = State with { GitPdfUrl = url };
            revision++;
        }
    }

    public async Task<GitProjectHistory> OpenGitHistoryAsync(string remote, CancellationToken token, bool refreshRemote = true)
    {
        var (local, _, _) = CaptureGitState();
        GitProjectHeader header = await ReadGitHeader(token).ConfigureAwait(false);
        return await GitProjectHistory.OpenAsync(remote, local, header, token, refreshRemote).ConfigureAwait(false);
    }

    internal void ApplyGitImport(Dictionary<string, byte[]> files, GitProjectHeader header, GitSyncLink link)
    {
        lock (gate)
            ApplyGitState(GitProjectFormat.Read(files, State, header) with { GitSync = link });
    }

    internal async Task<GitProjectHeader> ReadGitHeader(CancellationToken token)
    {
        string? digest = Volatile.Read(ref gitPdfSha256);
        if (digest is null)
        {
            await using FileStream pdf = File.OpenRead(source.PdfPath);
            digest = Convert.ToHexStringLower(await SHA256.HashDataAsync(pdf, token).ConfigureAwait(false));
            Interlocked.CompareExchange(ref gitPdfSha256, digest, null);
        }
        return new(1, digest, Document.PageCount);
    }

    private async Task<CancellationTokenSource> EnterGitAsync(CancellationToken token)
    {
        var job = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
        try
        {
            if (!await syncGate.WaitAsync(0, job.Token).ConfigureAwait(false))
                throw new InvalidOperationException("此工程有 Git 操作正在进行。");
            return job;
        }
        catch { job.Dispose(); throw; }
    }

    private (ProjectState, long, string?) CaptureGitState()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return (State.Snapshot(), revision, ProjectPath is { } path ? path + ".git" : null);
        }
    }

    // Finish the ref change and document update on the same revision once the mutation has started.
    private Task ApplyGitChangeAsync(long start, Func<Task> change, ProjectState? result, CancellationToken token) =>
        Task.Run(() =>
        {
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                CheckGitRevision(start);
                change().GetAwaiter().GetResult();
                if (result is not null)
                    ApplyGitState(result);
            }
        }, token);

    private void CheckGitRevision(long start)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (revision != start)
            throw new InvalidOperationException("Git 操作期间工程发生了变化，请重新操作。");
    }

    private static string RequireLocalPath(string? path) =>
        path ?? throw new InvalidOperationException("请保存 .taproj 工程，Git 仓库会保存到同一目录。");

    private void ApplyGitState(ProjectState result)
    {
        State = result with { CurrentPage = State.CurrentPage, Zoom = State.Zoom, FitToWindow = State.FitToWindow, Dpi = State.Dpi };
        sentenceEditsByPage = null;
        undoHistory.Clear();
        revision++;
    }

    private static ProjectState ReadGitProject(Dictionary<string, byte[]> files, ProjectState local, GitProjectHeader header) =>
        GitProjectFormat.Read(files, local, header);
}
