using System.Text;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Projects;

public sealed class DocumentSession : IDisposable
{
    private readonly object gate = new();
    private readonly OpenedProject source;
    private readonly CancellationTokenSource lifetime = new();
    private long revision;
    private long savedRevision;
    private bool disposed;

    private DocumentSession(OpenedProject source, PdfDocument document, string? path)
    {
        this.source = source;
        Document = document;
        State = source.State;
        ProjectPath = path;
        Lifetime = lifetime.Token;
    }

    public PdfDocument Document { get; }
    public ProjectState State { get; private set; }
    public string? ProjectPath { get; private set; }
    public CancellationToken Lifetime { get; }
    public bool IsDirty => revision != savedRevision;

    public bool HasConfirmedTranslations
    {
        get
        {
            lock (gate)
                return State.SentenceEdits?.Values.Any(edit => !string.IsNullOrWhiteSpace(edit.Translation)) == true;
        }
    }

    public byte[] BuildConfirmedTranslationExport()
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }
        if (snapshot.SentenceEdits is not { Count: > 0 } edits)
            return [];

        var outlineByPage = SentenceOutline.Create(snapshot.Ocr).Entries.GroupBy(entry => entry.Page)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var editsByPage = edits.ToLookup(pair => pair.Value.Page);
        var represented = new HashSet<string>(StringComparer.Ordinal);
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var superseded = new HashSet<string>(StringComparer.Ordinal);
        var paragraphs = new List<TranslationParagraph>();

        foreach ((int page, SentenceOutlineEntry[] entries) in outlineByPage)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                SentenceOutlineEntry entry = entries[i];
                EditMatch[] matches = FindSentenceEdits(entry, entry.Locations.Select(location => location.Page)
                    .Distinct().SelectMany(locationPage => editsByPage[locationPage]));
                represented.UnionWith(matches.Select(match => match.Key));
                EditMatch? translation = matches.FirstOrDefault() is { WholeSentence: true } whole ? whole :
                    matches.FirstOrDefault(match => !string.IsNullOrWhiteSpace(match.Edit.Translation));
                if (translation?.Edit.Translation is { } text && !string.IsNullOrWhiteSpace(text) && selected.Add(translation.Key))
                    paragraphs.Add(new TranslationParagraph(page, i * 2 + 1, entry.Locations[0].Regions[0].Bounds, translation.Key, text));
            }
        }

        // A confirmed whole sentence replaces its saved fragments even if a later OCR run no longer joins them.
        foreach ((string key, SentenceEdit edit) in edits.Where(pair => !represented.Contains(pair.Key) &&
            !string.IsNullOrWhiteSpace(pair.Value.Translation)).OrderByDescending(pair => pair.Value.Locations?.Count ?? 1))
        {
            if (superseded.Contains(key))
                continue;
            if (edit.Locations is { Count: > 1 } locations)
                foreach (var child in locations.Select(location => location.Page).Distinct().SelectMany(page => editsByPage[page]))
                {
                    if (IsSavedFragment(child.Value, locations))
                        superseded.Add(child.Key);
                }

            PageRect anchor = edit.Anchor.Bounds;
            int position = FindTranslationPosition(anchor, outlineByPage.GetValueOrDefault(edit.Page, []));
            paragraphs.Add(new TranslationParagraph(edit.Page, position, anchor, key, edit.Translation!));
        }

        return Encoding.UTF8.GetBytes(string.Join("\n\n", paragraphs.Where(paragraph => !superseded.Contains(paragraph.Key))
            .OrderBy(paragraph => paragraph.Page).ThenBy(paragraph => paragraph.Position).ThenBy(paragraph => paragraph.Anchor.Y)
            .ThenBy(paragraph => paragraph.Anchor.X).ThenBy(paragraph => paragraph.Key, StringComparer.Ordinal)
            .Select(paragraph => paragraph.Text)));
    }

    private static bool IsSavedFragment(SentenceEdit edit, IReadOnlyList<SentenceLocation> locations) =>
        edit.Locations is { Count: > 0 } saved
            ? saved.Count < locations.Count && saved.All(location => LocationOverlap(location, locations) >= .79)
            : locations.Any(location => location.Page == edit.Page && location.Regions.Any(region =>
                BoundsOverlap(region.Bounds, edit.Anchor.Bounds) >= .79));

    private static int FindTranslationPosition(PageRect anchor, SentenceOutlineEntry[] entries)
    {
        if (entries.Length == 0)
            return 0;
        int nearest = Enumerable.Range(0, entries.Length).MinBy(index =>
        {
            PageRect other = entries[index].Locations[0].Regions[0].Bounds;
            double gap = Math.Max(0, Math.Max(anchor.X - other.Right, other.X - anchor.Right));
            return (gap, Math.Abs(anchor.Y - other.Y), Math.Abs(anchor.X - other.X));
        });
        PageRect neighbor = entries[nearest].Locations[0].Regions[0].Bounds;
        bool sameRow = Math.Min(anchor.Bottom, neighbor.Bottom) - Math.Max(anchor.Y, neighbor.Y) >=
            Math.Min(anchor.Height, neighbor.Height) * .5;
        bool before = sameRow ? anchor.X < neighbor.X : anchor.Y < neighbor.Y;
        return nearest * 2 + (before ? 0 : 2);
    }

    private sealed record TranslationParagraph(int Page, int Position, PageRect Anchor, string Key, string Text);

    public static async Task<DocumentSession> ImportAsync(Stream input, string name, CancellationToken token = default)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("translate-assistant-pdf-");
        string path = Path.Combine(directory.FullName, "document.pdf");
        try
        {
            await using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, useAsync: true))
                await input.CopyToAsync(copy, token);
            return await LoadAsync(new OpenedProject(directory, path, ProjectState.Create(name)), null, token);
        }
        catch
        {
            ProjectArchive.DeleteTemporaryDirectory(directory);
            throw;
        }
    }

    public static async Task<DocumentSession> OpenProjectAsync(string path, CancellationToken token = default)
    {
        OpenedProject result = await ProjectArchive.OpenAsync(path, token);
        return await LoadAsync(result, path, token);
    }

    private static async Task<DocumentSession> LoadAsync(OpenedProject source, string? path, CancellationToken token)
    {
        PdfDocument? document = null;
        try
        {
            document = await Task.Run(() => PdfDocument.Open(source.PdfPath), token);
            token.ThrowIfCancellationRequested();
            source.State.Validate(document.PageCount);
            return new DocumentSession(source, document, path);
        }
        catch
        {
            document?.Dispose();
            source.Dispose();
            throw;
        }
    }

    public bool TryApplyOcr(int page, OcrLine[] lines, bool isSelection, CancellationToken token,
        OcrEngine engine = OcrEngine.Paddle, bool comparisonPending = false)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            if (isSelection && lines.Length == 0)
                return true;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            if (engine == OcrEngine.Surya)
            {
                lines = [.. lines.Select(line => line with { Engine = OcrEngine.Surya })];
                if (!isSelection)
                    prior = prior with
                    {
                        Manual = [.. prior.Manual.Where(line => line.Engine == OcrEngine.Surya ||
                            !lines.Any(newer => OcrComparison.IntersectsText(newer.Region.Bounds, line.Region.Bounds)))],
                        Surya = null,
                        SuryaCoverage = null
                    };
            }
            State.Ocr[page] = isSelection ? prior.WithSelection(lines) : prior with { Automatic = lines, ComparisonPending = comparisonPending };
            revision++;
            return true;
        }
    }

    public bool TryApplySurya(int page, OcrLine[] lines, PageRect? selection, CancellationToken token, bool comparisonPending = false)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            if (selection is null)
                prior = prior with { ComparisonPending = comparisonPending };
            State.Ocr[page] = prior.WithSurya(lines, selection);
            revision++;
            return true;
        }
    }

    public bool TryApplyKoreanComparison(int page, OcrLine[] lines, OcrEngine engine, PageRect? selection,
        bool comparisonPending, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            State.Ocr[page] = prior.WithKoreanComparison(lines, engine, selection, comparisonPending);
            revision++;
            return true;
        }
    }

    public SentenceEdit? GetSentenceEdit(SentenceOutlineEntry sentence)
    {
        lock (gate)
            return ReadSentenceEdit(sentence, FindSentenceEdits(sentence));
    }

    public void SetSentenceEdit(SentenceOutlineEntry sentence, string? originalText, string? translation) =>
        UpdateSentenceEdit(sentence, _ => (originalText, translation));

    public void ConfirmSentenceOriginal(SentenceOutlineEntry sentence, string originalText) =>
        UpdateSentenceEdit(sentence, prior => (originalText, prior?.Translation));

    public void ConfirmSentenceTranslation(SentenceOutlineEntry sentence, string? translation) =>
        UpdateSentenceEdit(sentence, prior => (prior?.OriginalText, translation));

    private void UpdateSentenceEdit(SentenceOutlineEntry sentence,
        Func<SentenceEdit?, (string? Original, string? Translation)> update)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EditMatch[] matches = FindSentenceEdits(sentence);
            SentenceEdit? prior = ReadSentenceEdit(sentence, matches);
            var (originalText, translation) = update(prior);
            translation = string.IsNullOrEmpty(translation) ? null : translation;
            originalText = originalText == sentence.Text ? null : originalText;
            if (prior?.OriginalText == originalText && prior?.Translation == translation)
                return;

            Dictionary<string, SentenceEdit> edits = State.SentenceEdits ?? new(StringComparer.Ordinal);
            EditMatch? whole = matches.FirstOrDefault(match => match.WholeSentence);
            if (originalText is not null || translation is not null || matches.Any(match => match.Key != whole?.Key))
            {
                // Keep edits to earlier fragments when saving a new edit over their joined sentence.
                string key = whole?.Key ?? (edits.ContainsKey(sentence.Id) ? $"{sentence.Id}/{Guid.NewGuid():N}" : sentence.Id);
                edits[key] = new SentenceEdit(sentence.Page, sentence.Locations[0].Regions[0], originalText, translation,
                    sentence.Text, [.. sentence.Locations]);
            }
            else if (whole is not null)
                edits.Remove(whole.Key);
            State = State with { SentenceEdits = edits };
            revision++;
        }
    }

    private EditMatch[] FindSentenceEdits(SentenceOutlineEntry sentence) =>
        State.SentenceEdits is { } edits ? FindSentenceEdits(sentence, edits) : [];

    private static EditMatch[] FindSentenceEdits(SentenceOutlineEntry sentence, IEnumerable<KeyValuePair<string, SentenceEdit>> edits)
    {
        var matches = new List<EditMatch>();
        foreach ((string key, SentenceEdit edit) in edits)
        {
            if (edit.Locations is { Count: > 0 } saved)
            {
                double overlap = saved.Min(location => LocationOverlap(location, sentence.Locations));
                if (overlap >= .79)
                    matches.Add(new EditMatch(key, edit, saved.Count == sentence.Locations.Count, overlap));
            }
            else
            {
                // Earlier archives saved one quad of an edit's source sentence.
                SentenceLocation? location = sentence.Locations.FirstOrDefault(location => location.Page == edit.Page);
                double overlap = location?.Regions.Max(region => BoundsOverlap(region.Bounds, edit.Anchor.Bounds)) ?? 0;
                if (overlap >= .79)
                    matches.Add(new EditMatch(key, edit, sentence.Locations.Count == 1, overlap));
            }
        }

        return [.. matches.OrderByDescending(match => match.WholeSentence).ThenBy(match => match.Edit.Page)
            .ThenByDescending(match => match.Edit.OriginalRecognition == sentence.Text).ThenByDescending(match => match.Overlap)
            .ThenByDescending(match => match.Key == sentence.Id).ThenBy(match => match.Key, StringComparer.Ordinal)];
    }

    private static SentenceEdit? ReadSentenceEdit(SentenceOutlineEntry sentence, EditMatch[] matches)
    {
        if (matches.Length == 0 || matches[0].WholeSentence)
            return matches.FirstOrDefault()?.Edit;

        var corrections = new List<(int Start, int Length, string Text)>();
        foreach (EditMatch match in matches)
        {
            if (match.Edit.OriginalText is not { } corrected || match.Edit.OriginalRecognition is not { Length: > 0 } raw)
                continue;
            int start = sentence.Text.IndexOf(raw, StringComparison.Ordinal);
            if (start < 0 || sentence.Text.IndexOf(raw, start + 1, StringComparison.Ordinal) >= 0 ||
                corrections.Any(part => start < part.Start + part.Length && part.Start < start + raw.Length))
                continue;
            corrections.Add((start, raw.Length, corrected));
        }

        var original = new StringBuilder(sentence.Text);
        foreach (var (start, length, text) in corrections.OrderByDescending(part => part.Start))
            original.Remove(start, length).Insert(start, text);

        return matches[0].Edit with
        {
            OriginalText = corrections.Count == 0 ? null : original.ToString(),
            Translation = matches.Select(match => match.Edit.Translation).FirstOrDefault(translation => translation is not null)
        };
    }

    private static double LocationOverlap(SentenceLocation saved, IReadOnlyList<SentenceLocation> locations)
    {
        SentenceLocation? current = locations.FirstOrDefault(location => location.Page == saved.Page);
        if (current is null)
            return 0;
        PageRect[] before = [.. saved.Regions.Select(region => region.Bounds)];
        PageRect[] after = [.. current.Regions.Select(region => region.Bounds)];
        return Math.Min(CoveredFraction(before, after), CoveredFraction(after, before));

        static double CoveredFraction(PageRect[] measured, PageRect[] covering)
        {
            double area = measured.Sum(box => box.Area);
            return area == 0 ? 0 : measured.Sum(box => Math.Min(box.Area, covering.Sum(other => box.Intersect(other).Area))) / area;
        }
    }

    private static double BoundsOverlap(PageRect a, PageRect b) => a.Intersect(b).Area / Math.Max(a.Area, b.Area);

    private sealed record EditMatch(string Key, SentenceEdit Edit, bool WholeSentence, double Overlap);

    public void SetAnnotations(int page, PageAnnotations annotations)
    {
        lock (gate)
        {
            State.Annotations[page] = annotations;
            revision++;
        }
    }

    public void SetView(int page, double zoom, bool fit, int dpi)
    {
        lock (gate)
        {
            if (State.CurrentPage == page && State.Zoom == zoom && State.FitToWindow == fit && State.Dpi == dpi)
                return;
            if (ProjectPath is not null && State.Dpi != dpi)
                revision++;
            State = State with { CurrentPage = page, Zoom = zoom, FitToWindow = fit, Dpi = dpi };
        }
    }

    public async Task SaveAsync(string path, CancellationToken token = default)
    {
        ProjectState snapshot;
        long savingRevision;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
            savingRevision = revision;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, token);
        await ProjectArchive.SaveAsync(path, source.PdfPath, snapshot, cancellation.Token);
        lock (gate)
        {
            savedRevision = savingRevision;
            ProjectPath = path;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
        }
        lifetime.Cancel();
        Document.Dispose();
        source.Dispose();
        lifetime.Dispose();
    }
}
