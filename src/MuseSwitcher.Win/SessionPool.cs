namespace MuseSwitcher.Win;

/// <summary>
/// 隔离会话池：按邮箱管理多个保活 WebView2 实例，支持「清空重登」保留设备 ID。
/// </summary>
public sealed class SessionPool
{
    private readonly Dictionary<string, IsolatedSession> _sessions = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IsolatedSession> Sessions => _sessions;
    public int Count => _sessions.Count;

    public event Action? SessionsChanged;

    public IsolatedSession? Get(string? email)
    {
        if (string.IsNullOrEmpty(email)) return null;
        return _sessions.TryGetValue(email, out var s) ? s : null;
    }

    public IsolatedSession CreateOrReplace(string email, string label, string? cookiePath, bool isBlank)
    {
        if (_sessions.TryGetValue(email, out var existing))
        {
            existing.StopAndDispose(persist: true);
            _sessions.Remove(email);
        }
        var session = new IsolatedSession(email, label, cookiePath, isBlank);
        _sessions[email] = session;
        SessionsChanged?.Invoke();
        return session;
    }

    public void Release(string email, bool persist = true)
    {
        if (_sessions.Remove(email, out var s))
        {
            s.StopAndDispose(persist);
            SessionsChanged?.Invoke();
        }
    }

    public void ReleaseAll(bool persist = true)
    {
        foreach (var s in _sessions.Values.ToList())
        {
            s.StopAndDispose(persist);
        }
        _sessions.Clear();
        SessionsChanged?.Invoke();
    }

    /// <summary>
    /// 清空重登：先关闭现有实例（不回写旧运行态），保留设备 ID cookie 和 localStorage.json，
    /// 并打上 .pending_clear 标记以便下次打开时清理 WebView2 的 Cookie/缓存后重新注入。
    /// </summary>
    public void ResetStore(string email, string? sourceCookiePath)
    {
        Release(email, persist: false);
        StoreService.ResetRuntimeCookiePreservingDeviceIds(email, sourceCookiePath);
        IsolatedSession.MarkPendingClear(email);
    }

    public void EvictExcept(HashSet<string> keptEmails)
    {
        var victims = _sessions.Keys.Where(k => !keptEmails.Contains(k)).ToList();
        foreach (var key in victims)
        {
            Release(key, persist: true);
        }
    }
}
