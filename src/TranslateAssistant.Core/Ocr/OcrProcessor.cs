using System.Diagnostics;
using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Ocr;

public readonly record struct OcrTileProgress(int Current, int Total);

public sealed class OcrProcessor(OcrWorker worker)
{
    private const int TileSize = 2400;
    private const int MaxStripWidth = 5200;
    private const int Overlap = 384;
    private const int EdgeTolerance = 24;

    public async Task<OcrLine[]> RecognizeRegionsAsync(PdfDocument pdf, int page, IReadOnlyList<PageRect> regions,
        int dpi, CancellationToken token, bool korean = false, Action<int>? regionStarted = null)
    {
        var combined = new List<TileLine>();
        for (int index = 0; index < regions.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            regionStarted?.Invoke(index + 1);
            OcrLine[] lines = await RecognizeAsync(pdf, page, regions[index], dpi, token, korean);
            combined.AddRange(lines.Select(line => new TileLine(line, NearTileEdge: false, TileIndex: index)));
        }
        return OcrMerge.FromTiles(combined);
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

        DirectoryInfo directory = worker.Storage?.CreateTemporarySubdirectory("translate-assistant-ocr-")
            ?? Directory.CreateTempSubdirectory("translate-assistant-ocr-");
        string imagePath = Path.Combine(directory.FullName, "region.bmp");
        try
        {
            var lines = new List<TileLine>();
            RasterArea[] tiles = [.. Tiles(size, region, dpi, preferFullWidth: korean)];
            if (tiles.Length == 0)
                return [];
            int left = tiles[0].X, top = tiles[0].Y;
            int right = tiles.Max(tile => tile.X + tile.Width), bottom = tiles.Max(tile => tile.Y + tile.Height);
            worker.Log("page", $"page {page + 1}: {dpi} DPI, {tiles.Length} tiles");
            for (int tileIndex = 0; tileIndex < tiles.Length; tileIndex++)
            {
                RasterArea tile = tiles[tileIndex];
                var render = Stopwatch.StartNew();
                try
                {
                    await Task.Run(() =>
                    {
                        token.ThrowIfCancellationRequested();
                        PixelRaster raster = pdf.Render(page, tile);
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
                    if (string.IsNullOrWhiteSpace(line.Text) || !TryMap(line.Region, tile, out PageQuad polygon))
                        continue;
                    var words = new List<OcrWord>();
                    foreach (var word in line.Words)
                    {
                        if (!string.IsNullOrWhiteSpace(word.Text) && TryMap(word.Region, tile, out PageQuad wordPolygon))
                            words.Add(new OcrWord(word.Text, wordPolygon));
                    }
                    lines.Add(new TileLine(new OcrLine(line.Text, polygon, line.Score, [.. words]),
                        NearInternalEdge(line.Region, tile, left, top, right, bottom), tileIndex));
                }
            }
            token.ThrowIfCancellationRequested();
            OcrLine[] resultLines = OcrMerge.FromTiles(lines);
            worker.Log("page", $"page {page + 1}: {resultLines.Length} lines after merging in {elapsed.ElapsedMilliseconds} ms total");
            return resultLines;
        }
        finally
        {
            try { directory.Delete(recursive: true); }
            catch (IOException) when (token.IsCancellationRequested) { }
        }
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

    public static IEnumerable<RasterArea> Tiles(PageSize size, PageRect region, int dpi, bool preferFullWidth = false)
    {
        if (dpi is not (300 or 600))
            throw new ArgumentOutOfRangeException(nameof(dpi));
        int pageWidth = checked((int)Math.Ceiling(size.Width * dpi / 72));
        int pageHeight = checked((int)Math.Ceiling(size.Height * dpi / 72));
        region = region.Intersect(PageRect.FullPage);
        if (region.Area <= 0)
            yield break;
        int left = (int)Math.Ceiling(region.X * pageWidth);
        int top = (int)Math.Ceiling(region.Y * pageHeight);
        int right = (int)Math.Floor(region.Right * pageWidth);
        int bottom = (int)Math.Floor(region.Bottom * pageHeight);
        if (left >= right || top >= bottom)
            yield break;
        int regionWidth = right - left;
        // The Korean recognizer uses line crops. Wide strips avoid cutting lines across columns at 600 DPI.
        int tileWidth = preferFullWidth && regionWidth is > TileSize and <= MaxStripWidth ? regionWidth : TileSize;
        int tileHeight = TileSize * TileSize / tileWidth;
        for (int y = top; y < bottom; y += tileHeight - Overlap)
        {
            int height = Math.Min(tileHeight, bottom - y);
            for (int x = left; x < right; x += tileWidth - Overlap)
            {
                int width = Math.Min(tileWidth, right - x);
                yield return new RasterArea(pageWidth, pageHeight, x, y, width, height);
                if (x + width == right)
                    break;
            }
            if (y + height == bottom)
                break;
        }
    }

    private static bool TryMap(double[][] coordinates, RasterArea tile, out PageQuad polygon)
    {
        polygon = default;
        if (coordinates.Length != 4 || coordinates.Any(point => point.Length != 2 || point.Any(value => !double.IsFinite(value))))
            return false;
        polygon = new PageQuad(Map(coordinates[0]), Map(coordinates[1]), Map(coordinates[2]), Map(coordinates[3]));
        return polygon.Bounds.Area > 0;

        PagePoint Map(double[] point) => new(
            (tile.X + Math.Clamp(point[0], 0, tile.Width)) / tile.PageWidth,
            (tile.Y + Math.Clamp(point[1], 0, tile.Height)) / tile.PageHeight);
    }

    private static bool NearInternalEdge(double[][] coordinates, RasterArea tile, int left, int top, int right, int bottom) =>
        (tile.X > left && coordinates.Any(point => point[0] <= EdgeTolerance)) ||
        (tile.X + tile.Width < right && coordinates.Any(point => point[0] >= tile.Width - EdgeTolerance)) ||
        (tile.Y > top && coordinates.Any(point => point[1] <= EdgeTolerance)) ||
        (tile.Y + tile.Height < bottom && coordinates.Any(point => point[1] >= tile.Height - EdgeTolerance));
}
