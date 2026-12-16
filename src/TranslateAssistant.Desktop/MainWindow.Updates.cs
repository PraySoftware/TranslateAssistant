using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private readonly AppUpdateService updateService = new();
    private AppUpdateInfo? discoveredUpdate;
    private bool checkingUpdate;
    private bool restartingForUpdate;

    private void StartBackgroundUpdateCheck()
    {
        if (!settings.CheckUpdatesOnStartup || checkingUpdate || closing)
            return;
        _ = CheckUpdateSilentlyAsync();
    }

    private async Task CheckUpdateSilentlyAsync()
    {
        using var trace = App.Log.Begin("更新", "后台检查");
        try
        {
            AppUpdateInfo info = await updateService.CheckForUpdateAsync(token: default);
            trace.Complete(info.IsUpdateAvailable ? $"发现版本 {info.LatestVersion}" : "已是最新版本");
            if (closing || !info.IsUpdateAvailable)
                return;
            discoveredUpdate = info;
            UpdateBadgeButton.Content = Ui.Format($"↑ 新版本 {info.TagName}");
            UpdateBadgeButton.IsVisible = true;
            ToolTip.SetTip(UpdateBadgeButton, Ui.Format($"发现新版本 {info.TagName}（当前 v{info.CurrentVersion.ToString(3)}），点击查看并下载"));
        }
        catch (Exception error)
        {
            trace.Fail(error);
            // Startup update check is strictly best-effort and never interrupts the user.
        }
    }

    private async void CheckUpdateClicked(object? sender, RoutedEventArgs e) => await ShowUpdateDialogAsync();

    private async Task ShowUpdateDialogAsync()
    {
        if (closing)
            return;

        Version currentVersion = AppUpdateService.GetCurrentVersion();
        var versionRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var currentPill = new Border
        {
            Background = App.Brush("ReaderInset"),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(10, 4),
            Child = new TextBlock { Text = Ui.Format($"当前版本 v{currentVersion.ToString(3)}"), FontSize = 12, Foreground = App.Brush("ReaderSecondaryInk") }
        };
        var latestPill = new Border
        {
            Background = App.Brush("MdTonalContainer"),
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(10, 4),
            IsVisible = false
        };
        var latestText = new TextBlock { FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = App.Brush("MdOnTonalContainer") };
        latestPill.Child = latestText;
        versionRow.Children.Add(currentPill);
        versionRow.Children.Add(latestPill);

        var statusLabel = new TextBlock
        {
            Text = Ui.Text("正在从 GitHub 检查最新版本…"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = App.Brush("ReaderSecondaryInk")
        };
        var progress = new ProgressBar
        {
            Height = 4,
            Minimum = 0,
            Maximum = 1,
            IsIndeterminate = true,
            Foreground = App.Brush("ReaderAccent")
        };
        var notesText = new SelectableTextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            LineHeight = 20,
            Foreground = App.Brush("ReaderInk")
        };
        var notesCard = new Border
        {
            Classes = { "mdTonalCard" },
            Padding = new Thickness(14, 12),
            IsVisible = false,
            Child = new ScrollViewer
            {
                MaxHeight = 260,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = notesText
            }
        };

        var body = new StackPanel
        {
            Spacing = 12,
            Children = { versionRow, statusLabel, progress, notesCard }
        };

        var openGitHub = new Button { Content = Ui.Text("在 GitHub 查看"), Classes = { "quiet" }, IsVisible = false };
        var downloadButton = new Button { Content = AppUpdateService.CanApplyInPlace() ? Ui.Text("下载并安装更新") : Ui.Text("下载安装包"), Classes = { "primary" }, IsVisible = false };
        var closeButton = new Button { Content = Ui.Text("关闭"), Classes = { "secondary" }, IsDefault = true };

        Window dialog = MakeDialog(Ui.Text("检查更新"), body, openGitHub, downloadButton, closeButton);
        dialog.Width = 540;

        using var cts = new CancellationTokenSource();
        CancellationToken dialogToken = cts.Token;
        AppUpdateInfo? activeInfo = discoveredUpdate;
        DownloadedUpdate? download = null;

        dialog.Closed += (_, _) => cts.Cancel();
        closeButton.Click += (_, _) => dialog.Close();
        openGitHub.Click += (_, _) =>
        {
            string url = activeInfo?.ReleasePageUrl ?? $"https://github.com/{AppUpdateService.RepositoryOwner}/{AppUpdateService.RepositoryName}/releases";
            OpenExternalTarget(url);
        };

        downloadButton.Click += async (_, _) =>
        {
            if (activeInfo is null)
                return;
            if (download is { } package)
            {
                if (AppUpdateService.CanApplyInPlace() && package.ChecksumVerified)
                {
                    await InstallAsync(package);
                }
                else
                    OpenExternalTarget(Path.GetDirectoryName(package.ZipPath)!);
                return;
            }

            async Task InstallAsync(DownloadedUpdate package)
            {
                if (busyWithFile || runningOcr is not null || closing || IsSaving)
                {
                    statusLabel.Text = Ui.Text("请等当前识别或保存完成后再安装更新。");
                    return;
                }
                downloadButton.IsEnabled = false;
                WindowsUpdatePlan? plan = null;
                using var install = App.Log.Begin("更新", "准备安装程序");
                try
                {
                    progress.IsVisible = true;
                    progress.Value = 0;
                    statusLabel.Text = Ui.Text("正在解包更新…");
                    var reporter = new Progress<double>(fraction =>
                    {
                        if (!dialogToken.IsCancellationRequested && !progress.IsIndeterminate)
                        {
                            progress.Value = fraction;
                            statusLabel.Text = Ui.Format($"正在解包更新… {fraction:P0}");
                        }
                    });
                    plan = await WindowsUpdateInstaller.PrepareAsync(package, reporter, dialogToken);
                    if (!await ConfirmTypesettingLeave(dialog) || !await ConfirmLeave(dialog) || dialogToken.IsCancellationRequested)
                        return;
                    dialogToken.ThrowIfCancellationRequested();
                    progress.IsIndeterminate = true;
                    statusLabel.Text = Ui.Text("正在启动更新程序…");
                    await WindowsUpdateInstaller.LaunchAsync(plan with { ProjectPath = session?.ProjectPath }, dialogToken);
                    restartingForUpdate = true;
                    install.Complete();
                    dialog.Close();
                    Close();
                }
                catch (OperationCanceledException) when (dialogToken.IsCancellationRequested) { }
                catch (Exception error)
                {
                    install.Fail(error);
                    statusLabel.Text = Ui.Text("启动更新失败：") + error.Message;
                }
                finally
                {
                    if (!restartingForUpdate)
                    {
                        if (plan is not null)
                            await Task.Run(() => WindowsUpdateInstaller.Discard(plan));
                        progress.IsVisible = false;
                        progress.IsIndeterminate = false;
                        downloadButton.IsEnabled = true;
                    }
                }
            }

            downloadButton.IsEnabled = false;
            progress.IsVisible = true;
            progress.IsIndeterminate = false;
            progress.Value = 0;
            statusLabel.Text = Ui.Format($"正在下载 {activeInfo.AssetName}…");
            using var trace = App.Log.Begin("更新", "下载", $"版本 {activeInfo.LatestVersion}");
            try
            {
                var reporter = new Progress<double>(fraction =>
                {
                    progress.Value = fraction;
                    statusLabel.Text = fraction < 0.99
                        ? Ui.Format($"正在下载 {activeInfo.AssetName}… {fraction:P0}")
                        : Ui.Text("正在校验 SHA-256 完整性…");
                });
                DownloadedUpdate result = await updateService.DownloadAndVerifyAsync(activeInfo, reporter, dialogToken);
                download = result;
                trace.Complete($"SHA-256 已校验 {result.ChecksumVerified}");
                progress.IsVisible = false;
                string verifyText = result.ChecksumVerified ? Ui.Text("（SHA-256 校验通过）") : "";

                if (AppUpdateService.CanApplyInPlace() && result.ChecksumVerified)
                {
                    statusLabel.Text = Ui.Format($"下载完成{verifyText}，点击下方按钮将关闭当前程序、自动覆盖更新并重启。");
                    downloadButton.Content = Ui.Text("立即安装并重启");
                    downloadButton.IsEnabled = true;
                }
                else
                {
                    statusLabel.Text = AppUpdateService.CanApplyInPlace() && !result.ChecksumVerified
                        ? Ui.Text("安装包已下载，但未能取得 SHA-256 校验值。自动安装暂不可用。")
                        : Ui.Format($"已下载到本机{verifyText}：{result.ZipPath}");
                    downloadButton.Content = Ui.Text("打开下载目录");
                    downloadButton.IsEnabled = true;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                progress.IsVisible = false;
                trace.Fail(error);
                statusLabel.Text = Ui.Text("下载更新失败：") + error.Message;
                downloadButton.IsEnabled = true;
            }
        };

        dialog.Opened += async (_, _) =>
        {
            using var trace = App.Log.Begin("更新", "手动检查", $"当前版本 {currentVersion}");
            checkingUpdate = true;
            try
            {
                activeInfo = await updateService.CheckForUpdateAsync(currentVersion, dialogToken, includePackageSize: true);
                trace.Complete(activeInfo.IsUpdateAvailable ? $"发现版本 {activeInfo.LatestVersion}" : "已是最新版本");
                progress.IsVisible = false;
                latestPill.IsVisible = true;
                openGitHub.IsVisible = true;
                if (activeInfo.IsUpdateAvailable)
                {
                    discoveredUpdate = activeInfo;
                    UpdateBadgeButton.Content = Ui.Format($"↑ 新版本 {activeInfo.TagName}");
                    UpdateBadgeButton.IsVisible = true;
                    latestText.Text = Ui.Format($"最新版本 {activeInfo.TagName}");
                    if (activeInfo.AssetDownloadUrl is not null)
                    {
                        downloadButton.IsVisible = true;
                        string variantText = activeInfo.IsFrameworkDependent ? Ui.Text("依赖框架版") : Ui.Text("自包含版");
                        if (activeInfo.AssetSizeBytes is { } bytes)
                        {
                            double sizeMb = bytes / (1024.0 * 1024.0);
                            statusLabel.Text = Ui.Format($"发现新版本 {activeInfo.ReleaseName}（{variantText}，{sizeMb:F1} MB）。");
                        }
                        else
                            statusLabel.Text = Ui.Format($"发现新版本 {activeInfo.ReleaseName}（{variantText}）。");
                    }
                    else
                        statusLabel.Text = Ui.Format($"发现新版本 {activeInfo.ReleaseName}。");

                    if (!string.IsNullOrWhiteSpace(activeInfo.ReleaseNotes))
                    {
                        notesText.Text = activeInfo.ReleaseNotes;
                        notesCard.IsVisible = true;
                    }
                }
                else
                {
                    latestPill.Background = App.Brush("ReaderSuccessFill");
                    latestText.Foreground = App.Brush("ReaderSuccess");
                    latestText.Text = Ui.Format($"已是最新 {activeInfo.TagName}");
                    statusLabel.Text = Ui.Text("当前已经是最新版本，无需更新。");
                    UpdateBadgeButton.IsVisible = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                trace.Fail(error);
                progress.IsVisible = false;
                openGitHub.IsVisible = true;
                statusLabel.Text = error.Message;
            }
            finally
            {
                checkingUpdate = false;
            }
        };

        await dialog.ShowDialog(this);
    }

    private static void OpenExternalTarget(string target)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
        catch { }
    }
}
