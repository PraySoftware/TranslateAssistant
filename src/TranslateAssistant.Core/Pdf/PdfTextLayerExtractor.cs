using System.Text;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Core.Pdf;

/// <summary>
/// 把 PDF 原生文字层的字符框整理为 <see cref="PageOcr"/>：先判断文字层是否可用，
/// 再按视觉行、分栏、词边界重建识别结果，使后续句段划分与 OCR 结果走同一条路径。
/// </summary>
public static class PdfTextLayerExtractor
{
    private const int MinimumCharacterCount = 3;
    private const double MaximumInvalidRatio = .25;
    private const double WordGapHeightRatio = .22;
    private const double ColumnGapHeightRatio = 2.6;
    private const double MinimumColumnGap = .06;
    private const double MinimumGutter = .02;
    private const double WideGutter = .05;
    private const int MaximumColumnDepth = 4;

    // 中英文标点前后的空格规则：右侧紧跟这些字符时不插入空格。
    private const string NoSpaceBefore = ",.;:!?%‰°)]}»”’，。、；：？！）］｝」』】〉》…";
    private const string NoSpaceAfter = "([{«“‘（［｛「『【〈《";

    public static PdfTextLayerAssessment Assess(IReadOnlyList<PdfCharacterBox> characters)
    {
        int count = 0, garbled = 0, unplaced = 0;
        foreach (PdfCharacterBox box in characters)
        {
            Rune rune = box.Character;
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
                continue;
            count++;
            if (IsGarbled(rune))
                garbled++;
            else if (box.Bounds.Width <= 0 || box.Bounds.Height <= 0)
                unplaced++;
        }

        // 个别字形没有字符框（空格、连字、零宽标记）是正常的，只有整体缺位才说明文字层不可定位。
        int invalid = garbled + (unplaced * 2 > count ? unplaced : 0);
        double ratio = count == 0 ? 1.0 : (double)invalid / count;
        bool usable = count >= MinimumCharacterCount && ratio <= MaximumInvalidRatio;
        string? reason = null;
        if (count == 0)
            reason = "页面没有可提取的原生文字层";
        else if (!usable && ratio > MaximumInvalidRatio)
            reason = garbled > 0 ? "文字层包含大量乱码或私用区字符，建议改用 OCR" : "文字层字符缺少有效的页面位置，建议改用 OCR";
        else if (!usable)
            reason = "文字层可见字符过少，建议改用 OCR";
        return new PdfTextLayerAssessment(usable, count, ratio, reason);
    }

    public static PdfTextLayerExtraction Extract(IReadOnlyList<PdfCharacterBox> characters)
    {
        PdfTextLayerAssessment assessment = Assess(characters);
        if (!assessment.HasUsableText)
            return new PdfTextLayerExtraction(PageOcr.Empty, assessment);

        var glyphs = new List<Glyph>();
        bool pendingSpace = false;
        foreach (PdfCharacterBox box in characters)
        {
            if (Rune.IsWhiteSpace(box.Character))
            {
                // 显式空格是最可靠的词边界，即使它的字符框宽度为零也值得保留。
                pendingSpace = true;
                continue;
            }
            if (Rune.IsControl(box.Character) || box.Bounds.Width <= 0 || box.Bounds.Height <= 0)
                continue;

            PageRect bounds = box.Bounds.Intersect(PageRect.FullPage);
            if (bounds.Width <= 0 || bounds.Height <= 0)
                continue;
            glyphs.Add(new Glyph(box.Character, bounds, pendingSpace, glyphs.Count));
            pendingSpace = false;
        }
        if (glyphs.Count == 0)
            return new PdfTextLayerExtraction(PageOcr.Empty, assessment with
            {
                HasUsableText = false,
                InvalidRatio = 1.0,
                Reason = "文字层字符不在页面可见区域内，建议改用 OCR"
            });

        double medianHeight = Median([.. glyphs.Select(glyph => glyph.Bounds.Height)]);
        var lines = new List<OcrLine>();
        foreach (Band band in Cluster(glyphs))
            foreach (List<Glyph> segment in SplitAtGutter(band, medianHeight))
                if (BuildLine(segment, medianHeight) is { } line)
                    lines.Add(line);
        return new PdfTextLayerExtraction(new PageOcr([.. Order(lines, medianHeight, 0)], []), assessment);
    }

    private static bool IsGarbled(Rune rune) => rune.Value is '\ufffd'
        or >= 0xe000 and <= 0xf8ff
        or >= 0xf0000 and <= 0xffffd
        or >= 0x100000 and <= 0x10fffd;

    private static bool IsCjk(Rune rune) => rune.Value is >= 0x1100 and <= 0x11ff
        or >= 0x2e80 and <= 0x303f
        or >= 0x3040 and <= 0x30ff
        or >= 0x3130 and <= 0x318f
        or >= 0x3400 and <= 0x4dbf
        or >= 0x4e00 and <= 0x9fff
        or >= 0xa960 and <= 0xa97f
        or >= 0xac00 and <= 0xd7af
        or >= 0xf900 and <= 0xfaff
        or >= 0xfe30 and <= 0xfe4f
        or >= 0xff00 and <= 0xffef
        or >= 0x20000 and <= 0x3ffff;

    private static List<Band> Cluster(IEnumerable<Glyph> glyphs)
    {
        var bands = new List<Band>();
        foreach (Glyph glyph in glyphs.OrderBy(glyph => glyph.Bounds.Y).ThenBy(glyph => glyph.Bounds.X)
            .ThenBy(glyph => glyph.Order))
        {
            Band? best = null;
            double distance = double.MaxValue;
            foreach (Band band in bands)
            {
                if (band.Accepts(glyph, out double current) && current < distance)
                {
                    best = band;
                    distance = current;
                }
            }
            if (best is null)
                bands.Add(new Band(glyph));
            else
                best.Add(glyph);
        }
        return bands;
    }

    private static List<List<Glyph>> SplitAtGutter(Band band, double medianHeight)
    {
        double gutter = Math.Max(ColumnGapHeightRatio * medianHeight, MinimumColumnGap);
        var segments = new List<List<Glyph>>();
        foreach (Glyph glyph in band.Glyphs.OrderBy(glyph => glyph.Bounds.X).ThenBy(glyph => glyph.Order))
        {
            if (segments.Count == 0 || glyph.Bounds.X - segments[^1][^1].Bounds.Right > gutter)
                segments.Add([glyph]);
            else
                segments[^1].Add(glyph);
        }
        return segments;
    }

    private static OcrLine? BuildLine(List<Glyph> segment, double medianHeight)
    {
        (string text, OcrWord[] words) = ReadSegment(segment, medianHeight);
        if (text.Length == 0)
            return null;
        return new OcrLine(text, PageQuad.FromRect(Enclose(segment, 0, segment.Count)), Score: 1.0, Words: words);
    }

    private static (string Text, OcrWord[] Words) ReadSegment(List<Glyph> segment, double medianHeight)
    {
        double gap = WordGapHeightRatio * medianHeight;
        var words = new List<OcrWord>();
        var text = new StringBuilder(segment.Count);
        Rune? previousLast = null;
        int index = 0;
        while (index < segment.Count)
        {
            int start = index;
            bool cjk = IsCjk(segment[start].Character);
            index++;
            if (cjk)
            {
                // CJK 连写不插空格，整段连续字形属于同一个词块。
                while (index < segment.Count && IsCjk(segment[index].Character))
                    index++;
            }
            else
            {
                while (index < segment.Count && !IsCjk(segment[index].Character) &&
                    !segment[index].SpaceBefore && segment[index].Bounds.X - segment[index - 1].Bounds.Right <= gap)
                    index++;
            }

            string token = GlyphText(segment, start, index - start);
            PageRect bounds = Enclose(segment, start, index - start);
            if (previousLast is { } last && !(IsCjk(last) && cjk))
            {
                bool separated = segment[start].SpaceBefore || bounds.X - words[^1].Region.Bounds.Right > gap;
                if (separated && NeedsSpace(last, segment[start].Character))
                    text.Append(' ');
            }
            text.Append(token);
            words.Add(new OcrWord(token, PageQuad.FromRect(bounds)));
            previousLast = segment[index - 1].Character;
        }
        return (text.ToString(), [.. words]);
    }

    private static bool NeedsSpace(Rune previous, Rune next)
    {
        if (Rune.IsWhiteSpace(previous) || Rune.IsWhiteSpace(next))
            return false;
        if (next.Value <= char.MaxValue && NoSpaceBefore.Contains((char)next.Value))
            return false;
        return previous.Value > char.MaxValue || !NoSpaceAfter.Contains((char)previous.Value);
    }

    private static OcrLine[] Order(IReadOnlyList<OcrLine> lines, double medianHeight, int depth)
    {
        OcrLine[] stacked = [.. lines.OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X)];
        if (lines.Count < 2 || depth >= MaximumColumnDepth)
            return stacked;

        double gutter = Math.Max(MinimumGutter, medianHeight * .5);
        OcrLine[] byLeft = [.. lines.OrderBy(line => line.Region.Bounds.X)];
        double right = byLeft[0].Region.Bounds.Right;
        for (int index = 1; index < byLeft.Length; index++)
        {
            PageRect bounds = byLeft[index].Region.Bounds;
            double gap = bounds.X - right;
            OcrLine[] left = byLeft[..index];
            OcrLine[] column = byLeft[index..];
            if (gap >= gutter && (gap >= WideGutter || (left.Length >= 2 && column.Length >= 2)) && Overlaps(left, column))
                return [.. Order(left, medianHeight, depth + 1), .. Order(column, medianHeight, depth + 1)];
            right = Math.Max(right, bounds.Right);
        }

        // 通栏标题会盖住分栏间隙，先读标题再分别读两侧。
        double width = byLeft[^1].Region.Bounds.Right - byLeft[0].Region.Bounds.X;
        foreach (OcrLine heading in byLeft.Where(line => line.Region.Bounds.Width >= width * .80))
        {
            PageRect bounds = heading.Region.Bounds;
            OcrLine[] above = [.. lines.Where(line => line.Region.Bounds.Bottom <= bounds.Y)];
            OcrLine[] below = [.. lines.Where(line => line.Region.Bounds.Y >= bounds.Bottom)];
            if (above.Length + below.Length == lines.Count - 1)
                return [.. Order(above, medianHeight, depth + 1), heading, .. Order(below, medianHeight, depth + 1)];
        }
        return stacked;
    }

    private static bool Overlaps(IReadOnlyList<OcrLine> left, IReadOnlyList<OcrLine> right) =>
        left.Min(line => line.Region.Bounds.Y) <= right.Max(line => line.Region.Bounds.Bottom) &&
        right.Min(line => line.Region.Bounds.Y) <= left.Max(line => line.Region.Bounds.Bottom);

    private static string GlyphText(IReadOnlyList<Glyph> glyphs, int start, int count)
    {
        var text = new StringBuilder(count);
        for (int index = start; index < start + count; index++)
            text.Append(glyphs[index].Character.ToString());
        return text.ToString();
    }

    private static PageRect Enclose(IReadOnlyList<Glyph> glyphs, int start, int count)
    {
        PageRect first = glyphs[start].Bounds;
        double left = first.X, top = first.Y, right = first.Right, bottom = first.Bottom;
        for (int index = start + 1; index < start + count; index++)
        {
            PageRect bounds = glyphs[index].Bounds;
            left = Math.Min(left, bounds.X);
            top = Math.Min(top, bounds.Y);
            right = Math.Max(right, bounds.Right);
            bottom = Math.Max(bottom, bounds.Bottom);
        }
        return new PageRect(left, top, right - left, bottom - top);
    }

    private static double Median(double[] values)
    {
        if (values.Length == 0)
            return 0;
        Array.Sort(values);
        int middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private readonly record struct Glyph(Rune Character, PageRect Bounds, bool SpaceBefore, int Order);

    private sealed class Band(Glyph glyph)
    {
        public List<Glyph> Glyphs { get; } = [glyph];
        public double Top { get; private set; } = glyph.Bounds.Y;
        public double Bottom { get; private set; } = glyph.Bounds.Bottom;
        public double Height { get; private set; } = glyph.Bounds.Height;

        public bool Accepts(Glyph candidate, out double distance)
        {
            double minimum = Math.Min(Height, candidate.Bounds.Height);
            distance = Math.Abs(candidate.Bounds.Y + candidate.Bounds.Height / 2 - (Top + Bottom) / 2);
            if (minimum <= 0)
                return false;
            return distance <= .55 * minimum ||
                Math.Min(Bottom, candidate.Bounds.Bottom) - Math.Max(Top, candidate.Bounds.Y) >= .5 * minimum;
        }

        public void Add(Glyph glyph)
        {
            Height = (Height * Glyphs.Count + glyph.Bounds.Height) / (Glyphs.Count + 1);
            Top = Math.Min(Top, glyph.Bounds.Y);
            Bottom = Math.Max(Bottom, glyph.Bounds.Bottom);
            Glyphs.Add(glyph);
        }
    }
}
