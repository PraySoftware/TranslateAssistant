using System.Text.Json;
using System.Text.Json.Serialization;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;

namespace TranslateAssistant.Core.Settings;

public sealed class AppSettingsStore(string? path = null)
{
    public const double MinInspectorWidth = 300;
    public const double MaxInspectorWidth = 680;

    private static readonly AppSettings Defaults = new();
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter<DictionaryLanguage>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<AppAppearance>(JsonNamingPolicy.CamelCase),
            new JsonStringEnumConverter<PaperAppearance>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<InterfaceLanguage>(JsonNamingPolicy.CamelCase, allowIntegerValues: false),
            new JsonStringEnumConverter<AssistantThinkingEffort>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private readonly string? settingsPath = path is null ? DefaultPath() : Path.GetFullPath(path);

    public AppSettings Load()
    {
        if (settingsPath is null)
            return Defaults;
        try
        {
            using var input = new FileStream(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using JsonDocument json = JsonDocument.Parse(input);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                return Defaults;

            var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in json.RootElement.EnumerateObject())
                values[property.Name] = property.Value;

            string paperName = ReadText(nameof(AppSettings.PaperAppearance), "").Trim();
            return Validate(new AppSettings
            {
                PageOcrDpi = Number(nameof(AppSettings.PageOcrDpi), Defaults.PageOcrDpi),
                SelectionOcrDpi = Number(nameof(AppSettings.SelectionOcrDpi), Defaults.SelectionOcrDpi),
                CompareWithSurya = Boolean(nameof(AppSettings.CompareWithSurya), Defaults.CompareWithSurya),
                UseGpuAcceleration = Boolean(nameof(AppSettings.UseGpuAcceleration), Defaults.UseGpuAcceleration),
                KoreanOcr = Boolean(nameof(AppSettings.KoreanOcr), Defaults.KoreanOcr),
                OcrDataDirectory = values.GetValueOrDefault(nameof(AppSettings.OcrDataDirectory)) is
                    { ValueKind: JsonValueKind.String } path ? path.GetString() : null,
                UseDefaultOcrStorage = Boolean(nameof(AppSettings.UseDefaultOcrStorage), Defaults.UseDefaultOcrStorage),
                DictionaryLanguage = ReadLanguage(values.GetValueOrDefault(nameof(AppSettings.DictionaryLanguage))),
                Appearance = Enum.TryParse(ReadText(nameof(AppSettings.Appearance), ""), true, out AppAppearance appearance)
                    ? appearance : Defaults.Appearance,
                ReduceMotion = Boolean(nameof(AppSettings.ReduceMotion), Defaults.ReduceMotion),
                PaperAppearance = Enum.TryParse(paperName, true, out PaperAppearance paper) &&
                    paperName.Equals(Enum.GetName(paper), StringComparison.OrdinalIgnoreCase) ? paper : Defaults.PaperAppearance,
                PreservePdfImagesInNightPaper = Boolean(nameof(AppSettings.PreservePdfImagesInNightPaper), Defaults.PreservePdfImagesInNightPaper),
                InspectorWidth = values.GetValueOrDefault(nameof(AppSettings.InspectorWidth)) is { ValueKind: JsonValueKind.Number } width
                    ? width.GetDouble() : Defaults.InspectorWidth,
                AutoAdvanceAfterConfirmTranslation = Boolean(nameof(AppSettings.AutoAdvanceAfterConfirmTranslation), Defaults.AutoAdvanceAfterConfirmTranslation),
                WheelPageTurn = Boolean(nameof(AppSettings.WheelPageTurn), Defaults.WheelPageTurn),
                UiLanguage = Enum.TryParse(ReadText(nameof(AppSettings.UiLanguage), ""), true, out InterfaceLanguage uiLanguage)
                    ? uiLanguage : Defaults.UiLanguage,
                FitPageOnOpen = Boolean(nameof(AppSettings.FitPageOnOpen), Defaults.FitPageOnOpen),
                ShowInspectorOnOpen = Boolean(nameof(AppSettings.ShowInspectorOnOpen), Defaults.ShowInspectorOnOpen),
                PaletteName = ReadText(nameof(AppSettings.PaletteName), "default"),
                PaletteColors = ReadColors(values.GetValueOrDefault(nameof(AppSettings.PaletteColors))),
                CustomPalettes = ReadPresets(values.GetValueOrDefault(nameof(AppSettings.CustomPalettes))),
                Word = ReadWord(values.GetValueOrDefault(nameof(AppSettings.Word))),
                WordRuler = Boolean(nameof(AppSettings.WordRuler), Defaults.WordRuler),
                WordGrid = Boolean(nameof(AppSettings.WordGrid), Defaults.WordGrid),
                WordMarks = Boolean(nameof(AppSettings.WordMarks), Defaults.WordMarks),
                WordNavigation = Boolean(nameof(AppSettings.WordNavigation), Defaults.WordNavigation),
                WordHorizontal = Boolean(nameof(AppSettings.WordHorizontal), Defaults.WordHorizontal),
                WordSpell = Boolean(nameof(AppSettings.WordSpell), Defaults.WordSpell),
                WordGrammar = Boolean(nameof(AppSettings.WordGrammar), Defaults.WordGrammar),
                WordStyle = Boolean(nameof(AppSettings.WordStyle), Defaults.WordStyle),
                UseGlossaryInAnalysis = Boolean(nameof(AppSettings.UseGlossaryInAnalysis), Defaults.UseGlossaryInAnalysis),
                UseGlossaryInTranslation = Boolean(nameof(AppSettings.UseGlossaryInTranslation), Defaults.UseGlossaryInTranslation),
                CheckUpdatesOnStartup = Boolean(nameof(AppSettings.CheckUpdatesOnStartup), Defaults.CheckUpdatesOnStartup),
                WordOutlineOnOpen = Boolean(nameof(AppSettings.WordOutlineOnOpen), Defaults.WordOutlineOnOpen),
                WordFitWidth = Boolean(nameof(AppSettings.WordFitWidth), Defaults.WordFitWidth),
                ShowOcrBounds = Boolean(nameof(AppSettings.ShowOcrBounds), false),
                ShowHoverTranslation = Boolean(nameof(AppSettings.ShowHoverTranslation), false),
                Shortcuts = ReadShortcuts(values.GetValueOrDefault(nameof(AppSettings.Shortcuts))),
                AssistantTargetLanguage = ReadText(nameof(AppSettings.AssistantTargetLanguage), Defaults.AssistantTargetLanguage),
                AssistantReviewInstructions = ReadText(nameof(AppSettings.AssistantReviewInstructions), Defaults.AssistantReviewInstructions),
                AssistantTranslationInstructions = ReadText(nameof(AppSettings.AssistantTranslationInstructions), Defaults.AssistantTranslationInstructions),
                TerminologyThinkingEffort = ReadThinkingEffort(nameof(AppSettings.TerminologyThinkingEffort)),
                AssistantReviewThinkingEffort = ReadThinkingEffort(nameof(AppSettings.AssistantReviewThinkingEffort)),
                AssistantTranslationThinkingEffort = ReadThinkingEffort(nameof(AppSettings.AssistantTranslationThinkingEffort))
            });

            int Number(string name, int fallback) => values.TryGetValue(name, out JsonElement value) &&
                value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : fallback;

            bool Boolean(string name, bool fallback) => values.TryGetValue(name, out JsonElement value) &&
                value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;

            string ReadText(string name, string fallback) => values.GetValueOrDefault(name) is { ValueKind: JsonValueKind.String } value
                ? value.GetString() ?? fallback : fallback;

            AssistantThinkingEffort ReadThinkingEffort(string name) =>
                ReadText(name, "").Trim().ToLowerInvariant() switch
                {
                    "off" => AssistantThinkingEffort.Off,
                    "low" => AssistantThinkingEffort.Low,
                    "high" => AssistantThinkingEffort.High,
                    "max" => AssistantThinkingEffort.Max,
                    _ => AssistantDefaults.ThinkingEffort
                };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return Defaults;
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        token.ThrowIfCancellationRequested();
        if (settingsPath is null)
            throw new IOException("无法找到用户数据目录。");

        string directory = Path.GetDirectoryName(settingsPath)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(output, Validate(settings), JsonOptions, token).ConfigureAwait(false);
                await output.FlushAsync(token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, settingsPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static AppSettings Validate(AppSettings settings) => settings with
    {
        Word = settings.Word.Normalize(),
        PageOcrDpi = settings.PageOcrDpi is 300 or 600 ? settings.PageOcrDpi : Defaults.PageOcrDpi,
        SelectionOcrDpi = settings.SelectionOcrDpi is 300 or 600 ? settings.SelectionOcrDpi : Defaults.SelectionOcrDpi,
        OcrDataDirectory = settings.OcrDataDirectory is { } directory && Path.IsPathFullyQualified(directory) &&
            !directory.Contains('\0') ? directory : null,
        Appearance = Enum.IsDefined(settings.Appearance) ? settings.Appearance : Defaults.Appearance,
        PaperAppearance = Enum.IsDefined(settings.PaperAppearance) ? settings.PaperAppearance : Defaults.PaperAppearance,
        InspectorWidth = double.IsFinite(settings.InspectorWidth)
            ? Math.Clamp(settings.InspectorWidth, MinInspectorWidth, MaxInspectorWidth) : Defaults.InspectorWidth,
        UiLanguage = Enum.IsDefined(settings.UiLanguage) ? settings.UiLanguage : Defaults.UiLanguage,
        DictionaryLanguage = Enum.IsDefined(settings.DictionaryLanguage) ? settings.DictionaryLanguage : Defaults.DictionaryLanguage,
        AssistantTargetLanguage = WithDefault(settings.AssistantTargetLanguage, Defaults.AssistantTargetLanguage),
        AssistantReviewInstructions = WithDefault(settings.AssistantReviewInstructions, Defaults.AssistantReviewInstructions),
        AssistantTranslationInstructions = WithDefault(settings.AssistantTranslationInstructions, Defaults.AssistantTranslationInstructions),
        TerminologyThinkingEffort = Enum.IsDefined(settings.TerminologyThinkingEffort)
            ? settings.TerminologyThinkingEffort : Defaults.TerminologyThinkingEffort,
        AssistantReviewThinkingEffort = Enum.IsDefined(settings.AssistantReviewThinkingEffort)
            ? settings.AssistantReviewThinkingEffort : Defaults.AssistantReviewThinkingEffort,
        AssistantTranslationThinkingEffort = Enum.IsDefined(settings.AssistantTranslationThinkingEffort)
            ? settings.AssistantTranslationThinkingEffort : Defaults.AssistantTranslationThinkingEffort
    };

    private static string WithDefault(string value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static WordOptions ReadWord(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return new();
        try { return value.Deserialize<WordOptions>(JsonOptions) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static Dictionary<string, string>? ReadColors(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var colors = new Dictionary<string, string>();
        foreach (var entry in element.EnumerateObject())
            if (entry.Name.Length <= 80 && entry.Value.ValueKind == JsonValueKind.String &&
                entry.Value.GetString() is { Length: 7 } hex && hex[0] == '#' && hex.Skip(1).All(Uri.IsHexDigit))
                colors[entry.Name] = hex;
        return colors;
    }

    private static Dictionary<string, Dictionary<string, string>>? ReadPresets(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        var results = new Dictionary<string, Dictionary<string, string>>();
        foreach (var item in element.EnumerateObject())
            if (item.Name.Length is > 0 and <= 48 && ReadColors(item.Value) is { } colors)
                results[item.Name] = colors;
        return results;
    }

    private static DictionaryLanguage ReadLanguage(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
            return (DictionaryLanguage)number;
        if (value.ValueKind == JsonValueKind.String && value.GetString()?.Trim() is { } name &&
            Enum.TryParse(name, ignoreCase: true, out DictionaryLanguage language) &&
            name.Equals(Enum.GetName(language), StringComparison.OrdinalIgnoreCase))
            return language;
        return Defaults.DictionaryLanguage;
    }

    private static IReadOnlyDictionary<string, string> ReadShortcuts(JsonElement value)
    {
        var shortcuts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (value.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty property in value.EnumerateObject())
                if (property.Name.Length <= 50 && property.Value.ValueKind == JsonValueKind.String &&
                    property.Value.GetString() is { Length: <= 80 } gesture)
                    shortcuts[property.Name] = gesture;
        return shortcuts.Count == 0 ? AppSettings.EmptyShortcuts : shortcuts;
    }

    internal static string? DefaultPath()
    {
        string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathFullyQualified(localData) ? Path.Combine(localData, "TranslateAssistant", "settings.json") : null;
    }
}
