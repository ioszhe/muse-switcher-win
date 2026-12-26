using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MuseSwitcher.Win;

/// <summary>
/// Muse 订阅额度查询：通过 Next.js Server Action 读取额度（仅发送 muse.ai 域名 Cookie），缓存到 data\quotas.json。
/// </summary>
public static partial class QuotaService
{
    private const string BaseUrl = "https://muse.ai";
    private const string DefaultActionId = "40c985ea28ddf1a46e03882544f090568fddef8571";

    private static readonly HttpClient Http = new(new HttpClientHandler
    {
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    })
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static Dictionary<string, QuotaInfo> LoadCached()
    {
        AppPaths.EnsureDataDir();
        if (!File.Exists(AppPaths.QuotasFile))
        {
            return new Dictionary<string, QuotaInfo>(StringComparer.Ordinal);
        }
        try
        {
            var json = File.ReadAllText(AppPaths.QuotasFile, Encoding.UTF8);
            return JsonSerializer.Deserialize<Dictionary<string, QuotaInfo>>(json, JsonOpts)
                   ?? new Dictionary<string, QuotaInfo>(StringComparer.Ordinal);
        }
        catch
        {
            return new Dictionary<string, QuotaInfo>(StringComparer.Ordinal);
        }
    }

    public static void SaveCached(Dictionary<string, QuotaInfo> quotas)
    {
        AppPaths.EnsureDataDir();
        File.WriteAllText(AppPaths.QuotasFile, JsonSerializer.Serialize(quotas, JsonOpts), new UTF8Encoding(false));
    }

    private static string LoadActionId()
    {
        try
        {
            if (File.Exists(AppPaths.ActionCacheFile))
            {
                var v = File.ReadAllText(AppPaths.ActionCacheFile, Encoding.UTF8).Trim();
                if (Regex.IsMatch(v, "^[0-9a-f]{32,64}$"))
                {
                    return v;
                }
            }
        }
        catch
        {
            // Ignore
        }
        return DefaultActionId;
    }

    private static void SaveActionId(string aid)
    {
        try
        {
            AppPaths.EnsureDataDir();
            File.WriteAllText(AppPaths.ActionCacheFile, aid, new UTF8Encoding(false));
        }
        catch
        {
            // Ignore
        }
    }

    private static HttpRequestMessage BuildRequest(HttpMethod method, string url, string cookie, string accept,
        string? body = null, string? nextAction = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.TryAddWithoutValidation("Origin", BaseUrl);
        req.Headers.TryAddWithoutValidation("Referer", BaseUrl + "/");
        req.Headers.TryAddWithoutValidation("Accept", accept);
        req.Headers.TryAddWithoutValidation("Sec-Ch-Ua", "\"Chromium\";v=\"136\", \"Google Chrome\";v=\"136\", \"Not.A/Brand\";v=\"99\"");
        req.Headers.TryAddWithoutValidation("Sec-Ch-Ua-Mobile", "?0");
        req.Headers.TryAddWithoutValidation("Sec-Ch-Ua-Platform", "\"Windows\"");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
        req.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
        req.Headers.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36");
        if (!string.IsNullOrEmpty(cookie))
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookie);
        }
        if (!string.IsNullOrEmpty(nextAction))
        {
            req.Headers.TryAddWithoutValidation("Next-Action", nextAction);
        }
        if (body != null)
        {
            req.Content = new StringContent(body, Encoding.UTF8, "text/plain");
        }
        return req;
    }

    private static async Task<(int Status, string Body)> SendAsync(HttpRequestMessage req)
    {
        try
        {
            using var resp = await Http.SendAsync(req).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return ((int)resp.StatusCode, text);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private static async Task<string?> DiscoverActionIdAsync(string cookie)
    {
        var (st, html) = await SendAsync(BuildRequest(HttpMethod.Get, BaseUrl + "/", cookie, "text/html"))
            .ConfigureAwait(false);
        if (st != 200) return null;

        var scriptMatches = ScriptSrcRegex().Matches(html)
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .Take(120)
            .ToList();

        var actionRegex = ActionRefRegex();
        foreach (var sp in scriptMatches)
        {
            var url = sp.StartsWith('/') ? BaseUrl + sp : sp;
            var (jsStatus, js) = await SendAsync(BuildRequest(HttpMethod.Get, url, cookie, "*/*"))
                .ConfigureAwait(false);
            if (jsStatus != 200) continue;
            var m = actionRegex.Match(js);
            if (m.Success)
            {
                var aid = m.Groups[1].Value;
                SaveActionId(aid);
                return aid;
            }
        }
        return null;
    }

    private static QuotaInfo? ExtractSubscription(string body)
    {
        foreach (var rawLine in body.Split('\n'))
        {
            var s = rawLine.Trim();
            var prefixMatch = RscPrefixRegex().Match(s);
            if (prefixMatch.Success)
            {
                s = s[prefixMatch.Length..];
            }
            if (!s.StartsWith('{')) continue;

            try
            {
                using var doc = JsonDocument.Parse(s);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                if (!doc.RootElement.TryGetProperty("subscription", out var sub) ||
                    sub.ValueKind != JsonValueKind.Object) continue;
                if (!sub.TryGetProperty("usage", out var usage) ||
                    usage.ValueKind != JsonValueKind.Object) continue;

                return FormatResult(sub, usage);
            }
            catch
            {
                // Ignore non-JSON lines
            }
        }
        return null;
    }

    private static string GetStr(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static QuotaInfo FormatResult(JsonElement sub, JsonElement usage)
    {
        var state = GetStr(usage, "state");
        var status = GetStr(usage, "quotaStatus");
        var tierName = sub.TryGetProperty("tier", out var tier) && tier.ValueKind == JsonValueKind.Object
            ? GetStr(tier, "name")
            : "";
        var plan = GetStr(sub, "usageRowLabel");
        if (string.IsNullOrEmpty(plan)) plan = string.IsNullOrEmpty(tierName) ? "订阅额度" : tierName;

        string text;
        int? percent = null;
        if (state == "UNLIMITED")
        {
            text = "无限额度";
        }
        else if (usage.TryGetProperty("percentUsed", out var pctEl) && pctEl.ValueKind == JsonValueKind.Number)
        {
            var pct = Math.Clamp((int)Math.Round(pctEl.GetDouble()), 0, 100);
            var label = GetStr(sub, "usageRowValueLabel");
            text = string.IsNullOrEmpty(label) ? $"{pct}% used" : label;
            percent = Math.Max(0, 100 - pct);
        }
        else if (status == "DEPLETED")
        {
            var label = GetStr(sub, "usageRowValueLabel");
            text = string.IsNullOrEmpty(label) ? "已用尽" : label;
            percent = 0;
        }
        else
        {
            var label = GetStr(sub, "usageRowValueLabel");
            text = string.IsNullOrEmpty(label) ? "额度充足" : label;
        }

        return new QuotaInfo
        {
            Ok = true,
            Plan = plan,
            Text = text,
            Percent = percent,
            Detail = GetStr(sub, "statusSubtitle"),
            Extra = GetStr(sub, "topupRowValueLabel"),
            Status = string.IsNullOrEmpty(status) ? state : status,
            Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        };
    }

    public static async Task<QuotaInfo> FetchQuotaAsync(string? cookiePath)
    {
        if (string.IsNullOrWhiteSpace(cookiePath) || !File.Exists(cookiePath))
        {
            return new QuotaInfo { Ok = false, Error = "无 cookie 文件" };
        }
        var cookies = StoreService.LoadCookies(cookiePath);
        if (cookies.Count == 0)
        {
            return new QuotaInfo { Ok = false, Error = "无有效 cookie" };
        }
        var museCookies = cookies
            .Where(c => string.IsNullOrWhiteSpace(c.Domain) ||
                        c.Domain.Contains("muse.ai", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (museCookies.Count == 0)
        {
            return new QuotaInfo { Ok = false, Error = "无有效 muse.ai cookie" };
        }

        var cookieHeader = string.Join("; ", museCookies.Select(c => $"{c.Name}={c.Value}"));
        var aid = LoadActionId();
        var lastStatus = -1;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var req = BuildRequest(HttpMethod.Post, BaseUrl + "/", cookieHeader,
                "text/x-component", "[{\"includeAgreement\":true}]", aid);
            var (st, body) = await SendAsync(req).ConfigureAwait(false);
            lastStatus = st;
            if (st == 200)
            {
                var info = ExtractSubscription(body);
                return info ?? new QuotaInfo { Ok = false, Error = "额度响应解析失败" };
            }
            if (st is 401 or 403)
            {
                return new QuotaInfo { Ok = false, Error = "登录态已失效" };
            }
            if (st == 409 && attempt == 0)
            {
                var fresh = await DiscoverActionIdAsync(cookieHeader).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(fresh) && fresh != aid)
                {
                    aid = fresh;
                    continue;
                }
                aid = DefaultActionId;
                continue;
            }
            await Task.Delay(400).ConfigureAwait(false);
        }

        return new QuotaInfo { Ok = false, Error = $"额度请求失败 (HTTP {lastStatus})" };
    }

    public static async Task<(Dictionary<string, QuotaInfo> Quotas, int Updated, int Failed)> RefreshAllAsync(
        IEnumerable<Account> accounts)
    {
        var cached = LoadCached();
        var targets = accounts
            .Where(a => a.Type == "cookie")
            .Select(a => (a.Email, Path: AppPaths.EnsureRuntimeCookie(a.Email, a.Secret) ?? a.Secret))
            .ToList();

        var updated = 0;
        var failed = 0;
        using var sem = new SemaphoreSlim(4);
        var tasks = targets.Select(async t =>
        {
            await sem.WaitAsync().ConfigureAwait(false);
            try
            {
                var res = await FetchQuotaAsync(t.Path).ConfigureAwait(false);
                return (t.Email, res);
            }
            finally
            {
                sem.Release();
            }
        });

        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        foreach (var (email, res) in results)
        {
            if (res.Ok)
            {
                cached[email] = res;
                updated++;
            }
            else
            {
                failed++;
            }
        }
        SaveCached(cached);
        return (cached, updated, failed);
    }

    [GeneratedRegex("<script[^>]+src=\"([^\"]+\\.js)\"", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptSrcRegex();

    [GeneratedRegex("createServerReference\\(\"([0-9a-f]{32,64})\"[^)]*?\"fetchSubscriptionAction\"")]
    private static partial Regex ActionRefRegex();

    [GeneratedRegex("^\\d+:")]
    private static partial Regex RscPrefixRegex();
}
