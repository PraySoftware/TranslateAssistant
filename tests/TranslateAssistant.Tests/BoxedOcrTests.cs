using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class BoxedOcrTests
{
    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task StaggeredBoxesStayOneEntryWithoutPullingInExistingTextAndCanBeUndone(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed.pdf");
        OcrLine unrelated = Line("A saved sentence before.", .10, .30, .33);
        OcrLine previous = Line("Let the next line", .56, .30, .34);
        OcrLine continuation = Line("wrap around here", .10, .34, .30);
        OcrLine after = Line("another unrelated line", .10, .38, .65);
        OcrLine[] original = [unrelated, previous, continuation, after];
        document.TryApplyOcr(0, original, false, default);
        document.TryApplySurya(0, original, null, default);
        PageOcr before = document.State.Ocr[0];
        var saved = document.CreateSentenceOutline().GetPage(0).Single(entry => entry.Text == unrelated.Text);
        document.ConfirmSentenceTranslation(saved, "已确认的译文");

        Guid id = Guid.NewGuid();
        PageRect[] areas = [new(.08, .335, .34, .031), new(.55, .295, .37, .031)];
        OcrLine[] paddle = [continuation with { Text = "continue here." }, previous with { Text = "Read this and" }];
        OcrLine[] surya = [continuation with { Text = "continue now." }, previous with { Text = "Read this and" }];
        Assert.True(document.TryApplyRegionOcr(0, id, firstEngine == OcrEngine.Paddle ? paddle : surya,
            firstEngine, areas, default, comparisonPending: true));
        SentenceOutlineEntry inProgress = Assert.Single(document.CreateSentenceOutline().GetPage(0), entry => entry.SelectionId == id);
        Assert.Equal(OcrAgreement.Unchecked, OcrComparison.Compare(inProgress, document.State.Ocr).Agreement);

        var secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;
        Assert.True(document.TryApplyRegionOcr(0, id, secondEngine == OcrEngine.Paddle ? paddle : surya,
            secondEngine, areas, default, comparisonPending: false));
        SentenceOutline outline = document.CreateSentenceOutline();
        SentenceOutlineEntry boxed = Assert.Single(outline.GetPage(0), entry => entry.SelectionId == id);
        Assert.Equal("Read this and continue here.", boxed.Text);
        Assert.Same(boxed, outline.Find(0, new PagePoint(.72, .31)));
        Assert.Same(boxed, outline.Find(0, new PagePoint(.20, .35)));
        Assert.NotEqual(boxed, outline.Find(0, new PagePoint(.30, .39)));
        OcrComparison compared = OcrComparison.Compare(boxed, document.State.Ocr);
        Assert.Equal("Read this and continue here.", compared.PaddleText);
        Assert.Equal("Read this and continue now.", compared.SuryaText);
        Assert.Equal(OcrAgreement.Different, compared.Agreement);
        Assert.Contains(document.State.Ocr[0].Automatic, line => line == after);

        document.ConfirmSentenceTranslation(boxed, "框选后确认的译文");
        string path = files.PathFor("boxed.taproj");
        await document.SaveAsync(path);
        using var reopened = await DocumentSession.OpenProjectAsync(path);
        SentenceOutlineEntry restored = Assert.Single(reopened.CreateSentenceOutline().GetPage(0), entry => entry.SelectionId == id);
        Assert.Equal(boxed.Text, restored.Text);
        Assert.Equal(compared.SuryaText, OcrComparison.Compare(restored, reopened.State.Ocr).SuryaText);
        Assert.Equal("框选后确认的译文", reopened.GetSentenceEdit(restored)?.Translation);

        Assert.True(document.TryUndoRegionOcr(0));
        Assert.Same(before, document.State.Ocr[0]);
        Assert.False(document.CanUndoRegionOcr(0));
        Assert.Equal("已确认的译文", document.GetSentenceEdit(saved)?.Translation);
        Assert.Contains(document.State.SentenceEdits!.Values, edit => edit.Translation == "框选后确认的译文");
    }

    [Fact]
    public async Task UndoRemovesNewOcrWhenThePageHadNoResults()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed.pdf");
        OcrLine line = Line("A new line.", .10, .30, .24);
        Assert.True(document.TryApplyRegionOcr(0, Guid.NewGuid(), [line], OcrEngine.Paddle, [line.Region.Bounds], default));
        Assert.True(document.TryUndoRegionOcr(0));
        Assert.Empty(document.State.Ocr);
    }

    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task BoxedRightSentenceKeepsConfirmedLeftSentenceWhenPaddleBoxCoversBoth(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "neighboring-sentences.pdf");
        const string left = "First line is confirmed.";
        const string right = "The second sentence has more text.";
        OcrLine coarse = Line(left + " " + right, .18, .607, .52);
        coarse = coarse with { Words = [new(coarse.Text, coarse.Region)] };
        OcrLine oldSuryaLeft = Line("First line is confirned.", .18, .608, .202);
        OcrLine refreshed = Line(right, .387, .609, .305);
        var area = new PageRect(.385, .601, .324, .036);
        document.TryApplyOcr(0, [coarse], false, default);
        document.TryApplySurya(0, [oldSuryaLeft, refreshed], null, default);
        SentenceOutlineEntry original = Assert.Single(document.CreateSentenceOutline().GetPage(0), entry => entry.Text == left);
        document.ConfirmSentenceOriginal(original, left);
        document.ConfirmSentenceTranslation(original, "这句话已校对。");

        Guid selection = Guid.NewGuid();
        var secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;
        Assert.True(document.TryApplyRegionOcr(0, selection, [refreshed], firstEngine, [area], default, comparisonPending: true));
        Assert.True(document.TryApplyRegionOcr(0, selection, [refreshed], secondEngine, [area], default, comparisonPending: false));

        SentenceOutline outline = document.CreateSentenceOutline();
        var retained = Assert.Single(outline.GetPage(0), entry => entry.Text == left);
        Assert.True(document.GetSentenceEdit(retained)?.OriginalConfirmed);
        Assert.Equal("这句话已校对。", document.GetSentenceEdit(retained)?.Translation);
        var comparison = OcrComparison.Compare(retained, document.State.Ocr);
        Assert.Equal(left, comparison.PaddleText);
        Assert.Equal(oldSuryaLeft.Text, comparison.SuryaText);
        Assert.Equal(right, Assert.Single(outline.GetPage(0), entry => entry.SelectionId == selection).Text);
    }

    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task ANewBoxInAnAreaWithDeletedSplitEntriesStillCreatesAnOutlineEntry(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed-after-split.pdf");
        OcrLine original = Line("먼저 확인한 문장입니다.", .10, .30, .46);
        document.TryApplyOcr(0, [original], false, default);
        var entry = Assert.Single(document.CreateSentenceOutline().GetPage(0));
        var parts = document.SplitSentence(entry.Id, original.Text.IndexOf(' ') + 1);
        foreach (var part in parts)
            document.SetSentenceDeleted(part, deleted: true);
        Assert.Empty(document.CreateSentenceOutline().GetPage(0));

        Guid selection = Guid.NewGuid();
        OcrLine replacement = original with { Text = "새로 확인한 문장입니다." };
        PageRect[] areas = [original.Region.Bounds];
        var secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;
        Assert.True(document.TryApplyRegionOcr(0, selection, [replacement], firstEngine, areas, default, comparisonPending: true));
        Assert.Equal(selection, Assert.Single(document.CreateSentenceOutline().GetPage(0)).SelectionId);
        Assert.True(document.TryApplyRegionOcr(0, selection, [replacement], secondEngine, areas, default, comparisonPending: false));

        var boxed = Assert.Single(document.CreateSentenceOutline().GetPage(0));
        Assert.Equal(selection, boxed.SelectionId);
        Assert.Equal(replacement.Text, boxed.Text);
        Assert.Equal(parts.Select(part => part.Id), document.CreateSentenceOutline(includeDeleted: true).GetPage(0)
            .Where(item => document.GetSentenceEdit(item)?.IsDeleted == true).Select(item => item.Id));

        var newParts = document.SplitSentence(boxed.Id, replacement.Text.IndexOf(' ') + 1);
        Assert.Equal(newParts.Select(part => part.Id), document.CreateSentenceOutline().GetPage(0).Select(item => item.Id));
        Assert.True(document.UndoSentenceLayout());
        Assert.Equal(selection, Assert.Single(document.CreateSentenceOutline().GetPage(0)).SelectionId);
        Assert.True(document.TryUndoRegionOcr(0));
        Assert.Empty(document.CreateSentenceOutline().GetPage(0));
    }

    private static OcrLine Line(string text, double x, double y, double width) =>
        new(text, PageQuad.FromRect(new(x, y, width, .024)), .99, []);
}
