using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Diagnostics;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Desktop;

internal sealed class UpdateInstallerWindow : Window
{
    private bool installing = true;

    public UpdateInstallerWindow(string stagingRoot)
    {
        Classes.Add("material");
        Title = Ui.Text("安装更新");
        Width = 485;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = App.Brush("ReaderSurface");
        Foreground = App.Brush("ReaderInk");

        var heading = new TextBlock { Text = Ui.Text("正在更新 TranslateAssistant"), FontSize = 20, FontWeight = FontWeight.SemiBold };
        var status = new TextBlock { Text = Ui.Text("等待当前应用退出…"), TextWrapping = TextWrapping.Wrap };
        var progress = new ProgressBar { Height = 6, Maximum = 1, IsIndeterminate = true };
        var reopen = new Button { Content = Ui.Text("打开旧版本"), Classes = { "primary" }, IsVisible = false };
        var close = new Button { Content = Ui.Text("关闭"), Classes = { "secondary" }, IsVisible = false };
        Content = new StackPanel
        {
            Spacing = 14, Margin = new Thickness(24),
            Children =
            {
                heading, status, progress,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Right, Children = { reopen, close } }
            }
        };
        Closing += (_, args) => args.Cancel = installing;
        close.Click += (_, _) => Close();
        Opened += async (_, _) =>
        {
            WindowsUpdatePlan? plan = null;
            bool parentExited = false;
            using var trace = App.Log.Begin("更新", "安装并重启");
            try
            {
                plan = WindowsUpdateInstaller.Load(stagingRoot);
                await WindowsUpdateInstaller.WaitForParentAsync(plan);
                parentExited = true;
                progress.IsIndeterminate = false;
                status.Text = Ui.Text("正在替换应用文件…");
                var reporter = new Progress<double>(fraction =>
                {
                    if (fraction < 1)
                        status.Text = Ui.Format($"正在安装更新… {fraction:P0}");
                    else
                        status.Text = Ui.Text("正在重新启动应用…");
                    progress.Value = fraction;
                });
                await Task.Run(() => WindowsUpdateInstaller.ApplyAsync(plan, reporter, async () =>
                {
                    using var newApp = WindowsUpdateInstaller.Restart(plan, cleanup: true);
                    await Task.Delay(1000).ConfigureAwait(false);
                    if (newApp.HasExited)
                        throw new IOException(Ui.Text("更新后的应用未能启动。"));
                }));
                trace.Complete();
                installing = false;
                Close();
            }
            catch (Exception error)
            {
                installing = false;
                trace.Fail(error);
                progress.IsVisible = false;
                heading.Text = Ui.Text("安装更新失败");
                status.Text = error is OperationCanceledException
                    ? Ui.Text("应用未能及时退出。关闭它后可以重新运行更新。")
                    : Ui.Format($"安装更新失败。{error.Message}");
                close.IsVisible = true;
                if (parentExited && plan is not null && error is not AggregateException)
                {
                    reopen.IsVisible = true;
                    reopen.Click += (_, _) =>
                    {
                        try
                        {
                            using var oldApp = WindowsUpdateInstaller.Restart(plan, cleanup: true);
                            Close();
                        }
                        catch (Exception launchError)
                        {
                            App.Log.Write("更新", "重新启动旧版本", "失败", level: LogLevel.Error, error: launchError);
                            status.Text = launchError.Message;
                        }
                    };
                }
            }
        };
    }
}
