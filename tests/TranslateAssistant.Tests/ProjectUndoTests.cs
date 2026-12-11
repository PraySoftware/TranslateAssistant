using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class ProjectUndoTests
{
    [Fact]
    public async Task UndoCrossesPagesAndReversesDifferentEditsInOrder()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf(pageCount: 2));
        using var project = await DocumentSession.ImportAsync(input, "sample.pdf");
        var line = new OcrLine("First sentence.", PageQuad.FromRect(new(.15, .25, .35, .04)), .98, []);
        project.TryApplyOcr(0, [line], false, default);
        var sentence = Assert.Single(project.CreateSentenceOutline().GetPage(0));
        project.GroupSentenceConfirmations(() =>
        {
            project.ConfirmSentenceOriginal(sentence, "Corrected sentence.");
            project.ConfirmSentenceTranslation(sentence, "译文");
        });
        project.SetSentenceTags(sentence, ["复查"]);
        project.SetSentenceDeleted(sentence, true);
        project.SetAnnotations(1, new PageAnnotations([new(Guid.NewGuid(), new(.2, .4), "note")], []));
        project.SetView(1, 2, false, 300);

        Assert.Equal(ProjectUndoKind.Annotations, project.UndoLastChange());
        Assert.Empty(project.State.Annotations);
        Assert.Equal(ProjectUndoKind.Deletion, project.UndoLastChange());
        Assert.False(project.GetSentenceEdit(sentence)!.IsDeleted);
        Assert.Equal(ProjectUndoKind.Tags, project.UndoLastChange());
        Assert.Null(project.GetSentenceEdit(sentence)!.Tags);
        Assert.Equal("译文", project.GetSentenceEdit(sentence)!.Translation);
        Assert.Equal(ProjectUndoKind.Sentence, project.UndoLastChange());
        Assert.Null(project.GetSentenceEdit(sentence));
        Assert.Equal(1, project.State.CurrentPage);
        Assert.Equal(2, project.State.Zoom);
        Assert.Equal(ProjectUndoKind.Ocr, project.UndoLastChange());
        Assert.False(project.CanUndo);
    }

    [Fact]
    public async Task EachOcrCommandAndEachMergeHaveOneUndoStep()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf(pageCount: 2));
        using var project = await DocumentSession.ImportAsync(input, "sample.pdf");
        var lines = new[]
        {
            new OcrLine("First sentence.", PageQuad.FromRect(new(.15, .25, .35, .04)), .98, []),
            new OcrLine("Second sentence.", PageQuad.FromRect(new(.16, .38, .35, .04)), .98, [])
        };
        Guid full = Guid.NewGuid();
        Assert.True(project.TryApplyOcr(0, lines, false, default, undoOperation: full));
        Assert.True(project.TryApplySurya(1, lines, null, default, comparisonPending: true, undoOperation: full));
        Assert.True(project.TryApplyOcr(1, lines, false, default, undoOperation: full));
        Assert.True(project.TryApplySurya(0, lines, null, default, undoOperation: full));

        Guid selection = Guid.NewGuid();
        PageRect[] areas = [lines[0].Region.Bounds];
        Assert.True(project.TryApplyRegionOcr(0, selection, [lines[0]], OcrEngine.Paddle, areas, default, true));
        Assert.True(project.TryApplyRegionOcr(0, selection, [lines[0]], OcrEngine.Surya, areas, default, false));
        var sentences = project.CreateSentenceOutline().GetPage(0);
        Assert.Equal(2, sentences.Count);
        project.ConfirmSentenceTranslation(sentences[0], "一");
        project.ConfirmSentenceTranslation(sentences[1], "二");
        var merged = project.MergeSentences(sentences.Select(s => s.Id).ToArray());
        Assert.Equal("一\n二", project.GetSentenceEdit(merged)?.Translation);

        Assert.Equal(ProjectUndoKind.Layout, project.UndoLastChange());
        Assert.Equal(sentences.Select(s => s.Id), project.CreateSentenceOutline().GetPage(0).Select(s => s.Id));
        Assert.Null(project.GetSentenceEdit(merged));
        Assert.Equal(ProjectUndoKind.Sentence, project.UndoLastChange());
        Assert.Equal(ProjectUndoKind.Sentence, project.UndoLastChange());
        Assert.Equal(ProjectUndoKind.BoxedOcr, project.UndoLastChange());
        Assert.False(project.CanUndoRegionOcr(0));
        Assert.Equal(ProjectUndoKind.Ocr, project.UndoLastChange());
        Assert.Empty(project.State.Ocr);
    }
}
