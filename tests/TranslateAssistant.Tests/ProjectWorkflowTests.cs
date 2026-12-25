using System.Diagnostics;
using TranslateAssistant.Core;
using TranslateAssistant.Core.Assistant;
using TranslateAssistant.Core.Ocr;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class ProjectWorkflowTests
{
    [Fact]
    public async Task GitMergesDraftWithTagsButDetectsCompetingDrafts()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf());
        session.TryApplyOcr(0, [Line("An example.", .20)], false, default);
        var entry = Assert.Single(session.CreateSentenceOutline().Entries);
        session.ConfirmSentenceOriginal(entry, entry.Text);
        var header = new GitProjectHeader(1, new string('A', 64), session.Document.PageCount);
        Dictionary<string, byte[]> Tree() => GitProjectFormat.Write(session.State, header);
        var baseline = Tree();
        session.SetSentenceTags(entry, ["复查"]);
        var local = Tree();
        Assert.Equal(ProjectUndoKind.Tags, session.UndoLastChange());
        session.SetTranslationDraft(entry, "译文草稿");
        var remote = Tree();
        var merged = GitProjectFormat.Read(GitProjectFormat.Merge(baseline, local, remote), session.State, header);
        var edit = Assert.Single(merged.SentenceEdits!).Value;
        Assert.Equal("译文草稿", edit.TranslationDraft);
        Assert.Null(edit.Translation);
        Assert.Contains("复查", edit.Tags!);
        session.SetTranslationDraft(entry, "另一份草稿");
        Assert.Throws<GitProjectConflictException>(() => GitProjectFormat.Merge(baseline, Tree(), remote));
    }

    [Fact]
    public async Task SplittingAndMergingKeepLocationsAndDoNotReplaceAnAdjacentSentence()
    {
        using var files = new TestFiles();
        using var source = await Open(files.WritePdf());
        source.TryApplyOcr(0, [Line("Alpha beta.", .20), Line("Leave this alone.", .40)], false, default);
        SentenceOutlineEntry[] original = [.. source.CreateSentenceOutline().Entries];
        source.ConfirmSentenceTranslation(original[0], "已保存的旧译文");
        source.ConfirmSentenceOriginal(original[1], "Leave the neighbor alone.");
        Assert.Throws<InvalidOperationException>(() => source.SplitSentence(original[0].Id, 6));
        Assert.False(source.HasLayoutEdits);

        const string corrected = "Long corrected alpha beta.";
        source.ConfirmSentenceOriginal(original[0], corrected);
        source.SetSentenceTags(original[0], ["章节"]);
        var split = source.SplitSentence(original[0].Id, corrected.IndexOf("beta", StringComparison.Ordinal));
        Assert.Equal(["Long corrected alpha", "beta."], split.Select(entry => entry.Text));
        Assert.All(split, entry =>
        {
            Assert.True(source.GetSentenceEdit(entry)?.OriginalConfirmed);
            Assert.Contains("章节", source.GetSentenceEdit(entry)!.Tags!);
        });
        var review = source.GetPageReviewSummaries()[0];
        Assert.Equal(0, review.NeedsConfirmation);
        Assert.Equal(0, review.NeedsCorrection);
        Assert.True(split[0].Locations[0].Regions[^1].Bounds.Right < split[1].Locations[0].Regions[0].Bounds.X);
        Assert.Equal("Leave the neighbor alone.", source.GetSentenceEdit(original[1])?.OriginalText);
        Assert.Empty(source.BuildConfirmedTranslationExport());

        Assert.Equal(ProjectUndoKind.Layout, source.UndoLastChange());
        Assert.Equal("已保存的旧译文", source.GetSentenceEdit(original[0])?.Translation);
        Assert.Equal(original.Select(entry => entry.Id), source.CreateSentenceOutline().Entries.Select(entry => entry.Id));
        split = source.SplitSentence(original[0].Id, corrected.IndexOf("beta", StringComparison.Ordinal));
        var merged = source.MergeSentences([split[1].Id, split[0].Id]);
        Assert.Equal(corrected, merged.Text);

        string archive = files.PathFor("layout.taproj");
        await source.SaveAsync(archive);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal([merged.Id, original[1].Id], reopened.CreateSentenceOutline().Entries.Select(entry => entry.Id));
        Assert.True(reopened.UndoSentenceLayout());
        Assert.All(reopened.CreateSentenceOutline().Entries.Take(2),
            entry => Assert.True(reopened.GetSentenceEdit(entry)?.OriginalConfirmed));
        Assert.True(reopened.UndoSentenceLayout());
        Assert.Equal("已保存的旧译文", reopened.GetSentenceEdit(original[0])?.Translation);
        Assert.Equal(corrected, reopened.GetSentenceEdit(original[0])?.OriginalText);
        Assert.Equal("Leave the neighbor alone.", reopened.GetSentenceEdit(original[1])?.OriginalText);
    }

    [Fact]
    public async Task PeriodSplitUsesConfirmedTextAndSavesEveryPartAsOneUndoableLayout()
    {
        using var files = new TestFiles();
        using var session = await Open(files.WritePdf());
        session.TryApplyOcr(0, [Line("아이는 잤다.작은 상자는 닫혔다.새 이름이 정해졌다.", .20)], false, default);
        var source = Assert.Single(session.CreateSentenceOutline().Entries);
        Assert.Throws<InvalidOperationException>(() => session.SplitSentenceAtPeriods(source.Id));

        const string corrected = "아이들은 잤다.작은 상자는 닫혔다.새 이름이 정해졌다.";
        session.ConfirmSentenceOriginal(source, corrected);
        session.ConfirmSentenceTranslation(source, "整句译文");
        session.SetSentenceTags(source, ["待复查"]);
        var parts = session.SplitSentenceAtPeriods(source.Id);
        Assert.Equal(["아이들은 잤다.", "작은 상자는 닫혔다.", "새 이름이 정해졌다."], parts.Select(entry => entry.Text));
        Assert.All(parts, part =>
        {
            Assert.True(session.GetSentenceEdit(part)?.OriginalConfirmed);
            Assert.Contains("待复查", session.GetSentenceEdit(part)!.Tags!);
        });

        string archive = files.PathFor("period-split.taproj");
        await session.SaveAsync(archive);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal(parts.Select(part => part.Id), reopened.CreateSentenceOutline().Entries.Select(entry => entry.Id));
        Assert.All(parts, part => Assert.True(reopened.GetSentenceEdit(part)?.OriginalConfirmed));
        Assert.True(reopened.UndoSentenceLayout());
        Assert.Equal("整句译文", reopened.GetSentenceEdit(source)?.Translation);
        Assert.Equal(ProjectUndoKind.Layout, session.UndoLastChange());
        Assert.Equal(source.Id, Assert.Single(session.CreateSentenceOutline().Entries).Id);
    }

    [Theory]
    [InlineData("价格是 3.14 元。下一句。", "价格是 3.14 元。", "下一句。")]
    [InlineData("「一つ目です。」次はいかがですか？", "「一つ目です。」", "次はいかがですか？")]
    [InlineData("Dr. Kim waited... then left. End.", "Dr. Kim waited... then left.", "End.")]
    [InlineData("첫 문장이다．다음 문장이다.", "첫 문장이다．", "다음 문장이다.")]
    public void PeriodSplitKeepsQuotedTerminatorsDecimalsAndAbbreviations(string text, string first, string second)
    {
        var region = PageQuad.FromRect(new(.1, .2, .8, .04));
        var entry = new SentenceOutlineEntry("source", 0, text, [new(0, [region])])
        {
            TextRegions = [new(0, 0, text.Length, region)]
        };
        Assert.Equal([first, second], SentenceLayoutEdit.SplitAtPeriods(entry, text).Outputs.Select(part => part.Text));
        Assert.False(SentenceLayoutEdit.CanSplitAtPeriods("有问号？这里没有用来断句的句号。"));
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
    public async Task GitReadsAProjectBranchWithReadmeAndPreservesItsBytesAndExistingCommitMessage()
    {
        using var files = new TestFiles();
        using var project = await Open(files.WritePdf());
        project.TryApplyOcr(0, [Line("Original.", .20)], false, default);
        await project.SaveAsync(files.PathFor("local.taproj"));
        string remote = files.PathFor("remote.git");
        const string branch = "Korean";
        await Git("init", "--bare", remote);
        await project.SyncGitAsync(remote, branch, push: true, "Publish project");

        string external = files.PathFor("external");
        await Git("clone", "--branch", branch, "--", remote, external);
        const string readme = "# Translation project\r\nKeep this line.\r\n";
        await File.WriteAllTextAsync(Path.Combine(external, "README.md"), readme);
        Directory.CreateDirectory(Path.Combine(external, "docs"));
        await File.WriteAllTextAsync(Path.Combine(external, "LICENSE"), "License\r\n");
        await File.WriteAllBytesAsync(Path.Combine(external, "docs", "说明 表.bin"), [0, 255, 13, 10, 0]);
        await File.WriteAllTextAsync(Path.Combine(external, ".gitattributes"), "project.json export-ignore\n");
        await Git("-C", external, "-c", "core.autocrlf=false", "add", "--", "README.md", "LICENSE", "docs", ".gitattributes");
        await Git("-C", external, "update-index", "--chmod=+x", "LICENSE");
        await Git("-C", external, "-c", "user.name=Reviewer", "-c", "user.email=reviewer@example.test",
            "-c", "commit.gpgSign=false", "commit", "-m", "Document the branch");
        await Git("-C", external, "push", "origin", branch);

        string[] extras = ["README.md", "LICENSE", "docs", ".gitattributes"];
        string before = await Git(["--git-dir", remote, "ls-tree", branch, "--", ..extras]);
        using (var history = await project.OpenGitHistoryAsync(remote, default))
        {
            var view = await history.BrowseBranchAsync(branch);
            Assert.Equal("Document the branch", view.Commits[0].Subject);
            Assert.DoesNotContain(view.LocalChanges, change => extras.Contains(change.Path) || change.Path.StartsWith("docs/"));
            Assert.Contains("Keep this line.", await history.ReadDiffAsync(view.Commits[0].Id, "README.md", default));
        }

        await project.SyncGitAsync(remote, branch, push: false);
        project.ConfirmSentenceOriginal(project.CreateSentenceOutline().Entries.Single(), "Confirmed original.");
        await project.EditLocalGitAsync(GitLocalAction.Commit, "Confirm locally", default);
        GitSyncResult result = await project.SyncGitAsync(remote, branch, push: true, "Unused for an existing commit");
        Assert.True(result.Pushed);
        Assert.False(result.CreatedCommit);
        Assert.Equal("Confirm locally", (await Git("--git-dir", remote, "log", "-1", "--format=%s", branch)).Trim());
        Assert.Equal(readme, await Git("--git-dir", remote, "show", $"{branch}:README.md"));
        Assert.Equal(before, await Git(["--git-dir", remote, "ls-tree", branch, "--", ..extras]));

        await Git("-C", external, "pull", "--ff-only", "origin", branch);
        await Git("-C", external, "rm", "--cached", "--", "LICENSE");
        await Git("-C", external, "-c", "user.name=Reviewer", "-c", "user.email=reviewer@example.test",
            "-c", "commit.gpgSign=false", "commit", "-m", "Remove external file");
        await Git("-C", external, "push", "origin", branch);
        project.ConfirmSentenceTranslation(project.CreateSentenceOutline().Entries.Single(), "Translation.");
        await project.SyncGitAsync(remote, branch, push: true);
        Assert.Empty(await Git("--git-dir", remote, "ls-tree", branch, "--", "LICENSE"));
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
    public async Task LocalGitPreservesCommitMessagesAndMergesBranchesAcrossReopen()
    {
        using var files = new TestFiles();
        string archive = files.PathFor("local.taproj");
        string pdf = files.WritePdf();
        string baseline;
        const string message = "校对第一节\n\n保留对译文措辞的说明。";
        using (var project = await Open(pdf))
        {
            project.TryApplyOcr(0, [Line("Alpha beta.", .20)], false, default);
            await project.SaveAsync(archive);
            await project.EditLocalGitAsync(GitLocalAction.Commit, message, default);
            GitLocalInfo local = await project.GetLocalGitAsync(default);
            using GitProjectHistory history = await project.OpenGitHistoryAsync(local.RepositoryPath, default);
            var view = await history.BrowseBranchAsync(local.Branch);
            baseline = Assert.Single(view.Commits).Id;
            Assert.Equal(message, (await history.ReadCommitMessageAsync(baseline, default)).TrimEnd());
            Assert.Empty(view.LocalChanges);
            await project.EditLocalGitAsync(GitLocalAction.CreateBranch, "review", default);
            await project.EditLocalGitAsync(GitLocalAction.SwitchBranch, "review", default);
            var entry = Assert.Single(project.CreateSentenceOutline().Entries);
            project.ConfirmSentenceOriginal(entry, "Reviewed source.");
            await project.EditLocalGitAsync(GitLocalAction.Commit, "Review the OCR", default);
            await project.SaveAsync(archive);
        }

        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        Assert.Equal("review", (await reopened.GetLocalGitAsync(default)).Branch);
        await reopened.EditLocalGitAsync(GitLocalAction.SwitchBranch, "translateassistant", default);
        var sentence = Assert.Single(reopened.CreateSentenceOutline().Entries);
        reopened.ConfirmSentenceTranslation(sentence, "已翻译");
        await reopened.EditLocalGitAsync(GitLocalAction.Commit, "Translate the sentence", default);
        await reopened.EditLocalGitAsync(GitLocalAction.MergeBranch, "review", default);
        Assert.Equal("Reviewed source.", reopened.GetSentenceEdit(sentence)?.OriginalText);
        Assert.Equal("已翻译", reopened.GetSentenceEdit(sentence)?.Translation);
        string repository = (await reopened.GetLocalGitAsync(default)).RepositoryPath;
        string[] parents = (await Git("--git-dir", repository, "rev-list", "--parents", "-n", "1", "HEAD"))
            .Trim().Split(' ');
        Assert.Equal(3, parents.Length);

        reopened.ConfirmSentenceTranslation(sentence, "尚未提交的译文");
        await reopened.EditLocalGitAsync(GitLocalAction.RestoreCommit, baseline, default);
        Assert.Null(reopened.GetSentenceEdit(sentence));
        Assert.Equal("回退前保存工程快照", (await Git("--git-dir", repository, "log", "-1", "--format=%s", "HEAD^")).Trim());
        Assert.Equal("6", (await Git("--git-dir", repository, "rev-list", "--count", "HEAD")).Trim());
    }

    [Fact]
    public async Task GitImportChecksPdfIdentityAndInstallsThePublishedLocalHistory()
    {
        using var files = new TestFiles();
        string pdf = files.WritePdf();
        string repository = files.PathFor("origin.git");
        await Git("init", "--bare", repository);
        using var project = await Open(pdf);
        await project.SaveAsync(files.PathFor("source.taproj"));
        const string url = "https://example.com/books/original.pdf?file=123";
        project.SetGitPdfUrl(url);
        await project.EditLocalGitAsync(GitLocalAction.Commit, "Attach source PDF", default);
        string localTip = (await Git("--git-dir", (await project.GetLocalGitAsync(default)).RepositoryPath,
            "rev-parse", "HEAD")).Trim();
        await project.SyncGitAsync(repository, "published", push: true, "Publish translations");
        Assert.Equal(localTip, (await Git("--git-dir", repository, "rev-parse", "refs/heads/published")).Trim());
        Assert.Equal("project.json", (await Git("--git-dir", repository, "ls-tree", "-r", "--name-only",
            "refs/heads/published")).Trim());

        using GitProjectImport import = await GitProjectImport.ReadAsync(repository, "published");
        Assert.Equal(url, import.PdfUrl);
        Assert.Equal("original.pdf", import.SuggestedName);
        await using var wrong = new MemoryStream([.. await File.ReadAllBytesAsync(pdf), (byte)' ']);
        await Assert.ThrowsAsync<InvalidDataException>(() => import.OpenAsync(wrong, "original.pdf"));

        await using var input = File.OpenRead(pdf);
        using (var local = await import.OpenAsync(input, "original.pdf"))
            Assert.Equal(url, local.State.GitPdfUrl);
        using var transport = new PdfLinkHandler(await File.ReadAllBytesAsync(pdf));
        using var client = new HttpClient(transport);
        string archive = files.PathFor("imported.taproj");
        using (var imported = await import.DownloadAndOpenAsync(client, default))
        {
            await imported.SaveAsync(archive);
            await import.InstallHistoryAsync(imported);
            Assert.Equal(url, imported.State.GitPdfUrl);
        }
        Assert.Equal([url, "https://example.com/static/book.pdf"], transport.Requests);
        using var reopened = await DocumentSession.OpenProjectAsync(archive);
        GitLocalInfo git = await reopened.GetLocalGitAsync(default);
        Assert.Equal("published", git.Branch);
        Assert.Equal(url, reopened.State.GitPdfUrl);
        Assert.Equal(localTip, (await Git("--git-dir", git.RepositoryPath, "rev-parse", "HEAD")).Trim());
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

    private sealed class PdfLinkHandler(byte[] pdf) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            if (Requests.Count == 1)
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.TemporaryRedirect)
                {
                    Headers = { Location = new Uri("/static/book.pdf", UriKind.Relative) }
                });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(pdf) });
        }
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
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(false) };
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
