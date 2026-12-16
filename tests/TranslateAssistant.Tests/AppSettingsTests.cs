using System.Text.Json;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Tests;

public class AppSettingsTests
{
    [Fact]
    public void MissingFileLoadsDocumentedDefaultsWithoutCreatingAFile()
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");

        AppSettings settings = new AppSettingsStore(path).Load();

        Assert.Equal(300, settings.PageOcrDpi);
        Assert.Equal(600, settings.SelectionOcrDpi);
        Assert.False(settings.CompareWithSurya);
        Assert.False(settings.UseGpuAcceleration);
        Assert.False(settings.KoreanOcr);
        Assert.Null(settings.OcrDataDirectory);
        Assert.False(settings.UseDefaultOcrStorage);
        Assert.Equal(DictionaryLanguage.Auto, settings.DictionaryLanguage);
        Assert.False(settings.ReduceMotion);
        Assert.Equal(PaperAppearance.Original, settings.PaperAppearance);
        Assert.True(settings.PreservePdfImagesInNightPaper);
        Assert.Equal(356, settings.InspectorWidth);
        Assert.False(settings.AutoAdvanceAfterConfirmTranslation);
        Assert.True(settings.WheelPageTurn);
        Assert.Equal(InterfaceLanguage.Chinese, settings.UiLanguage);
        Assert.True(settings.FitPageOnOpen);
        Assert.True(settings.ShowInspectorOnOpen);
        Assert.Equal(AssistantThinkingEffort.High, settings.TerminologyThinkingEffort);
        Assert.Equal(AssistantThinkingEffort.High, settings.AssistantReviewThinkingEffort);
        Assert.Equal(AssistantThinkingEffort.High, settings.AssistantTranslationThinkingEffort);
        Assert.Equal(AssistantThinkingEffort.Off, settings.ThinkingEffortFor(AssistantTask.Chat));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task SaveCreatesTheDirectoryAndRoundTripsEverySettingAcrossInstances()
    {
        using var files = new TestFiles();
        string directory = files.PathFor("preferences");
        string path = Path.Combine(directory, "settings.json");
        var settings = new AppSettings
        {
            PageOcrDpi = 600,
            SelectionOcrDpi = 300,
            CompareWithSurya = true,
            UseGpuAcceleration = true,
            KoreanOcr = true,
            OcrDataDirectory = files.PathFor("ocr-data"),
            DictionaryLanguage = DictionaryLanguage.Japanese,
            Appearance = AppAppearance.Dark,
            ReduceMotion = true,
            PaperAppearance = PaperAppearance.Night,
            PreservePdfImagesInNightPaper = false,
            InspectorWidth = 427.5,
            AutoAdvanceAfterConfirmTranslation = true,
            WheelPageTurn = false,
            UiLanguage = InterfaceLanguage.Japanese,
            FitPageOnOpen = false,
            ShowInspectorOnOpen = false,
            TerminologyThinkingEffort = AssistantThinkingEffort.Low,
            AssistantReviewThinkingEffort = AssistantThinkingEffort.Max,
            AssistantTranslationThinkingEffort = AssistantThinkingEffort.Off
        };

        await new AppSettingsStore(path).SaveAsync(settings);

        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(json.RootElement.GetProperty("reduceMotion").GetBoolean());
        Assert.Equal(settings, new AppSettingsStore(path).Load());
        AppSettings changed = settings with { PageOcrDpi = 300, DictionaryLanguage = DictionaryLanguage.Korean, UiLanguage = InterfaceLanguage.Korean };
        await new AppSettingsStore(path).SaveAsync(changed);
        Assert.Equal(changed, new AppSettingsStore(path).Load());
        Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
    }

    [Theory]
    [InlineData(299, 300)]
    [InlineData(300, 300)]
    [InlineData(680, 680)]
    [InlineData(681, 680)]
    [InlineData(double.NaN, 356)]
    [InlineData(double.PositiveInfinity, 356)]
    public async Task SaveNormalizesInspectorWidthAndWritesPaperName(double width, double expected)
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        var store = new AppSettingsStore(path);

        await store.SaveAsync(new AppSettings { InspectorWidth = width, PaperAppearance = PaperAppearance.Dimmed });

        using var json = JsonDocument.Parse(File.ReadAllText(path));
        Assert.Equal(expected, json.RootElement.GetProperty("inspectorWidth").GetDouble());
        Assert.Equal("dimmed", json.RootElement.GetProperty("paperAppearance").GetString());
        Assert.Equal(PaperAppearance.Dimmed, store.Load().PaperAppearance);
    }

    [Theory]
    [InlineData("-1", 300)]
    [InlineData("9999", 680)]
    [InlineData("1e999", 356)]
    [InlineData("\"500\"", 356)]
    public void LoadNormalizesInspectorWidthWithoutLosingPaperChoice(string width, double expected)
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        File.WriteAllText(path, $$"""{"inspectorWidth": {{width}}, "paperAppearance": "SePiA"}""");

        AppSettings settings = new AppSettingsStore(path).Load();

        Assert.Equal(expected, settings.InspectorWidth);
        Assert.Equal(PaperAppearance.Sepia, settings.PaperAppearance);
    }

    [Fact]
    public async Task ShortcutOverridesAndLayerDefaultsSurviveRestart()
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        var settings = new AppSettings
        {
            ShowOcrBounds = true, ShowHoverTranslation = true,
            WordFitWidth = false, WordOutlineOnOpen = true,
            Shortcuts = new Dictionary<string, string> { ["OcrBounds"] = "4:F8" }
        };
        await new AppSettingsStore(path).SaveAsync(settings);
        AppSettings restored = new AppSettingsStore(path).Load();
        Assert.True(restored.ShowOcrBounds);
        Assert.True(restored.ShowHoverTranslation);
        Assert.False(restored.WordFitWidth);
        Assert.True(restored.WordOutlineOnOpen);
        Assert.Equal("4:F8", restored.Shortcuts["OcrBounds"]);
    }

    [Fact]
    public void PartialSettingsKeepValidFieldsAndDefaultMissingAndInvalidOnes()
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        File.WriteAllText(path, """
            { "PAGEOCRDPI": 600, "selectionOcrDpi": 1200, "compareWithSurya": true,
              "paperAppearance": "unsupported", "preservePdfImagesInNightPaper": 0, "autoAdvanceAfterConfirmTranslation": "true",
              "dictionaryLanguage": "Nonexistent", "uiLanguage": "unsupported", "fitPageOnOpen": "true", "futureSetting": "ignored",
              "assistantTranslationThinkingEffort": "unsupported" }
            """);

        AppSettings settings = new AppSettingsStore(path).Load();

        Assert.Equal(600, settings.PageOcrDpi);
        Assert.Equal(600, settings.SelectionOcrDpi);
        Assert.True(settings.CompareWithSurya);
        Assert.False(settings.ReduceMotion);
        Assert.Equal(PaperAppearance.Original, settings.PaperAppearance);
        Assert.True(settings.PreservePdfImagesInNightPaper);
        Assert.False(settings.AutoAdvanceAfterConfirmTranslation);
        Assert.True(settings.WheelPageTurn);
        Assert.Equal(356, settings.InspectorWidth);
        Assert.Equal(DictionaryLanguage.Auto, settings.DictionaryLanguage);
        Assert.Equal(InterfaceLanguage.Chinese, settings.UiLanguage);
        Assert.True(settings.FitPageOnOpen);
        Assert.True(settings.ShowInspectorOnOpen);
        Assert.Equal(AssistantThinkingEffort.High, settings.TerminologyThinkingEffort);
        Assert.Equal(AssistantThinkingEffort.High, settings.AssistantReviewThinkingEffort);
        Assert.Equal(AssistantThinkingEffort.High, settings.AssistantTranslationThinkingEffort);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"pageOcrDpi\": ")]
    [InlineData("null")]
    [InlineData("[]")]
    public void CorruptSettingsDefaultWithoutRewritingTheFile(string content)
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        File.WriteAllText(path, content);

        Assert.Equal(new AppSettings(), new AppSettingsStore(path).Load());
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public async Task InvalidValuesAreNormalizedWhenSavingAndValidSettingsSurvive()
    {
        using var files = new TestFiles();
        var store = new AppSettingsStore(files.PathFor("settings.json"));
        await store.SaveAsync(new AppSettings
        {
            PageOcrDpi = 0,
            SelectionOcrDpi = 400,
            DictionaryLanguage = (DictionaryLanguage)99,
            PaperAppearance = (PaperAppearance)99,
            FitPageOnOpen = false
        });

        Assert.Equal(new AppSettings { FitPageOnOpen = false }, store.Load());
    }

    [Fact]
    public async Task CanceledSavePreservesTheExistingFile()
    {
        using var files = new TestFiles();
        string path = files.PathFor("settings.json");
        var store = new AppSettingsStore(path);
        var saved = new AppSettings { CompareWithSurya = true };
        await store.SaveAsync(saved);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(new AppSettings(), canceled.Token));

        Assert.Equal(saved, store.Load());
        Assert.Equal(path, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!)));
    }

    [Fact]
    public async Task FailedReplacementLeavesExistingDestinationAndRemovesTheTemporaryFile()
    {
        using var files = new TestFiles();
        string destination = Directory.CreateDirectory(files.PathFor("settings.json")).FullName;
        string existing = Path.Combine(destination, "existing.txt");
        File.WriteAllText(existing, "keep");

        var failure = await Record.ExceptionAsync(() => new AppSettingsStore(destination).SaveAsync(new AppSettings()));

        Assert.True(failure is IOException or UnauthorizedAccessException);
        Assert.Equal("keep", File.ReadAllText(existing));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }
}
