using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MuseSwitcher.Win;

/// <summary>
/// 单账号隔离 WebView2 会话：独立 userDataFolder + Cookie 自动落盘 + 仅在 muse.ai 域名下读写 localStorage.json。
/// </summary>
public sealed class IsolatedSession : INotifyPropertyChanged, IDisposable
{
    private const string MuseUrl = "https://muse.ai/";
    private const string PendingClearFileName = ".pending_clear";

    private readonly List<PopupWindow> _popups = new();
    private readonly Dispatcher _dispatcher;
    private readonly bool _deleteTempFolderOnDispose;
    private CoreWebView2Environment? _env;
    private DispatcherTimer? _loginCheckTimer;
    private int _loginCheckAttempt;
    private bool _disposed;
    private bool _initialized;

    private string _currentUrl = "";
    private bool _canGoBack;
    private bool _canGoForward;
    private bool _isLoading;

    public string Email { get; }
    public string AccountLabel { get; }
    public string? CookiePath { get; }
    public bool IsBlank { get; }
    public string UserDataFolder { get; }
    public WebView2 WebView { get; }

    public string CurrentUrl
    {
        get => _currentUrl;
        private set => SetField(ref _currentUrl, value);
    }

    public bool CanGoBack
    {
        get => _canGoBack;
        private set => SetField(ref _canGoBack, value);
    }

    public bool CanGoForward
    {
        get => _canGoForward;
        private set => SetField(ref _canGoForward, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetField(ref _isLoading, value);
    }

    public Action<bool>? OnLoginChecked { get; set; }
    public Action<string>? OnError { get; set; }
    public Action<string>? OnStatus { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IsolatedSession(string email, string accountLabel, string? cookiePath = null, bool isBlank = false)
    {
        Email = email;
        AccountLabel = accountLabel;
        CookiePath = cookiePath;
        IsBlank = isBlank;
        _dispatcher = Application.Current.Dispatcher;

        if (isBlank)
        {
            UserDataFolder = Path.Combine(Path.GetTempPath(), "MuseSwitcherBlank", AppPaths.SafeKey(email));
            _deleteTempFolderOnDispose = true;
        }
        else
        {
            UserDataFolder = AppPaths.ProfileDirFor(email);
            _deleteTempFolderOnDispose = false;
        }

        WebView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
    }

    public static void MarkPendingClear(string email)
    {
        try
        {
            var dir = AppPaths.ProfileDirFor(email);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, PendingClearFileName), "1");
        }
        catch
        {
            // Ignore
        }
    }

    public async Task InitializeAndStartAsync(string? initialUrl = null)
    {
        if (_disposed || _initialized) return;
        Directory.CreateDirectory(UserDataFolder);

        _env = await CoreWebView2Environment.CreateAsync(null, UserDataFolder);
        await WebView.EnsureCoreWebView2Async(_env);
        var core = WebView.CoreWebView2;

        core.Settings.AreDefaultScriptDialogsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = true;

        core.SourceChanged += (_, _) =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                CurrentUrl = core.Source ?? "";
                CanGoBack = core.CanGoBack;
                CanGoForward = core.CanGoForward;
            });
        };

        core.HistoryChanged += (_, _) =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                CanGoBack = core.CanGoBack;
                CanGoForward = core.CanGoForward;
            });
        };

        core.NavigationStarting += (_, e) =>
        {
            _dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                IsLoading = true;
                if (!string.IsNullOrEmpty(e.Uri)) CurrentUrl = e.Uri;
            });
        };

        core.NavigationCompleted += async (_, e) =>
        {
            if (_disposed) return;
            await _dispatcher.InvokeAsync(() =>
            {
                IsLoading = false;
                if (!string.IsNullOrEmpty(core.Source)) CurrentUrl = core.Source;
                CanGoBack = core.CanGoBack;
                CanGoForward = core.CanGoForward;
            });

            if (!e.IsSuccess && e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
            {
                var msg = $"加载失败: {e.WebErrorStatus}";
                AppPaths.Log($"{Email}: {msg}");
                OnError?.Invoke(msg);
                return;
            }

            await AutoPersistAsync();
            ScheduleLoginCheck();
        };

        core.NewWindowRequested += Core_NewWindowRequested;
        core.DownloadStarting += HandleDownloadStarting;

        // 仅在 muse.ai 域名下恢复保存的 localStorage（保留 hatch:debug:device-id）
        if (!IsBlank)
        {
            var savedLs = StoreService.ReadLocalStorageJson(Email);
            if (!string.IsNullOrWhiteSpace(savedLs))
            {
                var escapedJson = JsonSerializer.Serialize(savedLs);
                var restoreScript =
                    $"try{{if(location.hostname.indexOf('muse.ai')>=0){{var d=JSON.parse({escapedJson});Object.keys(d).forEach(function(k){{localStorage.setItem(k,d[k]);}});}}}}catch(e){{}}";
                await core.AddScriptToExecuteOnDocumentCreatedAsync(restoreScript);
            }
        }

        // 检查是否有待执行的「清空重登」清理标记：仅清理 Cookie 和缓存，保留 localStorage
        var marker = Path.Combine(UserDataFolder, PendingClearFileName);
        if (!IsBlank && File.Exists(marker))
        {
            try
            {
                await core.Profile.ClearBrowsingDataAsync(
                    CoreWebView2BrowsingDataKinds.Cookies |
                    CoreWebView2BrowsingDataKinds.DiskCache |
                    CoreWebView2BrowsingDataKinds.CacheStorage |
                    CoreWebView2BrowsingDataKinds.ServiceWorkers |
                    CoreWebView2BrowsingDataKinds.FileSystems);
                AppPaths.Log($"{Email}: cleared cookies/cache (localStorage & device-id preserved)");
            }
            catch (Exception ex)
            {
                AppPaths.Log($"{Email}: ClearBrowsingDataAsync failed: {ex.Message}");
                core.CookieManager.DeleteAllCookies();
            }
            try { File.Delete(marker); } catch { }
        }

        _initialized = true;

        if (!IsBlank)
        {
            await PrepareCookiesAsync();
            if (!string.IsNullOrWhiteSpace(initialUrl) &&
                (initialUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 initialUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
            {
                if (!Navigate(initialUrl)) LoadMuse();
            }
            else
            {
                LoadMuse();
            }
        }
    }

    private void Core_NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (_disposed || _env == null) return;
        e.Handled = true;
        var deferral = e.GetDeferral();
        _ = OpenPopupAsync(e, deferral);
    }

    private async Task OpenPopupAsync(CoreWebView2NewWindowRequestedEventArgs e, CoreWebView2Deferral deferral)
    {
        try
        {
            if (_env == null || _disposed) return;
            var popup = new PopupWindow(_env, e.Uri, AccountLabel, this);
            popup.Closed += (_, _) =>
            {
                _popups.Remove(popup);
                _ = AutoPersistCookiesOnlyAsync();
            };
            _popups.Add(popup);
            popup.Show();

            var core = await popup.EnsureInitializedAsync();
            if (core != null)
            {
                core.NewWindowRequested += Core_NewWindowRequested;
                core.DownloadStarting += HandleDownloadStarting;
                e.NewWindow = core;
            }
            AppPaths.Log($"{Email}: open popup {e.Uri}");
        }
        catch (Exception ex)
        {
            AppPaths.Log($"{Email}: popup error {ex.Message}");
        }
        finally
        {
            deferral.Complete();
        }
    }

    public void HandleDownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        try
        {
            var op = e.DownloadOperation;
            var rawPath = e.ResultFilePath;
            var fileName = string.IsNullOrWhiteSpace(rawPath) ? "文件" : Path.GetFileName(rawPath);
            AppPaths.Log($"{Email}: download starting {fileName} ({op.Uri})");
            _dispatcher.InvokeAsync(() => OnStatus?.Invoke($"准备下载: {fileName}"));

            op.StateChanged += (_, _) =>
            {
                var currentName = string.IsNullOrWhiteSpace(op.ResultFilePath) ? fileName : Path.GetFileName(op.ResultFilePath);
                if (op.State == CoreWebView2DownloadState.Completed)
                {
                    AppPaths.Log($"{Email}: download completed {currentName}");
                    _dispatcher.InvokeAsync(() => OnStatus?.Invoke($"已保存: {currentName}"));
                }
                else if (op.State == CoreWebView2DownloadState.Interrupted)
                {
                    var reason = op.InterruptReason;
                    if (reason == CoreWebView2DownloadInterruptReason.UserCanceled)
                    {
                        AppPaths.Log($"{Email}: download canceled {currentName}");
                        _dispatcher.InvokeAsync(() => OnStatus?.Invoke($"已取消保存: {currentName}"));
                    }
                    else
                    {
                        AppPaths.Log($"{Email}: download interrupted {currentName}: {reason}");
                        _dispatcher.InvokeAsync(() => OnStatus?.Invoke($"下载失败: {currentName} ({reason})"));
                    }
                }
            };
        }
        catch (Exception ex)
        {
            AppPaths.Log($"{Email}: download hook error: {ex.Message}");
        }
    }

    public async Task PrepareCookiesAsync()
    {
        if (_disposed || WebView.CoreWebView2 == null || IsBlank) return;
        var manager = WebView.CoreWebView2.CookieManager;
        var existing = await manager.GetCookiesAsync("");
        var hasLogin = existing.Any(c =>
            (c.Name is "hatch_sess" or "hatch_gw" or "datr") &&
            (c.Domain.Contains("muse.ai", StringComparison.OrdinalIgnoreCase) ||
             c.Domain.Contains("hatch", StringComparison.OrdinalIgnoreCase)));

        var fileCookies = StoreService.LoadCookies(CookiePath);
        if (hasLogin)
        {
            // 若已有 muse.ai 登录态但缺少 meta.com 的 fs，则成对补注全部 meta.com SSO Cookie
            var existingHasMetaFs = existing.Any(c =>
                c.Name == "fs" && c.Domain.Contains("meta.com", StringComparison.OrdinalIgnoreCase));
            var fileMeta = fileCookies
                .Where(c => c.Domain.Contains("meta.com", StringComparison.OrdinalIgnoreCase))
                .ToList();

            List<CookieItem> toInject;
            if (!existingHasMetaFs && fileMeta.Count > 0)
            {
                toInject = fileMeta;
            }
            else
            {
                var existingKeys = new HashSet<string>(
                    existing.Select(c => StoreService.NormalizedDomainKey(c.Domain, c.Name)),
                    StringComparer.Ordinal);
                toInject = fileMeta
                    .Where(c => !existingKeys.Contains(StoreService.NormalizedDomainKey(c.Domain, c.Name)))
                    .ToList();
            }

            if (toInject.Count > 0)
            {
                AppPaths.Log($"{Email}: supplement {toInject.Count} meta.com cookies");
                InjectCookies(toInject);
            }
            else
            {
                AppPaths.Log($"{Email}: reuse persisted WebView2 profile ({existing.Count} cookies)");
            }
            return;
        }

        if (fileCookies.Count > 0)
        {
            InjectCookies(fileCookies);
        }
        else
        {
            AppPaths.Log($"{Email}: no initial cookies to inject");
        }
    }

    public void InjectCookies(IEnumerable<CookieItem> cookies)
    {
        if (_disposed || WebView.CoreWebView2 == null) return;
        var manager = WebView.CoreWebView2.CookieManager;
        var count = 0;

        foreach (var c in cookies)
        {
            try
            {
                var isHostPrefix = c.Name.StartsWith("__Host-", StringComparison.Ordinal);
                var domain = isHostPrefix ? c.Domain.TrimStart('.') : c.Domain;
                var path = isHostPrefix ? "/" : (string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path);
                var secure = isHostPrefix || c.Secure;

                var cookie = manager.CreateCookie(c.Name, c.Value, domain, path);
                cookie.IsHttpOnly = c.HttpOnly;
                cookie.IsSecure = secure;

                if (c.Expires > 0)
                {
                    cookie.Expires = DateTimeOffset.FromUnixTimeSeconds((long)c.Expires).UtcDateTime;
                }

                if (!string.IsNullOrWhiteSpace(c.SameSite))
                {
                    cookie.SameSite = c.SameSite.Trim().ToLowerInvariant() switch
                    {
                        "lax" => CoreWebView2CookieSameSiteKind.Lax,
                        "strict" => CoreWebView2CookieSameSiteKind.Strict,
                        "none" => CoreWebView2CookieSameSiteKind.None,
                        _ => CoreWebView2CookieSameSiteKind.Lax
                    };
                }

                manager.AddOrUpdateCookie(cookie);
                count++;
            }
            catch (Exception ex)
            {
                AppPaths.Log($"{Email}: cookie inject failed {c.Name} domain={c.Domain}: {ex.Message}");
            }
        }
        AppPaths.Log($"{Email}: injected {count} cookies");
    }

    public async Task<List<CookieItem>> ExportCookiesAsync()
    {
        if (_disposed || WebView.CoreWebView2 == null)
        {
            return new List<CookieItem>();
        }
        var all = await WebView.CoreWebView2.CookieManager.GetCookiesAsync("");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var list = new List<CookieItem>(all.Count);
        foreach (var c in all)
        {
            double exp = -1;
            if (!c.IsSession && c.Expires > DateTime.UnixEpoch)
            {
                exp = new DateTimeOffset(DateTime.SpecifyKind(c.Expires, DateTimeKind.Utc)).ToUnixTimeSeconds();
                if (exp > 0 && exp < now) continue;
            }
            list.Add(new CookieItem
            {
                Name = c.Name,
                Value = c.Value,
                Domain = c.Domain,
                Path = c.Path,
                Expires = exp,
                HttpOnly = c.IsHttpOnly,
                Secure = c.IsSecure,
                SameSite = c.SameSite switch
                {
                    CoreWebView2CookieSameSiteKind.None => "None",
                    CoreWebView2CookieSameSiteKind.Strict => "Strict",
                    _ => "Lax"
                }
            });
        }
        return list;
    }

    public async Task AutoPersistCookiesOnlyAsync()
    {
        if (_disposed || IsBlank || string.IsNullOrWhiteSpace(CookiePath)) return;
        try
        {
            var cookies = await ExportCookiesAsync();
            if (cookies.Count == 0) return;
            var serialized = StoreService.SerializeCookies(cookies);
            var old = File.Exists(CookiePath) ? File.ReadAllText(CookiePath) : null;
            if (old != serialized)
            {
                var dir = Path.GetDirectoryName(CookiePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(CookiePath, serialized);
                AppPaths.Log($"{Email}: auto-persist cookies={cookies.Count}");
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log($"{Email}: auto-persist cookies error: {ex.Message}");
        }
    }

    public async Task<string?> CaptureLocalStorageIfMuseAsync()
    {
        if (_disposed || WebView.CoreWebView2 == null) return null;
        try
        {
            var source = WebView.CoreWebView2.Source;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
                !uri.Host.Contains("muse.ai", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var rawResult = await WebView.CoreWebView2.ExecuteScriptAsync(
                "JSON.stringify(Object.fromEntries(Object.entries(localStorage)))");
            var json = JsonSerializer.Deserialize<string>(rawResult);
            return (!string.IsNullOrWhiteSpace(json) && json != "{}") ? json : null;
        }
        catch (Exception ex)
        {
            AppPaths.Log($"{Email}: capture localStorage error: {ex.Message}");
            return null;
        }
    }

    public async Task AutoPersistAsync()
    {
        if (_disposed || IsBlank) return;
        await AutoPersistCookiesOnlyAsync();

        try
        {
            var source = WebView.CoreWebView2?.Source;
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri) ||
                !uri.Host.Contains("muse.ai", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            var rawResult = await WebView.CoreWebView2!.ExecuteScriptAsync(
                "JSON.stringify(Object.fromEntries(Object.entries(localStorage)))");
            var json = JsonSerializer.Deserialize<string>(rawResult);
            if (!string.IsNullOrWhiteSpace(json) && json != "{}")
            {
                StoreService.SaveLocalStorageJson(Email, json);
                AppPaths.Log($"{Email}: auto-persist localStorage {json.Length} chars");
            }
        }
        catch (Exception ex)
        {
            AppPaths.Log($"{Email}: auto-persist localStorage error: {ex.Message}");
        }
    }

    public void LoadMuse()
    {
        Navigate(MuseUrl);
    }

    public bool Navigate(string input)
    {
        if (_disposed || WebView.CoreWebView2 == null) return false;
        var text = (input ?? "").Trim();
        if (string.IsNullOrEmpty(text)) return false;
        if (!text.Contains("://", StringComparison.Ordinal))
        {
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            OnError?.Invoke($"无效地址: {input}");
            return false;
        }
        CurrentUrl = uri.AbsoluteUri;
        AppPaths.Log($"{Email}: navigate {uri.AbsoluteUri}");
        WebView.CoreWebView2.Navigate(uri.AbsoluteUri);
        return true;
    }

    public void Reload()
    {
        if (_disposed || WebView.CoreWebView2 == null) return;
        if (!string.IsNullOrEmpty(WebView.CoreWebView2.Source))
        {
            WebView.CoreWebView2.Reload();
        }
        else if (!string.IsNullOrEmpty(CurrentUrl))
        {
            Navigate(CurrentUrl);
        }
        else if (!IsBlank)
        {
            LoadMuse();
        }
    }

    public void GoBack()
    {
        if (!_disposed && WebView.CoreWebView2?.CanGoBack == true)
        {
            WebView.CoreWebView2.GoBack();
        }
    }

    public void GoForward()
    {
        if (!_disposed && WebView.CoreWebView2?.CanGoForward == true)
        {
            WebView.CoreWebView2.GoForward();
        }
    }

    private void ScheduleLoginCheck()
    {
        _loginCheckTimer?.Stop();
        _loginCheckAttempt = 0;
        _loginCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        _loginCheckTimer.Tick += async (_, _) =>
        {
            _loginCheckTimer?.Stop();
            await CheckLoginAsync();
        };
        _loginCheckTimer.Start();
    }

    private async Task CheckLoginAsync()
    {
        if (_disposed || WebView.CoreWebView2 == null) return;
        _loginCheckAttempt++;
        try
        {
            var raw = await WebView.CoreWebView2.ExecuteScriptAsync("!!document.querySelector('textarea')");
            var ok = string.Equals(raw?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            if (ok || _loginCheckAttempt >= 3)
            {
                AppPaths.Log($"{Email}: loginOk={ok} attempt={_loginCheckAttempt} url={CurrentUrl}");
                if (ok) await AutoPersistAsync();
                OnLoginChecked?.Invoke(ok);
            }
            else
            {
                _loginCheckTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.0) };
                _loginCheckTimer.Tick += async (_, _) =>
                {
                    _loginCheckTimer?.Stop();
                    await CheckLoginAsync();
                };
                _loginCheckTimer.Start();
            }
        }
        catch
        {
            // Ignore transient script failures
        }
    }

    public void StopAndDispose(bool persist = true)
    {
        if (_disposed) return;
        if (persist && !IsBlank)
        {
            // Best-effort sync snapshot without blocking UI shutdown
            _ = AutoPersistAsync();
        }
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loginCheckTimer?.Stop();

        foreach (var popup in _popups.ToList())
        {
            try { popup.Close(); } catch { }
        }
        _popups.Clear();

        try { WebView.Dispose(); } catch { }

        if (_deleteTempFolderOnDispose)
        {
            Task.Run(async () =>
            {
                await Task.Delay(800);
                try
                {
                    if (Directory.Exists(UserDataFolder))
                    {
                        Directory.Delete(UserDataFolder, true);
                    }
                }
                catch
                {
                    // Ignore temp cleanup failure
                }
            });
        }
    }

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? prop = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
    }
}
