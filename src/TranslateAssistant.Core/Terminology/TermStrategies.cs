using System.Text.RegularExpressions;
using TranslateAssistant.Core.Analysis;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Terminology;

internal sealed record TermHit(AgentSentence Sentence, int Start, string Surface, string Lemma,
    string? Native, string Upos, TermKind Kind, double Weight, string Reason, bool Oov = false, bool Named = false, bool Quoted = false,
    string? Alias = null, double Reliability = 1, double? LocalWeight = null, string? Identity = null);

internal interface ITermStrategy
{
    IEnumerable<TermHit> Reconcile(List<TermHit> hits) => hits;

    List<TermHit> CompleteMatches(List<TermHit> hits, IReadOnlyList<AgentSentence> sentences,
        IReadOnlyCollection<TermConcept> existing, CancellationToken token) => hits;

    Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token);
}

internal sealed partial class EnglishTerms : ITermStrategy
{
    [GeneratedRegex(@"\b[A-Z][a-z]{2,}(?:\s+[A-Z][a-z]{2,}){0,2}\b")]
    private static partial Regex Names();

    public Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token) =>
        Task.FromResult(Names().Matches(sentence.Original).Select(m =>
            new TermHit(sentence, m.Index, m.Value, m.Value, null, "X", TermKind.WorldConcept, .51, "首字母大写")));
}

internal sealed class CjkTerms(AnalysisLanguage language) : ITermStrategy
{
    public async Task<IEnumerable<TermHit>> Extract(AgentSentence sentence, ICjkNlpSegmenter segmenter,
        IProgress<string>? progress, CancellationToken token)
    {
        var analysis = await segmenter.SegmentAsync(language, sentence.Original, false, progress, token)
            ?? throw new InvalidOperationException("本地分词失败，请检查语言分析环境。");
        return analysis.Tokens.Where(t => t.Upos is "NOUN" or "PROPN" && t.Lemma.Length >= 2)
            .Select(t => new TermHit(sentence, t.Span.Start, t.Surface, t.Lemma, t.Xpos, t.Upos,
                TermKind.WorldConcept, t.Upos == "PROPN" ? .7 : .41, analysis.Version));
    }
}
