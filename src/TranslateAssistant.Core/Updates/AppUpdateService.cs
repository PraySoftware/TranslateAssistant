using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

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
    bool IsUpdateAvailable,
    bool IsFrameworkDependent = false);

public sealed record DownloadedUpdate(string ZipPath, bool ChecksumVerified);

public sealed partial class AppUpdateService
{
    public const string RepositoryOwner = "PraySoftware";
    public const string RepositoryName = "TranslateAssistant";
    private static readonly Uri LatestApiUri = new($"https://api.github.com/repos/{RepositoryOwner}/{RepositoryName}/releases/latest");
    private static readonly Uri LatestWebUri = new($"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/latest");
    private static readonly Uri FeedUri = new($"https://github.com/{RepositoryOwner}/{RepositoryName}/releases.atom");
    private readonly SemaphoreSlim checkGate = new(1, 1);
    private readonly TimeProvider clock;
    private AppUpdateInfo? cached;
    private DateTimeOffset cacheUntil;
    private DateTimeOffset apiRetryAt;

    private static readonly HttpClient DefaultHttp = CreateHttpClient(allowRedirect: true);
    private static readonly HttpClient NoRedirectHttp = CreateHttpClient(allowRedirect: false);

    private readonly HttpClient http;
    private readonly HttpClient noRedirectHttp;
    private readonly Func<string, bool> hasCompatibleRuntime;
    private readonly string runtimeIdentifier;

    public AppUpdateService() : this(DefaultHttp, NoRedirectHttp) { }

    internal AppUpdateService(HttpClient http, HttpClient? noRedirectHttp = null, TimeProvider? clock = null,
        Func<string, bool>? hasCompatibleRuntime = null, string? ridOverride = null)
    {
        this.clock = clock ?? TimeProvider.System;
        this.http = http;
        this.noRedirectHttp = noRedirectHttp ?? http;
        this.hasCompatibleRuntime = hasCompatibleRuntime ?? (rid => DotNetRuntimeDetector.HasCompatibleRuntime(rid));
        runtimeIdentifier = ridOverride ?? CurrentRuntimeIdentifier;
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

    public async Task<AppUpdateInfo> CheckForUpdateAsync(Version? currentVersion = null, CancellationToken token = default,
        bool includePackageSize = false)
    {
        Version current = currentVersion ?? GetCurrentVersion();
        // Startup, the update badge and the menu all share one check per window.
        await checkGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            if (cached is null || cached.CurrentVersion != current || clock.GetUtcNow() >= cacheUntil)
            {
                cached = await FindReleaseAsync(current, timeout.Token).ConfigureAwait(false);
                cacheUntil = clock.GetUtcNow().AddMinutes(2);
            }
            // Only an open update dialog needs the size. Do not contact the asset CDN at startup.
            if (includePackageSize && cached is { IsUpdateAvailable: true, AssetSizeBytes: null, AssetDownloadUrl: { } url })
                cached = await WithPackageSizeAsync(cached, url, timeout.Token).ConfigureAwait(false);
            return cached;
        }
        catch (HttpRequestException error)
        {
            throw new IOException("无法连接 GitHub，请检查网络或代理设置后重试。", error);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("检查更新超时，请稍后重试。");
        }
        finally
        {
            checkGate.Release();
        }
    }

    private async Task<AppUpdateInfo> WithPackageSizeAsync(AppUpdateInfo release, string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (release.IsFrameworkDependent && response.StatusCode == HttpStatusCode.NotFound)
            {
                AppUpdateInfo fallback = ToSelfContained(release);
                long? size = string.IsNullOrWhiteSpace(fallback.AssetDownloadUrl)
                    ? null
                    : await TryHeadSizeAsync(fallback.AssetDownloadUrl, token).ConfigureAwait(false);
                return fallback with { AssetSizeBytes = size };
            }
            if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength is > 0)
                return release with { AssetSizeBytes = response.Content.Headers.ContentLength };
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or IOException or OperationCanceledException)
        {
            // The range probe can determine the size when HEAD is unsupported.
        }
        return release;
    }

    private async Task<long?> TryHeadSizeAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength is > 0)
                return response.Content.Headers.ContentLength;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or IOException or OperationCanceledException)
        {
            // The fallback asset remains usable even when its size cannot be probed.
        }
        return null;
    }

    private AppUpdateInfo ToSelfContained(AppUpdateInfo release)
    {
        string assetName = SelfContainedAssetName(release);
        string? downloadUrl = release.AssetDownloadUrl is { Length: > 0 } url
            ? ReplaceFileName(url, assetName)
            : release.AssetDownloadUrl;
        return release with
        {
            AssetName = assetName,
            AssetDownloadUrl = downloadUrl,
            AssetSizeBytes = null,
            IsFrameworkDependent = false
        };
    }

    private string SelfContainedAssetName(AppUpdateInfo release)
    {
        const string FrameworkSuffix = "-framework-dependent.zip";
        if (release.AssetName is { Length: > 0 } name && name.EndsWith(FrameworkSuffix, StringComparison.OrdinalIgnoreCase))
            return name[..^FrameworkSuffix.Length] + ".zip";
        if (release.AssetName is { Length: > 0 } existing && existing.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            return existing;
        return $"TranslateAssistant-{release.TagName}-{runtimeIdentifier}.zip";
    }

    private static string ReplaceFileName(string url, string fileName)
    {
        int slash = url.LastIndexOf('/');
        if (slash < 0)
            return fileName;
        int query = url.IndexOf('?', slash);
        string suffix = query >= 0 ? url[query..] : "";
        return url[..(slash + 1)] + fileName + suffix;
    }

    private async Task<AppUpdateInfo> FindReleaseAsync(Version current, CancellationToken token)
    {
        // /latest selects the stable release even when the Atom feed lists a preview first.
        using var webTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        webTimeout.CancelAfter(TimeSpan.FromSeconds(7));
        try
        {
            var release = await CheckViaWebRedirectAsync(current, webTimeout.Token).ConfigureAwait(false);
            return release.IsUpdateAvailable ? await ReadNotesAsync(release, token).ConfigureAwait(false) : release;
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or IOException or OperationCanceledException)
        {
            if (clock.GetUtcNow() < apiRetryAt)
                throw new IOException("无法从 GitHub 发布页获取最新版本。", error);
        }

        return await CheckViaApiAsync(current, token).ConfigureAwait(false);
    }

    private async Task<AppUpdateInfo> CheckViaApiAsync(Version current, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApiUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            var now = clock.GetUtcNow();
            var retry = response.Headers.RetryAfter;
            apiRetryAt = retry?.Date ?? now.Add(retry?.Delta ?? TimeSpan.FromMinutes(1));
            if (response.Headers.TryGetValues("X-RateLimit-Reset", out var values) &&
                long.TryParse(values.FirstOrDefault(), out var seconds) && seconds > 0 && seconds <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
            {
                var reset = DateTimeOffset.FromUnixTimeSeconds(seconds);
                if (reset > apiRetryAt) apiRetryAt = reset;
            }
        }
        if (!response.IsSuccessStatusCode)
            throw new IOException($"无法查询 GitHub 更新（HTTP {(int)response.StatusCode}）。");
        await using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
        return ParseApiRelease(doc.RootElement, current);
    }

    private async Task<AppUpdateInfo> CheckViaWebRedirectAsync(Version current, CancellationToken token)
    {
        using var response = await noRedirectHttp.GetAsync(LatestWebUri, HttpCompletionOption.ResponseHeadersRead, token)
            .ConfigureAwait(false);
        Uri? location = response.Headers.Location;
        if ((int)response.StatusCode is < 300 or >= 400 || location is null ||
            !Uri.TryCreate(LatestWebUri, location, out Uri? page) ||
            page.GetLeftPart(UriPartial.Authority) != LatestWebUri.GetLeftPart(UriPartial.Authority))
            throw new IOException("无法从 GitHub 发布页获取最新版本。");
        var match = TagInUrlPattern().Match(page.AbsolutePath);
        string tag = match.Groups[1].Value;
        if (!match.Success || !TryParseVersion(tag, out var latest) || latest is null)
            throw new IOException("无法解析 GitHub 发布页的版本号。");

        AppUpdateInfo release = new(
            CurrentVersion: current,
            LatestVersion: latest,
            TagName: tag,
            ReleaseName: tag,
            ReleaseNotes: "",
            ReleasePageUrl: page.GetLeftPart(UriPartial.Path).TrimEnd('/'),
            AssetName: null,
            AssetDownloadUrl: null,
            AssetSizeBytes: null,
            ChecksumsDownloadUrl: null,
            PublishedAt: null,
            IsUpdateAvailable: latest > current);

        if (runtimeIdentifier is "win-x64" or "linux-x64" or "osx-arm64")
        {
            bool frameworkDependent = hasCompatibleRuntime(runtimeIdentifier);
            string suffix = frameworkDependent ? "-framework-dependent.zip" : ".zip";
            string assetName = $"TranslateAssistant-{tag}-{runtimeIdentifier}{suffix}";
            string baseDownload = $"https://github.com/{RepositoryOwner}/{RepositoryName}/releases/download/{tag}";
            release = release with
            {
                AssetName = assetName,
                AssetDownloadUrl = $"{baseDownload}/{assetName}",
                ChecksumsDownloadUrl = $"{baseDownload}/SHA256SUMS.txt",
                IsFrameworkDependent = frameworkDependent
            };
        }
        return release;
    }

    private async Task<AppUpdateInfo> ReadNotesAsync(AppUpdateInfo release, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var response = await http.GetAsync(FeedUri, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return release;
            await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token).ConfigureAwait(false);
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit
            });
            var feed = XDocument.Load(reader);
            return WithFeedEntry(release, feed);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is HttpRequestException or IOException or XmlException or OperationCanceledException)
        {
            // The release page and checksum are usable without the optional notes.
            return release;
        }
    }

    private static AppUpdateInfo WithFeedEntry(AppUpdateInfo release, XDocument feed)
    {
        XNamespace atom = "http://www.w3.org/2005/Atom";
        var entry = feed.Root?.Elements(atom + "entry").FirstOrDefault(e =>
            e.Elements(atom + "link").Any(link => (string?)link.Attribute("href") == release.ReleasePageUrl));
        if (entry is null) return release;

        string? title = entry.Element(atom + "title")?.Value.Trim();
        var content = entry.Element(atom + "content");
        string notes = content?.Value ?? "";
        if ((string?)content?.Attribute("type") == "html")
        {
            notes = FeedHtmlTag().Replace(notes, m => m.Value.ToLowerInvariant() switch
            {
                "<li>" => "• ",
                "<br>" or "<br/>" or "<br />" => "\n",
                _ => ""
            });
            notes = WebUtility.HtmlDecode(notes);
        }
        return release with
        {
            ReleaseName = string.IsNullOrEmpty(title) ? release.ReleaseName : title,
            ReleaseNotes = notes.Trim()
        };
    }

    internal static AppUpdateInfo ParseApiRelease(JsonElement root, Version current, string? ridOverride = null,
        bool? preferFrameworkDependent = null)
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
        string? selfContainedName = null;
        string? selfContainedUrl = null;
        long? selfContainedSize = null;
        string? frameworkDependentName = null;
        string? frameworkDependentUrl = null;
        long? frameworkDependentSize = null;
        string? checksumsUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? aName = asset.TryGetProperty("name", out JsonElement an) ? an.GetString() : null;
                string? aUrl = asset.TryGetProperty("browser_download_url", out JsonElement au) ? au.GetString() : null;
                if (string.IsNullOrWhiteSpace(aName) || string.IsNullOrWhiteSpace(aUrl))
                    continue;
                long? aSize = asset.TryGetProperty("size", out JsonElement sz) && sz.TryGetInt64(out long bytes) ? bytes : null;
                if (aName.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                {
                    checksumsUrl = aUrl;
                }
                else if (aName.EndsWith($"-{rid}-framework-dependent.zip", StringComparison.OrdinalIgnoreCase))
                {
                    frameworkDependentName = aName;
                    frameworkDependentUrl = aUrl;
                    frameworkDependentSize = aSize;
                }
                else if (aName.EndsWith($"-{rid}.zip", StringComparison.OrdinalIgnoreCase) &&
                    !aName.EndsWith("-framework-dependent.zip", StringComparison.OrdinalIgnoreCase))
                {
                    selfContainedName = aName;
                    selfContainedUrl = aUrl;
                    selfContainedSize = aSize;
                }
            }
        }

        bool preferFd = preferFrameworkDependent ?? DotNetRuntimeDetector.HasCompatibleRuntime(rid);
        bool useFrameworkDependent = preferFd && frameworkDependentName is not null;
        string? assetName = useFrameworkDependent ? frameworkDependentName : selfContainedName;
        string? assetUrl = useFrameworkDependent ? frameworkDependentUrl : selfContainedUrl;
        long? assetSize = useFrameworkDependent ? frameworkDependentSize : selfContainedSize;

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
            IsUpdateAvailable: latest > current,
            IsFrameworkDependent: useFrameworkDependent);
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
        string? sumsText = string.IsNullOrWhiteSpace(update.ChecksumsDownloadUrl)
            ? null
            : await TryFetchChecksumsTextAsync(update.ChecksumsDownloadUrl, token).ConfigureAwait(false);
        string? expectedHash = sumsText is null ? null : ParseChecksum(sumsText, update.AssetName);

        if (update.IsFrameworkDependent)
        {
            string selfContainedName = SelfContainedAssetName(update);
            string? fallbackHash = sumsText is null ? null : ParseChecksum(sumsText, selfContainedName);
            if (expectedHash is null && fallbackHash is not null)
                return await DownloadAttemptAsync(ToSelfContained(update), root, fallbackHash, progress, token)
                    .ConfigureAwait(false);
            try
            {
                return await DownloadAttemptAsync(update, root, expectedHash, progress, token).ConfigureAwait(false);
            }
            catch (AssetNotFoundException)
            {
                return await DownloadAttemptAsync(ToSelfContained(update), root, fallbackHash, progress, token)
                    .ConfigureAwait(false);
            }
        }

        return await DownloadAttemptAsync(update, root, expectedHash, progress, token).ConfigureAwait(false);
    }

    private async Task<DownloadedUpdate> DownloadAttemptAsync(AppUpdateInfo update, string root, string? expectedHash,
        IProgress<double>? progress, CancellationToken token)
    {
        string targetPath = Path.Combine(root, Path.GetFileName(update.AssetName!));
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";

        try
        {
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

            bool downloaded = expectedHash is not null && update.AssetSizeBytes is null or >= 8 * 1024 * 1024 &&
                await TryDownloadRangesAsync(update.AssetDownloadUrl!, tempPath, update.AssetSizeBytes, ReportBytes, token)
                    .ConfigureAwait(false);
            if (!downloaded)
            {
                File.Delete(tempPath);
                using var response = await http.GetAsync(update.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, token)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound && update.IsFrameworkDependent)
                    throw new AssetNotFoundException();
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

    private sealed class AssetNotFoundException : Exception
    {
    }

    private async Task<bool> TryDownloadRangesAsync(string url, string path, long? expectedSize,
        Action<long, long?> report, CancellationToken token)
    {
        const int parts = 4;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var probeTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        probeTimeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var probe = await RequestRangeAsync(0, 0, null, probeTimeout.Token).ConfigureAwait(false);
            // The release page has no asset sizes. Reuse the existing one-byte range probe.
            if (probe.Content.Headers.ContentRange?.Length is not long total || total < 8 * 1024 * 1024 ||
                (expectedSize.HasValue && total != expectedSize) || !IsExactRange(probe, 0, 0, total))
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
                    if (!IsExactRange(response, from, end, total))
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

        static bool IsExactRange(HttpResponseMessage response, long from, long to, long total) =>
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

    private async Task<string?> TryFetchChecksumsTextAsync(string url, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using HttpResponseMessage response = await http.GetAsync(url, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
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

    [GeneratedRegex("<[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex FeedHtmlTag();

    [GeneratedRegex("^/" + RepositoryOwner + "/" + RepositoryName + @"/releases/tag/(v[0-9]+\.[0-9]+\.[0-9]+)/?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TagInUrlPattern();
}
