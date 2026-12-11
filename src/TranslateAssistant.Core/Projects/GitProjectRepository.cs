using System.Diagnostics;
using System.Formats.Tar;

namespace TranslateAssistant.Core.Projects;

internal sealed class GitProjectRepository : IDisposable
{
    private const int MaximumFile = 32 * 1024 * 1024;
    private const long MaximumTree = 384 * 1024 * 1024;
    internal const string DefaultBranch = "translateassistant";
    private static readonly string EmptyObject = new('0', 40);

    private readonly DirectoryInfo scratch = Directory.CreateTempSubdirectory("translate-assistant-git-");
    private readonly FileStream? writeLock;
    private readonly string gitDirectory;

    private GitProjectRepository(string? path)
    {
        gitDirectory = path ?? Path.Combine(scratch.FullName, "repository.git");
        if (path is null)
            return;

        try
        {
            Directory.CreateDirectory(path);
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("本地 Git 工程目录不能是链接。");
            writeLock = new FileStream(Path.Combine(path, ".taproj-lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch
        {
            ProjectArchive.DeleteTemporaryDirectory(scratch);
            throw;
        }
    }

    internal string PathForLocalHistory => gitDirectory;

    internal static async Task<GitProjectRepository> OpenAsync(string? path, string branch, CancellationToken token)
    {
        ValidateBranch(branch);
        var repository = new GitProjectRepository(path);
        try
        {
            if (!File.Exists(Path.Combine(repository.gitDirectory, "HEAD")))
                await GitProjectSync.RunGit(["init", "--bare", "--object-format=sha1", "--initial-branch=" + branch,
                    repository.gitDirectory], repository.scratch.FullName, token);
            if ((await repository.RunAsync(["rev-parse", "--is-bare-repository"], token)).output.Trim() != "true")
                throw new InvalidDataException("工程旁的 Git 目录不是裸仓库。");
            return repository;
        }
        catch
        {
            repository.Dispose();
            throw;
        }
    }

    internal async Task<string> ActiveBranchAsync(CancellationToken token)
    {
        const string prefix = "refs/heads/";
        string reference = (await RunAsync(["symbolic-ref", "HEAD"], token)).output.Trim();
        if (!reference.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("本地 Git 工程的当前分支无效。");
        return ValidateBranch(reference[prefix.Length..]);
    }

    internal async Task<string?> ReadTipAsync(string reference, CancellationToken token)
    {
        var result = await RunAsync(["rev-parse", "--verify", "--quiet", reference + "^{commit}"], token, allowMissing: true);
        return result.code == 0 ? ValidateCommit(result.output.Trim()) : null;
    }

    internal async Task<string?> FetchAsync(string remote, string branch, bool required, CancellationToken token)
    {
        GitProjectSync.CheckRemote(remote);
        string reference = "refs/heads/" + ValidateBranch(branch);
        var probe = await RunAsync(["ls-remote", "--exit-code", "--refs", "--", remote, reference], token, allowMissing: true);
        if (probe.code != 0)
        {
            if (required)
                throw new InvalidOperationException("找不到远程分支，请检查分支名称。");
            return null;
        }
        await RunAsync(["fetch", "--no-tags", "--", remote, reference], token);
        return await ReadTipAsync("FETCH_HEAD", token) ?? throw new InvalidDataException("无法读取远程分支。");
    }

    internal async Task<bool> IsAncestorAsync(string older, string newer, CancellationToken token) =>
        (await RunAsync(["merge-base", "--is-ancestor", ValidateCommit(older), ValidateCommit(newer)], token, allowMissing: true)).code == 0;

    internal async Task<string?> FindMergeBaseAsync(string? left, string? right, CancellationToken token)
    {
        if (left is null || right is null)
            return null;
        var result = await RunAsync(["merge-base", ValidateCommit(left), ValidateCommit(right)], token, allowMissing: true);
        return result.code == 0 ? ValidateCommit(result.output.Trim()) : null;
    }

    internal async Task<string?> IntegrateAsync(string? head, string? tip, Dictionary<string, byte[]> files, string message, CancellationToken token)
    {
        string tree = await WriteTreeAsync(files, token);
        bool tipInHistory = tip is null || head is not null && await IsAncestorAsync(tip, head, token);
        if (tipInHistory && head is not null && tree == await ReadTreeIdAsync(head, token))
            return head;
        bool canFastForward = head is null || tip is not null && !tipInHistory && await IsAncestorAsync(head, tip, token);
        if (canFastForward && tip is not null && tree == await ReadTreeIdAsync(tip, token))
            return tip;

        List<string> parents = [];
        if (head is not null && !canFastForward)
            parents.Add(head);
        if (tip is not null && !tipInHistory)
            parents.Add(tip);
        return await CommitAsync(tree, parents, message, token);
    }

    internal async Task<string> CommitAsync(string tree, IReadOnlyList<string> parents, string message, CancellationToken token)
    {
        message = ValidateMessage(message);
        List<string> identity = [];
        if ((await RunAsync(["config", "--get", "user.name"], token, allowMissing: true)).code != 0)
            identity.AddRange(["-c", "user.name=TranslateAssistant"]);
        if ((await RunAsync(["config", "--get", "user.email"], token, allowMissing: true)).code != 0)
            identity.AddRange(["-c", "user.email=translateassistant@users.noreply.github.com"]);
        var result = await RunAsync([.. identity, "commit-tree", tree,
            .. parents.SelectMany(parent => new[] { "-p", ValidateCommit(parent) }), "-m", message], token);
        return ValidateCommit(result.output.Trim());
    }

    internal Task AdvanceHeadAsync(string commit, string? old, CancellationToken token) =>
        RunAsync(["update-ref", "HEAD", ValidateCommit(commit), old ?? EmptyObject], token);

    internal Task CreateBranchAsync(string branch, string commit, CancellationToken token) =>
        RunAsync(["update-ref", "refs/heads/" + ValidateBranch(branch), ValidateCommit(commit), EmptyObject], token);

    internal Task SwitchAsync(string branch, CancellationToken token) =>
        RunAsync(["symbolic-ref", "HEAD", "refs/heads/" + ValidateBranch(branch)], token);

    internal async Task<string> ReadTreeIdAsync(string commit, CancellationToken token) =>
        ValidateCommit((await RunAsync(["rev-parse", ValidateCommit(commit) + "^{tree}"], token)).output.Trim());

    internal async Task<string> WriteTreeAsync(Dictionary<string, byte[]> files, CancellationToken token)
    {
        string name = Guid.NewGuid().ToString("N");
        string work = Directory.CreateDirectory(Path.Combine(scratch.FullName, name)).FullName;
        string index = Path.Combine(scratch.FullName, name + ".index");
        long total = 0;
        foreach (var (path, bytes) in files)
        {
            if (!GitProjectSync.ProjectPathPattern().IsMatch(path) || bytes.Length > MaximumFile || (total += bytes.Length) > MaximumTree)
                throw new InvalidDataException("工程中有无效或过大的 Git 数据文件。");
            if (path == GitProjectFormat.ReadmePath)
                continue;
            string fullPath = Path.Combine(work, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, bytes, token);
        }
        await GitProjectSync.RunGit(["--git-dir", gitDirectory, "--work-tree", work, "add", "--force", "--all", "--", "."],
            work, token, indexPath: index);
        if (files.TryGetValue(GitProjectFormat.ReadmePath, out byte[]? readme))
        {
            // Preserve the README's exact bytes even when the user's Git configuration normalizes line endings.
            string path = Path.Combine(scratch.FullName, name + ".readme");
            await File.WriteAllBytesAsync(path, readme, token);
            string blob = ValidateCommit((await RunAsync(["hash-object", "-w", "--no-filters", "--", path], token)).output.Trim());
            await GitProjectSync.RunGit(["--git-dir", gitDirectory, "update-index", "--add", "--cacheinfo",
                $"100644,{blob},{GitProjectFormat.ReadmePath}"], work, token, indexPath: index);
        }
        var tree = await GitProjectSync.RunGit(["--git-dir", gitDirectory, "write-tree"], work, token, indexPath: index);
        return ValidateCommit(tree.output.Trim());
    }

    internal async Task<Dictionary<string, byte[]>> ReadTreeAsync(string commit, CancellationToken token)
    {
        ValidateCommit(commit);
        string paths = (await RunAsync(["ls-tree", "--name-only", "-rz", commit], token, outputLimit: 4_000_000)).output;
        var expected = paths.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        GitProjectSync.ValidateProjectTreePaths(expected);
        using Process process = GitProjectSync.Start(["--git-dir", gitDirectory, "archive", "--format=tar", commit], scratch.FullName);
        using var stop = token.Register(() => GitProjectSync.Stop(process));
        Task<string> errors = process.StandardError.ReadToEndAsync(token);
        using var tar = new TarReader(process.StandardOutput.BaseStream);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        try
        {
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken: token) is { } entry)
            {
                if (entry.EntryType is TarEntryType.Directory or TarEntryType.GlobalExtendedAttributes)
                    continue;
                if (!expected.Contains(entry.Name) || entry.EntryType != TarEntryType.RegularFile || entry.DataStream is null ||
                    entry.Length > MaximumFile || (total += entry.Length) > MaximumTree)
                    throw new InvalidDataException("Git 工程中有无效或过大的数据文件。");
                using var bytes = new MemoryStream((int)entry.Length);
                await entry.DataStream.CopyToAsync(bytes, token);
                files.Add(entry.Name, bytes.ToArray());
            }
            // git pads the archive to a 10 KiB boundary. TarReader stops at the end-of-archive
            // marker, so drain the remaining padding before waiting for the process. Otherwise
            // git blocks writing to the full stdout pipe and WaitForExitAsync never completes.
            await process.StandardOutput.BaseStream.CopyToAsync(Stream.Null, token);
            await process.WaitForExitAsync(token);
            if (process.ExitCode != 0 || !expected.SetEquals(files.Keys))
                throw new IOException($"无法读取 Git 工程目录。{(await errors).Trim()}");
            return files;
        }
        finally { GitProjectSync.Stop(process); }
    }

    internal Task<(int code, string output)> RunAsync(string[] args, CancellationToken token,
        bool allowMissing = false, int outputLimit = int.MaxValue) =>
        GitProjectSync.RunGit(["--git-dir", gitDirectory, .. args], scratch.FullName, token, allowMissing, outputLimit);

    internal static string ValidateBranch(string branch) =>
        branch.Length <= 150 && GitProjectSync.BranchPattern().IsMatch(branch) ? branch :
            throw new ArgumentException("分支名只能使用字母、数字、连字符、下划线和斜杠。");

    internal static string ValidateCommit(string commit) => GitProjectSync.CommitPattern().IsMatch(commit) ? commit :
        throw new InvalidDataException("无效的 Git 提交。");

    internal static string ValidateMessage(string text) =>
        text.Trim() is { Length: > 0 and <= 4000 } message && !message.Contains('\0') ? message :
            throw new ArgumentException("请填写 1 至 4000 字符的提交说明。");

    public void Dispose()
    {
        writeLock?.Dispose();
        ProjectArchive.DeleteTemporaryDirectory(scratch);
    }
}
