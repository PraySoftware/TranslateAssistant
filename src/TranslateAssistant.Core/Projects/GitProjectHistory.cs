using System.Globalization;

namespace TranslateAssistant.Core.Projects;

public sealed record GitProjectCommit(string Id, string Graph, string Subject, string Author, DateTimeOffset Time, string Refs);
public sealed record GitProjectChange(string Path, string Status);
public sealed record GitProjectBranchView(IReadOnlyList<GitProjectCommit> Commits, IReadOnlyList<GitProjectChange> LocalChanges);

public sealed class GitProjectHistory : IDisposable
{
    private const int DiffLimit = 160_000;
    private readonly DirectoryInfo directory;
    private readonly string gitDirectory;
    private readonly string workTree;
    private readonly string remote;
    private readonly GitSyncLink? lastSync;
    private readonly GitProjectHeader header;
    private string? localBase;
    private HashSet<string> loadedCommitIds = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Branches { get; private set; } = [];

    private GitProjectHistory(string remote, ProjectState local, GitProjectHeader header)
    {
        this.remote = remote;
        this.header = header;
        lastSync = local.GitSync;
        directory = Directory.CreateTempSubdirectory("translate-assistant-history-");
        gitDirectory = Path.Combine(directory.FullName, "git");
        workTree = Directory.CreateDirectory(Path.Combine(directory.FullName, "work")).FullName;
    }

    internal static async Task<GitProjectHistory> OpenAsync(string remote, ProjectState local, GitProjectHeader header, CancellationToken token)
    {
        GitProjectSync.CheckRemote(remote);
        var history = new GitProjectHistory(remote, local, header);
        try
        {
            await history.Run(["init", "--bare", history.gitDirectory], token).ConfigureAwait(false);
            string heads = await history.Run(["ls-remote", "--heads", "--", remote], token, 65_536).ConfigureAwait(false);
            history.Branches = heads.Split('\n').Select(line => line.Split('\t'))
                .Where(fields => fields.Length == 2 && fields[1].TrimEnd('\r').StartsWith("refs/heads/", StringComparison.Ordinal))
                .Select(fields => fields[1].TrimEnd('\r')[11..]).Where(branch => GitProjectSync.BranchPattern().IsMatch(branch)).Take(200).ToArray();
            foreach (var (name, bytes) in GitProjectFormat.Write(local, header))
            {
                string path = Path.Combine(history.workTree, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes, token).ConfigureAwait(false);
            }
            await history.Work(["add", "--force", "--all", "--", "."], token).ConfigureAwait(false);
            return history;
        }
        catch
        {
            history.Dispose();
            throw;
        }
    }

    public async Task<GitProjectBranchView> BrowseBranchAsync(string branch, CancellationToken token = default)
    {
        if (!GitProjectSync.BranchPattern().IsMatch(branch))
            throw new ArgumentException("请输入有效的工程分支名。");
        string? branchTip = null;
        string? baseline = null;
        List<GitProjectCommit> commits = [];
        if (Branches.Contains(branch, StringComparer.Ordinal))
        {
            await Bare(["fetch", "--no-tags", "--", remote, "refs/heads/" + branch], token).ConfigureAwait(false);
            branchTip = (await Bare(["rev-parse", "FETCH_HEAD"], token).ConfigureAwait(false)).Trim();
            string paths = await Bare(["ls-tree", "--name-only", "-rz", branchTip], token, 4_000_000).ConfigureAwait(false);
            if (paths.Split('\0', StringSplitOptions.RemoveEmptyEntries).Any(path => !GitProjectSync.ProjectPathPattern().IsMatch(path)))
                throw new InvalidDataException("请选择用于 PDF 工程同步的分支。");

            string manifest = await Bare(["show", $"{branchTip}:project.json"], token, 32_768).ConfigureAwait(false);
            GitProjectFormat.VerifyHeader(System.Text.Encoding.UTF8.GetBytes(manifest), header);
            const string delimiters = "--format=%x1e%H%x1f%an%x1f%aI%x1f%D%x1f%s";
            string log = await Bare(["log", "--graph", "--color=never", "--topo-order", "-n", "100", delimiters, branchTip],
                token, 400_000).ConfigureAwait(false);
            var graph = new List<string>();
            foreach (string line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                int start = line.IndexOf('\u001e');
                if (start < 0)
                {
                    if (graph.Count < 6 && line.All(c => "| /\\_*.-".Contains(c)))
                        graph.Add(line.TrimEnd());
                    continue;
                }
                string[] fields = line[(start + 1)..].Split('\u001f', 5);
                if (fields.Length != 5 || !GitProjectSync.CommitPattern().IsMatch(fields[0]) ||
                    !DateTimeOffset.TryParse(fields[2], CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    continue;
                graph.Add(line[..start].TrimEnd());
                commits.Add(new(fields[0], string.Join('\n', graph), fields[4].TrimEnd('\r'), fields[1], date,
                    commits.Count == 0 ? branch : fields[3]));
                graph.Clear();
            }
            if (lastSync is { BaseCommit: { } synced } && lastSync.Remote == remote && lastSync.Branch == branch &&
                GitProjectSync.CommitPattern().IsMatch(synced))
            {
                var ancestor = await GitProjectSync.RunGit(["--git-dir", gitDirectory, "merge-base", "--is-ancestor",
                    synced, branchTip], workTree, token, allowMissing: true).ConfigureAwait(false);
                if (ancestor.code != 0)
                    throw new InvalidOperationException("远程分支历史已变化，无法找到上次同步的基准。");
                baseline = synced;
            }
        }

        // For an unlinked clone, show the working project compared with the remote tip.
        baseline ??= branchTip;
        string[] revision = baseline is null ? [] : [baseline];
        string status = await Work(["diff", "--cached", "--name-status", "--no-renames", "-z", .. revision, "--"],
            token, 500_000).ConfigureAwait(false);
        localBase = baseline;
        loadedCommitIds = commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
        return new(commits, ReadChanges(status));
    }

    public async Task<IReadOnlyList<GitProjectChange>> ReadCommitChangesAsync(string commitId, CancellationToken token)
    {
        CheckCommit(commitId);
        string summary = await Bare(["show", "--format=", "--diff-merges=first-parent", "--name-status", "--no-renames",
            "-z", commitId, "--"], token, 500_000).ConfigureAwait(false);
        return ReadChanges(summary);
    }

    public Task<string> ReadCommitMessageAsync(string commitId, CancellationToken token)
    {
        CheckCommit(commitId);
        return Bare(["show", "--no-patch", "--format=%B", commitId, "--"], token, 16_000);
    }

    public Task<string> ReadDiffAsync(string? commitId, string path, CancellationToken token)
    {
        if (!GitProjectSync.ProjectPathPattern().IsMatch(path))
            throw new ArgumentException("该文件不属于可预览的工程数据。");
        if (commitId is not null)
        {
            CheckCommit(commitId);
            return Bare(["show", "--format=", "--diff-merges=first-parent", "--no-ext-diff", "--no-textconv",
                "--no-renames", "--color=never", commitId, "--", path], token, DiffLimit);
        }
        string[] revision = localBase is { } basis ? [basis] : [];
        return Work(["diff", "--cached", "--no-ext-diff", "--no-textconv", "--no-renames", "--color=never",
            .. revision, "--", path], token, DiffLimit);
    }

    private static IReadOnlyList<GitProjectChange> ReadChanges(string status)
    {
        var changes = new List<GitProjectChange>();
        string[] fields = status.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i + 1 < fields.Length && changes.Count < 500; i += 2)
            if (fields[i].Trim() is ("A" or "M" or "D" or "T") && GitProjectSync.ProjectPathPattern().IsMatch(fields[i + 1]))
                changes.Add(new(fields[i + 1], fields[i].Trim()));
        return changes;
    }

    private void CheckCommit(string id)
    {
        if (!loadedCommitIds.Contains(id))
            throw new ArgumentException("请选择当前分支中的提交。");
    }

    private async Task<string> Run(string[] args, CancellationToken token, int limit = int.MaxValue) =>
        (await GitProjectSync.RunGit(args, workTree, token, outputLimit: limit).ConfigureAwait(false)).output;

    private Task<string> Bare(string[] args, CancellationToken token, int limit = int.MaxValue) =>
        Run(["--git-dir", gitDirectory, .. args], token, limit);

    private Task<string> Work(string[] args, CancellationToken token, int limit = int.MaxValue) =>
        Run(["--git-dir", gitDirectory, "--work-tree", workTree, .. args], token, limit);

    public void Dispose() => ProjectArchive.DeleteTemporaryDirectory(directory);
}
