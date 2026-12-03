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
        string drawing = "0 0 1 rg 40 20 200 100 re f\n1 0 0 rg 40 20 100 50 re f\n")
    {
        string path = PathFor(name);
        using var file = File.Create(path);
        var offsets = new List<long>();
        Write("%PDF-1.4\n");
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Object(2, "<< /Type /Pages /Count 1 /Kids [3 0 R] >>");
        Object(3, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 200] {pageSettings} /Contents 4 0 R >>");
        Object(4, $"<< /Length {Encoding.ASCII.GetByteCount(drawing)} >>\nstream\n{drawing}endstream");
        long xref = file.Position;
        Write("xref\n0 5\n0000000000 65535 f \n");
        foreach (long offset in offsets)
            Write(offset.ToString("D10", CultureInfo.InvariantCulture) + " 00000 n \n");
        Write($"trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return path;

        void Object(int number, string contents)
        {
            offsets.Add(file.Position);
            Write($"{number} 0 obj\n{contents}\nendobj\n");
        }

        void Write(string value) => file.Write(Encoding.ASCII.GetBytes(value));
    }

    public void Dispose() => Directory.Delete(directory, recursive: true);
}
