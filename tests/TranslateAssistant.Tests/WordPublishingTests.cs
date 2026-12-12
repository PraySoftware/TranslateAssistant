using System.IO.Compression;
using System.Xml.Linq;
using ProEdit.Documents;
using ProEdit.Printing;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

public sealed class WordPublishingTests
{
    private static readonly WordTemplate Profile = new()
    {
        Language = 2, Korean = "Noto Sans KR", Latin = "Arial", Size = 12,
        Indent = 18, Leading = 1.5f, Before = 3, After = 6, Alignment = 3,
        Paper = 1, Landscape = true, Left = 16, Right = 20, Columns = 2, Binding = 2, Gutter = 4
    };

    [Fact]
    public async Task ProfileAndOptionsPersistAndNewDocumentKeepsItsLayout()
    {
        using var files = new TestFiles();
        var store = new AppSettingsStore(files.PathFor("settings.json"));
        var settings = new AppSettings { Word = new WordOptions
        {
            FullWidth = true, AutoSaveMinutes = 9, Template = Profile, Presets = new() { ["Book"] = Profile },
            Wrap = 3, MaxWidth = 85, PageCache = false, HarfBuzz = false, Backup = true
        }};
        await store.SaveAsync(settings);
        var restored = store.Load().Word;
        Assert.Equal(Profile, restored.Presets!["Book"]);
        Assert.Equal(Profile, restored.Template);
        Assert.Equal(9, restored.AutoSaveMinutes);
        Assert.True(restored.FullWidth && restored.Backup && !restored.PageCache && !restored.HarfBuzz);
        var original = new Document();
        var newDoc = WordTemplateBuilder.Create(original, restored.Template);
        Assert.Null(original.SectionProperties.PageWidth);
        Assert.Equal("Noto Sans KR", newDoc.DefaultTextStyle.FontFamilyEastAsia);
        Assert.Equal(16, newDoc.DefaultTextStyle.FontSize);
        Assert.Equal(360, newDoc.DefaultParagraphStyleProperties.LineSpacing);
        Assert.Equal(24f, newDoc.DefaultParagraphStyleProperties.FirstLineIndent);
        var roundTrip = await WordFiles.DecodeAsync(await WordFiles.EncodeAsync(newDoc));
        Assert.InRange(roundTrip.SectionProperties.PageWidth!.Value, 793f, 795f);
        Assert.Equal(2, roundTrip.SectionProperties.ColumnCount);
        Assert.Equal(PageOrientation.Landscape, roundTrip.SectionProperties.Orientation);
        Assert.Equal("Noto Sans KR", roundTrip.Styles.ParagraphStyles["Normal"].RunProperties.FontFamilyEastAsia);
        Assert.False((Profile with { Left = 100, Right = 100 }).IsValid());
    }

    [Fact]
    public async Task ExportDoesNotChangeSourceOrOverwriteUntilSuccess()
    {
        using var files = new TestFiles();
        var path = files.PathFor("output.docx");
        await File.WriteAllTextAsync(path, "original");
        await Assert.ThrowsAsync<InvalidDataException>(() => WordPublishing.ExportAsync(
            WordPublishing.Context(new Document()), "Title", path));
        Assert.Equal("original", await File.ReadAllTextAsync(path));
        await WordFiles.SaveAsync(new Document(), path, true);
        Assert.Equal("original", await File.ReadAllTextAsync(path + ".bak"));
    }

    [Fact]
    public async Task PdfAndPrintPreviewUseDocumentPaperAndPageBreaks()
    {
        using var files = new TestFiles();
        var doc = WordTemplateBuilder.Create(new Document(), Profile with { Columns = 1 });
        doc.Blocks.Clear();
        doc.Blocks.Add(new ParagraphBlock("First page"));
        doc.Blocks.Add(new PageBreakBlock());
        doc.Blocks.Add(new ParagraphBlock("Second page"));
        var context = WordPublishing.Context(doc);
        var path = files.PathFor("test.pdf");
        await WordPublishing.ExportAsync(context, "test", path);
        using var pdf = PdfDocument.Open(path);
        Assert.Equal(2, pdf.PageCount);
        Assert.InRange(pdf.GetPageSize(0).Width, 594d, 596d);
        Assert.InRange(pdf.GetPageSize(0).Height, 419d, 421d);
        var preview = await WordPublishing.Service().BuildPreviewAsync(new PrintPreviewRequest(context, new PrintSettings()) { Dpi = 72 });
        Assert.Equal(2, preview.TotalPages);
        Assert.NotEmpty(preview.Pages);
    }

    [Fact]
    public async Task ReflowableBookHasLinkedManifestNavigationInlineAndFloatingImagesNotesAndTable()
    {
        using var files = new TestFiles();
        var doc = new Document();
        doc.Blocks.Clear();
        doc.Blocks.Add(new ParagraphBlock("한국어 & 中文") { StyleId = "Heading1" });
        var p = new ParagraphBlock("A&B");
        p.Inlines.Add(new RunInline(p.Text, new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");
        var image = new FloatingObject(new ImageInline(png, 30, 30, "image/png"));
        image.Anchor.AnchorOffset = 1;
        p.FloatingObjects.Add(image);
        p.Inlines.Add(new ImageInline(png, 8, 8, "image/png"));
        p.Inlines.Add(new FootnoteReferenceInline(7));
        doc.Footnotes[7] = new FootnoteDefinition(7) { Blocks = { new ParagraphBlock("Note") } };
        doc.Blocks.Add(p);
        doc.Blocks.Add(new TableBlock { Rows = { new TableRow { Cells = { new TableCell([new ParagraphBlock("Cell")]) } } } });
        var path = files.PathFor("book.epub");
        await WordPublishing.ExportAsync(WordPublishing.Context(doc), "Title & 作者", path);
        using var zip = ZipFile.OpenRead(path);
        Assert.Equal("mimetype", zip.Entries[0].FullName);
        Assert.Equal(20, zip.Entries[0].CompressedLength);
        XDocument Xml(string name)
        {
            using var stream = zip.GetEntry(name)!.Open();
            return XDocument.Load(stream);
        }
        Assert.NotNull(Xml("META-INF/container.xml").Root);
        var manifest = Xml("EPUB/package.opf");
        foreach (var item in manifest.Descendants().Where(e => e.Name.LocalName == "item"))
            Assert.NotNull(zip.GetEntry("EPUB/" + item.Attribute("href")!.Value));
        XNamespace h = "http://www.w3.org/1999/xhtml";
        var text = Xml("EPUB/text.xhtml");
        Assert.Equal("한국어 & 中文", text.Descendants(h + "h1").Single().Value);
        Assert.Equal(2, text.Descendants(h + "img").Count());
        Assert.Equal("Cell", text.Descendants(h + "td").Single().Value);
        Assert.Contains("Note", text.Descendants(h + "aside").Single().Value);
        Assert.Equal("text.xhtml#section1", Xml("EPUB/nav.xhtml").Descendants(h + "a").Single().Attribute("href")!.Value);
    }
}
