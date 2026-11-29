# 跨平台客户端（ais2api Client）

**结论先行**：`ais2api Client` 是基于 Avalonia（`.NET 10`）构建的原生跨平台客户端，覆盖 Windows、Linux、Android 与 macOS 四个平台。Windows 与 Linux 正式版直接内置双引擎开箱即用，Android APK 无需 Termux 即可在本机运行网关，macOS 版用于安全管理远端网关。

## 1. 四端能力矩阵

| 平台与架构 | 运行模式 | 内置本机网关与引擎 | 凭据安全存储 | 最低系统要求 |
|---|---|---|---|---|
| **Windows x64** | 本机网关 + 多远端管理 | SpiderMonkey `158.0.1` + 内嵌 `fpgen` + Camoufox `158.0.1-beta.41` | Windows DPAPI（当前用户） | Windows 10 / 11 64 位 |
| **Linux x64 / ARM64** | 本机网关 + 多远端管理 | SpiderMonkey `158.0.1` + 内嵌 `fpgen` + Camoufox `158.0.1-beta.41` | `libsecret` / 加密本地库 | Ubuntu 24.04 / Debian 12+ 等主流发行版 |
| **Android ARM64** | 本机一体机 + 多远端管理 | 原生 `libais2api_exec.so`（SpiderMonkey `158.0.1` + 内嵌 `fpgen`） | `AndroidKeyStore`（AES-256-GCM） | Android 9.0（API 28）及以上，64 位 ARM |
| **macOS ARM64** | 纯远程管理 | 无（不内置服务端与浏览器） | macOS 钥匙串 / 加密本地库 | macOS 13.0+（Apple Silicon） |

> 独立 CLI 服务端包（`ais2api`）仍保持轻量分发（不含浏览器与客户端界面），适合服务器、Docker 与 Termux 命令行部署，详见 [快速开始](getting-started.md)。

## 2. 发行包格式与选型（10 种产物）

所有发行包在 [GitHub Releases](https://github.com/mananekoha114/ais2api/releases) 均附带 LF 换行的 `.sha256` 校验文件：

| 平台 | 文件名（`<ver>` 为版本号） | 数据目录位置 | 适用场景 |
|---|---|---|---|
| **Windows x64** | `ais2api-client-<ver>-Windows-AMD64.7z` | 解压目录同级（含 `portable.flag`） | 绿色便携，解压即用，整目录可迁移 |
| **Windows x64** | `ais2api-client-<ver>-Windows-AMD64.msi` | `%LOCALAPPDATA%\ais2api` | 标准每用户安装（无需管理员权限），含开始菜单与桌面快捷方式 |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.tar.gz` | `~/.config/ais2api`（可改名 `portable.flag.example` 启用便携） | 通用归档，附 `install-desktop.sh` 注册桌面图标 |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.deb` | `~/.config/ais2api` | Ubuntu / Debian 直接 `apt install ./xxx.deb` |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.AppImage` | `~/.config/ais2api` | 单文件可执行，无需安装系统依赖 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.tar.gz` | `~/.config/ais2api` | ARM64 Linux 桌面与单板机通用归档 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.deb` | `~/.config/ais2api` | ARM64 Ubuntu / Debian 安装包 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.AppImage` | `~/.config/ais2api` | ARM64 单文件 AppImage |
| **macOS ARM64** | `ais2api-client-<ver>-macOS-ARM64.dmg` | `~/Library/Application Support/ais2api` | 拖入 `/Applications`，远程管理其他设备网关 |
| **Android ARM64** | `ais2api-client-<ver>-Android-ARM64.apk` | 应用私有存储 `FilesDir` | 独立手机一体机，内置本机网关与前台保活 |

## 3. Windows 与 Linux 开箱即用双引擎

- **零额外下载**：Windows 与 Linux 桌面正式包直接内置静态链接的 **SpiderMonkey `158.0.1`**、内嵌 **`fpgen`** 指纹模型以及官方锁定版 **Camoufox `158.0.1-beta.41`**，安装后无需联网拉取 1.3 GB 浏览器即可在 `auto`、`spidermonkey`、`camoufox` 三种后端间切换。
- **Linux `libicu` 自动探测**：`.deb` 包通过 `t64 | non-t64` 语法兼容声明 `libicu`、GTK3、X11、NSS 与 ALSA 依赖；`.tar.gz`（`ais2api-client-launch.sh`）与 `.AppImage`（`AppRun`）在精简系统未安装 `libicuuc.so.*` 时会自动回退到 `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`，避免启动崩溃。
- **Linux `.tar.gz` 桌面图标安装**：解压后可执行 `./install-desktop.sh` 写入 `~/.local/share/applications/ais2api-client.desktop` 及多尺寸图标；卸载快捷方式执行 `./install-desktop.sh --uninstall`。
- **升级保留数据**：`.msi`、`.deb` 与 `.AppImage` 均不含 `portable.flag`，升级或重装程序不会覆盖用户数据目录中的 `config.json` 与 SQLite 数据库。

## 4. Android APK 一体机使用说明

Android 版不依赖 Termux、Root 或 `proot`，直接将 16 KB 页对齐的原生网关 `libais2api_exec.so` 打包进 APK。

### 4.1 首次启动与本机接口

1. 安装 `ais2api-client-<ver>-Android-ARM64.apk`（需 Android 9.0 及以上 64 位设备）。
2. 打开应用后，顶部快捷控制栏点击 **启动本机服务**：
   - 首次运行会自动导出系统信任根证书并初始化配置，使用内置 SpiderMonkey + `fpgen` 引擎瞬间就绪。
   - 网关默认监听本机回环地址 **`http://127.0.0.1:18451/v1`**（兼容 OpenAI Chat Completions、Responses、Anthropic Messages 与 Gemini 原生接口）。
3. 在手机上的 AI 对话应用（如 RikkaHub、Cherry Studio 等）填写：
   - **Base URL**：`http://127.0.0.1:18451/v1`
   - **API Key**：在客户端「设置」页配置的 `api_key`

### 4.2 后台保活与通知栏控制

- **常驻前台服务**：网关启动后通过 `GatewayForegroundService` 在状态栏显示运行状态与当前活跃生成数。
- **通知栏快捷操作**：无需切回应用，可直接在通知栏点击 **切换下一账号** 或 **停止服务**。
- **忽略电池优化**：部分厂商系统会在息屏后冻结后台网络连接。请在客户端 **设置 -> 后台保活** 中点击 **请求忽略电池优化**，并按需授予通知权限（Android 13+）。

## 5. 跨设备配置同步（`.ais2vault`）

客户端与服务端均支持加密配置包 `.ais2vault`（v1 格式，基于 `Argon2id` 密钥派生 + `AES-256-GCM` 认证加密）：

1. 在电脑端「账号 / 导入导出」页选择 **导出加密凭据库（`.ais2vault`）** 并设置强口令。
2. 将 `.ais2vault` 文件传输到手机或另一台电脑。
3. 在目标设备的客户端选择 **导入 `.ais2vault`** 并输入口令，即可离线安全迁移账号与配置，不经第三方中转服务器。

## 6. 零 HTTP 管理暴露安全模式

当本机只需要通过客户端管理、且不希望对外或对本机浏览器开放 WebUI 与 HTTP 管理端点时，可在设置中关闭 **HTTP 管理界面**（对应配置项 `"admin_http_enabled": false`）：

- `/api/admin/v1/*` 与 WebUI 静态页将统一返回 `404`，缩小攻击面。
- 客户端自动通过本机高权限受限通道（Windows Named Pipe / Linux 与 Android 私有 Unix Domain Socket）以二进制 **`ACP v2`** 协议管理网关，所有功能不受影响。
- 数据接口 `/v1/*` 与 `/v1beta/*` 保持正常提供服务。

## 7. macOS 首次打开放行（Gatekeeper）

macOS 版为开源自构建的 Ad-hoc 签名包（未经过 Apple Developer 付费公证）。拖入 `/Applications` 后，若首次打开提示“无法验证开发者”或“已损坏”，请任选以下方式放行：

**方式 A：终端移除隔离属性（推荐）**

```sh
xattr -cr /Applications/ais2api-client.app
```

**方式 B：系统设置图形界面**

1. 双击打开 `/Applications/ais2api-client.app` 一次，关闭弹窗。
2. 打开 **系统设置 -> 隐私与安全性**。
3. 在 **安全性** 区域找到 `ais2api-client.app`，点击 **仍要打开** 并确认。

## 8. 许可证与源码获取声明

- `ais2api`、`ais2api-client`、内置 SpiderMonkey 与内置 Camoufox 均采用或受 **MPL-2.0** 覆盖。
- 每个安装包都在 `share/doc/ais2api/`（Android APK 位于 `assets/notices/share/doc/ais2api/`，客户端「设置 -> 许可与源码」页可直接查看）随包附带：
  - `LICENSE`、`NOTICE`、`THIRD_PARTY_NOTICES.md`、`SOURCE_OFFER.md`
  - `licenses/client/` 下全部客户端依赖许可全文
  - `licenses/camoufox/SOURCE_AND_LICENSE.txt`（桌面开箱即用包）

## 9. 自行构建与验包（开发者参考）

仓库提供统一的跨平台打包与验包脚本（均仅依赖 Python 3 标准库）：

```sh
# 打包当前平台全部客户端产物（需已准备好 C++ 核心安装目录或 NDK）
python3 scripts/build-client.py --platform windows-x64 --core-install-dir build/windows-sm/install
python3 scripts/build-client.py --platform linux-x64 --core-install-dir build/linux/install
python3 scripts/build-client.py --platform macos-arm64
python3 scripts/build-client.py --platform android-arm64 --android-so build/android-arm64/libais2api_exec.so

# 校验任意客户端安装包的结构、架构、16 KB 对齐、签名、许可证与 SHA-256
python3 scripts/check-client-package.py build/client-pkg/packages/ais2api-client-*.apk
```

本地快速联调桌面端时可附加 `--without-camoufox` 跳过内置 Camoufox（正式发布请勿使用该参数）。
