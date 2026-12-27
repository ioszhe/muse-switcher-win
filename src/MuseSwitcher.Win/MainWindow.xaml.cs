using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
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
        : (string.IsNullOrWhiteSpace(Quota.Extra) ? Quota.Text : $"{Quota.Text} · {Quota.Extra}");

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
    private readonly SessionPool _pool = new();
    private readonly ObservableCollection<AccountRowVm> _rows = new();
    private List<Account> _accounts = new();
    private Dictionary<string, QuotaInfo> _quotas = new(StringComparer.Ordinal);
    private AppConfig _config = new();
    private string? _selectedEmail;
    private string? _activeSessionKey;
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

    private void UpdateHeaderAndRows()
    {
        SummaryBadge.Text = $"{_accounts.Count} 个账号 · {_pool.Count} 个已开";
        AccountCountText.Text = _accounts.Count.ToString();
        AliveCountText.Text = $"· 存活 {_pool.Count}";

        var query = (SearchBox.Text ?? "").Trim();
        var filtered = string.IsNullOrEmpty(query)
            ? _accounts
            : _accounts.Where(a =>
                a.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                a.Email.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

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
            ToolbarExportBtn.Visibility = active.IsBlank ? Visibility.Collapsed : Visibility.Visible;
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

        var isCookie = acc.Type == "cookie";
        RefreshQuotaBtn.Visibility = isCookie ? Visibility.Visible : Visibility.Collapsed;
        ResetReloginBtn.Visibility = isCookie ? Visibility.Visible : Visibility.Collapsed;
        SidebarExportBtn.Visibility = isCookie ? Visibility.Visible : Visibility.Collapsed;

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

    private async Task OpenAccountAsync(string email)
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

            await session.InitializeAndStartAsync();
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

    private void ReleaseSession(string email)
    {
        var s = _pool.Get(email);
        if (s != null)
        {
            BrowserHostGrid.Children.Remove(s.WebView);
            _pool.Release(email, persist: true);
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
        else
        {
            var rtPath = AppPaths.EnsureRuntimeCookie(acc.Email, acc.Secret) ?? acc.Secret;
            cookies = StoreService.LoadCookies(rtPath);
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
        foreach (var line in lines)
        {
            var acc = StoreService.ParseAccountLine(line);
            if (acc == null) continue;
            if (_accounts.Any(a => a.Email == acc.Email)) continue;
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
        UpdateHeaderAndRows();
        SetStatus("账号顺序已保存");
    }

    // 右键菜单
    private void AccountContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu cm)
        {
            _ctxEmail = (cm.PlacementTarget as FrameworkElement)?.Tag as string ?? cm.Tag as string;
        }
    }
    private void CtxOpen_Click(object sender, RoutedEventArgs e) { if (_ctxEmail != null) _ = OpenAccountAsync(_ctxEmail); }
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
    private void ToolbarExportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionKey != null) _ = ExportCookieFileAsync(_activeSessionKey);
    }
    private void ReleaseActiveBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeSessionKey != null) ReleaseSession(_activeSessionKey);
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
    private void SidebarExportBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) _ = ExportCookieFileAsync(_selectedEmail);
    }
    private void DeleteSelectedBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedEmail != null) ConfirmDeleteAccount(_selectedEmail);
    }
}
