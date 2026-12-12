using Avalonia.Controls;
using Avalonia.VisualTree;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Tests;

public sealed class ProviderTests
{
    private static readonly AiProvider Custom = AiProvider.Preset(ProviderKind.OpenAI) with
        { Name = "Custom", ApiKey = "open-key", BaseUrl = "https://gateway.invalid/prefix/v1/chat/completions", Model = "test" };
    private static readonly AiProvider Anthropic = AiProvider.Preset(ProviderKind.Anthropic) with
        { ApiKey = "ant-key", BaseUrl = "https://anthropic.invalid/" };
    private static readonly AiProvider Ali = AiProvider.Preset(ProviderKind.Bailian) with
        { ApiKey = "dash-key", AccessKeyId = "ram-id", AccessKeySecret = "secret" };

    private static AssistantConversation Start(AssistantTask task) =>
        AssistantConversation.Start("id", task, "original", "paddle", "surya", "中文", "instructions", []);

    internal sealed class Handler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request, ++Calls));
    }

    private static HttpResponseMessage Response(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    private static HttpResponseMessage OpenAI(string answer) =>
        Response(new { choices = new[] { new { message = new { content = answer } } } });
    private static HttpResponseMessage Messages(string answer) =>
        Response(new { content = new[] { new { type = "thinking", text = "ignored" }, new { type = "text", text = answer } } });

    [Fact]
    public async Task ConnectivityChecksTheSelectedModelWithoutSendingBillingCredentialsOrUsingFallback()
    {
        foreach (var p in new[] { Custom, Ali, Anthropic, AiProvider.DeepSeek("key") })
        {
            var handler = new Handler((request, _) =>
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal(p.Endpoint(), request.RequestUri);
                using var json = JsonDocument.Parse(request.Content!.ReadAsStream());
                Assert.Equal(p.Model, json.RootElement.GetProperty("model").GetString());
                Assert.DoesNotContain("ram-id", request.ToString() + json.RootElement);
                return p.Kind == ProviderKind.Anthropic ? Messages("ok") : OpenAI("ok");
            });
            using var client = new HttpClient(handler);
            await ProviderModels.TestAsync(p, default, client);
            Assert.Equal(1, handler.Calls);
        }
        using var rejected = new HttpClient(new Handler((_, _) => new(HttpStatusCode.Unauthorized)));
        var failure = await Assert.ThrowsAsync<ProviderFailure>(() => ProviderModels.TestAsync(Custom, default, rejected));
        Assert.Equal("HTTP 401", failure.Message);
        using var empty = new HttpClient(new Handler((_, _) => OpenAI("")));
        await Assert.ThrowsAsync<ProviderFailure>(() => ProviderModels.TestAsync(Custom, default, empty));
    }

    [Fact]
    public void CredentialBundlePreservesOrderAndMigratesLegacyKey()
    {
        AiProvider[] items = [Anthropic, Ali, Custom with { Enabled = false }];
        Assert.Equal(items, AssistantCredentialStore.Decode(AssistantCredentialStore.Encode(items)));
        Assert.Empty(AssistantCredentialStore.Decode(AssistantCredentialStore.Encode([])));
        Assert.Equal(AiProvider.DeepSeek("legacy"), Assert.Single(AssistantCredentialStore.Decode("legacy")));
        Assert.DoesNotContain(Ali.AccessKeySecret, Ali.ToString());
        Assert.DoesNotContain(Ali.ApiKey, Ali.ToString());
        Assert.False((Ali with { BaseUrl = Custom.BaseUrl }).Ready);
        Assert.False((Custom with { BaseUrl = "http://remote.invalid" }).Ready);
        Assert.False((Custom with { BaseUrl = "https://user:password@remote.invalid/" }).Ready);
        Assert.True((Custom with { BaseUrl = "http://localhost:8090/v1", ApiKey = "" }).Ready);
    }

    [Fact]
    public void LinuxUpgradesToSeparatePrivateFileAndHonorsDeletion()
    {
        if (!OperatingSystem.IsLinux()) return;
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var legacy = Path.Combine(dir.FullName, "deepseek.credential");
            var bundle = Path.Combine(dir.FullName, "ai-providers.credential");
            File.WriteAllText(legacy, "old-key");
            var store = new AssistantCredentialStore(dir.FullName);
            var first = Assert.Single(store.LoadProviders());
            Assert.Equal(AiProvider.DeepSeek("old-key"), first);
            Assert.Throws<InvalidDataException>(() => store.SaveProviders([Custom with { BaseUrl = "" }]));
            Assert.Equal("old-key", File.ReadAllText(legacy));
            store.SaveProviders([Ali, first]);
            Assert.False(File.Exists(legacy));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(bundle));
            Assert.Equal(new[] { Ali, first }, new AssistantCredentialStore(dir.FullName).LoadProviders());
            store.SaveProviders([]);
            Assert.Empty(new AssistantCredentialStore(dir.FullName).LoadProviders());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task DiscoveryUsesOnlyTheSelectedEndpointAndKey()
    {
        foreach (var (provider, url) in new[]
        {
            (Custom, "https://gateway.invalid/prefix/v1/models"),
            (Ali, "https://dashscope.aliyuncs.com/compatible-mode/v1/models"),
            (AiProvider.DeepSeek("ds-key"), "https://api.deepseek.com/models")
        })
        {
            using var client = new HttpClient(new Handler((request, _) =>
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal(url, request.RequestUri!.AbsoluteUri);
                Assert.Equal("Bearer " + provider.ApiKey, request.Headers.Authorization!.ToString());
                Assert.DoesNotContain("ram-id", request.ToString());
                Assert.DoesNotContain("secret", request.ToString());
                return Response(new { data = new[] { new { id = "b" }, new { id = "name/id" }, new { id = "a" },
                    new { id = "a" }, new { id = "bad id" } } });
            }));
            var result = await ProviderModels.ListAsync(provider with { Model = "", Name = "", Enabled = false }, default, client);
            Assert.Equal(new[] { "a", "b", "name/id" }, result);
        }
    }

    [Fact]
    public async Task AnthropicDiscoveryPagesOnSameHostAndRejectsRepeatedCursor()
    {
        using var client = new HttpClient(new Handler((request, number) =>
        {
            Assert.Equal("https://anthropic.invalid/v1/models" + (number == 1 ? "" : "?after_id=a%2Fb"), request.RequestUri!.AbsoluteUri);
            Assert.Equal("ant-key", request.Headers.GetValues("x-api-key").Single());
            Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
            Assert.Null(request.Headers.Authorization);
            return Response(new { data = new[] { new { id = "m" + number } }, has_more = number == 1, last_id = "a/b" });
        }));
        Assert.Equal(new[] { "m1", "m2" }, await ProviderModels.ListAsync(Anthropic, default, client));
        using var looping = new HttpClient(new Handler((_, _) =>
            Response(new { data = Array.Empty<object>(), has_more = true, last_id = "same" })));
        await Assert.ThrowsAsync<JsonException>(() => ProviderModels.ListAsync(Anthropic, default, looping));
    }

    [Fact]
    public async Task OfficialOpenAiUsesCompletionTokenLimitWithoutChangingCompatibleGateways()
    {
        using var client = new HttpClient(new Handler((request, number) =>
        {
            using var json = JsonDocument.Parse(request.Content!.ReadAsStream());
            var body = json.RootElement;
            Assert.Equal(number == 1, body.TryGetProperty("max_completion_tokens", out _));
            Assert.Equal(number == 2, body.TryGetProperty("max_tokens", out _));
            return OpenAI("""{"answer":"ok","options":[]}""");
        }));
        var assistant = new DeepSeekClient(client);
        foreach (var item in new[] { AiProvider.Preset(ProviderKind.OpenAI) with { Model = "gpt-5", ApiKey = "key" }, Custom })
            await assistant.ReplyAsync([item], Start(AssistantTask.Chat), "prompt", [], AssistantThinkingEffort.Off, default);
    }

    [Fact]
    public async Task ModelDiscoveryCanBeCancelledAndDoesNotFollowServiceErrors()
    {
        var handler = new Handler((_, _) => new(HttpStatusCode.Unauthorized));
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProviderModels.ListAsync(Anthropic, new CancellationToken(true), client));
        Assert.Equal(0, handler.Calls);
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => ProviderModels.ListAsync(Anthropic, default, client));
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(402)]
    [InlineData(429)]
    [InlineData(500)]
    public async Task FallbackKeepsImageAndHistoryButSwitchesProtocolAndCredentials(int status)
    {
        var handler = new Handler((request, call) =>
        {
            using var json = JsonDocument.Parse(request.Content!.ReadAsStream());
            var root = json.RootElement;
            if (call == 1)
            {
                Assert.Equal(Custom.BaseUrl, request.RequestUri!.AbsoluteUri);
                Assert.Equal("open-key", request.Headers.Authorization!.Parameter);
                Assert.False(root.TryGetProperty("thinking", out _));
                Assert.Equal("system", root.GetProperty("messages")[0].GetProperty("role").GetString());
                return new((HttpStatusCode)status);
            }
            Assert.Equal("https://anthropic.invalid/v1/messages", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            Assert.Equal("ant-key", request.Headers.GetValues("x-api-key").Single());
            Assert.Equal("2023-06-01", request.Headers.GetValues("anthropic-version").Single());
            Assert.Contains("instructions", root.GetProperty("system").GetString());
            var messages = root.GetProperty("messages");
            Assert.Equal(3, messages.GetArrayLength());
            Assert.Equal("follow", messages[2].GetProperty("content").GetString());
            Assert.Equal("AQID", messages[0].GetProperty("content")[2].GetProperty("source").GetProperty("data").GetString());
            return Messages("""{"answer":"ok","options":[]}""");
        });
        using var client = new HttpClient(handler);
        var conversation = Start(AssistantTask.OcrReview) with { Turns = [new("prior", new("yes", []))] };
        var reply = await new DeepSeekClient(client).ReplyAsync([Ali with { Enabled = false }, Ali with { Images = false },
            Custom, Anthropic, Ali], conversation, "follow", [new(0, [1,2,3])], AssistantThinkingEffort.High, default);
        Assert.Equal("ok", reply.Value.Answer);
        Assert.Equal(Anthropic, reply.Provider);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task TimeoutAndMalformedModelRepliesFallThroughWithoutLeakingBillingSecrets()
    {
        var handler = new Handler((request, call) =>
        {
            if (call == 1) throw new TaskCanceledException();
            if (call == 2) return OpenAI("""{"answer":"one","options":[]}""");
            Assert.Equal("https://dashscope.aliyuncs.com/compatible-mode/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal(Ali.ApiKey, request.Headers.Authorization!.Parameter);
            Assert.DoesNotContain(Ali.AccessKeySecret, request.Headers.ToString());
            Assert.DoesNotContain(Ali.AccessKeyId, request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            return OpenAI("""{"answer":"ok","options":[{"text":"A","explanation":"1"},{"text":"B","explanation":"2"}]}""");
        });
        using var client = new HttpClient(handler);
        var result = await new DeepSeekClient(client).ReplyAsync([AiProvider.DeepSeek("first"), Custom, Ali],
            Start(AssistantTask.Translation), "translate", [], AssistantThinkingEffort.High, default);
        Assert.Equal(Ali, result.Provider);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task CancellationStopsAllForwardingAndAllFailuresAreRedacted()
    {
        using var stop = new CancellationTokenSource();
        var handler = new Handler((_, number) =>
        {
            if (number == 1) stop.Cancel();
            return new(HttpStatusCode.Unauthorized) { Content = new StringContent("private text") };
        });
        using var client = new HttpClient(handler);
        var chat = new DeepSeekClient(client);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat.ReplyAsync([Custom, Anthropic],
            Start(AssistantTask.Chat), "question", [], AssistantThinkingEffort.Off, stop.Token));
        Assert.Equal(1, handler.Calls);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => chat.ReplyAsync([Custom, Anthropic],
            Start(AssistantTask.Chat), "question", [], AssistantThinkingEffort.Off, default));
        Assert.Contains("Custom · HTTP 401", error.Message);
        Assert.Contains("Anthropic · HTTP 401", error.Message);
        Assert.DoesNotContain("private text", error.Message);
        Assert.DoesNotContain(Custom.ApiKey, error.ToString());
    }

    [Fact]
    public async Task AnalysisUsesNextProviderAndAvoidsFailedServiceInLaterStages()
    {
        var handler = new Handler((request, call) => call == 1 ? new(HttpStatusCode.BadGateway)
            : Messages("""{"segments":[{"surface":"hello"}]}"""));
        using var client = new HttpClient(handler);
        var model = new DeepSeekAnalysisModel([Custom, Anthropic], client);
        var input = new SegmentStageInput(AnalysisLanguage.English, "hello", [], [], "zh");
        for (int i = 0; i < 2; i++)
            Assert.Equal("hello", (await model.SegmentAsync(input, default)).Segments![0].Surface);
        Assert.Equal(3, handler.Calls);
        Assert.NotEqual(model.ModelName, new DeepSeekAnalysisModel([Anthropic, Custom]).ModelName);
        Assert.Equal(Anthropic.ToString(), model.UsedProviders);
    }

    [Fact]
    public async Task BalanceQueriesUseSeparateOriginsCredentialsAndCurrencies()
    {
        using var signed = ProviderBalance.CreateRequest(Ali, DateTimeOffset.Parse("2026-01-01T00:00:00Z"), "nonce");
        Assert.Contains("Signature=46f6b536fbe4eb39088598d02cf869725dbb928108e23186aa6e246f90d37848",
            signed.Headers.GetValues("Authorization").Single());
        using var client = new HttpClient(new Handler((r, call) =>
        {
            if (call == 1)
            {
                Assert.Equal("https://business.aliyuncs.com/", r.RequestUri!.AbsoluteUri);
                Assert.DoesNotContain(Ali.ApiKey, r.Headers.ToString());
                Assert.DoesNotContain(Ali.AccessKeySecret, r.Headers.ToString());
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"Success":true,"Data":{"AvailableAmount":"10.00","Currency":"CNY"}}""") };
            }
            Assert.Equal("https://api.deepseek.com/user/balance", r.RequestUri!.AbsoluteUri);
            Assert.Equal("ds-key", r.Headers.Authorization!.Parameter);
            return Response(new { balance_infos = new[] { new { total_balance = "2.30", currency = "USD" } } });
        }));
        Assert.Equal("10.00 CNY", await ProviderBalance.QueryAsync(Ali, default, client));
        Assert.Equal("2.30 USD", await ProviderBalance.QueryAsync(AiProvider.DeepSeek("ds-key"), default, client));
    }
}

[Collection("Word UI")]
public sealed class ProviderWindowTests(WordUiFixture ui) : IClassFixture<WordUiFixture>
{
    private static void PumpUntil(Func<bool> condition)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.Elapsed < TimeSpan.FromSeconds(5))
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        Assert.True(condition());
    }

    [Fact]
    public Task AutoLoadDebouncesEditsAndPreservesManualModel() => ui.Session.Dispatch(() =>
    {
        string? tested = null;
        var handler = new ProviderTests.Handler((r, _) =>
        {
            if (r.Method == HttpMethod.Get)
                return new(HttpStatusCode.OK) { Content = new StringContent("""{"data":[{"id":"alpha"},{"id":"beta"}]}""") };
            using var body = JsonDocument.Parse(r.Content!.ReadAsStream());
            tested = body.RootElement.GetProperty("model").GetString();
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"choices":[{"message":{"content":"ok"}}]}""") };
        });
        using var client = new HttpClient(handler);
        var editor = new TranslateAssistant.Desktop.ProviderWindow(AiProvider.Preset(ProviderKind.OpenAI), client);
        try
        {
            editor.Show();
            var secret = editor.FindControl<TextBox>("Secret")!;
            secret.Text = "first";
            secret.Text = "test-only";
            var model = editor.FindControl<ComboBox>("ModelId")!;
            Assert.True(model.IsEditable);
            model.Text = "custom";
            PumpUntil(() => model.ItemCount == 2);
            Assert.Equal(1, handler.Calls);
            Assert.Equal("custom", model.Text);
            model.SelectedIndex = 1;
            Assert.Equal("beta", model.Text);
            var input = model.GetVisualDescendants().OfType<TextBox>().First();
            input.Focus();
            input.Text = "manual";
            var button = editor.FindControl<Button>("TestButton")!;
            button.Focus();
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => button.IsEnabled);
            Assert.Equal("manual", tested);
            Assert.Equal(2, handler.Calls);
            Assert.True(editor.FindControl<TextBlock>("TestStatus")!.IsVisible);
            secret.Text = "";
            Assert.Equal(0, model.ItemCount);
            Assert.Equal("manual", model.Text);
            Assert.False(editor.FindControl<TextBlock>("TestStatus")!.IsVisible);
        }
        finally { editor.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task EditingAnEndpointClearsTheOldCredential() => ui.Session.Dispatch(() =>
    {
        var provider = AiProvider.Preset(ProviderKind.OpenAI) with { ApiKey = "test-only" };
        var editor = new TranslateAssistant.Desktop.ProviderWindow(provider);
        try
        {
            editor.Show();
            var secret = editor.FindControl<TextBox>("Secret")!;
            Assert.Equal(provider.ApiKey, secret.Text);
            editor.FindControl<TextBox>("Address")!.Text = "https://gateway.invalid/v1";
            Assert.True(string.IsNullOrEmpty(secret.Text));
        }
        finally { editor.Close(); }
    }, CancellationToken.None);
}
