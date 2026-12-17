using Avalonia;
using Avalonia.Controls;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Tests;

public sealed class TerminologyWorkbenchTests
{
    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("1-11")]
    [InlineData("4-2")]
    [InlineData("1,,3")]
    [InlineData("1-")]
    [InlineData("1-3-5")]
    [InlineData("a")]
    public void InvalidRangeNeverFallsBackToFullBook(string input) =>
        Assert.Null(TerminologyScanner.ParsePages(input, 10));

    [Fact]
    public async Task ScanCountsOnlySelectedPagesAndPreservesEarlierEvidence()
    {
        var pages = TerminologyScanner.ParsePages(" 2 – 3，3, 5 ", 5)!;
        Assert.Equal([2, 3, 5], pages.Order());
        AgentSentence[] sentences =
        [
            Sentence(1, "다람쥐"), Sentence(2, "에린은 다람쥐"), Sentence(3, "에린이"),
            Sentence(4, "다람쥐"), Sentence(5, "에린을")
        ];
        var existing = Term() with { Occurrences = [new TermOccurrence(0, "old", "에린")] };
        var found = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [], new NameSegmenter()));
        Assert.Equal("에린", found.PrimaryForm.Lemma);
        Assert.Equal([1, 2, 4], found.Occurrences.Select(o => o.Page));
        var updated = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [existing], new NameSegmenter()));
        Assert.Equal([0, 1, 2, 4], updated.Occurrences.Select(o => o.Page));
        Assert.Equal(TermStatus.Locked, updated.Status);
        Assert.Equal("精灵", updated.Category);
        Assert.Equal("Erin", updated.PreferredTranslation("en"));
        Assert.Empty(await TerminologyScanner.ScanSentencesAsync(sentences, pages, AnalysisLanguage.Korean, [updated], new NameSegmenter()));
        var one = Assert.Single(await TerminologyScanner.ScanSentencesAsync(sentences,
            TerminologyScanner.ParsePages("5", 5)!, AnalysisLanguage.Korean, [existing], new NameSegmenter()));
        Assert.Equal([0, 4], one.Occurrences.Select(o => o.Page));

        static AgentSentence Sentence(int page, string text) => new($"s{page}", page, text, text, null, [], true, false);
    }

    private sealed class NameSegmenter : ICjkNlpSegmenter
    {
        public string Version => "fixture";
        public Task<CjkNlpResult?> SegmentAsync(AnalysisLanguage language, string text, bool target,
            IProgress<string>? progress, CancellationToken token) =>
            Task.FromResult<CjkNlpResult?>(new([], [
                new("m0", "t0", "에린", "NNP", "exact", new(0, 2), ""),
                new("m1", "t0", text[2..3], "JX", "exact", new(2, 3), "")
            ], Version));
    }

    [Fact]
    public async Task MultilingualTermsRoundTripAndUseOnlyTheRequestedTranslation()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var term = Term();
        var labels = term.EditLabels(new Dictionary<string, string>
            { ["zh"] = " 艾琳 ", ["ja"] = "エリン" }, TermStatus.Locked);
        Assert.All(labels, l => Assert.True(l.IsLocked));
        Assert.Equal("保留注释", labels.Single(l => l.Language == "en").Notes);
        session.UpsertTerm(term with { Labels = labels });
        string path = files.PathFor("multi.taproj");
        await session.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        var json = reopened.ExportTerminologyJson();
        session.DeleteTerm(term.Id);
        Assert.Equal(1, session.ImportTerminologyJson(json));
        var restored = Assert.Single(session.GetTerms());
        Assert.Equal("精灵", restored.Category);
        Assert.Equal("艾琳", restored.PreferredTranslation("zh"));
        Assert.Equal("エリン", restored.PreferredTranslation("ja"));
        Assert.Null(restored.PreferredTranslation("ko"));
        Assert.Equal("Erin", Assert.Single(session.GetActiveAssistantGlossary("English")).Translation);
        Assert.Equal("精灵", Assert.Single(session.GetActiveAssistantGlossary("日文")).Kind);
        Assert.Equal("エリン", Assert.Single(session.GetActiveAnalysisTermHints("ja", "ko")).PreferredTranslation);
        var edited = restored.EditLabels(new Dictionary<string, string> { ["zh"] = "" }, TermStatus.Accepted);
        Assert.Equal(2, edited.Length);
        Assert.All(edited, label => Assert.False(label.IsLocked));
        session.UpsertTerm(restored with { Labels = edited });
        Assert.Empty(session.GetActiveAssistantGlossary("简体中文"));
    }

    [Fact]
    public async Task LateScanCannotOverwriteManualEditsOrRestoreDeletedEntries()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        session.UpsertTerm(Term());
        var old = session.GetTerms();
        session.UpsertTerm(old.Single() with { CustomKind = "角色" });
        Assert.Equal(0, session.ApplyTermScan(old, old));
        Assert.Equal("角色", session.GetTerms().Single().Category);
        session.DeleteTerm("erin");
        Assert.Equal(0, session.ApplyTermScan(old, old));
        Assert.Empty(session.GetTerms());
    }

    [Fact]
    public async Task DeleteCanBeUndoneAndAllowsRediscoveryWithoutExclusion()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var term = Term();
        session.UpsertTerm(term);
        var stored = Assert.Single(session.GetTerms());
        Assert.True(session.DeleteTerm(term.Id));
        Assert.Empty(session.GetTerms());
        Assert.Equal(ProjectUndoKind.Terminology, session.UndoLastChange());
        Assert.Equal(stored, Assert.Single(session.GetTerms()));

        Assert.True(session.DeleteTerm(term.Id));
        var candidate = term with { Status = TermStatus.Candidate, Labels = [] };
        Assert.Equal(1, session.ApplyTermScan(session.GetTerms(), [candidate]));
        Assert.Equal(TermStatus.Candidate, Assert.Single(session.GetTerms()).Status);
    }

    [Fact]
    public async Task BatchDeleteOnlyRemovesCheckedTermsAndUndoesInOneStep()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        session.UpsertTerms([Term(), Term() with { Id = "b", Status = TermStatus.Candidate },
            Term() with { Id = "c", Status = TermStatus.Rejected }]);
        var before = session.GetTerms().OrderBy(t => t.Id).ToArray();
        Assert.Equal(2, session.DeleteTerms(["erin", "b", "b", "missing"]));
        Assert.Equal("c", Assert.Single(session.GetTerms()).Id);
        Assert.Equal(0, session.DeleteTerms(["b"]));
        Assert.Equal(ProjectUndoKind.Terminology, session.UndoLastChange());
        Assert.Equal(before, session.GetTerms().OrderBy(t => t.Id));
    }

    [Fact]
    public async Task MergeRevalidatesLegacySurfaceAndPreservesRawSpellings()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var main = Term() with { PrimaryForm = new("ko", "주인님은", "주인", "NNG+XSN+JX") };
        var alias = Term() with { Id = "alias", PrimaryForm = new("ko", "사장님이", "사장님", "NNG+XSN+JKS") };
        session.UpsertTerms([main, alias]);
        Assert.Equal("주인님", main.CanonicalName);
        var merged = session.MergeTerms(main.Id, alias.Id)!;
        Assert.Equal("주인님", merged.PrimaryForm.Surface);
        Assert.Equal("주인님", merged.PrimaryForm.Lemma);
        Assert.Contains("사장님", merged.PrimaryForm.SafeAliases);
        Assert.Contains("주인님은", merged.PrimaryForm.SafeVariants);
        Assert.Contains("사장님이", merged.PrimaryForm.SafeVariants);
        Assert.False(TranslateAssistant.Desktop.TerminologyWindow.MatchesQuery(merged, "unmatched"));
        foreach (var key in new[] { "사장님", "주인님", "ERIN", "주인님은" })
            Assert.True(TranslateAssistant.Desktop.TerminologyWindow.MatchesQuery(merged, key));
    }

    internal static TermConcept Term() => new("erin", TermKind.Other, TermStatus.Locked, new TermForm("ko", "에린"),
        [new TermLabel("en", "Erin", Notes: "保留注释")], [], [], [], new GlossaryRule(), "",
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow) { CustomKind = "精灵" };
}

[Collection("Word UI")]
public sealed class TermSelectionTests(WordUiFixture ui)
{
    [Fact]
    public Task ProgressDistinguishesFirstBatchWaitFromCompletedTerms() => ui.Session.Dispatch(() =>
    {
        var window = new TranslateAssistant.Desktop.TerminologyWindow();
        try
        {
            window.ShowScanProgress(new(TermScanStage.Review, 0, 383, Batch: 1, Batches: 6, BatchSize: 64));
            var bar = window.FindControl<ProgressBar>("ScanBar")!;
            Assert.True(bar.IsIndeterminate);
            Assert.Contains("383", window.FindControl<TextBlock>("ScanDetail")!.Text);
            window.ShowScanProgress(new(TermScanStage.Review, 64, 383, Batch: 2, Batches: 6, BatchSize: 64));
            Assert.False(bar.IsIndeterminate);
            Assert.InRange(bar.Value, 16, 17);
            window.ShowScanProgress(new(TermScanStage.Recheck, 1, 1, Batch: 1, Batches: 1, BatchSize: 1));
            Assert.Equal(100, bar.Value);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public async Task HeaderAlignsBothBadgesAndShowsCanonicalNameAndScores()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var term = TerminologyWorkbenchTests.Term() with
        {
            PrimaryForm = new("ko", "하늘은", "하늘", "NNP+JX"), Confidence = .71,
            Evidence = [new TermEvidence("Scanner", "Kiwi") { Assessment = new(.72, .61, .82, "正式专名") }]
        };
        session.UpsertTerm(term);
        await ui.Session.Dispatch(() =>
        {
            var window = new TranslateAssistant.Desktop.TerminologyWindow(session, AnalysisLanguage.Korean,
                "zh", () => throw new InvalidOperationException(), () => [], () => default);
            try
            {
                window.Show();
                window.FindControl<TextBox>("DetailDefinition")!.Text = "edited";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Equal("하늘", window.FindControl<TextBlock>("DetailTitle")!.Text);
                var dirty = window.FindControl<Border>("DirtyDot")!;
                var state = window.FindControl<Border>("DetailStatusPill")!;
                Assert.True(dirty.IsVisible && state.IsVisible);
                Assert.Equal(dirty.Bounds.Center.Y, state.Bounds.Center.Y, 1);
                Assert.True(dirty.Bounds.Right <= state.Bounds.Left);
                Assert.Equal(5, window.FindControl<WrapPanel>("DetailScores")!.Children.Count);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task NarrowingSearchRemovesHiddenTermsFromBatchDeletion()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var term = TerminologyWorkbenchTests.Term();
        session.UpsertTerms([term, term with { Id = "other", PrimaryForm = new TermForm("ko", "엘드르") }]);
        await ui.Session.Dispatch(() =>
        {
            var window = new TranslateAssistant.Desktop.TerminologyWindow(session, AnalysisLanguage.Korean,
                "zh", () => throw new InvalidOperationException(), () => [], () => default);
            try
            {
                window.Show();
                window.FindControl<CheckBox>("SelectAllTerms")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                window.FindControl<TextBox>("SearchBox")!.Text = "에린";
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var delete = window.FindControl<Button>("BatchDeleteButton")!;
                Assert.True(delete.IsVisible);
                delete.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("other", Assert.Single(session.GetTerms()).Id);
                Assert.False(delete.IsVisible);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task DetailFooterStaysInsideWindowWithManyOccurrences()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        TermOccurrence[] occs = Enumerable.Range(0, 12)
            .Select(i => new TermOccurrence(i, $"s{i}", $"Sentence {i} mentioning 에린 clearly.") { Start = 22, Surface = "에린" })
            .ToArray();
        session.UpsertTerm(TerminologyWorkbenchTests.Term() with { Occurrences = occs });
        await ui.Session.Dispatch(() =>
        {
            var window = new TranslateAssistant.Desktop.TerminologyWindow(session, AnalysisLanguage.Korean,
                "zh", () => throw new InvalidOperationException(), () => [], () => default)
            {
                Height = 620
            };
            try
            {
                window.Show();
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var actions = window.FindControl<Border>("DetailActions")!;
                Assert.True(actions.IsVisible);
                var bottom = actions.TranslatePoint(new Avalonia.Point(0, actions.Bounds.Height), window);
                Assert.NotNull(bottom);
                Assert.True(bottom!.Value.Y <= window.ClientSize.Height + 1,
                    $"DetailActions bottom {bottom.Value.Y} exceeded window height {window.ClientSize.Height}");
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task ReviewAdvancesToNextCandidateAndAutoSavesDirtyEdits()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var baseTerm = TerminologyWorkbenchTests.Term() with { Status = TermStatus.Candidate, Labels = [] };
        session.UpsertTerms([
            baseTerm with { Id = "t1", PrimaryForm = new TermForm("ko", "가나다") },
            baseTerm with { Id = "t2", PrimaryForm = new TermForm("ko", "다라마") },
            baseTerm with { Id = "t3", PrimaryForm = new TermForm("ko", "바사아") }
        ]);
        await ui.Session.Dispatch(() =>
        {
            var window = new TranslateAssistant.Desktop.TerminologyWindow(session, AnalysisLanguage.Korean,
                "zh", () => throw new InvalidOperationException(), () => [], () => default);
            try
            {
                window.Show();
                window.FindControl<Button>("StatusCandidateButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                // Edit first item, then move down via keyboard -> should auto-save edit on t1 and select t2
                window.FindControl<TextBox>("DetailDefinition")!.Text = "auto saved note";
                window.Focus();
                window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Down });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal("auto saved note", session.GetTerms().Single(t => t.Id == "t1").Definition);
                Assert.Equal("다라마", window.FindControl<TextBlock>("DetailTitle")!.Text);

                // Confirm t2 via 'E' (unified with reader confirm shortcut) -> should advance to t3 instead of jumping back to t1
                window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.E });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(TermStatus.Accepted, session.GetTerms().Single(t => t.Id == "t2").Status);
                Assert.Equal("바사아", window.FindControl<TextBlock>("DetailTitle")!.Text);

                // Mark t3 as NeedsContext via 'W' (unified with reader review shortcut)
                window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.W });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(TermStatus.NeedsContext, session.GetTerms().Single(t => t.Id == "t3").Status);

                // Remaining candidate t1: reject via 'I', then switch to all and delete via 'X'
                window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.I });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(TermStatus.Rejected, session.GetTerms().Single(t => t.Id == "t1").Status);

                window.FindControl<Button>("StatusAllButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                int beforeDelete = session.GetTerms().Count;
                window.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.X });
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Assert.Equal(beforeDelete - 1, session.GetTerms().Count);
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }

    [Fact]
    public async Task BatchLockAndExcerptHighlightWork()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "terms.pdf");
        var baseTerm = TerminologyWorkbenchTests.Term() with { Status = TermStatus.Candidate };
        session.UpsertTerms([
            baseTerm with { Id = "t1", PrimaryForm = new TermForm("ko", "에린") },
            baseTerm with { Id = "t2", PrimaryForm = new TermForm("ko", "엘드르") }
        ]);
        await ui.Session.Dispatch(() =>
        {
            var occ = new TermOccurrence(0, "s0", "Hello 에린 world") { Start = 6, Surface = "에린" };
            var block = TranslateAssistant.Desktop.TerminologyWindow.BuildHighlightedExcerpt(occ, "에린");
            Assert.NotNull(block.Inlines);
            Assert.Equal(3, block.Inlines!.Count);

            var window = new TranslateAssistant.Desktop.TerminologyWindow(session, AnalysisLanguage.Korean,
                "zh", () => throw new InvalidOperationException(), () => [], () => default);
            try
            {
                window.Show();
                window.FindControl<CheckBox>("SelectAllTerms")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                var batchLock = window.FindControl<Button>("BatchLockButton")!;
                Assert.True(window.FindControl<Border>("BatchActionBar")!.IsVisible);
                batchLock.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Assert.All(session.GetTerms(), t => Assert.Equal(TermStatus.Locked, t.Status));
            }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
