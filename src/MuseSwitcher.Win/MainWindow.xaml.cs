using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace MuseSwitcher.Win;

public sealed class AccountRowVm : INotifyPropertyChanged
{
    public Account Account { get; }
    public string Email => Account.Email;
    public string DisplayName => Account.DisplayName;
    public string SubEmail => string.IsNullOrWhiteSpace(Account.Name) ? "" : Account.Email;

    public bool IsSelected { get; set; }
    public bool IsOpen { get; set; }
    public QuotaInfo? Quota { get; set; }

    public Brush CardBackground => IsSelected
        ? new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x6B, 0xE0))
        : new SolidColorBrush(Color.FromArgb(0xBD, 0xFF, 0xFF, 0xFF));

    public Brush CardBorder => IsSelected
        ? new SolidColorBrush(Color.FromArgb(0x66, 0x00, 0x6B, 0xE0))
        : new SolidColorBrush(Color.FromArgb(0x28, 0x6B, 0x72, 0x80));

    public Visibility SelectedIndicatorVisibility => IsSelected ? Visibility.Visible : Visibility.Collapsed;

    public Brush StatusDotBrush => IsOpen
        ? new SolidColorBrush(Color.FromRgb(0x1F, 0xC7, 0x73))
        : new SolidColorBrush(Color.FromArgb(0x55, 0x6B, 0x72, 0x80));

    public Brush TitleBrush => IsSelected
        ? new SolidColorBrush(Color.FromRgb(0x00, 0x6B, 0xE0))
        : new SolidColorBrush(Color.FromRgb(0x1F, 0x29, 0x37));

    public string OpenStatusText => IsOpen ? "已开 · 内置页" : "未开";
    public Brush OpenStatusBrush => IsOpen
        ? new SolidColorBrush(Color.FromArgb(0xCC, 0x00, 0x6B, 0xE0))
        : new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));

    public string QuotaText => Quota?.ListDisplayText ?? "";
    public string? QuotaTooltip => Quota == null
        ? null
        : string.Join(" · ", new[] { Quota.Text, Quota.Detail, Quota.Extra }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public Brush QuotaBrush
    {
        get
        {
            if (Quota?.Percent is int p)
            {
                if (p <= 10) return new SolidColorBrush(Color.FromRgb(0xD9, 0x47, 0x38));
                if (p <= 30) return new SolidColorBrush(Color.FromRgb(0xD9, 0x85, 0x1A));
            }
            return new SolidColorBrush(Color.FromRgb(0x00, 0x6B, 0xE0));
        }
    }

    public AccountRowVm(Account account, bool isSelected, bool isOpen, QuotaInfo? quota)
    {
        Account = account;
        IsSelected = isSelected;
        IsOpen = isOpen;
        Quota = quota;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void RefreshVisuals()
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}

public partial class MainWindow : Window
{
    private const string SourceAllKey = "__ALL__";
    private const string SourceNoneKey = "__NONE__";

    private sealed record SourceOption(string Key, string Display);

    private readonly SessionPool _pool = new();
    private readonly ObservableCollection<AccountRowVm> _rows = new();
    private List<Account> _accounts = new();
    private Dictionary<string, QuotaInfo> _quotas = new(StringComparer.Ordinal);
    private AppConfig _config = new();
    private string? _selectedEmail;
    private string? _activeSessionKey;
    private string? _sourceFilter;
    private bool _updatingSourceFilter;
    private bool _sidebarVisible = true;
    private bool _hadSessions;
    private bool _editingAddress;
    private bool _busy;
    private Point _dragStartPoint;
    private string? _dragEmail;
    private string? _ctxEmail;

    public MainWindow()
    {
        InitializeComponent();
        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        var verText = ver != null ? $"{ver.Major}.{ver.Minor}.{Math.Max(0, ver.Build)}" : "2.0.14";
        Title = $"上号器 v{verText}";
        AppTitleText.Text = $"上号器 v{verText}";
        AccountListControl.ItemsSource = _rows;
        _pool.SessionsChanged += () =>
        {
            var has = _pool.Count > 0;
            if (has != _hadSessions)
            {
                _hadSessions = has;
                SetSidebarVisible(!has);
            }
            UpdateHeaderAndRows();
        };

        _sourceFilter = LoadSavedSourceFilter();
        Loaded += (_, _) => LoadAll();
        Closing += (_, _) => _pool.ReleaseAll(persist: true);
    }

    private void SetStatus(string text)
    {
        Dispatcher.InvokeAsync(() => StatusText.Text = text);
    }

    private void SetSidebarVisible(bool visible)
    {
        _sidebarVisible = visible;
        SidebarPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SidebarCol.Width = visible ? new GridLength(236) : new GridLength(0);
        SidebarSpacerCol.Width = visible ? new GridLength(10) : new GridLength(0);
    }

    private void LoadAll()
    {
        _accounts = StoreService.LoadAccounts();
        _config = StoreService.LoadConfig();
        _quotas = QuotaService.LoadCached();
        KaBox.Text = _config.KeepAlive.ToString();

        if (_selectedEmail == null || !_accounts.Any(a => a.Email == _selectedEmail))
        {
            _selectedEmail = _accounts.FirstOrDefault()?.Email;
        }
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        SetStatus("就绪");
    }

    private void RefreshAccountStatus()
    {
        _accounts = StoreService.LoadAccounts();
        _config = StoreService.LoadConfig();
        KaBox.Text = _config.KeepAlive.ToString();

        if (_selectedEmail == null || !_accounts.Any(a => a.Email == _selectedEmail))
        {
            _selectedEmail = _accounts.FirstOrDefault()?.Email;
        }
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        SetStatus("已刷新账号状态");
    }

    private Account? SelectedAccount =>
        _selectedEmail == null ? null : _accounts.FirstOrDefault(a => a.Email == _selectedEmail);

    private void RefreshSourceFilterOptions()
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var noneCount = 0;
        var nonBlankCount = 0;
        foreach (var acc in _accounts)
        {
            if (acc.Type == "blank") continue;
            nonBlankCount++;
            var cb = (acc.CreatedBy ?? "").Trim();
            if (cb.Length == 0)
            {
                noneCount++;
            }
            else
            {
                counts[cb] = counts.TryGetValue(cb, out var c) ? c + 1 : 1;
            }
        }

        var options = new List<SourceOption>
        {
            new(SourceAllKey, $"全部来源 ({nonBlankCount})")
        };
        foreach (var kv in counts.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            options.Add(new SourceOption(kv.Key, $"{kv.Key} ({kv.Value})"));
        }
        if (noneCount > 0)
        {
            options.Add(new SourceOption(SourceNoneKey, $"无来源 ({noneCount})"));
        }

        if (_accounts.Count > 0 && _sourceFilter != null && options.All(o => o.Key != _sourceFilter))
        {
            _sourceFilter = null;
            SaveSourceFilter(null);
        }

        _updatingSourceFilter = true;
        try
        {
            SourceFilterCombo.Visibility = options.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            SourceFilterCombo.ItemsSource = options;
            SourceFilterCombo.SelectedValue = _sourceFilter ?? SourceAllKey;
        }
        finally
        {
            _updatingSourceFilter = false;
        }
    }

    private void SourceFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingSourceFilter) return;
        var key = SourceFilterCombo.SelectedValue as string;
        _sourceFilter = (string.IsNullOrEmpty(key) || key == SourceAllKey) ? null : key;
        SaveSourceFilter(_sourceFilter);
        UpdateHeaderAndRows();
    }

    private static string UiStateFile => Path.Combine(AppPaths.DataDir, "ui_state.json");

    private static string? LoadSavedSourceFilter()
    {
        try
        {
            if (!File.Exists(UiStateFile)) return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(UiStateFile));
            if (doc.RootElement.TryGetProperty("sourceFilter", out var prop) &&
                prop.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var v = (prop.GetString() ?? "").Trim();
                return v.Length == 0 ? null : v;
            }
        }
        catch { }
        return null;
    }

    private static void SaveSourceFilter(string? value)
    {
        try
        {
            AppPaths.EnsureDataDir();
            var obj = new Dictionary<string, string?> { ["sourceFilter"] = value };
            File.WriteAllText(UiStateFile, System.Text.Json.JsonSerializer.Serialize(obj));
        }
        catch { }
    }

    private void UpdateHeaderAndRows()
    {
        SummaryBadge.Text = $"{_accounts.Count} 个账号 · {_pool.Count} 个已开";
        AccountCountText.Text = _accounts.Count.ToString();
        AliveCountText.Text = $"· 存活 {_pool.Count}";

        RefreshSourceFilterOptions();

        var query = (SearchBox.Text ?? "").Trim();
        var filtered = _accounts.Where(a =>
        {
            var matchSearch = string.IsNullOrEmpty(query) ||
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.Email.Contains(query, StringComparison.OrdinalIgnoreCase);

            bool matchSource;
            if (_sourceFilter == null)
            {
                matchSource = true;
            }
            else if (a.Type == "blank")
            {
                matchSource = false;
            }
            else
            {
                var cb = (a.CreatedBy ?? "").Trim();
                matchSource = _sourceFilter == SourceNoneKey ? cb.Length == 0 : string.Equals(cb, _sourceFilter, StringComparison.Ordinal);
            }

            return matchSearch && matchSource;
        }).ToList();

        _rows.Clear();
        foreach (var acc in filtered)
        {
            _quotas.TryGetValue(acc.Email, out var q);
            _rows.Add(new AccountRowVm(acc, acc.Email == _selectedEmail, _pool.Get(acc.Email) != null, q));
        }

        OpenInternalBtn.IsEnabled = SelectedAccount != null && !_busy;
    }

    private void UpdateCenterPanel()
    {
        var active = _pool.Get(_activeSessionKey);
        foreach (UIElement child in BrowserHostGrid.Children)
        {
            child.Visibility = (active != null && ReferenceEquals(child, active.WebView))
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        if (active != null)
        {
            ToolbarActiveGrid.Visibility = Visibility.Visible;
            ToolbarEmptyPanel.Visibility = Visibility.Collapsed;
            EmptyStatePanel.Visibility = Visibility.Collapsed;

            SessionTitleText.Text = active.AccountLabel;
            ToolbarPromoteBtn.Visibility = active.IsBlank ? Visibility.Visible : Visibility.Collapsed;
            ToolbarExportBtn.Visibility = Visibility.Visible;
            NavBackBtn.IsEnabled = active.CanGoBack;
            NavForwardBtn.IsEnabled = active.CanGoForward;
            if (!_editingAddress)
            {
                AddressBox.Text = active.CurrentUrl;
            }
        }
        else
        {
            ToolbarActiveGrid.Visibility = Visibility.Collapsed;
            ToolbarEmptyPanel.Visibility = Visibility.Visible;
            EmptyStatePanel.Visibility = Visibility.Visible;

            var acc = SelectedAccount;
            if (acc != null)
            {
                EmptyStateText.Text = acc.Type == "blank"
                    ? "空白隔离页 · 未打开"
                    : $"{acc.DisplayName} · 未打开内部页";
                EmptyActionBtn.Content = acc.Type == "blank" ? "打开空白隔离页" : "打开内置页";
            }
            else
            {
                EmptyStateText.Text = "点左侧「内部打开」或「空白隔离页」";
                EmptyActionBtn.Content = "新建空白隔离页";
            }
        }
    }

    private void UpdateSidebar()
    {
        var acc = SelectedAccount;
        if (acc == null)
        {
            SidebarContent.Visibility = Visibility.Collapsed;
            return;
        }

        SidebarContent.Visibility = Visibility.Visible;
        NameDraftBox.Text = acc.Name ?? "";
        SidebarEmailBox.Text = acc.Type == "blank" ? "空白页（无邮箱）" : acc.Email;
        if (!string.IsNullOrWhiteSpace(acc.CreatedBy))
        {
            SidebarCreatedByText.Text = $"创建来源：{acc.CreatedBy}";
            SidebarCreatedByText.Visibility = Visibility.Visible;
        }
        else
        {
            SidebarCreatedByText.Visibility = Visibility.Collapsed;
        }

        var isCookie = acc.Type == "cookie";
        var isBlank = acc.Type == "blank";
        var hasLiveBlank = isBlank && _pool.Get(acc.Email) != null;
        RefreshQuotaBtn.Visibility = isCookie ? Visibility.Visible : Visibility.Collapsed;
        ResetReloginBtn.Visibility = isCookie ? Visibility.Visible : Visibility.Collapsed;
        ChangeEmailBtn.Visibility = isBlank ? Visibility.Collapsed : Visibility.Visible;
        SidebarPromoteBtn.Visibility = isBlank ? Visibility.Visible : Visibility.Collapsed;
        SidebarExportBtn.Visibility = (isCookie || hasLiveBlank) ? Visibility.Visible : Visibility.Collapsed;

        // 额度显示
        if (_quotas.TryGetValue(acc.Email, out var q))
        {
            SidebarPlanText.Text = q.Plan;
            SidebarQuotaValueText.Text = string.IsNullOrEmpty(q.Text) ? "未获取" : q.Text;
            var brush = QuotaBrushFor(q);
            SidebarQuotaValueText.Foreground = brush;
            if (q.Percent is int p)
            {
                SidebarQuotaPercentText.Text = $"剩余额度 {p}%";
                SidebarQuotaPercentText.Foreground = brush;
                SidebarQuotaPercentText.Visibility = Visibility.Visible;
            }
            else
            {
                SidebarQuotaPercentText.Visibility = Visibility.Collapsed;
            }
            SidebarQuotaDetailText.Text = q.Detail;
            SidebarQuotaDetailText.Visibility = string.IsNullOrEmpty(q.Detail) ? Visibility.Collapsed : Visibility.Visible;
            SidebarQuotaExtraText.Text = string.IsNullOrEmpty(q.Extra) ? "" : $"额外额度：{q.Extra}";
            SidebarQuotaExtraText.Visibility = string.IsNullOrEmpty(q.Extra) ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            SidebarPlanText.Text = "";
            SidebarQuotaValueText.Text = isCookie ? "点「刷额度」获取" : "无 cookie，无额度";
            SidebarQuotaValueText.Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80));
            SidebarQuotaPercentText.Visibility = Visibility.Collapsed;
            SidebarQuotaDetailText.Visibility = Visibility.Collapsed;
            SidebarQuotaExtraText.Visibility = Visibility.Collapsed;
        }

        // Cookie 过期日期
        if (isCookie)
        {
            var rtPath = AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret;
            var cookies = StoreService.LoadCookies(rtPath);
            var dev = StoreService.DeviceExpiry(rtPath);
            if (dev != null)
            {
                SidebarExpiryDateText.Text = dev.Value.Date.ToString("yyyy-MM-dd HH:mm");
                SidebarExpiryRemainText.Text = RemainingText(dev.Value.Date);
                SidebarExpiryNoteText.Text = $"设备凭证 {dev.Value.Name}";
            }
            else
            {
                var earliest = StoreService.EarliestExpiry(rtPath);
                if (earliest != null)
                {
                    SidebarExpiryDateText.Text = earliest.Value.ToString("yyyy-MM-dd HH:mm");
                    SidebarExpiryRemainText.Text = RemainingText(earliest.Value);
                    SidebarExpiryNoteText.Text = $"最早到期的一条（共 {cookies.Count} 条）";
                }
                else
                {
                    SidebarExpiryDateText.Text = $"无有效 cookie（共 {cookies.Count} 条）";
                    SidebarExpiryRemainText.Text = "";
                    SidebarExpiryNoteText.Text = "";
                }
            }
        }
        else
        {
            SidebarExpiryDateText.Text = "无 cookie 文件";
            SidebarExpiryRemainText.Text = "";
            SidebarExpiryNoteText.Text = "";
        }
    }

    private static Brush QuotaBrushFor(QuotaInfo q)
    {
        if (q.Percent is int p)
        {
            if (p <= 10) return new SolidColorBrush(Color.FromRgb(0xD9, 0x47, 0x38));
            if (p <= 30) return new SolidColorBrush(Color.FromRgb(0xD9, 0x85, 0x1A));
        }
        return new SolidColorBrush(Color.FromRgb(0x00, 0x6B, 0xE0));
    }

    private static string RemainingText(DateTimeOffset exp)
    {
        var delta = (long)(exp - DateTimeOffset.Now).TotalSeconds;
        if (delta <= 0) return $"已过期 {Math.Abs(delta) / 86400} 天";
        var d = delta / 86400;
        var h = (delta % 86400) / 3600;
        if (d > 0) return $"还有 {d} 天 {h} 小时过期";
        var m = (delta % 3600) / 60;
        return h > 0 ? $"还有 {h} 小时 {m} 分过期" : $"还有 {Math.Max(m, 1)} 分过期";
    }

    private async Task OpenAccountAsync(string email, string? initialUrl = null)
    {
        if (_busy) return;
        var acc = _accounts.FirstOrDefault(a => a.Email == email);
        if (acc == null) return;

        _selectedEmail = email;

        // 复用已打开的保活实例（瞬切，不刷新）
        var existing = _pool.Get(email);
        if (existing != null)
        {
            _activeSessionKey = email;
            TouchAccount(email);
            UpdateHeaderAndRows();
            UpdateCenterPanel();
            UpdateSidebar();
            SetStatus($"已切换到 {acc.DisplayName}");
            return;
        }

        if (acc.Type != "blank" && acc.Type != "cookie")
        {
            SetStatus($"{acc.Email} 无 cookie 文件，请导入 txt 后打开");
            UpdateHeaderAndRows();
            UpdateSidebar();
            return;
        }

        _busy = true;
        OpenInternalBtn.IsEnabled = false;
        SetStatus($"正在打开持久化隔离页: {acc.DisplayName}...");

        try
        {
            var isBlank = acc.Type == "blank";
            var cookiePath = isBlank ? null : (AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret);
            var session = _pool.CreateOrReplace(acc.Email, isBlank ? "空白隔离页" : acc.DisplayName, cookiePath, isBlank);

            session.PropertyChanged += (_, args) =>
            {
                if (_activeSessionKey != session.Email) return;
                Dispatcher.InvokeAsync(() =>
                {
                    if (args.PropertyName == nameof(IsolatedSession.CurrentUrl) && !_editingAddress)
                    {
                        AddressBox.Text = session.CurrentUrl;
                    }
                    else if (args.PropertyName == nameof(IsolatedSession.CanGoBack))
                    {
                        NavBackBtn.IsEnabled = session.CanGoBack;
                    }
                    else if (args.PropertyName == nameof(IsolatedSession.CanGoForward))
                    {
                        NavForwardBtn.IsEnabled = session.CanGoForward;
                    }
                });
            };

            session.OnLoginChecked = ok =>
            {
                Dispatcher.InvokeAsync(() =>
                {
                    SetStatus(ok ? $"已打开 {acc.DisplayName} · muse.ai 已登录" : $"已打开 {acc.DisplayName} · 未检测到登录态");
                    if (ok && !isBlank)
                    {
                        _ = RefreshSingleQuotaSilentlyAsync(acc.Email);
                    }
                    UpdateSidebar();
                });
            };

            session.OnError = err => SetStatus($"打开失败: {err}");
            session.OnStatus = msg => SetStatus(msg);

            BrowserHostGrid.Children.Add(session.WebView);
            _activeSessionKey = acc.Email;
            TouchAccount(acc.Email);

            UpdateHeaderAndRows();
            UpdateCenterPanel();
            UpdateSidebar();

            await session.InitializeAndStartAsync(initialUrl);
            if (isBlank)
            {
                SetStatus($"已打开空白隔离页: {acc.DisplayName}");
            }
        }
        catch (Exception ex)
        {
            SetStatus($"WebView2 启动失败: {ex.Message}");
            AppPaths.Log($"{email}: InitializeAndStartAsync failed: {ex}");
            MessageBox.Show(this,
                $"无法初始化 WebView2：{ex.Message}\n\n请确认系统已安装 Microsoft Edge WebView2 Runtime。",
                "启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _busy = false;
            UpdateHeaderAndRows();
            UpdateCenterPanel();
        }
    }

    private void TouchAccount(string email)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var a in _accounts)
        {
            if (a.Email == email) a.LastUsed = now;
        }
        var ka = _config.KeepAlive;
        var active = _accounts.Where(a => a.LastUsed > 0).OrderByDescending(a => a.LastUsed).ToList();
        var kept = ka == 0 ? active : active.Take(Math.Max(ka, 1)).ToList();
        var keptSet = new HashSet<string>(kept.Select(a => a.Email), StringComparer.Ordinal);
        foreach (var a in _accounts)
        {
            if (!keptSet.Contains(a.Email)) a.LastUsed = 0;
        }
        StoreService.SaveAccounts(_accounts);

        foreach (var key in _pool.Sessions.Keys.Where(k => !keptSet.Contains(k)).ToList())
        {
            var victim = _pool.Get(key);
            if (victim != null) BrowserHostGrid.Children.Remove(victim.WebView);
            _pool.Release(key, persist: true);
        }
    }

    private void ReleaseSession(string email, bool persist = true)
    {
        var s = _pool.Get(email);
        if (s != null)
        {
            BrowserHostGrid.Children.Remove(s.WebView);
            _pool.Release(email, persist: persist);
        }
        if (_activeSessionKey == email) _activeSessionKey = null;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
    }

    private void ReleaseAllSessions()
    {
        foreach (var s in _pool.Sessions.Values.ToList())
        {
            BrowserHostGrid.Children.Remove(s.WebView);
        }
        _pool.ReleaseAll(persist: true);
        foreach (var a in _accounts) a.LastUsed = 0;
        StoreService.SaveAccounts(_accounts);
        _activeSessionKey = null;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        SetStatus("已释放全部实例");
    }

    private void ConfirmResetAndRelogin(string email)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == email);
        if (acc == null || acc.Type != "cookie")
        {
            SetStatus("该账号无 cookie 文件");
            return;
        }
        var resp = MessageBox.Show(this,
            $"将清空「{acc.DisplayName}」的会话 Cookie 与缓存，保留设备 ID（hatch:debug:device-id 及设备凭证 Cookie），然后从原始 Cookie 文件重新注入并打开 muse.ai。\n\n确定继续吗？",
            "确认清空重登", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (resp != MessageBoxResult.OK) return;

        var existing = _pool.Get(email);
        if (existing != null) BrowserHostGrid.Children.Remove(existing.WebView);
        _pool.ResetStore(email, acc.Secret);
        if (_activeSessionKey == email) _activeSessionKey = null;
        _selectedEmail = email;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        _ = OpenAccountAsync(email);
    }

    private void ConfirmDeleteAccount(string email)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == email);
        if (acc == null) return;
        var resp = MessageBox.Show(this,
            $"确定删除「{acc.DisplayName}」吗？将移除账号记录并释放对应隔离实例。",
            "确认删除账号", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (resp != MessageBoxResult.OK) return;

        ReleaseSession(email);
        StoreService.RecordDeleted(email);
        _accounts.RemoveAll(a => a.Email == email);
        StoreService.SaveAccounts(_accounts);
        if (_selectedEmail == email) _selectedEmail = _accounts.FirstOrDefault()?.Email;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        SetStatus($"已删除 {email}");
    }

    private async Task ExportCookieFileAsync(string email)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == email);
        if (acc == null) return;

        List<CookieItem> cookies;
        var session = _pool.Get(email);
        if (session != null)
        {
            cookies = await session.ExportCookiesAsync();
        }
        else if (acc.Type == "cookie")
        {
            var rtPath = AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret;
            cookies = StoreService.LoadCookies(rtPath);
        }
        else
        {
            SetStatus("请先打开该空白隔离页再导出 Cookie");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "导出 Cookie 文件",
            FileName = $"{AppPaths.SafeKey(email)}.txt",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            StoreService.SaveCookies(dlg.FileName, cookies);
            SetStatus($"已导出 {cookies.Count} 条 cookie 到 {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            SetStatus($"导出失败: {ex.Message}");
        }
    }

    private async Task RefreshSingleQuotaAsync(string email)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == email && a.Type == "cookie");
        if (acc == null) return;
        SetStatus($"正在获取额度: {acc.DisplayName}...");
        var path = AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret;
        var res = await QuotaService.FetchQuotaAsync(path);
        if (res.Ok)
        {
            _quotas[email] = res;
            QuotaService.SaveCached(_quotas);
            SetStatus($"额度已刷新: {res.Text}");
        }
        else
        {
            SetStatus($"额度获取失败: {res.Error ?? "未知错误"}");
        }
        UpdateHeaderAndRows();
        UpdateSidebar();
    }

    private async Task RefreshSingleQuotaSilentlyAsync(string email)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == email && a.Type == "cookie");
        if (acc == null) return;
        var path = AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret;
        var res = await QuotaService.FetchQuotaAsync(path);
        if (res.Ok)
        {
            _quotas[email] = res;
            QuotaService.SaveCached(_quotas);
            await Dispatcher.InvokeAsync(() =>
            {
                UpdateHeaderAndRows();
                UpdateSidebar();
            });
        }
    }

    private void ImportLines(IEnumerable<string> lines)
    {
        var added = 0;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var deviceName = WebDavConfig.Load().EffectiveDeviceName;
        foreach (var line in lines)
        {
            var acc = StoreService.ParseAccountLine(line);
            if (acc == null) continue;
            if (_accounts.Any(a => a.Email == acc.Email)) continue;
            acc.UpdatedAt = now;
            acc.CreatedBy = deviceName;
            StoreService.ClearDeleted(acc.Email);
            _accounts.Add(acc);
            added++;
        }
        StoreService.SaveAccounts(_accounts);
        if (_selectedEmail == null) _selectedEmail = _accounts.FirstOrDefault()?.Email;
        UpdateHeaderAndRows();
        UpdateSidebar();
        SetStatus($"导入完成：新增 {added} 个账号");
    }

    private void SetKeepAlive(int value)
    {
        var clamped = Math.Clamp(value, 0, 50);
        _config.KeepAlive = clamped;
        StoreService.SaveConfig(_config);
        KaBox.Text = clamped.ToString();
        SetStatus($"保活上限已更新为 {clamped}");
    }

    // ---------- 事件处理 ----------
    private void WebDavSyncBtn_Click(object sender, RoutedEventArgs e)
    {
        WebDavSyncService.ShowSyncDialog(
            owner: this,
            persistAllLiveAsync: async () =>
            {
                foreach (var s in _pool.Sessions.Values.Where(x => !x.IsBlank).ToList())
                {
                    await s.AutoPersistCookiesOnlyAsync();
                }
            },
            getAccounts: () => _accounts,
            getConfig: () => _config,
            getQuotas: () => _quotas,
            onMerged: r =>
            {
                foreach (var em in r.ChangedEmails)
                {
                    var s = _pool.Get(em);
                    if (s != null)
                    {
                        BrowserHostGrid.Children.Remove(s.WebView);
                        _pool.Release(em, persist: false);
                        if (_activeSessionKey == em) _activeSessionKey = null;
                    }
                }
                _accounts = r.Accounts;
                _config = r.Config;
                _quotas = r.Quotas;
                KaBox.Text = _config.KeepAlive.ToString();
                if (_selectedEmail == null || !_accounts.Any(a => a.Email == _selectedEmail))
                {
                    _selectedEmail = _accounts.FirstOrDefault()?.Email;
                }
                UpdateHeaderAndRows();
                UpdateCenterPanel();
                UpdateSidebar();
            },
            onStatus: SetStatus);
    }

    private void ToggleSidebarBtn_Click(object sender, RoutedEventArgs e) => SetSidebarVisible(!_sidebarVisible);
    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => RefreshAccountStatus();
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateHeaderAndRows();

    private void KaMinusBtn_Click(object sender, RoutedEventArgs e) => SetKeepAlive(_config.KeepAlive - 1);
    private void KaPlusBtn_Click(object sender, RoutedEventArgs e) => SetKeepAlive(_config.KeepAlive + 1);
    private void KaBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && int.TryParse(KaBox.Text, out var v))
        {
            SetKeepAlive(v);
            Keyboard.ClearFocus();
        }
    }
    private void KaBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(KaBox.Text, out var v)) SetKeepAlive(v);
        else KaBox.Text = _config.KeepAlive.ToString();
    }

    private void ImportFileBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择 Cookie 文件",
            Filter = "Text files (*.txt)|*.txt|All files (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog(this) == true)
        {
            ImportLines(dlg.FileNames);
        }
    }

    private void ImportLineBtn_Click(object sender, RoutedEventArgs e) => SubmitImportLine();
    private void ImportLineBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SubmitImportLine();
    }
    private void SubmitImportLine()
    {
        var raw = ImportLineBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            SetStatus("导入框为空");
            return;
        }
        ImportLines(raw.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        ImportLineBox.Text = "";
    }

    private void OpenInternalBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) _ = OpenAccountAsync(_selectedEmail);
    }

    private void EmptyActionBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) _ = OpenAccountAsync(_selectedEmail);
        else NewBlankBtn_Click(sender, e);
    }

    private void NewBlankBtn_Click(object sender, RoutedEventArgs e)
    {
        var n = _accounts.Count(a => a.Type == "blank") + 1;
        var email = "blank_" + Guid.NewGuid().ToString("N")[..8];
        var acc = new Account { Email = email, Type = "blank", Secret = "", Name = $"空白页 {n}" };
        _accounts.Add(acc);
        StoreService.SaveAccounts(_accounts);
        _selectedEmail = email;
        _ = OpenAccountAsync(email);
    }

    private void CloseAllBtn_Click(object sender, RoutedEventArgs e) => ReleaseAllSessions();

    private async void RefreshAllQuotasBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        _busy = true;
        SetStatus("正在批量刷新全部账号额度...");
        try
        {
            var (quotas, updated, failed) = await QuotaService.RefreshAllAsync(_accounts);
            _quotas = quotas;
            SetStatus($"额度已刷新（成功 {updated} / 失败 {failed}）");
        }
        finally
        {
            _busy = false;
            UpdateHeaderAndRows();
            UpdateSidebar();
        }
    }

    // 账号卡片点击 / 双击 / 拖拽排序
    private void AccountCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string email) return;
        _dragStartPoint = e.GetPosition(null);
        _dragEmail = email;

        if (e.ClickCount >= 2)
        {
            _ = OpenAccountAsync(email);
            return;
        }

        _selectedEmail = email;
        _activeSessionKey = _pool.Get(email) != null ? email : null;
        if (_activeSessionKey == null) SetSidebarVisible(true);
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
    }

    private void AccountCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || string.IsNullOrEmpty(_dragEmail)) return;
        var pos = e.GetPosition(null);
        if (Math.Abs(pos.X - _dragStartPoint.X) < 6 && Math.Abs(pos.Y - _dragStartPoint.Y) < 6) return;
        DragDrop.DoDragDrop((DependencyObject)sender, _dragEmail, DragDropEffects.Move);
        _dragEmail = null;
    }

    private void AccountCard_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.StringFormat) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void AccountCard_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not string targetEmail) return;
        if (!e.Data.GetDataPresent(DataFormats.StringFormat)) return;
        var dragged = e.Data.GetData(DataFormats.StringFormat) as string;
        if (string.IsNullOrEmpty(dragged) || dragged == targetEmail) return;

        var from = _accounts.FindIndex(a => a.Email == dragged);
        var to = _accounts.FindIndex(a => a.Email == targetEmail);
        if (from < 0 || to < 0 || from == to) return;

        var item = _accounts[from];
        _accounts.RemoveAt(from);
        _accounts.Insert(to, item);
        StoreService.SaveAccounts(_accounts);
        StoreService.TouchOrderUpdated();
        UpdateHeaderAndRows();
        SetStatus("账号顺序已保存");
    }

    // 右键菜单
    private void AccountContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu cm)
        {
            _ctxEmail = (cm.PlacementTarget as FrameworkElement)?.Tag as string ?? cm.Tag as string;
            var acc = _ctxEmail == null ? null : _accounts.FirstOrDefault(a => a.Email == _ctxEmail);
            var isCookie = acc?.Type == "cookie";
            var isBlank = acc?.Type == "blank";
            var hasLiveBlank = isBlank == true && _ctxEmail != null && _pool.Get(_ctxEmail) != null;
            foreach (var obj in cm.Items)
            {
                if (obj is MenuItem mi && mi.Tag is string tag)
                {
                    mi.Visibility = tag switch
                    {
                        "cookie" => isCookie == true ? Visibility.Visible : Visibility.Collapsed,
                        "promote" => isBlank == true ? Visibility.Visible : Visibility.Collapsed,
                        "nonblank" => isBlank == false ? Visibility.Visible : Visibility.Collapsed,
                        "export" => (isCookie == true || hasLiveBlank) ? Visibility.Visible : Visibility.Collapsed,
                        _ => Visibility.Visible
                    };
                }
            }
        }
    }
    private void CtxOpen_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) _ = OpenAccountAsync(_ctxEmail); }
    private void CtxPromote_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) ShowPromoteBlankDialog(_ctxEmail); }
    private void CtxReset_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) ConfirmResetAndRelogin(_ctxEmail); }
    private void CtxQuota_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) _ = RefreshSingleQuotaAsync(_ctxEmail); }
    private void CtxExport_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) _ = ExportCookieFileAsync(_ctxEmail); }
    private void CtxRename_Click(object sender, RoutedEventArgs e)
    {
        if (_ctxEmail == null) return;
        _selectedEmail = _ctxEmail;
        SetSidebarVisible(true);
        UpdateHeaderAndRows();
        UpdateSidebar();
        NameDraftBox.Focus();
    }
    private void CtxChangeEmail_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) ShowChangeEmailDialog(_ctxEmail); }
    private void CtxDelete_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) ConfirmDeleteAccount(_ctxEmail); }

    // 工具栏事件
    private void NavBackBtn_Click(object sender, RoutedEventArgs e) => _pool.Get(_activeSessionKey)?.GoBack();
    private void NavForwardBtn_Click(object sender, RoutedEventArgs e) => _pool.Get(_activeSessionKey)?.GoForward();
    private void NavReloadBtn_Click(object sender, RoutedEventArgs e) => _pool.Get(_activeSessionKey)?.Reload();
    private void NavGoBtn_Click(object sender, RoutedEventArgs e) => NavigateActive();
    private void AddressBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateActive();
            Keyboard.ClearFocus();
        }
    }
    private void AddressBox_GotFocus(object sender, RoutedEventArgs e) => _editingAddress = true;
    private void AddressBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _editingAddress = false;
        var s = _pool.Get(_activeSessionKey);
        if (s != null && !string.IsNullOrEmpty(s.CurrentUrl)) AddressBox.Text = s.CurrentUrl;
    }
    private void NavigateActive()
    {
        var s = _pool.Get(_activeSessionKey);
        if (s == null) return;
        if (s.Navigate(AddressBox.Text))
        {
            _editingAddress = false;
            SetStatus($"正在打开 {s.CurrentUrl}");
        }
    }
    private void NavCopyBtn_Click(object sender, RoutedEventArgs e)
    {
        var target = _pool.Get(_activeSessionKey)?.CurrentUrl;
        if (string.IsNullOrEmpty(target)) target = AddressBox.Text;
        if (!string.IsNullOrEmpty(target))
        {
            Clipboard.SetText(target);
            SetStatus("已复制链接");
        }
    }
    private void ToolbarPromoteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionKey != null) ShowPromoteBlankDialog(_activeSessionKey);
    }
    private void ToolbarExportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionKey != null) _ = ExportCookieFileAsync(_activeSessionKey);
    }
    private void ReleaseActiveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionKey != null) _ = ReleaseAndRefreshQuotaAsync(_activeSessionKey);
    }

    private async Task ReleaseAndRefreshQuotaAsync(string email)
    {
        var s = _pool.Get(email);
        if (s != null && !s.IsBlank)
        {
            try { await s.AutoPersistAsync(); } catch { }
            ReleaseSession(email, persist: false);
            await RefreshSingleQuotaSilentlyAsync(email);
        }
        else
        {
            ReleaseSession(email);
        }
    }

    // 侧栏事件
    private void NameDraftBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SaveSelectedName();
    }
    private void SaveNameBtn_Click(object sender, RoutedEventArgs e) => SaveSelectedName();
    private void SaveSelectedName()
    {
        var acc = SelectedAccount;
        if (acc == null) return;
        var trimmed = (NameDraftBox.Text ?? "").Trim();
        if (trimmed.Length > 80) trimmed = trimmed[..80];
        acc.Name = string.IsNullOrEmpty(trimmed) ? null : trimmed;
        acc.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        StoreService.SaveAccounts(_accounts);
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        SetStatus(string.IsNullOrEmpty(trimmed) ? "已清除备注名" : $"已改名为 {trimmed}");
    }

    private void RefreshQuotaBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) _ = RefreshSingleQuotaAsync(_selectedEmail);
    }
    private void ResetReloginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) ConfirmResetAndRelogin(_selectedEmail);
    }
    private void SidebarPromoteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) ShowPromoteBlankDialog(_selectedEmail);
    }
    private void ChangeEmailBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) ShowChangeEmailDialog(_selectedEmail);
    }
    private void SidebarExportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) _ = ExportCookieFileAsync(_selectedEmail);
    }
    private void DeleteSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) ConfirmDeleteAccount(_selectedEmail);
    }

    private void ShowPromoteBlankDialog(string oldEmail)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == oldEmail);
        if (acc == null || acc.Type != "blank") return;

        var dialog = new Window
        {
            Title = "改邮箱并转为正式账号",
            Owner = this,
            Width = 390,
            Height = 270,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xFF)),
            FontFamily = FontFamily
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "改邮箱并转为正式账号",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "将当前空白隔离页的 Cookie 与 localStorage（muse.ai）保存为正式持久化账号，后续自动落盘到 data\\cookies\\ 与 data\\runtime_cookies\\。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        root.Children.Add(new TextBlock
        {
            Text = "邮箱 / 账号标识",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var emailBox = new TextBox { Height = 28, Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(emailBox);

        root.Children.Add(new TextBlock
        {
            Text = "备注名（可选，留空显示邮箱）",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var initialName = (!string.IsNullOrWhiteSpace(acc.Name) && !acc.Name.StartsWith("空白页 ", StringComparison.Ordinal))
            ? acc.Name
            : "";
        var nameBox = new TextBox { Height = 28, Text = initialName, Margin = new Thickness(0, 0, 0, 8) };
        root.Children.Add(nameBox);

        var errText = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x38, 0x2E)),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 8)
        };
        root.Children.Add(errText);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var cancelBtn = new Button { Content = "取消", Width = 72, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var okBtn = new Button { Content = "保存并转换", Width = 96, Height = 28, IsDefault = true };
        okBtn.Click += async (_, _) =>
        {
            var targetEmail = (emailBox.Text ?? "").Trim();
            var customName = (nameBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(targetEmail))
            {
                errText.Text = "邮箱 / 账号标识不能为空";
                errText.Visibility = Visibility.Visible;
                return;
            }
            if (_accounts.Any(a => a.Email != oldEmail && string.Equals(a.Email, targetEmail, StringComparison.OrdinalIgnoreCase)))
            {
                errText.Text = $"邮箱已存在：{targetEmail}";
                errText.Visibility = Visibility.Visible;
                return;
            }
            okBtn.IsEnabled = false;
            var err = await PromoteBlankAsync(oldEmail, targetEmail, customName);
            if (err == null)
            {
                dialog.DialogResult = true;
                dialog.Close();
            }
            else
            {
                errText.Text = err;
                errText.Visibility = Visibility.Visible;
                okBtn.IsEnabled = true;
            }
        };
        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        root.Children.Add(btnRow);

        dialog.Content = root;
        dialog.Loaded += (_, _) => emailBox.Focus();
        dialog.ShowDialog();
    }

    private async Task<string?> PromoteBlankAsync(string oldEmail, string newEmail, string customName)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == oldEmail);
        if (acc == null || acc.Type != "blank") return "原空白账号不存在";

        var live = _pool.Get(oldEmail);
        var wasOpen = live != null;
        string? resumeUrl = null;
        List<CookieItem> cookies;
        string? lsJson = null;

        if (live != null)
        {
            var cur = (live.CurrentUrl ?? "").Trim();
            if (cur.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                cur.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                resumeUrl = cur;
            }
            cookies = await live.ExportCookiesAsync();
            lsJson = await live.CaptureLocalStorageIfMuseAsync();
        }
        else
        {
            cookies = new List<CookieItem>();
        }

        var srcPath = AppPaths.SourceCookiePath(newEmail);
        var rtPath = AppPaths.RuntimeCookiePath(newEmail);
        try
        {
            StoreService.SaveCookies(srcPath, cookies);
            StoreService.SaveCookies(rtPath, cookies);
            if (!string.IsNullOrWhiteSpace(lsJson) && lsJson != "{}")
            {
                StoreService.SaveLocalStorageJson(newEmail, lsJson);
            }
        }
        catch (Exception ex)
        {
            return $"写入 Cookie 文件失败: {ex.Message}";
        }

        if (live != null)
        {
            BrowserHostGrid.Children.Remove(live.WebView);
            _pool.Release(oldEmail, persist: false);
        }

        acc.Email = newEmail;
        acc.Type = "cookie";
        acc.Secret = srcPath;
        acc.ProfileId = "";
        acc.LastUsed = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        acc.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        acc.CreatedBy ??= WebDavConfig.Load().EffectiveDeviceName;
        StoreService.ClearDeleted(newEmail);
        if (!string.IsNullOrEmpty(customName))
        {
            acc.Name = customName.Length > 80 ? customName[..80] : customName;
        }
        else if (!string.IsNullOrEmpty(acc.Name) && acc.Name.StartsWith("空白页 ", StringComparison.Ordinal))
        {
            acc.Name = null;
        }
        StoreService.SaveAccounts(_accounts);

        _selectedEmail = newEmail;
        _activeSessionKey = null;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        SetStatus($"已转为正式账号 {newEmail}（{cookies.Count} 条 Cookie）");

        if (wasOpen)
        {
            await OpenAccountAsync(newEmail, resumeUrl);
        }
        return null;
    }

    private void ShowChangeEmailDialog(string oldEmail)
    {
        var acc = _accounts.FirstOrDefault(a => a.Email == oldEmail);
        if (acc == null || acc.Type == "blank") return;

        var dialog = new Window
        {
            Title = "修改邮箱（账号标识）",
            Owner = this,
            Width = 390,
            Height = 225,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(0xF6, 0xF7, 0xFF)),
            FontFamily = FontFamily
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(new TextBlock
        {
            Text = "修改邮箱（账号标识）",
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        });
        root.Children.Add(new TextBlock
        {
            Text = "将同步迁移该账号的运行态 Cookie、localStorage 与额度缓存；若源文件位于 data\\cookies\\ 下也会一并改名（外部导入路径保持不变）。",
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        });

        root.Children.Add(new TextBlock
        {
            Text = "新邮箱 / 账号标识",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromRgb(0x6B, 0x72, 0x80)),
            Margin = new Thickness(0, 0, 0, 4)
        });
        var emailBox = new TextBox { Height = 28, Text = acc.Email, Margin = new Thickness(0, 0, 0, 8) };
        root.Children.Add(emailBox);

        var errText = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0xD1, 0x38, 0x2E)),
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 8)
        };
        root.Children.Add(errText);

        var btnRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 4, 0, 0)
        };
        var cancelBtn = new Button { Content = "取消", Width = 72, Height = 28, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var okBtn = new Button { Content = "保存", Width = 84, Height = 28, IsDefault = true };
        okBtn.Click += async (_, _) =>
        {
            var targetEmail = (emailBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(targetEmail))
            {
                errText.Text = "邮箱 / 账号标识不能为空";
                errText.Visibility = Visibility.Visible;
                return;
            }
            if (targetEmail != oldEmail &&
                _accounts.Any(a => a.Email != oldEmail && string.Equals(a.Email, targetEmail, StringComparison.OrdinalIgnoreCase)))
            {
                errText.Text = $"邮箱已存在：{targetEmail}";
                errText.Visibility = Visibility.Visible;
                return;
            }
            okBtn.IsEnabled = false;
            var err = await RenameEmailAsync(oldEmail, targetEmail);
            if (err == null)
            {
                dialog.DialogResult = true;
                dialog.Close();
            }
            else
            {
                errText.Text = err;
                errText.Visibility = Visibility.Visible;
                okBtn.IsEnabled = true;
            }
        };
        btnRow.Children.Add(cancelBtn);
        btnRow.Children.Add(okBtn);
        root.Children.Add(btnRow);

        dialog.Content = root;
        dialog.Loaded += (_, _) => { emailBox.Focus(); emailBox.SelectAll(); };
        dialog.ShowDialog();
    }

    private async Task<string?> RenameEmailAsync(string oldEmail, string newEmail)
    {
        if (oldEmail == newEmail) return null;
        var acc = _accounts.FirstOrDefault(a => a.Email == oldEmail);
        if (acc == null) return "账号不存在";

        var live = _pool.Get(oldEmail);
        var wasOpen = live != null;
        string? resumeUrl = null;
        List<CookieItem>? liveCookies = null;
        string? lsJson = null;

        if (live != null)
        {
            var cur = (live.CurrentUrl ?? "").Trim();
            if (cur.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                cur.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                resumeUrl = cur;
            }
            liveCookies = await live.ExportCookiesAsync();
            lsJson = await live.CaptureLocalStorageIfMuseAsync();
        }

        var newSecret = acc.Secret;
        if (acc.Type == "cookie")
        {
            try
            {
                var cookiesDirFull = Path.GetFullPath(AppPaths.CookiesDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var oldSecretFull = string.IsNullOrEmpty(acc.Secret) ? "" : Path.GetFullPath(acc.Secret);
                var isManaged = !string.IsNullOrEmpty(oldSecretFull) &&
                                oldSecretFull.StartsWith(cookiesDirFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                if (isManaged)
                {
                    var newSrc = AppPaths.SourceCookiePath(newEmail);
                    if (liveCookies is { Count: > 0 })
                    {
                        StoreService.SaveCookies(newSrc, liveCookies);
                    }
                    else if (File.Exists(acc.Secret))
                    {
                        if (!string.Equals(oldSecretFull, Path.GetFullPath(newSrc), StringComparison.OrdinalIgnoreCase))
                        {
                            Directory.CreateDirectory(Path.GetDirectoryName(newSrc)!);
                            File.Copy(acc.Secret, newSrc, overwrite: true);
                        }
                    }
                    else
                    {
                        StoreService.SaveCookies(newSrc, Array.Empty<CookieItem>());
                    }
                    if (!string.Equals(oldSecretFull, Path.GetFullPath(newSrc), StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Delete(acc.Secret); } catch { }
                    }
                    newSecret = newSrc;
                }

                var oldRt = AppPaths.RuntimeCookiePath(oldEmail);
                var newRt = AppPaths.RuntimeCookiePath(newEmail);
                if (liveCookies is { Count: > 0 })
                {
                    StoreService.SaveCookies(newRt, liveCookies);
                }
                else if (File.Exists(oldRt))
                {
                    if (!string.Equals(Path.GetFullPath(oldRt), Path.GetFullPath(newRt), StringComparison.OrdinalIgnoreCase))
                    {
                        Directory.CreateDirectory(AppPaths.RuntimeCookieDir);
                        File.Copy(oldRt, newRt, overwrite: true);
                    }
                }
                else if (!string.IsNullOrEmpty(newSecret) && File.Exists(newSecret))
                {
                    Directory.CreateDirectory(AppPaths.RuntimeCookieDir);
                    File.Copy(newSecret, newRt, overwrite: true);
                }
                if (!string.Equals(Path.GetFullPath(oldRt), Path.GetFullPath(newRt), StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(oldRt); } catch { }
                }
            }
            catch (Exception ex)
            {
                return $"迁移 Cookie 文件失败: {ex.Message}";
            }
        }

        var oldWd = AppPaths.AccountWebDataDir(oldEmail);
        var newWd = AppPaths.AccountWebDataDir(newEmail);
        try
        {
            if (!string.IsNullOrWhiteSpace(lsJson) && lsJson != "{}")
            {
                StoreService.SaveLocalStorageJson(newEmail, lsJson);
            }
            else
            {
                var oldLs = AppPaths.LocalStoragePath(oldEmail);
                var newLs = AppPaths.LocalStoragePath(newEmail);
                if (File.Exists(oldLs) && !string.Equals(Path.GetFullPath(oldLs), Path.GetFullPath(newLs), StringComparison.OrdinalIgnoreCase))
                {
                    Directory.CreateDirectory(newWd);
                    File.Copy(oldLs, newLs, overwrite: true);
                }
            }
            if (!string.Equals(Path.GetFullPath(oldWd), Path.GetFullPath(newWd), StringComparison.OrdinalIgnoreCase) && Directory.Exists(oldWd))
            {
                Directory.Delete(oldWd, true);
            }
        }
        catch { }

        if (live != null)
        {
            BrowserHostGrid.Children.Remove(live.WebView);
            _pool.Release(oldEmail, persist: false);
        }

        acc.Email = newEmail;
        acc.Secret = newSecret;
        acc.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        StoreService.RecordDeleted(oldEmail);
        StoreService.ClearDeleted(newEmail);
        StoreService.SaveAccounts(_accounts);

        if (_quotas.Remove(oldEmail, out var q))
        {
            _quotas[newEmail] = q;
            QuotaService.SaveCached(_quotas);
        }

        _selectedEmail = newEmail;
        if (_activeSessionKey == oldEmail) _activeSessionKey = null;
        UpdateHeaderAndRows();
        UpdateCenterPanel();
        UpdateSidebar();
        SetStatus($"已将邮箱修改为 {newEmail}");

        if (wasOpen && acc.Type == "cookie")
        {
            await OpenAccountAsync(newEmail, resumeUrl);
        }
        return null;
    }
}
