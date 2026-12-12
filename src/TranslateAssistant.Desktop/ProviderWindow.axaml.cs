using Avalonia.Controls;
using Avalonia;
using Avalonia.Interactivity;
using Avalonia.Input;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Desktop;

public sealed partial class ProviderWindow : Window
{
    private readonly CancellationTokenSource lifetime = new();
    private bool enabled;
    private CancellationTokenSource? loading;
    private string[] modelIds = [];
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
        Kind.SelectionChanged += (_, _) => Populate(AiProvider.Preset((ProviderKind)Kind.SelectedIndex));
        // Changing an endpoint must never silently forward the old credential.
        Address.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBox.TextProperty) Secret.Text = "";
        };
        foreach (var box in new[] { Secret, AccessId, AccessSecret })
            box.TextChanged += (_, _) => Amount.Text = "";
        KeyDown += (_, e) =>
        {
            if (Picker.IsVisible && e.Key == Key.Escape) { ClosePicker(); e.Handled = true; }
        };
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

    private async void OpenModels(object? sender, RoutedEventArgs args)
    {
        // Discovery must work before a model or display name has been chosen.
        var p = WithKey(Read());
        if (!p.IsValidEndpoint() || p.ApiKey.Length == 0 && !new Uri(p.BaseUrl).IsLoopback)
        {
            Problem.Text = Ui.Text("请检查接口地址和 API 密钥。");
            Problem.IsVisible = true;
            Problem.BringIntoView();
            return;
        }
        Problem.IsVisible = false;
        Form.IsVisible = false;
        Picker.IsVisible = true;
        ModelSearch.Text = "";
        ModelSearch.Focus();
        await FetchModels(p);
    }

    private async void RefreshModels(object? sender, RoutedEventArgs args) =>
        await FetchModels(WithKey(Read()));

    private async Task FetchModels(AiProvider p)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loading = request;
        Reload.IsEnabled = false;
        modelIds = [];
        Models.ItemsSource = null;
        ModelCount.Text = "";
        ModelStatus.Text = Ui.Text("正在查询…");
        try
        {
            var fetched = await ProviderModels.ListAsync(p, request.Token, modelClient);
            if (request.IsCancellationRequested) return;
            modelIds = fetched;
            if (modelIds.Length == 0) ModelStatus.Text = Ui.Text("服务未返回可选模型，可返回手动填写模型 ID。");
            else ShowMatches();
        }
        catch (Exception ex)
        {
            if (request.IsCancellationRequested) return;
            ModelStatus.Text = Ui.Text("获取失败，请检查接口地址和密钥，或返回手动填写模型 ID。") +
                (ex is HttpRequestException { StatusCode: { } code } ? $" HTTP {(int)code}" : "");
        }
        finally
        {
            if (loading == request) { loading = null; Reload.IsEnabled = true; }
        }
    }

    private void FilterModels(object? sender, TextChangedEventArgs args)
    {
        if (modelIds.Length != 0) ShowMatches();
    }

    private void ShowMatches()
    {
        string query = ModelSearch.Text?.Trim() ?? "";
        var matches = modelIds.Where(id => id.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        ModelCount.Text = $"{matches.Length} / {modelIds.Length}";
        ModelStatus.Text = matches.Length == 0 ? Ui.Text("没有匹配的模型") : "";
        Models.ItemsSource = matches;
        Models.SelectedItem = matches.FirstOrDefault(id => id == ModelId.Text);
        if (Models.SelectedItem != null) Models.ScrollIntoView(Models.SelectedItem);
    }

    private void ModelSelected(object? sender, SelectionChangedEventArgs args) =>
        UseModel.IsEnabled = Models.SelectedItem is string;

    private void ModelKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter) { ChooseModel(sender, args); args.Handled = true; }
    }

    private void ChooseModel(object? sender, RoutedEventArgs args)
    {
        if (Models.SelectedItem is not string id) return;
        ModelId.Text = id;
        ClosePicker();
    }

    private void Back(object? sender, RoutedEventArgs args) => ClosePicker();

    private void ClosePicker()
    {
        loading?.Cancel();
        Picker.IsVisible = false;
        Form.IsVisible = true;
        GetModels.Focus();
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
