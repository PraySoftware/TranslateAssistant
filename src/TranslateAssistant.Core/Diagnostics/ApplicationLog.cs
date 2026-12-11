using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TranslateAssistant.Core.Diagnostics;

public enum LogLevel { Info, Warning, Error }

public sealed record ApplicationLogEntry(DateTimeOffset Timestamp, string Session, LogLevel Level, string Category,
    string Action, string Result, string? OperationId, long? ElapsedMilliseconds, string? Detail, string? Error);

public sealed class ApplicationLog
{
    internal const string GitProjectProblemKey = "Git.ProjectProblem";
    internal const string GitExitCodeKey = "Git.ExitCode";
    internal const string GitCredentialsRequiredKey = "Git.CredentialsRequired";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter<LogLevel>(JsonNamingPolicy.CamelCase) }
    };
    private readonly object gate = new();
    private readonly int maxFileBytes;
    private readonly int maxFiles;
    private readonly string session = Guid.NewGuid().ToString("N")[..12];
    private string? currentFile;
    private long lastRotationTick;

    public ApplicationLog(string directory) : this(directory, 1024 * 1024, 5) { }

    internal ApplicationLog(string directory, int maxFileBytes, int maxFiles)
    {
        DirectoryPath = Path.GetFullPath(directory);
        this.maxFileBytes = maxFileBytes;
        this.maxFiles = maxFiles;
    }

    public string DirectoryPath { get; }

    // Details at call sites contain application metadata only. Exception messages can contain
    // document content, credentials or remote URLs, so store types, codes and method names instead.
    public void Write(string category, string action, string result, string? detail = null, LogLevel level = LogLevel.Info,
        Exception? error = null) => WriteEntry(category, action, result, detail, level, null, null, error);

    public LogOperation Begin(string category, string action, string? detail = null) => new(this, category, action, detail);

    public IReadOnlyList<ApplicationLogEntry> Read()
    {
        if (!Directory.Exists(DirectoryPath))
            return [];
        var entries = new List<ApplicationLogEntry>();
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "app-*.jsonl").Order(StringComparer.Ordinal))
        {
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(file);
                while (reader.ReadLine() is { } line)
                {
                    try
                    {
                        if (JsonSerializer.Deserialize<ApplicationLogEntry>(line, Json) is { } entry)
                            entries.Add(entry);
                    }
                    catch (JsonException) { } // Skip a partial record left by a terminated process.
                }
            }
            catch (FileNotFoundException) { } // Another instance may have rotated the file.
        }
        return entries.OrderBy(entry => entry.Timestamp).ToArray();
    }

    public static string ToJsonLine(ApplicationLogEntry entry) => JsonSerializer.Serialize(entry, Json);

    private void WriteEntry(string category, string action, string result, string? detail, LogLevel level,
        string? operation, long? elapsed, Exception? error)
    {
        var entry = new ApplicationLogEntry(DateTimeOffset.UtcNow, session, level, category, action, result,
            operation, elapsed, detail, error is null ? null : DescribeError(error));
        byte[] record = Encoding.UTF8.GetBytes(ToJsonLine(entry) + "\n");
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var active = currentFile is { } path ? new FileInfo(path) : null;
                bool rotate = active is null || !active.Exists || active.Length + record.Length > maxFileBytes;
                if (rotate)
                {
                    lastRotationTick = Math.Max(DateTime.UtcNow.Ticks, lastRotationTick + 1);
                    currentFile = Path.Combine(DirectoryPath, $"app-{lastRotationTick:D19}-{session}.jsonl");
                }

                using (var output = new FileStream(currentFile!, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                    output.Write(record);
                if (rotate)
                    Prune(currentFile!);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                // A full disk or inaccessible log folder must not interrupt the application.
            }
        }
    }

    private void Prune(string active)
    {
        foreach (string path in Directory.EnumerateFiles(DirectoryPath, "app-*.jsonl")
                     .Where(path => path != active).OrderDescending(StringComparer.Ordinal).Skip(maxFiles - 1))
        {
            try { File.Delete(path); }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string DescribeError(Exception error)
    {
        var parts = new List<string>();
        for (Exception? cause = error; cause is not null && parts.Count < 4; cause = cause.InnerException)
        {
            string code = cause switch
            {
                _ when cause.Data[GitProjectProblemKey] is "unsupported-project-path" => "Git 工程分支含有不受支持的文件",
                _ when cause.Data[GitExitCodeKey] is int exitCode => cause.Data[GitCredentialsRequiredKey] is true
                    ? $"Git 退出码 {exitCode}，需要配置凭据" : $"Git 退出码 {exitCode}",
                HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
                SocketException socket => socket.SocketErrorCode.ToString(),
                _ => $"0x{cause.HResult:X8}"
            };
            parts.Add($"{cause.GetType().Name} ({code})");
        }

        var frames = new StackTrace(error, fNeedFileInfo: false).GetFrames().Take(8)
            .Select(frame => frame.GetMethod()).Where(method => method is not null)
            .Select(method => $"{method!.DeclaringType?.FullName}.{method.Name}");
        return string.Join(" → ", parts) + "\n" + string.Join("\n", frames);
    }

    public sealed class LogOperation : IDisposable
    {
        private readonly ApplicationLog log;
        private readonly string category;
        private readonly string action;
        private readonly string? detail;
        private readonly Stopwatch timer = Stopwatch.StartNew();
        private int finished;

        internal LogOperation(ApplicationLog log, string category, string action, string? detail)
        {
            this.log = log;
            this.category = category;
            this.action = action;
            this.detail = detail;
            log.WriteEntry(category, action, "开始", detail, LogLevel.Info, Id, null, null);
        }

        public string Id { get; } = Guid.NewGuid().ToString("N")[..12];

        public void Note(string result, string? extra = null, LogLevel level = LogLevel.Info, Exception? error = null) =>
            log.WriteEntry(category, action, result, CombinedDetail(extra), level, Id, timer.ElapsedMilliseconds, error);

        public void Complete(string? result = null) => Finish("完成", result, LogLevel.Info);
        public void Cancel() => Finish("取消", null, LogLevel.Info);
        public void Warn(string result, Exception? error = null) => Finish("警告", result, LogLevel.Warning, error);
        public void Fail(Exception? error = null, string? result = null) => Finish("失败", result, LogLevel.Error, error);
        public void Dispose() => Cancel();

        private void Finish(string result, string? extra, LogLevel level, Exception? error = null)
        {
            if (Interlocked.Exchange(ref finished, 1) != 0)
                return;
            Note(result, extra, level, error);
        }

        private string? CombinedDetail(string? extra) => extra is null ? detail : detail is null ? extra : $"{detail} · {extra}";
    }
}
