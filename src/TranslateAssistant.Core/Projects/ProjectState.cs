using System.Text.Json;
using System.Text.Json.Serialization;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Terminology;

namespace TranslateAssistant.Core.Projects;

public sealed record TextAnnotation(Guid Id, PagePoint Anchor, string Text);

public sealed record InkAnnotation(Guid Id, PagePoint[] Points, double Width = .0034)
{
    public const double DefaultWidth = .0034;
}

public sealed record SentenceEdit(int Page, PageQuad Anchor, string? OriginalText, string? Translation,
    string? OriginalRecognition = null, IReadOnlyList<SentenceLocation>? Locations = null)
{
    public bool OriginalConfirmed { get; init; } = OriginalText is not null;
    public bool IsDeleted { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? SelectionId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TranslationDraft { get; init; }

    [JsonConverter(typeof(SentenceTagsConverter))]
    public IReadOnlyList<string>? Tags
    {
        get;
        init => field = NormalizeTags(value);
    }

    // A tag or deletion marker can be anchored to a joined sentence without replacing an inherited translation.
    [JsonInclude] internal bool ReviewOnly { get; init; }

    internal static IReadOnlyList<string>? NormalizeTags(IEnumerable<string?>? tags)
    {
        if (tags is null)
            return null;
        string[] normalized = [.. tags.OfType<string>().Select(tag => tag.Trim()).Where(tag => tag.Length != 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        return normalized.Length == 0 ? null : Array.AsReadOnly(normalized);
    }

    private sealed class SentenceTagsConverter : JsonConverter<IReadOnlyList<string>>
    {
        public override IReadOnlyList<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using JsonDocument json = JsonDocument.ParseValue(ref reader);
            return json.RootElement.ValueKind == JsonValueKind.Array ?
                NormalizeTags(json.RootElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())) : null;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (string tag in value)
                writer.WriteStringValue(tag);
            writer.WriteEndArray();
        }
    }
}

public sealed record PageAnnotations(TextAnnotation[] Text, InkAnnotation[] Ink)
{
    public static PageAnnotations Empty { get; } = new([], []);
}

public sealed record ProjectState(string OriginalName, int CurrentPage, double Zoom, bool FitToWindow, int Dpi,
    Dictionary<int, PageOcr> Ocr, Dictionary<int, PageAnnotations> Annotations,
    Dictionary<string, SentenceEdit>? SentenceEdits = null)
{
    public const double MinZoom = .15;
    public const double MaxZoom = 8;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<Guid, AssistantConversation>? AssistantConversations { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<Guid, SentenceLayoutEdit>? SentenceLayouts { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, TermConcept>? Terminology { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<Guid, ProjectDocument>? Documents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GitSyncLink? GitSync { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GitPdfUrl { get; init; }

    public static ProjectState Create(string originalName) => new(originalName, 0, 1, true, 300, [], []);

    public ProjectState Snapshot() => this with
    {
        Documents = Documents is null ? null : new(Documents),
        Ocr = new(Ocr), Annotations = new(Annotations),
        SentenceEdits = SentenceEdits is null ? null : new(SentenceEdits),
        AssistantConversations = AssistantConversations is null ? null : new(AssistantConversations),
        SentenceLayouts = SentenceLayouts is null ? null : new(SentenceLayouts),
        Terminology = Terminology is null ? null : new(Terminology, StringComparer.Ordinal)
    };

    public void Validate(int pageCount)
    {
        ProjectDocument.Validate(Documents);
        if (string.IsNullOrWhiteSpace(OriginalName) || !ValidPage(CurrentPage) || !double.IsFinite(Zoom) ||
            Zoom < MinZoom || Zoom > MaxZoom || Dpi is not (300 or 600) ||
            Ocr.Keys.Any(page => !ValidPage(page)) || Annotations.Keys.Any(page => !ValidPage(page)))
            throw new InvalidDataException("工程中的页码、缩放或识别设置无效。");

        foreach (PageAnnotations page in Annotations.Values)
        {
            if (page is null || page.Text.Any(text => text is null || !ValidPoint(text.Anchor)) ||
                page.Ink.Any(ink => ink is null || ink.Width is <= 0 or > 1 || !double.IsFinite(ink.Width) ||
                    ink.Points.Length == 0 || ink.Points.Any(point => !ValidPoint(point))))
                throw new InvalidDataException("工程中含有无效的批注坐标。");
        }

        foreach (PageOcr page in Ocr.Values)
        {
            if (page is null || page.Automatic.Concat(page.Manual).Concat(page.Surya ?? []).Any(line =>
                line is null || !ValidQuad(line.Region) || line.Words.Any(word => word is null || !ValidQuad(word.Region))) ||
                page.SuryaCoverage?.Any(area => !ValidArea(area)) == true ||
                page.PendingComparisonRegions?.Any(area => !ValidArea(area)) == true ||
                page.SelectionAreas?.Values.Any(areas => areas is null || areas.Any(area => !ValidArea(area))) == true)
                throw new InvalidDataException("工程中含有无效的 OCR 坐标。");
        }

        if (SentenceEdits?.Any(item => string.IsNullOrWhiteSpace(item.Key) || item.Value is null ||
            !ValidPage(item.Value.Page) || !ValidQuad(item.Value.Anchor) ||
            item.Value.Locations?.Any(location => location is null || !ValidPage(location.Page) ||
                location.Regions.Count == 0 || location.Regions.Any(region => !ValidQuad(region))) == true) == true)
            throw new InvalidDataException("工程中含有无效的句子校订位置。");

        if (AssistantConversations?.Any(item => item.Value is not { } chat || item.Key != chat.Id || !Enum.IsDefined(chat.Task) ||
            chat.ImageLocations.Any(location => location is null || !ValidPage(location.Page) ||
                location.Regions.Count == 0 || location.Regions.Any(region => !ValidQuad(region))) ||
            chat.Context.Any(line => line is null || !ValidPage(line.Page) || string.IsNullOrWhiteSpace(line.Text)) ||
            chat.Turns.Any(turn => turn is null || turn.Reply.Options.Any(option => option is null))) == true)
            throw new InvalidDataException("工程中含有无效的辅助对话记录。");

        if (SentenceLayouts is { } layouts)
        {
            if (layouts.Any(pair => pair.Value is not { } edit || pair.Key != edit.Id ||
                edit.Inputs.Count == 0 || edit.Outputs.Count == 0 ||
                edit.Inputs.Any(input => input is null || string.IsNullOrWhiteSpace(input.Id) || !ValidLocations(input.Locations)) ||
                edit.Outputs.Any(entry => entry is null || !entry.HasCustomLayout || !ValidPage(entry.Page) ||
                    string.IsNullOrWhiteSpace(entry.Text) || !ValidLocations(entry.Locations) || entry.Page != entry.Locations[0].Page ||
                    entry.TextRegions.Count == 0 || entry.TextRegions.Any(span => span is null || !ValidPage(span.Page) || span.Start < 0 ||
                        span.End <= span.Start || span.End > entry.Text.Length || !ValidQuad(span.Region)))) ||
                layouts.Values.SelectMany(edit => edit.Inputs.Select(input => input.Id)).GroupBy(id => id)
                    .Any(group => group.Count() > 1))
                throw new InvalidDataException("工程中含有重复或无效的拆分／合并记录。");
            _ = SentenceLayoutEdit.InOrder(layouts.Values).ToArray();
        }

        bool ValidPage(int page) => page >= 0 && page < pageCount;
        bool ValidLocations(IReadOnlyList<SentenceLocation> locations) => locations.Count > 0 &&
            locations.All(location => location is not null && ValidPage(location.Page) &&
                location.Regions.Count > 0 && location.Regions.All(ValidQuad));
        static bool ValidPoint(PagePoint point) => point.X is >= 0 and <= 1 && point.Y is >= 0 and <= 1;
        static bool ValidQuad(PageQuad quad) => ValidPoint(quad.A) && ValidPoint(quad.B) && ValidPoint(quad.C) && ValidPoint(quad.D);
        static bool ValidArea(PageRect area) => area.Width > 0 && area.Height > 0 &&
            ValidPoint(new(area.X, area.Y)) && ValidPoint(new(area.Right, area.Bottom));
    }
}
