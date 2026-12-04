using System.Diagnostics;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class ProjectWorkflowTests
{
    [Fact]
    public async Task SplittingAndMergingKeepLocationsAndDoNotReplaceAnAdjacentSentence()
    {
        using var files = new TestFiles();
        using var source = await Open(files.WritePdf());
        source.TryApplyOcr(0, [Line("Alpha beta.", .20), Line("Leave this alone.", .40)], false, default);
        SentenceOutlineEntry[] original = [.. source.CreateSentenceOutline().Entries];
        source.ConfirmSentenceTranslation(original[0], "已保存的旧译文");
        source.ConfirmSentenceOriginal(original[1], "Leave the neighbor alone.");

        var split = source.SplitSentence(original[0].Id, 6);
        Assert.Equal(["Alpha", "beta."], split.Select(entry => entry.Text));
        Assert.True(split[0].Locations[0].Regions[^1].Bounds.Right < split[1].Locations[0].Regions[0].Bounds.X);
        Assert.Equal("Leave the neighbor alone.", source.GetSentenceEdit(original[1])?.OriginalText);
        Assert.Empty(source.BuildConfirmedTranslationExport());
        var merged = source.MergeSentences([split[1].Id, split[0].Id]);
        Assert.Equal("Alpha beta.", merged.Text);

        string archive = files.PathFor("layout.taproj");
        await source.SaveAsync(archive);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal([merged.Id, original[1].Id], reopened.CreateSentenceOutline().Entries.Select(entry => entry.Id));
        Assert.True(reopened.UndoSentenceLayout());
        Assert.True(reopened.UndoSentenceLayout());
        Assert.Equal("已保存的旧译文", reopened.GetSentenceEdit(original[0])?.Translation);
        Assert.Equal("Leave the neighbor alone.", reopened.GetSentenceEdit(original[1])?.OriginalText);
    }

    [Fact]
    public async Task GitRoundTripMergesIndependentFieldsAndDoesNotUploadThePdf()
    {
        using var files = new TestFiles();
        string pdf = files.WritePdf();
        string repository = files.PathFor("remote.git");
        await Git("init", "--bare", repository);
        using var author = await Open(pdf);
        using var translator = await Open(pdf);
        author.TryApplyOcr(0, [Line("Alpha beta.", .20), Line("Another sentence.", .45)], false, default);
        await author.SyncGitAsync(repository, "work", push: true);
        await translator.SyncGitAsync(repository, "work", push: false);
        var first = author.CreateSentenceOutline().Entries[0];
        author.ConfirmSentenceOriginal(first, "Alpha bravo.");
        translator.ConfirmSentenceTranslation(first, "阿尔法和布拉沃。");
        await translator.SyncGitAsync(repository, "work", push: true);
        await author.SyncGitAsync(repository, "work", push: true);

        Assert.Equal("Alpha bravo.", author.GetSentenceEdit(first)?.OriginalText);
        Assert.Equal("阿尔法和布拉沃。", author.GetSentenceEdit(first)?.Translation);
        string[] paths = (await Git("--git-dir", repository, "ls-tree", "-r", "--name-only", "refs/heads/work"))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Contains("project.json", paths);
        Assert.Contains("ocr/00000001.json", paths);
        Assert.Contains(paths, path => path.StartsWith("sentences/"));
        Assert.DoesNotContain(paths, path => path.EndsWith(".pdf") || path.EndsWith(".taproj"));

        await translator.SyncGitAsync(repository, "work", push: false);
        translator.ConfirmSentenceTranslation(first, "新版译文");
        author.ConfirmSentenceTranslation(first, "另一份译文");
        await author.SyncGitAsync(repository, "work", push: true);
        await Assert.ThrowsAsync<GitProjectConflictException>(() => translator.SyncGitAsync(repository, "work", push: true));
        Assert.Equal("新版译文", translator.GetSentenceEdit(first)?.Translation);
    }

    [Fact]
    public async Task GitHistorySeparatesLocalChangesFromPublishedCommitDiffs()
    {
        using var files = new TestFiles();
        string repository = files.PathFor("remote.git");
        await Git("init", "--bare", repository);
        using var project = await Open(files.WritePdf());
        project.TryApplyOcr(0, [Line("Alpha beta.", .20)], false, default);
        await project.SyncGitAsync(repository, "translations", push: true);
        var entry = project.CreateSentenceOutline().Entries.Single();
        project.ConfirmSentenceTranslation(entry, "Published translation.");
        await project.SyncGitAsync(repository, "translations", push: true);
        project.ConfirmSentenceTranslation(entry, "Unpublished translation.");

        using GitProjectHistory history = await project.OpenGitHistoryAsync(repository, default);
        Assert.Equal(["translations"], history.Branches);
        GitProjectBranchView branch = await history.BrowseBranchAsync("translations");
        Assert.Equal(2, branch.Commits.Count);
        Assert.All(branch.Commits, commit => Assert.Contains("*", commit.Graph));
        GitProjectChange local = Assert.Single(branch.LocalChanges);
        Assert.Equal("M", local.Status);
        Assert.Contains("Unpublished translation.", await history.ReadDiffAsync(null, local.Path, default));
        GitProjectChange published = Assert.Single(await history.ReadCommitChangesAsync(branch.Commits[0].Id, default));
        string diff = await history.ReadDiffAsync(branch.Commits[0].Id, published.Path, default);
        Assert.Contains("Published translation.", diff);
        Assert.DoesNotContain("Unpublished translation.", diff);
        await Assert.ThrowsAsync<ArgumentException>(() => history.ReadDiffAsync(branch.Commits[0].Id, "document.pdf", default));
    }

    [Fact]
    public async Task AgentAppliesProposalsTogetherAndRejectsAStaleSentence()
    {
        using var files = new TestFiles();
        using var source = await Open(files.WritePdf());
        source.TryApplyOcr(0, [Line("Alpha beta.", .20), Line("Another sentence.", .45)], false, default);
        var entries = source.CreateSentenceOutline().Entries;
        var basis = source.CreateAgentSnapshot();
        source.ConfirmSentenceOriginal(entries[1], "Edited after the request.");
        Assert.Throws<InvalidOperationException>(() => source.ApplyAgentEdits(basis,
            [new("translation", entries[0].Id, "译文"), new("tag", entries[1].Id, "待复查")]));
        Assert.Null(source.GetSentenceEdit(entries[0]));
        source.ApplyAgentEdits(source.CreateAgentSnapshot(),
            [new("translation", entries[0].Id, "译文"), new("tag", entries[1].Id, "待复查")]);
        Assert.Equal("译文", source.GetSentenceEdit(entries[0])?.Translation);
        Assert.Equal(["待复查"], source.GetSentenceEdit(entries[1])?.Tags);
    }

    [Fact]
    public async Task AgentSnapshotExcludesProjectEntriesWhenPermissionDoesNotAllowThem()
    {
        using var files = new TestFiles();
        using var project = await Open(files.WritePdf());
        project.TryApplyOcr(0, [Line("Visible to the reviewer.", .20)], false, default);

        Assert.Single(project.CreateAgentSnapshot(currentPageOnly: true).Sentences);
        Assert.Empty(project.CreateAgentSnapshot(readProject: false).Sentences);
    }

    private static async Task<DocumentSession> Open(string pdf)
    {
        using var file = File.OpenRead(pdf);
        return await DocumentSession.ImportAsync(file, "layout.pdf");
    }

    private static OcrLine Line(string text, double y) =>
        new(text, PageQuad.FromRect(new PageRect(.1, y, .65, .04)), .99, []);

    private static async Task<string> Git(params string[] args)
    {
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in args)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await stderr);
        return await stdout;
    }
}
