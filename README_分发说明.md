<!--
  上号器 2.0 — 干净分发版
  打包时间：2026-12-09
  来源：muse_loader2/dist（已剔除 data 目录）
-->

# 上号器 2.0

## 怎么用

双击 `启动.bat`，或直接运行 `上号器2.0.exe`。

首次启动会在 exe 同级目录自动创建 `data\`，存：

```
data\accounts.json     账号库
data\config.json       配置
data\profiles\<邮箱>\  每个号独立的 WebView2 配置目录（cookie 隔离）
```

## 系统要求

- Windows 10 / 11 x64
- 不需要装 .NET（已自带运行时）
- 需要 WebView2 运行时（Win10 1803+ 和 Win11 自带；Win10 早期版本如果缺，装一次
  Microsoft Edge WebView2 Runtime 即可）

## 这个包里有什么

```
上号器2.0.exe              主程序
上号器2.0.dll             程序集
*.dll                     .NET 8 自包含运行时 + WinForms/WPF + WebView2
runtimes\                 原生运行时
zh-Hans\                  中文资源
启动.bat                  启动脚本
```

268 个文件，约 147 MB。

## 这个包里没有什么

**不含任何账号数据、cookie、浏览器配置或运行日志。**

原 `dist\data\` 目录（11 个账号 + 11252 个 WebView2 profile 文件）已在打包时整体排除。
拿到这个包的人打开是空库，需要自己导入账号。

## 首次使用

1. 启动程序
2. 把账号按格式粘进导入框（支持 `邮箱----取码链接` 或 `邮箱----密码----client_id----refresh_token`）
3. 选中账号，点开浏览器登录

## 每个号独立 profile

程序会为每个邮箱建一个独立的 WebView2 userDataFolder：

```
data\profiles\<安全化的邮箱名>\
```

cookie、localStorage、缓存全部隔离，切号不会串。

**这也是为什么不能直接把 data 目录复制给别人**：里面每个 profile 都带着那个号的
真实登录态。

## 保活数量

配置项 `KeepAlive`：

```
1   只留当前号（最省内存，切号重开约 1-3 秒）
3   最近用过的 3 个号都留着（默认，切这几个秒切）
0   全部常开（内存吃得多）
```

超出数量按「最久没用过」淘汰。
