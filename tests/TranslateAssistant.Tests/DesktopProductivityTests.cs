using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

[Collection("Word UI")]
public sealed class DesktopProductivityTests(WordUiFixture ui) : IClassFixture<WordUiFixture>
{
    [Fact]
    public void FindShortcutBelongsOnlyToReaderAndUsesPlatformCommand()
    {
        var chord = ReaderShortcuts.Get(ShortcutAction.FindReplace, new Dictionary<string, string>());
        Assert.Equal(Key.F, chord.Key);
        Assert.Equal(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control, chord.Modifiers);
        Assert.True(ReaderShortcuts.InWorkspace(ShortcutAction.FindReplace, false));
        Assert.False(ReaderShortcuts.InWorkspace(ShortcutAction.FindReplace, true));
        Assert.Null(ReaderShortcuts.Conflict(new Dictionary<string, string>()));
    }

    [Fact]
    public async Task QaWindowFiltersNavigatesAndRechecksAfterTranslationIsConfirmed()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "qa.pdf");
        Assert.True(session.TryApplyOcr(0, [new OcrLine("Unfinished sentence.",
            PageQuad.FromRect(new PageRect(.1, .2, .5, .05)), .98, [])], false, default));
        var entry = Assert.Single(session.CreateSentenceOutline().GetPage(0));
        session.ConfirmSentenceOriginal(entry, "Unfinished sentence.");
        await ui.Session.Dispatch(() =>
        {
            QaIssue? selected = null;
            var window = new QaWindow(session, issue => { selected = issue; return Task.CompletedTask; });
            try
            {
                window.Show();
                var rows = window.FindControl<StackPanel>("IssueList")!;
                var button = Assert.IsType<Button>(Assert.Single(rows.Children));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(entry.Id, selected!.Entry.Id);
                Assert.Equal(0, selected.Page);
                var filter = window.FindControl<ComboBox>("RuleFilter")!;
                filter.SelectedIndex = 1;
                Assert.Empty(rows.Children);
                filter.SelectedIndex = 2;
                Assert.Single(rows.Children);
                session.ConfirmSentenceTranslation(entry, "Finished sentence.");
                window.FindControl<Button>("RecheckButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Empty(rows.Children);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
