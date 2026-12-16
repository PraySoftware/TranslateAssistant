using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using TranslateAssistant.Core.Diagnostics;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Desktop;

public sealed partial class App : Application
{
    internal static ApplicationLog Log { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
            is { } data && Path.IsPathFullyQualified(data) ? data : Path.GetTempPath(),
        "TranslateAssistant", "logs"));

    public override void Initialize()
    {
        ReactiveUI.RxSchedulers.MainThreadScheduler = ReactiveUI.Avalonia.AvaloniaScheduler.Instance;
        AvaloniaXamlLoader.Load(this);
        MaterialMotion.Register();
    }

    internal static void SetAppearance(AppAppearance appearance)
    {
        if (Current is { } app)
            app.RequestedThemeVariant = appearance switch
            {
                AppAppearance.Light => ThemeVariant.Light,
                AppAppearance.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default
            };
    }

    internal static IBrush Brush(string resource) =>
        Current is { } app && app.TryGetResource(resource, app.ActualThemeVariant, out var value) && value is IBrush brush
            ? brush : Brushes.Gray;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppSettings preferences = new AppSettingsStore().Load();
            MaterialMotion.Reduced = preferences.ReduceMotion;
            Ui.Initialize(preferences.UiLanguage);
            SetAppearance(preferences.Appearance);
            ApplyPalette(preferences.PaletteColors);
            string[] arguments = desktop.Args ?? [];
            if (arguments is [WindowsUpdateInstaller.InstallArgument, var stage])
                desktop.MainWindow = new UpdateInstallerWindow(stage);
            else
            {
                if (arguments is [WindowsUpdateInstaller.CleanupArgument, var root, var pid, ..] && int.TryParse(pid, out int installer))
                {
                    _ = WindowsUpdateInstaller.CleanupAsync(root, installer);
                    arguments = arguments[3..];
                }
                desktop.MainWindow = new MainWindow(arguments.FirstOrDefault(File.Exists));
            }
        }
        base.OnFrameworkInitializationCompleted();
    }
}
