using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Desktop;

namespace TranslateAssistant.Tests;

public sealed class AnalysisWordMeaningTests
{
    private static readonly AnalysisLexicalUnit Word =
        new("word", ["t0"], "새끼늑대", "word", "小狼", ["2"], AnalysisLexicalState.Matched, "");
    private static readonly AnalysisDictionaryCandidate Sense =
        new("c", ["t0"], "test", "1", "entry", "1", "새끼늑대", null, "", "幼狼", "zh-CN", "", "", "");

    [Fact]
    public void WordComesBeforePhraseAndLockOverridesContext()
    {
        var phrase = Word with { TokenIds = ["t0", "t1"], ContextualMeaning = "看着小狼" };
        Assert.Equal(new AnalysisWordMeaning("小狼", MeaningSource.Context),
            AnalysisWordMeaning.Choose([phrase, Word], [Sense], [], null));
        Assert.Equal(new AnalysisWordMeaning("幼狼", MeaningSource.Locked),
            AnalysisWordMeaning.Choose([Word], [Sense], [], "1"));
        Assert.Equal(MeaningSource.Ambiguous,
            AnalysisWordMeaning.Choose([Word with { State = AnalysisLexicalState.Ambiguous }], [], [], null)?.Source);
    }

    [Fact]
    public void MissingChineseContextPrefersSelectedChineseSenseAndLabelsFallback()
    {
        var local = Word with { ContextualMeaning = "wolf cub" };
        var english = Sense with { MeaningLanguage = "en", Gloss = "wolf cub" };
        var selected = Sense with { SenseId = "2", Gloss = "狼崽" };
        Assert.Equal(new AnalysisWordMeaning("狼崽", MeaningSource.Selected),
            AnalysisWordMeaning.Choose([local], [english, Sense, selected], [], null));
        Assert.Equal(new AnalysisWordMeaning("幼狼", MeaningSource.Candidate),
            AnalysisWordMeaning.Choose([local], [english, Sense], [], "missing"));
        Assert.Null(AnalysisWordMeaning.Choose([local], [english], [], null));
    }

    [Fact]
    public void UnresolvedPlaceholderDoesNotHideMorphemesOrBecomeADefinition()
    {
        var missing = Word with { ContextualMeaning = "没有找到对应词典义项。", State = AnalysisLexicalState.Unresolved };
        var part = new AnalysisMorpheme("m", "t0", "늑대", "NNG", "exact", null, "狼");
        Assert.Equal(new AnalysisWordMeaning("狼", MeaningSource.Morpheme),
            AnalysisWordMeaning.Choose([missing], [], [part], null));
        Assert.Null(AnalysisWordMeaning.Choose([missing], [], [], null));
    }
}
