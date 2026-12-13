using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class QaWindow : Window
{
    private readonly DocumentSession owner = null!;
    private readonly Func<QaIssue, Task> navigate = null!;
    private IReadOnlyList<QaIssue> issues = [];
    private readonly QaOptions? options;

    public QaWindow() => InitializeComponent();

    internal QaWindow(DocumentSession owner, Func<QaIssue, Task> navigate, QaOptions? options = null) : this()
    {
        this.owner = owner;
        this.options = options;
        this.navigate = navigate;
        RuleFilter.ItemsSource = new[] { Ui.Text("全部问题"), Ui.Text("锁定术语漏用"), Ui.Text("未填写译文"),
            Ui.Text("未消解 OCR 差异"), Ui.Text("数字缺失"), Ui.Text("括号或引号不配对") };
        RuleFilter.SelectedIndex = 0;
        Recheck();
    }

    private void RecheckClicked(object? sender, RoutedEventArgs e) => Recheck();
    internal void Recheck()
    {
        issues = owner.RunQualityCheck(options);
        RefreshIssues();
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e) => RefreshIssues();
    private void RefreshIssues()
    {
        if (IssueList is null) return;
        IssueList.Children.Clear();
        var filtered = issues.Where(issue => RuleFilter.SelectedIndex <= 0 || (int)issue.Rule == RuleFilter.SelectedIndex - 1).ToArray();
        SummaryText.Text = Ui.Format($"显示 {filtered.Length} / {issues.Count} 个问题");
        foreach (var issue in filtered)
        {
            var badges = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            badges.Children.Add(new Border { Classes = { "mdTonalCard" }, Padding = new Thickness(7, 3), Child = new TextBlock
            {
                Text = issue.Severity == QaSeverity.Error ? Ui.Text("错误") : Ui.Text("警告"),
                Foreground = App.Brush(issue.Severity == QaSeverity.Error ? "ReaderError" : "ReaderAccent")
            } });
            badges.Children.Add(new TextBlock { Text = Ui.Format($"第 {issue.Page + 1} 页"), VerticalAlignment = VerticalAlignment.Center });
            var row = new Button
            {
                Classes = { "secondary" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12),
                Content = new StackPanel { Spacing = 6, Children =
                {
                    badges,
                    new TextBlock { Text = Ui.Text(issue.Summary), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = issue.Detail, Foreground = App.Brush("ReaderMuted"), TextWrapping = TextWrapping.Wrap }
                } }
            };
            row.Click += async (_, _) => await navigate(issue);
            IssueList.Children.Add(row);
        }
    }
}
