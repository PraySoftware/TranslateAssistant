using ProEdit.Documents;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Desktop.Typesetting;

internal static class WordTemplateBuilder
{
    public const float Mm = 96f / 25.4f;
    private const float Point = 96f / 72f;
    internal static readonly Lazy<string[]> Fonts = new(() =>
        SkiaSharp.SKFontManager.Default.FontFamilies.Order(StringComparer.CurrentCultureIgnoreCase).ToArray());

    public static Document Create(Document blank, WordTemplate? template)
    {
        var doc = DocumentClone.Clone(blank);
        if (template is not { } t) return doc;
        if (!t.IsValid()) throw new InvalidDataException(Ui.Text("请检查页边距和分栏宽度。"));
        var section = doc.SectionProperties;
        // DocumentClone separates the first section from the main page settings.
        // DOCX writes the section, while the editor also consults SectionProperties.
        doc.Sections[0] = new DocumentSection(section, doc.Header, doc.Footer, doc.FirstHeader,
            doc.FirstFooter, doc.EvenHeader, doc.EvenFooter);
        var (w, h) = t.Dimensions();
        section.PageWidth = w * Mm;
        section.PageHeight = h * Mm;
        section.Orientation = t.Landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        section.MarginLeft = t.Left * Mm;
        section.MarginRight = t.Right * Mm;
        section.MarginTop = t.Top * Mm;
        section.MarginBottom = t.Bottom * Mm;
        section.Gutter = t.Gutter * Mm;
        doc.GutterAtTop = t.Binding == 1;
        doc.MirrorMargins = t.Binding == 2;
        section.ColumnCount = t.Columns;
        section.ColumnGap = t.Gap * Mm;
        section.ColumnEqualWidth = true;
        section.ColumnWidths.Clear();
        section.ColumnGaps.Clear();

        string? Resolve(string family)
        {
            if (string.IsNullOrWhiteSpace(family)) return null;
            return Fonts.Value.FirstOrDefault(f => f.Equals(family, StringComparison.OrdinalIgnoreCase))
                ?? (string.IsNullOrWhiteSpace(t.Fallback) ? family : t.Fallback);
        }
        var language = t.Language switch { 1 => "ja-JP", 2 => "ko-KR", 3 => "en-US", _ => "zh-CN" };
        doc.Properties.CoreProperties["Language"] = language;
        var east = Resolve(t.Language switch { 1 => t.Japanese, 2 => t.Korean, _ => t.Chinese });
        var latin = Resolve(t.Latin);
        var text = doc.DefaultTextStyle;
        text.FontSize = t.Size * Point;
        text.Language = language;
        text.LanguageEastAsia = t.Language == 3 ? "zh-CN" : language;
        if (latin != null)
        {
            text.FontFamily = text.FontFamilyAscii = text.FontFamilyHighAnsi = latin;
            text.ThemeFontAscii = text.ThemeFontHighAnsi = null;
            doc.Fonts.Theme.Set(DocThemeFont.MinorAscii, latin);
            doc.Fonts.Theme.Set(DocThemeFont.MinorHighAnsi, latin);
        }
        if (east != null)
        {
            text.FontFamilyEastAsia = east;
            text.ThemeFontEastAsia = null;
            doc.Fonts.Theme.Set(DocThemeFont.MinorEastAsia, east);
        }
        SetParagraph(doc.DefaultParagraphStyleProperties);
        var styleId = doc.Styles.DefaultParagraphStyleId ?? "Normal";
        if (!doc.Styles.ParagraphStyles.TryGetValue(styleId, out var normal))
            doc.Styles.ParagraphStyles[styleId] = normal = new ParagraphStyleDefinition(styleId) { Name = "Normal" };
        doc.Styles.DefaultParagraphStyleId = styleId;
        SetParagraph(normal.ParagraphProperties);
        var run = normal.RunProperties;
        run.FontSize = text.FontSize;
        run.Language = text.Language;
        run.LanguageEastAsia = text.LanguageEastAsia;
        if (latin != null)
        {
            run.FontFamily = run.FontFamilyAscii = run.FontFamilyHighAnsi = latin;
            run.ThemeFontAscii = run.ThemeFontHighAnsi = null;
        }
        if (east != null)
        {
            run.FontFamilyEastAsia = east;
            run.ThemeFontEastAsia = null;
        }
        foreach (var p in doc.Blocks.OfType<ParagraphBlock>()) p.StyleId = styleId;
        return doc;

        void SetParagraph(ParagraphStyleProperties p)
        {
            p.Alignment = (ParagraphAlignment)t.Alignment;
            p.FirstLineIndent = t.Indent * Point;
            p.SpacingBefore = t.Before * Point;
            p.SpacingAfter = t.After * Point;
            p.LineSpacingRule = DocLineSpacingRule.Auto;
            p.LineSpacing = (int)Math.Round(t.Leading * 240);
        }
    }
}
