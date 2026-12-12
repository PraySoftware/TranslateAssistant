using System.IO.Compression;
using System.Xml.Linq;
using ProEdit.Documents;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

public sealed class WordFilesTests
{
    private const string Text = "原文と訳文　한국어　English & 中文";

    private static Document CreateDocument()
    {
        var doc = new Document();
        doc.Blocks.Clear();
        var paragraph = new ParagraphBlock(Text);
        paragraph.Inlines.Add(new BookmarkStartInline(1, "TA_1"));
        paragraph.Inlines.Add(new RunInline(Text, new TextStyleProperties { FontWeight = DocFontWeight.Bold }));
        paragraph.Inlines.Add(new BookmarkEndInline(1));
        doc.Blocks.Add(paragraph);
        return doc;
    }

    [Fact]
    public async Task WordFilePreservesTextAndBookmarksAndOrdersNumbering()
    {
        using var files = new TestFiles();
        string file = files.PathFor("文档 1.DOCX");
        await File.WriteAllTextAsync(file, "old");
        await WordFiles.SaveAsync(CreateDocument(), file);
        var loaded = await WordFiles.LoadAsync(file);
        Assert.Equal(Text, loaded.GetParagraph(0).Text);
        Assert.Equal(DocFontWeight.Bold, Assert.Single(loaded.GetParagraph(0).Inlines.OfType<RunInline>()).Style?.FontWeight);
        Assert.Equal("TA_1", Assert.Single(loaded.GetParagraph(0).Inlines.OfType<BookmarkStartInline>()).Name);
        using var archive = ZipFile.OpenRead(file);
        using var stream = archive.GetEntry("word/numbering.xml")!.Open();
        var levels = XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "lvl").ToList();
        Assert.NotEmpty(levels);
        Assert.All(levels, level =>
        {
            var tags = level.Elements().Select(e => e.Name.LocalName).ToList();
            Assert.Contains("suff", tags);
            Assert.True(tags.IndexOf("suff") < tags.IndexOf("lvlText"));
        });
    }

    [Fact]
    public async Task UnsupportedFormatDoesNotOverwriteDestination()
    {
        using var files = new TestFiles();
        string file = files.PathFor("project.taproj");
        await File.WriteAllTextAsync(file, "prior");
        await Assert.ThrowsAsync<InvalidDataException>(() => WordFiles.SaveAsync(CreateDocument(), file));
        Assert.Equal("prior", await File.ReadAllTextAsync(file));
    }

    [LibreOfficeTheory]
    [InlineData(".doc")]
    [InlineData(".odt")]
    public async Task LibreOfficeRoundTrip(string extension)
    {
        using var files = new TestFiles();
        string path = files.PathFor("文档 1" + extension);
        await WordFiles.SaveAsync(CreateDocument(), path);
        if (extension == ".doc")
        {
            byte[] bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }, bytes[..4]);
        }
        else
        {
            using var archive = ZipFile.OpenRead(path);
            Assert.NotNull(archive.GetEntry("content.xml"));
        }
        Document result = await WordFiles.LoadAsync(path);
        Assert.Equal(Text, result.GetParagraph(0).Text);
    }
}

internal sealed class LibreOfficeTheoryAttribute : TheoryAttribute
{
    public LibreOfficeTheoryAttribute()
    {
        if (WordFiles.FindLibreOffice() is null) Skip = "LibreOffice Writer is not installed.";
    }
}
