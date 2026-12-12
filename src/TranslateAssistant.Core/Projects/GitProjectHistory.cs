using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace TranslateAssistant.Core.Projects;

public sealed record GitProjectCommit(string Id, string Graph, string Subject, string Author, DateTimeOffset Time, string Refs);
public sealed record GitProjectChange(string Path, string Status);
public sealed record GitProjectBranchView(IReadOnlyList<GitProjectCommit> Commits, IReadOnlyList<GitProjectChange> LocalChanges);

public sealed class GitProjectHistory : IDisposable
{
    private const int DiffLimit = 160_000;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> CacheLocks = new(StringComparer.OrdinalIgnoreCase);

    private readonly string gitDirectory;
    private readonly string scratchDirectory;
    private readonly string remote;
    private readonly bool isLocalRepository;
    private readonly GitSyncLink? lastSync;
    private readonly GitProjectHeader header;
    private readonly Dictionary<string, byte[]> localFiles;
    private readonly ConcurrentDictionary<string, Dictionary<string, byte[]>> treeCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (GitProjectBranchView View, string? Baseline)> branchViewCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IReadOnlyList<GitProjectChange>> commitChangesCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> commitMessageCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> diffCache = new(StringComparer.Ordinal);
    private DirectoryInfo? tempScratch;
    private string? localBase;
    private HashSet<string> loadedCommitIds = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Branches { get; private set; } = [];
    public bool UsedCache { get; private set; }
    public DateTimeOffset? LastFetchedAt { get; private set; }

    private GitProjectHistory(string remote, string gitDirectory, bool isLocalRepository,
        ProjectState local, GitProjectHeader header)
    {
        this.remote = remote;
        this.gitDirectory = gitDirectory;
        this.isLocalRepository = isLocalRepository;
        this.header = header;
        lastSync = local.GitSync;
        localFiles = GitProjectFormat.Write(local, header);
        scratchDirectory = isLocalRepository ? gitDirectory : Path.GetDirectoryName(gitDirectory)!;
    }

    internal static async Task<GitProjectHistory> OpenAsync(string remote, ProjectState local, GitProjectHeader header,
        CancellationToken token, bool refreshRemote = true)
    {
        GitProjectSync.CheckRemote(remote);
        bool localRepo = Path.IsPathFullyQualified(remote) && Directory.Exists(remote);
        string gitDir = localRepo ? remote : EnsureCacheDirectory(remote);
        var history = new GitProjectHistory(remote, gitDir, localRepo, local, header);
        try
        {
            if (localRepo)
            {
                history.Branches = await history.ReadLocalBranchesAsync(token).ConfigureAwait(false);
                history.UsedCache = false;
                history.LastFetchedAt = DateTimeOffset.Now;
                return history;
            }

            SemaphoreSlim gate = CacheLocks.GetOrAdd(gitDir, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool initialized = File.Exists(Path.Combine(gitDir, "HEAD"));
                if (!initialized)
                    await history.Run(["init", "--bare", "--object-format=sha1", gitDir], token).ConfigureAwait(false);

                string[] cachedBranches = initialized
                    ? await history.ReadLocalBranchesAsync(token).ConfigureAwait(false)
                    : [];
                history.LastFetchedAt = ReadFetchTimestamp(gitDir);

                if (!refreshRemote && cachedBranches.Length > 0)
                {
                    history.Branches = cachedBranches;
                    history.UsedCache = true;
                    return history;
                }

                string heads = await history.Run(["ls-remote", "--heads", "--", remote], token, 65_536).ConfigureAwait(false);
                history.Branches = heads.Split('\n').Select(line => line.Split('\t'))
                    .Where(fields => fields.Length == 2 && fields[1].TrimEnd('\r').StartsWith("refs/heads/", StringComparison.Ordinal))
                    .Select(fields => fields[1].TrimEnd('\r')[11..])
                    .Where(branch => GitProjectSync.BranchPattern().IsMatch(branch))
                    .Take(200)
                    .ToArray();
                history.UsedCache = false;
                history.LastFetchedAt = WriteFetchTimestamp(gitDir);
                return history;
            }
            finally
            {
                gate.Release();
            }
        }
        catch
        {
            history.Dispose();
            throw;
        }
    }

    public async Task<GitProjectBranchView> BrowseBranchAsync(string branch, CancellationToken token = default,
        bool refreshRemote = true)
    {
        if (!GitProjectSync.BranchPattern().IsMatch(branch))
            throw new ArgumentException("请输入有效的工程分支名。");

        if (!refreshRemote && branchViewCache.TryGetValue(branch, out var cached))
        {
            localBase = cached.Baseline;
            loadedCommitIds = cached.View.Commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
            return cached.View;
        }

        string? branchTip = null;
        string? baseline = null;
        List<GitProjectCommit> commits = [];

        if (Branches.Contains(branch, StringComparer.Ordinal))
        {
            string branchRef = "refs/heads/" + branch;
            if (isLocalRepository)
            {
                branchTip = await ResolveRefAsync(branchRef, token).ConfigureAwait(false);
            }
            else
            {
                SemaphoreSlim gate = CacheLocks.GetOrAdd(gitDirectory, _ => new SemaphoreSlim(1, 1));
                await gate.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    string? cachedTip = await ResolveRefAsync(branchRef, token).ConfigureAwait(false);
                    if (!refreshRemote && cachedTip is not null)
                    {
                        branchTip = cachedTip;
                        UsedCache = true;
                    }
                    else
                    {
                        await Bare(["fetch", "--no-tags", "--", remote, $"+{branchRef}:{branchRef}"], token).ConfigureAwait(false);
                        branchTip = await ResolveRefAsync(branchRef, token).ConfigureAwait(false)
                            ?? (await Bare(["rev-parse", "FETCH_HEAD"], token).ConfigureAwait(false)).Trim();
                        UsedCache = false;
                        LastFetchedAt = WriteFetchTimestamp(gitDirectory);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }

            if (branchTip is not null)
            {
                string paths = await Bare(["ls-tree", "--name-only", "-rz", branchTip], token, 4_000_000).ConfigureAwait(false);
                GitProjectSync.ValidateProjectTreePaths(paths.Split('\0', StringSplitOptions.RemoveEmptyEntries));

                string manifest = await Bare(["show", $"{branchTip}:project.json"], token, 32_768).ConfigureAwait(false);
                GitProjectFormat.VerifyHeader(Encoding.UTF8.GetBytes(manifest), header);

                const string delimiters = "--format=%x1e%H%x1f%an%x1f%aI%x1f%D%x1f%s";
                string log = await Bare(["log", "--graph", "--color=never", "--topo-order", "-n", "120", delimiters, branchTip],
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
                        synced, branchTip], scratchDirectory, token, allowMissing: true).ConfigureAwait(false);
                    if (ancestor.code != 0)
                        throw new InvalidOperationException("远程分支历史已变化，无法找到上次同步的基准。");
                    baseline = synced;
                }
            }
        }

        // For an unlinked clone, show the working project compared with the branch tip.
        baseline ??= branchTip;
        IReadOnlyList<GitProjectChange> localChanges = await ComputeLocalChangesAsync(baseline, token).ConfigureAwait(false);
        localBase = baseline;
        loadedCommitIds = commits.Select(commit => commit.Id).ToHashSet(StringComparer.Ordinal);
        var result = new GitProjectBranchView(commits, localChanges);
        branchViewCache[branch] = (result, baseline);
        return result;
    }

    public async Task<IReadOnlyList<GitProjectChange>> ReadCommitChangesAsync(string commitId, CancellationToken token)
    {
        CheckCommit(commitId);
        if (commitChangesCache.TryGetValue(commitId, out IReadOnlyList<GitProjectChange>? cached))
            return cached;
        string summary = await Bare(["show", "--format=", "--diff-merges=first-parent", "--name-status", "--no-renames",
            "-z", commitId, "--"], token, 500_000).ConfigureAwait(false);
        IReadOnlyList<GitProjectChange> changes = ReadChanges(summary);
        commitChangesCache[commitId] = changes;
        return changes;
    }

    public async Task<string> ReadCommitMessageAsync(string commitId, CancellationToken token)
    {
        CheckCommit(commitId);
        if (commitMessageCache.TryGetValue(commitId, out string? cached))
            return cached;
        string message = await Bare(["show", "--no-patch", "--format=%B", commitId, "--"], token, 16_000).ConfigureAwait(false);
        commitMessageCache[commitId] = message;
        return message;
    }

    public async Task<string> ReadDiffAsync(string? commitId, string path, CancellationToken token)
    {
        if (!GitProjectSync.ProjectPathPattern().IsMatch(path))
            throw new ArgumentException("该文件不属于可预览的工程数据。");

        if (path.EndsWith(".docx", StringComparison.Ordinal)) return string.Empty;
        string cacheKey = (commitId ?? $"local:{localBase ?? "empty"}") + ":" + path;
        if (diffCache.TryGetValue(cacheKey, out string? cached))
            return cached;

        string diff;
        if (commitId is not null)
        {
            CheckCommit(commitId);
            diff = await Bare(["show", "--format=", "--diff-merges=first-parent", "--no-ext-diff", "--no-textconv",
                "--no-renames", "--color=never", commitId, "--", path], token, DiffLimit).ConfigureAwait(false);
        }
        else
        {
            diff = await ComputeLocalFileDiffAsync(path, token).ConfigureAwait(false);
        }

        diffCache[cacheKey] = diff;
        return diff;
    }

    private async Task<IReadOnlyList<GitProjectChange>> ComputeLocalChangesAsync(string? baseline, CancellationToken token)
    {
        Dictionary<string, byte[]> baseFiles = baseline is null
            ? []
            : await ReadCommitTreeAsync(baseline, token).ConfigureAwait(false);

        var changes = new List<GitProjectChange>();
        foreach (string path in baseFiles.Keys.Union(localFiles.Keys).Order(StringComparer.Ordinal))
        {
            if (changes.Count >= 500)
                break;
            if (path == GitProjectFormat.ReadmePath)
                continue;
            bool inBase = baseFiles.TryGetValue(path, out byte[]? before);
            bool inLocal = localFiles.TryGetValue(path, out byte[]? after);
            if (!inBase && inLocal)
                changes.Add(new(path, "A"));
            else if (inBase && !inLocal)
                changes.Add(new(path, "D"));
            else if (inBase && inLocal && !SameContent(path, before!, after!))
                changes.Add(new(path, "M"));
        }
        return changes;
    }

    private async Task<string> ComputeLocalFileDiffAsync(string path, CancellationToken token)
    {
        Dictionary<string, byte[]> baseFiles = localBase is null
            ? []
            : await ReadCommitTreeAsync(localBase, token).ConfigureAwait(false);
        byte[] before = NormalizeLf(baseFiles.GetValueOrDefault(path) ?? []);
        byte[] after = NormalizeLf(localFiles.GetValueOrDefault(path) ?? []);
        if (before.AsSpan().SequenceEqual(after))
            return string.Empty;

        tempScratch ??= Directory.CreateTempSubdirectory("translate-assistant-diff-");
        string tokenId = Guid.NewGuid().ToString("N");
        string leftPath = Path.Combine(tempScratch.FullName, tokenId + "-a.json");
        string rightPath = Path.Combine(tempScratch.FullName, tokenId + "-b.json");
        try
        {
            await File.WriteAllBytesAsync(leftPath, before, token).ConfigureAwait(false);
            await File.WriteAllBytesAsync(rightPath, after, token).ConfigureAwait(false);
            var (_, output) = await GitProjectSync.RunGit(
                ["diff", "--no-index", "--no-ext-diff", "--no-textconv", "--color=never", "--", leftPath, rightPath],
                tempScratch.FullName, token, allowMissing: true, outputLimit: DiffLimit).ConfigureAwait(false);
            return output;
        }
        finally
        {
            TryDeleteFile(leftPath);
            TryDeleteFile(rightPath);
        }
    }

    // Git on Windows converts CRLF to LF on commit when core.autocrlf is enabled.
    private static bool SameContent(string path, byte[] a, byte[] b) =>
        a.AsSpan().SequenceEqual(b) ||
        !path.EndsWith(".docx", StringComparison.Ordinal) && NormalizeLf(a).AsSpan().SequenceEqual(NormalizeLf(b));

    private static byte[] NormalizeLf(byte[] bytes)
    {
        if (Array.IndexOf(bytes, (byte)'\r') < 0)
            return bytes;
        var output = new byte[bytes.Length];
        int count = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n')
                continue;
            output[count++] = bytes[i];
        }
        Array.Resize(ref output, count);
        return output;
    }

    private async Task<Dictionary<string, byte[]>> ReadCommitTreeAsync(string commitId, CancellationToken token)
    {
        if (treeCache.TryGetValue(commitId, out Dictionary<string, byte[]>? cached))
            return cached;

        // Read directly via git archive without copying the bare repository.
        string paths = await Bare(["ls-tree", "--name-only", "-rz", commitId], token, 4_000_000).ConfigureAwait(false);
        var expected = paths.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (expected.Count == 0)
            return treeCache[commitId] = [];

        using var process = GitProjectSync.Start(["--git-dir", gitDirectory, "archive", "--format=tar", commitId], scratchDirectory);
        using var stop = token.Register(() => GitProjectSync.Stop(process));
        Task<string> errors = process.StandardError.ReadToEndAsync(token);
        using var tar = new System.Formats.Tar.TarReader(process.StandardOutput.BaseStream);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken: token).ConfigureAwait(false) is { } entry)
            {
                if (entry.EntryType is System.Formats.Tar.TarEntryType.Directory or System.Formats.Tar.TarEntryType.GlobalExtendedAttributes)
                    continue;
                if (!expected.Contains(entry.Name) || entry.EntryType != System.Formats.Tar.TarEntryType.RegularFile || entry.DataStream is null)
                    continue;
                using var bytes = new MemoryStream((int)Math.Min(entry.Length, 32 * 1024 * 1024));
                await entry.DataStream.CopyToAsync(bytes, token).ConfigureAwait(false);
                files[entry.Name] = bytes.ToArray();
            }
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new IOException($"无法读取 Git 工程树。{(await errors).Trim()}");
            treeCache[commitId] = files;
            return files;
        }
        finally
        {
            GitProjectSync.Stop(process);
        }
    }

    private async Task<string[]> ReadLocalBranchesAsync(CancellationToken token)
    {
        string output = await Bare(["for-each-ref", "--format=%(refname:short)", "refs/heads"], token, 65_536).ConfigureAwait(false);
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(branch => GitProjectSync.BranchPattern().IsMatch(branch))
            .Take(200)
            .ToArray();
    }

    private async Task<string?> ResolveRefAsync(string reference, CancellationToken token)
    {
        var result = await GitProjectSync.RunGit(["--git-dir", gitDirectory, "rev-parse", "--verify", "--quiet", reference + "^{commit}"],
            scratchDirectory, token, allowMissing: true).ConfigureAwait(false);
        string tip = result.output.Trim();
        return result.code == 0 && GitProjectSync.CommitPattern().IsMatch(tip) ? tip : null;
    }

    private static string EnsureCacheDirectory(string remote)
    {
        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TranslateAssistant", "git-cache");
        Directory.CreateDirectory(root);
        string hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(remote.Trim())))[..24];
        string path = Path.Combine(root, hash + ".git");
        Directory.CreateDirectory(path);
        return path;
    }

    private static DateTimeOffset? ReadFetchTimestamp(string gitDir)
    {
        string stamp = Path.Combine(gitDir, ".taproj-fetched");
        try
        {
            if (File.Exists(stamp) &&
                DateTimeOffset.TryParse(File.ReadAllText(stamp).Trim(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
                return value;
        }
        catch (IOException) { }
        return null;
    }

    private static DateTimeOffset WriteFetchTimestamp(string gitDir)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        try { File.WriteAllText(Path.Combine(gitDir, ".taproj-fetched"), now.ToString("O", CultureInfo.InvariantCulture)); }
        catch (IOException) { }
        return now;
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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
    }

    private async Task<string> Run(string[] args, CancellationToken token, int limit = int.MaxValue) =>
        (await GitProjectSync.RunGit(args, scratchDirectory, token, outputLimit: limit).ConfigureAwait(false)).output;

    private Task<string> Bare(string[] args, CancellationToken token, int limit = int.MaxValue) =>
        Run(["--git-dir", gitDirectory, .. args], token, limit);

    public void Dispose()
    {
        if (tempScratch is { } dir)
            ProjectArchive.DeleteTemporaryDirectory(dir);
    }
}
