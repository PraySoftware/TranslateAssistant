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

    public bool TryApplyOcr(int page, OcrLine[] lines, bool isSelection, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            if (isSelection && lines.Length == 0)
                return true;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            State.Ocr[page] = isSelection ? prior.WithSelection(lines) : prior with { Automatic = lines };
            revision++;
            return true;
        }
    }

    public bool TryApplySurya(int page, OcrLine[] lines, PageRect? selection, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            State.Ocr[page] = prior.WithSurya(lines, selection);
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

    private EditMatch[] FindSentenceEdits(SentenceOutlineEntry sentence)
    {
        if (State.SentenceEdits is not { } edits)
            return [];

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
