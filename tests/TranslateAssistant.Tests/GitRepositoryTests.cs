using System.Text;
using TranslateAssistant.Core.Projects;

namespace TranslateAssistant.Tests;

public sealed class GitRepositoryTests
{
    // git pads archives to a 10 KiB boundary. A one-file tree leaves more padding unread
    // than a Windows pipe buffers, which used to block git archive before WaitForExit.
    [Fact]
    public async Task ReadingATreeDrainsTheArchivePaddingInsteadOfBlocking()
    {
        using var repository = await GitProjectRepository.OpenAsync(null, "archive", CancellationToken.None);
        string tree = await repository.WriteTreeAsync(new Dictionary<string, byte[]> { ["project.json"] = "{\"page\":1}"u8.ToArray() },
            CancellationToken.None);
        string commit = await repository.CommitAsync(tree, [], "Add the project manifest", CancellationToken.None);

        Dictionary<string, byte[]> files = await repository.ReadTreeAsync(commit, CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("{\"page\":1}", Encoding.UTF8.GetString(files["project.json"]));
    }
}
