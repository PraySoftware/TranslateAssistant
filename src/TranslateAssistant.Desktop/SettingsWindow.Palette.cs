using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop;

public sealed partial class SettingsWindow
{
    private string paletteName = "default";
    private Dictionary<string, string> colors = [];
    private Dictionary<string, Dictionary<string, string>> presets = [];
    private readonly string[] schemeIds = ["default", "jade", "iris", "clay"];
    private bool darkColors;

    private void ShowPalette(AppSettings settings)
    {
        paletteName = settings.PaletteName;
        colors = new(settings.PaletteColors ?? []);
        presets = new(settings.CustomPalettes ?? []);
        darkColors = ActualThemeVariant == ThemeVariant.Dark;
        BuildPalette();
    }

    private void BuildPalette()
    {
        var children = PaletteEditor.Children;
        children.Clear();
        string[] ids = [.. schemeIds, .. presets.Keys.Select(n => "user:" + n)];
        string[] titles = [Ui.Text("默认配色"), Ui.Text("青玉"), Ui.Text("鸢尾"), Ui.Text("陶土"), .. presets.Keys];
        var choices = new ComboBox
        {
            ItemsSource = titles, SelectedIndex = Array.IndexOf(ids, paletteName),
            PlaceholderText = Ui.Text("自定义"), Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var save = new Button { Content = Ui.Text("另存为预设"), Classes = { "secondary" } };
        var remove = new Button { Content = Ui.Text("删除"), Classes = { "quiet" }, IsVisible = paletteName.StartsWith("user:") };
        var actions = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 8, Children = { choices, save, remove } };
        Grid.SetColumn(save, 1);
        Grid.SetColumn(remove, 2);
        children.Add(actions);
        var mode = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 10, 0, 6) };
        foreach (bool night in new[] { false, true })
        {
            var button = new Button { Content = night ? Ui.Text("深色") : Ui.Text("浅色"), Classes = { night == darkColors ? "tonal" : "quiet" } };
            button.Click += (_, _) =>
            {
                darkColors = night;
                BuildPalette();
                RequestedThemeVariant = night ? ThemeVariant.Dark : ThemeVariant.Light;
            };
            mode.Children.Add(button);
        }
        children.Add(mode);
        choices.SelectionChanged += (_, _) =>
        {
            if (choices.SelectedIndex < 0) return;
            paletteName = ids[choices.SelectedIndex];
            colors = paletteName.StartsWith("user:") ? new(presets[paletteName[5..]]) : App.Scheme(paletteName);
            App.ApplyPalette(colors);
            BuildPalette();
        };
        save.Click += async (_, _) =>
        {
            var field = new TextBox { Classes = { "outlineInput" }, MaxLength = 48, PlaceholderText = Ui.Text("预设名称") };
            var ok = new Button { Classes = { "primary" }, Content = Ui.Text("保存"), IsDefault = true, IsEnabled = false };
            var cancel = new Button { Content = Ui.Text("取消") };
            var dialog = MainWindow.MakeDialog(Ui.Text("另存为预设"), field, cancel, ok);
            field.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(field.Text) &&
                !titles.Contains(field.Text.Trim(), StringComparer.OrdinalIgnoreCase);
            cancel.Click += (_, _) => dialog.Close(false);
            ok.Click += (_, _) => dialog.Close(true);
            dialog.Opened += (_, _) => field.Focus();
            if (await dialog.ShowDialog<bool>(this))
            {
                string name = field.Text!.Trim();
                presets[name] = new(colors);
                paletteName = "user:" + name;
                BuildPalette();
            }
        };
        remove.Click += (_, _) =>
        {
            presets.Remove(paletteName[5..]);
            paletteName = "custom";
            BuildPalette();
        };

        string prefix = darkColors ? "Dark." : "Light.";
        var rows = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 22, RowSpacing = 3 };
        children.Add(rows);
        int index = 0;
        foreach (var (role, label) in PaletteLabels())
        {
            var key = prefix + role;
            var (_, original) = App.Palette[key];
            if (index % 2 == 0) rows.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var swatch = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1), BorderBrush = App.Palette[prefix + "ReaderInputBorder"].Brush };
            var hex = new TextBlock { FontSize = 11, Foreground = App.Palette[prefix + "ReaderMuted"].Brush, VerticalAlignment = VerticalAlignment.Center };
            var labelText = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            var line = new Grid { ColumnDefinitions = new("Auto,*,Auto"), ColumnSpacing = 10, Children = { swatch, labelText, hex } };
            Grid.SetColumn(labelText, 1);
            Grid.SetColumn(hex, 2);
            var button = new Button { Content = line, Classes = { "quiet" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 7) };
            void Refresh()
            {
                hex.Text = colors.GetValueOrDefault(key, App.Hex(original));
                swatch.Background = Brush.Parse(hex.Text);
            }
            Refresh();
            button.Click += async (_, _) =>
            {
                if (await PickColor(label, Color.Parse(hex.Text!), original) is not { } value) return;
                colors[key] = value;
                paletteName = "custom";
                choices.SelectedIndex = -1;
                remove.IsVisible = false;
                App.ApplyPalette(colors);
                Refresh();
            };
            Grid.SetRow(button, index / 2);
            Grid.SetColumn(button, index++ % 2);
            rows.Children.Add(button);
        }
    }

    private async Task<string?> PickColor(string label, Color color, Color original)
    {
        var sample = new Border { Height = 60, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(color) };
        var input = new TextBox { Text = App.Hex(color), MaxLength = 7, Classes = { "outlineInput" } };
        var sliders = new[] { color.R, color.G, color.B }.Select(value =>
            new Slider { Minimum = 0, Maximum = 255, TickFrequency = 1, IsSnapToTickEnabled = true, Value = value }).ToArray();
        var body = new StackPanel { Children = { sample, input }, Spacing = 8 };
        var restore = new Button { Content = Ui.Text("还原") };
        var cancel = new Button { Content = Ui.Text("取消") };
        var ok = new Button { Content = Ui.Text("确定"), Classes = { "primary" }, IsDefault = true };
        var dialog = MainWindow.MakeDialog(label, body, restore, cancel, ok);
        bool changing = false;
        for (int i = 0; i < sliders.Length; i++)
        {
            var bar = sliders[i];
            var channel = new TextBlock { Text = "RGB"[i].ToString(), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(bar, 1);
            body.Children.Add(new Grid { ColumnDefinitions = new("24,*"), Children = { channel, bar } });
            bar.ValueChanged += (_, _) =>
            {
                if (!changing) input.Text = App.Hex(Color.FromRgb((byte)sliders[0].Value, (byte)sliders[1].Value, (byte)sliders[2].Value));
            };
        }
        input.TextChanged += (_, _) =>
        {
            ok.IsEnabled = false;
            if (input.Text is not { Length: 7 } hex || hex[0] != '#' || !Color.TryParse(hex, out var value)) return;
            ok.IsEnabled = true;
            changing = true;
            sliders[0].Value = value.R; sliders[1].Value = value.G; sliders[2].Value = value.B;
            changing = false;
            sample.Background = new SolidColorBrush(value);
        };
        restore.Click += (_, _) => input.Text = App.Hex(original);
        cancel.Click += (_, _) => dialog.Close();
        ok.Click += (_, _) => dialog.Close(input.Text);
        return await dialog.ShowDialog<string?>(this);
    }

    private static (string Key, string Label)[] PaletteLabels() =>
    [
        ("ReaderSurface", Ui.Text("面板背景")),
        ("ReaderAccent", Ui.Text("强调色")),
        ("ReaderCta", Ui.Text("主按钮")),
        ("ReaderOnCta", Ui.Text("主按钮文字")),
        ("ReaderCtaHover", Ui.Text("按钮悬停")),
        ("ReaderCtaPressed", Ui.Text("按钮按下")),
        ("ReaderInk", Ui.Text("正文")),
        ("ReaderMuted", Ui.Text("次要文字")),
        ("ReaderDivider", Ui.Text("分隔线")),
        ("ReaderInputBorder", Ui.Text("输入框边线")),
        ("ReaderHover", Ui.Text("悬停背景")),
        ("ReaderSelected", Ui.Text("选中背景")),
        ("ReaderInset", Ui.Text("内嵌背景")),
        ("ReaderCanvas", Ui.Text("画布")),
        ("ReaderSecondaryInk", Ui.Text("辅助文字")),
        ("ReaderSuccess", Ui.Text("成功文字")),
        ("ReaderSuccessFill", Ui.Text("成功背景")),
        ("ReaderError", Ui.Text("错误文字")),
        ("ReaderErrorFill", Ui.Text("错误背景")),
        ("MdTonalContainer", Ui.Text("选项底色")),
        ("MdOnTonalContainer", Ui.Text("选项文字")),
        ("MdTonalHover", Ui.Text("选项悬停")),
        ("MdSurfaceHigh", Ui.Text("浮层背景")),
        ("MdKeycapSurface", Ui.Text("键帽背景")),
        ("MdKeycapBorder", Ui.Text("键帽边线")),
        ("MdStatusBarBg", Ui.Text("状态栏")),
        ("AnalysisBlue", Ui.Text("分析 · 蓝")),
        ("AnalysisBlueFill", Ui.Text("分析底色 · 蓝")),
        ("AnalysisGreen", Ui.Text("分析 · 绿")),
        ("AnalysisGreenFill", Ui.Text("分析底色 · 绿")),
        ("AnalysisOrange", Ui.Text("分析 · 橙")),
        ("AnalysisOrangeFill", Ui.Text("分析底色 · 橙")),
        ("AnalysisAmber", Ui.Text("分析 · 琥珀")),
        ("AnalysisAmberFill", Ui.Text("分析底色 · 琥珀")),
        ("AnalysisRose", Ui.Text("分析 · 玫红")),
        ("AnalysisRoseFill", Ui.Text("分析底色 · 玫红")),
        ("AnalysisTeal", Ui.Text("分析 · 青")),
        ("AnalysisTealFill", Ui.Text("分析底色 · 青")),
        ("AnalysisIndigo", Ui.Text("分析 · 靛")),
        ("AnalysisIndigoFill", Ui.Text("分析底色 · 靛")),
        ("AnalysisGray", Ui.Text("分析 · 灰")),
        ("AnalysisGrayFill", Ui.Text("分析底色 · 灰")),
    ];
}
