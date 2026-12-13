using Avalonia.Controls;
using Avalonia.Interactivity;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Desktop;

public sealed partial class MainWindow
{
    private async void BatchImportClicked(object? sender, RoutedEventArgs e)
    {
        if (session is not { } owner || word is null || wordCommandRunning || busyWithFile || closing) return;
        var range = new ComboBox { ItemsSource = new[] { Ui.Text("当前页"), Ui.Text("全部页面"), Ui.Text("自定义页码") }, SelectedIndex = 0 };
        var pages = new TextBox { PlaceholderText = Ui.Text("如 1-5, 8"), IsVisible = false };
        range.SelectionChanged += (_, _) => pages.IsVisible = range.SelectedIndex == 2;
        var mode = new ComboBox { ItemsSource = new[] { Ui.Text("仅已确认译文"), Ui.Text("原文与译文双语对照") }, SelectedIndex = 0 };
        var paragraphs = new ComboBox { ItemsSource = new[] { Ui.Text("每句一段"), Ui.Text("同页合并为一段") }, SelectedIndex = 0 };
        var error = new TextBlock { Foreground = App.Brush("ReaderError"), TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var cancel = new Button { Content = Ui.Text("取消"), Classes = { "secondary" }, IsCancel = true };
        var import = new Button { Content = Ui.Text("导入"), Classes = { "primary" }, IsDefault = true };
        var dialog = MakeDialog(Ui.Text("从大纲批量导入…"), new StackPanel { Spacing = 12, Children = { range, pages, mode, paragraphs, error } }, cancel, import);
        cancel.Click += (_, _) => dialog.Close();
        import.Click += (_, _) =>
        {
            string? spec = range.SelectedIndex switch { 0 => (CurrentPage + 1).ToString(), 1 => null, _ => pages.Text };
            if (range.SelectedIndex == 2 && string.IsNullOrWhiteSpace(spec))
            {
                error.Text = Ui.Text("请输入自定义页码。");
                return;
            }
            if (!PageRangeParser.TryParse(spec, owner.Document.PageCount, out var selected, out _))
            {
                error.Text = Ui.Format($"页码无效，请输入 1 到 {owner.Document.PageCount} 之间的页码或范围。");
                return;
            }
            var sentences = owner.BuildExportSentences(selected, onlyConfirmedTranslations: true);
            string Text(ExportedSentence sentence) => mode.SelectedIndex == 0 ? sentence.TranslationText : sentence.SourceText + "\n" + sentence.TranslationText;
            string[] content = paragraphs.SelectedIndex == 0 ? sentences.Select(Text).ToArray() :
                sentences.GroupBy(sentence => sentence.Page).Select(group => string.Join("\n", group.Select(Text))).ToArray();
            if (content.Length == 0)
            {
                error.Text = Ui.Text("没有可导出的已确认译文。");
                return;
            }
            if (!word.InsertParagraphs(content))
            {
                error.Text = Ui.Text("请将光标置于可编辑的文档正文。");
                return;
            }
            StatusText.Text = Ui.Format($"已导入 {sentences.Count} 句，共 {content.Length} 段。");
            WordStatus.Text = StatusText.Text;
            dialog.Close();
        };
        await dialog.ShowDialog(this);
    }
}
