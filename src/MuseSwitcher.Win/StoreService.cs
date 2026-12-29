using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MuseSwitcher.Win;

public static class StoreService
{
    public static readonly HashSet<string> DeviceCredentialNames = new(StringComparer.Ordinal)
    {
        "__Host-hatch_one_tap",
        "hatch_native_auth_device",
        "hatch_gw",
        "datr"
    };

    public static readonly HashSet<string> ResetPreservedDeviceCookies = new(StringComparer.Ordinal)
    {
        "datr",
        "hatch_native_auth_device",
        "__Host-hatch_one_tap",
        "ig_did"
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions CookieJsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static List<Account> LoadAccounts()
    {
        AppPaths.EnsureDataDir();
        if (!File.Exists(AppPaths.AccountsFile))
        {
            return new List<Account>();
        }
        try
        {
            var json = File.ReadAllText(AppPaths.AccountsFile, Encoding.UTF8);
            return JsonSerializer.Deserialize<List<Account>>(json, JsonOpts) ?? new List<Account>();
        }
        catch
        {
            return new List<Account>();
        }
    }

    public static void SaveAccounts(IEnumerable<Account> accounts)
    {
        AppPaths.EnsureDataDir();
        var json = JsonSerializer.Serialize(accounts.ToList(), JsonOpts);
        File.WriteAllText(AppPaths.AccountsFile, json, new UTF8Encoding(false));
    }

    public static AppConfig LoadConfig()
    {
        AppPaths.EnsureDataDir();
        if (!File.Exists(AppPaths.ConfigFile))
        {
            return new AppConfig { KeepAlive = 1 };
        }
        try
        {
            var json = File.ReadAllText(AppPaths.ConfigFile, Encoding.UTF8);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOpts) ?? new AppConfig { KeepAlive = 1 };
        }
        catch
        {
            return new AppConfig { KeepAlive = 1 };
        }
    }

    public static void SaveConfig(AppConfig config)
    {
        AppPaths.EnsureDataDir();
        if (config.CookieDomains == null || config.CookieDomains.Count == 0)
        {
            config.CookieDomains = new List<string> { "muse.ai", "meta.com" };
        }
        var json = JsonSerializer.Serialize(config, JsonOpts);
        File.WriteAllText(AppPaths.ConfigFile, json, new UTF8Encoding(false));
    }

    public sealed class SyncMeta
    {
        public Dictionary<string, long> Deleted { get; set; } = new(StringComparer.Ordinal);
        public long LastSyncAt { get; set; }
        public long OrderUpdatedAt { get; set; }
    }

    public static SyncMeta LoadSyncMeta()
    {
        AppPaths.EnsureDataDir();
        if (!File.Exists(AppPaths.SyncMetaFile)) return new SyncMeta();
        try
        {
            var json = File.ReadAllText(AppPaths.SyncMetaFile, Encoding.UTF8);
            var m = JsonSerializer.Deserialize<SyncMeta>(json, JsonOpts);
            if (m != null)
            {
                m.Deleted ??= new Dictionary<string, long>(StringComparer.Ordinal);
                return m;
            }
        }
        catch { }
        return new SyncMeta();
    }

    public static void SaveSyncMeta(SyncMeta meta)
    {
        AppPaths.EnsureDataDir();
        var json = JsonSerializer.Serialize(meta, JsonOpts);
        File.WriteAllText(AppPaths.SyncMetaFile, json, new UTF8Encoding(false));
    }

    public static void RecordDeleted(string email, long? ts = null)
    {
        if (string.IsNullOrWhiteSpace(email)) return;
        var m = LoadSyncMeta();
        m.Deleted[email] = ts ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        SaveSyncMeta(m);
    }

    public static void ClearDeleted(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return;
        var m = LoadSyncMeta();
        if (m.Deleted.Remove(email)) SaveSyncMeta(m);
    }

    public static void TouchOrderUpdated(long? ts = null)
    {
        var m = LoadSyncMeta();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        m.OrderUpdatedAt = ts ?? Math.Max(now, m.OrderUpdatedAt + 1);
        SaveSyncMeta(m);
    }

    private static bool LooksLikeFilePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value.StartsWith('/') || value.StartsWith('~') || value.StartsWith(@"\\")) return true;
        if (value.Length >= 3 && char.IsLetter(value[0]) && value[1] == ':' && (value[2] == '\\' || value[2] == '/'))
        {
            return true;
        }
        return false;
    }

    private static string ExpandUserPath(string path)
    {
        var trimmed = path.Trim().Trim('"');
        if (trimmed.StartsWith('~'))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, trimmed[1..].TrimStart('/', '\\'));
        }
        return trimmed;
    }

    /// <summary>
    /// 支持四种导入格式：
    /// 1. /path/to/email.txt 或 C:\path\to\email.txt
    /// 2. 邮箱----cookie文件路径
    /// 3. 邮箱----取码链接
    /// 4. 邮箱----密码----client_id----refresh_token
    /// </summary>
    public static Account? ParseAccountLine(string rawLine)
    {
        var line = rawLine.Trim().Trim('"');
        if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#'))
        {
            return null;
        }

        if (!line.Contains("----", StringComparison.Ordinal) &&
            line.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) &&
            LooksLikeFilePath(line))
        {
            var path = ExpandUserPath(line);
            var emailFromName = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrWhiteSpace(emailFromName))
            {
                return new Account { Email = emailFromName, Type = "cookie", Secret = path };
            }
        }

        var parts = line.Split("----").Select(p => p.Trim()).ToArray();
        if (parts.Length < 2) return null;
        var email = parts[0];
        if (!email.Contains('@')) return null;

        if (parts.Length == 2)
        {
            var v = parts[1].Trim('"');
            if (LooksLikeFilePath(v))
            {
                return new Account { Email = email, Type = "cookie", Secret = ExpandUserPath(v) };
            }
            return new Account { Email = email, Type = "link", Secret = v };
        }

        if (parts.Length == 4)
        {
            return new Account
            {
                Email = email,
                Type = "oauth",
                Password = parts[1],
                ClientId = parts[2],
                RefreshToken = parts[3],
                Secret = ""
            };
        }

        return null;
    }

    public static List<CookieItem> LoadCookies(string? path, bool filterExpired = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return new List<CookieItem>();
        }
        try
        {
            var raw = File.ReadAllText(path, Encoding.UTF8);
            var start = raw.IndexOf('[');
            if (start < 0) return new List<CookieItem>();
            var items = JsonSerializer.Deserialize<List<CookieItem>>(raw[start..], CookieJsonOpts)
                        ?? new List<CookieItem>();
            if (!filterExpired) return items;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return items
                .Where(c => !string.IsNullOrEmpty(c.Name) && (c.Expires <= 0 || c.Expires > now))
                .Select(c =>
                {
                    c.Domain = string.IsNullOrWhiteSpace(c.Domain) ? "muse.ai" : c.Domain.Trim();
                    c.Path = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path;
                    return c;
                })
                .ToList();
        }
        catch
        {
            return new List<CookieItem>();
        }
    }

    public static string SerializeCookies(IEnumerable<CookieItem> cookies)
    {
        var sorted = cookies
            .OrderBy(c => c.Domain, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return JsonSerializer.Serialize(sorted, CookieJsonOpts);
    }

    public static void SaveCookies(string path, IEnumerable<CookieItem> cookies)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        File.WriteAllText(path, SerializeCookies(cookies), new UTF8Encoding(false));
    }

    public static DateTimeOffset? EarliestExpiry(string? path)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var min = LoadCookies(path)
            .Where(c => c.Expires > now)
            .Select(c => c.Expires)
            .DefaultIfEmpty(0)
            .Min();
        return min > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)min).ToLocalTime() : null;
    }

    public static (DateTimeOffset Date, string Name)? DeviceExpiry(string? path)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var hit = LoadCookies(path)
            .Where(c => DeviceCredentialNames.Contains(c.Name) && c.Expires > now)
            .OrderBy(c => c.Expires)
            .FirstOrDefault();
        if (hit == null) return null;
        return (DateTimeOffset.FromUnixTimeSeconds((long)hit.Expires).ToLocalTime(), hit.Name);
    }

    public static string NormalizedDomainKey(string domain, string name)
        => $"{domain.Trim().TrimStart('.').ToLowerInvariant()}|{name}";

    /// <summary>
    /// 清空重登时重建 runtime_cookies：以原始导入文件为准，若源文件缺失某些设备 ID cookie 则保留原有值。
    /// 不会改动 data\webdata\&lt;账号&gt;\localStorage.json（保留 hatch:debug:device-id）。
    /// </summary>
    public static int ResetRuntimeCookiePreservingDeviceIds(string email, string? sourceCookiePath)
    {
        var rtPath = AppPaths.RuntimeCookiePath(email);
        var savedDeviceCookies = LoadCookies(rtPath)
            .Where(c => ResetPreservedDeviceCookies.Contains(c.Name))
            .ToList();

        try
        {
            if (File.Exists(rtPath))
            {
                File.Delete(rtPath);
            }
        }
        catch
        {
            // Ignore locked/missing file
        }

        if (string.IsNullOrWhiteSpace(sourceCookiePath) || !File.Exists(sourceCookiePath))
        {
            return 0;
        }

        var merged = LoadCookies(sourceCookiePath);
        var srcKeys = new HashSet<string>(
            merged.Select(c => NormalizedDomainKey(c.Domain, c.Name)),
            StringComparer.Ordinal);

        foreach (var dc in savedDeviceCookies)
        {
            var key = NormalizedDomainKey(dc.Domain, dc.Name);
            if (!srcKeys.Contains(key))
            {
                merged.Add(dc);
                srcKeys.Add(key);
            }
        }

        if (merged.Count > 0)
        {
            SaveCookies(rtPath, merged);
        }
        AppPaths.Log($"{email}: reset runtime cookie (preserved device IDs, total={merged.Count})");
        return merged.Count;
    }

    public static string? ReadLocalStorageJson(string email)
    {
        var path = AppPaths.LocalStoragePath(email);
        if (!File.Exists(path)) return null;
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveLocalStorageJson(string email, string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "{}") return;
        try
        {
            var dir = AppPaths.AccountWebDataDir(email);
            Directory.CreateDirectory(dir);
            File.WriteAllText(AppPaths.LocalStoragePath(email), json, new UTF8Encoding(false));
        }
        catch
        {
            // Ignore IO errors
        }
    }

    public static string? GetSavedDeviceId(string email)
    {
        var raw = ReadLocalStorageJson(email);
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("hatch:debug:device-id", out var val) &&
                val.ValueKind == JsonValueKind.String)
            {
                return val.GetString();
            }
        }
        catch
        {
            // Ignore malformed JSON
        }
        return null;
    }

    public static void MergeDeviceId(string email, string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return;
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        var raw = ReadLocalStorageJson(email);
        if (!string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(raw);
                if (parsed != null) dict = parsed;
            }
            catch
            {
                dict = new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
        if (dict.TryGetValue("hatch:debug:device-id", out var existing) && existing == deviceId)
        {
            return;
        }
        dict["hatch:debug:device-id"] = deviceId;
        SaveLocalStorageJson(email, JsonSerializer.Serialize(dict, CookieJsonOpts));
    }
}
