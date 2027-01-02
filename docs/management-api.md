# 管理 API v1

管理 API 的基础地址为 `http://127.0.0.1:18451/api/admin/v1`，机器可读合同见 [management.openapi.json](../schemas/management.openapi.json)。启用 WebUI 的构建在根路径 `/` 提供的 [网页控制台](webui.md) 使用的就是这套接口；同源访问无需配置 `admin_origins`。

管理 API 操作的是真实的本地服务状态。就绪状态、账号探测和诊断信息都不能证明上游生成已经成功。

## 鉴权

每个请求（包括日志流）都要携带 `Authorization: Bearer <admin_key>`。生成用的 API Key 与托管密钥都不能访问管理 API；密钥也不接受通过 URL 查询参数传递。

### 默认密码

新创建的配置（执行 `init`，或首次启动时没有配置文件）使用默认管理密码 `admin`，并受以下限制：

- 只接受来自回环、RFC 1918 私有地址、链路本地和 IPv6 ULA 的直连请求，且 `Host` 必须为 `localhost`、上述本地字面 IP 或显式非通配符监听地址（携带 `X-Forwarded-For`、`Forwarded`、`X-Real-IP` 的转发请求也会被拒绝）；其他来源返回 `403 admin_default_password_remote`。
- 除 `GET /auth/check` 与 `POST /auth/password` 外，所有路由都返回 `403 admin_password_change_required`。`GET /auth/check` 会返回 `password_change_required`。

使用 `POST /auth/password` 提交 `{"password": "..."}` 修改密码：新密码为 8–4096 个可见 ASCII 字符，不能是 `admin`，也不能与当前值相同（否则返回 `400 admin_password_invalid`）。修改立即生效并写入 `config.json`，旧密码立刻失效；即使存在待重启的配置也一样。

其他说明：

- 已有的配置文件保留其中的 `admin_key`；也可以直接在 `config.json` 中设置。`admin_key` 为空表示关闭 HTTP 管理。
- 配置 PATCH 不能把 `admin_key` 设为 `admin`。
- 同一主机上的反向代理会让所有客户端看起来都来自本机。通过反向代理暴露服务前，务必先修改默认密码。
- Docker 镜像首次启动时生成随机密码，不使用 `admin`，见 [Docker 部署](docker.md#管理密码)。
- 配置与诊断输出会隐藏密钥；账号信息不包含 Cookie 和浏览器存储凭据。

### 跨域访问

`admin_origins` 是允许跨源访问的精确 HTTP(S) 来源数组，例如 `http://localhost:5173`。默认为空，此时只允许同源请求（含公网 IP、域名或 HTTP(S) 同源反向代理下的内置控制台访问），且仅对 `admin_origins` 中列出的跨源来源下发 `Access-Control-Allow-Origin`。来源不能包含路径、查询、片段、凭据或通配符。CORS 预检支持 `Authorization`、`Content-Type` 与 `Last-Event-ID`。来源检查是 Bearer 鉴权之外的附加限制。

```sh
export AIS2API_ADMIN_KEY='your-admin-key'
curl -H "Authorization: Bearer $AIS2API_ADMIN_KEY" \
  http://127.0.0.1:18451/api/admin/v1/auth/check
curl -X PATCH -H "Authorization: Bearer $AIS2API_ADMIN_KEY" \
  -H 'Content-Type: application/json' -d '{"limits":{"queue_size":12}}' \
  http://127.0.0.1:18451/api/admin/v1/config
```

## 路由

以下路径相对于基础地址。修改类请求的 JSON 正文必须是对象。需要使用浏览器的操作可能返回 HTTP 202 和 `operation_id`，通过 `GET /operations/{id}` 轮询完成或失败。

### 服务与认证

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/auth/check` | 验证密码，返回 `password_change_required` |
| POST | `/auth/password` | 修改管理密码，正文 `{"password": "..."}`，立即生效 |
| GET | `/version`、`/capabilities` | 版本与能力 |
| GET | `/status` | 服务状态、队列、正在生成的账号、`logging_healthy`、`pending_logs`、`debug_logging_active`、`debug_logging_remaining_seconds`、`deprecations`（当前版本为空数组） |
| POST | `/service/stop` | 停止本地服务，返回 202 |

### 账号

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/accounts` | 不含凭据的账号摘要（含 `backend`、`effective_backend`、`backend_switched_until`、订阅等级与今日额度，以及 4 个只读出口代理字段 `proxy_id`、`proxy_pinned`、`effective_proxy_id`、`proxy_status`） |
| GET | `/accounts/active` | 首选账号与 `active_generation_account_id`（首选账号不等于正在生成的账号），以及完整账号列表 |
| POST | `/accounts/import` | 导入账号，正文 `{"input": ..., "name": "可选"}`；返回的 `accounts` 同样包含 4 个只读出口代理字段 |
| POST | `/accounts/probe-import` | 先验证再保存，使用 [Cookie 导入](userscript.md) 的输入格式 |
| PATCH | `/accounts/{id}` | 修改 `name`（字符串）、`disabled`（布尔）和/或 `proxy_id`（`""` 或 `null` 取消固定、`"direct"`、`"global"`，或已配置的代理池节点 `id`；非法值返回 `400 invalid_proxy_id`） |
| DELETE | `/accounts/{id}` | 删除账号 |
| POST | `/accounts/{id}/activate` | 设为首选账号 |
| POST | `/accounts/{id}/reset` | 重置失败/禁用状态（同时清除临时后端切换） |
| POST | `/accounts/probe`、`/accounts/{id}/probe`、`/accounts/{id}/detect-email` | 探测全部或单个账号；检测邮箱使用同一个浏览器探测 |
| GET | `/accounts/{id}/fingerprint` | 永久指纹：`seed`、`platform`、保存的 `timezone`/`locale`（为空表示跟随本机）、`effective_*` 与 `host_*`；浏览器后端 `backend`、实际使用的 `effective_backend`、临时后端切换截止时间 `backend_switched_until`（未处于切换期时省略）、身份类型 `identity`（`firefox`）与 `firefox_identity_saved` |
| PATCH | `/accounts/{id}/fingerprint` | 覆盖 `timezone`（IANA）和/或 `locale`（BCP 47），`null` 或 `""` 恢复为本机默认；或修改 `backend`（见下文）；下次使用该账号时生效 |
| POST | `/accounts/{id}/fingerprint/regenerate` | 分配新种子，Google 会把该账号视为新设备 |

### 轮换与模型

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/rotation` | 轮换与首选状态 |
| POST | `/rotation/next` | 切换到下一个账号（不代表浏览器已就绪） |
| POST | `/rotation/clear-cooldown` | 清除冷却；必填 `id`，可选精确匹配的 `model` |
| GET | `/models` | 读取本地保存的模型信息，不启动浏览器 |
| POST | `/models/refresh` | 通过浏览器重新发现，成功后整份保存 |

`GET /models` 返回 `models`、`source`（`saved`、`configured` 或 `none`）、`account_id`（账号不存在时为 `null`）以及 `saved_at`（Unix 秒，未保存时为 `null`）。模型对象中的 `source` 同样标明 `saved` 或 `configured`。

读取返回现存账号中最近一次成功保存的清单，切换、轮换账号或账号过期、冷却都不会改变它，直到下次刷新成功。清单仍按账号分别保存，`account_id` 标明来源账号。没有任何保存结果时才使用 `configured_models`。OpenAI/Gemini 客户端的模型列表和详情也读取这份本地清单。导入账号（手动导入或 Cookie 导入）成功后，若该批次中有尚无清单的账号，会为其中第一个排队执行一次后台发现（会启动浏览器）；队列已满等情况只记录日志，不影响导入结果。

刷新按当前账号、首选账号、首个账号的顺序选择可用账号，跳过已禁用、已过期或整体冷却中的账号，并强制重新访问上游，继续返回 HTTP 202，通过操作接口轮询。只有校验及数据库保存均成功时，操作才标为 `done`，其 `result` 与模型列表使用相同字段。没有可用账号（`no_available_account`）、发现失败、无有效模型的异常结果以及保存失败均报告操作失败，旧清单与保存时间保持不变。删除账号同时删除该账号的清单。已保存不等于当前调用权限已验证。

### 密钥

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/keys` | 配置密钥与托管密钥的元数据，从不返回密钥原文 |
| POST | `/keys` | 创建托管密钥，正文 `{"name": "frontend"}`；原始密钥只在此时返回一次 |
| PATCH | `/keys/{id}` | 重命名托管密钥，正文 `{"name": "new name"}` |
| DELETE | `/keys/{id}` | 撤销托管密钥 |
| PUT | `/keys/config` | 设置配置文件中的 `api_key`，正文 `{"api_key": "..."}` |
| DELETE | `/keys/config` | 清空配置文件中的 `api_key` |

托管密钥有独立的持久化记录，旧版本数据库中的密钥不会自动成为托管密钥。

`/keys/config` 的两个接口实际是一次配置修改，返回 `ConfigSaved`（`saved`、`applied`、`restart_required`）。存在待重启的配置时，新值只会写入待重启配置：`applied: false` 表示当前进程仍在使用旧密钥，重启后才切换。HTTP 200 本身不能说明已经生效。

`backend` 可取 `auto`、`camoufox`、`spidermonkey`（旧数据库中的 `cloakbrowser` 会在打开时自动迁移为 `auto`）。`spidermonkey` 只有开启 `AIS2API_SPIDERMONKEY` 编译的版本才有；其他版本返回 400 `backend_unavailable`。响应的 `spidermonkey_available` 说明当前版本是否包含它，`GET /version` 的 `backends.spidermonkey` 也是同一个值。`backend` 为 `auto` 时，桌面与服务器默认使用 `camoufox`，Termux 在包含 `spidermonkey` 时默认使用 `spidermonkey`；生成请求在就地重建会话后仍遇到 403 且另一 Firefox 后端已就绪时，会自动把该账号临时切换到另一后端 6 小时（返回 `backend_switched_until` Unix 秒）。手动修改 `backend`、执行 `/accounts/{id}/reset` 或 `/rotation/clear-cooldown` 都会清除临时切换；固定设为 `camoufox` 或 `spidermonkey` 的账号从不自动切换。各后端共用同一 Firefox 身份，彼此之间可以直接切换，种子保持不变（可选的 `confirm_identity_change` 布尔字段仍保留兼容，已无实际作用）。

### 代理池

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/proxies` | 返回代理池配置摘要（`enabled`、`failover_policy`、`health_check_interval_seconds`）与脱敏后的各节点实时健康状态（`ProxyPoolStatus`） |
| POST | `/proxies/check` | 同步执行按需主动健康检查，正文可选 `{}` 或 `{"proxy_id": "<id>"}`（省略或为空串时检测全部已启用节点），返回 HTTP `200` 与最新 `ProxyPoolStatus`；节点不存在返回 `404 proxy_not_found`，已有全池检查运行时并发全池请求返回 `429 proxy_check_in_progress` |

说明：

- `proxies[]` 每项包含只读字段 `id`、`name`、`url_redacted`（凭据已脱敏）、`has_credentials`、`enabled`、`relay`、`status`（`unknown` | `healthy` | `degraded` | `unhealthy` | `disabled`）、`consecutive_failures`、`last_checked_at`（Unix 秒）、`last_success_at`（Unix 秒）、`last_latency_ms`、`unhealthy_until`（Unix 秒）、`last_error`（安全错误码）与 `bound_accounts`（当前绑定该节点的账号数）。
- 账号列表与导入响应（`GET /accounts`、`GET /accounts/active`、`GET /rotation`、`POST /accounts/import` 及 ACP `domain.accounts.list`）均附带 4 个只读字段：
  - `proxy_id`：绑定的代理池节点 `id`（或显式固定的 `"direct"` / `"global"`），未绑定时为空字符串 `""`。
  - `proxy_pinned`：管理员显式固定时为 `true`，自动粘性分配或未绑定时为 `false`。
  - `effective_proxy_id`：当前实际服务该账号的出口目标（`"direct"`、`"global"`、节点 `id`——在 `sticky_failover` 临时切换期间可能不同于 `proxy_id`——或未分配时为 `""`）。
  - `proxy_status`：`direct` | `global` | `unassigned` | `unknown` | `healthy` | `degraded` | `unhealthy` | `disabled` | `missing`。
- `PATCH /accounts/{id}`（及 ACP `domain.accounts.update`）支持单独或合并传入 `proxy_id`：传入 `""` 或 `null` 取消显式固定（恢复自动粘性分配）；传入 `"direct"`、`"global"` 或已在 `proxy_pool.proxies` 中存在的节点 `id` 则显式固定并持久化到 `account_proxies`；格式非法或节点不存在返回 `400 invalid_proxy_id`。
- 对应的 **ACP v2** 方法为 `domain.proxies.status`（无参，等价 `GET /proxies`）与 `domain.proxies.check`（参数可选 `proxy_id`，等价 `POST /proxies/check`）。
- 推理请求在 `proxy_pool.enabled = true` 且所有合格账号对应的池节点均不可用时返回 `503 proxy_pool_exhausted`，**不会冷却账号**。

### 配置、统计与诊断

| 方法 | 路径 | 说明 |
|---|---|---|
| GET | `/config` | 当前生效配置（脱敏）、文件路径与 `restart_required` |
| PATCH | `/config` | 保存部分配置 |
| POST | `/config/validate` | 只校验部分配置，不保存 |
| POST | `/config/reload` | 重新读取配置文件与环境变量；存在需重启的差异时返回 409 |
| GET、DELETE | `/stats` | 读取或重置用量统计 |
| GET | `/usage/summary` | 累计或筛选范围的请求用量与估算费用 |
| GET | `/usage/timeseries` | 按时间分桶的请求用量与估算费用，供趋势图使用 |
| GET | `/usage/requests`、`/usage/requests/{id}` | 分页请求列表与单条详情 |
| GET、POST | `/pricing`、`/pricing/refresh` | 价格来源状态、后台更新参考价格 |
| GET、POST | `/quotas`、`/quotas/refresh` | 每日额度表的来源状态与生效表、后台检查更新 |
| GET、DELETE | `/operations/{id}` | 读取异步操作结果，或处理后释放 |
| GET | `/logs/sources`、`/logs`、`/logs/stream` | 日志来源、历史与实时流，见下文 |
| GET | `/diagnostics` | 管理员查看的完整诊断（隐藏密钥，含本机路径、账号状态、`proxy_pool` 6 字段安全汇总与 `debug_logging` 实时状态） |
| POST | `/diagnostics/export` | 安全诊断报告，只含白名单字段（含 `proxy_pool` 6 字段汇总与 `debug_logging` 实时状态，不含节点地址或凭据），可附在问题反馈中 |
| POST | `/diagnostics/debug-logging` | 开启、延长或立即关闭限时内存调试日志（`DebugLoggingState`），不修改 `config.json`，到期自动恢复 |

`GET /diagnostics`（及 ACP `domain.diagnostics.summary`）与 `POST /diagnostics/export` 均包含 `proxy_pool` 安全摘要对象（仅含 6 个统计与策略字段：`enabled`、`failover_policy`、`count`、`enabled_count`、`healthy_count`、`unhealthy_count`，绝不包含代理主机名、端口、URL 或凭据）以及 `debug_logging` 实时状态快照（`DebugLoggingState`）。

### 限时调试日志 `POST /diagnostics/debug-logging`

用于在排查故障时临时将服务内存中的日志级别提升为 `debug`、并将 HTTP 审计范围提升为 `all`，**绝不写入 `config.json`**；到期或进程重启后自动回落到配置的 `logging.level` 与 `logging.http_audit`，开启期间所有脱敏规则保持不变（绝不记录请求体、Cookie 或密钥）。

- 请求体（`DebugLoggingRequest`）：
  - 开启/延长：`{"enabled": true, "duration_minutes": 10}`（`duration_minutes` 允许 `1..60`，常用预设 5 / 10 / 30；或使用 `duration_seconds` `60..3600`，两者互斥，省略时长时默认 10 分钟）。
  - 立即关闭：`{"enabled": false}`（关闭时禁止传入 `duration_minutes` 或 `duration_seconds`，否则返回 `400 invalid_request`）。
- 响应体（`DebugLoggingState`，9 字段）：`active`、`started_at_ms`、`expires_at_ms`、`duration_seconds`、`remaining_seconds`、`effective_level`、`configured_level`、`effective_http_audit`、`configured_http_audit`。
- **ACP v2 对应接口与实时推送**：
  - RPC `domain.diagnostics.debug_logging`：传空对象 `{}` 为只读查询，返回当前 `DebugLoggingState`；传 `enabled`（及可选时长）开启、延长或关闭。
  - 推送事件主题 `diagnostics.debug_logging.changed`：载荷包含全部 9 个 `DebugLoggingState` 字段及 `reason`（`"manual"` | `"expired"`），用于跨端实时同步倒计时与到期自动关闭。
  - `GET /status`（及 ACP `domain.status`）同步暴露轻量字段 `debug_logging_active`（布尔）与 `debug_logging_remaining_seconds`（整数秒）。

`GET /diagnostics` 的 `events` 是按后端统计的排查计数：`backends.<后端>.<事件>` 给出 `total`、`last_7_days`、`today`（按 UTC 日期）和 `last_at`，`since` 是上次重置统计的时间（Unix 秒）。后端为 `camoufox`、`spidermonkey`，或自定义后端的 `custom`；事件有 `permission_denied`（403，包括随后被救回的）、`login_redirect`、`auth_cooldown`、`permission_cooldown`、`login_expired`、`terms_required`、`session_rebuild`、`browser_restart` 与 `backend_switch`（自动后端 6 小时切换）。`DELETE /stats` 会一并清零。

`POST /diagnostics/export` 返回 `report: "ais2api-diagnostics"` 的安全报告，它不是在完整诊断上做脱敏，而是只复制白名单内的字段：版本、平台、服务状态、运行时版本与来源（含 `spidermonkey` 就绪状态）、浏览器适配状态、配置开关（代理只给协议）、按后端统计、账号（按顺序编号为 `account-N`，只有后端、当前生效后端、临时切换截止时间、状态和冷却）、最近 50 条故障、拥塞与后端切换事件（`recent`，含 `generation_attempt_failed` 与 `upstream_congestion`）、最近 300 条事件的时间线（`timeline`，含安全数值/枚举字段如 `backend`、`ttft_ms`、token 计数、`phase`、`network_detail`、`route` 模板与白名单后端事件）以及日志来源类型、大小与最后写入时间。报告不含 Cookie、邮箱、账号 ID、请求 ID、请求内容、本机路径、代理地址、URL 查询串、模型别名、User-Agent 和 GPU 字符串。

`timeline` 按时间先后排列，每条有 `timestamp` 和 `event`，其余字段按事件逐类列入白名单：错误码、状态码、后端、尝试次数、耗时、字节数和开关。请求 ID 按报告内首次出现的顺序换成 `r1`、`r2`…，同一请求的尝试、故障和结果仍能对上，`recent` 里的同一请求用同一个编号。参数名、线上字段位置这类列表只给个数，异常消息与上游原始错误文本从不复制；不在白名单里的事件只保留名称和时间。冷却与上游重试相关安全事件与字段包括：

- `account_failure`：除原有字段外，包含 `upstream_status`、`rpc_code`、`quota_scope`、`retry_after`、`cooldown_seconds`、`daily_exhausted_estimate` 与 `cooldown_disabled`。
- `upstream_retry`：`code`、`upstream_status`、`rpc_code`、`quota_scope`、`retry_after`、`delay_ms`、`congestion`。
- `upstream_congestion`：`reason`（`mixed_503_429` 或 `multi_account_429`）、`code`、`reverted_accounts`、`window_seconds`（同时记入 `recent`）。
- `cooldown_probe`：`kind`（放行探针对应的冷却类型）。
- `proxy_health_changed`：代理池节点健康状态迁移；导出时间线白名单仅保留 `from`、`to`、`code` 与 `consecutive_failures`（省略 `proxy_id` 与地址；本地 `management.log` 中额外记录 `proxy_id`）。
- `debug_logging_changed`：限时调试日志开启、关闭或到期恢复；导出时间线白名单仅保留 `active`、`duration_seconds` 与 `reason`（`manual` | `expired`）。

报告 `format` 为 2。

`continuation_retry_enabled` 默认开启；`limits.max_continuation_retries` 默认 1、允许 1–16，整条回答共享额外补试次数。两项可通过配置 PATCH 保存并从下一次生成生效；当前回答保持开始时的设置。关闭开关仍保留次数，不关闭正常续接；其余保存和待重启规则相同。补试条件见[协议合同](protocol.md#总输出预算与自动续接)。

## 请求记录与估算费用

详情的 `attempts[].kind` 区分 `initial`（首轮）、`retry`（无输出失败后的普通重试）、`continuation`（同一回答自动续接）与 `continuation_retry`（原续轮失败后的一次补试）。列表的 `attempt_count` 统计执行尝试数，续接与补试都不会新增客户端请求数。准备阶段失败也可能形成尝试记录，该数字不保证等于 Google 实际收到的请求数。旧记录可以缺少 `kind`，界面保留“尝试”的旧显示，不把旧数据猜测为续接。此扩展保存在既有 JSON 记录中，不改变 SQLite schema 版本。

可选的 `initial_prompt_tokens` 为最初生成轮次的最终输入快照；发生普通失败重试时使用随后初始轮的快照，自动续接及续接补试均不覆盖它。旧记录或缺少用量时可以不返回。`usage` 是各次执行累计消费，包含续接中再次处理的上下文，不表示原始输入长度。每次使用该次输入量选取价格阶梯，再把金额相加；完整结束且用量可确认的首轮仍可计价，即使随后的续接失败。客户端可在详情中查看各次执行的结束原因与已知费用。

允许补试时，失败尝试先记录原错误并结束，实际开始补试执行后才新增 `continuation_retry`；等待期间取消不会生成一条未执行的补试记录。恢复成功的请求可以是 `succeeded`，同时保留中间的 `permission_denied` 和未完整计价状态：没有回报用量的失败尝试不能视为免费。补试的允许条件见[协议合同](protocol.md#总输出预算与自动续接)。

上述路径沿用管理 Bearer 鉴权。请求时间戳使用 Unix **毫秒**，价表的 `fetched_at` / `attempted_at` 使用 Unix **秒**。金额 `amount_nano` 为整数纳美元，单价 `*_pico` / `rate_pico` 为整数皮美元/token；`null` 表示未知，不能当作免费。

列表支持 `from`（包含）、`to`（不包含）、实际 `model`、最终执行 `account`、`status`、完整 `id`。`account=:unassigned` 只匹配未分配账号的请求。`limit` 为 1–100，默认 100。首次返回 `snapshot` 和 `next_cursor`，后续传同一 `snapshot` 及 `before=next_cursor`，按进入服务的序号倒序读取；新插入请求不会挤动后续页。已执行完的记录不可变，活动记录的状态仍会更新；到期清理可以移除旧记录。`total` 为该边界内全部匹配条数，`next_cursor=null` 表示没有下一页。

请求状态为 `queued`、`running`、`finishing`、`succeeded`、`failed`、`cancelled`、`interrupted`。详情返回 `attempts` 和允许保存的 `settings`，列表仅返回 `attempt_count`。`http_status` 与 `generation_completed`、`delivery_completed` 分列，流式错误即使已发送 HTTP 200 也会标为失败或取消。`finish_reason` 保存最终上游结束原因；内容拦截（包括候选级结束原因以及输入级 `promptFeedback.blockReason`，如 `PROHIBITED_CONTENT`、`SAFETY`、`BLOCKLIST`、`IMAGE_SAFETY`、`OTHER`）均记录为 `failed`、`error=content_filter`，不会触发重试或冷却账号，生成未正常完成但传输仍可完成，已收到的正文继续按原接口协议返回。尝试的 `completed` 表示收到上游终态，不等同生成成功。详情不存在或已过期返回 `404 request_not_found`。

`GET /stats` 等价于无参数的累计汇总。`GET /usage/summary` 无参数默认 `scope=lifetime`，有筛选参数默认 `scope=filtered`；可显式指定。累计支持模型和账号筛选，读取留存清理后仍保有的累计；按日期、状态或编号查询使用 filtered，统计所有匹配的已结束明细，不接受分页参数。两种汇总的账号筛选都按分组归属：请求数属于最终执行账号，用量和费用属于实际消耗账号，因此账号可能有消耗却没有最终归属请求。请求列表的账号筛选仍按最终执行账号。返回 `records`、`totals`、`since`、`detail_since` 和 `legacy_records`：后者为功能启用前的原统计，不含可还原的逐请求时间或费用。查询早于 `detail_since` 时只覆盖仍可查询的部分。

`GET /usage/timeseries` 把同样的筛选汇总按请求进入时间分桶。`from`、`to` 必填，跨度不超过 367 天；`bucket_seconds` 为 900、1800 或 3600，默认 3600；只支持 `model` 和 `account` 筛选，账号归属与上面的汇总相同，其他参数返回 `400 invalid_request_query`。桶从 Unix 纪元（UTC）起按桶宽对齐，`start` 为桶起点（毫秒），只返回有记录的桶，按时间升序；同时返回 `bucket_seconds`、`from`、`to`、`since` 和 `detail_since`。数据只来自仍可查询的明细，早于 `detail_since` 的部分没有桶。按本地时间作图时，范围内各时刻的 UTC 偏移都是整小时就用 3600，都是半小时用 1800，否则用 900，再把桶合并为本地的小时或日，这样夏令时和 +5:30、+5:45 这类时区也能对齐。ACP 方法 `domain.usage.timeseries` 参数相同，`from`、`to` 也可写成 `from_ms`、`to_ms`。

`totals.priced` / `unpriced` 分别表示完整计价和未完整计价请求数，`partially_priced` 是其中有已知费用的未完整计价请求数，完全未知数量为 `unpriced-partially_priced`。`amount_nano` 仍为完整计价请求的小计；新增 `known_amount_nano` 累加所有可确认的尝试金额，包含未完整计价请求的已知部分。单条 `cost.known_amount_nano` 为已知小计，无可知尝试时为 null；`unpriced_attempts` 为未完整计价的尝试数。已知零保留为零。请求失败不妨碍有依据的用量和金额入账，内部重试缺少用量也不推定免费。单条详情保留选定价表与计算分项，不因后台刷新重算。统计重置删除新旧累计及已结束请求明细；存在活动记录时返回 `409 requests_active`。

请求记录、累计、价格缓存和模型清单保存在 `data/usage.sqlite3`，与账号数据库 `state.sqlite3` 分开。请求记录在后台按顺序写入，HTTP 处理不等待数据库；随后的查询总能看到之前排队的写入。写入失败时记录 `request_history_error` 日志，`/status` 中的 `usage_healthy` 变为 `false`，请求本身不受影响；开始生成时的写入仍同步进行，失败则以 503 `request_history_unavailable` 拒绝该请求。来自过渡版本（版本 2）的记录在移入时会沿用原尝试的价格和金额，修正可查历史的费用与内容拦截分类，并按贡献差额更新累计。已到期删除的明细无法补回未知部分，原累计继续保留；不会用当前价格重估旧请求。

`POST /pricing/refresh` 不带参数或提交空对象，返回 202 和当前刷新状态。价格更新在独立后台线程中运行，不占生成队列。唯一来源是本项目仓库的 GitHub Actions 每 6 小时从 [Google 官方价格页](https://aistudio.google.com/docs/pricing) 抓取、发布在 `pricing-data` 分支的 [gemini.json](https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json)，只在价格变化时提交；页面结构无法识别时抓取失败，不会发布残缺目录。下载使用配置代理，不发送请求正文或凭据。每个版本内置构建时的快照（源码 `pricing/gemini.json`），从未联网成功时也能估算；联网后保留发布时间较新的一份，落后的下载不会覆盖较新的价格。目录缺失或超过 24 小时自动更新，失败保留旧有效版本并显示错误，最早一小时后自动重试。单次下载最多 4 MiB、30 秒，停止服务可取消。

`GET /pricing` 的 `sources` 只有一项 `google`：`url` 为下载地址，`published_at` 为该价格目录的抓取时间（ISO 8601 UTC），`embedded` 为 `true` 表示仍在使用内置快照，`fetched_at` / `attempted_at` 为最近一次成功和尝试的下载时间（Unix 秒），`error` 为最近一次失败的代码。

## 订阅等级与每日额度

`/accounts` 与 `/accounts/active`（以及 `/rotation`）的每个账号带有：

- `benefit_tier`：页面最近确认的订阅等级（`free`、`plus`、`pro`、`ultra`），为空表示尚未确认；`benefit_tier_at` 为确认时间（Unix 秒，未知时为 0）。
- `daily_usage`：当前太平洋时间日的用量，先列出该等级有每日上限的模型（按额度表顺序），再列出当天用过的其他模型。每项为 `{model, requests, tokens, request_limit, token_limit, exhausted}`；上限未知时为 `null`，`exhausted` 表示收到过每日额度 429 或估算已达上限，选号时排在最后。

响应顶层的 `quota_resets_at` 是下一次额度重置的时间（太平洋时间零点，Unix 秒）。

`GET /quotas` 返回 `refreshing`、`error`、`source` 与 `models`。`source` 的 `url` 为下载地址，`published_at` 为额度表的发布时间（ISO 8601 UTC），`models` 为模型数，`embedded` 为 `true` 表示仍在使用内置快照，`fetched_at` / `attempted_at` 为最近一次成功和尝试的下载时间（Unix 秒），`error` 为最近一次失败的代码（例如 `quota_http_404`）。`models` 是合并配置项 `tier_quotas` 之后的生效表：`{模型: {origin: "catalog" | "config", tiers: {等级: null | {requests, tokens}}}}`，等级已按 `tier_fallback` 展开，缺少的等级表示没有已知上限。

`POST /quotas/refresh` 不带参数或提交空对象，返回 202 和当前状态，下载在后台进行。数据来自本项目仓库 `main` 分支的 `quotas/aistudio.json`，每 6 小时检查一次，失败至少 1 小时后重试；发布时间较旧的下载不会覆盖已有数据。格式、校验与更新流程见 [订阅等级与每日额度](quotas.md)。


## 配置保存与重启

- `GET /config` 返回当前运行的脱敏配置 `config`、文件路径和 `restart_required`。有待重启的修改时，`saved_config` 包含脱敏后的待生效配置。
- PATCH 会在原子保存前校验修改后的完整配置。未知字段、类型错误、无效限额以及把脱敏占位符 `***` 当作密钥或全局 `proxy` 凭据提交都会被拒绝（`400 invalid_config`）。提交表单时请省略未修改的脱敏密钥字段；对于 `proxy_pool.proxies`，若某个已存在 `id` 原样回传了与服务端当前存储 URL 脱敏结果完全一致的地址，网关会自动保留原凭据，而对新建或已改主机/端口的条目提交脱敏地址会被拒绝。
- `limits`、`cooldown`、`downloads`、`catalogs`、`proxy_pool` 与 `logging` 按子项局部合并（`proxy_pool.proxies` 数组整体替换）；`model_aliases`、`model_defaults`、`tier_quotas`、`configured_models`、`admin_origins` 与 `api_origins` 整体替换。要删除某个别名，提交不含它的完整对象。
- 需要重启的字段（仅 7 项）：`bind`、`port`、`data_dir`、`browser_executable`、`proxy`、`browser_proxy_relay` 与 `headless`。其余全部字段（含 `proxy_pool` 与 `logging`）均支持热更新。
- 响应包含 `saved`、`applied` 与 `restart_required`。只要包含任一需重启的差异，整份配置就作为待重启配置保存，不会部分应用；之后的 PATCH 以待重启配置为基础，保留之前保存的修改。把所有需重启的字段改回运行值后，完整结果会立即应用。重启时加载保存的配置，环境变量覆盖在启动和重新加载时依然生效。

部分字段的补充说明：

- `ignore_unsupported_parameters`：布尔，默认 `false`，立即生效。只影响生成参数，不放宽配置、鉴权或内容校验。见 [协议合同](protocol.md#optional-unsupported-parameter-dropping)。
- `nonstream_keepalive_seconds`：整数，`0`（默认，关闭）或 1–120，立即生效。见 [非流式保活](protocol.md#非流式保活)。
- `search_model_drop_functions`：布尔，默认 `true`，立即生效。见 [搜索模型](protocol.md#search-models)。
- `browser_proxy_relay`：布尔，默认 `false`，需重启。开启时 `proxy` 必须是单个 `http://` 或 `socks5://` URL（凭据可选），否则 PATCH 被拒绝。浏览器诊断显示 `proxy.mode`（`none`、`direct`、`relay`）与 `proxy.relayError`（不含凭据的最近一次上游失败原因）。
- `browser_idle_seconds`：整数，`0`（默认，关闭）或 10–86400，立即生效。浏览器因空闲关闭后，诊断状态为 `idle_closed`。
- `limits.response_header_seconds`：整数，1–4294967295，默认 `120`，立即生效（同时作用于 SpiderMonkey 与 Camoufox 的下一次生成请求）。限制等待上游 `GenerateContent` 返回响应头的最长时间（秒），超时返回 `504 upstream_timeout`；收到响应头后，非流式请求受 `limits.generation_seconds` 约束，流式请求受 `limits.stream_idle_seconds` 约束。
- `cooldown`：对象，全部 11 个子项（含 `terms_seconds`）均支持局部 PATCH 与热更新（无需重启），包含 `enabled`（默认 `true`）、`rate_limit_minute_seconds`（0–86400，默认 `60`）、`rate_limit_model_seconds`（0–86400，默认 `20`）、`rate_limit_day_seconds`（0–86400，默认 `60`）、`daily_reset_cooldown_enabled`（默认 `true`）、`permission_seconds`（0–86400，默认 `300`）、`auth_seconds`（0–86400，默认 `300`）、`terms_seconds`（0–86400，默认 `3600`）、`respect_retry_after`（默认 `true`）、`probe_interval_seconds`（0–3600，默认 `20`）与 `congestion_window_seconds`（0–300，默认 `30`）。关闭 `cooldown.enabled` 后立即停止写入并跳过所有临时/配额/权限/鉴权/条款冷却，保留 `disabled`、`expired`、订阅等级过滤与单次请求内防重复切号。详见 [配置参考](configuration.md#账号冷却-cooldown)。
- `proxy_pool`：对象，全部子项支持局部 PATCH 与热更新（无需重启），详见 [配置参考](configuration.md#代理池-proxy_pool)。
- `logging`：对象，全部 5 个子项（`level`、`http_audit`、`rotate_mb`、`keep_files`、`mirror_to_service_log`）支持局部 PATCH 与热更新（无需重启），详见 [配置参考](configuration.md#日志-logging)。

## 日志与断点续读

`/capabilities` 的 `logs` 对象同时声明 `tail_mode: true`、`server_filter: true` 与 `push: true`。以下查询参数在 HTTP（`/logs`、`/logs/stream`）与 ACP（`domain.logs.read`、`logs.tail`）上保持一致。

### 日志来源

- 省略 `source` 或传 `source=journal` 时读取结构化的管理日志（journal）。
- `GET /logs/sources` 列出原始日志来源，每项给出 `id`、`kind`（`"service"` | `"browser"` | `"raw_journal"`）、`bytes` 和最后写入时间 `modified`（Unix 秒）。浏览器日志按 `modified` 倒序排列（最新会话在前）。请使用返回的来源标识，不要自行拼接文件路径。
- 后台 `start` 将 stderr 重定向到 `service.log` 时，默认（`logging.mirror_to_service_log = false`）不再把已持久化到 `management.log` 的结构化 JSON 行重复镜像写入 `service.log`（`service.log` 仅保留进程启动、崩溃与非结构化 stderr）；如需镜像可热开启 `logging.mirror_to_service_log`。交互终端、管道和 Docker 容器中的 stderr 输出保持不变。
- 原始数据以 base64 传输，可以无损传递任意字节和被拆开的 UTF-8 序列。游标是不透明的，且只对所属来源有效，不要混用。

### 结构化记录格式与默认降噪

- 每条结构化记录包含 `timestamp`（Unix 秒）、`id`（24 位十六进制）、`event`（小写蛇形）与显式 `level`（`"debug"` | `"info"` | `"warn"` | `"error"`）。读取旧日志缺失 `level` 时按事件规则自动推导。
- `http_request` 记录静态白名单 `route` 模板（不含路径参数或查询串）、`method`、`elapsed_ms` 与可选 `request_id`。默认仅审计 `status >= 400`、写操作（`POST` / `PUT` / `PATCH` / `DELETE`）、鉴权失败及数据面失败；静态资源、`/health`、`/ready`、`/logs*`、`/api/acp/v1`、只读 `GET <400` 管理轮询以及成功的常规生成请求（已由 `generation` 记录覆盖）默认不刷入 `management.log`。
- 生成链路事件包含：`generation_attempt`（含 `model`、`backend`、可选 `probed`）、每次失败尝试必记的 `generation_attempt_failed`（含 `attempt`、`round`、`elapsed_ms`、`status`、`code`、`upstream_status`、`rpc_code`、`quota_scope`、`phase`、`network_detail`、`action`、`delivered`）、终态 `generation`（补充 `account_id`、`backend`、`endpoint`、`rounds`、可选 `ttft_ms` / `input_tokens` / `output_tokens` / `thought_tokens` / `finish_reason`，失败时附带 `http_status` / `upstream_status` / `rpc_code` / `phase` / `network_detail`），以及覆盖网络、代理与超时的 `browser_failure`。
- 后端事件（`spidermonkey_vm`、`spidermonkey_vm_refresh_timeout`、`spidermonkey_redirect`（仅保留 host+path）、`spidermonkey_interpreter`、`spidermonkey_identity`、`camoufox_identity`、`camoufox_properties_dropped`、`backend_migrated`）在 `serve` 运行期间统一汇入 `management.log`。

### 读取历史与尾部查询

`GET /logs` 支持以下参数（全部可选，向后兼容）：

- 顺序分页：`cursor`（默认 `0`）与 `limit`（1–500，默认 100）。管理日志每批最多 256 KiB；原始来源每批最多传输 48 KiB，返回 `next_cursor` 与 `has_more`。读取管理日志不会等待 fsync。
- 结构化尾部读取：`tail`（1–2000，仅适用于 journal，与显式 `cursor` 互斥）。从文件尾部反向分块扫描（跨连续的 `management.1.log`…`management.<N>.log` 归档代际），按时间正序返回最近 N 条匹配记录，同时返回 `next_cursor`（文件末尾游标）、`has_more: false` 与 `oldest_cursor`。
- 原始来源尾部读取：`tail_bytes`（1–1048576，仅适用于原始源，与显式 `cursor` 互斥）。从文件末尾回退指定字节并自动对齐到下一个行首；跳过文件头部时返回 `truncated_head: true`，后续可继续使用 `next_cursor` 分页或跟随。
- 服务端筛选（仅适用于 journal，可与 `cursor` 或 `tail` 组合）：
  - `min_level`：`debug` | `info` | `warn` | `error`
  - `events`：逗号分隔的事件名（如 `generation,account_failure`）
  - `request_id`、`account_id`：精确匹配
  - `q`：不区分大小写的子串搜索
- 日志会一直保留到本地显式删除。`management.log` 超过 `logging.rotate_mb`（默认 8 MiB，范围 1–128）时按多代轮转为 `management.1.log`…`management.<N>.log`（最多保留 `logging.keep_files` 份，默认 2、范围 1–10），游标在轮转后仍单调递增；后台运行时 `service.log` 超过 8 MiB 也会复制为 `service.1.log` 后截断。
- 原始来源文件变小时返回 `409 log_truncated`，请从头重新打开。

### 实时流

`GET /logs/stream` 支持与 `GET /logs` 相同的 `source`、`cursor`、`limit`、`tail`、`tail_bytes` 与筛选参数。追上末尾后，结构化日志由落盘完成通知即时唤醒推送（替代空轮询），原始来源保持 200 毫秒轮询；空闲时每 5 秒发送心跳注释：

- SSE 数据事件为 `event: logs`、`id: <next_cursor>`；空闲时发送心跳注释。
- 断线后用 `Last-Event-ID` 或显式的 `cursor` 查询参数（优先）续读。
- 轮换或撤销管理密钥会关闭现有的流。
- 独立的写入队列保证已接受的日志不丢失；待写入数达到 256 时暂停接受 HTTP 请求，直到积压消化。请关注状态中的 `logging_healthy` 与 `pending_logs`。

```sh
curl -N -H "Authorization: Bearer $AIS2API_ADMIN_KEY" \
  -H 'Last-Event-ID: 0' \
  http://127.0.0.1:18451/api/admin/v1/logs/stream
```

浏览器中请使用可携带 Authorization 头的 fetch，而不是 EventSource。下面的最小读取器能处理跨网络分块的 SSE 记录，并保留最后的游标用于重连：

```js
async function readLogs(base, adminKey, cursor = "0", onBatch = console.log) {
  const response = await fetch(`${base}/logs/stream`, {
    headers: { Authorization: `Bearer ${adminKey}`, "Last-Event-ID": cursor },
  });
  if (!response.ok) throw new Error(`Logs HTTP ${response.status}`);
  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffered = "";
  try {
    for (;;) {
      const { value, done } = await reader.read();
      buffered += done ? decoder.decode() : decoder.decode(value, { stream: true });
      let end;
      while ((end = buffered.indexOf("\n\n")) >= 0) {
        const frame = buffered.slice(0, end); buffered = buffered.slice(end + 2);
        let id, event = "message"; const data = [];
        for (const line of frame.split("\n")) {
          if (line.startsWith("id: ")) id = line.slice(4);
          if (line.startsWith("event: ")) event = line.slice(7);
          if (line.startsWith("data: ")) data.push(line.slice(6));
        }
        if (event === "logs" && data.length) {
          await onBatch(JSON.parse(data.join("\n")));
          if (id !== undefined) cursor = id;
        }
      }
      if (done) return cursor;
    }
  } finally { await reader.cancel().catch(() => {}); reader.releaseLock(); }
}
```

只有成功处理一批数据后才保存游标；重连时使用有上限的退避间隔并沿用该游标。显示原始来源的文本时，把 base64 解码后的字节依次送入同一个 `TextDecoder`（`{stream: true}`），不要把每块单独解码为字符串。

## 错误

错误使用服务统一的 JSON 错误格式。常见状态码：400 输入格式错误；401 Bearer 凭据无效；403 管理已关闭、来源未授权或需要修改默认密码；404 资源不存在；409 需要重启或状态冲突；429 超出准入限制。各 `reason` 的含义见 [故障排查](troubleshooting.md)。

## 与参考项目前端的对应关系

[参考项目前端](https://github.com/ReedSein/aistudio-api-termux/tree/3e2eff888b21cc403168ceaaa1379a527d8b1a1c/web/src/api) 的功能对应到：账号导入/列表/编辑/删除/激活、浏览器探测与邮箱检测、轮换与冷却控制、模型发现、用量统计与重置、生成密钥管理、配置编辑、服务状态、历史与实时日志以及脱敏诊断。

差异：浏览器操作是真实的异步操作，而不是模拟成功；首选账号、正在生成的账号、缓存模型、就绪状态与上游验证是相互独立的概念；配置使用 JSON 而不是 YAML；诊断导出是脱敏 JSON 快照，日志通过日志接口单独读取。Cookie 组删除和原始请求转储不是本项目账号模型中的独立功能。这些路由不提供任意文件浏览、远程 shell 或账号凭据导出。
