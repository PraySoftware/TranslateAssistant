using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TranslateAssistant.Core.Assistant;

namespace TranslateAssistant.Core.Settings;

public sealed class AssistantCredentialStore
{
    private const string Service = "moe.praysoftware.translateassistant.deepseek";
    private const string Legacy = "deepseek";
    private const string Providers = "ai-providers";
    private readonly string? directory;
    private bool migrating;

    public AssistantCredentialStore() { }
    internal AssistantCredentialStore(string directory) => this.directory = directory;

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    private const int ItemNotFound = -25300;

    // Keep the ordered list and its credentials together, outside settings.json and project files.
    private const string Prefix = "providers-v1:";
    // Older versions treat everything in the legacy slot as a DeepSeek bearer token.
    public AiProvider[] LoadProviders()
    {
        string saved = Load(Providers);
        if (saved.Length != 0)
        {
            if (!saved.StartsWith(Prefix, StringComparison.Ordinal)) throw new InvalidDataException("AI 服务配置无效。");
            return Decode(saved);
        }
        string key = Load(Legacy);
        migrating = key.Length > 0;
        return Decode(key);
    }

    public void SaveProviders(AiProvider[] providers)
    {
        Save(Providers, Encode(providers));
        if (migrating)
        {
            Save(Legacy, "");
            migrating = false;
        }
    }

    internal static string Encode(AiProvider[] providers)
    {
        if (providers.Any(p => !p.IsValid())) throw new InvalidDataException("AI 服务配置无效。");
        return Prefix + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(providers));
    }

    internal static AiProvider[] Decode(string value)
    {
        if (!value.StartsWith(Prefix, StringComparison.Ordinal)) return [AiProvider.DeepSeek(value)];
        try
        {
            var items = JsonSerializer.Deserialize<AiProvider[]>(Convert.FromBase64String(value[Prefix.Length..]));
            if (items is null || items.Any(p => p is null || !p.IsValid())) throw new InvalidDataException("AI 服务配置无效。");
            return items;
        }
        catch (Exception e) when (e is FormatException or JsonException)
        { throw new InvalidDataException("AI 服务配置无效。", e); }
    }

    private string Load(string account)
    {
        if (OperatingSystem.IsMacOS())
            return ReadKeychain(account);
        string path = CredentialPath(account);
        if (!File.Exists(path))
            return "";
        byte[] bytes = File.ReadAllBytes(path);
        if (OperatingSystem.IsWindows())
            bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }

    private void Save(string account, string value)
    {
        value = value.Trim();
        if (value.Length > 1024 * 1024 || value.Any(character => character is < '!' or > '~'))
            throw new ArgumentException("API 密钥包含无效字符。");
        if (OperatingSystem.IsMacOS())
        {
            WriteKeychain(account, value);
            return;
        }
        string path = CredentialPath(account);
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

    private string CredentialPath(string account) => Path.Combine(directory ?? Path.GetDirectoryName(AppSettingsStore.DefaultPath() ??
        throw new IOException("无法找到用户数据目录。"))!, account + ".credential");

    private static string ReadKeychain(string account)
    {
        int result = Find(0, Service.Length, Service, account.Length, account, out int count, out nint data, out nint item);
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

    private static void WriteKeychain(string account, string password)
    {
        int result = Find(0, Service.Length, Service, account.Length, account, out _, out nint data, out nint item);
        try
        {
            if (result == ItemNotFound)
            {
                if (password.Length != 0)
                    Check(Add(0, Service.Length, Service, account.Length, account, password.Length, password, 0));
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
