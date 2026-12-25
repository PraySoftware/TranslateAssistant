using System.Diagnostics;
using System.Text;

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
        string tree = await WriteTreeAsync(files, token, tip ?? head);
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

    internal async Task<string> WriteTreeAsync(Dictionary<string, byte[]> files, CancellationToken token, string? preserveFrom = null)
    {
        string name = Guid.NewGuid().ToString("N");
        string work = Directory.CreateDirectory(Path.Combine(scratch.FullName, name)).FullName;
        string index = Path.Combine(scratch.FullName, name + ".index");
        long total = 0;
        foreach (var (path, bytes) in files)
        {
            if (!GitProjectSync.IsProjectData(path) || bytes.Length > MaximumFile || (total += bytes.Length) > MaximumTree)
                throw new InvalidDataException("工程中有无效或过大的 Git 数据文件。");
            string fullPath = Path.Combine(work, path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            await File.WriteAllBytesAsync(fullPath, bytes, token);
        }
        await GitProjectSync.RunGit(["--git-dir", gitDirectory, "--work-tree", work, "add", "--force", "--all", "--", "."],
            work, token, indexPath: index);
        // Only add opaque entries after staging our data. Do not check out foreign
        // files or apply their .gitattributes, filters or line-ending conversions.
        if (preserveFrom is not null)
        {
            using var extra = new MemoryStream();
            await ListProjectAsync(gitDirectory, work, preserveFrom, token, extra, files);
            if (extra.Length > 0)
            {
                using var update = GitProjectSync.Start(["--git-dir", gitDirectory, "update-index", "-z", "--index-info"],
                    work, index, input: true);
                using var stop = token.Register(() => GitProjectSync.Stop(update));
                var errors = update.StandardError.ReadToEndAsync(token);
                extra.Position = 0;
                await extra.CopyToAsync(update.StandardInput.BaseStream, token);
                update.StandardInput.Close();
                await update.WaitForExitAsync(token);
                if (update.ExitCode != 0)
                    throw new IOException($"无法保留 Git 附加文件。{await errors}");
            }
        }
        var tree = await GitProjectSync.RunGit(["--git-dir", gitDirectory, "write-tree"], work, token, indexPath: index);
        return ValidateCommit(tree.output.Trim());
    }

    // ls-tree -z and update-index --index-info use the same binary-safe format.
    // Preserve the original bytes even for paths that cannot be decoded as UTF-8.
    private static async Task<List<(string Path, string Id)>> ListProjectAsync(
        string directory, string work, string commit, CancellationToken token,
        MemoryStream? extra = null, Dictionary<string, byte[]>? staged = null)
    {
        using var git = GitProjectSync.Start(["--git-dir", directory, "ls-tree", "-rz", ValidateCommit(commit)], work);
        using var stop = token.Register(() => GitProjectSync.Stop(git));
        var errors = git.StandardError.ReadToEndAsync(token);
        var result = new List<(string, string)>();
        var folders = staged?.Keys.Where(p => p.Contains('/')).Select(p => p.Split('/')[0]).ToHashSet(StringComparer.Ordinal);
        using var listing = new MemoryStream();
        byte[] buffer = new byte[65536];
        int count;
        while ((count = await git.StandardOutput.BaseStream.ReadAsync(buffer, token)) > 0)
        {
            if (listing.Length + count > 32 * 1024 * 1024)
                throw new InvalidDataException("Git 文件目录过大。");
            listing.Write(buffer, 0, count);
        }
        await git.WaitForExitAsync(token);
        if (git.ExitCode != 0) throw new IOException($"无法读取 Git 文件目录。{await errors}");
        byte[] raw = listing.GetBuffer();
        for (int start = 0, end; start < listing.Length; start = end + 1)
        {
            token.ThrowIfCancellationRequested();
            end = Array.IndexOf(raw, (byte)0, start, (int)listing.Length - start);
            if (end < 0) throw new InvalidDataException("Git 文件目录不完整。");
            int tab = Array.IndexOf(raw, (byte)'\t', start, end - start);
            if (tab < 0) throw new InvalidDataException("Git 文件记录无效。");
            string path = Encoding.UTF8.GetString(raw, tab + 1, end - tab - 1);
            if (!GitProjectSync.IsProjectData(path))
            {
                if (folders?.Contains(path) == true || (staged != null && HasFileAncestor(path, staged)))
                    throw new InvalidDataException("Git 附加文件与工程数据存在文件和目录冲突。");
                extra?.Write(raw, start, end - start + 1);
                continue;
            }
            string[] parts = Encoding.ASCII.GetString(raw, start, tab - start).Split(' ');
            if (parts.Length != 3 || parts[0] is not ("100644" or "100755") || parts[1] != "blob")
                throw new InvalidDataException("Git 工程数据必须是普通文件。");
            result.Add((path, ValidateCommit(parts[2])));
        }
        return result;
    }

    private static bool HasFileAncestor(string path, Dictionary<string, byte[]> staged)
    {
        // Project data lives at the root or one directory below it.
        int slash = path.IndexOf('/');
        if (slash < 0) return false;
        if (staged.ContainsKey(path[..slash])) return true;
        int next = path.IndexOf('/', slash + 1);
        return next >= 0 && staged.ContainsKey(path[..next]);
    }

    internal Task<Dictionary<string, byte[]>> ReadTreeAsync(string commit, CancellationToken token) =>
        ReadProjectDataAsync(gitDirectory, scratch.FullName, commit, token);

    internal static async Task<Dictionary<string, byte[]>> ReadProjectDataAsync(
        string directory, string work, string commit, CancellationToken token)
    {
        var entries = await ListProjectAsync(directory, work, commit, token);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (entries.Count == 0) return files;
        using var git = GitProjectSync.Start(["--git-dir", directory, "cat-file", "--batch"], work, input: true);
        using var stop = token.Register(() => GitProjectSync.Stop(git));
        var errors = git.StandardError.ReadToEndAsync(token);
        using var output = new BufferedStream(git.StandardOutput.BaseStream);
        long total = 0;
        byte[] header = new byte[128];
        try
        {
            foreach (var (path, id) in entries)
            {
                // Keep one request in flight to avoid filling either pipe.
                await git.StandardInput.BaseStream.WriteAsync(Encoding.ASCII.GetBytes(id + "\n"), token);
                await git.StandardInput.BaseStream.FlushAsync(token);
                int length = 0;
                do
                {
                    if (length == header.Length) throw new InvalidDataException("Git 对象头过长。");
                    await output.ReadExactlyAsync(header.AsMemory(length++, 1), token);
                } while (header[length - 1] != '\n');
                string[] fields = Encoding.ASCII.GetString(header, 0, length - 1).Split(' ');
                if (fields.Length != 3 || fields[0] != id || fields[1] != "blob" ||
                    !int.TryParse(fields[2], out int size) || size < 0 || size > MaximumFile || (total += size) > MaximumTree)
                    throw new InvalidDataException("Git 工程中有无效或过大的数据文件。");
                byte[] bytes = new byte[size];
                await output.ReadExactlyAsync(bytes, token);
                await output.ReadExactlyAsync(header.AsMemory(0, 1), token);
                if (header[0] != '\n') throw new InvalidDataException("Git 数据不完整。");
                files.Add(path, bytes);
            }
            git.StandardInput.Close();
            await git.WaitForExitAsync(token);
            if (git.ExitCode != 0) throw new IOException($"无法读取 Git 工程目录。{await errors}");
            return files;
        }
        finally { GitProjectSync.Stop(git); }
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
