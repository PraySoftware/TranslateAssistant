using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class RegexSplitTests
{
    [Theory]
    [InlineData("한 문장。 다음 문장！ 세 번째？", "[。！？]+", true, "한 문장。", "다음 문장！", "세 번째？")]
    [InlineData("한 문장。 다음 문장！ 세 번째？", "[。！？]+", false, "한 문장", "다음 문장", "세 번째")]
    [InlineData("甲。乙！丙", "(?<=[。！])", true, "甲。", "乙！", "丙")]
    [InlineData("第1章 第一段\n第2章 第二段\n第3章 第三段", @"(?m)(?=^第\d+章)", true, "第1章 第一段", "第2章 第二段", "第3章 第三段")]
    [InlineData("| 甲 || 乙 | 丙 |", @"\|+", false, "甲", "乙", "丙")]
    public void RegexPreviewsThreePartsWithoutEmptyEntries(string text, string expression, bool keep,
        string first, string second, string third)
    {
        var preview = SentenceRegexSplit.Create(text, expression, keep);

        Assert.Equal([first, second, third], preview.Parts);
    }

    [Fact]
    public void RegexRejectsInvalidBoundsAndMatchesWithoutACut()
    {
        Assert.Throws<ArgumentException>(() => SentenceRegexSplit.Create("甲｜乙", "["));
        Assert.Throws<InvalidOperationException>(() => SentenceRegexSplit.Create("甲｜乙", "x"));
        Assert.Throws<InvalidOperationException>(() => SentenceRegexSplit.Create("甲｜乙", "^"));
        Assert.Throws<ArgumentException>(() => SentenceRegexSplit.Create("e\u0301 a", @"(?<=e)(?=\u0301)"));
    }

    [Fact]
    public void RegexStopsCatastrophicBacktracking()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            SentenceRegexSplit.Create(new string('a', 12000) + "!", @"\A(a+)+\z"));
        Assert.Contains("超时", failure.Message);
    }

    [Fact]
    public async Task RegexUsesCurrentConfirmedTextAndPersistsAllPartsInOneUndo()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "regex.pdf");
        const string recognized = "첫 문단 ｜ 둘째 문단 ｜ 셋째 문단";
        var region = PageQuad.FromRect(new(.10, .30, .70, .04));
        session.TryApplyOcr(0, [new(recognized, region, .99, [])], false, default);
        var source = Assert.Single(session.CreateSentenceOutline().Entries);
        var stale = SentenceRegexSplit.Create(recognized, "｜", keepSeparator: false);
        Assert.Throws<InvalidOperationException>(() => session.SplitSentenceByRegex(source.Id, stale));

        const string corrected = "첫 문장 ｜ 둘째 문장 ｜ 셋째 문장";
        session.ConfirmSentenceOriginal(source, corrected);
        session.ConfirmSentenceTranslation(source, "完整译文");
        session.SetSentenceTags(source, ["复查"]);
        Assert.Throws<InvalidOperationException>(() => session.SplitSentenceByRegex(source.Id, stale));
        Assert.False(session.HasLayoutEdits);

        var preview = SentenceRegexSplit.Create(corrected, "｜", keepSeparator: false);
        var parts = session.SplitSentenceByRegex(source.Id, preview);
        Assert.Equal(preview.Parts, parts.Select(part => part.Text));
        Assert.True(parts[0].Locations[0].Regions[^1].Bounds.Right < parts[1].Locations[0].Regions[0].Bounds.X);
        Assert.All(parts, part =>
        {
            var edit = session.GetSentenceEdit(part);
            Assert.True(edit?.OriginalConfirmed);
            Assert.Equal(["复查"], edit!.Tags);
        });

        string archive = files.PathFor("regex.taproj");
        await session.SaveAsync(archive);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal(preview.Parts, reopened.CreateSentenceOutline().Entries.Select(part => part.Text));
        Assert.True(reopened.UndoSentenceLayout());
        Assert.Equal("完整译文", reopened.GetSentenceEdit(source)?.Translation);
        Assert.Equal(ProjectUndoKind.Layout, session.UndoLastChange());
        Assert.Equal(source.Id, Assert.Single(session.CreateSentenceOutline().Entries).Id);
        Assert.Equal("完整译文", session.GetSentenceEdit(source)?.Translation);
    }
}
