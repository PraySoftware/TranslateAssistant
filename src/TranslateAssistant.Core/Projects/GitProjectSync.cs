using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;
using TranslateAssistant.Core.Diagnostics;

namespace TranslateAssistant.Core.Projects;

internal sealed partial class GitProjectSync(string remote, string branch)
{
    internal async Task<(ProjectState State, string? Previous, GitSyncResult Sync)> RunAsync(GitProjectRepository repository, ProjectState local,
        GitProjectHeader header, bool push, string message, CancellationToken token)
    {
        string? head = await repository.ReadTipAsync("HEAD", token);
        Dictionary<string, byte[]> localFiles = GitProjectFormat.Write(local, header);
        if (head is not null)
        {
            var headFiles = await repository.ReadTreeAsync(head, token);
            GitProjectFormat.Read(headFiles, local, header);
            if (headFiles.TryGetValue(GitProjectFormat.ReadmePath, out byte[]? readme))
                localFiles[GitProjectFormat.ReadmePath] = readme;
        }
        string? tip = await repository.FetchAsync(remote, branch, required: !push, token);
        Dictionary<string, byte[]> remoteFiles = tip is null ? [] : await repository.ReadTreeAsync(tip, token);
        if (tip is not null)
            GitProjectFormat.Read(remoteFiles, local, header);
        string? baseline = await repository.FindMergeBaseAsync(head, tip, token);
        if (local.GitSync is { BaseCommit: { } synced } link && link.Remote == remote && link.Branch == branch)
        {
            if (tip is null || !CommitPattern().IsMatch(synced) || !await repository.IsAncestorAsync(synced, tip, token))
                throw new InvalidOperationException("远程分支历史已变化，无法找到上次同步的基准。");
            baseline ??= synced;
        }
        Dictionary<string, byte[]> baseFiles = baseline is null ? [] : baseline == tip ? remoteFiles :
            await repository.ReadTreeAsync(baseline, token);
        Dictionary<string, byte[]> merged = GitProjectFormat.Merge(baseFiles, localFiles, remoteFiles);
        ProjectState result = GitProjectFormat.Read(merged, local, header);

        // Retain existing local commits on both fetch/merge and push, while using regular fast-forward pushes.
        string? commit = await repository.IntegrateAsync(head, tip, merged, message, token);
        bool created = commit is not null && commit != head && commit != tip;
        bool pushed = push && commit is not null && commit != tip;
        if (pushed)
        {
            await repository.RunAsync(["push", "--", remote, $"{commit}:refs/heads/{branch}"], token);
            tip = commit;
        }
        return (result with { GitSync = new GitSyncLink(remote, branch, tip) }, head, new(commit, created, pushed));
    }

    internal static async Task<(int code, string output)> RunGit(string[] args, string directory, CancellationToken token,
        bool allowMissing = false, int outputLimit = int.MaxValue, string? indexPath = null)
    {
        token.ThrowIfCancellationRequested();
        using Process process = Start(args, directory, indexPath);
        using var stop = token.Register(() => Stop(process));
        Task<string> output = ReadOutput(process.StandardOutput, outputLimit, token);
        Task<string> error = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 && !(allowMissing && process.ExitCode is 1 or 2))
        {
            string message = (await error).Trim();
            bool needsCredentials = message.Contains("terminal prompts disabled", StringComparison.OrdinalIgnoreCase);
            var failure = new IOException(needsCredentials
                ? "Git 无法读取 HTTPS 凭据。请使用 Git 凭据管理器，或运行 gh auth login 和 gh auth setup-git 后重试。"
                : $"Git 操作失败（{process.ExitCode}）。{message}");
            failure.Data[ApplicationLog.GitExitCodeKey] = process.ExitCode;
            failure.Data[ApplicationLog.GitCredentialsRequiredKey] = needsCredentials;
            throw failure;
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

    internal static Process Start(string[] args, string directory, string? indexPath = null)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
            // Git writes commit messages and diffs as UTF-8. Without these, .NET decodes them
            // with the system code page on Windows and non-ASCII text turns into mojibake.
            StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(false) };
        foreach (string key in new[] { "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE", "GIT_NAMESPACE" })
            info.Environment.Remove(key);
        if (indexPath is not null)
            info.Environment["GIT_INDEX_FILE"] = indexPath;
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        if (!info.Environment.ContainsKey("GIT_SSH_COMMAND"))
            info.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";
        foreach (string item in new[] { "-c", "core.hooksPath=" + Path.Combine(directory, ".disabled-hooks"),
            "-c", "protocol.ext.allow=never", "-c", "commit.gpgSign=false" }.Concat(args))
            info.ArgumentList.Add(item);
        try { return Process.Start(info) ?? throw new IOException("无法启动 Git。"); }
        catch (Win32Exception error) { throw new IOException("找不到 Git。安装 Git 后请重启应用。", error); }
    }

    internal static void Stop(Process process)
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

    internal static void ValidateProjectTreePaths(IEnumerable<string> paths)
    {
        if (paths.Any(path => !ProjectPathPattern().IsMatch(path)))
        {
            var error = new InvalidDataException("此 Git 分支含有不受支持的文件。请选择用于同步此 PDF 的工程分支。");
            error.Data[ApplicationLog.GitProjectProblemKey] = "unsupported-project-path";
            throw error;
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9][a-zA-Z0-9_-]*(?:/[a-zA-Z0-9][a-zA-Z0-9_-]*)*$")]
    internal static partial Regex BranchPattern();
    [GeneratedRegex(@"^[0-9a-f]{40}(?:[0-9a-f]{24})?$")]
    internal static partial Regex CommitPattern();
    [GeneratedRegex(@"^(?:README\.md|project\.json|ocr/[0-9]{8}\.json|(?:sentences|terms)/[0-9a-f]{64}\.json|documents/[0-9a-f]{32}\.(?:docx|json)|(?:notes|ink|layout|chats)/[0-9a-f]{32}\.json)$")]
    internal static partial Regex ProjectPathPattern();
    [GeneratedRegex(@"^[a-zA-Z0-9_-]+@[a-zA-Z0-9.-]+:[a-zA-Z0-9._/~+-]+$")]
    private static partial Regex SshPattern();
}
