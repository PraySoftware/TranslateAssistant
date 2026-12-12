using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private Dictionary<string, WordTemplate> templates = [];
    private bool loadingTemplate;
    private WordTemplate? displayedTemplate;

    private void SetupWordSettings()
    {
        foreach (var box in TemplateFields.GetLogicalDescendants().OfType<AutoCompleteBox>())
        {
            box.ItemsSource = WordTemplateBuilder.Fonts.Value;
            box.TextChanged += (_, _) => TemplateChanged();
        }
        foreach (var n in TemplateFields.GetLogicalDescendants().OfType<NumericUpDown>())
            n.ValueChanged += (_, _) => TemplateChanged();
        foreach (var c in TemplateFields.GetLogicalDescendants().OfType<ComboBox>())
            c.SelectionChanged += (_, _) => TemplateChanged();
        WordFit.IsCheckedChanged += (_, _) => WordZoom.IsEnabled = WordFit.IsChecked != true;
        WordView.SelectionChanged += (_, _) =>
        {
            WordFit.IsEnabled = WordHorizontal.IsEnabled = WordView.SelectedIndex != 4;
            WordZoom.IsEnabled = WordFit.IsEnabled && WordFit.IsChecked != true;
        };
        PictureWrap.SelectionChanged += (_, _) => PictureSide.IsEnabled = PictureWrap.SelectedIndex <= 2;
    }

    private void TemplateChanged()
    {
        if (loadingTemplate || displayedTemplate == ReadTemplate()) return;
        UseTemplate.IsChecked = true;
        TemplateList.SelectedIndex = -1;
        DeletePreset.IsVisible = false;
        TemplateError.IsVisible = false;
    }

    private void LoadWordSettings(WordOptions o)
    {
        WordFull.IsChecked = o.FullWidth;
        WordView.SelectedIndex = o.View;
        WordZoom.Value = o.Zoom;
        WordShape.IsChecked = o.HarfBuzz;
        WordCache.IsChecked = o.PageCache;
        WordRendering.SelectedIndex = o.TextRendering;
        PictureWrap.SelectedIndex = o.Wrap;
        PictureSide.SelectedIndex = o.Side;
        PictureWidth.Value = (decimal)o.MaxWidth;
        PictureHeight.Value = (decimal)o.MaxHeight;
        PictureDistance.Value = (decimal)o.PictureGap;
        PictureShrink.IsChecked = o.Shrink;
        WordFormat.SelectedIndex = o.Format;
        WordMinutes.Value = o.AutoSaveMinutes;
        WordBackup.IsChecked = o.Backup;
        templates = new(o.Presets ?? [], StringComparer.OrdinalIgnoreCase);
        ShowTemplate(o.Template ?? new(), templates.FirstOrDefault(t => t.Value == o.Template).Key);
        UseTemplate.IsChecked = o.Template != null;
    }

    private void ShowTemplate(WordTemplate t, string? name)
    {
        loadingTemplate = true;
        TemplateList.ItemsSource = templates.Keys.Order().ToArray();
        TemplateList.SelectedItem = name;
        DeletePreset.IsVisible = name != null;
        TemplateError.IsVisible = false;
        LatinFont.Text = t.Latin;
        ChineseFont.Text = t.Chinese;
        JapaneseFont.Text = t.Japanese;
        KoreanFont.Text = t.Korean;
        FallbackFont.Text = t.Fallback;
        TemplateLanguage.SelectedIndex = t.Language;
        FontPoints.Value = (decimal)t.Size;
        FirstIndent.Value = (decimal)t.Indent;
        ParaBefore.Value = (decimal)t.Before;
        ParaAfter.Value = (decimal)t.After;
        LineMultiple.Value = (decimal)t.Leading;
        AlignmentChoice.SelectedIndex = t.Alignment;
        PaperChoice.SelectedIndex = t.Paper;
        OrientationChoice.SelectedIndex = t.Landscape ? 1 : 0;
        MarginLeftBox.Value = (decimal)t.Left;
        MarginRightBox.Value = (decimal)t.Right;
        MarginTopBox.Value = (decimal)t.Top;
        MarginBottomBox.Value = (decimal)t.Bottom;
        BindingChoice.SelectedIndex = t.Binding;
        GutterBox.Value = (decimal)t.Gutter;
        ColumnCountBox.Value = t.Columns;
        ColumnGapBox.Value = (decimal)t.Gap;
        displayedTemplate = ReadTemplate();
        loadingTemplate = false;
    }

    private static float Number(NumericUpDown field) => (float)(field.Value ?? field.Minimum);
    private WordTemplate ReadTemplate() => new()
    {
        Latin = LatinFont.Text?.Trim() ?? "", Chinese = ChineseFont.Text?.Trim() ?? "",
        Japanese = JapaneseFont.Text?.Trim() ?? "", Korean = KoreanFont.Text?.Trim() ?? "",
        Fallback = FallbackFont.Text?.Trim() ?? "", Language = TemplateLanguage.SelectedIndex,
        Size = Number(FontPoints), Indent = Number(FirstIndent), Before = Number(ParaBefore),
        After = Number(ParaAfter), Leading = Number(LineMultiple), Alignment = AlignmentChoice.SelectedIndex,
        Paper = PaperChoice.SelectedIndex, Landscape = OrientationChoice.SelectedIndex == 1,
        Left = Number(MarginLeftBox), Right = Number(MarginRightBox), Top = Number(MarginTopBox),
        Bottom = Number(MarginBottomBox), Binding = BindingChoice.SelectedIndex, Gutter = Number(GutterBox),
        Columns = (int)Number(ColumnCountBox), Gap = Number(ColumnGapBox)
    };

    private WordOptions ReadWordSettings() => new()
    {
        Template = UseTemplate.IsChecked == true ? ReadTemplate() : null,
        Presets = templates.Count == 0 ? null : templates, FullWidth = WordFull.IsChecked == true,
        View = WordView.SelectedIndex, Zoom = (int)Number(WordZoom), HarfBuzz = WordShape.IsChecked == true,
        PageCache = WordCache.IsChecked == true, TextRendering = WordRendering.SelectedIndex,
        Wrap = PictureWrap.SelectedIndex, Side = PictureSide.SelectedIndex, PictureGap = Number(PictureDistance),
        MaxWidth = Number(PictureWidth), MaxHeight = Number(PictureHeight), Shrink = PictureShrink.IsChecked == true,
        Format = WordFormat.SelectedIndex, AutoSaveMinutes = (int)Number(WordMinutes), Backup = WordBackup.IsChecked == true
    };

    private bool CheckTemplate()
    {
        if (UseTemplate.IsChecked != true || ReadTemplate().IsValid()) return true;
        SettingsSearch.Text = "";
        SearchSettings();
        SelectCategory(SettingsPages.Children.IndexOf(TemplatePage));
        TemplateError.Text = Ui.Text("请检查页边距和分栏宽度。");
        TemplateError.IsVisible = true;
        TemplateError.BringIntoView();
        return false;
    }

    private void SelectTemplate(object? sender, SelectionChangedEventArgs e)
    {
        if (loadingTemplate || TemplateList.SelectedItem is not string name || !templates.TryGetValue(name, out var template)) return;
        ShowTemplate(template, name);
        UseTemplate.IsChecked = true;
    }

    private async void SaveTemplate(object? sender, RoutedEventArgs e)
    {
        UseTemplate.IsChecked = true;
        if (!CheckTemplate()) return;
        var input = new TextBox { MaxLength = 48, PlaceholderText = Ui.Text("预设名称"), Classes = { "outlineInput" } };
        var cancel = new Button { Content = Ui.Text("取消") };
        var save = new Button { Content = Ui.Text("保存"), IsDefault = true, IsEnabled = false, Classes = { "primary" } };
        var dialog = MainWindow.MakeDialog(Ui.Text("另存为预设"), input, cancel, save);
        input.TextChanged += (_, _) => save.IsEnabled = !string.IsNullOrWhiteSpace(input.Text) && !templates.ContainsKey(input.Text.Trim());
        dialog.Opened += (_, _) => input.Focus();
        cancel.Click += (_, _) => dialog.Close(false);
        save.Click += (_, _) => dialog.Close(true);
        if (!await dialog.ShowDialog<bool>(this)) return;
        string name = input.Text!.Trim();
        templates[name] = ReadTemplate();
        ShowTemplate(templates[name], name);
    }

    private void DeleteTemplate(object? sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not string name) return;
        templates.Remove(name);
        ShowTemplate(ReadTemplate(), null);
    }
}
