using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MuseSwitcher.Win;

/// <summary>
/// 独立隔离弹窗窗口：与所属账号共享同一个 CoreWebView2Environment（Cookie / window.opener），不刷新主页面。
/// </summary>
public partial class PopupWindow : Window
{
    private readonly CoreWebView2Environment _env;
    private readonly string _initialUrl;
    private readonly string _accountLabel;
    private readonly IsolatedSession _ownerSession;
    private bool _editingUrl;

    public WebView2 WebView => PopupWebView;

    public PopupWindow(CoreWebView2Environment env, string initialUrl, string accountLabel, IsolatedSession ownerSession)
    {
        InitializeComponent();
        _env = env;
        _initialUrl = initialUrl ?? "";
        _accountLabel = accountLabel;
        _ownerSession = ownerSession;
        Title = $"{_accountLabel} · 弹窗";
        UrlBox.Text = _initialUrl;
        if (Application.Current.MainWindow != null &&
            Application.Current.MainWindow != this &&
            Application.Current.MainWindow.IsVisible)
        {
            Owner = Application.Current.MainWindow;
        }
    }

    public async Task<CoreWebView2?> EnsureInitializedAsync()
    {
        await PopupWebView.EnsureCoreWebView2Async(_env);
        var core = PopupWebView.CoreWebView2;

        core.SourceChanged += (_, _) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!_editingUrl && !string.IsNullOrEmpty(core.Source))
                {
                    UrlBox.Text = core.Source;
                }
                BackBtn.IsEnabled = core.CanGoBack;
                ForwardBtn.IsEnabled = core.CanGoForward;
            });
        };

        core.DocumentTitleChanged += (_, _) =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (!string.IsNullOrWhiteSpace(core.DocumentTitle))
                {
                    Title = $"{_accountLabel} · {core.DocumentTitle}";
                }
            });
        };

        core.NavigationCompleted += async (_, _) =>
        {
            await _ownerSession.AutoPersistCookiesOnlyAsync();
        };

        core.WindowCloseRequested += (_, _) =>
        {
            Dispatcher.InvokeAsync(Close);
        };

        BackBtn.IsEnabled = core.CanGoBack;
        ForwardBtn.IsEnabled = core.CanGoForward;
        return core;
    }

    private void NavigateFromBox()
    {
        var text = UrlBox.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            PopupWebView.CoreWebView2?.Navigate(uri.AbsoluteUri);
            _editingUrl = false;
        }
    }

    private void BackBtn_Click(object sender, RoutedEventArgs e)
    {
        if (PopupWebView.CoreWebView2?.CanGoBack == true) PopupWebView.CoreWebView2.GoBack();
    }

    private void ForwardBtn_Click(object sender, RoutedEventArgs e)
    {
        if (PopupWebView.CoreWebView2?.CanGoForward == true) PopupWebView.CoreWebView2.GoForward();
    }

    private void UrlBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateFromBox();
            Keyboard.ClearFocus();
        }
    }

    private void UrlBox_GotFocus(object sender, RoutedEventArgs e) => _editingUrl = true;

    private void UrlBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _editingUrl = false;
        var src = PopupWebView.CoreWebView2?.Source;
        if (!string.IsNullOrEmpty(src)) UrlBox.Text = src;
    }

    private void GoBtn_Click(object sender, RoutedEventArgs e) => NavigateFromBox();

    private void CopyBtn_Click(object sender, RoutedEventArgs e)
    {
        var url = PopupWebView.CoreWebView2?.Source;
        if (string.IsNullOrEmpty(url)) url = UrlBox.Text;
        if (!string.IsNullOrEmpty(url)) Clipboard.SetText(url);
    }

    private void ReloadBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(PopupWebView.CoreWebView2?.Source))
        {
            PopupWebView.CoreWebView2.Reload();
        }
        else if (!string.IsNullOrEmpty(_initialUrl))
        {
            NavigateFromBox();
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        try { PopupWebView.Dispose(); } catch { }
        base.OnClosed(e);
    }
}
