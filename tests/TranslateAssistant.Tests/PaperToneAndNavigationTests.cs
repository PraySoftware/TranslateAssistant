using TranslateAssistant.Core;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Pdf;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;

namespace TranslateAssistant.Tests;

public sealed class PaperToneAndNavigationTests
{
    [Theory]
    [InlineData(PaperAppearance.Original, 255, 255, 255)]
    [InlineData(PaperAppearance.Sepia, 242, 231, 208)]
    [InlineData(PaperAppearance.Dimmed, 184, 180, 172)]
    [InlineData(PaperAppearance.Night, 31, 31, 31)]
    public void PaperRgbMatchesThePaperTonePalette(PaperAppearance appearance, byte r, byte g, byte b)
    {
        Assert.Equal((r, g, b), PaperToneFilter.PaperRgb(appearance));
    }

    [Fact]
    public void OriginalReturnsTheSameRasterWithoutCopying()
    {
        var source = Single(200, 150, 100, 128);
        PixelRaster result = PaperToneFilter.Apply(source, PaperAppearance.Original);

        Assert.Same(source, result);
        Assert.Same(source.Pixels, result.Pixels);

        var empty = new PixelRaster(0, 0, 0, []);
        Assert.Same(empty, PaperToneFilter.Apply(empty, PaperAppearance.Sepia));
        Assert.Same(empty, PaperToneFilter.Apply(empty, PaperAppearance.Night));
    }

    [Fact]
    public void SepiaMapsWhiteAndBlackWithoutMutatingTheSource()
    {
        var white = Single(255, 255, 255, 128);
        byte[] original = (byte[])white.Pixels.Clone();

        PixelRaster result = PaperToneFilter.Apply(white, PaperAppearance.Sepia);

        Assert.NotSame(white, result);
        Assert.NotSame(white.Pixels, result.Pixels);
        Assert.Equal(original, white.Pixels);
        (byte b, byte g, byte r, byte a) = PixelAt(result, 0, 0);
        Assert.Equal(208, b);
        Assert.Equal(231, g);
        Assert.Equal(242, r);
        Assert.Equal(128, a);

        var black = Single(0, 0, 0);
        PixelRaster dark = PaperToneFilter.Apply(black, PaperAppearance.Sepia);
        (byte db, byte dg, byte dr, byte da) = PixelAt(dark, 0, 0);
        Assert.Equal(0, db);
        Assert.Equal(0, dg);
        Assert.Equal(0, dr);
        Assert.Equal(255, da);
    }

    [Fact]
    public void DimmedLowersWhiteBrightnessWhileKeepingBlackReadable()
    {
        var white = Single(255, 255, 255, 200);
        var black = Single(0, 0, 0, 200);

        PixelRaster light = PaperToneFilter.Apply(white, PaperAppearance.Dimmed);
        (byte lb, byte lg, byte lr, byte la) = PixelAt(light, 0, 0);
        Assert.Equal(172, lb);
        Assert.Equal(180, lg);
        Assert.Equal(184, lr);
        Assert.Equal(200, la);

        PixelRaster dark = PaperToneFilter.Apply(black, PaperAppearance.Dimmed);
        (byte db, byte dg, byte dr, byte da) = PixelAt(dark, 0, 0);
        Assert.Equal(10, db);
        Assert.Equal(10, dg);
        Assert.Equal(10, dr);
        Assert.Equal(200, da);
    }

    [Fact]
    public void NightMapsWhiteToCharcoalBlackToLightGrayAndPreservesHues()
    {
        var white = Single(255, 255, 255, 128);
        byte[] original = (byte[])white.Pixels.Clone();

        PixelRaster light = PaperToneFilter.Apply(white, PaperAppearance.Night);
        Assert.Equal(original, white.Pixels);
        (byte lb, byte lg, byte lr, byte la) = PixelAt(light, 0, 0);
        Assert.NotSame(white.Pixels, light.Pixels);
        Assert.Equal(128, la);
        Assert.Equal(PaperToneFilter.PaperRgb(PaperAppearance.Night), (lr, lg, lb));

        var black = Single(0, 0, 0);
        PixelRaster dark = PaperToneFilter.Apply(black, PaperAppearance.Night);
        (byte db, byte dg, byte dr, byte da) = PixelAt(dark, 0, 0);
        Assert.InRange<byte>(dr, 200, 230);
        Assert.Equal(dr, dg);
        Assert.Equal(dr, db);
        Assert.Equal(255, da);

        (byte rb, byte rg, byte rr, _) = PixelAt(PaperToneFilter.Apply(Single(255, 0, 0), PaperAppearance.Night), 0, 0);
        Assert.True(rr > rg && rr > rb, $"red hue lost: R={rr}, G={rg}, B={rb}");

        (byte bb, byte bg, byte br, _) = PixelAt(PaperToneFilter.Apply(Single(0, 0, 255), PaperAppearance.Night), 0, 0);
        Assert.True(bb > br && bb > bg, $"blue hue lost: R={br}, G={bg}, B={bb}");

        (byte gb, byte gg, byte gr, _) = PixelAt(PaperToneFilter.Apply(Single(0, 255, 0), PaperAppearance.Night), 0, 0);
        Assert.True(gg > gr && gg > gb, $"green hue lost: R={gr}, G={gg}, B={gb}");

        (byte ob, byte og, byte or, _) = PixelAt(PaperToneFilter.Apply(Single(255, 128, 0), PaperAppearance.Night), 0, 0);
        Assert.True(or > og && og > ob, $"orange hue lost: R={or}, G={og}, B={ob}");
    }

    [Fact]
    public void NightUsesInlineImageBoundsAndHonorsThePhotoProtectionSetting()
    {
        var source = WhitePage();
        var region = new PageRect(.25, .25, .5, .5);
        SetPixel(source.Pixels, source.Stride, 40, 48, 0, 255, 0);
        SetPixel(source.Pixels, source.Stride, 56, 48, 0, 0, 0);
        byte[] original = (byte[])source.Pixels.Clone();

        var preserved = PaperToneFilter.Apply(source, PaperAppearance.Night, [region]);
        var inverted = PaperToneFilter.Apply(source, PaperAppearance.Night, [region], protectPhotos: false);

        Assert.InRange<byte>(PixelAt(preserved, 48, 48).G, 140, 254);
        var green = PixelAt(preserved, 40, 48);
        Assert.True(green.G > green.R && green.G > green.B);
        Assert.True(PixelAt(preserved, 56, 48).G < PixelAt(preserved, 48, 48).G);
        AssertNightPaper(preserved, 2, 2);
        AssertNightPaper(inverted, 48, 48);
        Assert.InRange<byte>(PixelAt(inverted, 56, 48).G, 200, 230);
        Assert.Equal(original, source.Pixels);
    }

    [Fact]
    public void NightInvertsPaperAndInkEvenWhenTheScanCoversThePage()
    {
        var source = WhitePage();
        for (int x = 24; x < 72; x++)
            SetPixel(source.Pixels, source.Stride, x, 48, 0, 0, 0);

        var result = PaperToneFilter.Apply(source, PaperAppearance.Night, [new PageRect(.02, .02, .96, .96)]);

        AssertNightPaper(result, 48, 24);
        Assert.InRange<byte>(PixelAt(result, 48, 48).G, 200, 230);
    }

    [Fact]
    public void NightDetectsPhotosInScansWithoutPdfImageBoundsUnlessDisabled()
    {
        var source = WhitePage();
        var random = new Random(42);
        for (int y = 16; y < 80; y++)
        {
            for (int x = 16; x < 80; x++)
            {
                byte value = (byte)random.Next(24, 224);
                SetPixel(source.Pixels, source.Stride, x, y, (byte)(value + 24), value, (byte)(value - 24));
            }
        }
        SetPixel(source.Pixels, source.Stride, 48, 48, 224, 224, 224);

        var preserved = PaperToneFilter.Apply(source, PaperAppearance.Night);
        var inverted = PaperToneFilter.Apply(source, PaperAppearance.Night, null, protectPhotos: false);

        AssertNightPaper(preserved, 2, 2);
        Assert.InRange<byte>(PixelAt(inverted, 48, 48).G, 30, 70);
        Assert.True(PixelAt(preserved, 48, 48).G > PixelAt(inverted, 48, 48).G + 40);
    }

    private static PixelRaster WhitePage()
    {
        var page = new PixelRaster(96, 96, 96 * 4, new byte[96 * 96 * 4]);
        Array.Fill(page.Pixels, (byte)255);
        return page;
    }

    private static void AssertNightPaper(PixelRaster page, int x, int y)
    {
        var (b, g, r, a) = PixelAt(page, x, y);
        Assert.Equal(PaperToneFilter.PaperRgb(PaperAppearance.Night), (r, g, b));
        Assert.Equal(255, a);
    }

    [Fact]
    public async Task FindNextUntranslatedSentenceSkipsConfirmedAndDeletedOnTheSamePage()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf());
        session.TryApplyOcr(0, [Line("First.", .10), Line("Second.", .25), Line("Third.", .40), Line("Fourth.", .55)],
            false, default);
        var entries = session.CreateSentenceOutline().Entries;
        Assert.Equal(4, entries.Count);

        session.ConfirmSentenceTranslation(entries[1], "译文二");
        session.SetSentenceDeleted(entries[2], true);

        SentenceOutlineEntry? next = session.FindNextUntranslatedSentence(0, entries[0].Id);
        Assert.NotNull(next);
        Assert.Equal(entries[3].Id, next.Id);

        Assert.Null(session.FindNextUntranslatedSentence(0, entries[3].Id));
    }

    [Fact]
    public async Task DraftOnlySentenceStillCountsAsUntranslated()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf());
        session.TryApplyOcr(0, [Line("First.", .20), Line("Second.", .45)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        Assert.Equal(2, entries.Count);

        session.SetTranslationDraft(entries[0], "草稿");
        SentenceOutlineEntry? next = session.FindNextUntranslatedSentence(0, null);
        Assert.NotNull(next);
        Assert.Equal(entries[0].Id, next.Id);
        Assert.Equal((0, 2), session.GetTranslationProgress());

        session.ConfirmSentenceTranslation(entries[0], "正式译文");
        session.SetTranslationDraft(entries[1], "第二句草稿");
        next = session.FindNextUntranslatedSentence(0, entries[0].Id);
        Assert.NotNull(next);
        Assert.Equal(entries[1].Id, next.Id);
        Assert.Equal((1, 2), session.GetTranslationProgress());
    }

    [Fact]
    public async Task FindNextUntranslatedSentenceAdvancesAcrossPages()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf(pageCount: 2));
        session.TryApplyOcr(0, [Line("Page one.", .20)], false, default);
        session.TryApplyOcr(1, [Line("Page two first.", .20), Line("Page two second.", .40)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        Assert.Equal(3, entries.Count);
        SentenceOutlineEntry pageOne = Assert.Single(entries, entry => entry.Page == 0);
        SentenceOutlineEntry[] pageTwo = [.. entries.Where(entry => entry.Page == 1)];
        Assert.Equal(2, pageTwo.Length);

        session.ConfirmSentenceTranslation(pageOne, "第一页译文");
        session.ConfirmSentenceTranslation(pageTwo[0], "第二页第一句译文");

        SentenceOutlineEntry? next = session.FindNextUntranslatedSentence(0, pageOne.Id);
        Assert.NotNull(next);
        Assert.Equal(1, next.Page);
        Assert.Equal(pageTwo[1].Id, next.Id);

        next = session.FindNextUntranslatedSentence(1, pageTwo[0].Id);
        Assert.NotNull(next);
        Assert.Equal(pageTwo[1].Id, next.Id);
    }

    [Fact]
    public async Task FindNextUntranslatedSentenceReturnsNullAtEndOfDocument()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf(pageCount: 2));
        session.TryApplyOcr(0, [Line("One.", .20)], false, default);
        session.TryApplyOcr(1, [Line("Two.", .20)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        Assert.Equal(2, entries.Count);

        session.ConfirmSentenceTranslation(entries[0], "一");
        session.ConfirmSentenceTranslation(entries[1], "二");

        Assert.Null(session.FindNextUntranslatedSentence(1, entries[1].Id));
        Assert.Null(session.FindNextUntranslatedSentence(0, entries[1].Id));
        Assert.Null(session.FindNextUntranslatedSentence(0, null));
        Assert.Null(session.FindNextUntranslatedSentence(0, "missing-sentence-id"));
        Assert.Equal((2, 2), session.GetTranslationProgress());
    }

    [Fact]
    public async Task GetTranslationProgressExcludesDeletedEntriesAndUnconfirmedDrafts()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf(pageCount: 2));
        session.TryApplyOcr(0, [Line("Alpha.", .20), Line("Beta.", .45)], false, default);
        session.TryApplyOcr(1, [Line("Gamma.", .20), Line("Delta.", .45)], false, default);
        var entries = session.CreateSentenceOutline().Entries;
        Assert.Equal(4, entries.Count);

        session.ConfirmSentenceTranslation(entries[0], "甲");
        session.SetTranslationDraft(entries[1], "乙草稿");
        session.SetSentenceDeleted(entries[2], true);
        Assert.Equal((1, 3), session.GetTranslationProgress());

        session.ConfirmSentenceTranslation(entries[1], "乙");
        Assert.Equal((2, 3), session.GetTranslationProgress());

        session.ConfirmSentenceTranslation(entries[3], "丁");
        Assert.Equal((3, 3), session.GetTranslationProgress());
        Assert.Null(session.FindNextUntranslatedSentence(0, null));
    }

    private static async Task<DocumentSession> Open(string pdf)
    {
        using var file = File.OpenRead(pdf);
        return await DocumentSession.ImportAsync(file, "tone.pdf");
    }

    private static OcrLine Line(string text, double y) =>
        new(text, PageQuad.FromRect(new PageRect(.1, y, .65, .04)), .99, []);

    private static PixelRaster Single(byte r, byte g, byte b, byte a = 255) =>
        new(1, 1, 4, [b, g, r, a]);

    private static (byte B, byte G, byte R, byte A) PixelAt(PixelRaster raster, int x, int y)
    {
        int index = y * raster.Stride + x * 4;
        return (raster.Pixels[index], raster.Pixels[index + 1], raster.Pixels[index + 2], raster.Pixels[index + 3]);
    }

    private static void SetPixel(byte[] pixels, int stride, int x, int y, byte r, byte g, byte b, byte a = 255)
    {
        int index = y * stride + x * 4;
        pixels[index] = b;
        pixels[index + 1] = g;
        pixels[index + 2] = r;
        pixels[index + 3] = a;
    }
}
