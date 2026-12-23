# 浏览器网关

本文说明 ais2api 如何驱动浏览器访问 AI Studio：进程与上下文管理、指纹、Cookie 写回、页面桥接、请求签名、流式传输，以及失败重试与账号调度规则。

## 架构

C++ 进程直接启动配置的 Camoufox 可执行文件（通过 WebDriver BiDi 通信）；在包含 SpiderMonkey 引擎的构建中，`spidermonkey` 后端直接在进程内执行 WAA 程序并由 `curl-impersonate` 模拟 Firefox 网络栈。在 Termux 上若使用 Camoufox，会通过 `proot-distro` 进入项目专属的 `ais2api-browser` 容器。整个链路不依赖 Python、Node、Playwright 或外部浏览器控制服务。

- Camoufox 每次启动使用随机的私有资料目录，按 `storage state` 写入 Cookie 并通过 WebDriver BiDi 复用同一个隐私会话与标签页。
- BiDi 连接由专用线程持有，持续读取所有消息并按 id 分发回复；无关事件读到即丢弃。单次调用取消或超时只放弃该调用，不会断开浏览器连接。
- 切换账号时销毁旧上下文或按需重建新身份的浏览器进程。
- Windows 上所有子进程属于“关闭即终止”的 Job Object；POSIX 上浏览器拥有独立进程组，关闭时只针对该进程组。
- 关闭后删除运行时资料目录；导入的凭据保留在数据库中。
- 会话断开或崩溃时进行中的调用立即以 `browser_disconnected` 失败，由重启逻辑接管。
- `data/logs/browser-*.log` 只保留最近 8 份；Cookie 与页面快照从不写入诊断日志。

默认只有一个活动后端实例、一个驻留账号，同一时间处理一个生成请求，最多排队 8 个（`limits.queue_size`）。取消贯穿 HTTP、原生层和浏览器/网络读取。

## 浏览器指纹

每个账号拥有永久固定的 Firefox 浏览器指纹：

- 账号首次保存（命令行导入、管理 API 导入或 Cookie 导入验证通过）时分配一个 10000–99999 之间的指纹种子；重新导入和凭据更新保留原种子，旧数据库中的账号在首次打开时补发。
- 每个账号在本机 fpgen 模型下由种子和主机平台（`macos`、`windows` 或 `linux`）生成对应的 Firefox 身份并持久化保存在数据库中，由 Camoufox 与 SpiderMonkey 后端共同复用。
- 时区与语言默认跟随本机区域设置，也可以按账号覆盖（IANA 时区名与 BCP 47 语言标签）。检测来源：Windows 为用户区域和系统时区；POSIX 为 `TZ`、`/etc/localtime`、`/etc/timezone` 与 `LC_ALL` / `LC_MESSAGES` / `LANG`；Android/Termux 为系统属性。检测失败时回退为 `UTC` 与 `en-US`。

Camoufox 的身份在启动前写入临时配置并作用于进程，因此切换到身份不同的账号时会重启浏览器；管理 API 与 WebUI 可以查看指纹、覆盖时区和语言，或重新生成种子（Google 会把它视为新设备）；修改在该账号下次使用时生效。诊断信息中的 `fingerprint` 字段显示当前运行的身份。

### 按账号选择后端

每个账号记住自己的浏览器后端：

| 取值 | 身份 | 使用的后端 |
|---|---|---|
| `auto` | Firefox | 由 ais2api 自动选择 Firefox 后端（桌面与服务器默认 Camoufox，Termux 在包含 SpiderMonkey 时默认 SpiderMonkey），并在就地重建后仍遇 403 且另一后端就绪时自动临时切换 6 小时 |
| `camoufox` | Firefox | 固定使用 Camoufox |
| `spidermonkey` | Firefox | 不启动浏览器，进程内运行 WAA（**实验性**，只在开启 `AIS2API_SPIDERMONKEY` 编译的版本中提供，见下文） |

- 新账号保存时取默认后端对应的策略（`default_account_backend`，默认 `auto`）；旧版本遗留的 `browser_backend` 与 `cloakbrowser` 会在读取配置或打开数据库时自动迁移为 `auto`。
- 所有后端共用同一 Firefox 身份种子，彼此之间可以直接切换（命令行 `accounts backend`、管理 API 或 WebUI 的指纹对话框）。
- 同一时间只有一个活动后端驻留：轮到另一个后端的账号时，先关闭当前后端，再启动另一个。
- `setup` 和 `doctor` 按“需要的后端”工作：默认后端加上已保存账号用到的后端。诊断信息的 `backend` 是当前运行的后端，`default_backend` 是默认后端。
- Linux 上的 Camoufox 在 Xvfb 虚拟显示中以有界面模式运行（`headless=true` 时），字体使用 Camoufox 自带的 Linux 字体组，见 [Camoufox 后端](platforms.md#camoufox-后端)。
- Termux 上的 Camoufox 与 Xvfb 都运行在 proot 容器 `ais2api-browser` 中，见 [浏览器容器](platforms.md#浏览器容器)；包含 SpiderMonkey 引擎时 `auto` 默认直接运行原生进程内后端，无需创建容器。

### SpiderMonkey 后端（实验性原型）

SpiderMonkey 后端不启动浏览器：ais2api 用 HTTP 加载 AI Studio 页面并发出页面自己的请求，Google 的 WAA（BotGuard）程序在进程内嵌的 SpiderMonkey 158 中运行，生成每次请求的 proof。它是 [Firefox 后端迁移计划](firefox-backends.md) P3 阶段的原型，只建议用于测试账号。

- **构建**：默认的构建和发布版不包含它。用 [`tools/spidermonkey`](../tools/spidermonkey/README.md) 的配方编出 SpiderMonkey 静态库，再以 `-DAIS2API_SPIDERMONKEY=ON -DAIS2API_SPIDERMONKEY_DIR=<产物目录>` 构建；可执行文件约大 32 MB。这样的构建默认同时开启 `AIS2API_CURL_IMPERSONATE`（见下文“网络层”），程序旁边多一个 `libcurl-impersonate.dll`，目前只支持 Windows x64。不包含它的版本中，保存为 `spidermonkey` 的账号由 Camoufox 服务。
- **身份**：沿用账号在 Camoufox 后端下生成的 Firefox 身份（navigator、屏幕、窗口、语言、时区），和 Camoufox 一样声称 Firefox 158。还没有 Firefox 身份的账号要先用 Camoufox 服务一次，否则返回 503 `browser_not_configured`。
- **对象结构表**：模拟页面 DOM 所用的表在 `waa/shapes/`，是本项目用 [`tools/shape`](../tools/shape/README.md) 自己采集的。页面部分来自真实的 AI Studio 页面，浏览器部分以官方 Firefox 158.0.1 为准。Windows 构建嵌入 Windows 表，其他平台嵌入 Linux 表（Android 暂用 Linux 表）。
- **网络层**：用 [curl-impersonate](https://github.com/lexiforest/curl-impersonate)（lexiforest 分支）的 libcurl，CMake 下载锁定版本并校验 SHA-256（`scripts/curl-impersonate.cmake`）。
  - **TLS 与 HTTP/2**：按实测的 Firefox（Camoufox 158）逐项设置，不使用 curl-impersonate 自带的 Firefox 预设。设置的项目有：
    - 加密套件、扩展顺序、密钥交换组、签名算法、ECH GREASE；
    - HTTP/2 SETTINGS、连接级 WINDOW_UPDATE、伪首部顺序；
    - 每个请求 HEADERS 帧上的权重：页面文档 42，图片 12，其余 22。
  - **不恢复 TLS 会话**：BoringSSL 恢复会话时保留 session_ticket 扩展，Firefox 会去掉它。所以每条连接都用完整握手。
  - **请求头**：按 Firefox 的名称和顺序发出，每个 Cookie 单独一个头。RPC 按网页自己的 XHR 的顺序发出：不带 `Priority`，`Content-Length` 在 `Origin` 之前。
  - **离线测试**：`ais2api_tests "[firefox-http][fingerprint]"` 在本地抓取 ClientHello 和 HTTP/2 帧，与实测值逐项比较，其中包括 JA4。
  - **已知差异**：
    - Firefox 在每个 HEADERS 之后发一个流级 WINDOW_UPDATE，预编译的 curl-impersonate 不发；
    - ECH GREASE 扩展的长度：BoringSSL 在 186 到 282 字节之间随机，Firefox 完整握手时固定为 282 字节；
    - 不发 CORS 预检，也不发网页自己的其他 RPC，见 [网络指纹实现报告](reports/firefox-network-stack-2026-11-14.md)；
    - 不经代理时 Firefox 会改用 HTTP/3，这个后端始终用 HTTP/2。
  - **单独开启**：`AIS2API_CURL_IMPERSONATE` 也可以不带 SpiderMonkey 开启，便于测试网络层。开启后整个程序（包括 `setup` 的下载）都用这份 libcurl，证书用系统的证书库验证。
- **流程**：
  - **加载页面**：第一次请求时加载页面，跳转到登录页时返回 401 `session_expired`。按真实页面的时间线处理：文档的加载计时由 libcurl 的实测计时换算，页面的 `load` 结束后才创建 WAA 程序。
  - **启动程序**：依次调用 `GetLoggingContext`、`GetAiStudioBenefitTier`、`Waa/Create`，取得解释器（按摘要缓存在 `<data_dir>/runtime/waa-interpreters/`）并启动程序。`GetLoggingContext` 返回 `[7,"Region not supported."]` 时报 403 `region_blocked`。
  - **每次生成**：先在宿主页面里填入提示词，用可信的鼠标事件点击 Run，取得 proof，再发送 `GenerateContent`；约 2.2 秒后像页面一样发出一次 `CountTokens`。
  - **重新运行**：同一账号再次发送同一段以用户发言结尾的对话时（客户端重试），如果这个页面上已经点击过，就像页面一样点击最后一轮的 Rerun。此时提示词框是空的，不发 `CountTokens`。
  - **续期**：程序运行 12 小时后，在下一次请求时按页面的方式续期；若 15 秒刷新超时（非外部取消），则记录 `spidermonkey_vm_refresh_timeout` 诊断日志并销毁旧 VM 回退重建，不中断当前请求。
  - **页面指标**：官网 BotGuard 包装层的计时指标只在内存中记录，不上报。页面的遥测（clearcut、streamz 等）和子资源加载都没有模拟。
- **其他接口**：`models` 直接调用 `ListModels`；`probe` 只加载页面，页面数据中有账号邮箱时核对它；Cookie 导入始终由默认后端验证。`reset_session` 丢弃页面和程序、保留连接；空闲释放时关闭全部。
- **诊断**：`backend` 为 `spidermonkey`，另有 `pageLoaded`、`vm`（运行时长、解释器摘要前 12 位）、`vmsStarted`、`host`（嵌入的宿主脚本与对象结构表的 SHA-256、SpiderMonkey 版本）、`claimedFirefox`、`network`（用 curl-impersonate 时为 `curl-impersonate`，否则为 `libcurl`）和 `networkStack`（libcurl、TLS 库和 nghttp2 的版本）。

## Cookie 写回

Google 会在页面使用过程中轮换会话 Cookie（例如 `__Secure-1PSIDTS`）。新账号上下文通过身份核对后写回一次，之后每次生成成功最多每 5 分钟写回一次：

- 浏览器中的 Google Cookie 替换存储中的 Google Cookie 集合；其他域名的 Cookie，以及浏览器不导出的分区 Cookie 保持不变。
- 缺少 SAPISID 系列或 SID 系列 Cookie 的导出结果不会保存。
- 写回以“比较后交换”的方式进行，基准是构建该上下文时使用的凭据，因此同时发生的导入或删除总是优先；身份、过期状态、冷却与配额计数不受影响。
- 写回后的状态成为上下文的新基准，不会触发重建。
- 诊断中的 `cookieRefresh` 显示最近一次结果（`saved`、`unchanged`、`failed` 或 `not_attempted`），从不记录 Cookie 值。

注入 Cookie 时会剔除 `OSID`、`__Secure-OSID`、`SIDCC`、`__Secure-1PSIDCC`、`__Secure-3PSIDCC`（如果全部被剔除则原样注入，与参考项目一致）。剔除只发生在注入时，不影响存储和写回比较。

## 页面桥接

桥接脚本是本项目独立编写的 JavaScript（`browser/bridge.js`），构建时由 CMake 以字节形式嵌入可执行文件：

- 生成始终使用内嵌副本，旁边的旧脚本或开发源码目录不能覆盖它；运行包中保留的 `bin/browser/bridge.js` 仅作参考。
- 诊断显示 `bridgeSource=embedded`、内嵌脚本的 SHA-256 与当前适配阶段；浏览器失败时只记录这些安全字段，不记录原始 JavaScript 异常或页面数据。

### 引导

桥接脚本发现页面中实时的 MakerSuite 快照适配器，观察其真实的服务参数，并从页面捕获一个真实的 GenerateContent 请求作为模板：

1. 关闭可能出现的弹窗，但只点击 Close、Dismiss、Got it、No thanks、Not now、Maybe later、Skip、Cancel 一类按钮或发送 Escape；**从不**勾选复选框或点击同意/接受/继续，唯一的例外是下面的欢迎对话框。
   - **欢迎对话框**：AI Studio 的“欢迎使用 AI Studio”对话框在新会话中会反复出现，账号同意过也一样，所以桥接脚本会点击它的按钮继续。点击即表示同意对话框中链接的《Gemini API 附加服务条款》和《Google 隐私权政策》。识别只看结构，不看语言：对话框链接了 Google 的条款页面，只有一个可用的按钮，没有复选框或输入框。
   - **其他条款弹窗**：有多个按钮、有复选框，或按钮不可用的，保持原样，由用户自行处理（`terms_required`）。点击 10 秒后仍未关闭的欢迎对话框也按此处理。
2. 插入一段很短的引导提示并点击 Run；找不到 Run 按钮时在输入框发送 Ctrl+Enter（macOS 指纹使用 Meta），1 秒内仍未捕获到模板时再通过 WebDriver BiDi 发送一次可信按键。
3. 捕获到的引导生成请求和保存提示词请求都会在本地返回空响应，因此引导不会真正发出生成，也不会保存聊天记录。
4. 尽量启用 Temporary chat，完成或失败后停止探针并恢复输入框。

fetch 与 XHR 两种捕获方式都支持。页面内部结构变化时报告 `browser_incompatible`。项目不提供虚构的请求模板或快照回退。

### 每次请求

- 请求前重新调用页面的快照服务，基于内容哈希获取新的防滥用票据（BotGuard 快照），不复用旧票据。快照失败、返回空值或单次超过 9 秒时重试，最多 3 次。这个票据与线路编解码器处理的部件级 `thoughtSignature` 是两种不同的数据。
- 内容哈希基于最终编码的 contents 计算（包括展开的工具结果附件）：每个文本或内联数据贡献对应值，代码和工具部件贡献空串，以单个空格连接。
- 请求体按 512 KiB 分块（不切开 UTF-8 字符）上传到页面，在页面中转为 Blob 后作为 fetch 的 body 发出，避免在 JS 堆中保留多份副本；请求体 ≥ 1 MiB 时，生成结束后触发一次垃圾回收。

## 请求签名与会员等级

生成与模型发现使用所选页面中的 Cookie 缓存（包括 HttpOnly Cookie），以新时间戳重新计算 SAPISIDHASH、SAPISID1PHASH 与 SAPISID3PHASH：

- SAPISID 优先于 `__Secure-1PAPISID`；缺少 1P/3P 值时回退为主值。
- 缓存在签名 Cookie 缺失或过期、以及每 60 秒刷新一次，账号上下文销毁或浏览器关闭时清空。有效的缓存可以在临时刷新失败时继续使用；取消会正常传播。
- 无法本地签名时，只回退使用该页面捕获的 Authorization；两者都没有则本地失败。
- 每次发送都填写已验证账号的槽位（`X-Goog-AuthUser`），并拒绝捕获头中冲突的槽位。
- 签名 Cookie 与请求头只保存在内存中，不会出现在诊断或日志里。

生成与模型发现还会通过实时 RPC 端点和当前账号授权查询 GetAiStudioBenefitTier：Camoufox 超时 8 秒（SpiderMonkey 为 15 秒），响应上限 8 KiB，每个页面缓存 10 分钟，失败后 30 秒再试。捕获的等级请求头会被移除；只有确认的 plus/pro/ultra 才添加 TIER0/TIER1/TIER2，free 与未知等级不加。每次生成记录发送时使用的等级，后续缓存过期不会改变错误分类。等级未知时的 403 直接结束请求，不会让健康账号冷却或轮换。探测和每次生成尝试结束后，页面确认的等级会按账号保存，用于选号（见 [订阅等级与每日额度](quotas.md)）；查询失败不会清空已保存的等级。

## 流式传输

- 页面使用 fetch 的 BYOB 读取器，每次使用新的 32 KiB 缓冲区，同一时间只允许一个 base64 数据块待处理。
- 桥接方法 `next(sequence, waitMs)` 同时确认上一块并在页面中等待下一块或结束（最多 250 ms），不做轮询休眠。
- C++ 解码数据块并增量解析深度为 3 的线路记录。下游消费完成后事件接收端才返回，此时 C++ 才确认该序号并允许浏览器继续读取。整个过程从不构建或保存完整的原始响应。
- 不支持 BYOB 的实现会明确失败。
- 取消、响应头等待时限、生成总时限和流式空闲时限都会中止进行中的上游请求（页面 fetch 或 SpiderMonkey HTTP 传输）；BiDi 操作也有超时和取消检查。SpiderMonkey 与 Camoufox 共用三阶段时限：每轮等待上游 `GenerateContent` 响应头受 `limits.response_header_seconds`（默认 120 秒，热更新）约束，超时返回 `504 upstream_timeout`；收到响应头后，流式请求仅受 `limits.stream_idle_seconds` 空闲时限约束（超时返回 `504 stream_idle_timeout`），只要数据持续到达就可以超过 `response_header_seconds` 与 `generation_seconds`；非流式请求受 `limits.generation_seconds` 总时限约束（从首轮收到响应头开始计时并覆盖后续续接轮次，不受 `stream_idle_seconds` 截断，超时返回 `504 generation_timeout`）。
- 正常快速收到 EOF 时保留自然关流，不主动中止连接；若外层 JSON 数组已闭合（`]]`）但上游挂起不发 EOF，最多再等待 1 秒后主动中止上游流并正常结束；若已收到不可续接的内容拦截终态（如 `PROHIBITED_CONTENT`、`SAFETY`、`promptFeedback.blockReason`）但尚未闭合外层数组或未收到 EOF，则在立即透传该终态后最多再等待 2 秒吸纳紧随其后的用量与结束帧，超时仍挂起时主动中止上游流并以该拦截终态收尾（不覆盖为 `truncated_upstream` 或 `stream_idle_timeout`），同时记录不含正文隐私的 `generation_stream_terminal` 阶段耗时日志。
- 状态码为 200 但内容为 `google.rpc.Status` 错误信封的响应会在解码数据块前分类：`RESOURCE_EXHAUSTED`、`PERMISSION_DENIED`、`UNAUTHENTICATED`、`UNAVAILABLE` 分别映射为 429、403、401、503（其中 429 / gRPC Code 8 若携带明确的上游容量/过载信号且无分钟或每日配额窗，会归一为 `503 upstream_capacity`）。流中途出现深度为 2 的 RPC 状态尾帧（`[code, "message", details?]`）同样会在收到时立即分类抛出，不等待 HTTP EOF。
- 内联媒体和非流式响应有独立的对象上限，但这并不意味着 C++ 能精确限制整个 Camoufox 进程的内存占用。

## 失败重试与冷却

尚未向客户端输出任何内容的失败尝试，按统一策略（`include/ais2api/retry_policy.hpp`）处理，总次数受 `limits.max_attempts` 限制：

| 情况 | 处理 |
|---|---|
| 可识别的 GenerateContent 路由 404 | 在原账号已验证的上下文中重建请求体和快照后重试。 |
| 首次尝试返回空的 204 | 清除模板后在原账号重试一次（不占用下面的“重建/重启”机会）；再次 204 则返回错误。 |
| 普通 404 和其他客户端错误、地区限制、生成/空闲超时 | 直接返回，不影响账号状态。 |
| 上游容量不足（`503 upstream_capacity`）、上游 5xx（含响应头等待超时 `upstream_timeout`）、传输不完整 | 在原账号以带 ±20% 抖动的指数退避（基础 `1s / 2s / 4s / 8s`；开启 `cooldown.respect_retry_after` 且上游给出退避建议时钳位至 `0.5s–15s` 采用）重试，**不冷却账号**。显式携带容量/过载信号（如 `MODEL_CAPACITY_EXHAUSTED`、`high demand`、`overloaded`、`no capacity` 等且无分钟/每日配额窗）的 HTTP 429 / gRPC Code 8 也会归一为此类。 |
| 明确的配额限流 429（含分钟/每日配额窗、`QuotaFailure` 等明确配额证据，或本地日估算已用完） | 按 `cooldown.*` 规则计算冷却时长（开启 `cooldown.enabled` 且对应秒数大于 0 时写入冷却），然后切换下一账号。 |
| 不透明模糊 429（无明确配额证据且本地日估算未耗尽） | 受模型级拥塞保护：窗口内已有 503/容量不足混出时同号短退避重试不冷却；已有其他账号模糊 429 时立即短路停止连坐切号；未命中拥塞时在额度允许或无其他候选账号的情况下先同号短缓冲重试 1 次，仍失败再暂存待定冷却并切号（若最终仍失败，对外保持 `429 rate_limit` 语义）。 |
| 403（BotGuard 快照过期或不匹配也表现为 PERMISSION_DENIED） | 先就地重建该账号的页面会话（新上下文、Cookie、页面、BotGuard 与请求模板，浏览器进程保留）再重试原账号。再次 403 时，若为 `auto` 账号且另一 Firefox 后端已就绪，则临时切换至另一后端 6 小时并立刻再试一次原账号；否则按 `cooldown.permission_seconds`（默认 300 秒）冷却该模型；等级未知时的 403 直接返回，不冷却；页面确认的等级按额度表不能使用该模型时，只把该账号排除在本次请求之外，不重建、不冷却。 |
| RPC UNAUTHENTICATED、身份未确认、签名失败 | 同样先重建一次；再次失败则整个账号按 `cooldown.auth_seconds`（默认 300 秒）进入 `auth` 冷却。 |
| AI Studio 条款对话框（`terms_required`） | 欢迎对话框自动继续，不算失败。其他条款对话框先重建一次；仍出现则整个账号冷却 1 小时（受 `cooldown.enabled` 控制），认证放行与临时冷却探针均不绕过已生效的条款冷却。 |
| Cookie 背后是另一个 Google 账号（`identity_mismatch`） | 直接按 `cooldown.auth_seconds`（默认 300 秒）进入 `auth` 冷却。 |
| 在全新会话上仍跳转登录页，或账号没有 Cookie | 标记账号已过期（不受 `cooldown.enabled` 影响）。 |
| 浏览器不兼容、断开、BiDi 超时、启动失败 | 重启浏览器一次后重试原账号，不冷却。 |
| 代理错误（`proxy_failed`） | 直接失败，不冷却账号。 |
| 无法连接 Google（`network_failed`） | 按 5xx 处理，在原账号重试，不冷却。 |

补充规则：

- 每个请求最多进行一次会话重建或浏览器重启。切换到其他账号总是开启新会话；只有下一个账号的指纹与当前进程不同时才重启浏览器。
- 响应必须带有非 unspecified 的候选结束原因或有效的输入级拦截原因（`promptFeedback.blockReason`），并且传输帧完整；仅含未拦截安全评级的 `promptFeedback` 不算终态，仍按 `incomplete_upstream` 处理。输入或候选内容拦截属于终态，不触发重试也不冷却账号；已经输出给客户端的内容在失败后不会重新生成。
- **配额冷却分层**：均按模型（不区分大小写）独立计算，具体秒数与开关均可在 `cooldown` 中热更新调整（见 [配置参考](configuration.md#账号冷却-cooldown)）：
  - **分钟级限额**（`rate_limit_minute`）：默认冷却 60 秒（`cooldown.rate_limit_minute_seconds`），不触碰每日 `quota_counters`。
  - **模型级模糊限额**（`rate_limit_model`）：按连续失败 `1x / 2x / 4x` 阶梯退避（基数 `cooldown.rate_limit_model_seconds`，默认 `20 / 40 / 80` 秒，上限 86400 秒），与每日 `quota_counters` 彻底隔离；上次冷却过期超过 600 秒或该账号在该模型上单次生成成功时立即清零并移除活跃冷却。
  - **每日限额**（`rate_limit_day`）：唯一递增每日 `quota_counters` 的类型，计数在太平洋时间午夜重置。本地用量估算未用完时按 `1x / 1x / 5x / 5x / 10x` 阶梯冷却（基数 `cooldown.rate_limit_day_seconds`，默认 `60 / 60 / 300 / 300 / 600` 秒，上限 86400 秒）；每日额度 429 同时会把该模型当日标记为已用完，当本地估算也已用完且 `cooldown.daily_reset_cooldown_enabled` 开启时，直接冷却至下一次太平洋时间零点（见 [今日用量估算](quotas.md#今日用量估算)）。
- **上游退避提示解析**（`cooldown.respect_retry_after`，默认开启）：Camoufox 与 SpiderMonkey 双后端统一解析 HTTP `Retry-After`（整数秒与 RFC 9110 HTTP-date），缺失时继续解析 RPC `google.rpc.RetryInfo.retryDelay` 及响应文本中的退避提示。开启时，`rate_limit_minute` 与 `rate_limit_model` 可被短提示缩短至最低 5 秒（长提示最长 1 天）；`rate_limit_day`、`permission_temporary` 与 `auth` 在本地基数上只延长至最长 1 天。关闭时忽略上游提示，严格按本地配置时长执行。
- **模型级拥塞保护与延迟提交**（`cooldown.congestion_window_seconds`，默认 30 秒，`0` 为关闭）：按小写模型名维护滑动窗口，自动识别 **503/429 混出**（`mixed_503_429`）与 **多账号模糊 429**（`multi_account_429`）两类上游拥塞。模糊 429 切号时不会立即写库，而是先暂存为本次请求的待定冷却：若后续尝试遇到 `503`/`upstream_capacity` 或另一账号也返回模糊 429，会立刻丢弃待定冷却、免除误冷却并在 `multi_account_429` 时直接短路停止连坐切换；若下一账号成功或以非拥塞原因结束，再提交轻量 `rate_limit_model` 冷却。同一模型连续 2 次生成成功后立即清空拥塞窗口。
- **关闭冷却与单项禁用**：将 `cooldown.enabled` 设为 `false` 后立即热生效，所有临时/配额/权限/鉴权/条款冷却既不再写入，选号时也会跳过已有未到期冷却；手动禁用（`disabled`）、已确认过期（`expired`）、订阅等级过滤与单次请求内的防重复切号保持不变。将单个类型的 `*_seconds` 设为 `0` 可仅关闭该类型的冷却。
- 替换凭据不会清除未到期的配额冷却。显式的全局冷却和管理端的重置操作保持原有含义。
- 非 200 响应只保留状态码、解析出的 `Retry-After` / `RetryInfo` 和最多 8 KiB 的错误文本；格式错误的流分类最多保留 16 KiB 前缀。这些原始错误文本不会写入日志或返回给客户端。

## 账号调度

为请求选择账号时，先排除订阅等级已知、但按额度表不能使用该模型的账号（`cooldown.enabled` 为 `false` 时跳过冷却过滤，但仍保留禁用、过期与等级过滤），然后按以下顺序：

1. **今日额度未用完**的账号排在已用完的前面（每日额度 429 或本地估算达到上限；只排后，不拒绝）。
2. **当前账号**：最近一次生成成功的账号，也就是浏览器中驻留的会话。
3. **首选账号**：通过 `accounts select`、WebUI“设为首选”或轮换设置的账号。
4. **等级从低到高**：Free、Plus、Pro、Ultra，未知等级最后，把高等级账号的额度留给只有它们能用的模型。
5. 该模型最近成功使用的账号。
6. 导入顺序。

所有可用账号的等级都不能使用该模型时，请求直接返回 403 `tier_insufficient`。额度表、估算规则与更新流程见 [订阅等级与每日额度](quotas.md)。

因此交替请求不同模型不会频繁换号；只有当前账号对某模型处于冷却时才切换，切换后的账号成为新的当前账号，**不会自动切回首选账号**（与参考项目一致）。设为首选和轮换操作会同时设置当前账号，立即生效。

全员冷却时的受控放行探针：

- **`auth` 冷却探针**：当所有账号都只因 `auth` 冷却而不可用时，生成请求会放行其中一个账号尝试一次，以便在 Cookie 恢复后自动恢复服务；同一冷却周期内每个账号最多放行一次，失败只延长冷却，生成成功会清除该账号的 `auth` 冷却。
- **临时冷却受控探针**（`cooldown.probe_interval_seconds`，默认 20 秒，`0` 为关闭）：当所有满足等级资格的账号都被临时冷却（`rate_limit_model`、`rate_limit_minute`、`permission_temporary` 且无全局 `*` 冷却）挡住时，距上次冷却更新或上次探针满 `probe_interval_seconds` 后，按最早到期优先放行 1 个账号尝试自愈（记录 `cooldown_probe` 事件）。生成成功会立即清除该模型活跃冷却并归零阶梯；探针**绝不绕过**已确认的 `rate_limit_day`、`terms_required`、`expired` 或 `disabled`。
- 就绪检查和模型发现不会消耗放行机会。

## 探测与模型发现

- **探测**检查页面就绪、登录与地区跳转，以及提供时的期望邮箱。邮箱缺失或不明确时不能满足期望邮箱条件。HTTP 和浏览器就绪不代表模型生成已经成功。
- **模型发现**在浏览器中使用实时页面请求捕获的凭据调用真实的 ListModels RPC。只有返回的模型记录才以 `live` 来源公布；成功结果按账号缓存 10 分钟（`cache`）。没有可用账号或发现失败时，可以返回 `configured_models`（`configured`）。不会虚构模型目录或 API Key。

## 空闲回收与代理

- `browser_idle_seconds` 大于 0 时，工作线程在队列空闲到期后先写回 Cookie 再关闭浏览器，诊断状态为 `idle_closed`，日志事件为 `browser_idle_released`；之后在有新任务前不会再次尝试。
- `browser_proxy_relay` 开启时，浏览器只连接本机转发代理，由 ais2api 向上游 HTTP 或 SOCKS5 代理认证。隧道建立阶段超时 20 秒，最多 128 条隧道。诊断中的 `proxy.mode`（`none`、`direct` 或 `relay`）与 `proxy.relayError` 显示当前状态。配置方法见 [配置参考](configuration.md#使用带账号密码的代理)。
- 页面导航失败时会检查 `errorText`：代理类错误报 `502 proxy_failed`，无法连接 Google 报 `502 network_failed`，不会再等满超时后冷却账号。

## 验证边界

本地单元测试无法证明上游页面钩子、Cookie、地区可用性或 Android 后台存活。真实 Google 与 Termux 环境的结果见 [验证记录](validation.md)。
