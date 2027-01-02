# 故障排查

出错时，HTTP 响应和命令行输出都包含一个 `reason` 字段（例如 `queue_full`），下表按 `reason` 和现象整理常见问题。更多上下文可在以下位置查看：

- 前台运行（`serve`）：终端输出。
- 后台运行（`start`）：`data/service.log`。
- WebUI 的“日志”和“诊断”页，或管理 API 的 `/logs`、`/diagnostics`。
- `ais2api doctor`：检查本地前提与路径。

日志不会记录正文、Cookie、API Key 或签名，可以放心查看；分享前仍建议检查一遍。

## 启动与安装

### 端口无法监听

`start` 超时或 `serve` 立即退出，日志中有监听错误。

- Windows 上 `os_error=10013` 通常表示端口落在系统保留范围内。用以下命令查看保留范围：

  ```text
  netsh interface ipv4 show excludedportrange protocol=tcp
  ```

  保留范围可能动态变化。在 `config.json` 中把 `port` 改为可用端口，或使用 `--port PORT`，然后重启。
- 端口被其他程序占用时同样处理。服务不会自动更换端口。
- 监听失败发生在浏览器登录之前，与导入的 Cookie 无关。

### `already_running`

服务已经在运行，而当前命令需要独占数据目录（如 `setup`、`browser update`）。先执行 `ais2api stop`。

### `not_running`、`operation_pending`

- `not_running`：`config reload`、`accounts probe` 等命令需要服务正在运行，请先启动服务；同时确认使用了与服务相同的 `--config` / `--data-dir`。
- `operation_pending`：模型发现或账号探测超过 120 秒仍未完成。用输出中的 ID 执行 `ais2api operations status ID` 继续查询。

### 程序目录不可写

程序不会改写到 AppData 或 HOME。请把程序放在当前用户可写的目录，或用 `--config` / `--data-dir` 指定其他位置。

### Linux `setup` 失败

- `setup --yes` 需要可用的 sudo（交互终端或已认证会话）。
- 只支持 Ubuntu 24.04 与 Debian 13；其他发行版或版本会被拒绝（`unsupported_distribution`），而不是猜测包名。
- WSL 2 中请把源码、程序和数据放在 Linux 文件系统内（如 `~/ais2api`），不要放在 `/mnt/c`。
- 安装 Camoufox 时返回 `system_confirmation_required`：错误信息列出了缺少的系统包，确认后加 `--yes` 重新运行。
- `camoufox_layout_changed`：锁定的 Camoufox 版本的字体或 fontconfig 布局与本程序的解压规则不符，需要升级 ais2api。

### Linux 上 Camoufox 无法启动

- `display_unavailable`：
  - `headless=true` 时，表示找不到 Xvfb，或 Xvfb 没能启动。运行 `setup --yes` 安装 `xvfb`，Xvfb 的输出会记在 `logs/camoufox-*.log` 中。
  - `headless=false` 时，表示没有可用的桌面显示（`DISPLAY` 或 `WAYLAND_DISPLAY`）。在无桌面的机器上改回 `headless=true`。Termux 上要先启动 Termux:X11 并设置 `DISPLAY`。
- Termux 上返回 `browser_not_configured`，提示 `ais2api-browser` 容器不存在：运行 `setup --yes`，它会创建容器并安装 Camoufox 需要的包。
- `unknown_container`：已有名为 `ais2api-browser` 的容器，但不是 `setup` 创建的。先用 `proot-distro rename` 改名保留它，或确认不再需要后删除，再运行 `setup --yes`。
- 容器里浏览器启动后很快崩溃：多半是共享内存不足，给容器加上 `--shm-size=1g`。

### Windows 中文显示乱码

使用 `start.cmd` 启动，它会把控制台临时切换为 UTF-8。手动运行时可先执行 `chcp 65001`，或设置 `AIS2API_CONSOLE_FORMAT=json` 输出纯 JSON。

## 鉴权

| reason | 原因与处理 |
|---|---|
| `authentication`（401） | API Key 错误，或 `api_key` 为空且没有托管密钥。检查客户端填写的 Key 和 `config.json`；修改配置后需 `config reload`。 |
| `admin_authentication`（401） | 管理密码错误。 |
| `admin_disabled`（403） | `admin_key` 为空，HTTP 管理已关闭。在 `config.json` 设置后重启或 `config reload`。 |
| `admin_password_change_required`（403） | 仍在使用默认密码 `admin`。登录 WebUI 按提示修改，或调用 `POST /api/admin/v1/auth/password`。 |
| `admin_default_password_remote`（403） | 默认密码只能从本机或局域网使用。先在本机登录修改，或直接在 `config.json` 设置强 `admin_key`。 |
| `admin_origin`（403） | 跨域访问管理 API 的来源未列入 `admin_origins`。 |
| `cookie_import_disabled` / `cookie_import_authentication` | 未设置 `cookie_import_key`，或脚本中填写的导入密钥不一致。 |

## 账号与 Cookie

| reason | 原因与处理 |
|---|---|
| `no_account` / `no_available_account`（503） | 没有导入账号，或所有账号都处于冷却、禁用或过期状态。若全部合格账号仅因临时冷却（`rate_limit_model`、`rate_limit_minute`、`permission_temporary`）不可用，服务默认每 `cooldown.probe_interval_seconds`（20 秒）自动放行最早到期的 1 个账号尝试自愈；其余情况可在 WebUI“账号”页查看原因并清除冷却、调整 `cooldown` 配置或重新导入。 |
| `tier_insufficient`（403） | 所有可用账号的订阅等级按额度表都不能使用该模型（例如只有免费号时请求 Pro 专属模型）。换用其他模型、导入更高等级的账号，或在 `tier_quotas` 中覆盖额度表，见 [订阅等级与每日额度](quotas.md)。账号刚升级订阅时，本地仍记着旧等级，而等级不够的账号不会被选中、也就不会自动刷新：先在 WebUI 账号页对它执行一次“探测登录状态”（或 `ais2api accounts probe ID`）刷新等级；用它请求其他模型也会刷新。重置账号不会清除等级。 |
| `session_expired`（401） | Cookie 已失效，页面跳转到登录页。在浏览器重新登录 AI Studio 后重新导入。 |
| `missing_cookies`（401） | 账号没有可用 Cookie。重新导入。 |
| `identity_mismatch`（401） | Cookie 对应的 Google 账号与记录不一致，账号会按 `cooldown.auth_seconds`（默认 5 分钟）进入 `auth` 冷却。检查是否导错账号或账号索引（`authuser`）。 |
| `cookie_not_authenticated`（400） | 导入的 Cookie 未登录。确认在已登录的 AI Studio 页面导出。 |
| `identity_unverified`（409） | 页面上无法确认唯一的 Google 身份（例如同时出现多个账号），或与填写的期望邮箱不符。检查账号索引和期望邮箱。 |
| `region_blocked` / `cookie_region_blocked`（403） | AI Studio 在当前出口地区不可用。Camoufox（通过 `bridge.js` 被动观察 `GetLoggingContext` 的 gRPC Code 7 与 `available-regions` 页面跳转）与 SpiderMonkey 双后端均会识别并立即销毁当前上下文；Cookie 导入阶段映射为 `cookie_region_blocked`。请在 `proxy` 或 `proxy_pool` 中改用可用地区的代理。 |
| `account_unsupported` / `cookie_account_unsupported`（403） | 上游 `GetLoggingContext` 返回 gRPC Code 7（`Account not supported`），表示当前 Google 账号不受 AI Studio 支持（常见于受限组织/教育账号或未开放权限的账号）。Camoufox 与 SpiderMonkey 双后端均会抛出 `403 account_unsupported` 并销毁上下文；Cookie 导入阶段映射为 `cookie_account_unsupported`。请更换支持 AI Studio 的账号。 |
| `invalid_proxy_id`（400） | 修改账号固定出口代理（`PATCH /api/admin/v1/accounts/{id}` 或 ACP `domain.accounts.update`）时传入了非法或不存在的 `proxy_id`。仅接受 `""` / `null`（取消固定）、`"direct"`、`"global"`，或已在 `proxy_pool.proxies` 中配置的节点 `id`（1–64 个 `[A-Za-z0-9._-]` 字符）。 |
| `terms_required`（409） | AI Studio 要求该账号同意条款。“欢迎使用 AI Studio”对话框会自动继续，不会报这个错误；其他条款对话框 ais2api 不会代为同意。服务先重建一次会话；对话框仍在时整个账号冷却 1 小时，账号页显示“需同意条款”。用该账号在普通浏览器中登录 AI Studio 并同意，然后清除冷却（`accounts reset`）。 |
| `cookie_terms_required`（409） | 导入时页面出现了欢迎对话框以外的条款对话框。先在普通浏览器中同意，再重新导入。 |

账号进入冷却的常见原因：

- **配额**（429）：按模型冷却。分钟级限额默认 60 秒（`cooldown.rate_limit_minute_seconds`）；模糊模型级限额（`rate_limit_model`）使用轻量阶梯 `20 / 40 / 80` 秒（基数 `cooldown.rate_limit_model_seconds`），与每日计数隔离且单次成功即清零；仅每日额度 429（`rate_limit_day`）使用 `60 / 60 / 300 / 300 / 600` 秒阶梯（基数 `cooldown.rate_limit_day_seconds`，太平洋时间午夜重置；本地估算也已用完且开启 `cooldown.daily_reset_cooldown_enabled` 时直冷至零点）。默认采纳上游 HTTP `Retry-After` 与 RPC `RetryInfo.retryDelay`（`cooldown.respect_retry_after`），短提示可把分钟/模型冷却缩短至最低 5 秒。若在 `cooldown.congestion_window_seconds`（默认 30 秒）滑窗内检测到 503/429 混出或多账号模糊 429 拥塞，服务会自动跳过或撤销待定模糊冷却并停止连坐切号（日志可见 `upstream_congestion`）。
- **权限**（403）：会先在原账号上重建页面会话重试一次（`auto` 账号且另一后端就绪时会临时切换后端 6 小时再试），仍失败才按 `cooldown.permission_seconds`（默认 5 分钟）冷却该模型。
- **鉴权**（401 或身份未确认）：先重建会话重试，仍失败则整个账号按 `cooldown.auth_seconds`（默认 5 分钟）进入 `auth` 冷却；所有账号都处于鉴权冷却时，会放行一个账号尝试一次以便自动恢复。
- **条款**（`terms_required`）：欢迎对话框自动继续，不触发冷却。其他条款对话框先重建会话重试，仍出现则整个账号冷却 1 小时，不会被探针放行；同意条款后手动清除。
- **全员临时冷却自愈与自定义策略**：所有合格账号仅因临时冷却（`rate_limit_model`、`rate_limit_minute`、`permission_temporary`）不可用时，每隔 `cooldown.probe_interval_seconds`（默认 20 秒）会自动放行最早到期的 1 个账号尝试恢复（日志记录 `cooldown_probe`），绝不绕过 `rate_limit_day`、`terms_required`、`expired` 或 `disabled`。如需临时关闭全部冷却或调整各类秒数，可在 WebUI / 客户端配置页或 `config.json` 中热修改 `cooldown.*`（无需重启，见 [配置参考](configuration.md#账号冷却-cooldown)）。

导入新凭据不会清除已有的配额冷却。详细的重试规则见 [浏览器网关](browser.md#失败重试与冷却)。

## 生成请求

| reason | 原因与处理 |
|---|---|
| `queue_full`（429） | 排队请求超过 `limits.queue_size`（默认 8）。同一时间只处理一个生成请求，请降低并发或调大队列。 |
| `queue_timeout`（504） | 排队超过 `limits.queue_seconds`（默认 30 秒）。 |
| `upstream_capacity`（503） | 上游返回明确容量/过载信号（如 `MODEL_CAPACITY_EXHAUSTED`、`high demand`、`overloaded`、`no capacity` 等，包括以 HTTP 429 / gRPC Code 8 形式返回的情况）。服务会在原账号按带 ±20% 抖动的指数退避（`1s / 2s / 4s / 8s`，或按 `Retry-After` / `RetryInfo` 钳位至 `0.5–15s`）重试且**不冷却账号**；耗尽尝试后对外返回 `503 upstream_capacity`。可在日志中查看 `upstream_retry`、`upstream_congestion` 与 `account_failure` 的 `upstream_status` / `rpc_code` / `quota_scope` / `cooldown_seconds` 辅助判断。 |
| `upstream_timeout`（504） | 等待上游 `GenerateContent` 返回响应头超过 `limits.response_header_seconds`（默认 120 秒，对 SpiderMonkey 与 Camoufox 均生效）。按上游 5xx 处理，无输出前会在原账号重试且不冷却；慢代理或长思考首字延迟高时可调大 `limits.response_header_seconds`（支持热更新，保存后立即生效）。 |
| `generation_timeout` / `stream_idle_timeout`（504） | 收到上游响应头后，非流式总时长超过 `limits.generation_seconds`（默认 240 秒，不受 `stream_idle_seconds` 截断），或流式两次收到数据间隔超过 `limits.stream_idle_seconds`（默认 240 秒）。可调大对应配置（需重启）；长生成建议改用流式接口。 |
| `invalid_argument`（400） | 请求包含不支持或冲突的参数。错误信息会指出字段名；可开启 [忽略不支持的参数](clients.md#兼容开关忽略不支持的参数)。 |
| `model_not_found`（404） | 模型 id 不存在。以 `/v1/models` 返回为准。 |
| `request_limit` / `media_limit` / `object_limit`（413） | 请求体、媒体或响应超出 `limits` 中的限额。 |
| `browser_incompatible`（502） | AI Studio 页面结构变化，桥接脚本无法适配。服务会自动重启浏览器重试一次；持续出现说明需要更新程序。 |
| `browser_disconnected` / `browser_timeout` | 浏览器崩溃或无响应。服务会自动重启浏览器重试一次。 |
| `proxy_auth_unsupported`（503） | 配置了带用户名密码的代理，但未开启 `browser_proxy_relay`（或代理池节点未开启 `relay`）。见 [配置参考](configuration.md#使用带账号密码的代理) 与 [代理池](configuration.md#代理池-proxy_pool)。 |
| `proxy_failed`（502） | 代理连接失败。诊断中的 `proxy.relayError` 会给出转发代理的具体原因（不含凭据）；代理池节点会自动累计被动失败计数并按阈值更新健康状态。不会让账号进入冷却。 |
| `proxy_pool_exhausted`（503） | `proxy_pool.enabled` 开启时，所有合格账号绑定的代理池节点均不可用（`unhealthy`、`disabled` 或已移除），且当前策略下没有可替代的健康节点（默认 `strict` 策略绝不静默切 IP；`sticky_failover` 仅在池中已无任何其他健康节点时触发）。**不会让账号进入冷却**。请在 WebUI/客户端或 `GET /api/admin/v1/proxies` 检查节点状态，修复节点、手动触发健康检查、等待 `recovery_seconds` 自动恢复，或按需调整账号绑定与 `failover_policy`。 |
| `proxy_check_in_progress`（429） | 已有一次全池按需健康检查（`POST /api/admin/v1/proxies/check` 或 ACP `domain.proxies.check`）正在运行，并发触发的全池检查被拒绝。请等待当前检查结束，或传入 `{"proxy_id": "<id>"}` 单独探测指定节点。 |
| `network_failed`（502） | 无法连接 Google。检查网络或代理；会按临时错误在原账号重试，不会冷却账号。 |
| `empty_upstream` / `incomplete_upstream` / `upstream_no_content`（502） | 上游返回空内容或数据不完整（含仅返回未拦截的 `promptFeedback` 且缺少候选终态 `finishReason` 的情况；已知结束码覆盖 `18` `MISSING_THOUGHT_SIGNATURE`、`19` `MALFORMED_RESPONSE`，未知正整数结束码会兜底映射为 `OTHER` 并记入 `upstream_fields_ignored`）。服务会在原账号短暂等待后重试；已经输出给客户端的内容不会重新生成。 |
| `content_filter`（请求历史 `failed`，HTTP 200 终态） | 上游触发候选级或输入级（`promptFeedback.blockReason`）内容拦截。各协议以 HTTP 200 返回结构化过滤终态（Gemini 返回 `promptFeedback` / `finishReason`，无候选时不含 `candidates`；Chat 返回 `finish_reason: "content_filter"`；Responses 返回 `incomplete` / `response.incomplete` 且 `reason: "content_filter"`；Anthropic 返回 `stop_reason: "refusal"`），请求历史记为 `failed`、`error: "content_filter"`，**不触发重试也不冷却账号**。详见 [输入反馈与内容拦截](protocol.md#prompt-feedback)。 |
| `cancelled`（499） | 客户端断开连接，生成已取消。 |

## 客户端相关

- **Cherry Studio 提示 schema 不支持**：确认使用最新版本；strict schema 默认被拒绝，可关闭客户端的 strict 选项或开启“忽略不支持的参数”。
- **SillyTavern 404**：反向代理地址填 `http://HOST:18451` 或 `http://HOST:18451/v1beta`，不要填 `/v1`。
- **手机连不上**：确认 `bind` 不是 `127.0.0.1`、防火墙放行端口，且客户端使用的是电脑的局域网地址。
- **thinkingBudget 无效**：该参数被接受但不生效（Gemini 4 上的 `0` 映射为 `LOW`），请改用 `thinkingLevel`。
- **Gemini 4 长回答被截断**：AI Studio 上游每轮最多输出 32,768 token（含思考）。未指定 `maxOutputTokens`（或 `max_tokens` / `max_output_tokens`）时总预算为 32768，到达上限以 `MAX_TOKENS`（OpenAI 为 `length`）结束；需要更长输出时明确设置更大的总预算，网关会在同一次请求内自动续接（见 [协议说明](protocol.md#总输出预算与自动续接)）。非流式长生成可能超过 `limits.generation_seconds`，建议改用流式接口。日志 `output_budget_exceeded` 表示上游报告的输出略超总预算，回答本身已正常结束。
- **原生 Gemini 接口看不到思考**：与官方一致，需要在 `generationConfig.thinkingConfig` 中设置 `includeThoughts: true`，或在 `model_defaults` 中为该模型配置。
- **搜索没有返回来源**：目前不解析搜索来源元数据，这是已知限制。
- **经过反向代理的非流式请求被断开**：Nginx（`proxy_read_timeout` 默认 60 秒）、Cloudflare 等会切断长时间没有数据的响应。开启 [`nonstream_keepalive_seconds`](protocol.md#非流式保活)（推荐 10），或改用流式接口。开启后，等待超过设定秒数才出现的错误会放在 200 响应的正文里。
- **Claude Code 报 `queue_timeout` 或很慢**：同一时间只处理一个生成请求，子代理并行时会排队。调大 `limits.queue_seconds` 和 `limits.queue_size`，并设置 `CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC=1`，见 [Claude Code](clients.md#claude-code)。
- **Claude Code 的 WebSearch 报 400**：WebSearch 依赖 Anthropic 服务端执行的工具，ais2api 不支持。

## 仍无法解决

使用跨平台客户端时，在「诊断」页点击**导出诊断包**（见[客户端说明](client.md#诊断包)）。诊断包是一个 zip，包含网关的安全报告、客户端自己的事件记录和崩溃报告，以及可选的日志片段；网关没有运行或连不上时也能导出，“复制摘要”可以直接贴进 Issue。

不用客户端时，在 WebUI“诊断”页点击“导出报告”（或运行 `ais2api diagnostics`、调用 `POST /api/admin/v1/diagnostics/export`），把这份安全报告附在 Issue 中。报告只含白名单字段，不含 Cookie、邮箱、账号 ID、请求内容和本机路径；“按后端统计”可以看出 403、跳转登录页和冷却集中在哪个浏览器后端。需要附上 `data/service.log` 的片段时，提交前请自行检查其中没有 Cookie、密钥或个人信息。
