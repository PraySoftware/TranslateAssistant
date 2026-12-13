using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;

namespace TranslateAssistant.Core.Pdf;

public sealed partial class PdfDocument : IDisposable
{
    private static readonly object NativeGate = new();
    private static bool initialized;

    private readonly MemoryMappedFile mapping;
    private readonly MemoryMappedViewAccessor view;
    private nint handle;

    private PdfDocument(MemoryMappedFile mapping, MemoryMappedViewAccessor view, nint handle, int pageCount)
    {
        this.mapping = mapping;
        this.view = view;
        this.handle = handle;
        PageCount = pageCount;
    }

    public int PageCount { get; }

    public static unsafe PdfDocument Open(string path)
    {
        var mapping = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        MemoryMappedViewAccessor? view = null;
        byte* address = null;
        nint document = 0;
        try
        {
            view = mapping.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref address);
            lock (NativeGate)
            {
                if (!initialized)
                {
                    PdfNative.Initialize();
                    initialized = true;
                }

                document = PdfNative.LoadDocument((nint)(address + view.PointerOffset), checked((nuint)view.Capacity), 0);
                if (document == 0)
                {
                    uint error = PdfNative.GetLastError();
                    throw new InvalidDataException(error == 4 ? "此 PDF 需要密码才能打开。" : $"无法读取 PDF（PDFium 错误 {error}）。");
                }

                int pageCount = PdfNative.GetPageCount(document);
                if (pageCount <= 0)
                    throw new InvalidDataException("这份 PDF 没有可打开的页面。");
                return new PdfDocument(mapping, view, document, pageCount);
            }
        }
        catch
        {
            if (document != 0)
            {
                lock (NativeGate)
                    PdfNative.CloseDocument(document);
            }

            if (address != null)
                view!.SafeMemoryMappedViewHandle.ReleasePointer();
            view?.Dispose();
            mapping.Dispose();
            throw;
        }
    }

    public PageSize GetPageSize(int index) => WithPage(index, page =>
        new PageSize(PdfNative.GetWidth(page), PdfNative.GetHeight(page)));

    public string GetTextInRegion(int page, PageRect region)
    {
        region = region.Intersect(PageRect.FullPage);
        return WithPage(page, nativePage =>
        {
            // DeviceToPage uses the same display crop and rotation as RenderPageBitmap.
            const int deviceSize = 1_000_000;
            if (!(region.Area > 0) ||
                PdfNative.DeviceToPage(nativePage, 0, 0, deviceSize, deviceSize, 0,
                    (int)Math.Floor(region.X * deviceSize), (int)Math.Floor(region.Y * deviceSize), out double x0, out double y0) == 0 ||
                PdfNative.DeviceToPage(nativePage, 0, 0, deviceSize, deviceSize, 0,
                    (int)Math.Ceiling(region.Right * deviceSize), (int)Math.Ceiling(region.Bottom * deviceSize), out double x1, out double y1) == 0)
                return string.Empty;

            var selection = PageRect.Between(new(x0, y0), new(x1, y1));
            nint textPage = PdfNative.LoadTextPage(nativePage);
            if (textPage == 0)
                return string.Empty;
            try
            {
                return ReadCharacters(textPage, selection);
            }
            finally
            {
                PdfNative.CloseTextPage(textPage);
            }
        });
    }

    public IReadOnlyList<PdfCharacterBox> GetPageCharacters(int page) => WithPage(page, nativePage =>
    {
        const int deviceSize = 1_000_000;
        nint textPage = PdfNative.LoadTextPage(nativePage);
        if (textPage == 0)
            throw new InvalidDataException("无法读取 PDF 页面文字层。");
        try
        {
            var characters = new List<PdfCharacterBox>();
            int count = PdfNative.CountCharacters(textPage);
            if (count < 0)
                throw new InvalidDataException("无法读取 PDF 页面字符数量。");
            for (int i = 0; i < count; i++)
            {
                if (!Rune.TryCreate((int)PdfNative.GetUnicode(textPage, i), out Rune rune) ||
                    (Rune.IsControl(rune) && !Rune.IsWhiteSpace(rune)))
                    continue;

                PageRect bounds = default;
                bool hasBox = PdfNative.GetCharacterBox(textPage, i, out double left, out double right,
                    out double bottom, out double top) != 0;
                if (hasBox && double.IsFinite(left) && double.IsFinite(right) &&
                    double.IsFinite(bottom) && double.IsFinite(top))
                {
                    if (PdfNative.PageToDevice(nativePage, 0, 0, deviceSize, deviceSize, 0,
                            left, top, out int x0, out int y0) == 0 ||
                        PdfNative.PageToDevice(nativePage, 0, 0, deviceSize, deviceSize, 0,
                            right, bottom, out int x1, out int y1) == 0)
                        throw new InvalidDataException("无法转换 PDF 字符坐标。");
                    bounds = PageRect.Between(new(x0 / (double)deviceSize, y0 / (double)deviceSize),
                        new(x1 / (double)deviceSize, y1 / (double)deviceSize));
                    bounds = bounds.Intersect(PageRect.FullPage);
                    if (!(bounds.Area > 0))
                        bounds = new(Math.Clamp(bounds.X, 0, 1), Math.Clamp(bounds.Y, 0, 1), 0, 0);
                }
                if (Rune.IsWhiteSpace(rune) || bounds.Area > 0)
                    characters.Add(new(rune, bounds));
            }
            return (IReadOnlyList<PdfCharacterBox>)characters;
        }
        finally
        {
            PdfNative.CloseTextPage(textPage);
        }
    });

    private static string ReadCharacters(nint textPage, PageRect selection)
    {
        var text = new StringBuilder();
        int count = PdfNative.CountCharacters(textPage);
        bool separate = false;
        for (int i = 0; i < count; i++)
        {
            if (!Rune.TryCreate((int)PdfNative.GetUnicode(textPage, i), out Rune character))
                continue;
            if (Rune.IsWhiteSpace(character))
            {
                separate = text.Length > 0;
                continue;
            }
            if (Rune.IsControl(character))
                continue;
            if (PdfNative.GetCharacterBox(textPage, i, out double left, out double right, out double bottom, out double top) == 0 ||
                !selection.Contains(new((left + right) / 2, (bottom + top) / 2)))
            {
                separate = text.Length > 0;
                continue;
            }

            if (separate)
                text.Append(' ');
            text.Append(character.ToString());
            separate = false;
        }
        return text.ToString();
    }

    public PixelRaster Render(int index, RasterArea area)
    {
        if (area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0 ||
            area.Width > area.PageWidth - area.X || area.Height > area.PageHeight - area.Y)
            throw new ArgumentOutOfRangeException(nameof(area));

        return WithPage(index, page => RenderBitmap(page, area, false));
    }

    private static PixelRaster RenderBitmap(nint page, RasterArea area, bool isolatedImage)
    {
        nint bitmap = PdfNative.CreateBitmap(area.Width, area.Height, isolatedImage ? 1 : 0);
        if (bitmap == 0)
            throw new IOException("无法为 PDF 页面分配位图。");
        try
        {
            PdfNative.FillBitmap(bitmap, 0, 0, area.Width, area.Height, isolatedImage ? 0u : 0xFFFFFFFFu);
            PdfNative.RenderBitmap(bitmap, page, -area.X, -area.Y, area.PageWidth, area.PageHeight, 0,
                isolatedImage ? 0 : PdfNative.RenderAnnotations);
            int stride = PdfNative.GetBitmapStride(bitmap);
            var pixels = new byte[checked(area.Height * stride)];
            Marshal.Copy(PdfNative.GetBitmapBuffer(bitmap), pixels, 0, pixels.Length);
            return new PixelRaster(area.Width, area.Height, stride, pixels);
        }
        finally
        {
            PdfNative.DestroyBitmap(bitmap);
        }
    }

    private T WithPage<T>(int index, Func<nint, T> action)
    {
        lock (NativeGate)
        {
            ObjectDisposedException.ThrowIf(handle == 0, this);
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PageCount);
            nint page = PdfNative.LoadPage(handle, index);
            if (page == 0)
                throw new InvalidDataException($"无法读取第 {index + 1} 页。");
            try
            {
                return action(page);
            }
            finally
            {
                PdfNative.ClosePage(page);
            }
        }
    }

    public void Dispose()
    {
        lock (NativeGate)
        {
            if (handle == 0)
                return;
            PdfNative.CloseDocument(handle);
            handle = 0;
            view.SafeMemoryMappedViewHandle.ReleasePointer();
            view.Dispose();
            mapping.Dispose();
        }
    }
}
