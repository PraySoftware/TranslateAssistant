using System.Diagnostics;
using TranslateAssistant.Core.Ocr;

namespace TranslateAssistant.Tests;

public sealed class OcrStorageTests : IDisposable
{
    private readonly DirectoryInfo sandbox = Directory.CreateTempSubdirectory("ocr-storage-");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("relative/folder")]
    [InlineData("../relative")]
    public void RejectsRelativeAndEmptyRoots(string root)
    {
        Assert.Throws<ArgumentException>(() => new OcrStorage(root));
    }

    [Fact]
    public void InitializesReusableDirectoriesUnderTheSelectedRoot()
    {
        string root = Path.Combine(sandbox.FullName, "OCR 缓存");
        var storage = new OcrStorage(Path.Combine(root, ".") + Path.DirectorySeparatorChar);
        storage.Initialize();

        Assert.Equal(root, storage.Root);
        Assert.Equal(Path.Combine(root, "runtime"), storage.RuntimeDirectory);
        Assert.Equal(Path.Combine(root, "surya"), storage.SuryaModels);
        Assert.Equal(Path.Combine(root, "paddlex"), storage.PaddleCache);
        Assert.Equal(Path.Combine(root, "temp"), storage.TemporaryDirectory);
        Assert.True(Directory.Exists(Path.Combine(root, "cache", "huggingface", "hub")));
        Assert.Empty(Directory.GetFiles(root, "*", SearchOption.AllDirectories));

        string model = Path.Combine(storage.SuryaModels, "model.fixture");
        File.WriteAllText(model, "existing model");
        storage.Initialize();
        Assert.Equal("existing model", File.ReadAllText(model));
    }

    [Fact]
    public void IdentifiesAComponentPathBlockedByAnExistingFile()
    {
        var storage = new OcrStorage(sandbox.FullName);
        File.WriteAllText(storage.PaddleCache, "keep this file");

        var error = Assert.Throws<IOException>(storage.Initialize);

        Assert.Contains(storage.PaddleCache, error.Message);
        Assert.Equal("keep this file", File.ReadAllText(storage.PaddleCache));
    }

    [Fact]
    public void OverridesChildCacheAndTemporaryPaths()
    {
        var storage = new OcrStorage(sandbox.FullName);
        var start = new ProcessStartInfo();
        start.Environment["MODEL_CACHE_DIR"] = "old-surya";
        start.Environment["PADDLE_PDX_CACHE_HOME"] = "old-paddle";
        start.Environment["HF_HOME"] = "old-hugging-face-home";
        start.Environment["HF_HUB_CACHE"] = "old-hugging-face-hub";
        start.Environment["XDG_CACHE_HOME"] = "old-cache";
        start.Environment["TMPDIR"] = "old-temp";
        start.Environment["TRANSLATE_ASSISTANT_OCR_MODELS"] = "explicit-paddle-models";

        storage.ApplyTo(start);

        Assert.Equal(storage.SuryaModels, start.Environment["MODEL_CACHE_DIR"]);
        Assert.Equal(storage.PaddleCache, start.Environment["PADDLE_PDX_CACHE_HOME"]);
        Assert.Equal(Path.Combine(sandbox.FullName, "cache"), start.Environment["XDG_CACHE_HOME"]);
        Assert.Equal(Path.Combine(sandbox.FullName, "cache", "huggingface"), start.Environment["HF_HOME"]);
        Assert.Equal(Path.Combine(sandbox.FullName, "cache", "huggingface", "hub"), start.Environment["HF_HUB_CACHE"]);
        Assert.Equal(storage.TemporaryDirectory, start.Environment["TEMP"]);
        Assert.Equal(storage.TemporaryDirectory, start.Environment["TMP"]);
        Assert.Equal(storage.TemporaryDirectory, start.Environment["TMPDIR"]);
        Assert.Equal("explicit-paddle-models", start.Environment["TRANSLATE_ASSISTANT_OCR_MODELS"]);
    }

    [Fact]
    public void CreatesUniqueManagedStagingDirectoriesUnderTheSelectedRoot()
    {
        var storage = new OcrStorage(sandbox.FullName);

        var first = storage.CreateTemporarySubdirectory("ocr-test-");
        var second = storage.CreateTemporarySubdirectory("ocr-test-");

        Assert.True(first.Exists);
        Assert.True(second.Exists);
        Assert.Equal(storage.TemporaryDirectory, first.Parent!.FullName);
        Assert.Equal(storage.TemporaryDirectory, second.Parent!.FullName);
        Assert.StartsWith("ocr-test-", first.Name);
        Assert.NotEqual(first.FullName, second.FullName);
    }

    [Fact]
    public void RejectsTemporaryDirectoryPrefixesWithPathSeparators()
    {
        var storage = new OcrStorage(sandbox.FullName);

        Assert.Throws<ArgumentException>(() => storage.CreateTemporarySubdirectory("../escape-"));
    }

    public void Dispose() => sandbox.Delete(recursive: true);
}
