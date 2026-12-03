using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.VisualBasic.FileIO;

namespace TranslateAssistant.Core.Dictionary;

internal readonly record struct LexiconForm(string Text, int Kind);
internal sealed record LexiconEntry(string Headword, string Reading, string Meaning, string MeaningLanguage,
    IReadOnlyList<LexiconForm> Forms);

internal static class LexiconReaders
{
    internal static IEnumerable<LexiconEntry> Read(DictionaryLanguage language, string path, CancellationToken token) =>
        language switch
        {
            DictionaryLanguage.Chinese => ReadCedict(path, token),
            DictionaryLanguage.English => ReadEcdict(path, token),
            DictionaryLanguage.Japanese => ReadJmdict(path, token),
            DictionaryLanguage.Korean => ReadKrdict(path, token),
            _ => throw new ArgumentOutOfRangeException(nameof(language))
        };

    private static IEnumerable<LexiconEntry> ReadCedict(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is string line)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#')
                continue;
            int pinyinStart = line.IndexOf('[');
            int definitionsStart = line.IndexOf(" /", StringComparison.Ordinal);
            if (pinyinStart < 0 || definitionsStart <= pinyinStart)
                continue;

            string[] spellings = line[..pinyinStart].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (spellings.Length != 2)
                continue;
            string meaning = string.Join('\n', line[(definitionsStart + 2)..]
                .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (meaning.Length > 0)
                yield return new LexiconEntry(spellings[1], line[pinyinStart..definitionsStart].Trim('[', ']', ' '),
                    meaning, "en", [new LexiconForm(spellings[0], 1)]);
        }
    }

    private static IEnumerable<LexiconEntry> ReadEcdict(string path, CancellationToken token)
    {
        using var parser = new TextFieldParser(path);
        parser.SetDelimiters(",");
        string[] headings = parser.ReadFields() ?? [];
        int wordColumn = Array.IndexOf(headings, "word");
        int readingColumn = Array.IndexOf(headings, "phonetic");
        int translationColumn = Array.IndexOf(headings, "translation");
        int inflectionsColumn = Array.IndexOf(headings, "exchange");
        if (wordColumn < 0 || readingColumn < 0 || translationColumn < 0 || inflectionsColumn < 0)
            throw new InvalidDataException("ECDICT 词库缺少必需的 CSV 列。");

        int lastColumn = Math.Max(Math.Max(wordColumn, readingColumn), Math.Max(translationColumn, inflectionsColumn));
        while (!parser.EndOfData)
        {
            token.ThrowIfCancellationRequested();
            string[]? row = parser.ReadFields();
            if (row is null || row.Length <= lastColumn)
                continue;
            string term = row[wordColumn];
            string translation = row[translationColumn].Replace("\\n", "\n", StringComparison.Ordinal).Trim();
            if (string.IsNullOrWhiteSpace(term) || translation.Length == 0)
                continue;

            var forms = new List<LexiconForm>();
            foreach (string exchange in row[inflectionsColumn].Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                if (exchange.Length > 2 && exchange[1] == ':' && "pdi3rts".Contains(exchange[0]))
                    forms.Add(new LexiconForm(exchange[2..], 3));
            }
            yield return new LexiconEntry(term, row[readingColumn], translation, "zh", forms);
        }
    }

    private static IEnumerable<LexiconEntry> ReadJmdict(string path, CancellationToken token)
    {
        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = XmlReader.Create(gzip, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersFromEntities = 32 * 1024 * 1024,
            MaxCharactersInDocument = 512 * 1024 * 1024
        });
        while (reader.ReadToFollowing("entry"))
        {
            token.ThrowIfCancellationRequested();
            using var subtree = reader.ReadSubtree();
            var element = XElement.Load(subtree);
            string[] variants = element.Elements("k_ele").Elements("keb").Select(part => part.Value).ToArray();
            string[] readings = element.Elements("r_ele").Elements("reb").Select(part => part.Value).ToArray();
            string? word = variants.FirstOrDefault() ?? readings.FirstOrDefault();
            if (word is null)
                continue;
            var senses = element.Elements("sense").Select(sense => string.Join("; ",
                sense.Elements("gloss")
                    .Where(gloss => gloss.Attribute(XNamespace.Xml + "lang")?.Value is null or "eng" or "en")
                    .Select(gloss => gloss.Value.Trim()).Where(gloss => gloss.Length > 0)));
            string meaning = string.Join('\n', senses.Where(sense => sense.Length > 0));
            if (meaning.Length == 0)
                continue;

            var forms = variants.Skip(1).Select(value => new LexiconForm(value, 1))
                .Concat(readings.Select(value => new LexiconForm(value, 2))).ToArray();
            yield return new LexiconEntry(word, readings.FirstOrDefault() ?? "", meaning, "en", forms);
        }
    }

    private static IEnumerable<LexiconEntry> ReadKrdict(string path, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(path);
        foreach (var bank in archive.Entries)
        {
            if (!bank.FullName.StartsWith("term_bank_", StringComparison.Ordinal) ||
                !bank.FullName.EndsWith(".json", StringComparison.Ordinal))
                continue;
            token.ThrowIfCancellationRequested();
            if (bank.Length > 32 * 1024 * 1024)
                throw new InvalidDataException("KRDICT 词库分卷大小无效。");
            using var stream = bank.Open();
            using var document = JsonDocument.Parse(stream);
            foreach (var row in document.RootElement.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 6 ||
                    row[0].GetString() is not { Length: > 0 } word || row[5].ValueKind != JsonValueKind.Array)
                    continue;
                string reading = row[1].GetString() ?? "";
                string meaning = string.Join('\n', KoreanChineseGloss(row[5], acceptPlainText: true).Distinct());
                if (meaning.Length > 0)
                    yield return new LexiconEntry(word, reading, meaning, "zh",
                        reading.Length == 0 ? [] : [new LexiconForm(reading, 2)]);
            }
        }
    }

    private static IEnumerable<string> KoreanChineseGloss(JsonElement element, bool acceptPlainText)
    {
        if (element.ValueKind == JsonValueKind.String && acceptPlainText)
        {
            string text = WebUtility.HtmlDecode(element.GetString() ?? "").Trim();
            if (text.Length > 0 && text != "句型")
                yield return text;
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
                foreach (string value in KoreanChineseGloss(child, acceptPlainText))
                    yield return value;
        }
        else if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("content", out var content))
        {
            bool chinese = element.TryGetProperty("lang", out var lang) && lang.GetString() == "zh";
            foreach (string value in KoreanChineseGloss(content, chinese && content.ValueKind == JsonValueKind.String))
                yield return value;
        }
    }
}
