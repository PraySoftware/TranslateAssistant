using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using System.Diagnostics;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Desktop;

public sealed partial class ProviderWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private bool enabled;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? testing;
    private readonly HttpClient? modelClient;
    internal bool Deleted { get; private set; }
    public ProviderWindow() : this(null) { }

    internal ProviderWindow(AiProvider? existing, HttpClient? modelClient = null)
    {
        this.modelClient = modelClient;
        InitializeComponent();
        Heading.Text = existing == null ? Ui.Text("添加服务") : Ui.Text("编辑服务");
        Kind.ItemsSource = new[] { "DeepSeek", Ui.Text("阿里云百炼"), "OpenAI", "Anthropic" };
        Kind.SelectedIndex = (int)(existing?.Kind ?? ProviderKind.DeepSeek);
        Kind.IsEnabled = existing == null;
        DeleteButton.IsVisible = existing != null;
        Populate(existing ?? AiProvider.DeepSeek(""));
        Kind.SelectionChanged += (_, _) =>
        {
            if (Kind.SelectedIndex < 0) return;
            Populate(AiProvider.Preset((ProviderKind)Kind.SelectedIndex));
            RefreshModels();
        };
        // Invalidate credentials before a changed endpoint can start discovery.
        Address.PropertyChanged += (_, e) =>
        {
            if (e.Property != TextBox.TextProperty) return;
            Secret.Text = "";
            RefreshModels();
        };
        Secret.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) RefreshModels();
        };
        ModelId.PropertyChanged += (_, e) =>
        {
            if (e.Property == ComboBox.TextProperty) ResetTest();
        };
        foreach (var box in new[] { Secret, AccessId, AccessSecret })
            box.TextChanged += (_, _) => Amount.Text = "";
        Opened += (_, _) => RefreshModels();
        Closed += (_, _) => { lifetime.Cancel(); lifetime.Dispose(); };
    }

    private void Populate(AiProvider p)
    {
        enabled = p.Enabled;
        LabelBox.Text = p.Name;
        Address.IsReadOnly = Billing.IsVisible = p.Kind is ProviderKind.DeepSeek or ProviderKind.Bailian;
        Aliyun.IsVisible = p.Kind == ProviderKind.Bailian;
        Address.Text = p.BaseUrl;
        ModelId.Text = p.Model;
        Secret.Text = p.ApiKey;
        Secret.PlaceholderText = p.Kind == ProviderKind.DeepSeek ? Ui.Text("留空读取 DEEPSEEK_API_KEY") : "";
        Images.IsChecked = p.Images;
        AccessId.Text = p.AccessKeyId;
        AccessSecret.Text = p.AccessKeySecret;
        Amount.Text = Problem.Text = "";
        Problem.IsVisible = false;
    }

    private AiProvider Read() => new((ProviderKind)Kind.SelectedIndex, LabelBox.Text?.Trim() ?? "",
        Address.Text?.Trim() ?? "", ModelId.Text?.Trim() ?? "", Secret.Text?.Trim() ?? "", enabled,
        Images.IsChecked == true, AccessId.Text?.Trim() ?? "", AccessSecret.Text?.Trim() ?? "");

    private void Accept(object? sender, RoutedEventArgs args)
    {
        var provider = Read();
        if (!provider.IsValid())
        {
            Problem.IsVisible = true;
            Problem.Text = Ui.Text("请检查名称、模型 ID 和密钥。接口地址需使用 HTTPS，本机可使用 HTTP。");
            Problem.BringIntoView();
            return;
        }
        Close(provider);
    }

    private static AiProvider WithKey(AiProvider p) => p.Kind == ProviderKind.DeepSeek && p.ApiKey == "" ?
        p with { ApiKey = Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")?.Trim() ?? "" } : p;

    private void SetModels(string[] ids)
    {
        // A late list must not replace a saved or manually typed model.
        var text = ModelId.Text;
        ModelId.ItemsSource = ids;
        ModelId.Text = text;
    }

    private async void RefreshModels()
    {
        if (!IsVisible || lifetime.IsCancellationRequested) return;
        loading?.Cancel();
        ResetTest();
        SetModels([]);
        ModelStatus.Text = "";
        Problem.IsVisible = false;
        var p = WithKey(Read());
        if (!p.CanConnect) return;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loading = request;
        try
        {
            await Task.Delay(500, request.Token);
            ModelStatus.Text = Ui.Text("正在获取模型…");
            var ids = await ProviderModels.ListAsync(p, request.Token, modelClient);
            if (request.IsCancellationRequested) return;
            SetModels(ids);
            ModelStatus.Text = ids.Length == 0 ? Ui.Text("模型列表为空，可手动输入 ID") : Ui.Format($"可选模型 {ids.Length} 个");
        }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            ModelStatus.Text = Ui.Text("无法获取列表，可手动输入 ID") +
                (ex is HttpRequestException { StatusCode: { } code } ? $" · HTTP {(int)code}" : "");
        }
        finally { if (loading == request) loading = null; }
    }

    private void ResetTest()
    {
        testing?.Cancel();
        TestButton.IsEnabled = true;
        TestStatus.IsVisible = false;
    }

    private async void TestConnection(object? sender, RoutedEventArgs args)
    {
        var p = WithKey(Read());
        TestStatus.IsVisible = true;
        TestStatus.Foreground = App.Brush("ReaderError");
        if (!p.CanConnect || !AiProvider.IsModelId(p.Model))
        {
            TestStatus.Text = Ui.Text("请检查接口地址、API 密钥和模型 ID。");
            return;
        }
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        testing = request;
        TestButton.IsEnabled = false;
        TestStatus.Foreground = App.Brush("ReaderMuted");
        TestStatus.Text = Ui.Text("正在测试连接…");
        var timer = Stopwatch.StartNew();
        try
        {
            await ProviderModels.TestAsync(p, request.Token, modelClient);
            if (request.IsCancellationRequested) return;
            TestStatus.Foreground = App.Brush("ReaderAccent");
            TestStatus.Text = Ui.Text("连接成功") + $" · {timer.ElapsedMilliseconds} ms";
        }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            TestStatus.Foreground = App.Brush("ReaderError");
            TestStatus.Text = Ui.Text("连接失败") + " · " + (ex is ProviderFailure ? Ui.Text(ex.Message) : Ui.Text("请检查接口地址和 API 密钥。"));
        }
        finally
        {
            if (testing == request) { testing = null; TestButton.IsEnabled = true; }
        }
    }

    private async void Balance(object? sender, RoutedEventArgs args)
    {
        var p = Read();
        var query = WithKey(p);
        if (query.Kind == ProviderKind.Bailian ? query.AccessKeyId == "" || query.AccessKeySecret == "" : query.ApiKey == "")
        {
            Amount.Text = Ui.Text("请先填写余额查询凭据。");
            if (Aliyun.IsVisible) Aliyun.IsExpanded = true;
            return;
        }
        Amount.Text = Ui.Text("正在查询…");
        BalanceButton.IsEnabled = false;
        try
        {
            string result = await ProviderBalance.QueryAsync(query, lifetime.Token);
            if (p == Read()) Amount.Text = (p.Kind == ProviderKind.Bailian ? Ui.Text("账户可用额度") + "  " : "") + result;
        }
        catch (Exception ex)
        {
            if (p == Read()) Amount.Text = Ui.Text("余额查询失败，请检查凭据、权限和网络。") +
                (ex is InvalidOperationException && ex.Message.StartsWith("HTTP ", StringComparison.Ordinal) ? " " + ex.Message : "");
        }
        finally { BalanceButton.IsEnabled = true; }
    }

    private void Remove(object? sender, RoutedEventArgs args) { Deleted = true; Close(); }
    private void Cancel(object? sender, RoutedEventArgs args) => Close();
}
