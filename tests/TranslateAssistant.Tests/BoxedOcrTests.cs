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

    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task StaggeredCropsDoNotResegmentAnExistingParagraphOrCreateOutsideDifferences(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "paragraph.pdf");
        OcrLine firstRow = Line("조용히 기다렸다.아이는 고개를", .10, .32, .72) with
        {
            Words = [new("조용히 기다렸다.", PageQuad.FromRect(new(.10, .32, .31, .024))),
                new("아이는 고개를", PageQuad.FromRect(new(.43, .32, .39, .024)))]
        };
        OcrLine secondRow = Line("돌렸다.그 모습이 어둠 속으로 사라졌다.", .10, .36, .72) with
        {
            Words = [new("돌렸다.", PageQuad.FromRect(new(.10, .36, .16, .024))),
                new("그 모습이 어둠 속으로 사라졌다.", PageQuad.FromRect(new(.28, .36, .54, .024)))]
        };
        document.TryApplyOcr(0, [firstRow, secondRow], false, default);
        document.TryApplySurya(0, [firstRow, secondRow with { Text = "돌렸다.그 모습이 어둠 속으로 사라진다.", Words = [] }], null, default);
        var before = document.CreateSentenceOutline().GetPage(0);
        var outsideMarks = before.SelectMany(item => OcrComparison.Compare(item, document.State.Ocr).DifferenceRegions(0)).ToHashSet();
        var original = Assert.Single(before);
        Assert.NotEmpty(outsideMarks);
        var firstCrop = Line("아이는 고개를", .43, .32, .39);
        var secondCrop = Line("돌렸다.", .10, .36, .16);
        PageRect[] boxes = [firstCrop.Region.Bounds, secondCrop.Region.Bounds];
        Guid id = Guid.NewGuid();
        var secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;

        Assert.True(document.TryApplyRegionOcr(0, id, [firstCrop, secondCrop], firstEngine, boxes, default, comparisonPending: true));
        Assert.True(document.TryApplyRegionOcr(0, id, [firstCrop, secondCrop with { Text = "돌렸다!" }], secondEngine,
            boxes, default, comparisonPending: false));

        var after = document.CreateSentenceOutline().GetPage(0);
        Assert.Equal(2, after.Count);
        var remainder = Assert.Single(after, item => item.SelectionId is null);
        Assert.Equal(original.Id, remainder.Id);
        Assert.Equal("조용히 기다렸다. 그 모습이 어둠 속으로 사라졌다.", remainder.Text);
        Assert.All(OcrComparison.Compare(remainder, document.State.Ocr).DifferenceRegions(0),
            mark => Assert.Contains(mark, outsideMarks));
        var boxed = Assert.Single(after, item => item.SelectionId == id);
        var boxedMarks = OcrComparison.Compare(boxed, document.State.Ocr).DifferenceRegions(0);
        Assert.All(boxed.Locations.SelectMany(location => location.Regions).Concat(boxedMarks),
            region => Assert.Contains(boxes, box => OcrSelectionScope.Contains(box, region.Bounds)));
    }

    [Theory]
    [InlineData(true, OcrEngine.Paddle)]
    [InlineData(true, OcrEngine.Surya)]
    [InlineData(false, OcrEngine.Paddle)]
    [InlineData(false, OcrEngine.Surya)]
    public async Task APartialBoxDoesNotRestoreADeletedSentenceOrModifyAConfirmedOne(bool deleted, OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed-reviewed.pdf");
        OcrLine original = Line("Keep the first part and correct this ending.", .10, .30, .72);
        document.TryApplyOcr(0, [original], false, default);
        document.TryApplySurya(0, [original with { Text = "Keep the first part and correct that ending." }], null, default);
        var before = Assert.Single(document.CreateSentenceOutline().Entries);
        if (deleted)
            document.SetSentenceDeleted(before, deleted: true);
        else
        {
            document.ConfirmSentenceOriginal(before, "A previously reviewed source sentence.");
            document.ConfirmSentenceTranslation(before, "已确认的整句译文");
        }

        Guid selection = Guid.NewGuid();
        var crop = Line("correct this ending.", .48, .30, .34);
        PageRect[] boxes = [crop.Region.Bounds];
        var otherEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;
        Assert.True(document.TryApplyRegionOcr(0, selection, [crop], firstEngine, boxes, default, comparisonPending: true));
        CheckOutline();
        Assert.True(document.TryApplyRegionOcr(0, selection, [crop], otherEngine, boxes, default, comparisonPending: false));
        CheckOutline();

        string archive = files.PathFor("boxed-reviewed.taproj");
        await document.SaveAsync(archive);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal(deleted ? [selection] : new Guid?[] { null, selection },
            reopened.CreateSentenceOutline().GetPage(0).Select(entry => entry.SelectionId));

        void CheckOutline()
        {
            var after = document.CreateSentenceOutline();
            var boxed = Assert.Single(after.Entries, entry => entry.SelectionId == selection);
            Assert.Equal(boxes[0], Assert.Single(boxed.Locations[0].Regions).Bounds);
            Assert.Same(boxed, after.Find(0, new PagePoint(.61, .312)));
            if (deleted)
            {
                Assert.Single(after.Entries);
                Assert.Null(after.Find(0, new PagePoint(.20, .312)));
                return;
            }
            var remaining = Assert.Single(after.Entries, entry => entry.Id == before.Id);
            Assert.Equal(before.Text, remaining.Text);
            Assert.Equal(before.Locations[0].Regions, remaining.Locations[0].Regions);
            Assert.True(document.GetSentenceEdit(remaining)?.OriginalConfirmed);
            Assert.Equal("已确认的整句译文", document.GetSentenceEdit(remaining)?.Translation);
        }
    }

    [Fact]
    public void BoxedRemainderCannotResurfaceAnInputConsumedByAnOlderLayout()
    {
        var original = Line("This source was already manually split.", .10, .30, .72);
        var pages = new Dictionary<int, PageOcr> { [0] = new([original], []) };
        var input = Assert.Single(SentenceOutline.Create(pages).Entries);
        var layout = SentenceLayoutEdit.Split(input, input.Text, 15) with
        {
            Inputs = [new("old-id", [new(0, [PageQuad.FromRect(new(.10, .30, .69, .024))])])]
        };
        Assert.DoesNotContain(SentenceLayoutEdit.Apply(SentenceOutline.Create(pages), [layout]).Entries, x => x.Id == input.Id);
        Guid selected = Guid.NewGuid();
        var crop = Line("This source was already manually", .10, .30, .65) with { SelectionId = selected };
        pages[0] = pages[0].WithRegionOcr([crop], OcrEngine.Paddle, [crop.Region.Bounds], null, selected);

        var outline = SentenceLayoutEdit.Apply(SentenceOutline.Create(pages), [layout]);

        Assert.DoesNotContain(outline.Entries, x => x.Id == input.Id);
        Assert.Single(outline.Entries, x => x.SelectionId == selected);
        Assert.Equal(3, outline.Entries.Count);
    }

    [Fact]
    public void ReloadedBoxedResultsCannotDrawOrReadOutsideTheirRecordedSelection()
    {
        Guid selected = Guid.NewGuid();
        var inside = Line("Inside.", .10, .30, .18) with { SelectionId = selected };
        var outside = Line("Outside.", .40, .30, .23) with { SelectionId = selected, Engine = OcrEngine.Surya };
        PageRect box = inside.Region.Bounds;
        var pages = new Dictionary<int, PageOcr>
        {
            [0] = new([], [inside], [outside])
            {
                SelectionAreas = new() { [selected] = [box] },
                ComparedSelections = [selected]
            }
        };

        SentenceOutlineEntry entry = Assert.Single(SentenceOutline.Create(pages).Entries);
        Assert.Equal(inside.Text, entry.Text);
        var comparison = OcrComparison.Compare(entry, pages);
        Assert.Empty(comparison.SuryaText);
        Assert.NotEmpty(comparison.DifferenceRegions(0));
        Assert.All(comparison.DifferenceRegions(0), quad => Assert.True(OcrSelectionScope.Contains(box, quad.Bounds)));
    }

    [Fact]
    public async Task TheNewestBoxWinsHitTestingOverAnOverlappingReviewedBox()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed-overlap.pdf");
        var previous = Line("A longer confirmed sentence.", .10, .30, .62);
        Guid oldId = Guid.NewGuid();
        document.TryApplyRegionOcr(0, oldId, [previous], OcrEngine.Paddle, [previous.Region.Bounds], default);
        var old = Assert.Single(document.CreateSentenceOutline().Entries);
        document.ConfirmSentenceOriginal(old, old.Text);

        var crop = Line("confirmed", .34, .30, .18);
        Guid latest = Guid.NewGuid();
        document.TryApplyRegionOcr(0, latest, [crop], OcrEngine.Paddle, [crop.Region.Bounds], default);

        var outline = document.CreateSentenceOutline();
        Assert.Equal(latest, outline.Find(0, new PagePoint(.42, .312))?.SelectionId);
        Assert.Equal(oldId, outline.Find(0, new PagePoint(.25, .312))?.SelectionId);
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
        document.ConfirmSentenceOriginal(entry, original.Text);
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

        document.ConfirmSentenceOriginal(boxed, replacement.Text);
        var newParts = document.SplitSentence(boxed.Id, replacement.Text.IndexOf(' ') + 1);
        Assert.Equal(newParts.Select(part => part.Id), document.CreateSentenceOutline().GetPage(0).Select(item => item.Id));
        Assert.True(document.UndoSentenceLayout());
        Assert.Equal(selection, Assert.Single(document.CreateSentenceOutline().GetPage(0)).SelectionId);
        Assert.True(document.TryUndoRegionOcr(0));
        Assert.Empty(document.CreateSentenceOutline().GetPage(0));
    }

    private static OcrLine Line(string text, double x, double y, double width) =>
        new(text, PageQuad.FromRect(new(x, y, width, .024)), .99, []);

    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task BroadDetectionCannotCreateAnEntryInTheGapOrOverwriteABoxWithNoResult(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed-neighbors.pdf");
        var first = Line("A", .107, .30, .020);
        var gap = Line("X", .134, .30, .009);
        var last = Line("B", .149, .30, .021);
        var preserved = Line("Already reviewed.", .26, .55, .30);
        var original = Line("A X B", .107, .30, .063) with
        {
            Words = [new("A", first.Region), new("X", gap.Region), new("B", last.Region)]
        };
        document.TryApplyOcr(0, [first, gap, last, preserved], false, default);
        document.TryApplySurya(0, [gap, preserved], null, default);
        PageRect[] boxes = [new(.10, .293, .030, .038), new(.146, .293, .030, .038), preserved.Region.Bounds];
        Guid id = Guid.NewGuid();
        OcrLine rejected = Line("This was never in a selected box.", .20, .65, .48);
        OcrEngine secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;

        Assert.True(document.TryApplyRegionOcr(0, id, [original, rejected], firstEngine, boxes, default, comparisonPending: true));
        Assert.True(document.TryApplyRegionOcr(0, id, [first], secondEngine, boxes, default, comparisonPending: false));

        PageOcr page = document.State.Ocr[0];
        Assert.Contains(gap, page.Automatic);
        Assert.Contains(preserved, page.Automatic);
        Assert.Contains(page.Surya!, line => line.Text == preserved.Text && line.Region == preserved.Region);
        Assert.DoesNotContain(page.VisibleLines(), line => line.Text.Contains(rejected.Text, StringComparison.Ordinal));
        SentenceOutline outline = document.CreateSentenceOutline();
        var boxed = Assert.Single(outline.GetPage(0), entry => entry.SelectionId == id);
        Assert.Equal("A B", boxed.Text);
        Assert.Equal(2, boxed.Locations[0].Regions.Count);
        Assert.All(boxed.TextRegions, item => Assert.Contains(boxes.Take(2), area => OcrSelectionScope.Contains(area, item.Region.Bounds)));
        Assert.NotEqual(boxed, outline.Find(0, new PagePoint(.138, .312)));
        Assert.NotEqual(OcrAgreement.Unchecked, OcrComparison.Compare(boxed, document.State.Ocr).Agreement);
    }

    [Theory]
    [InlineData(OcrEngine.Paddle)]
    [InlineData(OcrEngine.Surya)]
    public async Task AllOutOfBoundsResultsLeaveTheExistingPageAndUndoHistoryAlone(OcrEngine firstEngine)
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var document = await DocumentSession.ImportAsync(input, "boxed-unchanged.pdf");
        var existing = Line("Already recognized here.", .14, .30, .35);
        document.TryApplyOcr(0, [existing], false, default);
        document.TryApplySurya(0, [existing], null, default);
        PageOcr before = document.State.Ocr[0];
        var outside = Line("Outside the box.", .21, .62, .35);
        Guid id = Guid.NewGuid();
        OcrEngine secondEngine = firstEngine == OcrEngine.Paddle ? OcrEngine.Surya : OcrEngine.Paddle;

        Assert.True(document.TryApplyRegionOcr(0, id, [outside], firstEngine, [existing.Region.Bounds], default, comparisonPending: true));
        Assert.True(document.TryApplyRegionOcr(0, id, [outside], secondEngine, [existing.Region.Bounds], default, comparisonPending: false));

        Assert.Same(before, document.State.Ocr[0]);
        Assert.False(document.CanUndoRegionOcr(0));
    }
}
