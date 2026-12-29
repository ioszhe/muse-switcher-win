using System.IO;
using System.Text;

namespace MuseSwitcher.Win;

/// <summary>
/// 应用数据目录（遵循 Windows 规范：%LOCALAPPDATA%\MuseSwitcher\data\，支持 MUSE_DATA_DIR 覆盖）。
/// 若新目录尚无数据且旧版 .exe 同级 data\ 存在，会自动执行一次性复制迁移（保留旧目录备份）。
/// </summary>
public static class AppPaths
{
    private static bool _migrationChecked;
    private static readonly object MigrationLock = new();

    private static string LegacyDataDir => Path.Combine(AppContext.BaseDirectory, "data");

    public static string DataDir
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("MUSE_DATA_DIR");
            var isEnvOverride = !string.IsNullOrWhiteSpace(env);
            string target;
            if (isEnvOverride)
            {
                target = env!;
            }
            else
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrWhiteSpace(localAppData))
                {
                    target = LegacyDataDir;
                }
                else
                {
                    target = Path.Combine(localAppData, "MuseSwitcher", "data");
                }
            }

            if (!isEnvOverride && !_migrationChecked)
            {
                lock (MigrationLock)
                {
                    if (!_migrationChecked)
                    {
                        _migrationChecked = true;
                        MigrateLegacyIfNeeded(LegacyDataDir, target);
                    }
                }
            }
            return target;
        }
    }

    private static void MigrateLegacyIfNeeded(string legacyDir, string targetDir)
    {
        try
        {
            var legacyFull = Path.GetFullPath(legacyDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var targetFull = Path.GetFullPath(targetDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(legacyFull, targetFull, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var targetAccounts = Path.Combine(targetFull, "accounts.json");
            var legacyAccounts = Path.Combine(legacyFull, "accounts.json");
            if (File.Exists(targetAccounts) || !File.Exists(legacyAccounts))
            {
                return;
            }
            Directory.CreateDirectory(targetFull);
            CopyDirectoryRecursive(legacyFull, targetFull);

            // 重写 accounts.json 中指向旧 data\ 目录的 secret 路径
            var oldPrefix = legacyFull + Path.DirectorySeparatorChar;
            var newPrefix = targetFull + Path.DirectorySeparatorChar;
            var raw = File.ReadAllText(targetAccounts, Encoding.UTF8);
            var updated = raw.Replace(
                oldPrefix.Replace("\\", "\\\\"),
                newPrefix.Replace("\\", "\\\\"),
                StringComparison.OrdinalIgnoreCase);
            if (!string.Equals(raw, updated, StringComparison.Ordinal))
            {
                File.WriteAllText(targetAccounts, updated, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Ignore migration errors; app will start cleanly with target directory
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var destFile = Path.Combine(destinationDir, Path.GetFileName(file));
            if (!File.Exists(destFile))
            {
                File.Copy(file, destFile, overwrite: false);
            }
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
        {
            var destSub = Path.Combine(destinationDir, Path.GetFileName(dir));
            CopyDirectoryRecursive(dir, destSub);
        }
    }

    public static string AccountsFile => Path.Combine(DataDir, "accounts.json");
    public static string ConfigFile => Path.Combine(DataDir, "config.json");
    public static string QuotasFile => Path.Combine(DataDir, "quotas.json");
    public static string SyncMetaFile => Path.Combine(DataDir, "sync_meta.json");
    public static string WebDavFile => Path.Combine(DataDir, "webdav.json");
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

    /// <summary>
    /// 原始导出/转换 cookie 文件路径（与 Mac 版一致，保留 @._-）。
    /// </summary>
    public static string SourceCookiePath(string email)
    {
        var sb = new StringBuilder(email.Length);
        foreach (var ch in email)
        {
            sb.Append((char.IsLetterOrDigit(ch) || ch == '@' || ch == '.' || ch == '_' || ch == '-') ? ch : '_');
        }
        var key = sb.ToString().TrimEnd('.');
        return Path.Combine(CookiesDir, (string.IsNullOrEmpty(key) ? "account" : key) + ".txt");
    }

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
