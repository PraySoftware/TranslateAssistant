using System.Diagnostics;

namespace TranslateAssistant.Core.Ocr;

public sealed class OcrStorage
{
    public OcrStorage(string root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new ArgumentException("请选择 OCR 数据的绝对路径。", nameof(root));

        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    public string Root { get; }
    public string RuntimeDirectory => Path.Combine(Root, "runtime");
    public string SuryaModels => Path.Combine(Root, "surya");
    public string PaddleCache => Path.Combine(Root, "paddlex");
    public string TemporaryDirectory => Path.Combine(Root, "temp");
    private string DependencyCache => Path.Combine(Root, "cache");
    private string HuggingFaceHome => Path.Combine(DependencyCache, "huggingface");
    private string HuggingFaceHub => Path.Combine(HuggingFaceHome, "hub");

    public void Initialize()
    {
        string[] directories =
        [
            Root, RuntimeDirectory, SuryaModels, PaddleCache, TemporaryDirectory,
            DependencyCache, HuggingFaceHome, HuggingFaceHub
        ];
        foreach (string directory in directories)
        {
            try
            {
                Directory.CreateDirectory(directory);
                string probePath = Path.Combine(directory, $".write-test-{Guid.NewGuid():N}");
                using var probe = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, bufferSize: 1, FileOptions.DeleteOnClose);
                probe.WriteByte(0);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"无法写入 OCR 数据目录：{directory}（{error.GetType().Name}：{error.Message}）", error);
            }
        }
    }

    public void ApplyTo(ProcessStartInfo start)
    {
        start.Environment["MODEL_CACHE_DIR"] = SuryaModels;
        start.Environment["PADDLE_PDX_CACHE_HOME"] = PaddleCache;
        start.Environment["XDG_CACHE_HOME"] = DependencyCache;
        start.Environment["HF_HOME"] = HuggingFaceHome;
        start.Environment["HF_HUB_CACHE"] = HuggingFaceHub;
        start.Environment["TEMP"] = TemporaryDirectory;
        start.Environment["TMP"] = TemporaryDirectory;
        start.Environment["TMPDIR"] = TemporaryDirectory;
    }

    public DirectoryInfo CreateTemporarySubdirectory(string prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("临时目录前缀必须是有效的文件名。", nameof(prefix));

        string directory = Path.Combine(TemporaryDirectory, $"{prefix}{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows())
            return Directory.CreateDirectory(directory);

        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        return Directory.CreateDirectory(directory, ownerOnly);
    }
}
