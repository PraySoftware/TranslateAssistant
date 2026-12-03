using TranslateAssistant.Core.Pdf;

namespace TranslateAssistant.Core.Ocr;

public readonly record struct OcrTileProgress(int Current, int Total);

public sealed class OcrProcessor(OcrWorker worker)
{
    private const int TileSize = 2400;
    private const int Overlap = 384;
    private const int EdgeTolerance = 24;

    public async Task<OcrLine[]> RecognizeAsync(PdfDocument pdf, int page, PageRect region, int dpi, CancellationToken token,
        bool korean = false, IProgress<OcrTileProgress>? tileProgress = null)
    {
        token.ThrowIfCancellationRequested();
        PageSize size = await Task.Run(() => pdf.GetPageSize(page), token);
        region = region.Intersect(PageRect.FullPage);
        if (region.Area <= 0)
            return [];

        DirectoryInfo directory = worker.Storage?.CreateTemporarySubdirectory("translate-assistant-ocr-")
            ?? Directory.CreateTempSubdirectory("translate-assistant-ocr-");
        string imagePath = Path.Combine(directory.FullName, "region.bmp");
        try
        {
            var lines = new List<TileLine>();
            RasterArea[] tiles = [.. Tiles(size, region, dpi)];
            for (int tileIndex = 0; tileIndex < tiles.Length; tileIndex++)
            {
                RasterArea tile = tiles[tileIndex];
                await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    PixelRaster raster = pdf.Render(page, tile);
                    using var file = File.Create(imagePath);
                    raster.WriteBmp(file);
                }, token);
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
                        NearInternalEdge(line.Region, tile, region), tileIndex));
                }
            }
            token.ThrowIfCancellationRequested();
            return OcrMerge.FromTiles(lines);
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

    public static IEnumerable<RasterArea> Tiles(PageSize size, PageRect region, int dpi)
    {
        if (dpi is not (300 or 600))
            throw new ArgumentOutOfRangeException(nameof(dpi));
        int pageWidth = checked((int)Math.Ceiling(size.Width * dpi / 72));
        int pageHeight = checked((int)Math.Ceiling(size.Height * dpi / 72));
        region = region.Intersect(PageRect.FullPage);
        if (region.Area <= 0)
            yield break;
        int left = (int)Math.Floor(region.X * pageWidth);
        int top = (int)Math.Floor(region.Y * pageHeight);
        int right = (int)Math.Ceiling(region.Right * pageWidth);
        int bottom = (int)Math.Ceiling(region.Bottom * pageHeight);
        for (int y = top; y < bottom; y += TileSize - Overlap)
        {
            int height = Math.Min(TileSize, bottom - y);
            for (int x = left; x < right; x += TileSize - Overlap)
            {
                int width = Math.Min(TileSize, right - x);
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

    private static bool NearInternalEdge(double[][] coordinates, RasterArea tile, PageRect region) =>
        (tile.X > Math.Floor(region.X * tile.PageWidth) && coordinates.Any(point => point[0] <= EdgeTolerance)) ||
        (tile.X + tile.Width < Math.Ceiling(region.Right * tile.PageWidth) && coordinates.Any(point => point[0] >= tile.Width - EdgeTolerance)) ||
        (tile.Y > Math.Floor(region.Y * tile.PageHeight) && coordinates.Any(point => point[1] <= EdgeTolerance)) ||
        (tile.Y + tile.Height < Math.Ceiling(region.Bottom * tile.PageHeight) && coordinates.Any(point => point[1] >= tile.Height - EdgeTolerance));
}
