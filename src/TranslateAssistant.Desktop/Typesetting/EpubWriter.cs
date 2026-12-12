using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using ProEdit.Documents;
using SkiaSharp;

namespace TranslateAssistant.Desktop.Typesetting;

// EPUB 3.3 reflowable content. Use document order and anchors rather than printer coordinates.
internal sealed class EpubWriter(ZipArchive archive, Document document)
{
    private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Epub = "http://www.idpf.org/2007/ops";
    private readonly XElement manifest = new(Opf + "manifest");
    private readonly XElement contents = new(Html + "ol");
    private readonly HashSet<string> notes = [];
    private int headings, pictures;

    public static void Write(Document document, string title, string path)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        new EpubWriter(zip, document).Build(title);
    }

    private void Build(string title)
    {
        using (var mime = archive.CreateEntry("mimetype", CompressionLevel.NoCompression).Open())
            mime.Write("application/epub+zip"u8);
        XNamespace container = "urn:oasis:names:tc:opendocument:xmlns:container";
        Xml("META-INF/container.xml", new XElement(container + "container", new XAttribute("version", "1.0"),
            new XElement(container + "rootfiles", new XElement(container + "rootfile",
                new XAttribute("full-path", "EPUB/package.opf"), new XAttribute("media-type", "application/oebps-package+xml")))));
        string language = document.Properties.CoreProperties.GetValueOrDefault("Language") ?? document.DefaultTextStyle.Language ?? "und";
        try { language = CultureInfo.GetCultureInfo(language).Name; }
        catch (CultureNotFoundException) { language = "und"; }
        if (string.IsNullOrWhiteSpace(language)) language = "und";
        if (string.IsNullOrWhiteSpace(title)) title = Ui.Text("未命名文档");
        var body = new XElement(Html + "body", Blocks(document.Blocks));
        foreach (var (id, note) in document.Footnotes)
            if (notes.Contains($"f{id}")) body.Add(Note($"f{id}", note.Blocks));
        foreach (var (id, note) in document.Endnotes)
            if (notes.Contains($"e{id}")) body.Add(Note($"e{id}", note.Blocks));
        if (!contents.HasElements) Link("text.xhtml", title);
        Item("text", "text.xhtml", "application/xhtml+xml");
        Item("nav", "nav.xhtml", "application/xhtml+xml").SetAttributeValue("properties", "nav");
        Page("text.xhtml", body);
        Page("nav.xhtml", new XElement(Html + "body", new XElement(Html + "nav", new XAttribute(Epub + "type", "toc"),
            new XElement(Html + "h1", title), contents)));
        var metadata = new XElement(Opf + "metadata", new XAttribute(XNamespace.Xmlns + "dc", Dc),
            new XElement(Dc + "identifier", new XAttribute("id", "book-id"), "urn:uuid:" + Guid.NewGuid()),
            new XElement(Dc + "title", title), new XElement(Dc + "language", language),
            new XElement(Opf + "meta", new XAttribute("property", "dcterms:modified"),
                DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));
        Xml("EPUB/package.opf", new XElement(Opf + "package", new XAttribute("version", "3.0"),
            new XAttribute("unique-identifier", "book-id"), metadata, manifest,
            new XElement(Opf + "spine", new XElement(Opf + "itemref", new XAttribute("idref", "text")))));

        void Page(string file, XElement content) =>
            Xml("EPUB/" + file, new XElement(Html + "html", new XAttribute(XNamespace.Xmlns + "epub", Epub),
                new XAttribute(XNamespace.Xml + "lang", language), new XAttribute("lang", language),
                new XElement(Html + "head", new XElement(Html + "title", title),
                    new XElement(Html + "style", """
                        body { line-height: 1.55; overflow-wrap: anywhere }
                        p { margin: .45em 0; white-space: pre-wrap }
                        img { max-width: 100%; height: auto; vertical-align: middle }
                        .floating { display: block; margin: .8em auto }
                        table { max-width: 100%; border-collapse: collapse }
                        td { border: 1px solid; padding: .3em }
                        aside { font-size: .9em; margin-top: 1em }
                        """)), content));
    }

    private void Xml(string path, XElement root)
    {
        using var stream = archive.CreateEntry(path).Open();
        new XDocument(root).Save(stream, SaveOptions.DisableFormatting);
    }

    private XElement Item(string id, string file, string mime)
    {
        var item = new XElement(Opf + "item", new XAttribute("id", id), new XAttribute("href", file),
            new XAttribute("media-type", mime));
        manifest.Add(item);
        return item;
    }

    private void Link(string href, string title) =>
        contents.Add(new XElement(Html + "li", new XElement(Html + "a", new XAttribute("href", href), title)));

    private XElement Note(string key, List<Block> blocks) =>
        new(Html + "aside", new XAttribute("id", key), new XAttribute(Epub + "type", "footnote"),
            new XElement(Html + "a", new XAttribute("href", "#ref" + key), key[1..]), Blocks(blocks));

    private IEnumerable<XElement> Blocks(List<Block> blocks)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            switch (blocks[i])
            {
                case ParagraphBlock { ListInfo.Kind: ListKind.Numbered or ListKind.Bullet } p:
                    var list = new XElement(Html + (p.ListInfo.Kind == ListKind.Numbered ? "ol" : "ul"));
                    if (p.ListInfo.Kind == ListKind.Numbered && p.ListInfo.StartAt > 1)
                        list.SetAttributeValue("start", p.ListInfo.StartAt);
                    do
                    {
                        list.Add(new XElement(Html + "li", Paragraph((ParagraphBlock)blocks[i])));
                        i++;
                    } while (i < blocks.Count && blocks[i] is ParagraphBlock { ListInfo: { } next } &&
                        next.Kind == p.ListInfo.Kind && next.ListId == p.ListInfo.ListId);
                    i--;
                    yield return list;
                    break;
                case ParagraphBlock p:
                    yield return Paragraph(p);
                    foreach (var shape in p.FloatingObjects.Select(f => f.Content).OfType<ShapeInline>())
                        if (shape.TextBox is { } box) yield return new XElement(Html + "div", Blocks(box.Blocks));
                    break;
                case TableBlock table when table.Rows.Count > 0:
                    yield return new XElement(Html + "table", table.Rows.Select(row =>
                        new XElement(Html + "tr", row.Cells.Select(cell => new XElement(Html + "td",
                            cell.ColumnSpan > 1 ? new XAttribute("colspan", cell.ColumnSpan) : null, Blocks(cell.Blocks))))));
                    break;
            }
        }
    }

    private XElement Paragraph(ParagraphBlock p)
    {
        var style = document.Styles.ParagraphStyles.GetValueOrDefault(p.StyleId ?? "");
        string name = (style?.Name ?? p.StyleId ?? "").Replace(" ", "").ToLowerInvariant();
        int level = name.StartsWith("heading") || name.StartsWith("标题") ? Math.Clamp(name[^1] - '0', 1, 6) :
            name is "title" or "标题" ? 1 : 0;
        var node = new XElement(Html + (level == 0 ? "p" : "h" + level));
        var align = p.Properties.Alignment ?? style?.ParagraphProperties.Alignment;
        if (align.HasValue) node.SetAttributeValue("style", "text-align:" + align.Value.ToString().ToLowerInvariant());
        var floats = new Queue<FloatingObject>(p.FloatingObjects.Where(f => f.Content is ImageInline)
            .OrderBy(f => f.Anchor.AnchorOffset ?? int.MaxValue));
        int offset = 0;
        void Text(string text, RunInline? run)
        {
            var end = offset + text.Length;
            while (floats.TryPeek(out var f) && f.Anchor.AnchorOffset is int at && at <= end)
            {
                int cut = Math.Max(0, at - offset);
                if (cut > 0) node.Add(Format(text[..cut], run));
                text = text[cut..];
                offset += cut;
                node.Add(Image((ImageInline)floats.Dequeue().Content, true));
            }
            if (text.Length > 0) node.Add(Format(text, run));
            offset = end;
        }
        if (!p.Inlines.OfType<RunInline>().Any() && !p.Inlines.OfType<RubyInline>().Any())
            Text(p.Text.Replace("\uFFFC", ""), null);
        foreach (var inline in p.Inlines)
        {
            switch (inline)
            {
                case RunInline run: Text(run.GetText(), run); break;
                case ImageInline image: node.Add(Image(image, false)); break;
                case RubyInline ruby: node.Add(new XElement(Html + "ruby", ruby.BaseText, new XElement(Html + "rt", ruby.RubyText))); break;
                case FootnoteReferenceInline fn when document.Footnotes.ContainsKey(fn.Id): Reference("f" + fn.Id); break;
                case EndnoteReferenceInline en when document.Endnotes.ContainsKey(en.Id): Reference("e" + en.Id); break;
            }
        }
        while (floats.TryDequeue(out var f)) node.Add(Image((ImageInline)f.Content, true));
        if (level != 0 && !string.IsNullOrWhiteSpace(node.Value))
        {
            string id = "section" + ++headings;
            node.SetAttributeValue("id", id);
            Link("text.xhtml#" + id, node.Value);
        }
        return node;

        void Reference(string id)
        {
            var link = new XElement(Html + "a", new XAttribute("href", "#" + id),
                new XAttribute(Epub + "type", "noteref"), id[1..]);
            if (notes.Add(id)) link.SetAttributeValue("id", "ref" + id);
            node.Add(new XElement(Html + "sup", link));
        }
    }

    private static XNode Format(string text, RunInline? run)
    {
        XNode content = new XText(text.Replace("\f", "").Replace('\v', '\n'));
        var style = run?.Style;
        if (style?.FontWeight == DocFontWeight.Bold) content = new XElement(Html + "strong", content);
        if (style?.FontStyle == DocFontStyle.Italic) content = new XElement(Html + "em", content);
        if (style?.Underline == true) content = new XElement(Html + "u", content);
        if (style?.Strikethrough == true) content = new XElement(Html + "s", content);
        if (style?.VerticalPosition == DocVerticalPosition.Superscript) content = new XElement(Html + "sup", content);
        if (style?.VerticalPosition == DocVerticalPosition.Subscript) content = new XElement(Html + "sub", content);
        if (Uri.TryCreate(run?.Hyperlink?.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto")
            content = new XElement(Html + "a", new XAttribute("href", uri.AbsoluteUri), content);
        return content;
    }

    private XElement Image(ImageInline image, bool floating)
    {
        byte[] bytes = image.Data;
        string extension = image.ContentType.ToLowerInvariant() switch
        {
            "image/png" => "png", "image/jpeg" => "jpg", "image/gif" => "gif", _ => ""
        };
        if (extension.Length == 0)
        {
            using var bitmap = SKBitmap.Decode(bytes) ?? throw new InvalidDataException(Ui.Text("无法转换文档图片。"));
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            bytes = encoded.ToArray();
            extension = "png";
        }
        string id = "img" + ++pictures;
        var file = $"images/{id}.{extension}";
        Item(id, file, extension == "jpg" ? "image/jpeg" : "image/" + extension);
        using var stream = archive.CreateEntry("EPUB/" + file, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
        return new XElement(Html + "img", new XAttribute("src", file), new XAttribute("alt", ""),
            floating ? new XAttribute("class", "floating") : null);
    }
}
