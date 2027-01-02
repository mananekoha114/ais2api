# Firefox 后端迁移计划

本文记录项目采用双 Firefox 系后端（Camoufox 与 SpiderMonkey）并移除 CloakBrowser 的架构决策、分阶段计划和验证情况。P1–P4 各阶段均已完成、合入 `main` 并随 [v0.2.0](https://github.com/mananekoha114/ais2api/releases/tag/v0.2.0) 发布，经过对照实验验证，最新实测见 [P4 对照实验与主线总结报告](reports/spidermonkey-experiment-2026-11-15.md)。

## 背景

- 本项目早期锁定 CloakBrowser `146.0.7680.177.4`。上游从 148 起改为需要许可证密钥与授权服务器的 Pro 构建，与本项目的 SHA-256 锁定、便携目录和进程关闭生命周期冲突；[v0.1.0](https://github.com/mananekoha114/ais2api/releases/tag/v0.1.0) 是最后一个使用 CloakBrowser 的版本。现已全面移除 CloakBrowser，改为 Firefox 系后端。
- [AIStudio2API](https://github.com/Mag1cFall/AIStudio2API)（MIT）已经在 AI Studio 上实际使用两条 Firefox 路线：在进程内的 SpiderMonkey 中运行 WAA（BotGuard）并直接发送 HTTP 请求，以及通过 WebDriver BiDi 驱动 Camoufox。本计划的 SpiderMonkey 后端以它为参考。

## 目标

| 优先级 | 目标 |
|---|---|
| 第一 | 摆脱 CloakBrowser |
| 必要 | 降低资源占用：内存、浏览器下载体积、Termux 上的 proot |
| 底线 | 不能比现在更容易被风控 |
| 附带 | 多账号并发等其他收益 |

## 总体架构

- **两种 Firefox 后端长期并存**，都实现 `include/ais2api/backend.hpp` 中的 `GenerationBackend`，接入现有的生成主流程（重试、续写、冷却、Cookie 写回）：
  - **Camoufox**：真实浏览器，通过 WebDriver BiDi 驱动（`--remote-debugging-port=0` 启动，从 stderr 读出 `ws://` 地址）。它是风控变化时的缓冲，也是排查 SpiderMonkey 问题的对照组。
  - **SpiderMonkey**：在进程内运行 WAA 生成 proof，用模仿 Firefox 网络指纹的原生 HTTP 发送请求，不启动浏览器。
- **共用身份**：每个账号只有一份 Firefox 身份，两种后端共用，并且声称同一个 Firefox 大版本。
- **后端选择**：
  - 每个账号的后端设置为"自动 / Camoufox / SpiderMonkey"，命令行、管理 API 和 WebUI 的指纹对话框都能修改。
  - "自动"使用默认后端（桌面与服务器为 Camoufox；包含 SpiderMonkey 引擎的 Termux 原生构建为 SpiderMonkey，免除 proot 容器）；就地重建会话后仍是 403（Code 7）这类和 WAA 有关的失败时，这次请求换到另一种已就绪的 Firefox 后端重试，之后该账号 6 小时内留在新后端。
  - 手动指定 `camoufox` 或 `spidermonkey` 时固定使用，不自动切换。
  - 经 P4 对照实验，**桌面与服务器新账号的 `auto` 默认后端确定为 Camoufox**（Termux 原生 NDK 为 SpiderMonkey），两者通过 6 小时自动切换互为兜底。
- **模块边界**：新写的 SpiderMonkey WAA 运行时和 BiDi 客户端做成不依赖 `server`、`config`、`store` 的独立静态库。JS 宿主与对象结构表在构建时由 CMake 嵌入（与 `bridge.js` 相同），诊断信息显示其 SHA-256；运行时目录由调用方传入。这样以后的 Windows 桌面 App 和 Android App 可以直接使用。整个核心是否拆成库，在 App 立项时再定。
- **并发**：第一版主线沿用"只常驻一个账号、请求排队"的调度方式。多账号并发在 SpiderMonkey 后端稳定后单独评估。

## 身份

- **内容**：navigator、屏幕、字体、WebGL、语音、媒体设备、时区与语言。
- **OS**：非 macOS 主机呈现宿主真实的 OS（Linux 主机呈现 Linux），不伪装 Windows。
  - Camoufox 在 Linux 上伪装 Windows 时 canvas/WebGL 读回随机数据，这本身就是特征。
  - Linux 阶段在 CI 的 Ubuntu 24.04 x64 与 ARM64 上实测了呈现 Linux 的情况（Xvfb，软件渲染）：页面读数与身份一致；同一幅 canvas 和 WebGL 图案在一次启动中读两次、换一次启动再读，结果都相同；`check-identities` 的分布与启动器相近。
  - 有硬件 GPU 的 Linux 主机留到测试阶段在真机上确认，包括 fpgen 没有记录这块 GPU、开启了 canvas 读回保护的情况。
- **GPU**：按 Camoufox 官方启动器的做法，不带身份启动一次 Camoufox，在本地页面读出 WebGL 厂商与渲染器。读取时的显示模式和首选项与身份启动相同，每个进程只读一次。
  - fpgen 记录过这块 GPU：身份就声称它。
  - 是硬件 GPU 但没有记录：抽一块 GPU，并开启 canvas 读回保护。
  - 软件渲染：抽一块 GPU，不开保护。
  - 宿主 GPU 与生成身份时不同（换了显卡，或数据目录搬到别的机器）：诊断信息给出提示，身份保持不变，直到重新生成。
- **生成方式**：开发版和正式分发版都在本机为每个账号生成，运行时不依赖 Python。
  - 把 [fpgen](https://github.com/scrapfly/fingerprint-generator)（Apache-2.0，贝叶斯网络采样）和 Camoufox 官方 Python 启动器 0.5.9（MIT）中组装身份、校验一致性的 Windows 与 Linux 逻辑移植成 C++（`src/fpgen.cpp`、`src/firefox_identity.cpp`）。字体、语音、媒体设备等目录数据原样取自启动器包，放在 `browser/camoufox/`，嵌入程序。
  - fpgen 模型由 `setup` 下载到 `<data_dir>/runtime/fpgen/<标签>/`，在 `runtime-manifest.json` 中以 SHA-256 锁定，随版本升级更新。没有模型时，网关返回 503 `browser_not_configured`，提示运行 `ais2api setup`。
  - 生成过程是确定的：盐值取本机密钥、账号 ID 与指纹种子的 SHA-256 前 64 位。Cookie 导入验证与账号第一次真正启动因此呈现同一台设备；本机密钥让不同安装抽到的身份互不重复。
  - 身份和指纹种子一起保存在 state 库中。每次启动时按账号语言填入语言、时区和语音（语音来自该语言的语言包），并按浏览器的 `properties.json` 去掉它不读取的配置项。
  - `scripts/camoufox-dev.py check-identities` 用启动器自己的校验和一致性规则检查生成的身份，并与启动器在同一台机器上生成的身份比较分布。
- **生命周期**：
  - Firefox 升级时身份抽到的值保持不变，只更新浏览器标识中的版本号等字段。
  - 只有用户明确操作时才重新生成身份：重新生成指纹（命令行、管理 API、WebUI）会一并清除身份，下次启动按新种子生成。
  - 每个账号保存自己的后端（`auto`、`camoufox`、`spidermonkey`），配置项 `browser_backend` 固定为 `camoufox`；所有后端共用同一份 Firefox 身份和种子，可随时免确认切换。即使账号尚未用 Camoufox 启动过，SpiderMonkey 后端也可以直接用 `fpgen_model` 确定性生成同一份 Firefox `158.0` 身份并持久化保存。遗留数据库中的 `cloakbrowser` 记录会在首次打开时自动迁移为 `auto`。见 [浏览器网关](browser.md#按账号选择后端)。
- **已知限制**：参考项目的 SpiderMonkey 宿主中 WebGL 返回 null，canvas 只有 2d 的空壳实现，图形表现无法与 Camoufox 完全一致。共用身份实际覆盖 navigator、屏幕、语言和时区。

## 版本策略

- **跟随最新版**：两种后端始终声称同一个 Firefox 大版本。Firefox 每出一个新大版本，等 Camoufox 在该大版本上的第一个正式版（不是预发布版），Camoufox、SpiderMonkey 与对象结构表三者一起升级，目标 2 周内完成。SpiderMonkey 部分没准备好时，Camoufox 不升大版本；同一大版本内的小版本更新 Camoufox 可以单独跟进。SpiderMonkey 后端出现之前，Camoufox 自由跟随最新版。
- **Camoufox 版本随程序版本更新**：
  - 由 `runtime-manifest.json` 锁定，维护时决定是否升级；
  - 新版程序锁定了新的 Camoufox 时，升级程序后启动脚本自动下载；
  - 锁定版本没变时不下载。
- **回滚**：升级时保留上一个版本，`ais2api browser rollback` 一条命令即可退回。退回后一直保持，直到运行 `browser update`。
- **升级 Camoufox 时的身份检查**：
  1. 更新锁定版本：
     - `runtime-manifest.json` 的 `camoufox` 条目：版本、URL、大小、SHA-256，开发脚本也从这里读取；
     - `scripts/camoufox-dev.py` 中的启动器版本。
     然后运行 `catalog` 更新 `browser/camoufox/`。它按启动器包的 `RECORD` 核对哈希，并检查启动器锁定的 Camoufox 和 fpgen 模型与 `runtime-manifest.json` 一致。
  2. 对比新旧启动器中已移植的逻辑和 `properties.json`。如果与版本相关的输出变了（例如 WebGL 扩展列表、新增或删除的配置项），在 `firefox_identity::launch()` 中为已保存的身份加迁移，不重新生成。
  3. 运行隐藏测试 `[.fpgen-model]`，并用 `check-identities` 与新启动器对比；再运行 `[.camoufox-runtime]`。
  4. 用 `fetch` 下载不裁剪的完整版，运行 `[.camoufox-fonts]`，确认 `setup` 裁剪后的渲染与完整版相同。
  5. 用 [`tools/netfp`](../tools/netfp/README.md) 抓一次新版本的 ClientHello、HTTP/2 帧和请求头，与下面三处比较，有变化时一并更新：
     - `src/firefox_http.cpp` 的参数表；
     - `tests/test_firefox_fingerprint.cpp` 的期望值；
     - `src/spidermonkey_page.cpp` 的请求头。
- **对象结构表**：用自己的采集工具 [`tools/shape`](../tools/shape/README.md) 导出与参考项目相同格式的数据（全局对象自有键及顺序、接口与属性描述、原生函数标记、Window 原型链与取值）。分工如下：
  - **页面部分**：由账号的 Camoufox 在真实 AI Studio 页面上采集，只加载、不生成；
  - **浏览器部分**：以同版本的 Mozilla 官方 Firefox 在本地页面上的采集为准；
  - **Camoufox 的痕迹**：Camoufox 与官方版在同一本地页面上的差异，合并时去掉；
  - **Linux 表**：在 Windows 表上套用官方 Windows 版与 Linux 版的差异。

  每次升级还要人工检查 `dom.js` 中与版本相关的行为。
- **SpiderMonkey 静态库**：已托管于单独的公开仓库 `mananekoha114/ais2api-spidermonkey`，保存嵌入补丁（第一版来自参考项目针对 152.0.4 的补丁，现已升级维护到 `158.0.1`），由 GitHub Actions 统一产出 `windows-x64`（clang-cl 兼容 MSVC）、`linux-x64`、`linux-arm64`、`android-arm64`（NDK r27c）四平台静态库归档，主仓库通过 `scripts/spidermonkey.cmake` 与 SHA-256 锁定接入。
- **curl-impersonate**：`scripts/curl-impersonate.cmake` 已锁定 `mananekoha114/ais2api-spidermonkey` 产出的四平台静态 `curl-impersonate 2.3.2`（`curl-impersonate-2.3.2-r2`）与对应 SHA-256。升级后运行 `[firefox][firefox-http][fingerprint]`，并按上面第 5 步重新抓包比较。

## Camoufox 后端

- **平台顺序**：Windows → Linux x64（含 Docker）→ Termux → macOS（可暂缓）。
- **显示模式**：Linux 上用 Xvfb 虚拟显示、以有界面模式运行，`setup` 负责安装 Xvfb。Termux 上使用 `camoufox` 后端时用 Linux arm64 版运行在 proot Ubuntu 中，proot 内同样使用 Xvfb（`auto` 在包含 SpiderMonkey 引擎的 Termux 构建上默认使用原生 SpiderMonkey，不创建 proot）。Windows 上用无界面模式：P1 实测两种模式功能相同，无界面模式私有内存少约 270–300 MiB，也不弹出窗口；有界面模式只用于排查登录。
- **安装**：
  - **下载**：
    - 正式分发版由 `setup` 从 Camoufox 官方 GitHub Release 下载 `runtime-manifest.json` 锁定的版本，校验 SHA-256；
    - 安装到 `<data_dir>/runtime/camoufox/<版本>-<平台>/`；
    - 运行包和 Docker 镜像都不包含 Camoufox，Docker 在第一次启动时下载到数据卷；
    - `browser_executable` 指向 Camoufox 时改用它，方便开发和排查。
  - **字体**：
    - Camoufox 158 的压缩包约 1.3 GB，解压后 2.5 GB，其中约 2.1 GB 是三套 OS 的字体，浏览器本体约 400 MB；
    - 身份呈现宿主 OS 时，Camoufox 只用系统字体；自带字体中只有 Firefox 本身也带的 emoji 字体 `Twemoji Mozilla` 仍会启用，页面能检测到它，emoji 也用它绘制；
    - 所以 Windows 上解压时跳过 `fonts/` 中 `TwemojiMozilla.ttf` 以外的文件；
    - 隐藏测试 `[.camoufox-fonts]` 确认裁剪版与完整版渲染相同：检测到的字体、每个字体族和通用字体族的文字宽度逐项一致；
    - Linux 上 Camoufox 不用系统字体，而是通过它自带的 Linux fontconfig 读取自带字体。
      - 解压时按 `fonts/groups.json` 只保留 Linux 身份读取的四组字体（约 0.9 GB）和 Linux 的 fontconfig，并核对分组没有变化。
      - 启动时把 fontconfig 中相对于工作目录的字体路径换成这几组字体的绝对路径，把缓存移到数据目录，再通过 `FONTCONFIG_FILE` 交给浏览器。
      - 裁剪还去掉了完整版的一处泄漏：Firefox 递归启用自带的字体目录，完整版里其他 OS 的字体组也能被 Linux 身份读到（Camoufox 的 `FONTS.md` 记述了这一点，例如 Windows 的 Calibri 与 Cambria）。所以 Linux 上的 `[.camoufox-fonts]` 只要求有 Linux 字体的字体族、通用字体族与完整版一致，并且裁剪后不多出字体。CI 实测，差异只出现在没有 Linux 字体的名称上（Calibri、Cambria、Helvetica、Times、Palatino 等）。
  - **扩展**：不加载自带的 uBlock Origin，与现有的 `--disable-extensions` 一致，解压时就跳过 `addons/UBO`。
  - 开发版可以把 Camoufox 一起打包。
  - **Termux**：
    - Linux ARM64 版安装在 Termux 一侧，裁剪方式与 Linux 相同；
    - 使用项目专属 proot 容器 `ais2api-browser`，`setup` 在容器内只安装缺少的包；
    - 网关通过 `proot-distro login` 启动 Xvfb 和 Camoufox，把数据目录按原路径绑定进去。`proot-distro` 不传递宿主的环境变量，身份配置等都用 `--env` 传入。

## SpiderMonkey 后端

- **复用参考项目代码**：直接使用 `internal/waa/dom.js`、`smhost.js`、对象结构表和 `mozjs/mozjs.cpp`，把 Go 部分翻译成 C++（`internal/waa` 约 1500 行，`internal/aistudio/runtime_go.go` 约 1000 行）。在 `THIRD_PARTY_NOTICES.md` 中保留 MIT 声明。复用时按本项目的维护习惯调整，并兼顾以后的桌面 App 与 Android App。
- **编译**：参考项目的 Windows 静态库由 llvm-mingw 编译，C++ ABI 与 MSVC 不兼容，必须用 clang-cl 自己编译。
- **网络指纹**：直接发出的受保护请求在 TLS 握手和 HTTP/2 帧特征上必须像 Firefox，否则请求头声称 Firefox、握手却是 OpenSSL。这是进主线的必要条件。原型阶段先用普通 libcurl。
  - P3 的调研见 [Firefox 网络指纹调研](reports/firefox-network-fingerprint-2026-11-12.md)：Windows 上 libcurl 用 Schannel，ClientHello 与 Firefox 差别很大；curl-impersonate 的 Firefox 配置与实测的 Camoufox 158 大体一致，差异在 FFDHE 组、HEADERS 的优先级权重和流级 WINDOW_UPDATE。
  - Google 的相关域名都通过 `Alt-Svc` 声明 HTTP/3。经 HTTP 代理时 Firefox 只用 HTTP/2；不用代理时 Firefox 很可能改用 HTTP/3，所以也要模仿 QUIC 和 HTTP/3。
  - **2026-11-14 维护者选定 curl-impersonate**（lexiforest 分支），各项参数按我们自己对 Firefox 的抓包设置，并用同样的方法验证；备选是 NSS 加 nghttp2。
  - **实现方式**：
    - 构建选项 `AIS2API_CURL_IMPERSONATE`（开启 SpiderMonkey 时默认开启）统一静态链接自编译的四平台 `curl-impersonate 2.3.2`（`windows-x64`、`linux-x64`、`linux-arm64`、`android-arm64`），内部 BoringSSL 编译时带 `BORINGSSL_PREFIX=bssl_` 前缀，与程序静态 OpenSSL 3 零符号冲突且零运行时 `.dll`/`.so`；
    - 已完整实现并由 `[firefox][firefox-http][fingerprint]` 回归测试验证：在每路 HTTP/2 `HEADERS` 之后发送流级 `WINDOW_UPDATE 12451840`、启用 TLS 1.3 PSK 会话恢复并在恢复握手中省略 `session_ticket` 扩展，以及按 NSS 规则发送 `282` / `570` 字节外层 ECH GREASE；
    - `bridge.js` 与页面通信一侧：Camoufox 后端现通过 WebDriver BiDi `script.addPreloadScript` 的通道句柄访问（不再在 `window` 上暴露 `__ais2bridge` 全局量），SpiderMonkey 后端无需注入浏览器桥接脚本。
- **Termux 与 Android App**：Termux 使用原生 NDK 版（已接入 `default_firefox_backend("termux-arm64") == "spidermonkey"`，`setup` 与 `doctor` 仅安装/检查 `fpgen-model`，不拉起 `proot-distro` 容器与 1.3 GB Camoufox）。Android App 没有 Camoufox，只能使用 SpiderMonkey；是否用 GeckoView 兜底，在 Android App 立项时评估。

## 构建模式

CMake 选项 `AIS2API_DEV_BUNDLE` 区分开发版与正式分发版，默认关闭：

| | 开发版（开启） | 正式分发版（关闭） |
|---|---|---|
| 构建方式 | `scripts/build-dev.ps1` 或 `build-dev.sh` 在本机构建 | `scripts/build.ps1`、`scripts/build.sh` 与 CI |
| 身份 | 本机生成（与正式版相同） | 本机生成 |
| fpgen 模型 | 嵌入 | `setup` 下载 |
| Camoufox | 一起打包，放在 `bin/camoufox-runtime/<版本>-<平台>/` | `setup` 下载 |
| 新建配置的后端 | `camoufox` | `camoufox` |

- 开发版支持 Windows x64（`build-dev.ps1`）和 Linux x64（`build-dev.sh`）。构建方法见 [构建与打包](platforms.md#构建开发版)。
- 打包的 Camoufox 是刚构建的程序用 `setup` 安装后原样复制的，裁剪方式和归属标记都与 `setup` 的安装相同。只有它是锁定版本、且按本程序的规则裁剪时才使用。使用顺序：指向 Camoufox 的 `browser_executable`、打包版、`setup` 的安装。使用打包版时 `browser rollback` 不可用，要退回就换回上一个开发版包。
- 防止误发：`build.ps1` 和 `build.sh` 拒绝开启了该选项的构建目录；`check-package.py` 要求正式分发包里是正式版构建、且不含 Camoufox，开发版包用 `--dev` 检查。
- 诊断信息、`/version`、`doctor` 和 WebUI 都显示构建模式（`build_mode`：`release` 或 `dev`）。

## 合并标准与问题反馈

- **合并标准**：迁移期间各阶段的 PR 以离线验证为准合并进 main，包括单元测试、隐藏的运行时测试，以及与上游实现的对比（如 `check-identities`）。真实账号上的完整验证（引导、流式和非流式生成、工具调用、Cookie 写回与切换账号）在 P2 全部完成后、P3 开始前统一进行，之后的问题根据反馈修复。
- **排查手段**：
  - 诊断信息和 WebUI 按后端分别统计 403（Code 7）、跳转登录页、认证冷却、403 冷却、登录失效、需要同意条款，以及就地重建会话和重启浏览器的次数，各给出总计、近 7 天和今天。计数存放在 `usage.sqlite3`，随用量统计一起重置。
  - 一键导出诊断报告（WebUI、`POST /diagnostics/export` 或 `ais2api diagnostics`），按白名单只取安全字段：不含 Cookie、邮箱、账号 ID、请求内容、本机路径和代理地址，账号按顺序编号，用户报告问题时附上。

## CloakBrowser 退役（已完成）

1. 在 Camoufox 后端覆盖所有平台（包括 Termux）后，先行版将 CloakBrowser 标为弃用并提供显式迁移命令。
2. 当前版本已删除 CloakBrowser 与 CDP 的全部代码及打包：`runtime-manifest.json` 浏览器条目、`Browser-Local` 打包、`browser_remote_allow_origins`/`browser_site_isolation` 配置项及相关许可文件均已移除；旧配置与数据库会在加载时自动迁移到 `camoufox` / `auto`。

## 分阶段计划

| 阶段 | 内容 | 完成条件 |
|---|---|---|
| P1 Camoufox 原型 | `poc/firefox-backends` 分支上用 C++ 实现 BiDi 后端（`GenerationBackend`），使用最新版 Camoufox 与一份预生成的固定身份，在 Windows 上运行 | 在真实账号上可用；验证 AI Studio 接受 Firefox 身份、`bridge.js` 在 Firefox 上可用；决定 Windows 的显示模式 |
| P2 Camoufox 主线 | 身份生成器（fpgen 移植）、`AIS2API_DEV_BUNDLE`、`setup` 下载与字体裁剪、按后端统计与诊断导出、手动选择后端；依次支持 Linux（Xvfb）与 Termux（proot + Xvfb） | 各平台可用后进入 CloakBrowser 弃用与移除流程 |
| P3 SpiderMonkey 原型 | 用 clang-cl 编译 SpiderMonkey 152.0.4，移植宿主，使用参考项目的对象结构表，以 Camoufox 作对照，验证 proof 被接受；调研网络指纹方案 | 生成的 proof 被 AI Studio 接受；决定网络指纹实现方案 |
| P4 SpiderMonkey 主线 | 静态库仓库与四平台 CI、对象结构表采集工具、升到最新版、Firefox 网络指纹、版本同步升级、自动切换后端、Termux NDK 版 | 已完成（2026-11-15）：四平台静态预编译库与无浏览器身份就绪、Camoufox 通道化预加载、6 小时自动切换与 Termux NDK 路由落地，并完成对照实验确定 `auto` 默认后端 |

P1 已于 2026-11-06 在 Windows 上用测试账号完成验证，见 [原型报告](reports/camoufox-prototype-2026-11-06.md)。

P2 的各项已于 2026-11-08 实现（#19–#25），并按合并标准做了离线验证：
- Windows：本机运行隐藏测试；
- Linux x64 与 ARM64（含 Docker）、Termux ARM64：CI 的 `camoufox-runtime.yml` 用 `setup` 安装 Camoufox 并运行隐藏测试，全程只打开本地页面。

真实账号的统一验证于 2026-11-11 完成：两个测试账号的生成、工具调用、切换账号、身份不变和诊断报告都正常。

P3 于 2026-11-12 完成原型，见 [原型报告](reports/spidermonkey-prototype-2026-11-12.md)：
- 一个测试账号用 SpiderMonkey 后端生成 2 次都成功，进程工作集 75 MiB，没有浏览器进程；
- 四格对照实验（proof 来源 × 发送方式）在第一轮遇到一次 403 后按停止条件中止，那一格同时存在几种差异，不能据此判断原因。通过率是否与 Camoufox 相当没有证明，对照实验移到 P4，在实现 Firefox 网络指纹之后进行；
- 网络指纹的实现方案已调研，维护者 2026-11-14 选定 curl-impersonate。

P4 第一步（Firefox 网络指纹）于 2026-11-14 实现：
- SpiderMonkey 构建改用 curl-impersonate，TLS 与 HTTP/2 参数按实测的 Camoufox 158 逐项设置；
- 离线测试 `[firefox-http][fingerprint]` 在本地抓取 ClientHello 和 HTTP/2 帧逐项比较，JA4、SETTINGS、连接级 WINDOW_UPDATE、权重、伪首部顺序和 Cookie 分头都与实测一致；流级 WINDOW_UPDATE 是已知差异；
- 实盘对照（同一测试账号，Camoufox 和 SpiderMonkey 各生成 1 次，都成功）：握手和连接层与 Camoufox 一致；
- 抓包后修正：
  - 不再恢复 TLS 会话；
  - RPC 请求头的顺序、`Priority` 和 `Content-Length` 的位置，改成和网页自己的 XHR 一致；
  - 图片请求的权重改为 12。
- 剩下的差异和后续建议见 [网络指纹实现报告](reports/firefox-network-stack-2026-11-14.md)。

P4 第二项（SpiderMonkey 升到 158）于 2026-11-14 实现，详见 [升级报告](reports/spidermonkey-158-2026-11-14.md)：
- **版本**：SpiderMonkey 升到 158.0.1，与 Camoufox 158.0.1-beta.41 声称同一大版本，不再有版本倒退。
- **引擎补丁**：由本项目移植并维护，语言区域只覆盖默认区域。
- **参考项目的文件**：宿主脚本和接口层按参考项目的 158 版重新取用。
- **页面行为**：移植了可信的鼠标点击（Run、Rerun）、按真实时间线创建 WAA 程序，以及官网 BotGuard 包装层的计时指标（只记录，不上报）。参考项目新增的遥测和子资源加载没有移植。
- **对象结构表**：换成了自己采集的 Windows 与 Linux 表（`waa/shapes/`）。页面部分来自测试账号的一次在线采集（只加载、不生成），浏览器部分以官方 Firefox 158.0.1 为准。参考项目的表已删除：它的接口和属性描述与官方版一致，但全局键顺序带有下面说的 Camoufox 痕迹。
- **线上验证**：用自己的表生成 1 次，返回 200。同时抓包：握手、文档、图片和页面 RPC 的请求头都与 Camoufox 158 一致，第一步里修正过的请求头也在线上得到确认；剩下的是已知差异。
- **采集中的发现**：
  - 同一本地页面上，Camoufox 与官方 Firefox 只在全局键顺序上不同：新窗口里 `Event`、`Location` 提前解析，页面脚本能看出来。参考项目的表里也有这个痕迹；
  - Linux 版 Firefox 158 默认不提供 WebGPU。

P4 其余主线项（静态依赖、无浏览器身份、页面桥接隐藏、自动切换后端、Termux NDK 路由与对照实验）已于 2026-11-15 完成，详见 [P4 对照实验与主线总结报告](reports/spidermonkey-experiment-2026-11-15.md)：
- **四平台静态库与静态网络栈**：`windows-x64`、`linux-x64`、`linux-arm64`、`android-arm64` 统一使用 `mananekoha114/ais2api-spidermonkey` 产出的静态 `SpiderMonkey 158.0.1` 与带 `bssl_` 前缀的静态 `curl-impersonate 2.3.2`，完整通过 TLS 1.3 PSK 恢复（省略 `session_ticket`）、外层 ECH GREASE `282`/`570` 字节及流级 `WINDOW_UPDATE 12451840` 测试；
- **无浏览器身份与 Camoufox 通道隐藏**：`SpiderMonkeyGateway` 直接使用 `fpgen_model` 合成 Firefox `158.0` 身份；Camoufox 通过 WebDriver BiDi `script.addPreloadScript` 通道句柄访问桥接，不再在页面 `window` 上定义 `__ais2bridge`；
- **6 小时自动切换与 Termux NDK 轻量路径**：`auto` 账号在就地恢复后仍遇 403（`permission`）时在同一次请求内切换到另一侧已就绪的 Firefox 后端重试并保持 6 小时（`21600` 秒）；Termux 原生 NDK 构建的 `setup` / `doctor` 与 `auto` 默认仅要求 `fpgen_model`；
- **对照实验与默认后端结论**：Cell 4（SpiderMonkey）、Cell 1（Camoufox）、Cell 2（Hybrid）三格 10 次操作全部成功（零拒绝），SpiderMonkey 工作集仅为 Camoufox 的约 1/11（`68.23 MB` 对 `771.76 MB`，0 对 5 子进程），`ais2api serve` 默认路由非流式请求与 `diagnostics/export`（6,959 字节零泄漏）正常，确定**桌面与服务器默认 `auto -> camoufox`，Termux 原生默认 `auto -> spidermonkey`**。

每项工作单独开分支、提 PR 到 main，由维护者审核合并。

## 低成本改进（独立推进）

与上述阶段并行，在等待使用反馈的空档中进行。

| 批次 | 内容 | 状态 |
|---|---|---|
| 第一批 | 非流式保活：配置项，默认关闭；开启后等待超过设定秒数（推荐 10）先返回 200，之后按同样间隔写一个换行，之后出现的错误放在 200 响应体中返回 | 已完成：`nonstream_keepalive_seconds`，见 [protocol.md](protocol.md#非流式保活) |
| 第一批 | 识别 `GetLoggingContext` 返回的 `[7,"Region not supported."]` 与 `[7,"Account not supported."]`，比只检查是否跳转 `available-regions` 更早、更准 | 已完成（SpiderMonkey 与 Camoufox 双后端齐平）：Camoufox 的 `browser/bridge.js` 现被动观察 `fetch` / `XMLHttpRequest` 对 `MakerSuiteService/GetLoggingContext` 的响应（剥离可选 `)]}'` 前缀），识别 gRPC Code 7 后由 `src/browser.cpp` 抛出 `403 region_blocked` 或 `403 account_unsupported`，并在引导/复用阶段立即销毁上下文；Cookie 导入映射为 `cookie_region_blocked` / `cookie_account_unsupported` |
| 第一批 | Anthropic Messages 接口，以 Claude Code 能完整使用为验收标准：`/v1/messages` 流式与非流式、工具调用与工具结果、思考块及签名往返、图片输入、`/v1/messages/count_tokens` | 已完成，见 [protocol.md](protocol.md#anthropic-messages) 与 [clients.md](clients.md#claude-code)。`count_tokens` 改为用内嵌的 Gemma 4 分词器在本地计数；`context_management` 只支持 `clear_thinking_20251015`；服务端工具（WebSearch 等）不支持 |
| 第二批 | 模型名思考强度后缀（如 `model(low)`）、`MODEL_MAPPING` 模型别名 | 已完成，见 [思考强度后缀](protocol.md#思考强度后缀) 与 [模型别名](protocol.md#模型别名)：别名目标可带后缀、出现在模型列表中，`AIS2API_MODEL_ALIASES` 也接受 `别名:模型` 写法。各模型支持的档位仍按模型系列判断，没有解析 `ListModels` 的档位目录 |
| 第三批 | 代理池：健康检查与账号固定出口 | 已完成：新增可热更新的 `proxy_pool` 配置节（默认 `strict` 严格隔离 / `sticky_failover` 内存临时切换、后台与按需主动探测、被动成败反馈与 `proxy_health_changed` 日志），通过 SQLite `account_proxies` 持久化账号固定出口与自动粘性分配；SpiderMonkey 按生效代理 URL 隔离会话，Camoufox 在生效代理或中继设置变化时自动重启浏览器与本机转发代理；管理 API、ACP v2、WebUI 与跨平台客户端同步支持，详见 [配置参考](configuration.md#代理池-proxy_pool) 与 [管理 API](management-api.md#代理池) |
| 待数据 | 根据 SpiderMonkey 后端 Code 7 的长期实测行为继续观察 `include/ais2api/retry_policy.hpp` 中 403 的冷却参数（2026-11-15 P4 三格对照实验 10 项操作全部通过、未触发 403，`auto` 账号已在就地恢复后仍遇 403 时自动切换后端 6 小时） | 观察中 |

## 明确不做

- 自动同意欢迎对话框以外的 AI Studio 条款。遇到这类对话框，报错让用户自己处理：立即报 `terms_required`，先重建一次会话，仍出现则整个账号冷却 1 小时。
  - 欢迎对话框是例外（2026-11-11 改）：带账号的测试中，它在新会话里反复出现，账号同意过也一样，同一份 Cookie 的 9 次新会话里出现了 4 次，所以改为自动点击它唯一的按钮。识别方式见 [browser.md](browser.md)。
- 参考项目的 Chrome DBSC 导入：它向 Chrome 进程注入代码以取出应用绑定加密主密钥，安全风险高，杀毒软件会报。

## 待实测或待立项再定

| 事项 | 决定时机 |
|---|---|
| 新账号的默认后端 | 已确定（2026-11-15 P4 对照实验后：桌面与服务器为 `camoufox`，Termux 原生 NDK 为 `spidermonkey`，均可由 `auto` 6 小时自动切换） |
| 多账号并发 | SpiderMonkey 后端稳定后 |
| 整个核心拆成库 | 桌面与 Android 跨平台 Avalonia 客户端已随 v0.3.0 发布（桌面端通过独立网关进程 + `ACP v2` 通信，Android 打包原生 `libais2api_exec.so` 运行 SpiderMonkey 引擎）；整核心拆为进程内共享库暂不急需，按需再定 |
| Android App 的兜底方案（GeckoView） | Android 客户端已随 v0.3.0 发布，当前使用原生 `libais2api_exec.so`（SpiderMonkey 引擎）；仅当纯 SpiderMonkey 长期不可用时再评估 GeckoView 兜底 |

## 参考

- [Camoufox](https://github.com/daijro/camoufox)（MPL-2.0；Python 与 TypeScript 启动器为 MIT）
- [AIStudio2API](https://github.com/Mag1cFall/AIStudio2API)（MIT），其中 `docs/protocol.md` 与 `docs/reverse-engineering.md` 可用于核对线路编解码与 WAA 生命周期
- [fpgen](https://github.com/scrapfly/fingerprint-generator)（Apache-2.0）
