using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private IReadOnlyList<QaIssue> qaIssues = [];
    private Task<IReadOnlyList<QaIssue>>? qaCheck;
    private int qaIssueIndex = -1;

    private async void InspectorTabsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // 筛选框和问题列表的 SelectionChanged 也会冒泡到页签。
        if (e.Source != InspectorTabs)
            return;
        if (InspectorTabs.SelectedItem is TabItem { Content: Visual tabContent })
            MaterialMotion.SlideReveal(tabContent, dx: 0, dy: 6, durationMs: 150);
        if (InspectorTabs.SelectedItem == QaTab)
            await RefreshQaTab();
        else
            qaCheck = null; // 离开后可立即编辑，返回时只接受新快照的结果。
    }

    private void ClearQaTab()
    {
        if (InspectorTabs.SelectedItem == QaTab)
            InspectorTabs.SelectedIndex = 0;
        qaCheck = null;
        qaIssues = [];
        qaIssueIndex = -1;
        QaTabFilter.SelectedIndex = 0;
        QaTabList.ItemsSource = null;
        QaTabSummary.Text = null;
        QaTabRecheck.IsEnabled = true;
    }

    private async Task RefreshQaTab()
    {
        if (session is not { } owner || busyWithFile || closing || qaCheck is not null)
            return;

        QaTabRecheck.IsEnabled = false;
        QaTabSummary.Text = Ui.Text("正在检查…");
        QaTabList.ItemsSource = null;
        var options = new QaOptions(TargetLanguageCode: DocumentSession.ResolveTargetLanguageCode(settings.AssistantTargetLanguage))
        {
            Format = Ui.Format
        };
        var check = Task.Run(() => owner.RunQualityCheck(options), owner.Lifetime);
        qaCheck = check;
        try
        {
            var issues = await check;
            // 更换文档或同步 Git 后，旧快照上的结果不再适用。
            if (qaCheck != check)
                return;
            qaIssues = issues;
            UpdateQaIssues();
        }
        catch (OperationCanceledException) when (owner.Lifetime.IsCancellationRequested) { }
        catch (ObjectDisposedException) when (owner.Lifetime.IsCancellationRequested) { }
        finally
        {
            if (qaCheck == check)
            {
                qaCheck = null;
                QaTabRecheck.IsEnabled = true;
            }
        }
    }

    private void QaTabFilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        qaIssueIndex = -1;
        if (session is not null && InspectorTabs.SelectedItem == QaTab && qaCheck is null)
            UpdateQaIssues();
    }

    private void UpdateQaIssues()
    {
        int filter = QaTabFilter.SelectedIndex;
        IReadOnlyList<QaIssue> filtered = filter <= 0 ? qaIssues :
            qaIssues.Where(issue => (int)issue.Rule == filter - 1).ToArray();
        QaTabSummary.Text = Ui.Format($"{filtered.Count}/{qaIssues.Count} 项");
        // 列表回收行时会用空数据源清除模板内容。
        QaTabList.ItemTemplate ??= new FuncDataTemplate<QaIssue>((issue, _) => issue is null ? null : MakeQaIssueRow(issue));
        QaTabList.ItemsSource = filtered;
        if (qaIssueIndex >= 0 && filtered.Count > 0)
            QaTabList.ScrollIntoView(Math.Min(qaIssueIndex, filtered.Count - 1));
    }

    private async void QaTabIssueSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (busyWithFile || closing || QaTabList.SelectedItem is not QaIssue issue)
            return;
        qaIssueIndex = QaTabList.SelectedIndex;
        QaTabList.SelectedIndex = -1;
        ResetMergeSelection();
        await NavigateSentence(issue.Entry, issue.Page, expand: true);
    }

    private static Control MakeQaIssueRow(QaIssue issue)
    {
        bool error = issue.Severity == QaSeverity.Error;
        var badge = new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8, 2),
            Background = App.Brush(error ? "ReaderErrorFill" : "ReaderSelected"),
            Child = new TextBlock
            {
                Text = error ? Ui.Text("错误") : Ui.Text("警告"),
                Foreground = App.Brush(error ? "ReaderError" : "ReaderAccent"),
                FontWeight = FontWeight.SemiBold, FontSize = 11
            }
        };
        var page = new TextBlock
        {
            Text = Ui.Format($"第 {issue.Page + 1} 页"), Classes = { "outlineMeta" },
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel
        {
            Spacing = 4, Children =
            {
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { badge, page } },
                new TextBlock { Text = issue.Summary, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = issue.Detail, Foreground = MutedText, FontSize = 12, TextWrapping = TextWrapping.Wrap }
            }
        };
        var row = new Border { Classes = { "outlineRow" }, Padding = new Thickness(8, 9), Child = content };
        AutomationProperties.SetName(row, $"{page.Text} · {issue.Summary}");
        return row;
    }
}
