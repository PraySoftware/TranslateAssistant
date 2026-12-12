using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ProEdit.Ribbon.Avalonia;
using ProEdit.Word.Avalonia;
using ReactiveUI.Avalonia;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Desktop;
using TranslateAssistant.Desktop.Localization;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

// Ui.Initialize changes the process-wide interface language.
[CollectionDefinition("Word UI", DisableParallelization = true)]
public sealed class WordUiCollection;

[Collection("Word UI")]
public sealed class WordWorkspaceTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseReactiveUI(static _ => { })
        .With(TranslateAssistant.Desktop.Program.CreateFontOptions())
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [Fact]
    public async Task EditorUsesAppLanguageAndKeepsDocumentText()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(WordWorkspaceTests));
        await session.Dispatch(() =>
        {
            var previous = Ui.LanguageTag;
            try
            {
                foreach (var (language, file, font) in new[]
                {
                    (InterfaceLanguage.Chinese, "文件", "字体"),
                    (InterfaceLanguage.Japanese, "ファイル", "フォント"),
                    (InterfaceLanguage.Korean, "파일", "글꼴"),
                    (InterfaceLanguage.English, "File", "Font")
                })
                {
                    Ui.Initialize(language);
                    var window = new Window { Width = 930, Height = 610 };
                    try
                    {
                        var editor = new WordEditor(window, _ => Task.CompletedTask);
                        window.Content = editor.Control;
                        window.Show();
                        Dispatcher.UIThread.RunJobs();
                        var ribbon = editor.Control.FindControl<RibbonControl>("Ribbon")!;
                        Assert.Equal(file, ribbon.Model!.Tabs.First(t => t.Id == "file").Header);
                        Assert.DoesNotContain(ribbon.GetVisualDescendants().OfType<Border>(),
                            border => border.Classes.Contains("ribbon-topbar") && border.IsEffectivelyVisible);
                        var view = editor.Control.FindControl<DocumentView>("EditorView")!;
                        const string original = "Font File Print 中文 日本語 한국어";
                        Assert.True(view.HandleHostedTextInput(original));
                        Assert.True(editor.IsDirty);
                        var dialog = new FontDialog();
                        dialog.Show(window);
                        Dispatcher.UIThread.RunJobs();
                        Assert.Equal(font, dialog.Title);
                        dialog.Close();
                        Assert.Equal(original, editor.Snapshot().GetParagraph(0).Text);
                    }
                    finally { window.Close(); }
                }
            }
            finally
            {
                Ui.Initialize(previous switch
                {
                    "en" => InterfaceLanguage.English, "ja" => InterfaceLanguage.Japanese,
                    "ko" => InterfaceLanguage.Korean, _ => InterfaceLanguage.Chinese
                });
            }
        }, CancellationToken.None);
    }
}
