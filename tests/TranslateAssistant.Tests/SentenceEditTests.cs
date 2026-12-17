using System.Globalization;
using System.Text;
using System.Text.Json;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class SentenceEditTests
{
    [Fact]
    public async Task ConfirmingUnchangedOriginalPersistsTheReviewAndKeepsTheRawReadings()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        OcrLine original = Line("The recognized text.", .2);
        session.TryApplyOcr(0, [original], false, default);
        session.TryApplySurya(0, [original with { Text = "An alternate reading." }], null, default);
        var entry = Assert.Single(session.CreateSentenceOutline().Entries);
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(entry, session.State.Ocr).Agreement);
        Assert.Null(session.GetSentenceEdit(entry));

        session.ConfirmSentenceOriginal(entry, entry.Text);

        Assert.True(session.GetSentenceEdit(entry)?.OriginalConfirmed);
        Assert.Null(session.GetSentenceEdit(entry)?.OriginalText);
        string path = files.PathFor("review.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        var restoredEntry = Assert.Single(restored.CreateSentenceOutline().Entries);
        Assert.True(restored.GetSentenceEdit(restoredEntry)?.OriginalConfirmed);
        Assert.Equal(OcrAgreement.Different, OcrComparison.Compare(restoredEntry, restored.State.Ocr).Agreement);
    }

    [Fact]
    public async Task DeletingNonAdjacentSentencesAcrossPagesIsOneUndoStep()
    {
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(0, [Line("Alpha. Beta.", .2)], false, default);
        session.TryApplyOcr(1, [Line("Gamma.", .2)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        session.ConfirmSentenceTranslation(entries[0], "甲。");
        session.SetSentenceTags(entries[2], ["review"]);
        session.DeleteSentences([entries[0], entries[2], entries[0]]);
        Assert.Equal("Beta.", Assert.Single(session.CreateSentenceOutline().Entries).Text);
        Assert.Equal(ProjectUndoKind.Deletion, session.UndoLastChange());
        Assert.Equal(3, session.CreateSentenceOutline().Entries.Count);
        Assert.Equal("甲。", session.GetSentenceEdit(entries[0])?.Translation);
        Assert.Equal(["review"], session.GetSentenceEdit(entries[2])?.Tags);
    }

    [Fact]
    public async Task DeletingAndRestoringASentencePreservesItsTextTranslationAndTags()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(0, [Line("Alpha. Beta.", .2)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        session.ConfirmSentenceOriginal(entries[0], "Corrected Alpha.");
        session.ConfirmSentenceTranslation(entries[0], "甲。");
        session.ConfirmSentenceTranslation(entries[1], "乙。");
        session.SetSentenceTags(entries[0], [" Chapter 1 ", "Key term", "Chapter 1", " "]);
        session.SetSentenceDeleted(entries[0], true);

        var visible = session.CreateSentenceOutline();
        Assert.Equal("Beta.", Assert.Single(visible.Entries).Text);
        Assert.Null(visible.Find(0, new PagePoint(.2, .21)));
        Assert.Equal("乙。", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
        string path = files.PathFor("deleted.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        var deleted = restored.CreateSentenceOutline(includeDeleted: true).Entries[0];
        var edit = restored.GetSentenceEdit(deleted);
        Assert.True(edit?.IsDeleted);
        Assert.True(edit?.OriginalConfirmed);
        Assert.Equal(["Chapter 1", "Key term"], edit?.Tags);
        Assert.False(restored.GetSentenceEdit(entries[1])?.IsDeleted);

        restored.SetSentenceDeleted(deleted, false);
        Assert.Equal(2, restored.CreateSentenceOutline().Entries.Count);
        Assert.Equal("Corrected Alpha.", restored.GetSentenceEdit(deleted)?.OriginalText);
        Assert.Equal("甲。\n\n乙。", Encoding.UTF8.GetString(restored.BuildConfirmedTranslationExport()));
    }

    [Fact]
    public async Task CrossPageDeletionDisablesHitsOnBothPagesAndOmitsTheTranslation()
    {
        using var session = await OpenTwoPageSession();
        OcrLine beginning = Line("A sentence continues", .88);
        OcrLine ending = Line("on the next page.", .12);
        session.TryApplyOcr(0, [beginning], false, default);
        session.TryApplyOcr(1, [ending], false, default);
        var entry = Assert.Single(session.CreateSentenceOutline().Entries);
        session.ConfirmSentenceTranslation(entry, "跨页句子");
        session.SetSentenceDeleted(entry, true);

        var visible = session.CreateSentenceOutline();
        Assert.Empty(visible.Entries);
        Assert.Null(visible.Find(0, new PagePoint(.2, .89)));
        Assert.Null(visible.Find(1, new PagePoint(.2, .13)));
        Assert.Empty(session.BuildConfirmedTranslationExport());
        Assert.False(session.HasConfirmedTranslations);
        session.TryApplyOcr(0, [], false, default);
        session.TryApplyOcr(1, [], false, default);
        Assert.Empty(session.BuildConfirmedTranslationExport());
    }

    [Fact]
    public async Task ReviewStateFollowsTheCorrectGeometryWhenTheSameLineIdIsReused()
    {
        using var session = await OpenTwoPageSession();
        OcrWord[] words = [Word("Alpha", .1), Word("beta", .25), Word("Gamma", .40), Word("delta", .55)];
        session.TryApplyOcr(0, [Line("Alpha beta. Gamma delta.", .2) with { Words = words }], false, default);
        var previous = session.CreateSentenceOutline().Entries[1];
        session.ConfirmSentenceOriginal(previous, "Gamma delta.");
        session.SetSentenceTags(previous, ["Gamma"]);
        session.SetSentenceDeleted(previous, true);

        session.TryApplyOcr(0, [Line("Alpha. Beta. Gamma delta.", .2) with { Words = words }], false, default);
        var entries = session.CreateSentenceOutline(includeDeleted: true).Entries;

        Assert.Equal(previous.Id, entries[1].Id);
        Assert.Null(session.GetSentenceEdit(entries[1]));
        Assert.True(session.GetSentenceEdit(entries[2])?.IsDeleted);
        Assert.True(session.GetSentenceEdit(entries[2])?.OriginalConfirmed);
        Assert.Equal(["Gamma"], session.GetSentenceEdit(entries[2])?.Tags);
    }

    [Fact]
    public async Task PartialReviewFlagsDoNotTransferToANewJoinedSentence()
    {
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(1, [Line("on the next paqe.", .12)], false, default);
        var tail = Assert.Single(session.CreateSentenceOutline().Entries);
        session.ConfirmSentenceOriginal(tail, "on the next page.");
        session.SetSentenceTags(tail, ["Tail"]);
        session.SetSentenceDeleted(tail, true);
        session.TryApplyOcr(0, [Line("A sentence continues", .88)], false, default);

        var joined = Assert.Single(session.CreateSentenceOutline().Entries);
        Assert.False(session.GetSentenceEdit(joined)?.OriginalConfirmed ?? false);
        Assert.False(session.GetSentenceEdit(joined)?.IsDeleted ?? false);
        Assert.Empty(session.GetSentenceEdit(joined)?.Tags ?? []);
    }

    [Fact]
    public async Task ATagSavedOnAJoinedSentenceKeepsItsInheritedTranslation()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        OcrLine head = Line("The sentence continues", .88);
        OcrLine tail = Line("on the next page.", .12);
        session.TryApplyOcr(1, [tail], false, default);
        session.ConfirmSentenceTranslation(Assert.Single(session.CreateSentenceOutline().Entries), "接下一页。");
        session.TryApplyOcr(0, [head], false, default);
        session.SetSentenceTags(Assert.Single(session.CreateSentenceOutline().Entries), ["Notes"]);

        string path = files.PathFor("tagged.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        var joined = Assert.Single(restored.CreateSentenceOutline().Entries);
        Assert.Equal(["Notes"], restored.GetSentenceEdit(joined)?.Tags);
        Assert.Equal("接下一页。", restored.GetSentenceEdit(joined)?.Translation);
        restored.SetSentenceDeleted(joined, true);
        Assert.Empty(restored.BuildConfirmedTranslationExport());
        restored.TryApplyOcr(0, [], false, default);
        restored.TryApplyOcr(1, [], false, default);
        Assert.Empty(restored.BuildConfirmedTranslationExport());
    }

    [Fact]
    public async Task AStoredCorrectionWithoutReviewFieldsCountsAsConfirmedForItsMatchingSentence()
    {
        using var files = new TestFiles();
        var document = ProjectState.Create("original.pdf");
        OcrLine raw = Line("The recogmized text.", .2);
        document.Ocr[0] = new([raw], []);
        var entry = Assert.Single(SentenceOutline.Create(document.Ocr).Entries);
        var legacy = new { Page = 0, Anchor = raw.Region, OriginalText = "The recognized text.", Translation = "已确认" };
        SentenceEdit stored = JsonSerializer.Deserialize<SentenceEdit>(JsonSerializer.Serialize(legacy))!;
        document = document with { SentenceEdits = new() { [entry.Id] = stored } };
        string path = files.PathFor("legacy-review.taproj");
        await ProjectArchive.SaveAsync(path, files.WritePdf(), document);

        using var restored = await DocumentSession.OpenProjectAsync(path);

        Assert.True(restored.GetSentenceEdit(entry)?.OriginalConfirmed);
        Assert.Equal("The recognized text.", restored.GetSentenceEdit(entry)?.OriginalText);
        Assert.Equal("已确认", restored.GetSentenceEdit(entry)?.Translation);

        restored.SetSentenceTags(entry, ["Correction"]);
        var tagged = Assert.Single(restored.State.SentenceEdits!).Value;
        Assert.Equal(raw.Region, Assert.Single(Assert.Single(tagged.Locations!).Regions));
    }

    [Fact]
    public async Task ATaggedDeletedSentenceRemainsNavigableAndRestorableAfterItsOcrDisappears()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        OcrLine original = Line("The recognized text.", .2);
        session.TryApplyOcr(0, [original], false, default);
        var entry = Assert.Single(session.CreateSentenceOutline().Entries);
        session.ConfirmSentenceOriginal(entry, "The corrected text.");
        session.ConfirmSentenceTranslation(entry, "译文。");
        session.SetSentenceTags(entry, [" Topic ", "topic", "Notes"]);
        session.SetSentenceDeleted(entry, true);
        Assert.Empty(session.GetOrphanedReviewEntries(session.CreateSentenceOutline(includeDeleted: true)));
        session.TryApplyOcr(0, [], false, default);
        var orphan = Assert.Single(session.GetOrphanedReviewEntries(session.CreateSentenceOutline(includeDeleted: true)));
        Assert.Equal(original.Text, orphan.Text);
        Assert.Equal(original.Region, Assert.Single(Assert.Single(orphan.Locations).Regions));
        Assert.NotEqual(entry.Id, orphan.Id);
        Assert.Equal(["Topic", "Notes"], session.GetSentenceEdit(orphan)?.Tags);

        string path = files.PathFor("orphaned-review.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        var reopened = Assert.Single(restored.GetOrphanedReviewEntries(restored.CreateSentenceOutline(includeDeleted: true)));
        Assert.Equal(orphan.Id, reopened.Id);
        Assert.True(restored.GetSentenceEdit(reopened)?.IsDeleted);
        Assert.Equal("The corrected text.", restored.GetSentenceEdit(reopened)?.OriginalText);
        restored.SetSentenceDeleted(reopened, false);
        Assert.False(restored.GetSentenceEdit(reopened)?.IsDeleted);
        Assert.Equal("译文。", Encoding.UTF8.GetString(restored.BuildConfirmedTranslationExport()));
    }

    [Fact]
    public async Task ATagOnAFormerStandaloneContinuationStillHasItsOwnAnchorAfterJoining()
    {
        using var session = await OpenTwoPageSession();
        OcrLine ending = Line("on the next page.", .12);
        session.TryApplyOcr(1, [ending], false, default);
        var standalone = Assert.Single(session.CreateSentenceOutline().Entries);
        session.SetSentenceTags(standalone, ["Continuation"]);
        session.TryApplyOcr(0, [Line("A sentence continues", .88)], false, default);
        var current = session.CreateSentenceOutline(includeDeleted: true);
        var joined = Assert.Single(current.Entries);

        Assert.Empty(session.GetSentenceEdit(joined)?.Tags ?? []);
        var orphan = Assert.Single(session.GetOrphanedReviewEntries(current));
        Assert.Equal(1, orphan.Page);
        Assert.Equal(ending.Text, orphan.Text);
        Assert.Equal(["Continuation"], session.GetSentenceEdit(orphan)?.Tags);
    }

    [Fact]
    public void ReadingSavedTagsIgnoresMissingAndBlankItemsAndCombinesCaseVariants()
    {
        var raw = new
        {
            Page = 0, Anchor = Line("An entry.", .2).Region, OriginalText = (string?)null, Translation = (string?)null,
            Tags = new object?[] { null, " Topic ", "topic", 42, " ", "Notes" }
        };

        var edit = JsonSerializer.Deserialize<SentenceEdit>(JsonSerializer.Serialize(raw));

        Assert.Equal(["Topic", "Notes"], edit?.Tags);
    }

    [Fact]
    public async Task ExportWritesConfirmedTranslationsInOutlineOrderAsExactUtf8Paragraphs()
    {
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(1, [Line("onto the next page.", .12), Line("The final sentence.", .4),
            Line("Original only.", .58), Line("Blank translation.", .7)], false, default);
        session.TryApplyOcr(0, [Line("The first sentence.", .2), Line("A sentence continues", .88)], false, default);
        var entries = SentenceOutline.Create(session.State.Ocr).Entries;
        session.ConfirmSentenceTranslation(entries[4], "  \t");
        session.ConfirmSentenceOriginal(entries[3], "Updated original only.");
        session.ConfirmSentenceTranslation(entries[2], "最后一句。🌱");
        session.ConfirmSentenceTranslation(entries[1], "  跨页译文。\r\n（注）  ");
        session.ConfirmSentenceTranslation(entries[0], "第一句。");

        Assert.True(session.HasConfirmedTranslations);
        Assert.Equal(Encoding.UTF8.GetBytes("第一句。\n\n  跨页译文。\r\n（注）  \n\n最后一句。🌱"),
            session.BuildConfirmedTranslationExport());
    }

    [Fact]
    public async Task ExportRetainsAnOrphanedTranslationAtItsSavedPositionAfterOcrRefresh()
    {
        using var session = await OpenTwoPageSession();
        OcrLine before = Line("Earlier.", .18);
        OcrLine missing = Line("Missing from the refreshed OCR.", .42);
        OcrLine after = Line("Later.", .66);
        session.TryApplyOcr(0, [before, missing, after], false, default);
        var entries = SentenceOutline.Create(session.State.Ocr).Entries;
        session.ConfirmSentenceTranslation(entries[2], "末项");
        session.ConfirmSentenceTranslation(entries[0], "首项");
        session.ConfirmSentenceTranslation(entries[1], "仍保留");
        session.TryApplyOcr(0, [before, after], false, default);

        Assert.Equal("首项\n\n仍保留\n\n末项", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
        session.TryApplyOcr(0, [], false, default);
        Assert.Equal("首项\n\n仍保留\n\n末项", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
    }

    [Fact]
    public async Task ExportUsesASingleTranslationForJoinedFragmentsAndKeepsTheWholeEditAfterOcrDisappears()
    {
        using var session = await OpenTwoPageSession();
        OcrLine beginning = Line("A cross-page sentence starts", .88);
        OcrLine ending = Line("and ends here.", .12);
        session.TryApplyOcr(0, [beginning], false, default);
        var head = Assert.Single(SentenceOutline.Create(session.State.Ocr).Entries);
        session.ConfirmSentenceTranslation(head, "前半段");
        session.TryApplyOcr(0, [], false, default);
        session.TryApplyOcr(1, [ending], false, default);
        var tail = Assert.Single(SentenceOutline.Create(session.State.Ocr).Entries);
        session.ConfirmSentenceTranslation(tail, "后半段");
        session.TryApplyOcr(0, [beginning], false, default);
        var joined = Assert.Single(SentenceOutline.Create(session.State.Ocr).Entries);

        Assert.Equal("前半段", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
        session.ConfirmSentenceTranslation(joined, "整句译文");
        Assert.Equal("整句译文", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
        session.TryApplyOcr(0, [], false, default);
        session.TryApplyOcr(1, [], false, default);
        Assert.Equal("整句译文", Encoding.UTF8.GetString(session.BuildConfirmedTranslationExport()));
    }

    [Fact]
    public async Task ExportIsEmptyWithoutNonblankConfirmedTranslations()
    {
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(0, [Line("The original sentence.", .2)], false, default);
        var entry = Assert.Single(SentenceOutline.Create(session.State.Ocr).Entries);
        session.ConfirmSentenceOriginal(entry, "The corrected sentence.");
        session.ConfirmSentenceTranslation(entry, " \t\n");

        Assert.False(session.HasConfirmedTranslations);
        Assert.Empty(session.BuildConfirmedTranslationExport());
    }

    [Fact]
    public async Task ConfirmingOneFieldPreservesTheOtherConfirmedValue()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(0, [Line("This is the scanned sentence.", .2)], false, default);
        var entry = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(0));

        session.ConfirmSentenceTranslation(entry, "Existing translation");
        session.ConfirmSentenceOriginal(entry, "Corrected original.");
        Assert.Equal("Existing translation", session.GetSentenceEdit(entry)?.Translation);
        session.ConfirmSentenceTranslation(entry, "Revised translation");

        string path = files.PathFor("fields.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        Assert.Equal("Corrected original.", restored.GetSentenceEdit(entry)?.OriginalText);
        Assert.Equal("Revised translation", restored.GetSentenceEdit(entry)?.Translation);
    }

    [Fact]
    public async Task SavedContinuationEditFollowsTheSentenceWhenThePreviousPageIsRecognized()
    {
        using var files = new TestFiles();
        using var session = await OpenTwoPageSession();
        session.TryApplyOcr(1, [Line("onto a new paqe.", .12)], false, default);
        var continuation = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(1));
        const string translation = "  到下一页。\n（译注）  ";
        session.SetSentenceEdit(continuation, "onto a new page.", translation);

        string path = files.PathFor("continuation.taproj");
        await session.SaveAsync(path);
        using var restored = await DocumentSession.OpenProjectAsync(path);
        restored.TryApplyOcr(0, [Line("The sentence continues", .88)], false, default);
        var expanded = Assert.Single(SentenceOutline.Create(restored.State.Ocr).GetPage(0));

        var edit = restored.GetSentenceEdit(expanded);
        Assert.Equal("The sentence continues onto a new page.", edit?.OriginalText);
        Assert.Equal(translation, edit?.Translation);
    }

    [Fact]
    public async Task AnIdReusedByADifferentSplitDoesNotTransferOrOverwriteItsEdit()
    {
        using var session = await OpenTwoPageSession();
        OcrWord[] words = [Word("Alpha", .1), Word("beta", .25), Word("Gamma", .40), Word("delta", .55)];
        session.TryApplyOcr(0, [Line("Alpha beta. Gamma delta.", .2) with { Words = words }], false, default);
        var previous = SentenceOutline.Create(session.State.Ocr).GetPage(0)[1];
        session.SetSentenceEdit(previous, null, "Gamma translation");

        session.TryApplyOcr(0, [Line("Alpha. Beta. Gamma delta.", .2) with { Words = words }], false, default);
        var sentences = SentenceOutline.Create(session.State.Ocr).GetPage(0);
        Assert.Equal(previous.Id, sentences[1].Id);
        Assert.Null(session.GetSentenceEdit(sentences[1]));
        Assert.Equal("Gamma translation", session.GetSentenceEdit(sentences[2])?.Translation);

        session.SetSentenceEdit(sentences[1], null, "Beta translation");
        Assert.Equal("Beta translation", session.GetSentenceEdit(sentences[1])?.Translation);
        Assert.Equal("Gamma translation", session.GetSentenceEdit(sentences[2])?.Translation);
    }

    [Fact]
    public async Task MergingTwoEditedHalvesPreservesBothRecordsAndPrefersTheEarlierTranslation()
    {
        using var session = await OpenTwoPageSession();
        OcrLine start = Line("Ths sentence continues", .88);
        OcrLine ending = Line("onto a new paqe.", .12);
        session.TryApplyOcr(0, [start], false, default);
        var head = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(0));
        session.SetSentenceEdit(head, "This sentence continues", "Earlier translation");
        session.TryApplyOcr(0, [], false, default);
        session.TryApplyOcr(1, [ending], false, default);
        var tail = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(1));
        session.SetSentenceEdit(tail, "onto a new page.", "Later translation");

        session.TryApplyOcr(0, [start], false, default);
        var merged = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(0));
        var mergedEdit = session.GetSentenceEdit(merged);
        Assert.Equal("This sentence continues onto a new page.", mergedEdit?.OriginalText);
        Assert.Equal("Earlier translation", mergedEdit?.Translation);
        session.SetSentenceEdit(merged, mergedEdit?.OriginalText, "Full translation");
        Assert.Equal("Full translation", session.GetSentenceEdit(merged)?.Translation);

        session.TryApplyOcr(0, [], false, default);
        var standalone = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(1));
        Assert.Equal("Later translation", session.GetSentenceEdit(standalone)?.Translation);
        session.TryApplyOcr(0, [start], false, default);
        session.TryApplyOcr(1, [], false, default);
        standalone = Assert.Single(SentenceOutline.Create(session.State.Ocr).GetPage(0));
        Assert.Equal("Earlier translation", session.GetSentenceEdit(standalone)?.Translation);
    }

    private static OcrLine Line(string text, double y) => new(text, PageQuad.FromRect(new(.1, y, .65, .024)), .95, []);

    private static OcrWord Word(string text, double x) => new(text, PageQuad.FromRect(new(x, .2, .1, .024)));

    private static async Task<DocumentSession> OpenTwoPageSession()
    {
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Count 2 /Kids [3 0 R 4 0 R] /MediaBox [0 0 300 200] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "<< /Type /Page /Parent 2 0 R >>"
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        int table = pdf.Length;
        pdf.Append("xref\n0 5\n0000000000 65535 f \n");
        foreach (int offset in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        using var input = new MemoryStream(Encoding.ASCII.GetBytes(pdf.ToString()));
        return await DocumentSession.ImportAsync(input, "sentences.pdf");
    }
}
