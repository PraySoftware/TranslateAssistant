using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed record SettingsResult(AppSettings Defaults, int? ProjectDpi, AiProvider[] Providers);

public sealed partial class SettingsWindow : Window
{
    private static readonly string[] Resolutions = ["300 DPI", "600 DPI"];
    private static readonly InterfaceLanguage[] UiLanguages =
        [InterfaceLanguage.Chinese, InterfaceLanguage.Japanese, InterfaceLanguage.Korean, InterfaceLanguage.English, InterfaceLanguage.System];
    private static readonly (AssistantThinkingEffort Effort, string Label)[] ThinkingEfforts =
    [
        (AssistantThinkingEffort.Off, Ui.Text("关闭")),
        (AssistantThinkingEffort.Low, Ui.Text("低（Low）")),
        (AssistantThinkingEffort.High, Ui.Text("高（High）")),
        (AssistantThinkingEffort.Max, Ui.Text("最高（Max）"))
    ];
    private static readonly (DictionaryLanguage Language, string Label)[] Languages =
    [
        (DictionaryLanguage.Auto, Ui.Text("自动")),
        (DictionaryLanguage.Chinese, Ui.Text("中文")),
        (DictionaryLanguage.Japanese, Ui.Text("日文")),
        (DictionaryLanguage.Korean, Ui.Text("韩文")),
        (DictionaryLanguage.English, Ui.Text("英文"))
    ];

    private readonly AppSettings current;
    private readonly bool hasProject;
    private string? ocrDataDirectory;

    public SettingsWindow() : this(new AppSettings(), null) { }

    public SettingsWindow(AppSettings current, int? projectDpi, string? activeDevices = null, AiProvider[]? configured = null,
        string? credentialError = null)
    {
        InitializeComponent();
        this.current = current;
        hasProject = projectDpi.HasValue;
        PageDpi.ItemsSource = SelectionDpi.ItemsSource = ProjectDpi.ItemsSource = Resolutions;
        Appearance.ItemsSource = new[] { Ui.Text("跟随系统"), Ui.Text("浅色"), Ui.Text("深色") };
        PaperTone.ItemsSource = new[] { Ui.Text("原色"), Ui.Text("暖纸"), Ui.Text("柔灰"), Ui.Text("夜间暗纸") };
        UiLanguage.ItemsSource = new[] { "简体中文", "日本語", "한국어", "English", Ui.Text("系统语言") };
        Language.ItemsSource = Languages.Select(choice => choice.Label).ToArray();
        TerminologyThinking.ItemsSource = AssistantReviewThinking.ItemsSource = AssistantTranslationThinking.ItemsSource = ThinkingEfforts.Select(choice => choice.Label).ToArray();
        OcrLanguage.ItemsSource = new[] { Ui.Text("中、日、英"), Ui.Text("韩文") };
        OcrLanguage.SelectionChanged += (_, _) =>
        {
            bool korean = OcrLanguage.SelectedIndex == 1;
            Compare.IsVisible = !korean;
            KoreanComparisonNotice.IsVisible = korean;
        };
        CurrentOcrDevice.Text = activeDevices ?? Ui.Text("Windows 使用 DirectML，Apple Silicon 使用 Metal。");
        Accelerate.IsEnabled = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
        ProjectRow.IsVisible = ProjectDpi.IsEnabled = hasProject;
        ProjectDpi.SelectedIndex = projectDpi == 600 ? 1 : 0;
        providers.AddRange(configured ?? [AiProvider.DeepSeek("")]);
        RenderProviders();
        CredentialStatus.Text = credentialError;
        CredentialStatus.IsVisible = credentialError != null;
        SetupWordSettings();
        ShowDefaults(current);
        InitializeNavigation();
        Closed += (_, _) => App.ApplyPalette(current.PaletteColors);
    }

    private void ShowDefaults(AppSettings settings)
    {
        PageDpi.SelectedIndex = settings.PageOcrDpi == 600 ? 1 : 0;
        SelectionDpi.SelectedIndex = settings.SelectionOcrDpi == 600 ? 1 : 0;
        Compare.IsChecked = settings.CompareWithSurya;
        Accelerate.IsChecked = settings.UseGpuAcceleration;
        OcrLanguage.SelectedIndex = settings.KoreanOcr ? 1 : 0;
        SetOcrStorage(settings.OcrDataDirectory);
        Language.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, choice => choice.Language == settings.DictionaryLanguage));
        Appearance.SelectedIndex = (int)settings.Appearance;
        ReduceMotion.IsChecked = settings.ReduceMotion;
        PaperTone.SelectedIndex = (int)settings.PaperAppearance;
        PreservePdfImagesInNightPaper.IsChecked = settings.PreservePdfImagesInNightPaper;
        AutoAdvanceAfterConfirmTranslation.IsChecked = settings.AutoAdvanceAfterConfirmTranslation;
        UiLanguage.SelectedIndex = Math.Max(0, Array.IndexOf(UiLanguages, settings.UiLanguage));
        FitPage.IsChecked = settings.FitPageOnOpen;
        WheelPageTurn.IsChecked = settings.WheelPageTurn;
        ShowInspector.IsChecked = settings.ShowInspectorOnOpen;
        LoadWordSettings(settings.Word);
        WordOutline.IsChecked = settings.WordOutlineOnOpen;
        WordRuler.IsChecked = settings.WordRuler;
        WordGrid.IsChecked = settings.WordGrid;
        WordMarks.IsChecked = settings.WordMarks;
        WordNavigation.IsChecked = settings.WordNavigation;
        WordHorizontal.IsChecked = settings.WordHorizontal;
        WordSpell.IsChecked = settings.WordSpell;
        WordGrammar.IsChecked = settings.WordGrammar;
        WordStyle.IsChecked = settings.WordStyle;
        ShowPalette(settings);
        WordFit.IsChecked = settings.WordFitWidth;
        ShowOcrBounds.IsChecked = settings.ShowOcrBounds;
        ShowHoverTranslation.IsChecked = settings.ShowHoverTranslation;
        CheckUpdatesOnStartup.IsChecked = settings.CheckUpdatesOnStartup;
        ShowShortcutSettings(settings.Shortcuts);
        AssistantTarget.Text = settings.AssistantTargetLanguage;
        TerminologyThinking.SelectedIndex = Array.FindIndex(ThinkingEfforts, choice => choice.Effort == settings.TerminologyThinkingEffort);
        AssistantReviewThinking.SelectedIndex = Array.FindIndex(ThinkingEfforts, choice => choice.Effort == settings.AssistantReviewThinkingEffort);
        AssistantTranslationThinking.SelectedIndex = Array.FindIndex(ThinkingEfforts, choice => choice.Effort == settings.AssistantTranslationThinkingEffort);
        AssistantReviewPrompt.Text = settings.AssistantReviewInstructions;
        AssistantTranslationPrompt.Text = settings.AssistantTranslationInstructions;
        UseGlossaryInTranslation.IsChecked = settings.UseGlossaryInTranslation;
        UseGlossaryInAnalysis.IsChecked = settings.UseGlossaryInAnalysis;
    }

    private void RestoreClicked(object? sender, RoutedEventArgs e)
    {
        ShowDefaults(new AppSettings { OcrDataDirectory = ocrDataDirectory, CustomPalettes = presets, Word = new() { Presets = templates } });
        App.ApplyPalette(null);
        SearchSettings();
    }

    private async void ChooseOcrStorageClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Ui.Text("选择 OCR 模型与 Python 环境存放目录")
            });
            if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path)
            {
                var selected = new OcrStorage(path);
                await Task.Run(selected.Initialize);
                SetOcrStorage(selected.Root);
            }
        }
        catch (Exception error)
        {
            OcrStoragePath.Text = error.Message;
        }
    }

    private void SetOcrStorage(string? path)
    {
        ocrDataDirectory = path;
        OcrStoragePath.Text = path ?? Ui.Text("系统默认目录");
        ToolTip.SetTip(OcrStoragePath, OcrStoragePath.Text);
    }

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close(null);

    private void SaveClicked(object? sender, RoutedEventArgs e)
    {
        if (!ValidateShortcutSettings())
        {
            FocusShortcutSettings();
            ShortcutError.BringIntoView();
            return;
        }
        if (!CheckTemplate()) return;
        var defaults = current with
        {
            PageOcrDpi = ReadDpi(PageDpi),
            SelectionOcrDpi = ReadDpi(SelectionDpi),
            CompareWithSurya = Compare.IsChecked == true,
            KoreanOcr = OcrLanguage.SelectedIndex == 1,
            UseGpuAcceleration = Accelerate.IsChecked == true,
            OcrDataDirectory = ocrDataDirectory,
            UseDefaultOcrStorage = ocrDataDirectory is null && current.UseDefaultOcrStorage,
            DictionaryLanguage = Languages[Language.SelectedIndex].Language,
            Appearance = (AppAppearance)Appearance.SelectedIndex,
            ReduceMotion = ReduceMotion.IsChecked == true,
            PaperAppearance = (PaperAppearance)PaperTone.SelectedIndex,
            PreservePdfImagesInNightPaper = PreservePdfImagesInNightPaper.IsChecked == true,
            AutoAdvanceAfterConfirmTranslation = AutoAdvanceAfterConfirmTranslation.IsChecked == true,
            UiLanguage = UiLanguages[UiLanguage.SelectedIndex],
            FitPageOnOpen = FitPage.IsChecked == true,
            WheelPageTurn = WheelPageTurn.IsChecked == true,
            ShowInspectorOnOpen = ShowInspector.IsChecked == true,
            WordOutlineOnOpen = WordOutline.IsChecked == true,
            WordRuler = WordRuler.IsChecked == true,
            WordGrid = WordGrid.IsChecked == true,
            WordMarks = WordMarks.IsChecked == true,
            WordNavigation = WordNavigation.IsChecked == true,
            WordHorizontal = WordHorizontal.IsChecked == true,
            WordSpell = WordSpell.IsChecked == true,
            WordGrammar = WordGrammar.IsChecked == true,
            WordStyle = WordStyle.IsChecked == true,
            PaletteName = paletteName, PaletteColors = new(colors), CustomPalettes = new(presets),
            Word = ReadWordSettings(),
            WordFitWidth = WordFit.IsChecked == true,
            ShowOcrBounds = ShowOcrBounds.IsChecked == true,
            ShowHoverTranslation = ShowHoverTranslation.IsChecked == true,
            CheckUpdatesOnStartup = CheckUpdatesOnStartup.IsChecked == true,
            Shortcuts = ReadShortcutSettings(),
            AssistantTargetLanguage = TextOrDefault(AssistantTarget, AssistantDefaults.TargetLanguage),
            TerminologyThinkingEffort = ReadThinkingEffort(TerminologyThinking),
            AssistantReviewThinkingEffort = ReadThinkingEffort(AssistantReviewThinking),
            AssistantTranslationThinkingEffort = ReadThinkingEffort(AssistantTranslationThinking),
            AssistantReviewInstructions = TextOrDefault(AssistantReviewPrompt, AssistantDefaults.ReviewInstructions),
            AssistantTranslationInstructions = TextOrDefault(AssistantTranslationPrompt, AssistantDefaults.TranslationInstructions),
            UseGlossaryInTranslation = UseGlossaryInTranslation.IsChecked == true,
            UseGlossaryInAnalysis = UseGlossaryInAnalysis.IsChecked == true
        };
        Close(new SettingsResult(defaults, hasProject ? ReadDpi(ProjectDpi) : null, [.. providers]));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled)
        {
            e.Handled = true;
            Close(null);
        }
    }

    private static int ReadDpi(ComboBox selector) => selector.SelectedIndex == 1 ? 600 : 300;
    private static AssistantThinkingEffort ReadThinkingEffort(ComboBox selector) =>
        selector.SelectedIndex >= 0 ? ThinkingEfforts[selector.SelectedIndex].Effort : AssistantDefaults.ThinkingEffort;
    private static string TextOrDefault(TextBox input, string fallback) => input.Text?.Trim() is { Length: > 0 } text ? text : fallback;
}
