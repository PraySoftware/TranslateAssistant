using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public class SentenceOutlineTests
{
    [Fact]
    public void SplitsSameLineSentencesWithoutWordGeometryInReadingOrder()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("A later sentence.", .1, .5, .6), Line("One ends. Two starts.", .1, .2, .6))
        });

        Assert.Equal(["One ends.", "Two starts.", "A later sentence."], outline.GetPage(0).Select(entry => entry.Text));
        Assert.Equal("One ends.", outline.Find(0, new PagePoint(.2, .21))!.Text);
        Assert.Equal("Two starts.", outline.Find(0, new PagePoint(.6, .21))!.Text);
        Assert.Null(outline.Find(0, new PagePoint(.2, .35)));
    }

    [Fact]
    public void ReadsEachColumnBeforeMovingToTheNextColumn()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(
                Line("The next right sentence.", .55, .34, .30),
                Line("The next left sentence.", .1, .35, .34),
                Line("The first right sentence.", .55, .20, .32),
                Line("The first left sentence.", .1, .21, .32),
                Line("A title over both columns.", .1, .08, .75))
        });

        Assert.Equal([
            "A title over both columns.", "The first left sentence.", "The next left sentence.",
            "The first right sentence.", "The next right sentence."
        ], outline.GetPage(0).Select(entry => entry.Text));
    }

    [Fact]
    public void SplitsMixedLanguageTextAtSentenceEndAndKeepsTitlesWithTheName()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("Dr. Smith arrived.下一句。", .1, .2, .64))
        });

        Assert.Equal(["Dr. Smith arrived.", "下一句。"], outline.GetPage(0).Select(entry => entry.Text));
    }

    [Fact]
    public void UsesRecognizedWordPositionsForSameLineHits()
    {
        OcrLine line = Line("One ends. Two starts.", .1, .2, .65) with
        {
            Words = [new("One", Line("", .1, .2, .15).Region), new("ends", Line("", .29, .2, .20).Region),
                new("Two", Line("", .53, .2, .07).Region), new("starts", Line("", .62, .2, .13).Region)]
        };
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr> { [0] = Page(line) });

        Assert.Equal("One ends.", outline.Find(0, new PagePoint(.46, .21))!.Text);
        Assert.Equal("Two starts.", outline.Find(0, new PagePoint(.55, .21))!.Text);
    }

    [Fact]
    public void BothPagesSelectTheEntryOnThePageWhereTheSentenceStarted()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [4] = Page(Line("into the next page. Here is another sentence.", .1, .12, .73)),
            [3] = Page(Line("An earlier sentence.", .1, .50, .65), Line("The last sentence runs", .1, .89, .68))
        });

        SentenceOutlineEntry continued = outline.GetPage(3)[1];
        Assert.Equal(3, continued.Page);
        Assert.Equal("The last sentence runs into the next page.", continued.Text);
        Assert.Equal([3, 4], continued.Locations.Select(location => location.Page));
        Assert.Same(continued, outline.Find(3, new PagePoint(.2, .9)));
        Assert.Same(continued, outline.Find(4, new PagePoint(.2, .13)));
        var next = Assert.Single(outline.GetPage(4));
        Assert.Equal("Here is another sentence.", next.Text);
        Assert.Same(next, outline.Find(4, new PagePoint(.7, .13)));
        Assert.Equal(["An earlier sentence.", continued.Text, next.Text], outline.Entries.Select(entry => entry.Text));
    }

    [Fact]
    public void ChineseContinuationUsesTheSameEntryAcrossConsecutivePages()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("这是一个跨页的", .1, .88, .65)),
            [1] = Page(Line("中文句子。另一个句子。", .1, .14, .59))
        });

        var first = Assert.Single(outline.GetPage(0));
        Assert.Equal("这是一个跨页的中文句子。", first.Text);
        Assert.Same(first, outline.Find(1, new PagePoint(.2, .15)));
        Assert.Equal("另一个句子。", Assert.Single(outline.GetPage(1)).Text);
    }

    [Fact]
    public void ContinuationCanMoveFromTheLastColumnToTheFirstColumnOfTheNextPage()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("An earlier sentence.", .1, .2, .32), Line("Another nearby sentence.", .55, .2, .34),
                Line("This sentence keeps going", .55, .88, .34)),
            [1] = Page(Line("after a turn of the page.", .1, .14, .32), Line("A different sentence.", .55, .14, .34))
        });

        var continued = outline.GetPage(0)[^1];
        Assert.Equal("This sentence keeps going after a turn of the page.", continued.Text);
        Assert.Same(continued, outline.Find(1, new PagePoint(.2, .15)));
        Assert.Equal("A different sentence.", Assert.Single(outline.GetPage(1)).Text);
    }

    [Fact]
    public void ContinuationAcrossThreePagesRetainsTheFirstPageAsOwner()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("This sentence spills", .1, .88, .65)),
            [1] = Page([.. Enumerable.Range(0, 21).Select(row => Line("and it keeps going", .1, .12 + row * .039, .62))]),
            [2] = Page(Line("finally in view.", .1, .14, .59))
        });

        var first = Assert.Single(outline.GetPage(0));
        Assert.Equal([0, 1, 2], first.Locations.Select(location => location.Page));
        Assert.Same(first, outline.Find(1, new PagePoint(.2, .13)));
        Assert.Same(first, outline.Find(2, new PagePoint(.2, .15)));
        Assert.Empty(outline.GetPage(1));
        Assert.Empty(outline.GetPage(2));
    }

    [Fact]
    public void DoesNotJoinAcrossAMissingPage()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [1] = Page(Line("The sentence could continue", .1, .88, .65)),
            [3] = Page(Line("but was not recognized here.", .1, .14, .59))
        });

        Assert.Equal("The sentence could continue", Assert.Single(outline.GetPage(1)).Text);
        Assert.Empty(outline.GetPage(2));
        Assert.Null(outline.Find(2, new PagePoint(.2, .15)));
        Assert.Equal("but was not recognized here.", Assert.Single(outline.GetPage(3)).Text);
    }

    [Fact]
    public void JoinsBodyAcrossPagesWithRepeatedHeadersAndPageNumbers()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("Annual report", .1, .04, .25), Line("The sentence runs", .1, .86, .65),
                Line("1", .49, .95, .02)),
            [1] = Page(Line("Annual report", .1, .04, .25), Line("over the page break.", .1, .16, .58),
                Line("2", .49, .95, .02))
        });

        Assert.Equal(["Annual report", "The sentence runs over the page break."],
            outline.GetPage(0).Select(entry => entry.Text));
        Assert.Equal(["Annual report"], outline.GetPage(1).Select(entry => entry.Text));
        Assert.Same(outline.GetPage(0)[1], outline.Find(1, new PagePoint(.2, .17)));
    }

    [Fact]
    public void ASectionHeadingDoesNotBecomePartOfTheNextSentence()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("SOURCE MATERIAL", .1, .18, .31), Line("Each record names its source.", .1, .209, .61))
        });
        Assert.Equal(["SOURCE MATERIAL", "Each record names its source."], outline.GetPage(0).Select(entry => entry.Text));
    }

    [Fact]
    public void IgnoresAFragmentEndingFarFromThePageBoundary()
    {
        var outline = SentenceOutline.Create(new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("Unfinished note", .1, .29, .45)),
            [1] = Page(Line("a separate item.", .1, .12, .45))
        });

        Assert.Equal("Unfinished note", Assert.Single(outline.GetPage(0)).Text);
        Assert.Equal("a separate item.", Assert.Single(outline.GetPage(1)).Text);
    }

    [Fact]
    public void KeepsTheStartIdWhenAContinuationAppearsOrRecognizedTextChanges()
    {
        var pages = new Dictionary<int, PageOcr>
        {
            [0] = Page(Line("First sentence. The last senfence runs", .1, .88, .72))
        };
        string id = SentenceOutline.Create(pages).GetPage(0)[1].Id;

        pages[0] = Page(Line("First sentence. The last sentence runs", .1, .88, .72));
        pages[1] = Page(Line("across the page break.", .1, .12, .67));
        var outline = SentenceOutline.Create(pages);

        Assert.Equal(id, outline.GetPage(0)[1].Id);
        Assert.NotEqual(outline.GetPage(0)[0].Id, id);
    }

    private static PageOcr Page(params OcrLine[] lines) => new(lines, []);

    private static OcrLine Line(string text, double x, double y, double width) =>
        new(text, PageQuad.FromRect(new PageRect(x, y, width, .021)), .98, []);
}
