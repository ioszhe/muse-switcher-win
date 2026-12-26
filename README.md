<div align="center">

<img src="assets/AppIcon.png" width="128" height="128" alt="上号器 2.0 图标" />

# 上号器 2.0 (Windows)

轻量级 Windows **Muse 多账号隔离管理与秒切工具**

基于 **.NET 8 + WebView2 独立 Profile 隔离** 构建，开箱即用，无需额外安装 .NET 运行时。

</div>

---

## 📥 下载

前往本仓库 **[Releases](https://github.com/ioszhe/muse-switcher-win/releases)** 页面下载最新的 `muse-switcher-win-x64.zip`，解压后即可使用。

> 源码暂未单独整理，本仓库当前提供干净的 **Windows x64 自包含分发版**（已剔除所有账号数据、Cookie 及 WebView2 缓存）。

---

## 🚀 快速开始

1. 解压 `muse-switcher-win-x64.zip` 到任意目录
2. 双击 **`启动.bat`**，或直接运行 **`上号器2.0.exe`**
3. 将账号按格式粘贴到导入框并导入
4. 选中账号，点击打开浏览器即可进入独立隔离环境登录

---

## ✨ 核心特性

- **独立 Profile Cookie 隔离**  
  为每个账号在 `data\profiles\<安全化的邮箱名>\` 下建立独立的 WebView2 `userDataFolder`，Cookie、`localStorage`、缓存全部隔离，切号不串号。
- **开箱即用（.NET 8 自包含）**  
  内置完整运行时，无需另行安装 .NET。
- **保活淘汰策略（`KeepAlive`）**  
  支持按最近使用时间自动淘汰超出数量限制的后台会话，兼顾秒切体验与内存占用：
  - `1`：只保留当前号（最省内存，切号重开约 1–3 秒）
  - `3`：保留最近使用的 3 个号（默认，秒切）
  - `0`：全部常开（内存占用较高）

---

## 📝 账号导入格式

支持以下格式（每行一条）：

1. **邮箱 + 取码链接**：
   ```text
   user@example.com----https://example.com/code-link
   ```
2. **邮箱 + OAuth 凭据**：
   ```text
   user@example.com----password----client_id----refresh_token
   ```

---

## 💻 系统要求

- **Windows 10 / 11 (x64)**
- 无需安装 .NET（已自包含运行时）
- 需要 **Microsoft Edge WebView2 Runtime**（Windows 10 1803+ 与 Windows 11 已自带；早期版本若缺失可从微软官网安装一次）

---

## 📁 本地数据目录与隐私安全

首次启动会在 `上号器2.0.exe` 同级目录自动创建 `data\`：

```text
data\
├── accounts.json         # 账号库
├── config.json           # 配置（含 KeepAlive）
└── profiles\<邮箱>\      # 每个账号独立的 WebView2 配置目录
```

> **安全提醒**：`data\profiles\` 中包含各账号的真实登录态，请勿将包含个人 `data\` 的目录打包分享或上传至公开仓库。

---

## 🔗 相关项目

- macOS 原生版：[muse-switcher-mac](https://github.com/ioszhe/muse-switcher-mac)
