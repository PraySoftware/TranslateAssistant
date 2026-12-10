using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Diagnostics;

namespace TranslateAssistant.Desktop;

public sealed partial class ApplicationLogWindow : Window
{
    private readonly ApplicationLog? log;
    private IReadOnlyList<ApplicationLogEntry> entries = [];
    private bool refreshing;

    public ApplicationLogWindow() => InitializeComponent();

    internal ApplicationLogWindow(ApplicationLog log) : this()
    {
        this.log = log;
        LogLocation.Text = log.DirectoryPath;
        ToolTip.SetTip(LogLocation, log.DirectoryPath);
        LevelFilter.SelectedIndex = 0;
        Opened += async (_, _) => await Refresh();
    }

    private async void RefreshClicked(object? sender, RoutedEventArgs e) => await Refresh();

    private async Task Refresh()
    {
        if (log is null || refreshing)
            return;
        refreshing = true;
        RefreshButton.IsEnabled = ExportButton.IsEnabled = false;
        try
        {
            entries = await Task.Run(log.Read);
            string? oldCategory = CategoryFilter.SelectedItem as string;
            string[] categories = [Ui.Text("全部分类"), .. entries.Select(entry => Ui.Text(entry.Category)).Distinct().Order(StringComparer.CurrentCulture)];
            CategoryFilter.ItemsSource = categories;
            CategoryFilter.SelectedIndex = Math.Max(0, Array.IndexOf(categories, oldCategory));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusLine.Text = Ui.Format($"读取应用日志失败。{error.Message}");
            return;
        }
        finally
        {
            refreshing = false;
            RefreshButton.IsEnabled = true;
            ExportButton.IsEnabled = entries.Count > 0;
        }
        ApplyFilters();
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e) => ApplyFilters();
    private void SearchChanged(object? sender, TextChangedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (log is null || refreshing)
            return;
        int level = LevelFilter.SelectedIndex - 1;
        string? category = CategoryFilter.SelectedIndex > 0 ? CategoryFilter.SelectedItem as string : null;
        string search = SearchBox.Text?.Trim() ?? "";
        var selected = (Entries.SelectedItem as ApplicationLogRow)?.Entry;
        ApplicationLogRow[] rows = [.. entries.Reverse()
            .Where(entry => (level < 0 || (int)entry.Level == level) && (category is null || Ui.Text(entry.Category) == category))
            .Select(entry => new ApplicationLogRow(entry))
            .Where(row => search.Length == 0 || row.Description.Contains(search, StringComparison.OrdinalIgnoreCase))];
        Entries.ItemsSource = rows;
        Entries.SelectedItem = rows.FirstOrDefault(row => row.Entry == selected) ?? rows.FirstOrDefault();
        StatusLine.Text = entries.Count == 0 ? Ui.Text("暂无应用日志。") : Ui.Format($"显示 {rows.Length} 条，共 {entries.Count} 条");
    }

    private void EntryChanged(object? sender, SelectionChangedEventArgs e) =>
        EntryDetail.Text = (Entries.SelectedItem as ApplicationLogRow)?.Description;

    private async void ExportClicked(object? sender, RoutedEventArgs e)
    {
        if (log is null)
            return;
        ExportButton.IsEnabled = false;
        try
        {
            using IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Ui.Text("导出全部应用日志"),
                SuggestedFileName = $"TranslateAssistant-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl",
                DefaultExtension = "jsonl",
                FileTypeChoices = [new FilePickerFileType("JSON Lines") { Patterns = ["*.jsonl"] }],
                ShowOverwritePrompt = true
            });
            if (file is null)
                return;
            var snapshot = await Task.Run(log.Read);
            string path = file.TryGetLocalPath() ?? throw new IOException(Ui.Text("请选择本机磁盘上的日志保存位置。"));
            string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".translate-assistant-log-{Guid.NewGuid():N}.tmp");
            try
            {
                await File.WriteAllLinesAsync(temporary, snapshot.Select(ApplicationLog.ToJsonLine));
                File.Move(temporary, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporary);
            }
            StatusLine.Text = Ui.Format($"已导出 {snapshot.Count} 条日志。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            StatusLine.Text = Ui.Format($"导出应用日志失败。{error.Message}");
        }
        finally
        {
            ExportButton.IsEnabled = entries.Count > 0;
        }
    }
}

public sealed record ApplicationLogRow(ApplicationLogEntry Entry)
{
    public string Time => Entry.Timestamp.ToLocalTime().ToString("MM-dd HH:mm:ss.fff");
    public string LevelLabel => Entry.Level switch { LogLevel.Error => Ui.Text("错误"), LogLevel.Warning => Ui.Text("警告"), _ => Ui.Text("信息") };
    public string Category => Ui.Text(Entry.Category);
    public string Action => Ui.Text(Entry.Action);
    public string Result => Ui.Text(Entry.Result);
    public string Description => string.Join("\n", new string?[]
    {
        $"{Entry.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff zzz} · {LevelLabel} · {Category} · {Action} · {Result}",
        Ui.Format($"会话 {Entry.Session}"),
        Entry.OperationId is { } id ? Ui.Format($"追踪编号 {id}") : null,
        Entry.ElapsedMilliseconds is { } elapsed ? Ui.Format($"用时 {elapsed} ms") : null,
        Entry.Detail,
        Entry.Error
    }.Where(line => !string.IsNullOrWhiteSpace(line)));
}
