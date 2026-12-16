using System.Buffers.Binary;
using TranslateAssistant.Core.Updates;

namespace TranslateAssistant.Tests;

public sealed class DotNetRuntimeDetectorTests
{
    [Fact]
    public void MissingDirectoriesReturnFalse()
    {
        using var files = new TestFiles();
        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime(
            "win-x64", 10, 0, [files.PathFor("missing"), files.PathFor("also-missing")]));
        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("win-x64", 10, 0, []));
        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("win-arm64"));
    }

    [Theory]
    [InlineData("win-x64", "coreclr.dll", "hostfxr.dll", "pe-amd64")]
    [InlineData("linux-x64", "libcoreclr.so", "libhostfxr.so", "elf-x64")]
    [InlineData("osx-arm64", "libcoreclr.dylib", "libhostfxr.dylib", "macho-arm64")]
    [InlineData("osx-arm64", "libcoreclr.dylib", "libhostfxr.dylib", "fat-arm64")]
    public void MatchingStableRuntimeWithHostFxrAndArchitectureReturnsTrue(string rid, string coreclrName,
        string hostfxrName, string architecture)
    {
        using var files = new TestFiles();
        string root = CreateRuntime(files, rid, "10.0.5", "10.0.5", coreclrName, hostfxrName,
            ArchitectureBytes(architecture));

        Assert.True(DotNetRuntimeDetector.HasCompatibleRuntime(rid, 10, 0, [root]));
    }

    [Theory]
    [InlineData("win-x64", "coreclr.dll", "hostfxr.dll", "pe-x86")]
    [InlineData("linux-x64", "libcoreclr.so", "libhostfxr.so", "elf-arm64")]
    [InlineData("osx-arm64", "libcoreclr.dylib", "libhostfxr.dylib", "macho-x64")]
    [InlineData("osx-arm64", "libcoreclr.dylib", "libhostfxr.dylib", "fat-x64")]
    public void WrongBinaryArchitectureReturnsFalse(string rid, string coreclrName, string hostfxrName,
        string architecture)
    {
        using var files = new TestFiles();
        string root = CreateRuntime(files, rid, "10.0.5", "10.0.5", coreclrName, hostfxrName,
            ArchitectureBytes(architecture));

        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime(rid, 10, 0, [root]));
    }

    [Theory]
    [InlineData("9.0.1")]
    [InlineData("10.0.0-preview.1")]
    [InlineData("10.0.0-rc.1")]
    public void OlderOrPrereleaseRuntimeReturnsFalse(string sharedVersion)
    {
        using var files = new TestFiles();
        string root = CreateRuntime(files, "win-x64", sharedVersion, "10.0.5", "coreclr.dll", "hostfxr.dll",
            ArchitectureBytes("pe-amd64"));

        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("win-x64", 10, 0, [root]));
    }

    [Fact]
    public void MissingCoreClrReturnsFalse()
    {
        using var files = new TestFiles();
        string root = files.PathFor("root");
        Directory.CreateDirectory(Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.5"));
        Directory.CreateDirectory(Path.Combine(root, "host", "fxr", "10.0.5"));
        File.WriteAllBytes(Path.Combine(root, "host", "fxr", "10.0.5", "hostfxr.dll"), [1, 2, 3, 4]);

        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("win-x64", 10, 0, [root]));
    }

    [Fact]
    public void MissingHostFxrReturnsFalse()
    {
        using var files = new TestFiles();
        string root = files.PathFor("root");
        string runtimeDir = Path.Combine(root, "shared", "Microsoft.NETCore.App", "10.0.5");
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllBytes(Path.Combine(runtimeDir, "coreclr.dll"), ArchitectureBytes("pe-amd64"));
        Directory.CreateDirectory(Path.Combine(root, "host", "fxr", "10.0.5"));

        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("win-x64", 10, 0, [root]));
    }

    [Fact]
    public void MinorRollForwardAcceptsNewerMinorVersion()
    {
        using var files = new TestFiles();
        string root = CreateRuntime(files, "linux-x64", "10.1.0", "10.1.0", "libcoreclr.so", "libhostfxr.so",
            ArchitectureBytes("elf-x64"));

        Assert.True(DotNetRuntimeDetector.HasCompatibleRuntime("linux-x64", 10, 0, [root]));
        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("linux-x64", 10, 2, [root]));
    }

    [Fact]
    public void PrereleaseHostFxrDoesNotSatisfyRequirement()
    {
        using var files = new TestFiles();
        string root = CreateRuntime(files, "linux-x64", "10.0.5", "10.0.0-preview.1", "libcoreclr.so",
            "libhostfxr.so", ArchitectureBytes("elf-x64"));

        Assert.False(DotNetRuntimeDetector.HasCompatibleRuntime("linux-x64", 10, 0, [root]));
    }

    private static string CreateRuntime(TestFiles files, string rid, string sharedVersion, string fxrVersion,
        string coreclrName, string hostfxrName, byte[] coreclrBytes)
    {
        string root = files.PathFor("root-" + rid + "-" + sharedVersion + "-" + fxrVersion);
        string runtimeDir = Path.Combine(root, "shared", "Microsoft.NETCore.App", sharedVersion);
        Directory.CreateDirectory(runtimeDir);
        File.WriteAllBytes(Path.Combine(runtimeDir, coreclrName), coreclrBytes);
        string fxrDir = Path.Combine(root, "host", "fxr", fxrVersion);
        Directory.CreateDirectory(fxrDir);
        File.WriteAllBytes(Path.Combine(fxrDir, hostfxrName), [1, 2, 3, 4]);
        return root;
    }

    private static byte[] ArchitectureBytes(string kind) => kind switch
    {
        "pe-amd64" => Pe(0x8664),
        "pe-x86" => Pe(0x014C),
        "elf-x64" => Elf(2, 0x003E),
        "elf-arm64" => Elf(2, 0x00B7),
        "macho-arm64" => MachO(0x0100000C),
        "macho-x64" => MachO(0x01000007),
        "fat-arm64" => FatMachO(0x0100000C),
        "fat-x64" => FatMachO(0x01000007),
        _ => throw new InvalidOperationException(kind)
    };

    private static byte[] Pe(ushort machine)
    {
        byte[] bytes = new byte[0x100];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0x3C, 4), 0x80);
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x84, 2), machine);
        return bytes;
    }

    private static byte[] Elf(byte elfClass, ushort machine)
    {
        byte[] bytes = new byte[64];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[4] = elfClass;
        bytes[5] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(18, 2), machine);
        return bytes;
    }

    private static byte[] MachO(uint cpuType)
    {
        byte[] bytes = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0, 4), 0xFEEDFACF);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4, 4), cpuType);
        return bytes;
    }

    private static byte[] FatMachO(uint cpuType)
    {
        byte[] bytes = new byte[8 + 20];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), 0xCAFEBABE);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4, 4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), cpuType);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12, 4), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20, 4), 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(24, 4), 0);
        return bytes;
    }
}
