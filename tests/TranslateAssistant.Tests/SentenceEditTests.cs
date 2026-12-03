using System.Globalization;
using System.Text;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public class SentenceEditTests
{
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
