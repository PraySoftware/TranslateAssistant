using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Dictionary;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed record SettingsResult(AppSettings Defaults, int? ProjectDpi);

public sealed partial class SettingsWindow : Window
{
    private static readonly string[] Resolutions = ["300 DPI", "600 DPI"];
    private static readonly (DictionaryLanguage Language, string Label)[] Languages =
    [
        (DictionaryLanguage.Auto, "自动"),
        (DictionaryLanguage.Chinese, "中文"),
        (DictionaryLanguage.Japanese, "日文"),
        (DictionaryLanguage.Korean, "韩文"),
        (DictionaryLanguage.English, "英文")
    ];

    private readonly AppSettings current;
    private readonly bool hasProject;

    public SettingsWindow() : this(new AppSettings(), null) { }

    public SettingsWindow(AppSettings current, int? projectDpi)
    {
        InitializeComponent();
        this.current = current;
        hasProject = projectDpi.HasValue;
        PageDpi.ItemsSource = SelectionDpi.ItemsSource = ProjectDpi.ItemsSource = Resolutions;
        Language.ItemsSource = Languages.Select(choice => choice.Label).ToArray();
        ProjectRow.IsVisible = ProjectDpi.IsEnabled = hasProject;
        ProjectDpi.SelectedIndex = projectDpi == 600 ? 1 : 0;
        ShowDefaults(current);
    }

    private void ShowDefaults(AppSettings settings)
    {
        PageDpi.SelectedIndex = settings.PageOcrDpi == 600 ? 1 : 0;
        SelectionDpi.SelectedIndex = settings.SelectionOcrDpi == 600 ? 1 : 0;
        Compare.IsChecked = settings.CompareWithSurya;
        Language.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, choice => choice.Language == settings.DictionaryLanguage));
        FitPage.IsChecked = settings.FitPageOnOpen;
        ShowInspector.IsChecked = settings.ShowInspectorOnOpen;
    }

    private void RestoreClicked(object? sender, RoutedEventArgs e) => ShowDefaults(new AppSettings());

    private void CancelClicked(object? sender, RoutedEventArgs e) => Close(null);

    private void SaveClicked(object? sender, RoutedEventArgs e)
    {
        var defaults = current with
        {
            PageOcrDpi = ReadDpi(PageDpi),
            SelectionOcrDpi = ReadDpi(SelectionDpi),
            CompareWithSurya = Compare.IsChecked == true,
            DictionaryLanguage = Languages[Language.SelectedIndex].Language,
            FitPageOnOpen = FitPage.IsChecked == true,
            ShowInspectorOnOpen = ShowInspector.IsChecked == true
        };
        Close(new SettingsResult(defaults, hasProject ? ReadDpi(ProjectDpi) : null));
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
}
