using System.Globalization;
using System.Text;

namespace TranslateAssistant.Tests;

internal sealed class TestFiles : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("translate-assistant-test-").FullName;

    public string PathFor(string name) => Path.Combine(directory, name);

    public string WritePdf(
        string name = "扫描件.pdf",
        string pageSettings = "/CropBox [40 20 240 120] /Rotate 90",
        string drawing = "0 0 1 rg 40 20 200 100 re f\n1 0 0 rg 40 20 100 50 re f\n",
        int pageCount = 1,
        string? form = null)
    {
        string path = PathFor(name);
        using var file = File.Create(path);
        var offsets = new List<long>();
        Write("%PDF-1.4\n");
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        var pageIds = Enumerable.Range(3, pageCount).ToArray();
        int drawingId = 3 + pageCount;
        Object(2, $"<< /Type /Pages /Count {pageCount} /Kids [{string.Join(" ", pageIds.Select(id => $"{id} 0 R"))}] >>");
        foreach (int id in pageIds)
            Object(id, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] {pageSettings} /Contents {drawingId} 0 R >>");
        Object(drawingId, $"<< /Length {Encoding.ASCII.GetByteCount(drawing)} >>\nstream\n{drawing}endstream");
        if (form is not null)
            Object(drawingId + 1, $"<< /Type /XObject /Subtype /Form /BBox [0 0 100 100] /Resources << >> " +
                $"/Length {Encoding.ASCII.GetByteCount(form)} >>\nstream\n{form}endstream");
        long xref = file.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (long offset in offsets)
            Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return path;

        void Object(int number, string contents)
        {
            offsets.Add(file.Position);
            Write($"{number} 0 obj\n{contents}\nendobj\n");
        }

        void Write(string value) => file.Write(Encoding.ASCII.GetBytes(value));
    }

    public void Dispose()
    {
        if (!Directory.Exists(directory))
            return;
        // Git stores objects read-only, and Windows refuses to delete read-only files.
        foreach (string entry in Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories))
            File.SetAttributes(entry, FileAttributes.Normal);
        Directory.Delete(directory, recursive: true);
    }
}
