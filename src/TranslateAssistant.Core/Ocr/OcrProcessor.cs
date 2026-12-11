using System.Diagnostics;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Ocr;

public readonly record struct OcrTileProgress(int Current, int Total);

public sealed class OcrProcessor(OcrWorker worker)
{
    private const int TileSize = 2400;
    private const int KoreanSelectionTileWidth = 1600;
    private const int MaxStripWidth = 5200;
    private const int Overlap = 384;
    private const int EdgeTolerance = 24;
    private const int MinPaddedSelectionSide = 256;

    public async Task<OcrLine[]> RecognizeRegionsAsync(PdfDocument pdf, int page, IReadOnlyList<PageRect> regions,
        int dpi, CancellationToken token, bool korean = false, Action<int>? regionStarted = null)
    {
        token.ThrowIfCancellationRequested();
        PageSize size = await Task.Run(() => pdf.GetPageSize(page), token);
        DirectoryInfo directory = worker.Storage?.CreateTemporarySubdirectory("translate-assistant-ocr-")
            ?? Directory.CreateTempSubdirectory("translate-assistant-ocr-");
        string imagePath = Path.Combine(directory.FullName, "region.bmp");
        var lines = new List<OcrLine>();
        try
        {
            for (int index = 0; index < regions.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                regionStarted?.Invoke(index + 1);
                PageRect selection = regions[index].Intersect(PageRect.FullPage);
                RasterArea crop = RasterBounds(size, selection, dpi);
                if (crop.Width <= 0 || crop.Height <= 0)
                    continue;

                worker.Log("selection", $"page {page + 1}: recognizing box {index + 1}/{regions.Count} directly ({crop.Width}×{crop.Height} pixels, {dpi} DPI)");
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    PixelRaster raster = pdf.Render(page, crop);
                    using var file = File.Create(imagePath);
                    raster.WriteBmp(file);
                }, token);
                var readings = await worker.RecognizeAsync(imagePath, token, korean, selection: true);
                foreach (var reading in readings)
                {
                    if (string.IsNullOrWhiteSpace(reading.Text))
                        continue;
                    var words = new List<OcrWord>();
                    foreach (var word in reading.Words)
                        if (!string.IsNullOrWhiteSpace(word.Text) && TryMap(word.Region, crop, 0, 0, out PageQuad quad))
                            words.Add(new(word.Text, quad));
                    lines.Add(new(reading.Text, PageQuad.FromRect(selection), reading.Score, [.. words]));
                }
            }
            return [.. lines];
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) when (token.IsCancellationRequested) { }
        }
    }

    public async Task<OcrLine[]> RecognizeAsync(PdfDocument pdf, int page, PageRect region, int dpi, CancellationToken token,
        bool korean = false, IProgress<OcrTileProgress>? tileProgress = null)
    {
        token.ThrowIfCancellationRequested();
        var elapsed = Stopwatch.StartNew();
        PageSize size = await Task.Run(() => pdf.GetPageSize(page), token);
        region = region.Intersect(PageRect.FullPage);
        if (region.Area <= 0)
        {
            worker.Log("page", $"page {page + 1}: empty region, 0 lines");
            return [];
        }

        bool isSelection = region != PageRect.FullPage;
        DirectoryInfo directory = worker.Storage?.CreateTemporarySubdirectory("translate-assistant-ocr-")
            ?? Directory.CreateTempSubdirectory("translate-assistant-ocr-");
        string imagePath = Path.Combine(directory.FullName, "region.bmp");
        try
        {
            var lines = new List<TileLine>();
            int dropped = 0;
            RasterArea[] tiles = [.. Tiles(size, region, dpi, preferFullWidth: korean && !isSelection,
                maxTileWidth: korean && isSelection ? KoreanSelectionTileWidth : TileSize)];
            if (tiles.Length == 0)
                return [];
            int left = tiles[0].X, top = tiles[0].Y;
            int right = tiles.Max(tile => tile.X + tile.Width), bottom = tiles.Max(tile => tile.Y + tile.Height);
            worker.Log("page", $"page {page + 1}: {dpi} DPI, {tiles.Length} tiles");
            for (int tileIndex = 0; tileIndex < tiles.Length; tileIndex++)
            {
                RasterArea tile = tiles[tileIndex];
                (int padX, int padY) = isSelection ? SelectionPadding(tile.Width, tile.Height) : (0, 0);
                var render = Stopwatch.StartNew();
                try
                {
                    await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        PixelRaster raster = pdf.Render(page, tile);
                        if (padX > 0 || padY > 0)
                            raster = raster.PadWhite(padX, padY, padX, padY);
                        using var file = File.Create(imagePath);
                        raster.WriteBmp(file);
                    }, token);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    worker.Log("render", $"page {page + 1}, tile {tileIndex + 1}/{tiles.Length} failed after {render.ElapsedMilliseconds} ms ({error.GetType().Name})");
                    throw;
                }
                worker.Log("render", $"page {page + 1}, tile {tileIndex + 1}/{tiles.Length}, {tile.Width}×{tile.Height} pixels in {render.ElapsedMilliseconds} ms");
                tileProgress?.Report(new(tileIndex + 1, tiles.Length));
                var result = await worker.RecognizeAsync(imagePath, token, korean);
                foreach (var line in result)
                {
                    if (string.IsNullOrWhiteSpace(line.Text) || !TryMap(line.Region, tile, padX, padY, out PageQuad polygon, clampToTile: !isSelection))
                        continue;
                    var words = new List<OcrWord>();
                    foreach (var word in line.Words)
                    {
                        if (!string.IsNullOrWhiteSpace(word.Text) && TryMap(word.Region, tile, padX, padY, out PageQuad wordPolygon, clampToTile: !isSelection))
                            words.Add(new OcrWord(word.Text, wordPolygon));
                    }
                    var mapped = new OcrLine(line.Text, polygon, line.Score, [.. words]);
                    OcrLine[] accepted = isSelection ? OcrSelectionScope.Constrain([mapped], [region]) : [mapped];
                    if (isSelection && (accepted.Length != 1 || accepted[0] != mapped))
                        dropped++;
                    bool nearEdge = NearInternalEdge(line.Region, tile, padX, padY, left, top, right, bottom);
                    lines.AddRange(accepted.Select(item => new TileLine(item, nearEdge, tileIndex)));
                }
            }
            token.ThrowIfCancellationRequested();
            OcrLine[] resultLines = OcrMerge.FromTiles(lines);
            if (isSelection)
            {
                resultLines = OcrSelectionScope.Constrain(resultLines, [region]);
                if (dropped > 0)
                    worker.Log("selection", $"page {page + 1}: rejected or trimmed {dropped} out-of-bounds detections");
            }
            worker.Log("page", $"page {page + 1}: {resultLines.Length} lines after merging in {elapsed.ElapsedMilliseconds} ms total");
            return resultLines;
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) when (token.IsCancellationRequested) { }
        }
    }

    internal static (int PadX, int PadY) SelectionPadding(int width, int height)
    {
        // Tight selection crops clip DBNet/Surya edge heatmaps and cause Hangul jamo distortion or dropped lines.
        int padX = Math.Max(Math.Clamp(width / 10, 64, 160), Math.Max(0, (MinPaddedSelectionSide - width + 1) / 2));
        int padY = Math.Max(Math.Clamp(height / 4, 64, 160), Math.Max(0, (MinPaddedSelectionSide - height + 1) / 2));
        return (padX, padY);
    }

    public static async Task<(string? PaddleFailure, string? SuryaFailure)> CompareDocumentAsync(IReadOnlyList<int> pages,
        Func<int, Task<bool>> recognizePaddle, Func<int, Task<bool>> recognizeSurya, CancellationToken token,
        Action<OcrEngine, string>? reportFailure = null)
    {
        string?[] failures = await Task.WhenAll(RunPass(OcrEngine.Paddle, recognizePaddle), RunPass(OcrEngine.Surya, recognizeSurya));
        return (failures[0], failures[1]);

        async Task<string?> RunPass(OcrEngine engine, Func<int, Task<bool>> recognize)
        {
            try
            {
                foreach (int page in pages)
                {
                    token.ThrowIfCancellationRequested();
                    if (!await recognize(page))
                        break;
                }
                return null;
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is not OperationCanceledException)
            {
                reportFailure?.Invoke(engine, error.Message);
                return error.Message;
            }
        }
    }

    public static IEnumerable<RasterArea> Tiles(PageSize size, PageRect region, int dpi, bool preferFullWidth = false,
        int maxTileWidth = TileSize)
    {
        RasterArea bounds = RasterBounds(size, region, dpi);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            yield break;
        int left = bounds.X, top = bounds.Y, right = left + bounds.Width, bottom = top + bounds.Height;
        int regionWidth = bounds.Width;
        // The Korean recognizer uses line crops. Wide strips avoid cutting lines across columns at 600 DPI on full pages,
        // while boxed selections use narrower tiles so text_det_limit_side_len=1280 preserves Hangul stroke resolution.
        int baseWidth = Math.Clamp(maxTileWidth, Overlap * 2, TileSize);
        int tileWidth = preferFullWidth && regionWidth is > TileSize and <= MaxStripWidth ? regionWidth : baseWidth;
        int tileHeight = TileSize * TileSize / tileWidth;
        for (int y = top; y < bottom; y += tileHeight - Overlap)
        {
            int height = Math.Min(tileHeight, bottom - y);
            for (int x = left; x < right; x += tileWidth - Overlap)
            {
                int width = Math.Min(tileWidth, right - x);
                yield return new RasterArea(bounds.PageWidth, bounds.PageHeight, x, y, width, height);
                if (x + width == right)
                    break;
            }
            if (y + height == bottom)
                break;
        }
    }

    internal static RasterArea RasterBounds(PageSize size, PageRect region, int dpi)
    {
        if (dpi is not (300 or 600))
            throw new ArgumentOutOfRangeException(nameof(dpi));
        int pageWidth = checked((int)Math.Ceiling(size.Width * dpi / 72));
        int pageHeight = checked((int)Math.Ceiling(size.Height * dpi / 72));
        region = region.Intersect(PageRect.FullPage);
        int left = (int)Math.Ceiling(region.X * pageWidth);
        int top = (int)Math.Ceiling(region.Y * pageHeight);
        return new(pageWidth, pageHeight, left, top, (int)Math.Floor(region.Right * pageWidth) - left,
            (int)Math.Floor(region.Bottom * pageHeight) - top);
    }

    internal static bool TryMap(double[][] coordinates, RasterArea tile, int padX, int padY, out PageQuad polygon, bool clampToTile = true)
    {
        polygon = default;
        if (coordinates.Length != 4 || coordinates.Any(point => point.Length != 2 || point.Any(value => !double.IsFinite(value))))
            return false;
        polygon = new PageQuad(Map(coordinates[0]), Map(coordinates[1]), Map(coordinates[2]), Map(coordinates[3]));
        return polygon.Bounds.Area > 0;

        PagePoint Map(double[] point)
        {
            double x = point[0] - padX, y = point[1] - padY;
            if (clampToTile)
            {
                x = Math.Clamp(x, 0, tile.Width);
                y = Math.Clamp(y, 0, tile.Height);
            }
            return new((tile.X + x) / tile.PageWidth, (tile.Y + y) / tile.PageHeight);
        }
    }

    private static bool NearInternalEdge(double[][] coordinates, RasterArea tile, int padX, int padY,
        int left, int top, int right, int bottom) =>
        (tile.X > left && coordinates.Any(point => point[0] - padX <= EdgeTolerance)) ||
        (tile.X + tile.Width < right && coordinates.Any(point => point[0] - padX >= tile.Width - EdgeTolerance)) ||
        (tile.Y > top && coordinates.Any(point => point[1] - padY <= EdgeTolerance)) ||
        (tile.Y + tile.Height < bottom && coordinates.Any(point => point[1] - padY >= tile.Height - EdgeTolerance));
}
