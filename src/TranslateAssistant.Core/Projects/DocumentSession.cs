using System.Text;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Projects;

public sealed partial class DocumentSession : IDisposable
{
    private const string OrphanReviewPrefix = "review:";
    private readonly object gate = new();
    private readonly OpenedProject source;
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<Guid, AssistantConversation> sessionConversations = [];
    private long revision;
    private long savedRevision;
    private bool disposed;
    private ILookup<int, KeyValuePair<string, SentenceEdit>>? sentenceEditsByPage;

    private DocumentSession(OpenedProject source, PdfDocument document, string? path)
    {
        this.source = source;
        Document = document;
        State = source.State;
        ProjectPath = path;
        Lifetime = lifetime.Token;
    }

    public PdfDocument Document { get; }
    public string DiagnosticId { get; } = Guid.NewGuid().ToString("N")[..12];
    public ProjectState State { get; private set; }
    public string? ProjectPath { get; private set; }
    public CancellationToken Lifetime { get; }
    public bool IsDirty => revision != savedRevision;

    public bool HasConfirmedTranslations
    {
        get
        {
            lock (gate)
                return State.SentenceEdits?.Values.Any(edit => !edit.IsDeleted && !string.IsNullOrWhiteSpace(edit.Translation)) == true;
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

        var outlineByPage = BuildOutline(snapshot).Entries.GroupBy(entry => entry.Page)
            .ToDictionary(group => group.Key, group => group.ToArray());
        var editsByPage = edits.ToLookup(pair => pair.Value.Page);
        var represented = new HashSet<string>(StringComparer.Ordinal);
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var superseded = new HashSet<string>(StringComparer.Ordinal);
        superseded.UnionWith(ConsumedSentenceIds(snapshot));
        var paragraphs = new List<TranslationParagraph>();

        foreach ((int page, SentenceOutlineEntry[] entries) in outlineByPage)
        {
            for (int i = 0; i < entries.Length; i++)
            {
                SentenceOutlineEntry entry = entries[i];
                EditMatch[] matches = FindSentenceEdits(entry, editsByPage);
                represented.UnionWith(matches.Select(match => match.Key));
                if (ReviewMatch(matches)?.Edit.IsDeleted == true)
                    continue;
                EditMatch[] content = ContentMatches(matches);
                EditMatch? translation = content.FirstOrDefault() is { WholeSentence: true } whole ? whole :
                    content.FirstOrDefault(match => !string.IsNullOrWhiteSpace(match.Edit.Translation));
                if (translation?.Edit.Translation is { } text && !string.IsNullOrWhiteSpace(text) && selected.Add(translation.Key))
                    paragraphs.Add(new TranslationParagraph(page, i * 2 + 1, entry.Locations[0].Regions[0].Bounds, translation.Key, text));
            }
        }

        foreach ((string key, SentenceEdit edit) in edits)
        {
            if (!edit.IsDeleted)
                continue;
            var deletedEntry = CreateReviewEntry(key, edit);
            foreach (EditMatch match in FindSentenceEdits(deletedEntry, editsByPage))
                if (!represented.Contains(match.Key))
                    superseded.Add(match.Key);
        }

        // A confirmed whole sentence replaces its saved fragments even if a later OCR run no longer joins them.
        foreach ((string key, SentenceEdit edit) in edits.Where(pair => !represented.Contains(pair.Key) &&
            !pair.Value.IsDeleted && !string.IsNullOrWhiteSpace(pair.Value.Translation)).OrderByDescending(pair => pair.Value.Locations?.Count ?? 1))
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

    public static Task<DocumentSession> ImportAsync(Stream input, string name, CancellationToken token = default) =>
        ImportPdfAsync((output, ct) => input.CopyToAsync(output, ct), name, null, token);

    internal static async Task<DocumentSession> ImportPdfAsync(Func<Stream, CancellationToken, Task> copyPdf,
        string name, string? expectedSha256, CancellationToken token)
    {
        DirectoryInfo directory = Directory.CreateTempSubdirectory("translate-assistant-pdf-");
        string path = Path.Combine(directory.FullName, "document.pdf");
        try
        {
            await using (var copy = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 131072,
                useAsync: true))
            {
                await copyPdf(copy, token);
                if (expectedSha256 is not null)
                {
                    copy.Position = 0;
                    string hash = Convert.ToHexStringLower(await System.Security.Cryptography.SHA256.HashDataAsync(copy, token));
                    if (hash != expectedSha256)
                        throw new InvalidDataException("PDF 的 SHA-256 指纹与 Git 工程不一致，请使用原始 PDF。");
                }
            }
            DocumentSession session = await LoadAsync(new OpenedProject(directory, path, ProjectState.Create(name)), null, token);
            session.gitPdfSha256 = expectedSha256;
            return session;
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
        OcrEngine engine = OcrEngine.Paddle, bool comparisonPending = false, PageRect? selection = null, Guid? undoOperation = null)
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
                        SuryaCoverage = null,
                        ComparedSelections = null
                    };
            }
            RecordOcrUndo(page, ProjectUndoKind.Ocr, undoOperation);
            State.Ocr[page] = isSelection ? prior.WithSelection(lines, selection) : prior with { Automatic = lines, ComparisonPending = comparisonPending };
            revision++;
            return true;
        }
    }

    public bool TryApplySurya(int page, OcrLine[] lines, PageRect? selection, CancellationToken token,
        bool comparisonPending = false, Guid? undoOperation = null)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            if (selection is null)
                prior = prior with { ComparisonPending = comparisonPending };
            RecordOcrUndo(page, ProjectUndoKind.Ocr, undoOperation);
            State.Ocr[page] = prior.WithSurya(lines, selection);
            revision++;
            return true;
        }
    }

    public bool TryApplyRegionOcr(int page, Guid selectionId, OcrLine[] lines, OcrEngine engine,
        IReadOnlyList<PageRect> areas, CancellationToken token, bool? comparisonPending = null)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            if (areas.Count == 0)
                return true;
            PageOcr? previous = State.Ocr.GetValueOrDefault(page);
            OcrLine[] accepted = OcrSelectionScope.Constrain(lines, areas);
            bool finishComparison = comparisonPending == false && previous?.SelectionAreas?.ContainsKey(selectionId) == true;
            if (accepted.Length == 0 && !finishComparison)
                return true;
            OcrLine[] tagged = [.. accepted.Select(line => line with { SelectionId = selectionId })];
            PageOcr next = (previous ?? PageOcr.Empty).WithRegionOcr(tagged, engine, areas, comparisonPending, selectionId);
            RecordOcrUndo(page, ProjectUndoKind.BoxedOcr, selectionId);
            State.Ocr[page] = next;
            revision++;
            return true;
        }
    }

    public bool CanUndoRegionOcr(int page)
    {
        lock (gate)
            return !disposed && undoHistory.LastOrDefault(entry => entry.OcrBefore.ContainsKey(page))?.Kind == ProjectUndoKind.BoxedOcr;
    }

    public bool TryUndoRegionOcr(int page)
    {
        lock (gate)
        {
            if (disposed || undoHistory.LastOrDefault(entry => entry.OcrBefore.ContainsKey(page)) is not { Kind: ProjectUndoKind.BoxedOcr } latest)
                return false;
            RestoreUndo(latest);
            undoHistory.Remove(latest);
            revision++;
            return true;
        }
    }

    public bool TryApplyKoreanComparison(int page, OcrLine[] lines, OcrEngine engine, PageRect? selection,
        bool comparisonPending, CancellationToken token, Guid? undoOperation = null)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return false;
            PageOcr prior = State.Ocr.GetValueOrDefault(page, PageOcr.Empty);
            RecordOcrUndo(page, ProjectUndoKind.Ocr, undoOperation);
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

    public IReadOnlyList<PageReviewSummary> GetPageReviewSummaries(CancellationToken token = default)
    {
        ProjectState snapshot;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            snapshot = State.Snapshot();
        }

        var summaries = new PageReviewSummary[Document.PageCount];
        for (int page = 0; page < summaries.Length; page++)
        {
            PageAnnotations annotations = snapshot.Annotations.GetValueOrDefault(page, PageAnnotations.Empty);
            summaries[page] = new(snapshot.Ocr.ContainsKey(page), 0, 0, 0, annotations.Text.Length, annotations.Ink.Length);
        }

        var editsByPage = snapshot.SentenceEdits?.ToLookup(pair => pair.Value.Page);
        foreach (SentenceOutlineEntry entry in BuildOutline(snapshot).Entries)
        {
            token.ThrowIfCancellationRequested();
            SentenceEdit? edit = editsByPage is null ? null : ReadSentenceEdit(entry, FindSentenceEdits(entry, editsByPage));
            if (edit?.IsDeleted == true)
                continue;

            bool unconfirmed = edit?.OriginalConfirmed != true;
            bool different = unconfirmed && OcrComparison.Compare(entry, snapshot.Ocr).Agreement == OcrAgreement.Different;
            bool untranslated = !string.IsNullOrWhiteSpace(edit?.OriginalText ?? entry.Text) &&
                string.IsNullOrWhiteSpace(edit?.Translation);
            PageReviewSummary summary = summaries[entry.Page];
            summaries[entry.Page] = summary with
            {
                NeedsCorrection = summary.NeedsCorrection + (different ? 1 : 0),
                NeedsConfirmation = summary.NeedsConfirmation + (unconfirmed && !different ? 1 : 0),
                Untranslated = summary.Untranslated + (untranslated ? 1 : 0)
            };
        }
        return summaries;
    }

    public IReadOnlyList<AssistantConversation> GetAssistantConversations(AssistantTask? task = null)
    {
        lock (gate)
            return [.. sessionConversations.Values
                .Where(chat => task is null || chat.Task == task)
                .OrderByDescending(chat => chat.UpdatedAt)];
    }

    public AssistantConversation? TryAppendAssistantTurn(AssistantConversation chat, AssistantTurn turn, CancellationToken token)
    {
        lock (gate)
        {
            if (disposed || token.IsCancellationRequested)
                return null;
            if ((sessionConversations.GetValueOrDefault(chat.Id)?.Turns.Count ?? 0) != chat.Turns.Count)
                return null;
            AssistantConversation updated = chat with { Turns = [.. chat.Turns, turn], UpdatedAt = DateTimeOffset.UtcNow };
            sessionConversations[chat.Id] = updated;
            return updated;
        }
    }

    public SentenceOutline CreateSentenceOutline(bool includeDeleted = false)
    {
        lock (gate)
        {
            SentenceOutline outline = BuildOutline(State);
            return includeDeleted || State.SentenceEdits?.Values.Any(edit => edit.IsDeleted) != true ? outline :
                outline.Filter(entry => ReviewMatch(FindSentenceEdits(entry))?.Edit.IsDeleted != true);
        }
    }

    public IReadOnlyList<SentenceOutlineEntry> GetOrphanedReviewEntries(SentenceOutline current)
    {
        lock (gate)
        {
            if (State.SentenceEdits is not { Count: > 0 } edits)
                return [];
            var consumed = ConsumedSentenceIds(State).ToHashSet();
            var remaining = edits.Where(pair => !consumed.Contains(pair.Key) && (pair.Value.IsDeleted || pair.Value.Tags is { Count: > 0 }))
                .ToDictionary(StringComparer.Ordinal);
            if (remaining.Count == 0)
                return [];

            var pages = remaining.Values.Select(edit => edit.Page).ToHashSet();
            foreach (SentenceOutlineEntry entry in current.Entries)
            {
                if (entry.Locations.Any(location => pages.Contains(location.Page)) &&
                    ReviewMatch(FindSentenceEdits(entry)) is { } match)
                    remaining.Remove(match.Key);
            }

            return [.. remaining.OrderBy(pair => pair.Value.Page).ThenBy(pair => pair.Value.Anchor.Bounds.Y)
                .ThenBy(pair => pair.Value.Anchor.Bounds.X).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => CreateReviewEntry(pair.Key, pair.Value))];
        }
    }

    private static SentenceOutlineEntry CreateReviewEntry(string key, SentenceEdit edit) =>
        new(OrphanReviewPrefix + key, edit.Page, edit.OriginalRecognition ?? edit.OriginalText ?? string.Empty,
            edit.Locations is { Count: > 0 } locations ? locations : [new SentenceLocation(edit.Page, [edit.Anchor])])
            { SelectionId = edit.SelectionId };

    public void DeleteSentences(IEnumerable<SentenceOutlineEntry> entries) =>
        GroupUndo(ProjectUndoKind.Deletion, () =>
        {
            foreach (var entry in entries.DistinctBy(e => e.Id))
                SetSentenceDeleted(entry, true);
        });

    public void SetSentenceDeleted(SentenceOutlineEntry entry, bool deleted) =>
        UpdateSentenceReview(entry, ProjectUndoKind.Deletion, prior => prior.IsDeleted == deleted ? prior : prior with { IsDeleted = deleted });

    public void SetSentenceTags(SentenceOutlineEntry entry, IReadOnlyList<string> tags)
    {
        IReadOnlyList<string>? cleaned = SentenceEdit.NormalizeTags(tags);
        UpdateSentenceReview(entry, ProjectUndoKind.Tags, prior => (prior.Tags ?? []).SequenceEqual(cleaned ?? []) ? prior :
            prior with { Tags = cleaned });
    }

    private void UpdateSentenceReview(SentenceOutlineEntry sentence, ProjectUndoKind kind, Func<SentenceEdit, SentenceEdit> update)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EditMatch? existing = ReviewMatch(FindSentenceEdits(sentence));
            SentenceEdit prior = existing?.Edit ?? EmptySentenceEdit(sentence) with { ReviewOnly = true };
            SentenceEdit changed = update(prior);
            if (ReferenceEquals(prior, changed))
                return;
            WriteSentenceEdit(sentence, existing?.Key, changed.ReviewOnly && !HasReview(changed) ? null : changed with
            {
                Page = sentence.Page,
                Anchor = sentence.Locations[0].Regions[0],
                Locations = [.. sentence.Locations],
                OriginalRecognition = changed.OriginalRecognition ?? sentence.Text
            }, kind);
        }
    }

    public void SetSentenceEdit(SentenceOutlineEntry sentence, string? originalText, string? translation) =>
        UpdateSentenceEdit(sentence, _ => (originalText, translation, originalText is not null));

    public void ConfirmSentenceOriginal(SentenceOutlineEntry sentence, string originalText) =>
        UpdateSentenceEdit(sentence, prior => (originalText, prior?.Translation, true));

    public void ConfirmSentenceTranslation(SentenceOutlineEntry sentence, string? translation) =>
        UpdateSentenceEdit(sentence, prior => (prior?.OriginalText, translation, prior?.OriginalConfirmed == true));

    private void UpdateSentenceEdit(SentenceOutlineEntry sentence,
        Func<SentenceEdit?, (string? Original, string? Translation, bool OriginalConfirmed)> update)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            EditMatch[] matches = FindSentenceEdits(sentence);
            SentenceEdit? prior = ReadSentenceEdit(sentence, matches);
            var (originalText, translation, originalConfirmed) = update(prior);
            translation = string.IsNullOrEmpty(translation) ? null : translation;
            originalText = originalText == sentence.Text ? null : originalText;
            if (prior?.OriginalText == originalText && prior?.Translation == translation &&
                (prior?.OriginalConfirmed == true) == originalConfirmed)
                return;

            EditMatch? exact = ReviewMatch(matches);
            EditMatch? existing = exact ?? matches.FirstOrDefault(match => match.WholeSentence && !HasReview(match.Edit));
            SentenceEdit changed = EmptySentenceEdit(sentence) with
            {
                OriginalText = originalText, Translation = translation, OriginalConfirmed = originalConfirmed,
                TranslationDraft = translation == prior?.Translation ? prior?.TranslationDraft : null,
                IsDeleted = exact?.Edit.IsDeleted == true, Tags = exact?.Edit.Tags
            };
            bool keep = originalText is not null || translation is not null || HasReview(changed) ||
                matches.Any(match => match.Key != existing?.Key);
            WriteSentenceEdit(sentence, existing?.Key, keep ? changed : null, ProjectUndoKind.Sentence);
        }
    }

    private static SentenceEdit EmptySentenceEdit(SentenceOutlineEntry sentence) =>
        new(sentence.Page, sentence.Locations[0].Regions[0], null, null, sentence.Text, [.. sentence.Locations])
            { SelectionId = sentence.SelectionId };

    private static bool HasReview(SentenceEdit edit) => edit.OriginalConfirmed || edit.IsDeleted || edit.Tags is { Count: > 0 };

    private void WriteSentenceEdit(SentenceOutlineEntry sentence, string? existingKey, SentenceEdit? changed, ProjectUndoKind kind)
    {
        if (changed is null && existingKey is null)
            return;
        bool hadEdits = State.SentenceEdits is not null;
        Dictionary<string, SentenceEdit> edits = State.SentenceEdits ?? new(StringComparer.Ordinal);
        string id = ReviewKey(sentence);
        string key = existingKey ?? (edits.ContainsKey(id) ? $"{id}/{Guid.NewGuid():N}" : id);
        SentenceEdit? prior = edits.GetValueOrDefault(key);
        RecordUndo(kind, () =>
        {
            Dictionary<string, SentenceEdit> current = State.SentenceEdits ?? new(StringComparer.Ordinal);
            RestoreItem(current, key, prior);
            State = State with { SentenceEdits = hadEdits || current.Count != 0 ? current : null };
        });
        RestoreItem(edits, key, changed);
        State = State with { SentenceEdits = edits };
        sentenceEditsByPage = null;
        revision++;
    }

    private EditMatch[] FindSentenceEdits(SentenceOutlineEntry sentence) =>
        State.SentenceEdits is { Count: > 0 } edits ? FindSentenceEdits(sentence,
            sentenceEditsByPage ??= edits.ToLookup(pair => pair.Value.Page)) : [];

    private static EditMatch[] FindSentenceEdits(SentenceOutlineEntry sentence, ILookup<int, KeyValuePair<string, SentenceEdit>> editsByPage)
    {
        string sourceKey = ReviewKey(sentence);
        bool orphan = sourceKey != sentence.Id;
        var matches = new List<EditMatch>();
        foreach ((string key, SentenceEdit edit) in sentence.Locations.Select(location => location.Page).Distinct()
            .SelectMany(page => editsByPage[page]))
        {
            if (sourceKey.StartsWith("layout:", StringComparison.Ordinal) || key.StartsWith("layout:", StringComparison.Ordinal))
            {
                if (key == sourceKey)
                    matches.Add(new(key, edit, true, true, 1));
                continue;
            }
            if (sentence.SelectionId != edit.SelectionId)
                continue;
            if (edit.Locations is { Count: > 0 } saved)
            {
                double overlap = saved.Min(location => LocationOverlap(location, sentence.Locations));
                if (overlap >= .79)
                {
                    bool whole = saved.Count == sentence.Locations.Count;
                    bool exact = whole && (edit.OriginalRecognition == sentence.Text || saved.All(location =>
                        sentence.Locations.Any(current => current.Page == location.Page && current.Regions.SequenceEqual(location.Regions))));
                    matches.Add(new EditMatch(key, edit, whole, exact, overlap));
                }
            }
            else
            {
                // Earlier archives saved one quad of an edit's source sentence.
                SentenceLocation? location = sentence.Locations.FirstOrDefault(location => location.Page == edit.Page);
                double overlap = location?.Regions.Max(region => BoundsOverlap(region.Bounds, edit.Anchor.Bounds)) ?? 0;
                if (overlap >= .79)
                {
                    bool whole = sentence.Locations.Count == 1;
                    bool exact = whole && (edit.OriginalRecognition == sentence.Text ||
                        key == sourceKey && location!.Regions[0] == edit.Anchor);
                    matches.Add(new EditMatch(key, edit, whole, exact, overlap));
                }
            }
        }

        return [.. matches.OrderByDescending(match => orphan && match.Key == sourceKey)
            .ThenByDescending(match => match.WholeSentence).ThenBy(match => match.Edit.Page)
            .ThenByDescending(match => match.Edit.OriginalRecognition == sentence.Text).ThenByDescending(match => match.Overlap)
            .ThenByDescending(match => match.Key == sourceKey).ThenBy(match => match.Key, StringComparer.Ordinal)];
    }

    private static string ReviewKey(SentenceOutlineEntry sentence) => sentence.Id.StartsWith(OrphanReviewPrefix, StringComparison.Ordinal)
        ? sentence.Id[OrphanReviewPrefix.Length..] : sentence.Id;

    private static EditMatch? ReviewMatch(EditMatch[] matches) => matches.FirstOrDefault(match => match.ExactSentence);

    private static EditMatch[] ContentMatches(EditMatch[] matches) =>
        [.. matches.Where(match => !match.Edit.ReviewOnly && (match.ExactSentence || !match.Edit.IsDeleted))];

    private static SentenceEdit? ReadSentenceEdit(SentenceOutlineEntry sentence, EditMatch[] matches)
    {
        SentenceEdit? review = ReviewMatch(matches)?.Edit;
        SentenceEdit? content = ReadSentenceContent(sentence, ContentMatches(matches));
        if ((content ?? review) is not { } found)
            return null;

        bool originalConfirmed = review?.OriginalConfirmed == true;
        return found with
        {
            OriginalText = originalConfirmed && review?.OriginalRecognition != sentence.Text
                ? review?.OriginalText ?? review?.OriginalRecognition : found.OriginalText,
            OriginalConfirmed = originalConfirmed,
            IsDeleted = review?.IsDeleted == true,
            Tags = review?.Tags
        };
    }

    private static SentenceEdit? ReadSentenceContent(SentenceOutlineEntry sentence, EditMatch[] matches)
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

    private sealed record EditMatch(string Key, SentenceEdit Edit, bool WholeSentence, bool ExactSentence, double Overlap);

    public void SetAnnotations(int page, PageAnnotations annotations)
    {
        lock (gate)
        {
            PageAnnotations? prior = State.Annotations.GetValueOrDefault(page);
            if (prior == annotations)
                return;
            RecordUndo(ProjectUndoKind.Annotations, () => RestoreItem(State.Annotations, page, prior));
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
            {
                int prior = State.Dpi;
                RecordUndo(ProjectUndoKind.OcrResolution, () => State = State with { Dpi = prior });
                revision++;
            }
            State = State with { CurrentPage = page, Zoom = zoom, FitToWindow = fit, Dpi = dpi };
        }
    }

    public async Task SaveAsync(string path, CancellationToken token = default, IProgress<double>? progress = null)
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
        // Deflate, CRC and the PDF copy are synchronous work inside ZipArchive. Run the whole
        // archive write on the thread pool so a save never freezes the window.
        await Task.Run(() => ProjectArchive.SaveAsync(path, source.PdfPath, snapshot, cancellation.Token, progress),
            cancellation.Token).ConfigureAwait(false);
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
