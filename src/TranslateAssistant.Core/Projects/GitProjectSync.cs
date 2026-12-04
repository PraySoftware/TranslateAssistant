using System.ComponentModel;
using System.Diagnostics;
using System.Formats.Tar;
using System.Text.RegularExpressions;

namespace TranslateAssistant.Core.Projects;

internal sealed partial class GitProjectSync(string remote, string branch)
{
    private const int MaximumFile = 32 * 1024 * 1024;
    private const long MaximumTree = 384 * 1024 * 1024;

    internal async Task<ProjectState> RunAsync(ProjectState local, GitProjectHeader header, bool push, CancellationToken token)
    {
        CheckRemote(remote);
        if (!BranchPattern().IsMatch(branch))
            throw new ArgumentException("分支名只能使用字母、数字、连字符和斜杠。");
        var directory = Directory.CreateTempSubdirectory("translate-assistant-git-");
        try
        {
            string workTree = Directory.CreateDirectory(Path.Combine(directory.FullName, "work")).FullName;
            string gitDirectory = Path.Combine(directory.FullName, "git");
            await Git(["init", "--bare", gitDirectory]);
            string reference = "refs/heads/" + branch;
            var probe = await Git(["ls-remote", "--exit-code", "--refs", "--", remote, reference], allowMissing: true);
            string? tip = null;
            Dictionary<string, byte[]> remoteFiles = new(StringComparer.Ordinal);
            if (probe.code == 0)
            {
                await Git(["--git-dir", gitDirectory, "fetch", "--no-tags", "--", remote, reference]);
                tip = (await Git(["--git-dir", gitDirectory, "rev-parse", "FETCH_HEAD"])).output.Trim();
                remoteFiles = await ReadTree(tip);
                GitProjectFormat.Read(remoteFiles, local, header);
            }
            else if (!push)
                throw new InvalidOperationException("远程分支尚未初始化，请先推送一次。");

            var localFiles = GitProjectFormat.Write(local, header);
            string? baseCommit = local.GitSync is { } link && link.Remote == remote && link.Branch == branch ? link.BaseCommit : null;
            Dictionary<string, byte[]> baseline = new(StringComparer.Ordinal);
            if (baseCommit is not null)
            {
                if (!CommitPattern().IsMatch(baseCommit) || tip is null)
                    throw new InvalidOperationException("远程分支历史已变化，无法找到上次同步的基准。");
                var ancestor = await Git(["--git-dir", gitDirectory, "merge-base", "--is-ancestor", baseCommit, tip], allowMissing: true);
                if (ancestor.code != 0)
                    throw new InvalidOperationException("远程分支历史已变化，无法找到上次同步的基准。");
                baseline = baseCommit == tip ? remoteFiles : await ReadTree(baseCommit);
            }

            var files = GitProjectFormat.Merge(baseline, localFiles, remoteFiles);
            ProjectState merged = GitProjectFormat.Read(files, local, header);
            if (push && (files.Count != remoteFiles.Count ||
                files.Any(file => !remoteFiles.TryGetValue(file.Key, out var previous) || !file.Value.AsSpan().SequenceEqual(previous))))
            {
                foreach (var (name, bytes) in files)
                {
                    string path = Path.Combine(workTree, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path, bytes, token);
                }
                await Git(["--git-dir", gitDirectory, "--work-tree", workTree, "add", "--force", "--all", "--", "."]);
                string tree = (await Git(["--git-dir", gitDirectory, "write-tree"])).output.Trim();
                string[] parent = tip is null ? [] : ["-p", tip];
                List<string> identity = [];
                if ((await Git(["config", "--get", "user.name"], allowMissing: true)).code != 0)
                    identity.AddRange(["-c", "user.name=TranslateAssistant"]);
                if ((await Git(["config", "--get", "user.email"], allowMissing: true)).code != 0)
                    identity.AddRange(["-c", "user.email=translateassistant@users.noreply.github.com"]);
                string commit = (await Git([.. identity, "--git-dir", gitDirectory, "commit-tree", tree, .. parent,
                    "-m", "Update TranslateAssistant project"])).output.Trim();
                if (!CommitPattern().IsMatch(commit))
                    throw new InvalidDataException("Git 返回了无效的提交。");
                await Git(["--git-dir", gitDirectory, "push", "--", remote, $"{commit}:{reference}"]);
                tip = commit;
            }

            return merged with { GitSync = new GitSyncLink(remote, branch, tip) };

            async Task<Dictionary<string, byte[]>> ReadTree(string revision)
            {
                if (!CommitPattern().IsMatch(revision))
                    throw new InvalidDataException("Git 返回了无效的提交。");
                string paths = (await Git(["--git-dir", gitDirectory, "ls-tree", "--name-only", "-rz", revision])).output;
                var expected = paths.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
                if (expected.Any(name => !ProjectPathPattern().IsMatch(name)))
                    throw new InvalidDataException("请选择专用于此 PDF 工程的远程分支。");
                using Process process = Start(["--git-dir", gitDirectory, "archive", "--format=tar", revision], workTree);
                using var stop = token.Register(() => Stop(process));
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
                            throw new InvalidDataException("远程工程中有无效或过大的数据文件。");
                        using var bytes = new MemoryStream((int)entry.Length);
                        await entry.DataStream.CopyToAsync(bytes, token);
                        files.Add(entry.Name, bytes.ToArray());
                    }
                    await process.WaitForExitAsync(token);
                    if (process.ExitCode != 0 || !expected.SetEquals(files.Keys))
                        throw new IOException($"无法读取 Git 工程目录。{(await errors).Trim()}");
                    return files;
                }
                finally { Stop(process); }
            }

            Task<(int code, string output)> Git(string[] args, bool allowMissing = false) =>
                RunGit(args, workTree, token, allowMissing);
        }
        finally { ProjectArchive.DeleteTemporaryDirectory(directory); }
    }

    internal static async Task<(int code, string output)> RunGit(string[] args, string directory, CancellationToken token,
        bool allowMissing = false, int outputLimit = int.MaxValue)
    {
        token.ThrowIfCancellationRequested();
        using Process process = Start(args, directory);
        using var stop = token.Register(() => Stop(process));
        Task<string> output = ReadOutput(process.StandardOutput, outputLimit, token);
        Task<string> error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        if (process.ExitCode != 0 && !(allowMissing && process.ExitCode is 1 or 2))
        {
            string message = (await error).Trim();
            throw new IOException($"Git 操作失败（{process.ExitCode}）。{message}");
        }
        return (process.ExitCode, await output);
    }

    private static async Task<string> ReadOutput(StreamReader reader, int limit, CancellationToken token)
    {
        if (limit == int.MaxValue)
            return await reader.ReadToEndAsync(token);
        var text = new System.Text.StringBuilder();
        char[] chunk = new char[4096];
        bool truncated = false;
        while (await reader.ReadAsync(chunk, token) is int count && count > 0)
        {
            int retained = Math.Min(count, limit - text.Length);
            text.Append(chunk, 0, retained);
            truncated |= retained != count;
        }
        if (truncated)
            text.Append("\n… 输出已截断 …");
        return text.ToString();
    }

    private static Process Start(string[] args, string directory)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_NAMESPACE" })
            info.Environment.Remove(key);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (!info.Environment.ContainsKey("GIT_SSH_COMMAND"))
            info.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        foreach (string item in new[] { "-c", "core.hooksPath=" + Path.Combine(directory, ".disabled-hooks"),
            "-c", "protocol.ext.allow=never", "-c", "commit.gpgSign=false" }.Concat(args))
            info.ArgumentList.Add(item);
        try { return Process.Start(info) ?? throw new IOException("无法启动 Git。"); }
        catch (Win32Exception error) { throw new IOException("找不到 Git。安装 Git 后请重启应用。", error); }
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
    }

    internal static void CheckRemote(string address)
    {
        if (Path.IsPathFullyQualified(address) && Directory.Exists(address))
            return;
        if (Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme == "https" && uri.UserInfo.Length == 0 ||
             uri.Scheme == "ssh" && !uri.UserInfo.Contains(':')) && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.Host.Length > 0)
            return;
        if (SshPattern().IsMatch(address))
            return;
        throw new ArgumentException("请输入 HTTPS、SSH 或本机 Git 仓库路径。登录信息请使用 Git 凭据管理器或 SSH 密钥。");
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_-]*(?:/[a-zA-Z0-9][a-zA-Z0-9_-]*)*$")]
    internal static partial Regex BranchPattern();
    [GeneratedRegex(@"^[0-9a-f]{40}(?:[0-9a-f]{24})?$")]
    internal static partial Regex CommitPattern();
    [GeneratedRegex(@"^(?:project\.json|ocr/[0-9]{8}\.json|sentences/[0-9a-f]{64}\.json|(?:notes|ink|layout|chats)/[0-9a-f]{32}\.json)$")]
    internal static partial Regex ProjectPathPattern();
    [GeneratedRegex(@"^[a-zA-Z0-9_-]+@[a-zA-Z0-9.-]+:[a-zA-Z0-9._/~+-]+$")]
    private static partial Regex SshPattern();
}
