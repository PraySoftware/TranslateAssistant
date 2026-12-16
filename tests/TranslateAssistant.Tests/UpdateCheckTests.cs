using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Tests;

public sealed class UpdateCheckTests
{
    private const string Releases = "https://github.com/PraySoftware/TranslateAssistant/releases";
    private static readonly Version Current = new(0, 7, 0);

    [Fact]
    public async Task WebCheckSharesResultsAndReadsOnlyTheMatchingReleaseNotes()
    {
        var clock = new Clock();
        var requests = new List<string>();
        using var http = new HttpClient(new Handler(uri =>
        {
            requests.Add(uri.AbsoluteUri);
            return uri.AbsoluteUri switch
            {
                Releases + "/latest" => Redirect("v0.7.1"),
                Releases + ".atom" => Text($"""
                    <feed xmlns="http://www.w3.org/2005/Atom">
                      <entry><link href="{Releases}/tag/v0.8.0-beta"/><title>Preview</title></entry>
                      <entry>
                        <link href="{Releases}/tag/v0.7.1"/>
                        <title>TranslateAssistant v0.7.1</title>
                        <content type="html">&lt;li&gt;A &amp;amp; B&lt;/li&gt;</content>
                      </entry>
                    </feed>
                    """),
                _ => throw new InvalidOperationException(uri.AbsoluteUri)
            };
        }));
        var service = new AppUpdateService(http, clock: clock);
        var checks = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => service.CheckForUpdateAsync(Current)));
        Assert.All(checks, update =>
        {
            Assert.Equal("TranslateAssistant v0.7.1", update.ReleaseName);
            Assert.Equal("• A & B", update.ReleaseNotes);
            Assert.Equal(Releases + "/download/v0.7.1/SHA256SUMS.txt", update.ChecksumsDownloadUrl);
        });
        Assert.Equal([Releases + "/latest", Releases + ".atom"], requests);
        clock.Now = clock.Now.AddMinutes(3);
        await service.CheckForUpdateAsync(Current);
        Assert.Equal(4, requests.Count);
    }

    [Fact]
    public async Task OnlyTheDialogRequestsTheSizeAndCachesIt()
    {
        if (AppUpdateService.CurrentRuntimeIdentifier is not ("win-x64" or "linux-x64" or "osx-arm64")) return;
        var sizes = 0;
        using var http = new HttpClient(new Handler(uri =>
        {
            if (uri.AbsoluteUri == Releases + "/latest") return Redirect("v0.7.1");
            if (uri.AbsoluteUri == Releases + ".atom") return Text("<feed/>");
            Assert.Equal($"{Releases}/download/v0.7.1/TranslateAssistant-v0.7.1-{AppUpdateService.CurrentRuntimeIdentifier}.zip", uri.AbsoluteUri);
            sizes++;
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            response.Content.Headers.ContentLength = 166683595;
            return response;
        }));
        var service = new AppUpdateService(http, hasCompatibleRuntime: _ => false);
        Assert.Null((await service.CheckForUpdateAsync(Current)).AssetSizeBytes);
        Assert.Equal(0, sizes);
        for (int i = 0; i < 2; i++)
            Assert.Equal(166683595, (await service.CheckForUpdateAsync(Current, includePackageSize: true)).AssetSizeBytes);
        Assert.Equal(1, sizes);
    }

    [Fact]
    public async Task CurrentVersionUsesJustOneRedirectAndHonorsCancellation()
    {
        int requests = 0;
        using var http = new HttpClient(new Handler(uri =>
        {
            Assert.Equal(Releases + "/latest", uri.AbsoluteUri);
            requests++;
            return Redirect("v0.7.0");
        }));
        var service = new AppUpdateService(http);
        Assert.False((await service.CheckForUpdateAsync(Current)).IsUpdateAvailable);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.CheckForUpdateAsync(Current, new CancellationToken(true)));
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(429)]
    public async Task ApiIsOnlyABackupAndRespectsRetryAfter(int status)
    {
        int apiCalls = 0;
        var clock = new Clock();
        using var http = new HttpClient(new Handler(uri =>
        {
            if (uri.Host == "github.com") return new(HttpStatusCode.ServiceUnavailable);
            Assert.Equal("api.github.com", uri.Host);
            if (++apiCalls > 1) return Text("""{"tag_name":"v0.7.1","body":"Release notes"}""");
            var response = new HttpResponseMessage((HttpStatusCode)status);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return response;
        }));
        var service = new AppUpdateService(http, clock: clock);
        await Assert.ThrowsAsync<IOException>(() => service.CheckForUpdateAsync(Current));
        clock.Now = clock.Now.AddMinutes(5);
        await Assert.ThrowsAsync<IOException>(() => service.CheckForUpdateAsync(Current));
        Assert.Equal(1, apiCalls);
        clock.Now = clock.Now.AddMinutes(6);
        Assert.Equal("Release notes", (await service.CheckForUpdateAsync(Current)).ReleaseNotes);
        Assert.Equal(2, apiCalls);
    }

    [Theory]
    [InlineData("invalid xml")]
    [InlineData("<feed/>")]
    [InlineData("<!DOCTYPE feed SYSTEM 'https://example.invalid'><feed/>")]
    public async Task MissingNotesDoNotDisableUpdatesOrTriggerApiRequests(string content)
    {
        using var http = new HttpClient(new Handler(uri =>
        {
            Assert.Equal("github.com", uri.Host);
            return uri.AbsoluteUri == Releases + "/latest" ? Redirect("v0.7.1") : Text(content);
        }));
        var release = await new AppUpdateService(http).CheckForUpdateAsync(Current);
        Assert.True(release.IsUpdateAvailable);
        Assert.Empty(release.ReleaseNotes);
        Assert.Equal(Releases + "/tag/v0.7.1", release.ReleasePageUrl);
    }


    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ApiReleaseSelectsPackageBasedOnRuntimeAndAvailableAssets(bool hasCompatibleRuntime, bool hasFrameworkAsset)
    {
        const string rid = "win-x64";
        string tag = "v0.7.1";
        string selfContained = $"TranslateAssistant-{tag}-{rid}.zip";
        string frameworkDependent = $"TranslateAssistant-{tag}-{rid}-framework-dependent.zip";
        string baseUrl = $"{Releases}/download/{tag}";
        string assets = hasFrameworkAsset
            ? $$"""
              {"name":"{{selfContained}}","browser_download_url":"{{baseUrl}}/{{selfContained}}","size":111},
              {"name":"{{frameworkDependent}}","browser_download_url":"{{baseUrl}}/{{frameworkDependent}}","size":222},
              {"name":"SHA256SUMS.txt","browser_download_url":"{{baseUrl}}/SHA256SUMS.txt","size":333}
              """
            : $$"""
              {"name":"{{selfContained}}","browser_download_url":"{{baseUrl}}/{{selfContained}}","size":111},
              {"name":"SHA256SUMS.txt","browser_download_url":"{{baseUrl}}/SHA256SUMS.txt","size":333}
              """;
        using JsonDocument doc = JsonDocument.Parse($$"""
            {"tag_name":"{{tag}}","name":"Release {{tag}}","body":"notes",
             "html_url":"{{Releases}}/tag/{{tag}}","published_at":"2025-01-02T03:04:05Z",
             "assets":[{{assets}}]}
            """);

        var release = AppUpdateService.ParseApiRelease(doc.RootElement, Current, rid, hasCompatibleRuntime);

        bool expectFramework = hasCompatibleRuntime && hasFrameworkAsset;
        Assert.Equal(expectFramework, release.IsFrameworkDependent);
        Assert.Equal(expectFramework ? frameworkDependent : selfContained, release.AssetName);
        Assert.Equal($"{baseUrl}/{(expectFramework ? frameworkDependent : selfContained)}", release.AssetDownloadUrl);
        Assert.Equal(expectFramework ? 222 : 111, release.AssetSizeBytes);
        Assert.Equal($"{baseUrl}/SHA256SUMS.txt", release.ChecksumsDownloadUrl);
        Assert.True(release.IsUpdateAvailable);
    }

    [Fact]
    public async Task WebCheckFallsBackToSelfContainedWhenFrameworkAssetIsMissing()
    {
        var requests = new List<string>();
        const string rid = "win-x64";
        string frameworkUrl = $"{Releases}/download/v0.7.1/TranslateAssistant-v0.7.1-{rid}-framework-dependent.zip";
        string selfContainedUrl = $"{Releases}/download/v0.7.1/TranslateAssistant-v0.7.1-{rid}.zip";
        using var http = new HttpClient(new Handler(uri =>
        {
            requests.Add(uri.AbsoluteUri);
            if (uri.AbsoluteUri == Releases + "/latest") return Redirect("v0.7.1");
            if (uri.AbsoluteUri == Releases + ".atom") return Text("<feed/>");
            if (uri.AbsoluteUri == frameworkUrl) return new(HttpStatusCode.NotFound);
            if (uri.AbsoluteUri == selfContainedUrl)
            {
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Content.Headers.ContentLength = 123456;
                return response;
            }
            throw new InvalidOperationException(uri.AbsoluteUri);
        }));
        var service = new AppUpdateService(http, hasCompatibleRuntime: _ => true, ridOverride: rid);

        var release = await service.CheckForUpdateAsync(Current, includePackageSize: true);

        Assert.False(release.IsFrameworkDependent);
        Assert.Equal($"TranslateAssistant-v0.7.1-{rid}.zip", release.AssetName);
        Assert.Equal(selfContainedUrl, release.AssetDownloadUrl);
        Assert.Equal(123456, release.AssetSizeBytes);
        Assert.Contains(frameworkUrl, requests);
        Assert.Equal(selfContainedUrl, requests[^1]);
        Assert.True(requests.IndexOf(frameworkUrl) < requests.IndexOf(selfContainedUrl));
    }

    private static HttpResponseMessage Redirect(string tag) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(Releases + "/tag/" + tag) }
    };

    private static HttpResponseMessage Text(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Handler(Func<Uri, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            await Task.Yield();
            if (request.RequestUri!.AbsolutePath.EndsWith(".zip", StringComparison.Ordinal))
                Assert.Equal(HttpMethod.Head, request.Method);
            return handle(request.RequestUri);
        }
    }
}
