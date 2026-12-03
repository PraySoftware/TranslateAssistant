using System.Globalization;
using System.Text;

namespace TranslateAssistant.Core.Ocr;

public enum OcrAgreement { Unchecked, Match, Different }

public sealed record OcrComparison(OcrAgreement Agreement, string PaddleText, string SuryaText)
{
    public static OcrComparison Compare(SentenceOutlineEntry entry, IReadOnlyDictionary<int, PageOcr> pages)
    {
        var paddle = new StringBuilder();
        var surya = new StringBuilder();
        bool covered = entry.Locations.Count > 0;
        foreach (SentenceLocation location in entry.Locations)
        {
            if (!pages.TryGetValue(location.Page, out PageOcr? page))
            {
                covered = false;
                continue;
            }

            PageRect[] regions = location.Regions.Select(quad => quad.Bounds).ToArray();
            string fromPaddle = Read(page.PaddleLines(), regions);
            if (fromPaddle.Length != 0)
                OcrLineLayout.AppendText(paddle, fromPaddle);
            if (page.Surya is null || (page.SuryaCoverage is { } coverage && regions.Any(region =>
                !coverage.Any(area => area.Intersect(region).Area >= region.Area * .84))))
            {
                covered = false;
                continue;
            }

            string fromSurya = Read(page.Surya, regions);
            if (fromSurya.Length != 0)
                OcrLineLayout.AppendText(surya, fromSurya);
        }

        string paddleText = paddle.ToString();
        string suryaText = surya.ToString();
        OcrAgreement agreement = !covered ? OcrAgreement.Unchecked :
            Normalize(paddleText) == Normalize(suryaText) ? OcrAgreement.Match : OcrAgreement.Different;
        return new OcrComparison(agreement, paddleText, suryaText);
    }

    internal static bool IntersectsText(PageRect first, PageRect second)
    {
        PageRect shared = first.Intersect(second);
        return shared.Height > Math.Min(first.Height, second.Height) * .36 &&
            shared.Width > Math.Min(first.Width, second.Width) * .19;
    }

    internal static IEnumerable<OcrLine> UnmatchedFragments(OcrLine alternate, PageRect[] primary)
    {
        PageRect line = alternate.Region.Bounds;
        if (!primary.Any(bounds => IntersectsText(line, bounds)))
        {
            yield return alternate;
            yield break;
        }

        var words = SentenceMap.RegionsForWords(alternate.Text, alternate.Words);
        int from = 0;
        for (int index = 0; index <= words.Length; index++)
        {
            if (index < words.Length && !primary.Any(bounds => CoversWord(bounds, words[index].Region.Bounds)))
                continue;
            if (index > from)
            {
                var fragment = words[from..index];
                var boxes = fragment.Select(word => word.Region.Bounds).ToArray();
                var bounds = PageRect.Between(new(boxes.Min(box => box.X), boxes.Min(box => box.Y)),
                    new(boxes.Max(box => box.Right), boxes.Max(box => box.Bottom)));
                yield return alternate with
                {
                    Text = TextBetweenWords(alternate.Text, fragment[0], fragment[^1]),
                    Region = PageQuad.FromRect(bounds),
                    Words = fragment.Select(word => new OcrWord(alternate.Text[word.Start..word.End], word.Region)).ToArray()
                };
            }
            from = index + 1;
        }

        static bool CoversWord(PageRect source, PageRect word)
        {
            PageRect shared = source.Intersect(word);
            return shared.Width >= word.Width * .53 && shared.Height > Math.Min(source.Height, word.Height) * .36;
        }
    }

    private static string Read(IReadOnlyList<OcrLine> lines, PageRect[] regions)
    {
        var fragments = new List<OcrLine>();
        foreach (OcrLine line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
                continue;
            PageRect bounds = line.Region.Bounds;
            var matches = regions.Where(region => IntersectsText(bounds, region)).ToArray();
            if (matches.Length == 0)
                continue;

            double left = Math.Max(bounds.X, matches.Min(region => region.X));
            double right = Math.Min(bounds.Right, matches.Max(region => region.Right));
            string text = right - left >= bounds.Width * .86 ? line.Text.Trim() : Slice(line, left, right);
            if (text.Length != 0)
                fragments.Add(line with { Text = text, Region = PageQuad.FromRect(new PageRect(left, bounds.Y, right - left, bounds.Height)) });
        }

        var result = new StringBuilder();
        foreach (OcrLine fragment in OcrLineLayout.JoinRowFragments(fragments).OrderBy(line => line.Region.Bounds.Y)
            .ThenBy(line => line.Region.Bounds.X))
            OcrLineLayout.AppendText(result, fragment.Text);
        return result.ToString();
    }

    private static string Slice(OcrLine line, double left, double right)
    {
        var selected = SentenceMap.RegionsForWords(line.Text, line.Words).Where(word =>
        {
            PageRect bounds = word.Region.Bounds;
            double midpoint = (bounds.X + bounds.Right) / 2;
            return midpoint >= left && midpoint <= right;
        }).ToArray();
        if (selected.Length > 0)
            return TextBetweenWords(line.Text, selected[0], selected[^1]);

        PageRect lineBounds = line.Region.Bounds;
        int[] characters = StringInfo.ParseCombiningCharacters(line.Text);
        int first = Math.Clamp((int)Math.Round((left - lineBounds.X) / lineBounds.Width * characters.Length), 0, characters.Length - 1);
        int last = Math.Clamp((int)Math.Round((right - lineBounds.X) / lineBounds.Width * characters.Length), first + 1, characters.Length);
        return line.Text[characters[first]..(last == characters.Length ? line.Text.Length : characters[last])].Trim();
    }

    private static string TextBetweenWords(string text, SentenceMap.WordSpan first, SentenceMap.WordSpan last)
    {
        int start = first.Start;
        int end = last.End;
        while (start > 0 && "(（[【{‘“「『\"".Contains(text[start - 1]))
            start--;
        while (end < text.Length && (char.IsPunctuation(text[end]) || char.IsSymbol(text[end])))
            end++;
        return text[start..end].Trim();
    }

    private static string Normalize(string text) => new(text.Normalize(NormalizationForm.FormKC)
        .Where(character => !char.IsWhiteSpace(character)).ToArray());
}
