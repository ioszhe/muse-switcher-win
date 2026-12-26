<div align="center">

<img src="assets/AppIcon.png" width="128" height="128" alt="上号器 2.0 图标" />

# 上号器 2.0 (Windows)

轻量级 Windows **Muse 多账号隔离管理与秒切工具**

基于 **.NET 8 (WPF) + Microsoft Edge WebView2 独立 Profile 隔离** 构建，参照 macOS 版 `v2.0.1` 源码完整复刻。

</div>

---

## 📥 下载

前往本仓库 **[Releases](https://github.com/ioszhe/muse-switcher-win/releases)** 页面下载构建好的 `muse-switcher-win-x64.zip`，解压后双击 **`启动.bat`** 或直接运行 **`上号器2.0.exe`** 即可使用。

> 每次推送到 `main` 分支都会通过 GitHub Actions (`windows-latest`) 自动编译并生成 `win-x64` 自包含构建产物。

---

## ✨ 功能特性（对齐 macOS v2.0.1）

- **多账号 WebView2 独立隔离会话**
  - 每个账号拥有独立的 WebView2 `userDataFolder`（`data\profiles\<安全邮箱>\`）与独立的 `data\runtime_cookies\<安全邮箱>.txt`，运行态 Cookie 不回写原始导入文件。
  - 保活会话采用 `Visibility` 切换，**秒切不刷新**；支持 `KeepAlive` 策略（`0` 不限 / `1` 仅当前 / `N` 最近 N 个）。
- **内置页工具栏 & 独立隔离弹窗**
  - 实时显示当前页面 URL，支持后退、前进、输入地址前往、复制链接、刷新、导出 Cookie、释放此页。
  - `target="_blank"` / `window.open()`（如 Meta 账户中心）在**独立隔离弹窗窗口**打开，共享当前账号的 `CoreWebView2Environment`（Cookie 与 `window.opener`），不刷新主页面。
- **高保真 Cookie 注入与 Meta SSO 补注**
  - 保留域名 Cookie 前导点（如 `.muse.ai`、`.meta.com`），正确处理 `__Host-` 前缀、`HttpOnly`、`Secure`、`SameSite`。
  - 若已有 `muse.ai` 登录态但缺失 `meta.com` 的 `fs` 登录态，自动成对补注 `meta.com` SSO Cookie。
- **设备 ID 保护与「清空重登」**
  - 仅在 `muse.ai` 域名下读写 `data\webdata\<账号>\localStorage.json`（保留 `hatch:debug:device-id`）。
  - 「清空重登」带二次确认，仅清理会话 Cookie 与缓存，保留 `localStorage.json` 及设备凭证 Cookie（`datr`、`hatch_native_auth_device`、`__Host-hatch_one_tap`、`ig_did`），然后从原始 Cookie 文件重新注入并打开。
- **订阅额度查询与缓存**
  - 内置纯 C# `HttpClient` 请求 Muse Next.js Server Action（仅发送 `muse.ai` Cookie，支持 HTTP 409 自动发现新 Action ID），支持单号刷新与 4 并发批量刷新，缓存于 `data\quotas.json`。
- **账号库管理**
  - 搜索过滤、自定义备注名、拖拽排序、右键菜单、空白隔离页、Cookie 文件导出。

> **数据目录与隐私说明**：所有账号、Cookie、WebView2 Profile 及额度缓存默认遵循 Windows 规范保存在 `%LOCALAPPDATA%\MuseSwitcher\data\`（可通过 `MUSE_DATA_DIR` 覆盖）。若检测到新目录为空且旧版 `.exe` 同级 `data\` 存在，首次启动时会自动复制迁移且保留旧目录备份。

> **说明**：macOS 版中的 `ego lite` 磁盘 Cookie 解密依赖 macOS Keychain（`ego safe storage`），Windows 端使用原生 **Cookie txt 导入/导出 + WebView2 隔离会话** 作为主流程。

---

## 📁 目录结构

```text
muse-switcher-win/
├── .github/workflows/
│   └── build-win.yml          # Windows x64 自动编译工作流
├── assets/
│   ├── AppIcon.png            # 1024×1024 应用图标源文件
│   └── AppIcon.ico            # 多尺寸 Windows 图标包
├── src/MuseSwitcher.Win/
│   ├── MuseSwitcher.Win.csproj
│   ├── App.xaml / .cs         # 全局浅色毛玻璃风格样式
│   ├── MainWindow.xaml / .cs  # 三栏主界面（账号列表 / WebView2 / 账号信息栏）
│   ├── PopupWindow.xaml / .cs # 共享隔离环境的独立弹窗窗口
│   ├── IsolatedSession.cs     # 单账号 WebView2 会话与 Cookie / localStorage 持久化
│   ├── SessionPool.cs         # 保活会话池与「清空重登」标记
│   ├── StoreService.cs        # 账号库、配置、Cookie 解析与设备 ID 保留
│   ├── QuotaService.cs        # Muse 订阅额度并发查询与缓存
│   ├── AppPaths.cs            # data\ 目录与日志路径管理
│   └── Models.cs              # Account / AppConfig / QuotaInfo / CookieItem
├── MuseSwitcher.Win.sln
├── 启动.bat
├── README_分发说明.md
├── .gitignore
└── README.md
```

---

## 📝 账号导入格式

每行一条记录，支持以下 4 种格式：

1. **纯 Cookie 文件路径**（Windows 或类 Unix 路径均可）：
   ```text
   C:\cookies\user@example.com.txt
   ```
2. **邮箱 + Cookie 文件路径**：
   ```text
   user@example.com----C:\cookies\cookie.txt
   ```
3. **邮箱 + 取码链接**：
   ```text
   user@example.com----https://example.com/code-link
   ```
4. **邮箱 + OAuth 凭据**：
   ```text
   user@example.com----password----client_id----refresh_token
   ```

---

## 🔨 本地编译（Windows）

需要 **.NET 8 SDK**（Windows 10 / 11）：

```powershell
dotnet publish src/MuseSwitcher.Win/MuseSwitcher.Win.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -o publish
```

运行环境要求：
- **Windows 10 / 11 (x64)**
- **Microsoft Edge WebView2 Runtime**（Win10 1803+ 与 Win11 自带）

---

## 🔒 本地数据与隐私安全

首次启动会在 `上号器2.0.exe` 同级目录自动创建 `data\`：

```text
data\
├── accounts.json         # 账号库
├── config.json           # 配置（含 KeepAlive）
├── quotas.json           # 额度缓存
├── runtime_cookies\      # 运行态 Cookie 副本（不回写源文件）
├── webdata\<账号>\       # muse.ai localStorage.json（含设备 ID）
└── profiles\<账号>\      # 每个账号独立的 WebView2 userDataFolder
```

`data\` 已通过 `.gitignore` 严格排除，请勿将包含个人登录态的数据目录分享或提交至仓库。

---

## 🔗 相关项目

- macOS 原生版：[muse-switcher-mac](https://github.com/ioszhe/muse-switcher-mac)
