using System.Text;

namespace TranslateAssistant.Core.Ocr;

internal static class OcrLineLayout
{
    public static IEnumerable<List<OcrLine>> GroupBlocks(IEnumerable<OcrLine> lines)
    {
        var blocks = new List<List<OcrLine>>();
        foreach (OcrLine line in lines.OrderBy(line => line.Region.Bounds.Y).ThenBy(line => line.Region.Bounds.X))
        {
            List<OcrLine>? block = blocks.Where(block => CanFollow(block[^1], line))
                .MinBy(block => Math.Abs(block[^1].Region.Bounds.X - line.Region.Bounds.X));
            if (block is null)
                blocks.Add([line]);
            else
                block.Add(line);
        }
        return blocks;
    }

    private static bool CanFollow(OcrLine previous, OcrLine next)
    {
        PageRect a = previous.Region.Bounds;
        PageRect b = next.Region.Bounds;
        double height = Math.Max(a.Height, b.Height);
        double verticalGap = b.Y - a.Bottom;
        double sharedWidth = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        return b.Y - a.Y >= height * .55 && verticalGap <= height * 1.1 &&
            sharedWidth >= Math.Min(a.Width, b.Width) * .60 && Math.Abs(a.X - b.X) <= .065 &&
            !(char.IsUpper(next.Text.TrimStart()[0]) && IsCapitalHeading(previous.Text));
    }

    private static bool IsCapitalHeading(string text) => text.Length <= 74 &&
        text.Count(char.IsUpper) >= 2 && text.All(character => !char.IsLetter(character) || char.IsUpper(character));

    public static IEnumerable<OcrLine> JoinRowFragments(IEnumerable<OcrLine> lines)
    {
        foreach (List<OcrLine> row in RowGroups(lines))
        {
            var contiguous = new List<OcrLine>();
            foreach (OcrLine line in row.OrderBy(line => line.Region.Bounds.X))
            {
                if (contiguous.Count != 0 && !Adjacent(contiguous[^1].Region.Bounds, line.Region.Bounds))
                {
                    yield return Merge(contiguous);
                    contiguous.Clear();
                }
                contiguous.Add(line);
            }
            yield return Merge(contiguous);
        }
    }

    public static IEnumerable<OcrLine> OrderRowFragments(IEnumerable<OcrLine> lines) =>
        RowGroups(lines).SelectMany(row => row.OrderBy(line => line.Region.Bounds.X));

    private static List<List<OcrLine>> RowGroups(IEnumerable<OcrLine> lines)
    {
        var rows = new List<List<OcrLine>>();
        foreach (OcrLine line in lines.OrderBy(line => line.Region.Bounds.Y))
        {
            PageRect bounds = line.Region.Bounds;
            List<OcrLine>? row = rows.LastOrDefault(group => SameRow(group[0].Region.Bounds, bounds));
            if (row is null)
                rows.Add([line]);
            else
                row.Add(line);
        }
        return rows;
    }

    private static bool SameRow(PageRect a, PageRect b) =>
        Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) >= Math.Min(a.Height, b.Height) * .55 &&
        Math.Abs(a.Y + a.Height / 2 - b.Y - b.Height / 2) <= Math.Max(a.Height, b.Height) * .52;

    private static bool Adjacent(PageRect a, PageRect b)
    {
        double gap = b.X - a.Right;
        return gap >= -Math.Min(a.Width, b.Width) * .32 && gap <= Math.Clamp(Math.Max(a.Height, b.Height) * 1.25, .005, .025);
    }

    private static OcrLine Merge(List<OcrLine> fragments)
    {
        if (fragments.Count == 1)
            return fragments[0];

        var text = new StringBuilder();
        var words = new List<OcrWord>();
        foreach (OcrLine fragment in fragments)
        {
            AppendText(text, fragment.Text.Trim());
            if (fragment.Words.Length == 0)
                words.Add(new OcrWord(fragment.Text, fragment.Region));
            else
                words.AddRange(fragment.Words);
        }
        var boxes = fragments.Select(line => line.Region.Bounds).ToArray();
        PageRect union = PageRect.Between(new(boxes.Min(box => box.X), boxes.Min(box => box.Y)),
            new(boxes.Max(box => box.Right), boxes.Max(box => box.Bottom)));
        return new OcrLine(text.ToString(), PageQuad.FromRect(union), fragments.Min(line => line.Score), [.. words], fragments[0].IsManual)
        {
            Engine = fragments[0].Engine,
            SelectionId = fragments[0].SelectionId
        };
    }

    public static void AppendText(StringBuilder destination, string text)
    {
        if (destination.Length != 0 && !IsCjk(destination[^1]) && !IsCjk(text[0]) && !"，。！？；：、,.?!".Contains(text[0]))
            destination.Append(' ');
        destination.Append(text);
    }

    public static bool IsCjk(char value) => value is >= '\u2e80' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
}
