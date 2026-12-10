using System.Globalization;
using System.Text.Json;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop.Localization;

public static class Ui
{
    private static IReadOnlyDictionary<string, string> translations = new Dictionary<string, string>();

    public static string LanguageTag { get; private set; } = "zh-CN";

    internal static void Initialize(InterfaceLanguage language)
    {
        LanguageTag = language switch
        {
            InterfaceLanguage.English => "en",
            InterfaceLanguage.Japanese => "ja",
            InterfaceLanguage.Korean => "ko",
            InterfaceLanguage.System => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
            {
                "ja" => "ja",
                "ko" => "ko",
                "zh" => "zh-CN",
                _ => "en"
            },
            _ => "zh-CN"
        };

        if (LanguageTag == "zh-CN")
        {
            translations = new Dictionary<string, string>();
            return;
        }

        using Stream stream = AssetLoader.Open(new Uri($"avares://TranslateAssistant.Desktop/Assets/Localization/{LanguageTag}.json"));
        translations = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [];
    }

    public static string Text(string source) => translations.GetValueOrDefault(source) ?? source;

    public static string Format(FormattableString message) =>
        string.Format(CultureInfo.CurrentCulture, Text(message.Format), message.GetArguments());
}

public sealed class TrExtension(string text) : MarkupExtension
{
    public override object ProvideValue(IServiceProvider serviceProvider) => Ui.Text(text);
}
