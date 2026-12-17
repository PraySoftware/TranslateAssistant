using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Terminology;

public static class TerminologyDelimitedCodec
{
    private static readonly string[] Header =
    [
        "Id", "Status", "SourceLanguage", "Surface", "Lemma", "Category", "Aliases",
        "TargetZh", "TargetEn", "TargetJa", "TargetKo", "Definition", "Frequency"
    ];

    public static byte[] Export(IReadOnlyList<TermConcept> entries, char delimiter)
    {
        var builder = new StringBuilder();
        AppendRow(builder, Header, delimiter);
        foreach (TermConcept term in entries)
        {
            AppendRow(builder,
            [
                term.Id,
                term.Status.ToString(),
                term.PrimaryForm.Language,
                term.PrimaryForm.Surface,
                term.CanonicalName,
                term.CustomKind ?? term.Kind.ToString(),
                string.Join("; ", term.PrimaryForm.SafeAliases),
                term.PreferredTranslation("zh") ?? "",
                term.PreferredTranslation("en") ?? "",
                term.PreferredTranslation("ja") ?? "",
                term.PreferredTranslation("ko") ?? "",
                term.Definition,
                term.Frequency.ToString(CultureInfo.InvariantCulture)
            ], delimiter);
        }
        byte[] content = Encoding.UTF8.GetBytes(builder.ToString());
        var result = new byte[3 + content.Length];
        result[0] = 0xEF;
        result[1] = 0xBB;
        result[2] = 0xBF;
        Buffer.BlockCopy(content, 0, result, 3, content.Length);
        return result;
    }

    public static IReadOnlyList<TermConcept> Import(
        byte[] bytes,
        char delimiter,
        IReadOnlyList<TermConcept> existing,
        string defaultSourceLanguage = "ko",
        string defaultTargetLanguage = "zh")
    {
        if (bytes is not { Length: > 0 })
            return [];
        string text = Decode(bytes);
        List<string[]> rows = ParseRows(text, delimiter);
        int headerIndex = rows.FindIndex(row => !IsBlankRow(row));
        if (headerIndex < 0)
            return [];
        string[] header = rows[headerIndex];
        int idCol = -1, statusCol = -1, languageCol = -1, surfaceCol = -1, lemmaCol = -1;
        int categoryCol = -1, aliasesCol = -1, zhCol = -1, enCol = -1, jaCol = -1, koCol = -1;
        int translationCol = -1, definitionCol = -1;
        for (int col = 0; col < header.Length; col++)
        {
            string name = NormalizeHeader(header[col]);
            switch (name)
            {
                case "id":
                    if (idCol < 0) idCol = col;
                    break;
                case "status":
                    if (statusCol < 0) statusCol = col;
                    break;
                case "sourcelanguage" or "language" or "lang" or "源语言":
                    if (languageCol < 0) languageCol = col;
                    break;
                case "surface" or "source" or "term" or "原文" or "源词" or "源词表形":
                    if (surfaceCol < 0) surfaceCol = col;
                    break;
                case "lemma" or "词元":
                    if (lemmaCol < 0) lemmaCol = col;
                    break;
                case "category" or "kind" or "分类" or "概念分类":
                    if (categoryCol < 0) categoryCol = col;
                    break;
                case "aliases" or "alias" or "别名":
                    if (aliasesCol < 0) aliasesCol = col;
                    break;
                case "targetzh" or "zh" or "中文":
                    if (zhCol < 0) zhCol = col;
                    break;
                case "targeten" or "en" or "english" or "英文":
                    if (enCol < 0) enCol = col;
                    break;
                case "targetja" or "ja" or "japanese" or "日文":
                    if (jaCol < 0) jaCol = col;
                    break;
                case "targetko" or "ko" or "korean" or "韩文":
                    if (koCol < 0) koCol = col;
                    break;
                case "translation" or "target" or "译名":
                    if (translationCol < 0) translationCol = col;
                    break;
                case "definition" or "notes" or "note" or "定义" or "备注":
                    if (definitionCol < 0) definitionCol = col;
                    break;
            }
        }

        string sourceDefault = string.IsNullOrWhiteSpace(defaultSourceLanguage) ? "ko" : defaultSourceLanguage.Trim();
        string targetDefault = string.IsNullOrWhiteSpace(defaultTargetLanguage) ? "zh" : defaultTargetLanguage.Trim();
        var working = existing.ToList();
        var indexById = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < working.Count; i++)
            indexById[working[i].Id] = i;
        var touchedOrder = new List<int>();
        var touchedSet = new HashSet<int>();
        for (int rowIndex = headerIndex + 1; rowIndex < rows.Count; rowIndex++)
        {
            string[] row = rows[rowIndex];
            if (IsBlankRow(row))
                continue;
            string idText = Cell(row, idCol).Trim();
            string statusText = Cell(row, statusCol).Trim();
            string languageText = Cell(row, languageCol).Trim();
            string surfaceText = Cell(row, surfaceCol).Trim();
            string lemmaText = Cell(row, lemmaCol).Trim();
            if (surfaceText.Length == 0 && lemmaText.Length == 0)
                continue;
            string categoryText = Cell(row, categoryCol).Trim();
            string aliasesText = Cell(row, aliasesCol).Trim();
            string zhText = Cell(row, zhCol).Trim();
            string enText = Cell(row, enCol).Trim();
            string jaText = Cell(row, jaCol).Trim();
            string koText = Cell(row, koCol).Trim();
            string translationText = Cell(row, translationCol).Trim();
            string definitionText = Cell(row, definitionCol).Trim();

            int priorIndex = FindPriorIndex(working, indexById, idText, languageText, surfaceText, lemmaText, sourceDefault);
            TermConcept? prior = priorIndex >= 0 ? working[priorIndex] : null;

            string language = languageText.Length > 0
                ? languageText
                : prior?.PrimaryForm.Language ?? sourceDefault;
            string surface = surfaceText.Length > 0
                ? surfaceText
                : prior?.PrimaryForm.Surface ?? lemmaText;
            if (surface.Length == 0)
                continue;

            TermForm priorForm = prior?.PrimaryForm ?? new TermForm(language, surface);
            string[]? aliases = null;
            if (aliasesText.Length > 0)
            {
                string[] parsedAliases =
                [
                    .. aliasesText
                        .Split([';', '；'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(alias => alias.Length > 0)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                ];
                if (parsedAliases.Length > 0)
                    aliases = parsedAliases;
            }
            TermForm form = priorForm with
            {
                Language = language,
                Surface = surface,
                Lemma = lemmaText.Length > 0 ? lemmaText : priorForm.Lemma,
                Aliases = aliases ?? priorForm.Aliases
            };

            TermKind kind = prior?.Kind ?? TermKind.Other;
            string? customKind = prior?.CustomKind;
            if (categoryText.Length > 0)
            {
                if (TryParseKind(categoryText, out TermKind parsedKind))
                {
                    kind = parsedKind;
                    customKind = null;
                }
                else
                {
                    kind = TermKind.Other;
                    customKind = categoryText;
                }
            }

            var labels = prior?.Labels.ToList() ?? [];
            var translations = new List<(string Language, string Value)>();
            if (zhText.Length > 0) translations.Add(("zh", zhText));
            if (enText.Length > 0) translations.Add(("en", enText));
            if (jaText.Length > 0) translations.Add(("ja", jaText));
            if (koText.Length > 0) translations.Add(("ko", koText));
            if (translationText.Length > 0 &&
                !translations.Any(item => item.Language.Equals(targetDefault, StringComparison.OrdinalIgnoreCase)))
                translations.Add((targetDefault, translationText));
            foreach ((string labelLanguage, string value) in translations)
            {
                int labelIndex = labels.FindIndex(label =>
                    label.Language.Equals(labelLanguage, StringComparison.OrdinalIgnoreCase));
                if (labelIndex < 0)
                    labels.Add(new TermLabel(labelLanguage, value));
                else
                    labels[labelIndex] = labels[labelIndex] with { PreferredLabel = value };
            }

            TermStatus status;
            if (statusText.Length > 0 && Enum.TryParse(statusText, true, out TermStatus parsedStatus))
                status = parsedStatus;
            else if (prior is not null)
                status = prior.Status;
            else
                status = labels.Any(label => !string.IsNullOrWhiteSpace(label.PreferredLabel))
                    ? TermStatus.Accepted
                    : TermStatus.Candidate;

            string definition = prior?.Definition ?? "";
            if (definitionText.Length > 0)
                definition = definitionText;
            DateTimeOffset now = DateTimeOffset.UtcNow;

            TermConcept term;
            if (prior is null)
            {
                term = new TermConcept(
                    "term-" + Guid.NewGuid().ToString("N")[..8],
                    kind,
                    status,
                    form,
                    [.. labels],
                    [],
                    [new TermEvidence("Import", "从表格导入")],
                    [],
                    new GlossaryRule(),
                    definition,
                    now,
                    now)
                {
                    CustomKind = customKind
                };
                priorIndex = working.Count;
                working.Add(term);
                indexById[term.Id] = priorIndex;
            }
            else
            {
                term = prior with
                {
                    Kind = kind,
                    Status = status,
                    PrimaryForm = form,
                    Labels = [.. labels],
                    Definition = definition,
                    CustomKind = customKind,
                    UpdatedAt = now
                };
                working[priorIndex] = term;
            }
            if (touchedSet.Add(priorIndex))
                touchedOrder.Add(priorIndex);
        }
        return [.. touchedOrder.Select(index => working[index])];
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.UTF8.GetString(bytes);
    }

    private static List<string[]> ParseRows(string text, char delimiter)
    {
        var rows = new List<string[]>();
        var fields = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;
        bool atFieldStart = true;
        bool lineHasCharacters = false;
        int index = 0;
        while (index < text.Length)
        {
            char current = text[index];
            if (inQuotes)
            {
                if (current == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index += 2;
                        continue;
                    }
                    inQuotes = false;
                    index++;
                    continue;
                }
                field.Append(current);
                index++;
                continue;
            }
            if (atFieldStart && current == '"')
            {
                inQuotes = true;
                atFieldStart = false;
                lineHasCharacters = true;
                index++;
                continue;
            }
            if (current == delimiter)
            {
                fields.Add(field.ToString());
                field.Clear();
                atFieldStart = true;
                lineHasCharacters = true;
                index++;
                continue;
            }
            if (current is '\r' or '\n')
            {
                fields.Add(field.ToString());
                field.Clear();
                rows.Add([.. fields]);
                fields.Clear();
                atFieldStart = true;
                lineHasCharacters = false;
                if (current == '\r' && index + 1 < text.Length && text[index + 1] == '\n')
                    index += 2;
                else
                    index++;
                continue;
            }
            field.Append(current);
            atFieldStart = false;
            lineHasCharacters = true;
            index++;
        }
        if (lineHasCharacters || fields.Count > 0 || field.Length > 0)
        {
            fields.Add(field.ToString());
            rows.Add([.. fields]);
        }
        return rows;
    }

    private static bool IsBlankRow(string[] row) => row.All(string.IsNullOrWhiteSpace);

    private static string Cell(string[] row, int column) =>
        column >= 0 && column < row.Length ? row[column] : "";

    private static string NormalizeHeader(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            if (char.IsWhiteSpace(c) || c == '\uFEFF')
                continue;
            builder.Append(char.ToLowerInvariant(c));
        }
        return builder.ToString();
    }

    private static bool TryParseKind(string text, out TermKind kind)
    {
        if (Enum.TryParse(text, true, out kind))
            return true;
        foreach (TermKind candidate in Enum.GetValues<TermKind>())
        {
            if (TermDisplay.KindLabel(candidate).Equals(text, StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }
        kind = TermKind.Other;
        return false;
    }

    private static int FindPriorIndex(
        List<TermConcept> working,
        Dictionary<string, int> indexById,
        string idText,
        string languageText,
        string surfaceText,
        string lemmaText,
        string defaultSourceLanguage)
    {
        if (idText.Length > 0 && indexById.TryGetValue(idText, out int byId))
            return byId;
        string language = languageText.Length > 0 ? languageText : defaultSourceLanguage;
        string surface = surfaceText.Length > 0 ? surfaceText : lemmaText;
        for (int i = 0; i < working.Count; i++)
        {
            TermConcept term = working[i];
            if (!term.PrimaryForm.Language.Equals(language, StringComparison.OrdinalIgnoreCase))
                continue;
            if (NameMatches(term.CanonicalName, surface) ||
                NameMatches(term.CanonicalName, lemmaText) ||
                NameMatches(term.PrimaryForm.Surface, surface) ||
                NameMatches(term.PrimaryForm.Surface, lemmaText))
                return i;
        }
        return -1;

        static bool NameMatches(string left, string right) =>
            left.Length > 0 && right.Length > 0 && left.Equals(right, StringComparison.OrdinalIgnoreCase);
    }

    private static void AppendRow(StringBuilder builder, IReadOnlyList<string> fields, char delimiter)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            if (i > 0)
                builder.Append(delimiter);
            AppendField(builder, fields[i], delimiter);
        }
        builder.Append("\r\n");
    }

    private static void AppendField(StringBuilder builder, string? value, char delimiter)
    {
        string text = value ?? "";
        bool needsQuotes = text.Contains(delimiter) || text.Contains('"') ||
            text.Contains('\r') || text.Contains('\n');
        if (!needsQuotes)
        {
            builder.Append(text);
            return;
        }
        builder.Append('"');
        foreach (char c in text)
        {
            if (c == '"')
                builder.Append("\"\"");
            else
                builder.Append(c);
        }
        builder.Append('"');
    }
}
