using System.IO;
using System.Text;

namespace MuseSwitcher.Win;

/// <summary>
/// 应用数据目录（与 .exe 同级的 data\，所有账号、Cookie、WebView2 Profile 均保存在本地且不回写源文件）。
/// </summary>
public static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("MUSE_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(env))
            {
                return env;
            }
            var baseDir = AppContext.BaseDirectory;
            return Path.Combine(baseDir, "data");
        }
    }

    public static string AccountsFile => Path.Combine(DataDir, "accounts.json");
    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string QuotasFile => Path.Combine(DataDir, "quotas.json");
    public static string ActionCacheFile => Path.Combine(DataDir, "quota_action.txt");
    public static string RuntimeCookieDir => Path.Combine(DataDir, "runtime_cookies");
    public static string CookiesDir => Path.Combine(DataDir, "cookies");
    public static string ProfilesDir => Path.Combine(DataDir, "profiles");
    public static string WebDataDir => Path.Combine(DataDir, "webdata");
    public static string LogFile => Path.Combine(DataDir, "webview.log");

    public static void EnsureDataDir()
    {
        Directory.CreateDirectory(DataDir);
    }

    public static string SafeKey(string email)
    {
        var sb = new StringBuilder(email.Length);
        foreach (var ch in email)
        {
            sb.Append((char.IsLetterOrDigit(ch) || ch == '.' || ch == '-' || ch == '_') ? ch : '_');
        }
        var key = sb.ToString().TrimEnd('.');
        return string.IsNullOrEmpty(key) ? "account" : key;
    }

    /// <summary>
    /// 每个账号独立的 WebView2 userDataFolder（与原 Windows 版 data\profiles\ 命名一致）。
    /// </summary>
    public static string ProfileDirFor(string email)
        => Path.Combine(ProfilesDir, SafeKey(email));

    /// <summary>
    /// 每个账号独立的 localStorage.json 目录（保存 hatch:debug:device-id 等 muse.ai 标识）。
    /// </summary>
    public static string AccountWebDataDir(string email)
        => Path.Combine(WebDataDir, SafeKey(email));

    public static string LocalStoragePath(string email)
        => Path.Combine(AccountWebDataDir(email), "localStorage.json");

    public static string RuntimeCookiePath(string email)
        => Path.Combine(RuntimeCookieDir, SafeKey(email) + ".txt");

    public static string? EnsureRuntimeCookie(string email, string? sourcePath)
    {
        var dest = RuntimeCookiePath(email);
        if (!File.Exists(dest))
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return null;
            }
            Directory.CreateDirectory(RuntimeCookieDir);
            File.WriteAllText(dest, File.ReadAllText(sourcePath, Encoding.UTF8), new UTF8Encoding(false));
            Log($"{email}: init runtime cookie {dest}");
        }
        return dest;
    }

    public static void Log(string line)
    {
        try
        {
            EnsureDataDir();
            var text = $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}";
            lock (LogLock)
            {
                File.AppendAllText(LogFile, text, Encoding.UTF8);
            }
        }
        catch
        {
            // Ignore logging failures
        }
    }

    private static readonly object LogLock = new();
}
