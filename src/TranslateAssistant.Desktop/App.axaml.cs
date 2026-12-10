using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using TranslateAssistant.Core.Diagnostics;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class App : Application
{
    internal static ApplicationLog Log { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify)
            is { } data && Path.IsPathFullyQualified(data) ? data : Path.GetTempPath(),
        "TranslateAssistant", "logs"));

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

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
            Ui.Initialize(new AppSettingsStore().Load().UiLanguage);
            desktop.MainWindow = new MainWindow(desktop.Args?.FirstOrDefault(path => File.Exists(path)));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
