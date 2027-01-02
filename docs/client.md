# 跨平台客户端（ais2api Client）

**结论先行**：`ais2api Client` 是基于 Avalonia 12（`.NET 10`）与 Fluent 2 设计语言构建的原生跨平台客户端，覆盖 Windows、Linux、Android 与 macOS 四个平台，支持中英双语、多网关管理、系统托盘与通知、命令面板、快捷键与账号批量操作。Windows 与 Linux 正式版直接内置双引擎开箱即用，Android APK 无需 Termux 即可在本机运行网关，macOS 版用于安全管理远端网关。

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
| **Windows x64** | `ais2api-client-<ver>-Windows-AMD64.7z` | 解压目录同级（含 `portable.flag`，状态位于 `data/client/`） | 绿色便携，解压即用，整目录可迁移 |
| **Windows x64** | `ais2api-client-<ver>-Windows-AMD64.msi` | `%LOCALAPPDATA%\ais2api` | 标准每用户安装（无需管理员权限），含开始菜单与桌面快捷方式 |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.tar.gz` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api`（可改名 `portable.flag.example` 启用便携） | 通用归档，附 `install-desktop.sh` 注册桌面图标 |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.deb` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api` | Ubuntu / Debian 直接 `apt install ./xxx.deb` |
| **Linux x64** | `ais2api-client-<ver>-Linux-X64.AppImage` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api` | 单文件可执行，无需安装系统依赖 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.tar.gz` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api` | ARM64 Linux 桌面与单板机通用归档 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.deb` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api` | ARM64 Ubuntu / Debian 安装包 |
| **Linux ARM64** | `ais2api-client-<ver>-Linux-ARM64.AppImage` | 配置 `~/.config/ais2api`，数据与状态 `~/.local/share/ais2api` | ARM64 单文件 AppImage |
| **macOS ARM64** | `ais2api-client-<ver>-macOS-ARM64.dmg` | `~/Library/Application Support/ais2api/client` | 拖入 `/Applications`，远程管理其他设备网关 |
| **Android ARM64** | `ais2api-client-<ver>-Android-ARM64.apk` | 应用私有存储 `FilesDir` | 独立手机一体机，内置本机网关与前台保活 |

## 3. Windows 与 Linux 开箱即用双引擎

- **零额外下载**：Windows 与 Linux 桌面正式包直接内置静态链接的 **SpiderMonkey `158.0.1`**、内嵌 **`fpgen`** 指纹模型以及官方锁定版 **Camoufox `158.0.1-beta.41`**，安装后无需联网拉取 1.3 GB 浏览器即可在 `auto`、`spidermonkey`、`camoufox` 三种后端间切换。
- **Linux `libicu` 自动探测**：`.deb` 包通过 `t64 | non-t64` 语法兼容声明 `libicu`、GTK3、X11、NSS 与 ALSA 依赖；`.tar.gz`（`ais2api-client-launch.sh`）与 `.AppImage`（`AppRun`）在精简系统未安装 `libicuuc.so.*` 时会自动回退到 `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`，避免启动崩溃。
- **Linux `.tar.gz` 桌面图标安装**：解压后可执行 `./install-desktop.sh` 写入 `~/.local/share/applications/ais2api-client.desktop` 及多尺寸图标；卸载快捷方式执行 `./install-desktop.sh --uninstall`。
- **升级保留数据**：`.msi`、`.deb` 与 `.AppImage` 均不含 `portable.flag`，升级或重装程序不会覆盖用户数据目录中的 `config.json`、SQLite 数据库与客户端设置。

## 4. 界面、语言、首次启动与效率交互

### 外观、语言与自适应导航

- **主题与强调色**：内置 Fluent 2 浅色 / 深色 / 跟随系统主题，支持 5 套预设强调色（蓝、青、紫、梅、石板）及“跟随系统强调色”；Windows 11 默认启用 Mica 窗口材质，可在「设置」页关闭。
- **中英双语**：客户端默认跟随系统语言（中文系统显示简体中文，其他系统显示英文），可在「设置」页或命令面板即时切换（仅作用于客户端界面，WebUI 保持中文）。
- **自适应导航断点**：
  - 宽屏（`≥ 1008px`）：左侧展开导航栏，主区展示概览、账号、模型、API 密钥、用量、日志、配置、诊断，底部为工作区与设置，标题栏居中提供命令面板入口并支持切换当前网关。
  - 中屏（`641–1007px`）：左侧收起为图标导航栏，可随时展开浮层。
  - 窄屏与手机（`≤ 640px`）：底部五标签栏（概览、账号、用量、日志、更多），“更多”页聚合模型、API 密钥、配置、诊断、设置与工作区；Android 弹出软键盘时自动隐藏底栏。
- **用量趋势图**：用量页除汇总 KPI、占比条与逐次请求详情外，内置按查看者本地时区聚合的柱状趋势图（今天/昨天按小时，近 7 天/本月/全部等更长范围按天），支持在请求数、Tokens 与已知费用间切换。
- **动效、滚动与日志阅读**：在「设置 → 动效与阅读」中可开启**减少动效**（统一关闭页面切换动画与滚轮平滑过渡），也可独立开关**页面切换动画**、**平滑滚动**并调节滚轮平滑滚动速度（`0.5×–3.0×`）；**日志自动换行**与**日志字号**（`10–20 px`）在设置页与日志页工具栏（换行复选框及 `A-`/`A+`）间实时同步。
- **网关配置对齐与差异保存**：「配置」页覆盖服务端全部运行与限额配置（默认后端与故障切换冷却、推理接口 CORS 白名单、搜索变体暴露、默认安全阈值、GitHub 镜像、离线定价/配额源、按账号代理池 `proxy_pool`、日志策略 `logging` 的 5 项热更新字段、并发连接/请求读取/内存准入/工具注册表/条款冷却等），支持结构化增删模型别名与 `model_defaults` 本地格式校验；编辑器按稀疏差异追踪未保存改动并在底部显示保存/还原栏，对 7 项仅启动生效的配置项标注“需重启”。
- **日志配置与限时调试日志（ACP 实时同步）**：
  - 「配置」页新增「日志」热更新分组，可编辑 `logging.level`、`logging.http_audit`、`logging.rotate_mb`、`logging.keep_files` 与 `logging.mirror_to_service_log`，保存发送稀疏局部补丁且不触发重启提示。
  - 「日志」页与「诊断」页顶部均提供「限时调试日志」控制条，支持 `5 分钟` / `10 分钟` / `30 分钟` 一键开启与「立即关闭」（调用 ACP v2 `domain.diagnostics.debug_logging`），展示当前生效与配置对比及内存级隐私提示；客户端订阅 `diagnostics.debug_logging.changed` 推送事件，两页状态与倒计时实时同步（无论由哪一页、WebUI 触发或服务端到期自动恢复）。倒计时定时器仅在调试开启且页面前台可见时运行，未开启、切离页面或窗口隐藏到后台时立即停止，保持零空闲 CPU 占用。
- **代理池健康检查、账号出口绑定与错误提示对齐**：
  - 「配置」页支持热编辑 `proxy_pool` 全局策略与最多 64 个代理节点（含单节点 `relay` 覆盖与既有节点脱敏凭据保留），展示各节点实时健康状态、延迟、最近错误与绑定账号数，并支持按单节点或全池触发主动健康检查（通过 `ACP v2` `domain.proxies.status` / `domain.proxies.check`）。
  - 「账号」页展示每个账号的出口代理状态与实际生效节点，支持为单个账号选择固定出口（指定代理池节点、`direct` 直连、`global` 全局代理，或恢复自动粘性分配，对应 `domain.accounts.update`）。
  - 对 `region_blocked`、`cookie_region_blocked`、`account_unsupported`、`cookie_account_unsupported`、`proxy_pool_exhausted`、`proxy_check_in_progress`、`invalid_proxy_id` 与 `proxy_not_found` 提供与网关及 WebUI 一致的中英双语错误提示。

### 首次启动引导与设置文件位置

- **首次启动引导**：首次打开且尚未保存网关档案时弹出两步式引导：
  1. 选择接入方式——**本机网关**（推荐，macOS 自动隐藏）或 **远程网关**（填写 `wss://…/api/acp/v1` 与管理密码），也可点“跳过”。
  2. 连接就绪后展示当前网关 `/v1` 接入地址与下一步快捷入口（导入账号、创建 API 密钥、复制 `/v1` 地址）。
- **本机启动模式、开机自启与远程档案编辑**：
  - 本机网关启动策略支持三态配置（**自动启动或接管** `start_or_attach`、**仅接管已运行网关** `attach_only`、**手动启动** `manual`），可在「设置 → 系统」随时切换；桌面端（Windows / Linux）在同一页面提供可折叠的**本机网关高级覆盖**，允许自定义网关可执行文件路径、配置文件路径与附加环境变量（每行 `KEY=VALUE`）。
  - 桌面端支持**登录时自动启动**（Windows 当前用户注册表、Linux XDG Autostart、macOS `~/Library/LaunchAgents/`）与**静默启动到托盘**（命令行参数 `--minimized`，跳过主窗口弹出并在后台完成启动/接管）；桌面主窗口会记录上次正常尺寸、位置与最大化状态，下次启动按当前屏幕工作区自动钳制恢复。
  - 「工作区」页支持对已保存的远程网关档案进行**编辑与重新鉴权**（留空管理密码即沿用已存凭据，系统会先验证新地址与密钥可达后再原子更新档案与凭据库），并可单独开关“启动时自动连接”。
  - 「设置 → 数据」提供**重置窗口位置**与**恢复默认客户端设置**（仅还原偏好设置，不删除网关档案与凭据库）。
- **客户端状态文件位置**：客户端偏好设置（`client-settings.json`）与网关工作区档案（`workspace.json`）以原子写入方式保存在客户端状态目录（损坏时自动重命名为 `*.bad` 并回退默认值）：
  - **Windows / Linux 便携版**：`<程序目录>/data/client/`
  - **Windows 安装版（`.msi`）**：`%LOCALAPPDATA%\ais2api\client\`
  - **Linux 非便携版**：`$XDG_DATA_HOME/ais2api/client/`（默认 `~/.local/share/ais2api/client/`）
  - **macOS**：`~/Library/Application Support/ais2api/client/`
  - **Android**：`<FilesDir>/client/`

### 系统托盘与通知

- **四态托盘状态与左键动作**：桌面端托盘图标右下角根据当前网关状态绘制状态点（就绪、生成中、未就绪、已停止），悬停提示与右键菜单随语言和状态动态刷新，菜单提供打开窗口、启停/重启本机网关、复制 `/v1` 地址与退出；可在「设置 → 系统」选择单击托盘图标的动作（**激活主窗口** 或 **切换显示/隐藏**）。
- **通知路由、全局免打扰与五类开关**：窗口位于前台时告警以页内 `InfoBar` 提示，隐藏到托盘或后台时投递为系统原生通知（Windows 走免 AUMID 的 Win32 托盘气泡，Linux 走 FreeDesktop D-Bus `org.freedesktop.Notifications`，macOS 走系统通知，Android 走独立告警通知渠道）。可在「设置 → 通知」开启**全部静音（全局免打扰）**一键暂停所有通知，或按类别独立开关（账号过期、触发条款确认、无可用账号、本机网关启动失败、远程网关断开），同类事件默认 5 分钟内节流去重。

### 命令面板、快捷键与账号批量操作

- **中英双语命令面板**：按 `Ctrl+K`（macOS 为 `⌘K`）或点击标题栏搜索入口打开，无论当前界面语言为中文还是英文，均可同时按中英文标题与关键词检索页面跳转、本机网关启停/重启、复制 `/v1` 地址、探测全部账号、轮换账号、刷新模型、重载配置、导出诊断包以及切换主题/语言。
- **跨平台快捷键**（Windows / Linux 使用 `Ctrl`，macOS 自动映射为 `⌘`）：

  | 快捷键 | 动作 |
  |---|---|
  | `Ctrl+K` / `⌘K` | 打开或关闭命令面板 |
  | `Ctrl+1`…`9` / `⌘1`…`9` | 依次切换概览、账号、模型、API 密钥、用量、日志、配置、诊断、工作区 |
  | `Ctrl+,` / `⌘,` | 打开客户端设置 |
  | `F5` 或 `Ctrl+R` / `⌘R` | 刷新当前页面与网关健康状态 |
  | `Ctrl+F` / `⌘F` | 聚焦当前页搜索框（账号、模型、日志）或命令面板搜索框 |
  | `Esc` | 按层级关闭命令面板、模态对话框、网关浮层或紧凑侧栏；无覆盖层时返回上级页 |
  | `Alt+←` | 返回上级页（与标题栏返回键、鼠标侧键、Android 返回键一致） |

- **账号多选与批量操作**：「账号」页支持行首复选框勾选、`Ctrl`/`⌘`+点击单行切换、`Shift`+点击按当前可见列表区间连选（普通点击卡片仍进入账号详情）。选中后显示批量操作栏，支持**启用、禁用、清冷却、设置后端、导出 `.ais2vault`、同步到其他已连接网关、批量删除**；逐项执行时实时显示进度条，部分失败不中断其余账号，结束后保留失败项勾选并展示可关闭的失败汇总以便一键重试。

### 诊断包

向开发者报告问题时，在「诊断」页页头、「设置 → 数据」或命令面板中选择**导出诊断包**。不需要先连上网关：网关起不来、连不上时也能导出。

- **网关报告**：连着网关时通过当前连接取得；没连上但本机有网关时，由客户端调用 `ais2api diagnostics` 生成（服务停止时用本地数据）；远程网关没连上时这一部分跳过，并在包里写明原因。报告只含白名单字段，包括最近的故障、事件时间线与代理池 6 字段安全汇总（启用状态、策略、节点总数/启用数/健康数/异常数，不含主机名、端口或凭据）；「诊断」页亦直接展示该代理池汇总。
- **客户端记录**：客户端自己记录的事件（启动、页面操作失败、连接变化、本机网关启动失败和退出码、设置文件损坏等）和最近 5 份崩溃报告。
- **日志片段**（默认勾选，可以取消）：`service.log` 尾部的非 JSON 行和最新一份 Camoufox 日志的最后 200 行。
- **环境与设置**：系统、架构、运行时、界面语言、显示缩放、内存，以及脱敏后的客户端设置（不含窗口位置、本机网关覆盖路径及敏感环境变量值）和各网关的类型、连接状态、最近错误（不含名称、地址和路径）。
- 可以填写问题描述，原样写入 `description.txt`。**复制摘要**会把版本、连接、账号数和最近的故障整理成十来行文字，适合直接贴进聊天。

诊断包**不含** Cookie、API 密钥、管理密钥、凭据库、原始 `config.json` 和 `workspace.json`、数据库、请求内容以及 `AIS2API_CAMOUFOX_DEBUG` 留下的页面截图。网关报告按白名单生成；客户端记录、日志片段和错误信息按规则脱敏（邮箱、账号 ID、密钥、地址、IP、用户目录、本机用户名和计算机名等），只能尽力而为，发到公开场合前请自己检查。包里的 `manifest.json` 列出每个文件的状态（`ok`、`skipped:原因`、`error:代码`），并在已获取网关状态时记录白名单化的限时调试日志元数据（`debug_logging`）。

客户端记录保存在客户端状态目录（位置见上文“首次启动引导与设置文件位置”）下的 `diagnostics/`：`events.jsonl` 超过 512 KiB 时轮转为 `events.1.jsonl`，`crashes/` 只保留最新 5 份。「设置 → 数据 → 清除诊断记录」可以删除它们，网关的日志不受影响。

## 5. Android APK 一体机使用说明

Android 版不依赖 Termux、Root 或 `proot`，直接将 16 KB 页对齐的原生网关 `libais2api_exec.so` 打包进 APK。

### 5.1 首次启动与本机接口

1. 安装 `ais2api-client-<ver>-Android-ARM64.apk`（需 Android 9.0 及以上 64 位设备）。
2. 打开应用后，在首次启动引导中选择 **本机网关**（或随时在「概览」页点击 **启动本机服务**）：
   - 首次运行会自动导出系统信任根证书并初始化配置，使用内置 SpiderMonkey + `fpgen` 引擎瞬间就绪。
   - 网关默认监听本机回环地址 **`http://127.0.0.1:18451/v1`**（兼容 OpenAI Chat Completions、Responses、Anthropic Messages 与 Gemini 原生接口）。
3. 在手机上的 AI 对话应用（如 RikkaHub、Cherry Studio 等）填写：
   - **Base URL**：`http://127.0.0.1:18451/v1`
   - **API Key**：在客户端「API 密钥」页（底部 **更多 → API 密钥**）创建或查看的密钥

### 5.2 后台保活与通知栏控制

- **常驻前台服务**：网关启动后通过 `GatewayForegroundService` 在状态栏显示运行状态与当前活跃生成数。
- **通知栏快捷操作**：无需切回应用，可直接在通知栏点击 **切换下一账号** 或 **停止服务**。
- **唤醒锁模式（WakeLock）**：可在「设置 → 后台保活」中切换 CPU 唤醒锁策略（运行中即时生效）：**自动续期**（默认，每次持有 60 分钟并在 45 分钟时自动续期，避免长时挂机因固定租约到期断保）、**定时 6 小时**（单次 6 小时后释放）与**关闭**（不申请唤醒锁）。
- **忽略电池优化**：部分厂商系统会在息屏后冻结后台网络连接。请在客户端 **设置 -> 后台保活** 中点击 **请求忽略电池优化**，并按需授予通知权限（Android 13+）。

## 6. 跨设备配置同步（`.ais2vault`）

客户端与服务端均支持加密配置包 `.ais2vault`（v1 格式，基于 `PBKDF2-HMAC-SHA256`（默认 600,000 次迭代）密钥派生 + `AES-256-GCM` 认证加密）：

1. 在电脑端「账号」页点击 **备份与同步**（或先多选账号后在批量操作栏点击 **导出 `.ais2vault`**）并设置强口令。
2. 将 `.ais2vault` 文件传输到手机或另一台电脑（也可在同一客户端内通过批量操作栏或「备份与同步」页直接向其他已连接网关内存同步）。
3. 在目标设备的客户端「账号 → 备份与同步」选择 **导入 `.ais2vault`** 并输入口令，即可离线安全迁移账号与配置，不经第三方中转服务器。导出与导入会保留账号显式固定的出口 `proxy_id`，但不包含代理池节点密码。

## 7. 零 HTTP 管理暴露安全模式

当本机只需要通过客户端管理、且不希望对外或对本机浏览器开放 WebUI 与 HTTP 管理端点时，可在设置中关闭 **HTTP 管理界面**（对应配置项 `"admin_http_enabled": false`）：

- `/api/admin/v1/*` 与 WebUI 静态页将统一返回 `404`，缩小攻击面。
- 客户端自动通过本机高权限受限通道（Windows Named Pipe / Linux 与 Android 私有 Unix Domain Socket）以二进制 **`ACP v2`** 协议管理网关，所有功能不受影响。
- 数据接口 `/v1/*` 与 `/v1beta/*` 保持正常提供服务。

## 8. macOS 首次打开放行（Gatekeeper）

macOS 版为开源自构建的 Ad-hoc 签名包（未经过 Apple Developer 付费公证）。拖入 `/Applications` 后，若首次打开提示“无法验证开发者”或“已损坏”，请任选以下方式放行：

**方式 A：终端移除隔离属性（推荐）**

```sh
xattr -cr /Applications/ais2api-client.app
```

**方式 B：系统设置图形界面**

1. 双击打开 `/Applications/ais2api-client.app` 一次，关闭弹窗。
2. 打开 **系统设置 -> 隐私与安全性**。
3. 在 **安全性** 区域找到 `ais2api-client.app`，点击 **仍要打开** 并确认。

## 9. 许可证与源码获取声明

- `ais2api`、`ais2api-client`、内置 SpiderMonkey 与内置 Camoufox 均采用或受 **MPL-2.0** 覆盖。
- 每个安装包都在 `share/doc/ais2api/`（Android APK 位于 `assets/notices/share/doc/ais2api/`，客户端「设置 -> 许可与源码」页可直接查看）随包附带：
  - `LICENSE`、`NOTICE`、`THIRD_PARTY_NOTICES.md`、`SOURCE_OFFER.md`
  - `licenses/client/` 下全部客户端依赖许可全文
  - `licenses/camoufox/SOURCE_AND_LICENSE.txt`（桌面开箱即用包）

## 10. 自行构建与验包（开发者参考）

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

打包正式发布的 Android APK 时，可附加 `--require-release-signing`（CI 标签构建默认开启）：若未提供正式签名密钥环境变量（`ANDROID_KEYSTORE_BASE64` 或 `ANDROID_KEYSTORE_PATH`），脚本会直接报错退出，拒绝回退到临时签名密钥。

排查界面卡顿或掉帧时，先设置环境变量 `AIS2API_CLIENT_RENDER_OVERLAY=1`，再启动桌面客户端。窗口角落会显示实际帧率，以及布局和渲染耗时图。
