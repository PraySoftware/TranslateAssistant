using System.Text;
using System.Text.RegularExpressions;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public static class TranslationQaEngine
{
    private static readonly (char Open, char Close)[] BracketPairs =
    [
        ('(', ')'), ('（', '）'), ('[', ']'), ('【', '】'),
        ('「', '」'), ('『', '』'), ('《', '》'), ('“', '”')
    ];

    private static readonly Regex NumberPattern = new(@"\d+(?:[.,]\d+)*", RegexOptions.CultureInvariant);

    public static IReadOnlyList<QaIssue> Check(IReadOnlyList<ExportedSentence> sentences,
        IReadOnlyDictionary<int, PageOcr> ocrByPage, IReadOnlyDictionary<string, SentenceOutlineEntry> entriesById,
        IReadOnlyList<TermConcept> terms, QaOptions options)
    {
        ArgumentNullException.ThrowIfNull(sentences);
        ArgumentNullException.ThrowIfNull(ocrByPage);
        ArgumentNullException.ThrowIfNull(entriesById);
        ArgumentNullException.ThrowIfNull(terms);
        options ??= new QaOptions();

        TermConcept[] locked = [.. terms.Where(term => term.Status == TermStatus.Locked)];
        var issues = new List<QaIssue>();
        foreach (ExportedSentence sentence in sentences)
        {
            if (options.Pages is not null && !options.Pages.Contains(sentence.Page))
                continue;
            if (!entriesById.TryGetValue(sentence.SentenceId, out SentenceOutlineEntry? entry) || entry is null)
                continue;

            if (options.CheckLockedTerms)
                CheckLockedTerms(sentence, entry, locked, options, issues);
            if (options.CheckEmptyTranslations && sentence.OriginalConfirmed && !sentence.HasTranslation)
                issues.Add(new QaIssue(QaRuleKind.EmptyTranslation, QaSeverity.Warning, sentence.Page, sentence.SentenceId,
                    options.Format($"原文已确认但缺少译文"), options.Format($"原文：{Excerpt(sentence.SourceText)}"), entry));
            if (options.CheckOcrDiscrepancies && !sentence.OriginalConfirmed && ocrByPage.Count > 0)
            {
                OcrComparison comparison = OcrComparison.Compare(entry, ocrByPage);
                if (comparison.Agreement == OcrAgreement.Different)
                    issues.Add(new QaIssue(QaRuleKind.UnresolvedOcrDiscrepancy, QaSeverity.Warning, sentence.Page,
                        sentence.SentenceId, options.Format($"OCR 差异尚未确认"),
                        options.Format($"Paddle：{Excerpt(comparison.PaddleText)}\nSurya：{Excerpt(comparison.SuryaText)}"), entry));
            }

            if (options.CheckNumbers && sentence.HasTranslation)
            {
                string[] missing = MissingNumbers(sentence.SourceText, sentence.TranslationText);
                if (missing.Length > 0)
                {
                    string numbers = string.Join(options.Format($"、"), missing);
                    issues.Add(new QaIssue(QaRuleKind.MissingNumber, QaSeverity.Warning, sentence.Page, sentence.SentenceId,
                        options.Format($"译文中缺少数字：{numbers}"),
                        options.Format($"原文数字：{numbers}；译文：{Excerpt(sentence.TranslationText)}"), entry));
                }
            }

            if (options.CheckBrackets && sentence.HasTranslation)
            {
                string[] unbalanced = FindUnbalancedBrackets(sentence.TranslationText, options.Format);
                if (unbalanced.Length > 0)
                    issues.Add(new QaIssue(QaRuleKind.UnbalancedBrackets, QaSeverity.Warning, sentence.Page,
                        sentence.SentenceId, options.Format($"译文中的括号不成对"), string.Join(options.Format($"；"), unbalanced), entry));
            }
        }

        return issues;
    }

    public static string[] MissingNumbers(string source, string translation)
    {
        ArgumentNullException.ThrowIfNull(source);
        translation ??= string.Empty;
        string normalizedTranslation = NormalizeNumberText(translation).Replace(",", string.Empty);
        var missing = new List<string>();
        foreach (Match match in NumberPattern.Matches(source))
        {
            string normalized = NormalizeNumberText(match.Value).Replace(",", string.Empty);
            if (normalized.Length == 0 || missing.Contains(normalized, StringComparer.Ordinal))
                continue;
            if (normalizedTranslation.Contains(normalized, StringComparison.Ordinal))
                continue;
            missing.Add(normalized);
        }

        return [.. missing];
    }

    public static string[] FindUnbalancedBrackets(string? text) =>
        FindUnbalancedBrackets(text, static message => message.ToString());

    private static string[] FindUnbalancedBrackets(string? text, Func<FormattableString, string> format)
    {
        if (string.IsNullOrEmpty(text))
            return [];
        var problems = new List<string>();
        foreach ((char open, char close) in BracketPairs)
        {
            int depth = 0;
            bool extra = false;
            foreach (char character in text)
            {
                if (character == open)
                {
                    depth++;
                }
                else if (character == close)
                {
                    if (depth == 0)
                        extra = true;
                    else
                        depth--;
                }
            }

            if (depth > 0)
                problems.Add(format($"“{open}”缺少配对的“{close}”"));
            if (extra)
                problems.Add(format($"有多余的“{close}”"));
        }

        return [.. problems];
    }

    private static void CheckLockedTerms(ExportedSentence sentence, SentenceOutlineEntry entry,
        IReadOnlyList<TermConcept> locked, QaOptions options, List<QaIssue> issues)
    {
        if (locked.Count == 0 || string.IsNullOrWhiteSpace(sentence.SourceText))
            return;
        foreach (TermConcept term in locked)
        {
            string[] sourceForms = [term.PrimaryForm.Surface, .. term.PrimaryForm.SafeAliases, .. term.PrimaryForm.SafeVariants];
            string? matched = sourceForms.Where(form => !string.IsNullOrWhiteSpace(form))
                .Select(form => form.Trim())
                .Distinct(StringComparer.Ordinal)
                .FirstOrDefault(form => ContainsSourceTerm(sentence.SourceText, form));
            if (matched is null || !sentence.HasTranslation)
                continue;

            TermLabel[] labels = ExpectedLabels(term, options.TargetLanguageCode);
            string[] expected = [.. labels.SelectMany(label => label.SafeAlternatives.Prepend(label.PreferredLabel))
                .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
                .Distinct(StringComparer.Ordinal)];
            if (expected.Length == 0)
                continue;
            if (expected.Any(value => sentence.TranslationText.Contains(value, StringComparison.OrdinalIgnoreCase)))
                continue;

            issues.Add(new QaIssue(QaRuleKind.MissingLockedTerm, QaSeverity.Error, sentence.Page, sentence.SentenceId,
                options.Format($"锁定术语缺少指定译法：{matched}"),
                options.Format($"原文使用了锁定术语“{matched}”，译文中应出现“{string.Join(" / ", expected)}”。"), entry));
        }
    }

    private static TermLabel[] ExpectedLabels(TermConcept term, string? targetLanguageCode)
    {
        if (!string.IsNullOrWhiteSpace(targetLanguageCode))
            return [.. term.Labels.Where(label =>
                string.Equals(label.Language, targetLanguageCode, StringComparison.OrdinalIgnoreCase))];
        TermLabel[] locked = [.. term.Labels.Where(label => label.IsLocked)];
        return locked.Length > 0 ? locked : [.. term.Labels];
    }

    private static bool ContainsSourceTerm(string text, string term) => HasCasing(term)
        ? text.Contains(term, StringComparison.OrdinalIgnoreCase)
        : text.Contains(term, StringComparison.Ordinal);

    private static bool HasCasing(string term) =>
        term.Any(character => char.IsLetter(character) && char.ToUpperInvariant(character) != char.ToLowerInvariant(character));

    private static string NormalizeNumberText(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (char character in text)
            builder.Append(character is >= '０' and <= '９' ? (char)('0' + (character - '０')) : character);
        return builder.ToString();
    }

    private static string Excerpt(string? text)
    {
        string trimmed = (text ?? string.Empty).Replace("\r", string.Empty).Replace('\n', ' ').Trim();
        return trimmed.Length <= 80 ? trimmed : trimmed[..80] + "...";
    }
}

public sealed partial class DocumentSession
{
    public IReadOnlyList<QaIssue> RunQualityCheck(QaOptions? options = null)
    {
        options ??= new QaOptions();
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        List<ExportEntry> exportEntries = ReadExportEntries(snapshot, options.Pages);
        var entriesById = new Dictionary<string, SentenceOutlineEntry>(StringComparer.Ordinal);
        foreach (ExportEntry item in exportEntries)
            entriesById.TryAdd(item.Entry.Id, item.Entry);
        IReadOnlyList<ExportedSentence> sentences = BuildExportSentences(snapshot, options.Pages,
            onlyConfirmedTranslations: false);
        TermConcept[] terms = snapshot.Terminology?.Values.ToArray() ?? [];
        return TranslationQaEngine.Check(sentences, snapshot.Ocr, entriesById, terms, options);
    }
}
