using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MuseSwitcher.Win;

public sealed class WebDavConfig
{
    public string Url { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string RemotePath { get; set; } = "MuseSwitcher/accounts.musesync";
    public string SyncPassword { get; set; } = "";
    public string DeviceName { get; set; } = DefaultDeviceName;
    public long LastSyncAt { get; set; }

    public static string DefaultDeviceName =>
        string.IsNullOrWhiteSpace(Environment.MachineName) ? "Windows" : Environment.MachineName.Trim();

    public string EffectiveDeviceName =>
        string.IsNullOrWhiteSpace(DeviceName) ? DefaultDeviceName : DeviceName.Trim();

    public bool IsReady =>
        !string.IsNullOrWhiteSpace(Url) &&
        !string.IsNullOrWhiteSpace(RemotePath) &&
        SyncPassword.Length >= 4;

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static WebDavConfig Load()
    {
        try
        {
            if (File.Exists(AppPaths.WebDavFile))
            {
                var cfg = JsonSerializer.Deserialize<WebDavConfig>(File.ReadAllText(AppPaths.WebDavFile, Encoding.UTF8), JsonOpts);
                if (cfg != null)
                {
                    if (string.IsNullOrWhiteSpace(cfg.RemotePath)) cfg.RemotePath = "MuseSwitcher/accounts.musesync";
                    if (string.IsNullOrWhiteSpace(cfg.DeviceName)) cfg.DeviceName = DefaultDeviceName;
                    return cfg;
                }
            }
        }
        catch { }
        return new WebDavConfig();
    }

    public void Save()
    {
        AppPaths.EnsureDataDir();
        if (string.IsNullOrWhiteSpace(RemotePath)) RemotePath = "MuseSwitcher/accounts.musesync";
        if (string.IsNullOrWhiteSpace(DeviceName)) DeviceName = DefaultDeviceName;
        File.WriteAllText(AppPaths.WebDavFile, JsonSerializer.Serialize(this, JsonOpts), new UTF8Encoding(false));
    }

    public string? NormalizedBaseUrl()
    {
        var raw = (Url ?? "").Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        if (!raw.Contains("://", StringComparison.Ordinal)) raw = "https://" + raw;
        if (!raw.EndsWith('/')) raw += "/";
        return Uri.TryCreate(raw, UriKind.Absolute, out _) ? raw : null;
    }

    public string[] PathSegments() => (RemotePath ?? "")
        .Trim()
        .Replace('\\', '/')
        .Split('/', StringSplitOptions.RemoveEmptyEntries)
        .Where(s => s != "." && s != "..")
        .ToArray();

    public Uri? TargetUri()
    {
        var baseUrl = NormalizedBaseUrl();
        var segs = PathSegments();
        if (baseUrl == null || segs.Length == 0) return null;
        var full = baseUrl + string.Join("/", segs.Select(Uri.EscapeDataString));
        return Uri.TryCreate(full, UriKind.Absolute, out var uri) ? uri : null;
    }

    public List<Uri> ParentDirUris()
    {
        var list = new List<Uri>();
        var baseUrl = NormalizedBaseUrl();
        var segs = PathSegments();
        if (baseUrl == null || segs.Length <= 1) return list;
        var cur = baseUrl;
        for (int i = 0; i < segs.Length - 1; i++)
        {
            cur += Uri.EscapeDataString(segs[i]) + "/";
            if (Uri.TryCreate(cur, UriKind.Absolute, out var u)) list.Add(u);
        }
        return list;
    }
}

/// <summary>
/// 与 Mac / iOS / Android 字节级一致的跨端加密信封：
/// "MSYNC01\0" (8B) + salt (16B) + nonce (12B) + AES-256-GCM(gzip(json)) + tag (16B)
/// KDF: PBKDF2-HMAC-SHA256, 100000 iterations, 32B key, AAD = magic
/// </summary>
public static class MuseSyncCrypto
{
    private static readonly byte[] Magic = { 0x4D, 0x53, 0x59, 0x4E, 0x43, 0x30, 0x31, 0x00 };
    private const int SaltLen = 16;
    private const int NonceLen = 12;
    private const int TagLen = 16;
    private const int Iterations = 100_000;

    private static byte[] DeriveKey(string password, byte[] salt)
        => Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] GzipCompress(byte[] input)
    {
        using var bos = new MemoryStream();
        using (var gz = new GZipStream(bos, CompressionLevel.Optimal, leaveOpen: true))
        {
            gz.Write(input, 0, input.Length);
        }
        return bos.ToArray();
    }

    private static byte[] GzipDecompress(byte[] input)
    {
        using var bis = new MemoryStream(input);
        using var gz = new GZipStream(bis, CompressionMode.Decompress);
        using var bos = new MemoryStream();
        gz.CopyTo(bos);
        return bos.ToArray();
    }

    public static byte[] Encrypt(byte[] jsonBytes, string password)
    {
        if (password.Length < 4) throw new InvalidOperationException("请先设置至少 4 位的同步加密密码");
        var compressed = GzipCompress(jsonBytes);
        var salt = RandomNumberGenerator.GetBytes(SaltLen);
        var nonce = RandomNumberGenerator.GetBytes(NonceLen);
        var key = DeriveKey(password, salt);
        var ciphertext = new byte[compressed.Length];
        var tag = new byte[TagLen];
        using (var aes = new AesGcm(key, TagLen))
        {
            aes.Encrypt(nonce, compressed, ciphertext, tag, Magic);
        }
        var output = new byte[Magic.Length + SaltLen + NonceLen + ciphertext.Length + TagLen];
        var offset = 0;
        Buffer.BlockCopy(Magic, 0, output, offset, Magic.Length); offset += Magic.Length;
        Buffer.BlockCopy(salt, 0, output, offset, SaltLen); offset += SaltLen;
        Buffer.BlockCopy(nonce, 0, output, offset, NonceLen); offset += NonceLen;
        Buffer.BlockCopy(ciphertext, 0, output, offset, ciphertext.Length); offset += ciphertext.Length;
        Buffer.BlockCopy(tag, 0, output, offset, TagLen);
        return output;
    }

    public static byte[] Decrypt(byte[] blob, string password)
    {
        if (password.Length < 4) throw new InvalidOperationException("请先设置至少 4 位的同步加密密码");
        var minLen = Magic.Length + SaltLen + NonceLen + TagLen;
        if (blob.Length <= minLen || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            throw new InvalidOperationException("远端文件不是有效的 .musesync 同步包");
        }
        var offset = Magic.Length;
        var salt = blob.AsSpan(offset, SaltLen).ToArray(); offset += SaltLen;
        var nonce = blob.AsSpan(offset, NonceLen).ToArray(); offset += NonceLen;
        var cipherLen = blob.Length - offset - TagLen;
        var ciphertext = blob.AsSpan(offset, cipherLen).ToArray(); offset += cipherLen;
        var tag = blob.AsSpan(offset, TagLen).ToArray();
        var key = DeriveKey(password, salt);
        try
        {
            var compressed = new byte[cipherLen];
            using (var aes = new AesGcm(key, TagLen))
            {
                aes.Decrypt(nonce, ciphertext, tag, compressed, Magic);
            }
            return GzipDecompress(compressed);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("解密失败：同步加密密码不正确或文件已损坏", ex);
        }
    }
}

public sealed class SyncMergeResult
{
    public List<Account> Accounts { get; init; } = new();
    public AppConfig Config { get; init; } = new();
    public Dictionary<string, QuotaInfo> Quotas { get; init; } = new(StringComparer.Ordinal);
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Removed { get; init; }
    public int Skipped { get; init; }
    public bool OrderChanged { get; init; }
    public List<string> ChangedEmails { get; init; } = new();
    public long LastSyncAt { get; init; }
    public string Summary => $"新增 {Added} · 更新 {Updated} · 删除 {Removed} · 无变化 {Skipped}" + (OrderChanged ? " · 顺序已更新" : "");
}

public static class WebDavSyncService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    private static void ApplyAuth(HttpRequestMessage req, WebDavConfig cfg)
    {
        var user = (cfg.Username ?? "").Trim();
        if (!string.IsNullOrEmpty(user) || !string.IsNullOrEmpty(cfg.Password))
        {
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{cfg.Password}"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        req.Headers.UserAgent.ParseAdd("MuseSwitcher-Win/2.0");
    }

    private static string StatusError(int code, string action) => code switch
    {
        401 => "HTTP 401：用户名或应用密码错误（坚果云需使用「应用密码」）",
        403 => "HTTP 403：没有访问权限",
        404 => "HTTP 404：路径不存在",
        409 => "HTTP 409：远端目录冲突，请检查 WebDAV 地址",
        _ => $"HTTP {code}：{action}失败"
    };

    public static async Task<string> TestConnectionAsync(WebDavConfig cfg)
    {
        var baseUrl = cfg.NormalizedBaseUrl() ?? throw new InvalidOperationException("WebDAV 地址无效");
        using var req = new HttpRequestMessage(new HttpMethod("PROPFIND"), baseUrl);
        req.Headers.Add("Depth", "0");
        ApplyAuth(req, cfg);
        using var resp = await Http.SendAsync(req);
        var code = (int)resp.StatusCode;
        if (code is >= 200 and <= 299) return $"连接成功（HTTP {code}）";
        throw new InvalidOperationException(StatusError(code, "连接检查"));
    }

    public static async Task<byte[]?> DownloadAsync(WebDavConfig cfg)
    {
        var target = cfg.TargetUri() ?? throw new InvalidOperationException("WebDAV 地址或远程路径无效");
        using var req = new HttpRequestMessage(HttpMethod.Get, target);
        req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        ApplyAuth(req, cfg);
        using var resp = await Http.SendAsync(req);
        var code = (int)resp.StatusCode;
        if (code == 404) return null;
        if (code is < 200 or > 299) throw new InvalidOperationException(StatusError(code, "下载"));
        return await resp.Content.ReadAsByteArrayAsync();
    }

    public static async Task UploadAsync(WebDavConfig cfg, byte[] data)
    {
        var target = cfg.TargetUri() ?? throw new InvalidOperationException("WebDAV 地址或远程路径无效");
        foreach (var dir in cfg.ParentDirUris())
        {
            using var mk = new HttpRequestMessage(new HttpMethod("MKCOL"), dir);
            ApplyAuth(mk, cfg);
            using var mkResp = await Http.SendAsync(mk);
            var mkCode = (int)mkResp.StatusCode;
            if (mkCode is not (>= 200 and <= 399 or 405 or 409))
            {
                throw new InvalidOperationException(StatusError(mkCode, "创建目录"));
            }
        }
        using var put = new HttpRequestMessage(HttpMethod.Put, target)
        {
            Content = new ByteArrayContent(data)
        };
        put.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        ApplyAuth(put, cfg);
        using var resp = await Http.SendAsync(put);
        var code = (int)resp.StatusCode;
        if (code is < 200 or > 299) throw new InvalidOperationException(StatusError(code, "上传"));
    }

    private static long FileMTime(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return 0;
        return new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeSeconds();
    }

    private static void SetFileMTime(string path, long ts)
    {
        if (ts <= 0 || !File.Exists(path)) return;
        try { File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeSeconds(ts).UtcDateTime); } catch { }
    }

    public static byte[] BuildManifest(List<Account> accounts, AppConfig config, Dictionary<string, QuotaInfo> quotas, string deviceName, bool bumpOrder)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var meta = StoreService.LoadSyncMeta();
        if (bumpOrder || meta.OrderUpdatedAt <= 0)
        {
            meta.OrderUpdatedAt = Math.Max(now, meta.OrderUpdatedAt + 1);
            StoreService.SaveSyncMeta(meta);
        }

        var accArr = new JsonArray();
        var orderArr = new JsonArray();
        foreach (var a in accounts)
        {
            if (a.Type == "blank") continue;
            orderArr.Add(a.Email);
            var site = string.IsNullOrWhiteSpace(a.Site) ? "muse" : a.Site!;
            var o = new JsonObject
            {
                ["email"] = a.Email,
                ["type"] = a.Type,
                ["profileId"] = a.ProfileId,
                ["lastUsed"] = a.LastUsed,
                ["updatedAt"] = a.UpdatedAt > 0 ? a.UpdatedAt : a.LastUsed,
                ["site"] = site
            };
            if (!string.IsNullOrWhiteSpace(a.Name)) o["name"] = a.Name;
            if (!string.IsNullOrWhiteSpace(a.CreatedBy)) o["createdBy"] = a.CreatedBy;
            if (!string.IsNullOrWhiteSpace(a.HomeUrl)) o["homeUrl"] = a.HomeUrl;
            if (site == "google")
            {
                var apps = new JsonArray();
                if (a.GoogleApps != null) foreach (var app in a.GoogleApps) apps.Add(app);
                o["googleApps"] = apps;
            }
            if (!string.IsNullOrWhiteSpace(a.Password)) o["password"] = a.Password;
            if (!string.IsNullOrWhiteSpace(a.ClientId)) o["client_id"] = a.ClientId;
            if (!string.IsNullOrWhiteSpace(a.RefreshToken)) o["refresh_token"] = a.RefreshToken;

            if (a.Type == "cookie")
            {
                var rt = AppPaths.RuntimeCookiePath(a.Email);
                var best = File.Exists(rt) ? rt : (File.Exists(a.Secret) ? a.Secret : null);
                var cookies = best != null ? StoreService.LoadCookies(best, filterExpired: false) : new List<CookieItem>();
                var cArr = new JsonArray();
                foreach (var c in cookies)
                {
                    var co = new JsonObject
                    {
                        ["name"] = c.Name,
                        ["value"] = c.Value,
                        ["domain"] = c.Domain,
                        ["path"] = c.Path,
                        ["expires"] = c.Expires,
                        ["httpOnly"] = c.HttpOnly,
                        ["secure"] = c.Secure
                    };
                    if (!string.IsNullOrWhiteSpace(c.SameSite)) co["sameSite"] = c.SameSite;
                    cArr.Add(co);
                }
                o["cookies"] = cArr;
                o["cookieUpdatedAt"] = FileMTime(best);
                if (site == "muse")
                {
                    var lsRaw = StoreService.ReadLocalStorageJson(a.Email);
                    if (!string.IsNullOrWhiteSpace(lsRaw))
                    {
                        try { o["localStorage"] = JsonNode.Parse(lsRaw); } catch { }
                    }
                }
            }
            else if (a.Type == "link" && !string.IsNullOrWhiteSpace(a.Secret) && !Path.IsPathRooted(a.Secret))
            {
                o["secretInline"] = a.Secret;
            }

            if (quotas.TryGetValue(a.Email, out var q) && q.Ts > 0)
            {
                var qo = new JsonObject
                {
                    ["ok"] = q.Ok,
                    ["plan"] = q.Plan,
                    ["text"] = q.Text,
                    ["percent"] = q.Percent.HasValue ? JsonValue.Create(q.Percent.Value) : null,
                    ["detail"] = q.Detail,
                    ["extra"] = q.Extra,
                    ["status"] = q.Status,
                    ["ts"] = q.Ts
                };
                if (!string.IsNullOrWhiteSpace(q.Source)) qo["source"] = q.Source;
                o["quota"] = qo;
            }
            accArr.Add(o);
        }

        var delObj = new JsonObject();
        foreach (var (k, v) in meta.Deleted) if (v > 0) delObj[k] = v;

        var domArr = new JsonArray();
        foreach (var d in config.CookieDomains ?? new List<string> { "muse.ai", "meta.com" }) domArr.Add(d);

        var root = new JsonObject
        {
            ["version"] = 1,
            ["exportedAt"] = now,
            ["device"] = "win",
            ["deviceName"] = string.IsNullOrWhiteSpace(deviceName) ? WebDavConfig.DefaultDeviceName : deviceName.Trim(),
            ["config"] = new JsonObject
            {
                ["KeepAlive"] = config.KeepAlive,
                ["CookieDomains"] = domArr
            },
            ["accounts"] = accArr,
            ["order"] = orderArr,
            ["orderUpdatedAt"] = meta.OrderUpdatedAt,
            ["deleted"] = delObj
        };
        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    public static SyncMergeResult MergeManifest(byte[] remoteBytes, List<Account> localAccounts, AppConfig localConfig, Dictionary<string, QuotaInfo> localQuotas, bool applyRemoteOrderIfUntracked)
    {
        var remote = JsonNode.Parse(remoteBytes)?.AsObject() ?? throw new InvalidOperationException("同步包格式无效");
        var remoteArr = remote["accounts"]?.AsArray() ?? throw new InvalidOperationException("同步包格式无效");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var meta = StoreService.LoadSyncMeta();
        var localDeleted = new Dictionary<string, long>(meta.Deleted, StringComparer.Ordinal);
        var remoteDeleted = new Dictionary<string, long>(StringComparer.Ordinal);
        if (remote["deleted"] is JsonObject rdObj)
        {
            foreach (var kv in rdObj)
            {
                var ts = kv.Value?.GetValue<long>() ?? 0;
                if (ts > 0)
                {
                    remoteDeleted[kv.Key] = ts;
                    if (!localDeleted.TryGetValue(kv.Key, out var curTs) || ts > curTs) localDeleted[kv.Key] = ts;
                }
            }
        }

        var quotas = new Dictionary<string, QuotaInfo>(localQuotas, StringComparer.Ordinal);
        var changedEmails = new List<string>();
        int added = 0, updated = 0, removed = 0, skipped = 0;

        var merged = new List<Account>();
        foreach (var a in localAccounts)
        {
            if (a.Type == "blank") { merged.Add(a); continue; }
            var delTs = remoteDeleted.TryGetValue(a.Email, out var dt) ? dt : 0;
            var best = a.Type == "cookie" ? (File.Exists(AppPaths.RuntimeCookiePath(a.Email)) ? AppPaths.RuntimeCookiePath(a.Email) : a.Secret) : null;
            var localTs = Math.Max(a.UpdatedAt, Math.Max(a.LastUsed, FileMTime(best)));
            if (delTs > 0 && delTs > localTs)
            {
                quotas.Remove(a.Email);
                changedEmails.Add(a.Email);
                removed++;
                continue;
            }
            merged.Add(a);
        }

        var byEmail = new Dictionary<string, Account>(StringComparer.Ordinal);
        foreach (var a in merged) byEmail[a.Email] = a;

        foreach (var node in remoteArr)
        {
            if (node is not JsonObject r) continue;
            var em = (r["email"]?.GetValue<string>() ?? "").Trim();
            var rType = (r["type"]?.GetValue<string>() ?? "cookie").Trim();
            if (string.IsNullOrEmpty(em) || rType == "blank") continue;

            var rUpdated = GetLong(r, "updatedAt");
            if (rUpdated <= 0) rUpdated = GetLong(r, "lastUsed");
            var rLastUsed = GetLong(r, "lastUsed");
            var rCookieTs = GetLong(r, "cookieUpdatedAt");
            var lDelTs = localDeleted.TryGetValue(em, out var ldt) ? ldt : 0;
            if (lDelTs > 0 && lDelTs > Math.Max(rUpdated, Math.Max(rLastUsed, rCookieTs)))
            {
                skipped++;
                continue;
            }

            var rSite = (r["site"]?.GetValue<string>() ?? "muse").Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(rSite)) rSite = "muse";
            var rHome = (r["homeUrl"]?.GetValue<string>() ?? "").Trim();
            var rName = (r["name"]?.GetValue<string>() ?? "").Trim();
            var rCreatedBy = (r["createdBy"]?.GetValue<string>() ?? "").Trim();
            var rApps = r["googleApps"] is JsonArray aa
                ? aa.Select(x => (x?.GetValue<string>() ?? "").Trim().ToLowerInvariant()).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList()
                : null;
            var rCookies = ParseCookies(r["cookies"] as JsonArray);
            var rLs = r["localStorage"] as JsonObject;
            var rQuota = ParseQuota(r["quota"] as JsonObject);

            if (!byEmail.TryGetValue(em, out var existing))
            {
                var newSecret = "";
                if (rType == "cookie")
                {
                    var src = AppPaths.SourceCookiePath(em);
                    var rt = AppPaths.RuntimeCookiePath(em);
                    StoreService.SaveCookies(src, rCookies);
                    StoreService.SaveCookies(rt, rCookies);
                    SetFileMTime(src, rCookieTs);
                    SetFileMTime(rt, rCookieTs);
                    newSecret = src;
                    if (rSite == "muse" && rLs is { Count: > 0 }) StoreService.SaveLocalStorageJson(em, rLs.ToJsonString());
                }
                else if (rType == "link")
                {
                    newSecret = r["secretInline"]?.GetValue<string>() ?? r["secret"]?.GetValue<string>() ?? "";
                }

                var created = new Account
                {
                    Email = em,
                    Type = rType,
                    Secret = newSecret,
                    ProfileId = r["profileId"]?.GetValue<string>() ?? "",
                    LastUsed = rLastUsed,
                    UpdatedAt = rUpdated > 0 ? rUpdated : now,
                    Name = string.IsNullOrEmpty(rName) ? null : rName,
                    CreatedBy = string.IsNullOrEmpty(rCreatedBy) ? null : rCreatedBy,
                    Site = rSite,
                    HomeUrl = string.IsNullOrEmpty(rHome) ? null : rHome,
                    GoogleApps = rSite == "google" ? rApps : null,
                    Password = NullIfEmpty(r["password"]?.GetValue<string>()),
                    ClientId = NullIfEmpty(r["client_id"]?.GetValue<string>()),
                    RefreshToken = NullIfEmpty(r["refresh_token"]?.GetValue<string>())
                };
                merged.Add(created);
                byEmail[em] = created;
                if (lDelTs > 0 && Math.Max(rUpdated, Math.Max(rLastUsed, rCookieTs)) >= lDelTs) localDeleted.Remove(em);
                if (rQuota != null && rQuota.Ts > 0) quotas[em] = rQuota;
                changedEmails.Add(em);
                added++;
            }
            else
            {
                var changed = false;
                var lUpdated = Math.Max(existing.UpdatedAt, existing.LastUsed);
                var remoteNewer = rUpdated > lUpdated;
                if (rLastUsed > existing.LastUsed) { existing.LastUsed = rLastUsed; changed = true; }
                if (remoteNewer)
                {
                    existing.Name = string.IsNullOrEmpty(rName) ? null : rName;
                    existing.Site = rSite;
                    existing.HomeUrl = string.IsNullOrEmpty(rHome) ? null : rHome;
                    existing.GoogleApps = rSite == "google" ? rApps : null;
                    var pid = r["profileId"]?.GetValue<string>();
                    if (!string.IsNullOrEmpty(pid)) existing.ProfileId = pid;
                    var pw = NullIfEmpty(r["password"]?.GetValue<string>()); if (pw != null) existing.Password = pw;
                    var cid = NullIfEmpty(r["client_id"]?.GetValue<string>()); if (cid != null) existing.ClientId = cid;
                    var rt = NullIfEmpty(r["refresh_token"]?.GetValue<string>()); if (rt != null) existing.RefreshToken = rt;
                    existing.UpdatedAt = rUpdated;
                    changed = true;
                }
                else
                {
                    if (string.IsNullOrEmpty(existing.Name) && !string.IsNullOrEmpty(rName)) { existing.Name = rName; changed = true; }
                    if (string.IsNullOrEmpty(existing.Site)) { existing.Site = rSite; changed = true; }
                    if (string.IsNullOrEmpty(existing.HomeUrl) && !string.IsNullOrEmpty(rHome)) { existing.HomeUrl = rHome; changed = true; }
                }
                if (string.IsNullOrEmpty(existing.CreatedBy) && !string.IsNullOrEmpty(rCreatedBy))
                {
                    existing.CreatedBy = rCreatedBy;
                    changed = true;
                }

                if (rType == "cookie" && rCookies.Count > 0)
                {
                    var rt = AppPaths.RuntimeCookiePath(em);
                    var best = File.Exists(rt) ? rt : existing.Secret;
                    var lCookieTs = FileMTime(best);
                    var lCookies = File.Exists(best) ? StoreService.LoadCookies(best, filterExpired: false) : new List<CookieItem>();
                    if (lCookies.Count == 0 || rCookieTs > lCookieTs + 2)
                    {
                        var src = AppPaths.SourceCookiePath(em);
                        StoreService.SaveCookies(src, rCookies);
                        StoreService.SaveCookies(rt, rCookies);
                        SetFileMTime(src, rCookieTs);
                        SetFileMTime(rt, rCookieTs);
                        existing.Secret = src;
                        changed = true;
                    }
                }

                if (rSite == "muse" && rLs is { Count: > 0 })
                {
                    var curRaw = StoreService.ReadLocalStorageJson(em);
                    var mergedLs = new JsonObject();
                    if (!string.IsNullOrWhiteSpace(curRaw))
                    {
                        try { if (JsonNode.Parse(curRaw) is JsonObject o) mergedLs = o; } catch { }
                    }
                    var lsChanged = false;
                    foreach (var kv in rLs)
                    {
                        if (!mergedLs.ContainsKey(kv.Key) || (remoteNewer && mergedLs[kv.Key]?.ToJsonString() != kv.Value?.ToJsonString()))
                        {
                            mergedLs[kv.Key] = kv.Value?.DeepClone();
                            lsChanged = true;
                        }
                    }
                    if (lsChanged) { StoreService.SaveLocalStorageJson(em, mergedLs.ToJsonString()); changed = true; }
                }

                if (rQuota != null && rQuota.Ts > (quotas.TryGetValue(em, out var lq) ? lq.Ts : 0))
                {
                    quotas[em] = rQuota;
                    changed = true;
                }

                if (changed) { changedEmails.Add(em); updated++; } else skipped++;
            }
        }

        // 合并账号顺序
        var orderChanged = false;
        var rOrder = new List<string>();
        if (remote["order"] is JsonArray oa && oa.Count > 0)
        {
            foreach (var n in oa) { var s = (n?.GetValue<string>() ?? "").Trim(); if (!string.IsNullOrEmpty(s)) rOrder.Add(s); }
        }
        else
        {
            foreach (var n in remoteArr)
            {
                if (n is JsonObject r && (r["type"]?.GetValue<string>() ?? "cookie") != "blank")
                {
                    var s = (r["email"]?.GetValue<string>() ?? "").Trim();
                    if (!string.IsNullOrEmpty(s)) rOrder.Add(s);
                }
            }
        }
        var rOrderTs = GetLong(remote, "orderUpdatedAt");
        var newOrderTs = meta.OrderUpdatedAt;
        if (rOrder.Count > 0 && (rOrderTs > meta.OrderUpdatedAt || (applyRemoteOrderIfUntracked && rOrderTs == 0 && meta.OrderUpdatedAt == 0)))
        {
            var before = merged.Select(a => a.Email).ToList();
            var rank = rOrder.Select((e, i) => (e, i)).GroupBy(x => x.e).ToDictionary(g => g.Key, g => g.First().i, StringComparer.Ordinal);
            var nonBlank = merged.Where(a => a.Type != "blank").ToList();
            var blanks = merged.Where(a => a.Type == "blank").ToList();
            var pos = nonBlank.Select((a, i) => (a.Email, i)).ToDictionary(x => x.Email, x => x.i, StringComparer.Ordinal);
            merged = nonBlank
                .OrderBy(a => rank.ContainsKey(a.Email) ? 0 : 1)
                .ThenBy(a => rank.TryGetValue(a.Email, out var ri) ? ri : pos[a.Email])
                .Concat(blanks)
                .ToList();
            if (!merged.Select(a => a.Email).SequenceEqual(before)) orderChanged = true;
            if (rOrderTs > newOrderTs) newOrderTs = rOrderTs;
        }

        // 合并 CookieDomains
        var domains = new List<string>(localConfig.CookieDomains ?? new List<string> { "muse.ai", "meta.com" });
        if (remote["config"]?["CookieDomains"] is JsonArray da)
        {
            foreach (var d in da)
            {
                var t = (d?.GetValue<string>() ?? "").Trim();
                if (!string.IsNullOrEmpty(t) && !domains.Contains(t)) domains.Add(t);
            }
        }
        localConfig.CookieDomains = domains.Count > 0 ? domains : new List<string> { "muse.ai", "meta.com" };

        StoreService.SaveAccounts(merged);
        StoreService.SaveConfig(localConfig);
        QuotaService.SaveCached(quotas);
        meta.Deleted = localDeleted;
        meta.LastSyncAt = now;
        meta.OrderUpdatedAt = newOrderTs;
        StoreService.SaveSyncMeta(meta);

        return new SyncMergeResult
        {
            Accounts = merged,
            Config = localConfig,
            Quotas = quotas,
            Added = added,
            Updated = updated,
            Removed = removed,
            Skipped = skipped,
            OrderChanged = orderChanged,
            ChangedEmails = changedEmails,
            LastSyncAt = now
        };
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static long GetLong(JsonObject o, string key)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n == null) return 0;
        try { return n.GetValue<long>(); }
        catch
        {
            try { return (long)n.GetValue<double>(); } catch { return 0; }
        }
    }

    private static List<CookieItem> ParseCookies(JsonArray? arr)
    {
        var list = new List<CookieItem>();
        if (arr == null) return list;
        foreach (var node in arr)
        {
            if (node is not JsonObject o) continue;
            var name = (o["name"]?.GetValue<string>() ?? "").Trim();
            if (string.IsNullOrEmpty(name)) continue;
            double exp = -1;
            if (o.TryGetPropertyValue("expires", out var e1) && e1 != null) try { exp = e1.GetValue<double>(); } catch { }
            else if (o.TryGetPropertyValue("expirationDate", out var e2) && e2 != null) try { exp = e2.GetValue<double>(); } catch { }
            var domain = (o["domain"]?.GetValue<string>() ?? "muse.ai").Trim();
            var path = (o["path"]?.GetValue<string>() ?? "/").Trim();
            var ss = o["sameSite"]?.GetValue<string>();
            list.Add(new CookieItem
            {
                Name = name,
                Value = o["value"]?.GetValue<string>() ?? "",
                Domain = string.IsNullOrEmpty(domain) ? "muse.ai" : domain,
                Path = string.IsNullOrEmpty(path) ? "/" : path,
                Expires = exp,
                HttpOnly = o["httpOnly"]?.GetValue<bool>() ?? false,
                Secure = o["secure"]?.GetValue<bool>() ?? false,
                SameSite = string.IsNullOrWhiteSpace(ss) || ss == "null" ? null : ss
            });
        }
        return list;
    }

    private static QuotaInfo? ParseQuota(JsonObject? o)
    {
        if (o == null) return null;
        var ts = GetLong(o, "ts");
        if (ts <= 0) return null;
        int? pct = null;
        if (o.TryGetPropertyValue("percent", out var pn) && pn != null) try { pct = pn.GetValue<int>(); } catch { }
        return new QuotaInfo
        {
            Ok = o["ok"]?.GetValue<bool>() ?? true,
            Plan = o["plan"]?.GetValue<string>() ?? "",
            Text = o["text"]?.GetValue<string>() ?? "",
            Percent = pct,
            Detail = o["detail"]?.GetValue<string>() ?? "",
            Extra = o["extra"]?.GetValue<string>() ?? "",
            Status = o["status"]?.GetValue<string>() ?? "",
            Source = NullIfEmpty(o["source"]?.GetValue<string>()),
            Ts = ts
        };
    }

    public static void ShowSyncDialog(
        Window owner,
        Func<Task> persistAllLiveAsync,
        Func<List<Account>> getAccounts,
        Func<AppConfig> getConfig,
        Func<Dictionary<string, QuotaInfo>> getQuotas,
        Action<SyncMergeResult> onMerged,
        Action<string> onStatus)
    {
        var cfg = WebDavConfig.Load();
        var win = new Window
        {
            Title = "WebDAV 账号同步",
            Owner = owner,
            Width = 520,
            Height = 470,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xFF)),
            FontFamily = owner.FontFamily
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        var lastLabel = cfg.LastSyncAt > 0
            ? DateTimeOffset.FromUnixTimeSeconds(cfg.LastSyncAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
            : "从未同步";
        root.Children.Add(new TextBlock { Text = "WebDAV 账号同步", FontSize = 15, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock
        {
            Text = $"与 Mac / iOS / Android 共用 AES-256-GCM 加密包 · 上次：{lastLabel}",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            Margin = new Thickness(0, 2, 0, 10)
        });

        TextBox AddLabeledBox(string label, string value, string? rightBtnText = null, Action? onRight = null)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
            dp.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)) });
            if (rightBtnText != null && onRight != null)
            {
                var rb = new Button { Content = rightBtnText, FontSize = 10, Padding = new Thickness(6, 0, 6, 0), Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0x6B, 0xE0)), Cursor = System.Windows.Input.Cursors.Hand };
                DockPanel.SetDock(rb, Dock.Right);
                rb.HorizontalAlignment = HorizontalAlignment.Right;
                rb.Click += (_, _) => onRight();
                dp.Children.Add(rb);
            }
            root.Children.Add(dp);
            var tb = new TextBox { Text = value, Height = 26, VerticalContentAlignment = VerticalAlignment.Center };
            root.Children.Add(tb);
            return tb;
        }

        TextBox? urlBox = null;
        TextBox? pathBox = null;
        urlBox = AddLabeledBox("WebDAV 地址", cfg.Url, "填入坚果云模板", () =>
        {
            urlBox!.Text = "https://dav.jianguoyun.com/dav/";
            if (string.IsNullOrWhiteSpace(pathBox?.Text)) pathBox!.Text = "MuseSwitcher/accounts.musesync";
        });
        var userBox = AddLabeledBox("用户名", cfg.Username);
        root.Children.Add(new TextBlock { Text = "WebDAV 密码 / 应用密码", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)), Margin = new Thickness(0, 4, 0, 2) });
        var pwBox = new PasswordBox { Password = cfg.Password, Height = 26 };
        root.Children.Add(pwBox);
        pathBox = AddLabeledBox("远程文件路径", cfg.RemotePath);
        var devBox = AddLabeledBox("本机名称（记录账号创建来源）", cfg.EffectiveDeviceName);
        root.Children.Add(new TextBlock { Text = "同步加密密码（至少 4 位，各端一致）", FontSize = 10.5, Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)), Margin = new Thickness(0, 4, 0, 2) });
        var syncPwBox = new PasswordBox { Password = cfg.SyncPassword, Height = 26 };
        root.Children.Add(syncPwBox);

        var msgText = new TextBlock { FontSize = 11, Margin = new Thickness(0, 10, 0, 8), TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37)) };
        root.Children.Add(msgText);

        WebDavConfig Capture()
        {
            var c = new WebDavConfig
            {
                Url = (urlBox.Text ?? "").Trim(),
                Username = (userBox.Text ?? "").Trim(),
                Password = pwBox.Password ?? "",
                RemotePath = string.IsNullOrWhiteSpace(pathBox.Text) ? "MuseSwitcher/accounts.musesync" : pathBox.Text.Trim(),
                DeviceName = string.IsNullOrWhiteSpace(devBox.Text) ? WebDavConfig.DefaultDeviceName : devBox.Text.Trim(),
                SyncPassword = syncPwBox.Password ?? "",
                LastSyncAt = cfg.LastSyncAt
            };
            c.Save();
            cfg = c;
            return c;
        }

        var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
        var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
        var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var testBtn = new Button { Content = "测试连接", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
        var saveBtn = new Button { Content = "保存", Height = 28, Padding = new Thickness(10, 0, 10, 0) };
        var forceBtn = new Button { Content = "覆盖上传", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
        var pullBtn = new Button { Content = "拉取合并", Height = 28, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
        var pushBtn = new Button { Content = "推送合并", Height = 28, Padding = new Thickness(12, 0, 12, 0), IsDefault = true };

        void SetBusy(bool busy)
        {
            testBtn.IsEnabled = !busy;
            saveBtn.IsEnabled = !busy;
            forceBtn.IsEnabled = !busy;
            pullBtn.IsEnabled = !busy;
            pushBtn.IsEnabled = !busy;
        }

        testBtn.Click += async (_, _) =>
        {
            var c = Capture();
            SetBusy(true); msgText.Foreground = Brushes.DimGray; msgText.Text = "正在测试连接...";
            try
            {
                var r = await TestConnectionAsync(c);
                msgText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)); msgText.Text = r;
            }
            catch (Exception ex) { msgText.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); msgText.Text = ex.Message; }
            finally { SetBusy(false); }
        };

        saveBtn.Click += (_, _) =>
        {
            Capture();
            msgText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)); msgText.Text = "配置已保存在本机";
        };

        pullBtn.Click += async (_, _) =>
        {
            var c = Capture();
            if (!c.IsReady) { msgText.Foreground = Brushes.Red; msgText.Text = "请填写 WebDAV 地址、路径和至少 4 位同步密码"; return; }
            SetBusy(true); msgText.Foreground = Brushes.DimGray; msgText.Text = "正在从 WebDAV 拉取...";
            try
            {
                var blob = await DownloadAsync(c) ?? throw new InvalidOperationException("远端尚无同步文件（请先推送）");
                var json = await Task.Run(() => MuseSyncCrypto.Decrypt(blob, c.SyncPassword));
                var r = MergeManifest(json, getAccounts(), getConfig(), getQuotas(), applyRemoteOrderIfUntracked: true);
                c.LastSyncAt = r.LastSyncAt; c.Save();
                onMerged(r);
                var m = $"拉取成功（{r.Summary}）";
                msgText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)); msgText.Text = m;
                onStatus(m);
            }
            catch (Exception ex) { msgText.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); msgText.Text = ex.Message; }
            finally { SetBusy(false); }
        };

        async Task DoPushAsync(bool force)
        {
            var c = Capture();
            if (!c.IsReady) { msgText.Foreground = Brushes.Red; msgText.Text = "请填写 WebDAV 地址、路径和至少 4 位同步密码"; return; }
            SetBusy(true); msgText.Foreground = Brushes.DimGray; msgText.Text = force ? "正在覆盖上传..." : "正在保存 Cookie 并合并上传...";
            try
            {
                await persistAllLiveAsync();
                var prefix = "首次上传成功：";
                if (!force)
                {
                    var existing = await DownloadAsync(c);
                    if (existing != null)
                    {
                        var json = await Task.Run(() => MuseSyncCrypto.Decrypt(existing, c.SyncPassword));
                        var r = MergeManifest(json, getAccounts(), getConfig(), getQuotas(), applyRemoteOrderIfUntracked: false);
                        onMerged(r);
                        prefix = $"合并（{r.Summary}）并";
                    }
                }
                else prefix = "覆盖上传成功：";

                var curAccs = getAccounts();
                var raw = BuildManifest(curAccs, getConfig(), getQuotas(), c.EffectiveDeviceName, bumpOrder: force);
                var enc = await Task.Run(() => MuseSyncCrypto.Encrypt(raw, c.SyncPassword));
                await UploadAsync(c, enc);
                var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                c.LastSyncAt = ts; c.Save();
                var cnt = curAccs.Count(a => a.Type != "blank");
                var m = $"{prefix}已上传 {cnt} 个账号（{enc.Length / 1024.0:F1} KB）";
                msgText.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)); msgText.Text = m;
                onStatus(m);
            }
            catch (Exception ex) { msgText.Foreground = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26)); msgText.Text = ex.Message; }
            finally { SetBusy(false); }
        }

        pushBtn.Click += async (_, _) => await DoPushAsync(false);
        forceBtn.Click += async (_, _) =>
        {
            var r = MessageBox.Show(win, $"将直接用本机账号与顺序覆盖远端「{pathBox.Text}」，不合并远端独有账号。", "确认覆盖远端同步包？", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (r == MessageBoxResult.OK) await DoPushAsync(true);
        };

        leftBtns.Children.Add(testBtn);
        leftBtns.Children.Add(saveBtn);
        rightBtns.Children.Add(forceBtn);
        rightBtns.Children.Add(pullBtn);
        rightBtns.Children.Add(pushBtn);
        DockPanel.SetDock(leftBtns, Dock.Left);
        DockPanel.SetDock(rightBtns, Dock.Right);
        row.Children.Add(leftBtns);
        row.Children.Add(rightBtns);
        root.Children.Add(row);

        win.Content = root;
        win.ShowDialog();
    }
}
