using System.IO.Compression;
using ProEdit.Documents;
using TranslateAssistant.Core.Projects;
using TranslateAssistant.Core.Settings;
using TranslateAssistant.Desktop.Typesetting;

namespace TranslateAssistant.Tests;

public sealed class EmbeddedDocumentTests
{
    private static Task<byte[]> Encode(string text)
    {
        var doc = new Document();
        doc.Blocks.Clear();
        doc.Blocks.Add(new ParagraphBlock(text));
        return WordFiles.EncodeAsync(doc);
    }

    [Fact]
    public async Task ProjectRetainsEditionsAndExportsOnlySelectedDocument()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "book.pdf");
        var one = session.PutDocument("中文", await Encode("你好"));
        var two = session.PutDocument("English", await Encode("Hello"));
        Assert.Throws<InvalidDataException>(() => session.RenameDocument(one.Id, "english"));
        Assert.Throws<InvalidDataException>(() => session.PutDocument("bad", [1,2,3]));
        session.RemoveDocument(one.Id);
        Assert.Single(session.State.Documents!);
        Assert.Equal(ProjectUndoKind.Document, session.UndoLastChange());
        session.RenameDocument(two.Id, "Final");
        string path = files.PathFor("book.taproj");
        await session.SaveAsync(path);
        using (var loaded = await DocumentSession.OpenProjectAsync(path))
        {
            var docs = loaded.State.Documents!;
            Assert.Equal(2, docs.Count);
            Assert.Equal("你好", (await WordFiles.DecodeAsync(docs[one.Id].Content)).GetParagraph(0).Text);
            Assert.Equal("Final", docs[two.Id].Name);
            string export = files.PathFor("export.docx");
            await WordFiles.ExportAsync(docs[two.Id].Content, export);
            Assert.Equal(two.Content.ToArray(), await File.ReadAllBytesAsync(export));
            Assert.Equal("Hello", (await WordFiles.LoadAsync(export)).GetParagraph(0).Text);
        }
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
        {
            Assert.Equal(2, archive.Entries.Count(e => e.FullName.EndsWith(".docx")));
            archive.GetEntry(one.Path)!.Delete();
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => DocumentSession.OpenProjectAsync(path));
    }

    [Fact]
    public async Task GitMergesIndependentEditionsButRefusesConflictingBinaryEdits()
    {
        using var files = new TestFiles();
        using var input = File.OpenRead(files.WritePdf());
        using var session = await DocumentSession.ImportAsync(input, "book.pdf");
        var one = session.PutDocument("First", await Encode("one"));
        var two = session.PutDocument("Second", await Encode("two"));
        var header = new GitProjectHeader(1, new string('A', 64), session.Document.PageCount);
        Dictionary<string, byte[]> Tree() => GitProjectFormat.Write(session.State, header);
        using var repo = await GitProjectRepository.OpenAsync(null, "editions", default);
        var tree = await repo.WriteTreeAsync(Tree(), default);
        var commit = await repo.CommitAsync(tree, [], "Editions", default);
        var baseline = await repo.ReadTreeAsync(commit, default);
        Assert.Equal(one.Content.ToArray(), baseline[one.Path]);
        Assert.Equal(two.Content.ToArray(), baseline[two.Path]);
        session.PutDocument(one.Name, await Encode("local"), one.Id);
        var local = Tree();
        session.UndoLastChange();
        session.PutDocument(two.Name, await Encode("remote"), two.Id);
        var remote = Tree();
        var merged = GitProjectFormat.Read(GitProjectFormat.Merge(baseline, local, remote), session.State, header);
        Assert.Equal(local[one.Path], merged.Documents![one.Id].Content.ToArray());
        Assert.Equal(remote[two.Path], merged.Documents[two.Id].Content.ToArray());
        session.PutDocument(one.Name, await Encode("conflict"), one.Id);
        Assert.Throws<GitProjectConflictException>(() => GitProjectFormat.Merge(baseline, local, Tree()));
        remote[one.Path] = local[one.Path];
        Assert.Throws<InvalidDataException>(() => GitProjectFormat.Read(remote, session.State, header));
    }

    [Fact]
    public async Task PaletteAndEditorPreferencesRoundTrip()
    {
        using var files = new TestFiles();
        var store = new AppSettingsStore(files.PathFor("settings.json"));
        var colors = new Dictionary<string, string> { ["Light.ReaderAccent"] = "#123456", ["Dark.ReaderAccent"] = "#ABCDEF" };
        await store.SaveAsync(new AppSettings
        {
            PaletteName = "user:工作", PaletteColors = colors, CustomPalettes = new() { ["工作"] = colors },
            WordRuler = false, WordHorizontal = true, WordNavigation = true, WordMarks = true, WordGrid = true,
            WordSpell = true, WordGrammar = true, WordStyle = true, CheckUpdatesOnStartup = false,
            UseGlossaryInAnalysis = false, UseGlossaryInTranslation = false
        });
        var settings = store.Load();
        Assert.Equal("user:工作", settings.PaletteName);
        Assert.Equal(colors, settings.PaletteColors);
        Assert.Equal(colors, settings.CustomPalettes!["工作"]);
        Assert.True(settings.WordHorizontal && settings.WordNavigation && settings.WordMarks && settings.WordGrid);
        Assert.True(settings.WordSpell && settings.WordGrammar && settings.WordStyle);
        Assert.False(settings.WordRuler || settings.CheckUpdatesOnStartup || settings.UseGlossaryInAnalysis || settings.UseGlossaryInTranslation);
    }
}
