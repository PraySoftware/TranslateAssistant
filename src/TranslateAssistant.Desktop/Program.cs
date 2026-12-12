using ReactiveUI.Avalonia;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using TranslateAssistant.Core.Diagnostics;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        App.Log.Write("应用", "启动", "开始",
            $"版本 {AppUpdateService.GetCurrentVersion()} · {RuntimeInformation.OSDescription.Trim()} · {RuntimeInformation.ProcessArchitecture}");
        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
            App.Log.Write("应用", "未处理异常", eventArgs.IsTerminating ? "异常退出" : "失败",
                level: LogLevel.Error, error: eventArgs.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
            App.Log.Write("应用", "后台任务", "未观察到的异常", level: LogLevel.Error, error: eventArgs.Exception);
        int exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        App.Log.Write("应用", "退出", "完成", $"退出码 {exitCode}");
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseReactiveUI(static _ => { })
        .With(CreateFontOptions())
        .LogToTrace();

    internal static FontManagerOptions CreateFontOptions() => new()
    {
        DefaultFamilyName = "avares://TranslateAssistant.Desktop/Assets/Fonts#Noto Sans",
        FontFallbacks =
        [
            new FontFallback
            {
                FontFamily = new FontFamily("avares://TranslateAssistant.Desktop/Assets/Fonts#Noto Sans KR"),
                UnicodeRange = UnicodeRange.Parse("U+1100-11FF,U+302E-302F,U+3130-318F,U+A960-A97F,U+AC00-D7FF,U+FFA0-FFDC")
            },
            new FontFallback { FontFamily = new FontFamily("avares://TranslateAssistant.Desktop/Assets/Fonts#Noto Sans SC") }
        ]
    };
}
