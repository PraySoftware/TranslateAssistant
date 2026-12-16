using System.Buffers.Binary;
using System.Globalization;

namespace TranslateAssistant.Core.Updates;

public static class DotNetRuntimeDetector
{
    private const string WindowsX64 = "win-x64";
    private const string MacOsArm64 = "osx-arm64";
    private const string LinuxX64 = "linux-x64";

    public static bool HasCompatibleRuntime(string? rid = null, int? requiredMajor = null, int? requiredMinor = null)
    {
        string targetRid = string.IsNullOrWhiteSpace(rid) ? AppUpdateService.CurrentRuntimeIdentifier : rid;
        int major = requiredMajor ?? Environment.Version.Major;
        int minor = requiredMinor ?? 0;
        if (!IsSupportedRid(targetRid) || major <= 0 || minor < 0)
            return false;
        return HasCompatibleRuntime(targetRid, major, minor, CollectCandidateRoots(targetRid));
    }

    internal static bool HasCompatibleRuntime(string rid, int requiredMajor, int requiredMinor,
        IEnumerable<string> candidateRoots, Func<string, string, bool>? architectureValidator = null)
    {
        if (!IsSupportedRid(rid) || requiredMajor <= 0 || requiredMinor < 0)
            return false;
        Func<string, string, bool> validateArchitecture = architectureValidator ?? MatchesBinaryArchitecture;
        string coreclrName = rid switch
        {
            WindowsX64 => "coreclr.dll",
            MacOsArm64 => "libcoreclr.dylib",
            _ => "libcoreclr.so"
        };
        string hostfxrName = rid switch
        {
            WindowsX64 => "hostfxr.dll",
            MacOsArm64 => "libhostfxr.dylib",
            _ => "libhostfxr.so"
        };

        StringComparer pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var seen = new HashSet<string>(pathComparer);
        foreach (string? candidate in candidateRoots)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;
            string root;
            try
            {
                root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                continue;
            }
            if (!seen.Add(root) || !Directory.Exists(root))
                continue;

            string sharedRoot = Path.Combine(root, "shared", "Microsoft.NETCore.App");
            string fxrRoot = Path.Combine(root, "host", "fxr");
            if (!Directory.Exists(sharedRoot) || !Directory.Exists(fxrRoot))
                continue;

            bool runtimeFound = false;
            foreach (string versionDir in EnumerateDirectoriesSafe(sharedRoot))
            {
                if (!TryParseStableVersion(Path.GetFileName(versionDir), out Version runtimeVersion))
                    continue;
                if (runtimeVersion.Major != requiredMajor || runtimeVersion.Minor < requiredMinor)
                    continue;
                string coreclrPath = Path.Combine(versionDir, coreclrName);
                if (File.Exists(coreclrPath) && validateArchitecture(coreclrPath, rid))
                {
                    runtimeFound = true;
                    break;
                }
            }
            if (!runtimeFound)
                continue;

            bool hostFound = false;
            foreach (string versionDir in EnumerateDirectoriesSafe(fxrRoot))
            {
                if (!TryParseStableMajor(Path.GetFileName(versionDir), out int fxrMajor) || fxrMajor < requiredMajor)
                    continue;
                if (File.Exists(Path.Combine(versionDir, hostfxrName)))
                {
                    hostFound = true;
                    break;
                }
            }
            if (hostFound)
                return true;
        }
        return false;
    }

    internal static bool MatchesBinaryArchitecture(string filePath, string rid)
    {
        try
        {
            if (!File.Exists(filePath))
                return false;
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < 4)
                return false;
            byte[] header = new byte[4];
            if (!TryReadExact(stream, 0, header))
                return false;
            return rid switch
            {
                WindowsX64 => IsPeAmd64(stream),
                LinuxX64 => IsElf64X86_64(stream, header),
                MacOsArm64 => IsMachOArm64(stream, header),
                _ => false
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsPeAmd64(FileStream stream)
    {
        byte[] dos = new byte[2];
        if (!TryReadExact(stream, 0, dos) || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
            return false;
        byte[] offsetBytes = new byte[4];
        if (!TryReadExact(stream, 0x3C, offsetBytes))
            return false;
        int peOffset = BinaryPrimitives.ReadInt32LittleEndian(offsetBytes);
        if (peOffset < 0)
            return false;
        byte[] signature = new byte[6];
        if (!TryReadExact(stream, peOffset, signature))
            return false;
        if (signature[0] != (byte)'P' || signature[1] != (byte)'E' || signature[2] != 0 || signature[3] != 0)
            return false;
        ushort machine = BinaryPrimitives.ReadUInt16LittleEndian(signature.AsSpan(4, 2));
        return machine == 0x8664;
    }

    private static bool IsElf64X86_64(FileStream stream, byte[] header)
    {
        if (header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
            return false;
        byte[] identification = new byte[2];
        if (!TryReadExact(stream, 4, identification) || identification[0] != 2)
            return false;
        byte[] machineBytes = new byte[2];
        if (!TryReadExact(stream, 18, machineBytes))
            return false;
        return BinaryPrimitives.ReadUInt16LittleEndian(machineBytes) == 0x003E;
    }

    private static bool IsMachOArm64(FileStream stream, byte[] header)
    {
        const uint MachMagic64 = 0xFEEDFACF;
        const uint FatMagic = 0xCAFEBABE;
        const uint Arm64CpuType = 0x0100000C;
        uint littleEndianMagic = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint bigEndianMagic = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (littleEndianMagic == MachMagic64)
        {
            byte[] cpuType = new byte[4];
            return TryReadExact(stream, 4, cpuType) &&
                BinaryPrimitives.ReadUInt32LittleEndian(cpuType) == Arm64CpuType;
        }
        if (bigEndianMagic == MachMagic64)
        {
            byte[] cpuType = new byte[4];
            return TryReadExact(stream, 4, cpuType) &&
                BinaryPrimitives.ReadUInt32BigEndian(cpuType) == Arm64CpuType;
        }
        bool bigEndianFat = bigEndianMagic == FatMagic;
        bool littleEndianFat = littleEndianMagic == FatMagic;
        if (!bigEndianFat && !littleEndianFat)
            return false;
        byte[] countBytes = new byte[4];
        if (!TryReadExact(stream, 4, countBytes))
            return false;
        uint sliceCount = bigEndianFat
            ? BinaryPrimitives.ReadUInt32BigEndian(countBytes)
            : BinaryPrimitives.ReadUInt32LittleEndian(countBytes);
        int limit = (int)Math.Min(sliceCount, 64u);
        byte[] entry = new byte[4];
        for (int index = 0; index < limit; index++)
        {
            long cpuOffset = 8L + (index * 20L);
            if (!TryReadExact(stream, cpuOffset, entry))
                return false;
            uint cpuType = bigEndianFat
                ? BinaryPrimitives.ReadUInt32BigEndian(entry)
                : BinaryPrimitives.ReadUInt32LittleEndian(entry);
            if (cpuType == Arm64CpuType)
                return true;
        }
        return false;
    }

    private static bool TryReadExact(FileStream stream, long offset, byte[] buffer)
    {
        if (offset < 0 || offset + buffer.Length > stream.Length)
            return false;
        stream.Position = offset;
        int read = 0;
        while (read < buffer.Length)
        {
            int count = stream.Read(buffer, read, buffer.Length - read);
            if (count == 0)
                return false;
            read += count;
        }
        return true;
    }

    private static bool IsSupportedRid(string rid) =>
        rid is WindowsX64 or MacOsArm64 or LinuxX64;

    private static List<string> CollectCandidateRoots(string rid)
    {
        var roots = new List<string>();
        if (rid is WindowsX64 or LinuxX64)
        {
            AddEnvironmentRoot(roots, "DOTNET_ROOT_X64");
            AddEnvironmentRoot(roots, "DOTNET_ROOT");
        }
        else if (rid is MacOsArm64)
        {
            AddEnvironmentRoot(roots, "DOTNET_ROOT_ARM64");
            AddEnvironmentRoot(roots, "DOTNET_ROOT");
        }

        if (rid == WindowsX64)
        {
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
                roots.Add(Path.Combine(programFiles, "dotnet"));
        }
        else if (rid == MacOsArm64)
        {
            roots.Add("/usr/local/share/dotnet");
        }
        else if (rid == LinuxX64)
        {
            roots.Add("/usr/share/dotnet");
            roots.Add("/usr/lib/dotnet");
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(profile))
                roots.Add(Path.Combine(profile, ".dotnet"));
            roots.Add("/snap/dotnet-sdk/current");
        }

        string? pathRoot = FindDotNetOnPath();
        if (!string.IsNullOrWhiteSpace(pathRoot))
            roots.Add(pathRoot);
        return roots;
    }

    private static void AddEnvironmentRoot(List<string> roots, string variable)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(value))
            roots.Add(value);
    }

    private static string? FindDotNetOnPath()
    {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
            return null;
        string executable = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
        foreach (string segment in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string directory = segment.Trim().Trim('"');
            if (directory.Length == 0)
                continue;
            string candidate;
            try
            {
                candidate = Path.Combine(directory, executable);
            }
            catch (ArgumentException)
            {
                continue;
            }
            if (!File.Exists(candidate))
                continue;
            string resolved = candidate;
            try
            {
                FileSystemInfo? target = File.ResolveLinkTarget(candidate, returnFinalTarget: true);
                if (target is not null)
                    resolved = target.FullName;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // A broken link is not a usable runtime root.
                continue;
            }
            return Path.GetDirectoryName(resolved);
        }
        return null;
    }

    private static IEnumerable<string> EnumerateDirectoriesSafe(string path)
    {
        try
        {
            return Directory.GetDirectories(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static bool TryParseStableVersion(string? name, out Version version)
    {
        version = new Version();
        if (string.IsNullOrEmpty(name) || name.Contains('-') || name.Contains('+'))
            return false;
        string[] parts = name.Split('.');
        if (parts.Length != 3)
            return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major) ||
            !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out int patch))
            return false;
        version = new Version(major, minor, patch);
        return true;
    }

    private static bool TryParseStableMajor(string? name, out int major)
    {
        major = 0;
        if (string.IsNullOrEmpty(name) || name.Contains('-') || name.Contains('+'))
            return false;
        string[] parts = name.Split('.');
        if (parts.Length is < 3 or > 4)
            return false;
        foreach (string part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                return false;
        }
        return int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out major);
    }
}
