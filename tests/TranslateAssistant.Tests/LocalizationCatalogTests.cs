using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class LocalizationCatalogTests
{
    [Fact]
    public void WordLabelsCoverTheThreeTranslatedLocalesAndPreservePageNumbers()
    {
        var assets = new StandardAssetLoader(typeof(App).Assembly);
        using var stream = assets.Open(new Uri("avares://TranslateAssistant.Desktop/Assets/Localization/word.json"), null);
        var catalog = JsonSerializer.Deserialize<Dictionary<string, string[]>>(stream)!;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (label, translations) in catalog)
        {
            Assert.True(keys.Add(label), label);
            Assert.Equal(3, translations.Length);
            Assert.All(translations, value => Assert.False(string.IsNullOrWhiteSpace(value), label));
        }
        foreach (var label in new[] { "Home", "File", "Print", "Undo", "Redo", "Bold", "More", "New Window", "Not Connected" })
            Assert.Contains(label, keys);
        foreach (var format in catalog["Page {0} of {1}"])
        {
            var page = string.Format(format, 27, 386);
            Assert.Contains("27", page);
            Assert.Contains("386", page);
        }
    }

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
