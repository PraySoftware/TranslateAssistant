using System.Numerics;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Pdf;

// Only object indices survive the lifetime of a native page.
public sealed class PdfImageRegion
{
    internal PdfImageRegion(int page, int[] path, PageQuad quad)
    {
        Page = page;
        Path = path;
        Quad = quad;
    }
    internal int[] Path { get; }
    public int Page { get; }
    public PageQuad Quad { get; }
    public PageRect Bounds => Quad.Bounds.Intersect(PageRect.FullPage);
}

public sealed partial class PdfDocument
{
    private const int ImageObject = 3, FormObject = 5;
    private const int DeviceExtent = 1_000_000;

    public IReadOnlyList<PdfImageRegion> GetImages(int index) => WithPage(index, page =>
    {
        var images = new List<PdfImageRegion>();
        var path = new List<int>();
        int budget = 100_000;
        Visit(page, Matrix3x2.Identity);
        return (IReadOnlyList<PdfImageRegion>)images;

        void Visit(nint parent, Matrix3x2 transform)
        {
            bool root = path.Count == 0;
            int count = root ? PdfNative.CountObjects(parent) : PdfNative.CountChildren(parent);
            for (int i = 0; i < count && --budget >= 0; i++)
            {
                nint obj = root ? PdfNative.GetObject(parent, i) : PdfNative.GetChild(parent, i);
                if (obj == 0) continue;
                int kind = PdfNative.ObjectType(obj);
                if (kind is not (ImageObject or FormObject) || PdfNative.GetMatrix(obj, out var m) == 0)
                    continue;
                var matrix = new Matrix3x2(m.A, m.B, m.C, m.D, m.E, m.F) * transform;
                path.Add(i);
                if (kind == ImageObject)
                {
                    // An image occupies a unit square in PDF object space.
                    var quad = new PageQuad(Point(0, 0), Point(1, 0), Point(1, 1), Point(0, 1));
                    var image = new PdfImageRegion(index, path.ToArray(), quad);
                    if (image.Bounds.Area > 0) images.Add(image);
                }
                else if (path.Count < 24) Visit(obj, matrix);
                path.RemoveAt(path.Count - 1);

                PagePoint Point(float x, float y)
                {
                    var pt = Vector2.Transform(new Vector2(x, y), matrix);
                    if (!float.IsFinite(pt.X) || !float.IsFinite(pt.Y) ||
                        PdfNative.PageToDevice(page, 0, 0, DeviceExtent, DeviceExtent, 0,
                            pt.X, pt.Y, out int dx, out int dy) == 0)
                        return new PagePoint(double.NaN, double.NaN);
                    return new PagePoint((double)dx / DeviceExtent, (double)dy / DeviceExtent);
                }
            }
        }
    });

    public PixelRaster RenderPicture(int index, PageRect region, PdfImageRegion? image = null)
    {
        if (image is not null && image.Page != index) throw new ArgumentException(nameof(image));
        var bounds = image?.Bounds ?? region.Intersect(PageRect.FullPage);
        if (!(bounds.Area > 0)) throw new ArgumentOutOfRangeException(nameof(region));
        return WithPage(index, page =>
        {
            double width = PdfNative.GetWidth(page), height = PdfNative.GetHeight(page);
            double scale = Math.Min(300d / 72, 3600d / Math.Max(width * bounds.Width, height * bounds.Height));
            int w = checked((int)Math.Ceiling(width * scale)), h = checked((int)Math.Ceiling(height * scale));
            int x = (int)Math.Floor(w * bounds.X), y = (int)Math.Floor(h * bounds.Y);
            var area = new RasterArea(w, h, x, y, Math.Min(w, (int)Math.Ceiling(w * bounds.Right)) - x,
                Math.Min(h, (int)Math.Ceiling(h * bounds.Bottom)) - y);
            if (image is null) return RenderBitmap(page, area, false);

            // Render the isolated object through the page transform to preserve its
            // orientation, mask, clipping and parent forms, without neighboring text.
            var hidden = new List<nint>();
            try
            {
                nint parent = page;
                for (int level = 0; level < image.Path.Length; level++)
                {
                    int count = level == 0 ? PdfNative.CountObjects(parent) : PdfNative.CountChildren(parent);
                    nint selected = 0;
                    for (int i = 0; i < count; i++)
                    {
                        var obj = level == 0 ? PdfNative.GetObject(parent, i) : PdfNative.GetChild(parent, i);
                        if (obj == 0) continue;
                        if (i == image.Path[level]) selected = obj;
                        else if (PdfNative.SetActive(obj, 0) != 0) hidden.Add(obj);
                        else throw new InvalidDataException();
                    }
                    if (selected == 0 || PdfNative.ObjectType(selected) !=
                        (level == image.Path.Length - 1 ? ImageObject : FormObject))
                        throw new InvalidDataException();
                    parent = selected;
                }
                return RenderBitmap(page, area, true);
            }
            finally
            {
                foreach (nint obj in hidden) PdfNative.SetActive(obj, 1);
            }
        });
    }
}
