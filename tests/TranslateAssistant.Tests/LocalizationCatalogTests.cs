using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void EveryLocalePreservesTheSameKeysAndFormatArguments()
    {
        var assets = new StandardAssetLoader(typeof(App).Assembly);
        using Stream manual = assets.Open(new Uri("avares://TranslateAssistant.Desktop/Assets/Manual/zh-CN.json"), null);
        var chapters = JsonSerializer.Deserialize<ManualChapter[]>(manual, JsonSerializerOptions.Web)!;
        var guideText = chapters.SelectMany(chapter => new[] { chapter.Title, chapter.Summary, chapter.Keywords, chapter.Caption }
            .Concat(chapter.Sections.SelectMany(section => section.Lines.Prepend(section.Heading)))).OfType<string>().ToHashSet();

        Dictionary<string, string> english = Read("en");
        Assert.Empty(guideText.Except(english.Keys));
        foreach (string language in new[] { "en", "ja", "ko" })
        {
            Dictionary<string, string> translations = Read(language);
            Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translations.Keys.Order(StringComparer.Ordinal));
            foreach ((string source, string translated) in translations)
            {
                Assert.False(string.IsNullOrWhiteSpace(translated), $"{language}: {source}");
                string[] arguments = Arguments(source);
                if (arguments.Length == 0)
                    continue;
                Assert.Equal(arguments, Arguments(translated));
                Assert.Equal(CompositeFormat.Parse(source).MinimumArgumentCount,
                    CompositeFormat.Parse(translated).MinimumArgumentCount);
            }
        }

        Dictionary<string, string> Read(string language)
        {
            using Stream stream = assets.Open(new Uri($"avares://TranslateAssistant.Desktop/Assets/Localization/{language}.json"), null);
            return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
        }

        static string[] Arguments(string text) => Regex.Matches(text, @"\{\d+[^{}]*\}")
            .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();
    }
}
