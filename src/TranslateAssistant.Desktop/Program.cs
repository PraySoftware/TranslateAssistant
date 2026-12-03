using Avalonia;
using Avalonia.Media;

namespace TranslateAssistant.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .With(new FontManagerOptions
        {
            DefaultFamilyName = "avares://TranslateAssistant.Desktop/Assets/Fonts#Noto Sans",
            FontFallbacks = [new FontFallback { FontFamily = new FontFamily("avares://TranslateAssistant.Desktop/Assets/Fonts#Noto Sans SC") }]
        })
        .LogToTrace();
}
