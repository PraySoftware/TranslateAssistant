using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TranslateAssistant.Core.Updates;

public sealed record AppUpdateInfo(
    Version CurrentVersion,
    Version LatestVersion,
    string TagName,
    string ReleaseName,
    string ReleaseNotes,
    string ReleasePageUrl,
    string? AssetName,
    string? AssetDownloadUrl,
    long? AssetSizeBytes,
    string? ChecksumsDownloadUrl,
    DateTimeOffset? PublishedAt,
    bool IsUpdateAvailable);

public sealed record DownloadedUpdate(string ZipPath, bool ChecksumVerified);

public sealed partial class AppUpdateService
{
    public const string RepositoryOwner = "PraySoftware";
    public const string RepositoryName = "TranslateAssistant";
    private static readonly Uri LatestApiUri = new($"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest");
    private static readonly Uri LatestWebUri = new($"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/latest");

    private static readonly HttpClient DefaultHttp = CreateHttpClient(allowRedirect: true);
    private static readonly HttpClient NoRedirectHttp = CreateHttpClient(allowRedirect: false);

    private readonly HttpClient http;
    private readonly HttpClient noRedirectHttp;

    public AppUpdateService() : this(DefaultHttp, NoRedirectHttp) { }

    internal AppUpdateService(HttpClient http, HttpClient? noRedirectHttp = null)
    {
        this.http = http;
        this.noRedirectHttp = noRedirectHttp ?? http;
    }

    public static Version GetCurrentVersion(Assembly? assembly = null)
    {
        Assembly target = assembly ?? Assembly.GetEntryAssembly() ?? typeof(AppUpdateService).Assembly;
        string? info = target.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (TryParseVersion(info, out Version? parsed))
            return parsed!;
        Version? asmVer = target.GetName().Version;
        return asmVer is not null
            ? new Version(Math.Max(0, asmVer.Major), Math.Max(0, asmVer.Minor), Math.Max(0, asmVer.Build))
            : new Version(0, 5, 0);
    }

    public static string CurrentRuntimeIdentifier => RuntimeInformation.RuntimeIdentifier;

    public static bool TryParseVersion(string? raw, out Version? version)
    {
        version = null;
        if (string.IsNullOrWhiteSpace(raw))
            return false;
        string cleaned = raw.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
            cleaned = cleaned[1..];
        int meta = cleaned.IndexOfAny(['+', '-']);
        if (meta >= 0)
            cleaned = cleaned[..meta];
        if (!Version.TryParse(cleaned, out Version? parsed))
            return false;
        version = new Version(Math.Max(0, parsed.Major), Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
        return true;
    }

    public async Task<AppUpdateInfo> CheckForUpdateAsync(Version? currentVersion = null, CancellationToken token = default)
    {
        Version current = currentVersion ?? GetCurrentVersion();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestApiUri);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token).ConfigureAwait(false);
                return ParseApiRelease(doc.RootElement, current);
            }
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                return await CheckViaWebRedirectAsync(current, timeout.Token).ConfigureAwait(false);
            throw new IOException($"无法查询 GitHub 更新（HTTP {(int)response.StatusCode}）。");
        }
        catch (HttpRequestException error)
        {
            throw new IOException("无法连接 GitHub，请检查网络或代理设置后重试。", error);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("检查更新超时，请稍后重试。");
        }
    }

    private async Task<AppUpdateInfo> CheckViaWebRedirectAsync(Version current, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestWebUri);
        using HttpResponseMessage response = await noRedirectHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        string? location = response.Headers.Location?.ToString() ?? response.RequestMessage?.RequestUri?.ToString();
        Match match = location is null ? Match.Empty : TagInUrlPattern().Match(location);
        if (!match.Success || !TryParseVersion(match.Groups[1].Value, out Version? latest) || latest is null)
            throw new IOException("GitHub API 暂时限流，且无法解析最新版本标签，可直接在浏览器查看发布页。");
        string tag = match.Groups[1].Value;
        string rid = CurrentRuntimeIdentifier;
        string assetName = $"TranslateAssistant-{tag}-{rid}.zip";
        string baseDownload = $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/download/{tag}";
        return new AppUpdateInfo(
            CurrentVersion: current,
            LatestVersion: latest,
            TagName: tag,
            ReleaseName: tag,
            ReleaseNotes: "（当前网络命中 GitHub API 匿名限流，已通过发布页检测到新版本，点击「在 GitHub 打开」可查看完整更新日志。）",
            ReleasePageUrl: $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/tag/{tag}",
            AssetName: assetName,
            AssetDownloadUrl: $"{baseDownload}/{assetName}",
            AssetSizeBytes: null,
            ChecksumsDownloadUrl: $"{baseDownload}/SHA256SUMS.txt",
            PublishedAt: null,
            IsUpdateAvailable: latest > current);
    }

    internal static AppUpdateInfo ParseApiRelease(JsonElement root, Version current, string? ridOverride = null)
    {
        string tag = root.TryGetProperty("tag_name", out JsonElement tagEl) && tagEl.ValueKind == JsonValueKind.String
            ? tagEl.GetString()?.Trim() ?? "" : "";
        if (!TryParseVersion(tag, out Version? latest) || latest is null)
            throw new InvalidDataException($"无法解析 GitHub Release 版本号：{tag}");

        string name = root.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(nameEl.GetString()) ? nameEl.GetString()!.Trim() : tag;
        string body = root.TryGetProperty("body", out JsonElement bodyEl) && bodyEl.ValueKind == JsonValueKind.String
            ? bodyEl.GetString()?.Trim() ?? "" : "";
        string htmlUrl = root.TryGetProperty("html_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
            ? urlEl.GetString() ?? $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/tag/{tag}"
            : $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/tag/{tag}";
        DateTimeOffset? published = root.TryGetProperty("published_at", out JsonElement pubEl) &&
            pubEl.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset dt)
            ? dt : null;

        string rid = ridOverride ?? CurrentRuntimeIdentifier;
        string? assetName = null;
        string? assetUrl = null;
        long? assetSize = null;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? aName = asset.TryGetProperty("name", out JsonElement an) ? an.GetString() : null;
                string? aUrl = asset.TryGetProperty("browser_download_url", out JsonElement au) ? au.GetString() : null;
                if (string.IsNullOrWhiteSpace(aName) || string.IsNullOrWhiteSpace(aUrl))
                    continue;
                if (aName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    checksumsUrl = aUrl;
                else if (aName.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase))
                {
                    assetName = aName;
                    assetUrl = aUrl;
                    assetSize = asset.TryGetProperty("size", out JsonElement sz) && sz.TryGetInt64(out long bytes) ? bytes : null;
                }
            }
        }

        return new AppUpdateInfo(
            CurrentVersion: current,
            LatestVersion: latest,
            TagName: tag,
            ReleaseName: name,
            ReleaseNotes: body,
            ReleasePageUrl: htmlUrl,
            AssetName: assetName,
            AssetDownloadUrl: assetUrl,
            AssetSizeBytes: assetSize,
            ChecksumsDownloadUrl: checksumsUrl,
            PublishedAt: published,
            IsUpdateAvailable: latest > current);
    }

    public Task<DownloadedUpdate> DownloadAndVerifyAsync(AppUpdateInfo update, IProgress<double>? progress,
        CancellationToken token = default) => DownloadAndVerifyAsync(update, Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TranslateAssistant", "updates", SanitizeTag(update.TagName)), progress, token);

    internal async Task<DownloadedUpdate> DownloadAndVerifyAsync(AppUpdateInfo update, string root, IProgress<double>? progress,
        CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(update.AssetDownloadUrl) || string.IsNullOrWhiteSpace(update.AssetName))
            throw new InvalidOperationException("该版本暂未上传当前系统的压缩包，请稍后重试或前往 GitHub 查看构建进度。");
        Directory.CreateDirectory(root);
        string targetPath = Path.Combine(root, Path.GetFileName(update.AssetName));
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";

        try
        {
            string? expectedHash = string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl) ? null :
                await TryFetchExpectedSha256Async(update.ChecksumsDownloadUrl, update.AssetName, token).ConfigureAwait(false);

            var progressLock = new object();
            double lastProgress = 0;
            void ReportBytes(long read, long? total)
            {
                if (total is not > 0 || progress is null)
                    return;
                double fraction = Math.Min((double)read / total.Value, .99);
                lock (progressLock)
                {
                    if (fraction <= lastProgress)
                        return;
                    lastProgress = fraction;
                    progress.Report(fraction);
                }
            }

            bool downloaded = expectedHash is not null && update.AssetSizeBytes is >= 8 * 1024 * 1024 &&
                await TryDownloadRangesAsync(update.AssetDownloadUrl, tempPath, update.AssetSizeBytes.Value, ReportBytes, token)
                    .ConfigureAwait(false);
            if (!downloaded)
            {
                File.Delete(tempPath);
                using var response = await http.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                    throw new IOException($"下载安装包失败（HTTP {(int)response.StatusCode}）。");
                long? total = response.Content.Headers.ContentLength ?? update.AssetSizeBytes;
                await using Stream remote = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await using FileStream local = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true);
                byte[] buffer = new byte[131072];
                long received = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                    ReportBytes(received += read, total);
                }
                if (total is { } length && received != length)
                    throw new IOException("安装包下载不完整，请重试。");
            }

            progress?.Report(.99);
            if (expectedHash is not null)
            {
                await using FileStream check = File.OpenRead(tempPath);
                string actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, token).ConfigureAwait(false));
                if (!actualHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("下载的安装包 SHA-256 校验失败，已自动丢弃，请重试。");
            }

            File.Move(tempPath, targetPath, overwrite: true);
            progress?.Report(1.0);
            return new DownloadedUpdate(targetPath, expectedHash is not null);
        }
        finally
        {
            try { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch (IOException) { }
        }
    }

    private async Task<bool> TryDownloadRangesAsync(string url, string path, long total,
        Action<long, long?> report, CancellationToken token)
    {
        const int parts = 4;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        probeTimeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var probe = await RequestRangeAsync(0, 0, null, probeTimeout.Token).ConfigureAwait(false);
            if (!IsExactRange(probe, 0, 0))
                return false;
            Uri? resolved = probe.RequestMessage?.RequestUri;
            string source = resolved is { Scheme: "https" } ? resolved.AbsoluteUri : url;
            EntityTagHeaderValue? validator = probe.Headers.ETag is { IsWeak: false } tag ? tag : null;

            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 1,
                FileOptions.Asynchronous | FileOptions.RandomAccess);
            file.SetLength(total);
            long received = 0;
            long chunkSize = total / parts;
            await Task.WhenAll(Enumerable.Range(0, parts).Select(index => ReadPartAsync(index))).ConfigureAwait(false);
            return true;

            async Task ReadPartAsync(int index)
            {
                try
                {
                    long from = index * chunkSize;
                    long end = index == parts - 1 ? total - 1 : from + chunkSize - 1;
                    using var response = await RequestRangeAsync(from, end, validator, attempt.Token, source).ConfigureAwait(false);
                    if (!IsExactRange(response, from, end))
                        throw new IOException("服务器未返回请求的安装包分段。");

                    await using Stream stream = await response.Content.ReadAsStreamAsync(attempt.Token).ConfigureAwait(false);
                    byte[] buffer = new byte[131072];
                    long position = from;
                    int count;
                    while ((count = await stream.ReadAsync(buffer, attempt.Token).ConfigureAwait(false)) > 0)
                    {
                        if (count > end - position + 1)
                            throw new IOException("安装包分段的长度无效。");
                        await RandomAccess.WriteAsync(file.SafeFileHandle, buffer.AsMemory(0, count), position, attempt.Token)
                            .ConfigureAwait(false);
                        position += count;
                        report(Interlocked.Add(ref received, count), total);
                    }
                    if (position != end + 1)
                        throw new IOException("安装包分段下载不完整。");
                }
                catch
                {
                    attempt.Cancel();
                    throw;
                }
            }
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
        {
            return false;
        }

        bool IsExactRange(HttpResponseMessage response, long from, long to) =>
            response.StatusCode == HttpStatusCode.PartialContent &&
            response.Content.Headers.ContentRange is { Unit: "bytes", From: var first, To: var last, Length: var size } &&
            first == from && last == to && size == total &&
            (response.Content.Headers.ContentLength is not { } length || length == to - from + 1);

        async Task<HttpResponseMessage> RequestRangeAsync(long from, long to, EntityTagHeaderValue? validator,
            CancellationToken ct, string? source = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source ?? url);
            request.Headers.Range = new RangeHeaderValue(from, to);
            if (validator is not null)
                request.Headers.IfRange = new RangeConditionHeaderValue(validator);
            return await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
    }

    public static bool CanApplyInPlace(string? appDirectory = null)
    {
        if (!OperatingSystem.IsWindows())
            return false;
        string dir = Path.GetFullPath(appDirectory ?? AppContext.BaseDirectory);
        string exe = Path.Combine(dir, "TranslateAssistant.Desktop.exe");
        if (!File.Exists(exe))
            return false;
        // Avoid overwriting local developer build outputs (bin/Debug or bin/Release inside repo).
        if (dir.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private async Task<string?> TryFetchExpectedSha256Async(string url, string assetName, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using HttpResponseMessage response = await http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            string text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            return ParseChecksum(text, assetName);
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    internal static string? ParseChecksum(string sumsText, string assetName)
    {
        foreach (string line in sumsText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[0].Length == 64 && parts[0].All(Uri.IsHexDigit))
            {
                string file = parts[^1].TrimStart('*');
                if (file.Equals(assetName, StringComparison.OrdinalIgnoreCase))
                    return parts[0];
            }
        }
        return null;
    }

    private static string SanitizeTag(string tag) =>
        new([.. tag.Where(ch => char.IsLetterOrDigit(ch) || ch is '.' or '-' or '_')]);

    private static HttpClient CreateHttpClient(bool allowRedirect)
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = allowRedirect })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"TranslateAssistant/{GetCurrentVersion().ToString(3)}");
        return client;
    }

    [GeneratedRegex(@"/releases/tag/(v[0-9]+\.[0-9]+\.[0-9]+)", RegexOptions.IgnoreCase)]
    private static partial Regex TagInUrlPattern();
}
