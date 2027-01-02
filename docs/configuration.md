# 配置参考

本文列出 `config.json` 的全部字段、对应的环境变量与命令行参数，以及哪些修改可以热更新、哪些需要重启。机器可读的定义见 [schemas/config.schema.json](../schemas/config.schema.json)。

## 配置文件的位置与优先级

- 默认配置文件是可执行文件旁的 `config.json`，数据目录是旁边的 `data/`。不会使用 AppData、HOME 或 XDG 目录；程序目录不可写时直接报错，而不是改写到用户目录。
- 生效配置按以下顺序叠加，后者覆盖前者：**默认值 → 配置文件 → `AIS2API_*` 环境变量 → 命令行参数**。
- 环境变量与命令行参数只影响本次运行，不会写回配置文件。
- `--config PATH` 与 `--data-dir PATH` 可以指定完全隔离的一套安装；对同一个服务执行的所有命令都要使用相同的 `--data-dir`。

### 路径规则

- 配置文件内的相对路径以**配置文件所在目录**为基准；命令行和环境变量中的相对路径以**当前工作目录**为基准。
- 程序自己写入的路径尽量保存为相对路径，因此整个程序目录可以整体移动。已有的外部绝对路径保持不变，也不会自动迁移旧位置的数据。
- `ais2api doctor` 会列出实际使用的程序、配置、数据、下载与日志路径。

### 自动升级与格式

加载已有配置时，程序会补齐缺失的字段（包括 `limits`、`cooldown`、`downloads`、`catalogs` 与 `proxy_pool` 内的子项），并统一为两空格缩进、每个字段一行的格式；已有的值与相对路径保持不变。配置无效或版本不受支持时拒绝启动，并且不改写文件。格式已经是最新时不会重写。配置版本号目前固定为 `1`。

## 字段一览

“生效方式”一列：**热更新** 表示保存（管理 API / WebUI）或执行 `ais2api config reload` 后立即生效；**重启** 表示需要重启服务。

### 网络与鉴权

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `bind` | 字符串，`"127.0.0.1"` | 重启 | 监听地址。需要局域网访问时改为 `0.0.0.0` 或具体网卡地址。 |
| `port` | 1–65535，`18451` | 重启 | 监听端口。 |
| `api_key` | 字符串，`""` | 热更新 | 生成与模型接口的密钥。为空且没有通过管理 API 创建的密钥时，受保护接口全部拒绝。最长 4096 个可见 ASCII 字符，不含空白。 |
| `admin_key` | 字符串，新配置为 `"admin"` | 热更新 | 管理 API 与 WebUI 的密码，与 `api_key` 相互独立。为空表示关闭 HTTP 管理。默认值 `admin` 有使用限制，见 [管理 API](management-api.md#鉴权)。 |
| `admin_origins` | 字符串数组，`[]` | 热更新 | 允许跨域访问管理 API 的完整来源，例如 `http://localhost:5173`。为空时只允许同源。不能包含路径、凭据或通配符。 |
| `api_origins` | 字符串数组，`[]` | 热更新 | 允许浏览器跨域访问推理/模型数据接口（`/v1/*`、`/v1beta/*`）的来源列表。每项为 `"*"` 或精确的 `http(s)://host[:port]`（不含路径、查询、片段或凭据）。支持免鉴权 `OPTIONS` 预检返回 204；为空时不输出 CORS 头。**绝不作用于管理接口**。 |
| `cookie_import_key` | 字符串，`""` | 热更新 | userscript Cookie 导入使用的独立密钥；为空表示关闭导入。它不能用于生成接口。 |
| `cookie_import_max_accounts` | 1–32，`8` | 热更新 | 原版脚本未指定账号索引时，最多依次探测多少个账号。单个索引未登录或返回 401 时继续探测，连续三次失败后停止。 |
| `cookie_import_timeout_seconds` | 1–240，`180` | 热更新 | 单次 Cookie 导入验证的超时时间（秒）。 |

### 存储、浏览器与代理

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `data_dir` | 字符串，程序旁 `data/` | 重启 | 数据库、日志、下载与浏览器临时资料所在目录。 |
| `browser_executable` | 字符串，`""` | 重启 | 浏览器路径。留空时自动使用程序旁 `browser-runtime/` 中的锁定浏览器，或 `setup` 安装的浏览器。`camoufox` 后端只在它指向 Camoufox（`camoufox[.exe]` 或 Linux 的 `camoufox-bin`）时使用它，否则使用开发版打包的 Camoufox，再其次是 `setup` 安装的 Camoufox。 |
| `default_account_backend` | 字符串，`"auto"` | 热更新 | **新账号**与未单独指定后端的账号所使用的默认浏览器后端，Cookie 导入也用它验证，可选 `"auto"`、`"camoufox"`、`"spidermonkey"`。设为 `"auto"` 时，桌面与服务器默认运行 Camoufox，Termux/Android 在编译包含 SpiderMonkey 时默认运行进程内 SpiderMonkey（无需 `proot` 容器）；设为 `"spidermonkey"` 但当前构建不可用时自动回退为 `"camoufox"`。旧版配置中的 `browser_backend` 会在加载时自动迁移并移除（其中遗留 `"camoufox"` / `"cloakbrowser"` 会迁移为 `"auto"`，避免破坏 Termux/Android 默认行为）。`doctor` / `status` / `diagnostics` 仍输出解析后的 `browser_backend` 以保持向后兼容。已保存的账号各自记住自己的后端，修改此项不会改写它们，见 [按账号选择后端](browser.md#按账号选择后端)。 |
| `backend_failover_seconds` | 0–604800，`21600` | 热更新 | `auto` 模式账号在就地重建会话后仍遇 403 且另一 Firefox 后端已就绪时，自动临时切换到另一后端的持续时长（秒，默认 6 小时）；设为 `0` 关闭自动切换。 |
| `headless` | 布尔，`true` | 重启 | 是否以无界面模式运行浏览器。Linux 和 Termux 上的 Camoufox 总是有界面运行：为 `true` 时使用 Xvfb 虚拟显示，为 `false` 时使用桌面会话的显示（Termux 上为 Termux:X11），见 [Camoufox 后端](platforms.md#camoufox-后端)。 |
| `proxy` | 字符串，`""` | 重启 | 全局上游代理，用于未走代理池（或显式绑定 `"global"`）的浏览器与服务端下载。开启 `proxy_pool` 后各账号优先走对应代理池节点或 `"direct"`。 |
| `browser_proxy_relay` | 布尔，`false` | 重启 | 开启本机转发代理，让浏览器能使用带用户名密码的 HTTP 或 SOCKS5 代理，详见下文；代理池节点 `relay` 为 `null` 时继承此项。 |
| `browser_idle_seconds` | `0` 或 10–86400，`0` | 热更新 | 连续空闲多少秒后关闭浏览器以释放内存；`0` 表示不关闭。 |
| `request_retention_days` | 1–3650，`90` | 热更新 | 已结束请求明细的保存天数；后台分批清理，累计用量和费用继续保留。 |

### 生成行为

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `ignore_unsupported_parameters` | 布尔，`false` | 热更新 | 舍弃已知不支持的可选参数后继续生成，而不是报错。舍弃清单见 [协议合同](protocol.md#optional-unsupported-parameter-dropping)。 |
| `nonstream_keepalive_seconds` | `0` 或 1–120，`0` | 热更新 | 非流式保活：生成超过这么多秒仍未完成时，先返回 200 响应头，之后按同样间隔写换行，防止反向代理因长时间没有数据而断开；推荐 10，`0` 表示关闭。开启后错误可能出现在 200 响应的正文里，见 [非流式保活](protocol.md#非流式保活)。 |
| `search_model_drop_functions` | 布尔，`true` | 热更新 | `*-search` 模型同时收到自定义函数时：`true` 舍弃函数、保留搜索；`false` 保留函数、不加搜索。见 [搜索模型](protocol.md#search-models)。 |
| `expose_search_variants` | 布尔，`true` | 热更新 | 是否在 `/v1/models` 与 `/v1beta/models` 列表中自动展开 `*-search` 搜索变体；设为 `false` 仅隐藏列表项，直接按名称调用 `*-search` 仍照常生效。 |
| `default_safety_threshold` | 字符串，`"OFF"` | 热更新 | 默认安全过滤阈值，可选 `"OFF"`、`"BLOCK_NONE"`、`"BLOCK_ONLY_HIGH"`、`"BLOCK_MEDIUM_AND_ABOVE"`、`"BLOCK_LOW_AND_ABOVE"`、`"UNSET"`；设为 `"UNSET"` 时不自动注入默认 `safetySettings`。 |
| `continuation_retry_enabled` | 布尔，`true` | 热更新 | 续接失败自动重试开关；只控制符合条件的无生成数据 403 补试，不关闭正常续接。 |
| `model_aliases` | 对象，`{}` | 热更新 | 模型别名，键为客户端使用的名称，值为实际模型 id，可带[思考强度后缀](protocol.md#思考强度后缀)，例如 `{"flash": "gemini-3.1-flash-lite", "fast": "gemini-4-argon(low)"}`。目标在模型列表中时，别名也会列出。解析规则见 [模型别名](protocol.md#模型别名)。 |
| `model_defaults` | 对象，`{}` | 热更新 | 按模型 id 设置默认请求字段（Gemini 请求格式），支持 `"*"` 作为全局通配符默认（优先级：请求显式参数 > 具体模型 id > `"*"` > 内置系列默认）。保存与加载时会校验模型键与顶层字段类型，无效条目会被拒绝。例如 `{"*": {"generationConfig": {"temperature": 0.7}}}`。 |
| `tier_quotas` | 对象，`{}` | 热更新 | 本地覆盖每日额度表，格式与额度数据文件的 `models` 相同：键为小写模型 id，值以等级（`free`、`plus`、`pro`、`ultra`）为键，每项为 `null`（该等级不能使用）或 `{"requests": 次数, "tokens": Token 数}`；按模型整条替换或补充额度表的条目。见 [订阅等级与每日额度](quotas.md#本地覆盖)。 |
| `configured_models` | 数组，`[]` | 热更新 | 手动声明的备用模型（字符串 id 或模型对象）。没有任何账号保存的发现结果时作为 `source: "configured"` 返回，不代表真实可用。实时发现失败会报错并保留旧清单，不会把备用模型保存为发现结果。 |

### 下载镜像与外部目录 `downloads` / `catalogs`

全部字段均为**热更新**，管理 API PATCH 按子项局部合并（与 `limits`、`cooldown` 相同）。所有非空 URL 仅接受 `https://` 或本机/私网地址 `http://`，并禁止 URL 凭据与片段（`#`）；其中 `downloads.github_mirror` 同时禁止查询参数（`?`），而 `catalogs.pricing_url` 与 `catalogs.quota_url` 允许携带查询参数（`?`）。

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `downloads.github_mirror` | 字符串，`""` | 热更新 | GitHub 下载镜像地址（留空表示直连 GitHub）。支持前缀模式（如 `https://mirror.example/`）或模板模式（含 `{url}` 占位符），重写 `https://github.com/` 与 `https://raw.githubusercontent.com/` 用于 `ais2api setup` 下载 Camoufox/`fpgen` 及 GitHub 目录拉取；始终保持严格的 SHA-256 校验。 |
| `catalogs.pricing_url` | 字符串，默认官方 `pricing-data/gemini.json` | 热更新 | 参考价格目录 URL（默认 `https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json`）。设为 `""`（空字符串）进入**离线模式**，仅使用内嵌快照并跳过所有网络请求（状态返回 `offline: true`）。 |
| `catalogs.quota_url` | 字符串，默认官方 `quotas/aistudio.json` | 热更新 | 每日额度表 URL（默认 `https://raw.githubusercontent.com/mananekoha114/ais2api/main/quotas/aistudio.json`）。设为 `""`（空字符串）进入**离线模式**，仅使用内嵌快照并跳过网络请求。 |

### 资源限额 `limits`

控制台“续接重试”中的 `continuation_retry_enabled` 默认开启，关闭时只停止失败后的补试，不影响正常自动续接。`limits.max_continuation_retries` 默认 1，允许 `0–16`（设为 `0` 同样禁用续接补试），表示整条回答共享的额外补试次数，不包含每个续轮的首次发送；关闭开关会保留次数。两项保存后从下一条生成生效，正在执行的回答保持原设置。仅符合[续接恢复条件](protocol.md#总输出预算与自动续接)的无生成数据 HTTP 403 可以补试，次数增大不保证恢复，也可能增加等待和未知消耗。

| 字段 | 默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `request_bytes` | 33554432（32 MiB） | 热更新 | 单个 HTTP 请求体及媒体展开后的累计上限。 |
| `object_bytes` | 67108864（64 MiB） | 热更新 | 非流式响应、内联媒体等单个对象的聚合上限。 |
| `relay_bytes` | 1048576（1 MiB） | 热更新 | 浏览器到服务的转发窗口，不能大于 `object_bytes`。 |
| `queue_size` | 8（1–4096） | 热更新 | 等待中的生成请求数上限，超出返回 `429 queue_full`。 |
| `queue_seconds` | 30 | 热更新 | 请求最多排队多少秒，超时返回 `504 queue_timeout`。 |
| `response_header_seconds` | 120（1–4294967295） | 热更新 | 等待上游 `GenerateContent` 返回响应头的最长时间（秒），对 SpiderMonkey 与 Camoufox 均生效，超时返回 `504 upstream_timeout`；保存后对下一次生成请求立即生效。 |
| `generation_seconds` | 240 | 热更新 | 非流式生成的总时限（秒），从首轮收到上游响应头后开始计时（后续续接轮次的响应头等待也受此总时限约束），自动续接与补试不重置，不受 `stream_idle_seconds` 截断；超时返回 `504 generation_timeout`。 |
| `stream_idle_seconds` | 240 | 热更新 | 仅对流式请求生效：收到上游响应头后，两次收到流数据之间的最长间隔（秒）；只要数据持续到达，流式请求可以超过 `response_header_seconds` 与 `generation_seconds`；超时返回 `504 stream_idle_timeout`。 |
| `max_attempts` | 3（1–16） | 热更新 | 单个请求在没有输出任何内容前的最大尝试次数。 |
| `max_continuation_retries` | 1（0–16） | 热更新 | 整条回答共用的续接额外补试次数（`0` 表示禁用），同时受 `continuation_retry_enabled` 控制。 |
| `max_connections` | 32（1–1024） | 热更新 | HTTP 服务允许的最大并发连接数上限。 |
| `http_read_seconds` | 30（1–3600） | 热更新 | 读取单个客户端 HTTP 请求头与请求体的超时时间（秒）。 |
| `admission_memory_bytes` | 268435456（256 MiB，1 MiB–4294967295） | 热更新 | 全服务并发请求与媒体展开的准入总内存预算（字节），不得小于 `request_bytes`。 |
| `tool_registry_size` | 4096（64–65536） | 热更新 | 工具调用 ID 映射注册表的最大缓存条目数上限。 |

### 账号冷却 `cooldown`

控制账号冷却开关、各类冷却时长、上游退避解析、全员临时冷却探针与上游拥塞检测。全部字段均为**热更新**，无需重启，管理 API PATCH 按子项局部合并（与 `limits` 相同）。

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `enabled` | 布尔，`true` | 热更新 | 账号冷却总开关。关闭后立即停止写入并跳过所有临时/配额/权限/鉴权/条款冷却；保留手动禁用（`disabled`）、已过期（`expired`）、订阅等级过滤与单次请求内防重复切号。 |
| `rate_limit_minute_seconds` | 0–86400，`60` | 热更新 | 分钟级 429 冷却基数（秒）；`0` 表示不冷却。不计入每日 `quota_counters`。 |
| `rate_limit_model_seconds` | 0–86400，`20` | 热更新 | 模糊模型级 429 冷却基数（秒）；`0` 表示不冷却。按连续失败 `1x / 2x / 4x`（默认 `20 / 40 / 80` 秒，上限 86400 秒）退避，与每日 `quota_counters` 隔离，单次成功或上次冷却过期超 600 秒即清零。 |
| `rate_limit_day_seconds` | 0–86400，`60` | 热更新 | 每日额度 429 在本地估算未耗尽时的阶梯基数（秒）；`0` 表示不冷却。唯一递增每日 `quota_counters` 的类型，按 `1x / 1x / 5x / 5x / 10x`（默认 `60 / 60 / 300 / 300 / 600` 秒，上限 86400 秒）递进。 |
| `daily_reset_cooldown_enabled` | 布尔，`true` | 热更新 | 收到每日额度 429 且本地日用量估算也已耗尽时，是否直接冷却至下一次太平洋时间零点重置。 |
| `permission_seconds` | 0–86400，`300` | 热更新 | 重建会话（及 `auto` 后端切换）后仍遇 403 时的模型冷却时长（秒）；`0` 表示不冷却。 |
| `auth_seconds` | 0–86400，`300` | 热更新 | 重建会话后仍遇 401 / 身份未确认或 `identity_mismatch` 时的全账号 `auth` 冷却时长（秒）；`0` 表示不冷却。 |
| `terms_seconds` | 0–86400，`3600` | 热更新 | 账号遇到需同意 AI Studio 服务条款（`terms_required`）时的冷却时长（秒）；`0` 表示不冷却。 |
| `respect_retry_after` | 布尔，`true` | 热更新 | 是否采纳上游 HTTP `Retry-After`（整数秒与 HTTP-date）及 RPC `google.rpc.RetryInfo.retryDelay`。开启时，短提示可把 `rate_limit_minute` / `rate_limit_model` 缩短至最低 5 秒（最长 1 天），其余类型仅延长不缩短；5xx / `upstream_capacity` 重试按 `0.5–15` 秒钳位采用。 |
| `probe_interval_seconds` | 0–3600，`20` | 热更新 | 全员处于临时冷却（`rate_limit_model`、`rate_limit_minute`、`permission_temporary`）时的受控探针间隔（秒）；`0` 表示关闭。到期后按最早到期优先放行 1 个账号自愈，绝不绕过 `rate_limit_day`、`terms_required`、`expired` 或 `disabled`。 |
| `congestion_window_seconds` | 0–300，`30` | 热更新 | 检测 503/429 混出及多账号模糊 429 拥塞的模型级滑动窗口（秒）；`0` 表示关闭。命中拥塞时跳过或撤销待定模糊冷却，并在多账号拥塞时短路停止连坐切号。 |

### 代理池 `proxy_pool`

顶层可**热更新**配置节（保存或 `ais2api config reload` 后立即生效，无需重启），提供按账号出口隔离、自动粘性分配、显式固定出口与主动/被动健康检查。管理 API PATCH 按 `proxy_pool` 子项局部合并（`proxies` 数组整体替换）。

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `enabled` | 布尔，`false` | 热更新 | 是否启用按账号代理池。关闭时仅保留显式固定为 `"direct"` 的账号直连，其余账号一律沿用全局 `proxy` 与 `browser_proxy_relay`。 |
| `failover_policy` | 字符串，`"strict"` | 热更新 | 账号绑定节点不可用时的策略。`"strict"`（默认）按账号严格失败关闭、绝不静默更换账号出口 IP；调度器跳过出口不可用的账号，所有合格账号均无可用池代理时返回 `503 proxy_pool_exhausted`（**不冷却账号**）。`"sticky_failover"` 在内存中临时借用其他健康池节点而不覆盖持久化绑定，原主节点恢复健康后自动切回。 |
| `health_check_interval_seconds` | `0` 或 30–86400，`300` | 热更新 | 后台周期主动健康检查间隔（秒）；`0` 表示关闭周期检查。当 `enabled` 为 `false`、间隔为 `0` 或没有已启用节点时，不产生任何空闲定时器唤醒。 |
| `health_check_timeout_seconds` | 1–60，`10` | 热更新 | 单次主动健康探测的超时时间（秒）。 |
| `health_check_url` | 字符串，`"https://www.gstatic.com/generate_204"` | 热更新 | 主动健康检查探测 URL。仅接受 `https://` 或本机/私网地址 `http://`（允许查询参数 `?`，禁止 URL 凭据与片段 `#`）。 |
| `failure_threshold` | 1–20，`3` | 热更新 | 连续失败达到该次数后将节点标记为 `unhealthy`（未达阈值前为 `degraded`）。主动探测与实际请求被动失败共享计数，单次成功即清零并恢复为 `healthy`。 |
| `recovery_seconds` | 10–86400，`300` | 热更新 | 节点标记为 `unhealthy` 后持续多少秒再重新具备自动恢复资格（秒）。 |
| `proxies` | 对象数组（0–64 项），`[]` | 热更新 | 代理池节点列表，每项包含 `id`、`name`、`url`、`enabled`、`relay`，见下表。 |

`proxy_pool.proxies` 单条节点字段：

| 字段 | 类型与默认值 | 说明 |
|---|---|---|
| `id` | 字符串，必填 | 唯一节点标识，1–64 个字符，匹配 `^[A-Za-z0-9._-]+$`；不区分大小写禁止使用保留名 `auto`、`direct`、`global`。 |
| `name` | 字符串，`""` | 可选的显示名称，最长 128 字节。 |
| `url` | 字符串，必填 | 上游代理地址（1–2048 字节），支持 `http://`、`https://`、`socks4://`、`socks4a://`、`socks5://`、`socks5h://`（省略协议头如 `host:port` 时默认按 `http://` 解析）；管理输出中用户名与密码脱敏为 `***`。 |
| `enabled` | 布尔，`true` | 是否启用该节点参与分配与健康检查。 |
| `relay` | 布尔或 `null`，`null` | 单节点本机转发代理覆盖开关：`null` 继承全局 `browser_proxy_relay`，`true`/`false` 强制开启或关闭。启用且生效 `relay` 为 `true` 的节点，其 `url` 必须为 `http://`、`socks5://` 或 `socks5h://`。 |

代理池行为要点：

- **凭据脱敏与保存保留**：管理 API、`config show` 与 WebUI/客户端读取到的节点 `url` 会把凭据脱敏为 `scheme://***@host:port`。通过管理 API PATCH 更新 `proxy_pool.proxies` 时，若某个已存在 `id` 原样回传了与当前存储地址脱敏结果完全一致的 URL，服务端会自动保留原凭据；若对新建节点或已改动主机/端口/协议的节点提交含 `***@` 的脱敏地址，服务端拒绝保存并返回 `400 invalid_config`。
- **账号绑定持久化**：账号与出口代理的绑定持久化保存在 `data/state.sqlite3` 的 `account_proxies` 表中，区分管理员显式固定（`pinned`）与首次使用时的自动粘性分配。`.ais2vault` 导出/导入仅保留显式固定的 `proxy_id`，不包含任何代理密码。
- **双后端集成与健康日志**：SpiderMonkey 按生效代理 URL 隔离会话；Camoufox 在切换账号或配置导致生效代理 URL 或 `relay` 设置变化时自动重启浏览器与本机转发代理。节点在 `unknown`、`healthy`、`degraded`、`unhealthy` 之间状态变化时写入 `proxy_health_changed` 结构化日志（仅记录 `proxy_id`、前后状态、连续失败数与安全错误码，绝不记录代理地址或凭据）。

### 日志 `logging`

顶层可**热更新**配置节（保存或 `ais2api config reload` 后立即生效，无需重启），控制结构化事件日志的写入级别、HTTP 审计范围、多代轮转策略及是否镜像写入 `service.log`。管理 API PATCH 按 `logging` 子项局部合并。

| 字段 | 类型与默认值 | 生效方式 | 说明 |
|---|---|---|---|
| `level` | 字符串，`"info"` | 热更新 | 事件日志（`management.log`）与控制台输出的最低级别，可选 `"debug"`、`"info"`、`"warn"`、`"error"`。低于该级别的记录不落盘；开启限时调试日志时，内存中会临时覆盖为 `"debug"`，到期或关闭后自动恢复为配置值。 |
| `http_audit` | 字符串，`"errors"` | 热更新 | HTTP 审计事件（`http_request`）的记录范围，可选 `"off"`（完全关闭）、`"errors"`（默认，仅记录 4xx/5xx、管理写操作与鉴权/数据面失败）或 `"all"`（记录全部常规 HTTP 请求）。开启限时调试日志时内存中临时覆盖为 `"all"`。 |
| `rotate_mb` | 整数 1–128，`8` | 热更新 | `management.log` 达到该大小（MiB）后触发轮转。 |
| `keep_files` | 整数 1–10，`2` | 热更新 | 轮转后最多保留的归档代际数（`management.1.log` … `management.<N>.log`）；超出上限的最旧文件会被删除，日志游标跨代际单调递增。 |
| `mirror_to_service_log` | 布尔，`false` | 热更新 | 后台 `start` 将 stderr 重定向到 `service.log` 时，是否额外把写入 `management.log` 的结构化 JSON 行镜像复制一份到 `service.log`。默认 `false` 以避免双份磁盘写入；仅当外部采集器只监控 `service.log` 时开启。 |

## 环境变量与命令行参数

| 字段 | 环境变量 | 命令行参数 |
|---|---|---|
| 配置文件 | — | `--config PATH` |
| `bind` | `AIS2API_BIND` | `--bind ADDRESS` |
| `port` | `AIS2API_PORT` | `--port PORT` |
| `api_key` | `AIS2API_API_KEY` | — |
| `admin_key` | `AIS2API_ADMIN_KEY` | — |
| `admin_origins` | `AIS2API_ADMIN_ORIGINS`（JSON 数组） | — |
| `api_origins` | `AIS2API_API_ORIGINS`（JSON 数组） | — |
| `cookie_import_key` | `AIS2API_COOKIE_IMPORT_KEY` | — |
| `cookie_import_max_accounts` | `AIS2API_COOKIE_IMPORT_MAX_ACCOUNTS` | — |
| `cookie_import_timeout_seconds` | `AIS2API_COOKIE_IMPORT_TIMEOUT_SECONDS` | — |
| `data_dir` | `AIS2API_DATA_DIR` | `--data-dir PATH` |
| `browser_executable` | `AIS2API_BROWSER_EXECUTABLE` | `--browser PATH` |
| `default_account_backend` | `AIS2API_DEFAULT_ACCOUNT_BACKEND`（兼容旧别名 `AIS2API_BROWSER_BACKEND`） | — |
| `backend_failover_seconds` | `AIS2API_BACKEND_FAILOVER_SECONDS` | — |
| `headless` | `AIS2API_HEADLESS` | `--headless=true\|false` |
| `proxy` | `AIS2API_PROXY` | `--proxy URL` |
| `browser_proxy_relay` | `AIS2API_BROWSER_PROXY_RELAY` | `--browser-proxy-relay=true\|false` |
| `browser_idle_seconds` | `AIS2API_BROWSER_IDLE_SECONDS` | `--browser-idle-seconds N` |
| `request_retention_days` | `AIS2API_REQUEST_RETENTION_DAYS` | — |
| `ignore_unsupported_parameters` | `AIS2API_IGNORE_UNSUPPORTED_PARAMETERS` | — |
| `nonstream_keepalive_seconds` | `AIS2API_NONSTREAM_KEEPALIVE_SECONDS` | — |
| `search_model_drop_functions` | `AIS2API_SEARCH_MODEL_DROP_FUNCTIONS` | — |
| `expose_search_variants` | `AIS2API_EXPOSE_SEARCH_VARIANTS` | — |
| `default_safety_threshold` | `AIS2API_DEFAULT_SAFETY_THRESHOLD` | — |
| `continuation_retry_enabled` | `AIS2API_CONTINUATION_RETRY_ENABLED` | — |
| `limits.max_continuation_retries` | `AIS2API_MAX_CONTINUATION_RETRIES` | — |
| `model_aliases` | `AIS2API_MODEL_ALIASES`（JSON，或 `别名:模型,别名:模型`） | — |
| `model_defaults` | `AIS2API_MODEL_DEFAULTS`（JSON） | — |
| `tier_quotas` | `AIS2API_TIER_QUOTAS`（JSON） | — |
| `configured_models` | `AIS2API_CONFIGURED_MODELS`（JSON） | — |
| `downloads` | `AIS2API_DOWNLOADS`（JSON 对象）、`AIS2API_GITHUB_MIRROR` | — |
| `catalogs` | `AIS2API_CATALOGS`（JSON 对象）、`AIS2API_PRICING_URL`、`AIS2API_QUOTA_URL` | — |
| `limits` | `AIS2API_LIMITS`（JSON 对象） | — |
| `limits.*` 各项 | `AIS2API_REQUEST_BYTES`、`AIS2API_OBJECT_BYTES`、`AIS2API_RELAY_BYTES`、`AIS2API_QUEUE_SIZE`、`AIS2API_QUEUE_SECONDS`、`AIS2API_RESPONSE_HEADER_SECONDS`、`AIS2API_GENERATION_SECONDS`、`AIS2API_STREAM_IDLE_SECONDS`、`AIS2API_MAX_ATTEMPTS`、`AIS2API_MAX_CONNECTIONS`、`AIS2API_HTTP_READ_SECONDS`、`AIS2API_ADMISSION_MEMORY_BYTES`、`AIS2API_TOOL_REGISTRY_SIZE` | `--request-bytes`、`--object-bytes`、`--relay-bytes`、`--queue-size`、`--queue-seconds`、`--response-header-seconds`、`--generation-seconds`、`--stream-idle-seconds`、`--max-attempts` |
| `cooldown` | `AIS2API_COOLDOWN`（JSON 对象） | — |
| `cooldown.*` 各项 | `AIS2API_COOLDOWN_ENABLED`、`AIS2API_COOLDOWN_MINUTE_SECONDS`、`AIS2API_COOLDOWN_MODEL_SECONDS`、`AIS2API_COOLDOWN_DAY_SECONDS`、`AIS2API_COOLDOWN_DAILY_RESET_ENABLED`、`AIS2API_COOLDOWN_PERMISSION_SECONDS`、`AIS2API_COOLDOWN_AUTH_SECONDS`、`AIS2API_COOLDOWN_TERMS_SECONDS`、`AIS2API_COOLDOWN_RESPECT_RETRY_AFTER`、`AIS2API_COOLDOWN_PROBE_INTERVAL_SECONDS`、`AIS2API_COOLDOWN_CONGESTION_WINDOW_SECONDS` | — |
| `proxy_pool.*` 各项 | `AIS2API_PROXY_POOL_ENABLED`、`AIS2API_PROXY_POOL_FAILOVER_POLICY`、`AIS2API_PROXY_POOL_HEALTH_CHECK_INTERVAL_SECONDS`、`AIS2API_PROXY_POOL_HEALTH_CHECK_TIMEOUT_SECONDS`、`AIS2API_PROXY_POOL_HEALTH_CHECK_URL`、`AIS2API_PROXY_POOL_FAILURE_THRESHOLD`、`AIS2API_PROXY_POOL_RECOVERY_SECONDS` | — |
| `logging` | `AIS2API_LOGGING`（JSON 对象） | — |
| `logging.*` 各项 | `AIS2API_LOG_LEVEL`、`AIS2API_LOG_HTTP_AUDIT`、`AIS2API_LOG_ROTATE_MB`、`AIS2API_LOG_KEEP_FILES`、`AIS2API_LOG_MIRROR_TO_SERVICE_LOG` | — |

说明：

- 布尔与数字类环境变量按 JSON 解析，例如 `AIS2API_HEADLESS=false`、`AIS2API_PORT=18452`、`AIS2API_PROXY_POOL_ENABLED=true`、`AIS2API_LOG_ROTATE_MB=16`、`AIS2API_LOG_KEEP_FILES=4`、`AIS2API_LOG_MIRROR_TO_SERVICE_LOG=true`；字符串类（如 `AIS2API_PROXY_POOL_FAILOVER_POLICY`、`AIS2API_PROXY_POOL_HEALTH_CHECK_URL`、`AIS2API_LOG_LEVEL`、`AIS2API_LOG_HTTP_AUDIT`）直接按字符串读取。节点列表 `proxy_pool.proxies` 请在 `config.json` 或管理接口中配置。
- 单个标量环境变量（如 `AIS2API_COOLDOWN_*`、`AIS2API_LOG_*`、`AIS2API_GITHUB_MIRROR`、`AIS2API_PRICING_URL`、`AIS2API_QUOTA_URL`、`AIS2API_MAX_CONNECTIONS` 等）的优先级高于对应的整块 JSON 对象环境变量（`AIS2API_COOLDOWN`、`AIS2API_LOGGING`、`AIS2API_DOWNLOADS`、`AIS2API_CATALOGS`、`AIS2API_LIMITS`）。
- 旧环境变量 `AIS2API_BROWSER_BACKEND` 仍作为 `AIS2API_DEFAULT_ACCOUNT_BACKEND` 的兼容别名读取（其中 `cloakbrowser` 自动映射为 `auto`）；两者同时存在时以 `AIS2API_DEFAULT_ACCOUNT_BACKEND` 为准。
- `AIS2API_MODEL_ALIASES` 不以 `{` 开头时，按参考项目 `MODEL_MAPPING` 的写法解析：逗号分隔，每项按最后一个 `:` 分成别名与模型，例如 `fast:gemini-4-argon(low),web:gemini-3.8-flash-search`；同一别名写了多次时以第一项为准。
- `AIS2API_API_KEY` 与 `AIS2API_COOKIE_IMPORT_KEY` 支持通过环境变量注入（适合容器与无状态部署），但与所有环境变量一样只影响本次运行，不会写回 `config.json`。
- 控制台输出格式另由 `AIS2API_CONSOLE_FORMAT`（`auto` / `text` / `json`）、`AIS2API_LOG_LEVEL` 和 `NO_COLOR` 控制，见 [命令行](cli.md#输出格式与-ais2api_log_level)。

## 热更新与重启

- **需要重启**的字段（仅 7 项）：`bind`、`port`、`data_dir`、`browser_executable`、`proxy`、`browser_proxy_relay`、`headless`。
- 其余全部字段（包括 `limits.generation_seconds`、`limits.stream_idle_seconds`、`limits.object_bytes`、`limits.relay_bytes` 及所有新增的 `limits.*`、`cooldown.*`、`downloads.*`、`catalogs.*`、`proxy_pool.*`、`logging.*`、`api_origins`、`default_account_backend`、`default_safety_threshold`、`expose_search_variants`、`backend_failover_seconds`）均支持**热更新**。热更新前会校验完整配置；校验失败时保留原配置。旧版配置中的 `browser_backend`、`browser_remote_allow_origins`、`browser_site_isolation` 会在加载时自动迁移或移除。
- `ais2api config reload` 重新读取配置文件和环境变量。存在需要重启的差异时返回 `restart_required`，不会只应用其中一部分。
- 通过管理 API 或 WebUI 保存时，如果修改中包含需要重启的字段，整份配置会作为“待重启配置”保存到磁盘，当前进程继续使用原配置；之后的修改以待重启配置为基础叠加。详见 [管理 API](management-api.md#配置保存与重启)。

## 常用场景

### 设置 API Key

```json
{
  "api_key": "换成你自己的长随机字符串"
}
```

保存后执行 `ais2api config reload`（或重启）。新的 Key 立即生效，旧 Key 立即失效；清空表示撤销。`init` 不会生成 Key，重复执行 `init` 也不会覆盖已填写的 Key。

### 让局域网或手机访问

把 `bind` 改为 `0.0.0.0` 并重启，客户端使用本机的局域网地址。请务必设置强 `api_key`，并修改默认管理密码。

### 使用带账号密码的代理

浏览器不能直接使用带用户名密码的代理，也不支持 SOCKS 认证。开启本机转发代理：

```json
{
  "proxy": "socks5://user:password@proxy.example.com:1080",
  "browser_proxy_relay": true
}
```

重启后，浏览器只连接 ais2api 在 `127.0.0.1` 随机端口开启的转发代理，由 ais2api 向上游代理认证；凭据不会出现在浏览器命令行中。规则如下：

- 开启后 `proxy` 必须是单个 `http://[user:password@]host:port` 或 `socks5://[user:password@]host:port`（`socks5h://` 等同，目标域名始终由上游代理解析），否则配置被拒绝。
- 转发代理只允许 `CONNECT` 到 443 端口。
- 未开启时配置了带凭据的代理，浏览器启动前即以 `503 proxy_auth_unsupported` 失败。
- 服务端下载仍由 libcurl 直接使用 `proxy`。

### 低内存设备

```json
{
  "browser_idle_seconds": 900
}
```

连续 900 秒没有任何任务（生成、探测、模型发现）时，先写回 Cookie 再关闭浏览器。之后的第一个请求需要重新启动浏览器并完成页面引导，会明显变慢。

### 模型别名与默认参数

```json
{
  "model_aliases": { "fast": "gemini-3.1-flash-lite", "deep": "gemini-4-hydrogen(xhigh)" },
  "model_defaults": {
    "*": {
      "generationConfig": { "temperature": 0.7 }
    },
    "gemini-3.1-flash-lite": {
      "generationConfig": { "temperature": 0.5, "maxOutputTokens": 4096 }
    }
  }
}
```

请求 `deep` 时使用 `gemini-4-hydrogen` 和 `XHIGH` 思考等级；请求 `deep(low)` 时改用 `LOW`。`model_defaults` 的键为实际模型 id（不带后缀）或全局通配符 `"*"`，保存时会校验结构与字段类型。

通过管理 API 修改时，`model_aliases`、`model_defaults`、`tier_quotas`、`configured_models`、`admin_origins` 与 `api_origins` 会整体替换；要删除某个别名，提交不含它的完整对象即可。`limits`、`cooldown`、`downloads`、`catalogs` 与 `proxy_pool` 则按子项合并（`proxy_pool.proxies` 数组整体替换，已有 `id` 原样回传脱敏 URL 时自动保留原凭据）。

### 配置按账号代理池

```json
{
  "proxy_pool": {
    "enabled": true,
    "failover_policy": "strict",
    "health_check_interval_seconds": 300,
    "health_check_timeout_seconds": 10,
    "health_check_url": "https://www.gstatic.com/generate_204",
    "failure_threshold": 3,
    "recovery_seconds": 300,
    "proxies": [
      {
        "id": "jp-1",
        "name": "Japan Node 1",
        "url": "socks5://user:password@jp.proxy.example.com:1080",
        "enabled": true,
        "relay": true
      },
      {
        "id": "us-1",
        "name": "US Node 1",
        "url": "http://us.proxy.example.com:8080",
        "enabled": true,
        "relay": null
      }
    ]
  }
}
```

保存或执行 `ais2api config reload` 后立即生效，无需重启。未显式固定出口的账号会在首次使用时自动粘性分配到一个健康节点；如需为某个账号固定出口或恢复自动分配，请通过 WebUI、跨平台客户端或 `PATCH /api/admin/v1/accounts/{id}` 设置 `proxy_id`。

### 调整或关闭账号冷却

```json
{
  "cooldown": {
    "enabled": true,
    "rate_limit_model_seconds": 15,
    "probe_interval_seconds": 15,
    "congestion_window_seconds": 30
  }
}
```

需要将冷却彻底关闭时，仅把 `cooldown.enabled` 设为 `false` 即可热生效（无需重启，也无需手动清除已有冷却）；重新开启后恢复按剩余到期时间过滤。

## 安全提示

- `config.json` 以明文保存 `api_key`、`admin_key`、`cookie_import_key` 与代理凭据。`config show`、管理 API 与诊断输出会脱敏，但文件本身应按凭据保护。
- Cookie 保存在权限受限的 SQLite 数据库 `data/state.sqlite3` 中，没有应用层加密。备份 `data/` 时同样应视为凭据。
- 请求记录、累计用量、价格缓存和已保存的模型清单单独保存在 `data/usage.sqlite3`，不含 Cookie 或请求正文。`state.sqlite3` 保持旧版本可以读取的结构，因此可以回退到旧版本；删除 `usage.sqlite3` 只会清空这些统计与缓存，下次启动重新创建。曾在 `state.sqlite3` 中保存过请求记录的数据库（版本 2、3），首次启动时会把这些数据移入 `usage.sqlite3` 并恢复为版本 1。
