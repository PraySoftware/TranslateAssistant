using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace TranslateAssistant.Core.Settings;

public sealed class AssistantCredentialStore
{
    private const string Service = "moe.praysoftware.translateassistant.deepseek";
    private const string Account = "deepseek";
    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int ItemNotFound = -25300;

    public string Load()
    {
        if (OperatingSystem.IsMacOS())
            return ReadKeychain();
        string path = CredentialPath();
        if (!File.Exists(path))
            return "";
        byte[] bytes = File.ReadAllBytes(path);
        if (OperatingSystem.IsWindows())
            bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    public void Save(string value)
    {
        value = value.Trim();
        if (value.Length > 512 || value.Any(character => character is < '!' or > '~'))
            throw new ArgumentException("API 密钥包含无效字符。");
        if (OperatingSystem.IsMacOS())
        {
            WriteKeychain(value);
            return;
        }
        string path = CredentialPath();
        if (value.Length == 0)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        if (OperatingSystem.IsWindows())
            bytes = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var output = new FileStream(temporary, options))
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string CredentialPath() => Path.Combine(Path.GetDirectoryName(AppSettingsStore.DefaultPath() ??
        throw new IOException("无法找到用户数据目录。"))!, "deepseek.credential");

    private static string ReadKeychain()
    {
        int result = Find(0, Service.Length, Service, Account.Length, Account, out int count, out nint data, out nint item);
        try
        {
            if (result == ItemNotFound)
                return "";
            Check(result);
            return Marshal.PtrToStringUTF8(data, count);
        }
        finally
        {
            if (data != 0) Free(0, data);
            if (item != 0) Release(item);
        }
    }

    private static void WriteKeychain(string password)
    {
        int result = Find(0, Service.Length, Service, Account.Length, Account, out _, out nint data, out nint item);
        try
        {
            if (result == ItemNotFound)
            {
                if (password.Length != 0)
                    Check(Add(0, Service.Length, Service, Account.Length, Account, password.Length, password, 0));
                return;
            }
            Check(result);
            Check(password.Length == 0 ? Delete(item) : Modify(item, 0, password.Length, password));
        }
        finally
        {
            if (data != 0) Free(0, data);
            if (item != 0) Release(item);
        }
    }

    private static void Check(int status)
    {
        if (status != 0)
            throw new IOException($"无法访问 macOS 钥匙串（{status}）。");
    }

    [DllImport(Security, EntryPoint = "SecKeychainFindGenericPassword")]
    private static extern int Find(nint keychain, int serviceCount, string service, int accountCount, string account,
        out int length, out nint password, out nint item);
    [DllImport(Security, EntryPoint = "SecKeychainAddGenericPassword")]
    private static extern int Add(nint keychain, int serviceCount, string service, int accountCount, string account,
        int length, string password, nint item);
    [DllImport(Security, EntryPoint = "SecKeychainItemModifyAttributesAndData")]
    private static extern int Modify(nint item, nint attributes, int length, string password);
    [DllImport(Security, EntryPoint = "SecKeychainItemDelete")]
    private static extern int Delete(nint item);
    [DllImport(Security, EntryPoint = "SecKeychainItemFreeContent")]
    private static extern int Free(nint attributes, nint data);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", EntryPoint = "CFRelease")]
    private static extern void Release(nint value);
}
