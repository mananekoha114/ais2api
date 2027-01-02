# Web 管理界面

WebUI 是可选的 Vue 3 管理控制台。启用后，前端资源在构建时生成并嵌入 ais2api 可执行文件，运行时不需要 Node.js，也不需要在程序旁放置 `webui/` 或其他资源目录。未启用 WebUI 的构建仍然可以通过命令行和 [管理 API](management-api.md) 管理服务。

GitHub CI 的 Windows、Ubuntu、Debian 与 Termux 运行包均启用 WebUI。

## 登录

1. 按 [快速开始](getting-started.md) 初始化并启动服务。
2. 在浏览器打开服务地址，例如 `http://127.0.0.1:18451/`。登录页的“后端地址”留空表示当前服务。
3. 新创建的配置默认管理密码为 `admin`。首次登录后控制台会强制进入“设置新的管理密码”页面，修改前服务拒绝其他所有管理请求。

注意事项：

- 默认密码只接受来自本机或局域网（回环、私有地址、链路本地、IPv6 ULA）的连接。如果服务只能从公网访问，请先在 `config.json` 中设置足够强的 `admin_key`，再重启服务或执行 `ais2api config reload`。
- 管理密码与生成接口的 `api_key` 相互独立。
- 之后可以在“服务配置”中修改 `admin_key`（“设置”页也会引导前往“服务配置”），或通过 `/change-password` 修改默认密码。新密码需为 8–4096 个可见 ASCII 字符且不能是 `admin`，立即生效（修改默认密码时即使存在待重启配置也会立即生效）。
- 管理密钥默认只保存在当前标签页的 sessionStorage；勾选“在此设备上记住”才会写入 localStorage。
- 如需撤销访问，清空 `admin_key` 并重新加载配置或重启服务（这会关闭 HTTP 管理）。

## 页面

| 路径 | 页面 | 主要功能 |
|---|---|---|
| `/` | 概览 | 运行状态、账号调度与健康、用量概况、快捷操作 |
| `/accounts` | 账号 | 导入（批量探测提示按当前 `cookie_import_max_accounts` 动态显示 `0–(N-1)` 索引范围，并完整提示 `cookie_region_blocked` / `cookie_account_unsupported` 等错误）、改名、启停、设为首选、探测、清除冷却、查看与编辑指纹和浏览器后端（`auto` 临时切换时显示倒计时提示）、查看出口代理状态与通过下拉菜单固定或恢复自动分配出口代理；订阅等级徽章、今日额度明细，以及每日额度的重置时间和额度表来源（可手动检查更新） |
| `/models` | 模型 | 已保存的发现结果、保存时间与手动刷新 |
| `/keys` | API 密钥 | 设置/轮换/清空配置密钥，创建与撤销托管密钥，查看接入地址 |
| `/stats` | 用量统计 | 统计概览、时间趋势图、逐次请求记录与 USD 估算费用 |
| `/logs` | 日志 | 全部日志来源的历史与实时流，支持级别与分类筛选、请求/账号链路聚焦、顶部「限时调试日志」控制条（5/10/30 分钟一键开启、倒计时与立即关闭），以及脱敏或原始导出 |
| `/config` | 服务配置 | 写入服务端 `config.json` 的全部网关配置：网络与推理 CORS（`api_origins`）、默认账号后端（`default_account_backend`）与自动切换时长（`backend_failover_seconds`）、搜索变体与默认安全阈值（`expose_search_variants`、`default_safety_threshold`）、下载镜像与离线目录（`downloads.github_mirror`、`catalogs.pricing_url`/`quota_url`）、按账号代理池（`proxy_pool` 配置、节点增删与按需健康检查）、日志策略（`logging.*` 5 项热更新配置）、请求明细保留天数（`request_retention_days`）、全套 `limits.*` / `cooldown.*`（含 `terms_seconds`）与 `model_defaults["*"]` 通配默认等 |
| `/diagnostics` | 诊断 | 构建模式（正式版或开发版）、顶部「限时调试日志」控制条（与日志页保持一致）、浏览器适配阶段、当前指纹、模型发现、Cookie 写回状态、代理池安全汇总（启用状态、策略、节点总数/启用数/健康数/异常数，不含地址与凭据）、按后端统计（403、跳转登录页、各类冷却、需要同意条款、会话重建与浏览器重启），导出只含安全字段的诊断报告 |
| `/settings` | 设置 | **当前浏览器本地会话偏好**（外观主题、后端连接地址、记住会话密钥），并引导前往“服务配置”（`/config`）管理服务端 `admin_key` 与全局配置 |

控制台通过同源的 `/api/admin/v1` 调用管理 API，无需配置跨域来源。

模型页显示清单来源与最近更新时间，从本地读取已保存的清单，不启动浏览器。点击“实时发现”会获取当前账号的新结果，完整保存成功后替换旧清单；服务重启后仍可读取。刷新失败时在页面显示具体原因，原清单保持不变。保存信息不代表账号当前仍有调用权限；需要新模型时再次刷新即可。

清单按账号保存，读取所有现存账号中最近保存的发现清单（已删除账号的记录会被忽略）；仅当没有任何现存账号拥有已保存清单时，才回退到显式配置的 `configured_models` 备用模型或空列表。

修改需要重启的配置（仅 7 项：`bind`、`port`、`data_dir`、`browser_executable`、`proxy`、`browser_proxy_relay`、`headless`）后，页面会显示“已保存，重启后生效”；其余字段（含 `proxy_pool`、`logging`、`limits.generation_seconds`、`limits.stream_idle_seconds`、`limits.object_bytes`、`limits.relay_bytes` 及全部新增配置）均支持热更新。保存前前端会同步校验 `relay_bytes <= object_bytes`、`admission_memory_bytes >= request_bytes`、`api_origins`、下载镜像与目录 URL 合法性（`catalogs.*` 留空即表示离线模式），且关闭 `continuation_retry_enabled` 时会自动禁用 `limits.max_continuation_retries`（支持 `0–16`）。存在待重启配置时，轮换或清空配置密钥也只会写入待重启配置，页面会明确说明旧密钥在重启前仍然有效。

“设置”（`/settings`）与“服务配置”（`/config`）职责清晰分离：“设置”仅保存当前浏览器的本地外观与连接偏好，并引导用户前往“服务配置”；网关服务本身的 `admin_key` 与各项运行配置统一在“服务配置”中管理。

### 代理池与账号出口

- **服务配置（`/config`）**：支持热编辑 `proxy_pool` 总开关、故障切换策略（`strict` / `sticky_failover`）、健康检查间隔/超时/探测 URL、失败阈值、恢复秒数以及最多 64 个代理节点（含单节点启停与 `relay` 覆盖）。节点 URL 在读取时自动脱敏，未改动主机与端口的既有节点保存时会自动保留服务端存储的凭据；页面同时展示各节点实时健康状态、延迟、最近错误与绑定账号数，并支持触发单节点或全池主动健康检查（调用 `/api/admin/v1/proxies` 与 `/api/admin/v1/proxies/check`）。
- **账号管理（`/accounts`）**：每个账号显示当前出口代理状态（`proxy_status`）、实际生效节点（`effective_proxy_id`）及固定/自动标识，可通过下拉菜单将账号固定到指定代理池节点、`direct`（直连）、`global`（全局代理），或取消固定恢复自动粘性分配（调用 `PATCH /api/admin/v1/accounts/{id}`）。
- **诊断（`/diagnostics`）**：展示代理池安全汇总（启用状态、策略、节点总数/启用数/健康数/异常数），导出的安全诊断报告同样只含该 6 字段汇总，绝不含主机名、端口或凭据。

### 日志策略与限时调试日志

- **服务配置（`/config` → 「日志」分组）**：提供 5 项热更新设置——默认日志级别（`logging.level`）、HTTP 审计范围（`logging.http_audit`）、单文件轮转上限（`logging.rotate_mb`，1–128 MiB）、保留历史文件数（`logging.keep_files`，1–10 份）与是否镜像写入 `service.log`（`logging.mirror_to_service_log`，默认关闭），保存后立即生效、不触发重启提示。
- **日志（`/logs`）与诊断（`/diagnostics`）顶部「限时调试日志」控制条**：提供 `5 分钟` / `10 分钟` / `30 分钟` 一键开启按钮、实时倒计时与生效/配置级别对比，以及「立即关闭」按钮（调用 `POST /api/admin/v1/diagnostics/debug-logging`）。调试窗口仅在网关内存中生效、不修改 `config.json`，到期自动恢复且不记录请求体与 Cookie。

### 用量统计

同一入口分为“统计概览”和“请求记录”。概览默认累计，集中展示已结束的客户端请求数、成功率、Tokens 和估算费用；按模型、账号或账号 × 模型分组。KPI 与分组明细之间提供**用量趋势图**，可在请求数、Tokens 与已知费用间切换，按查看者设备本地时区聚合（今天、昨天按小时，近 7 天、本月、全部及其他更长自定义范围按天），支持鼠标悬停、键盘焦点查看分桶详情与展开折叠数据表；当设置了状态或请求编号筛选、或自定义范围超过 366 天时，卡片仅展示说明而不绘制趋势图。请求记录默认设备本地时区的今天，支持昨天、近 7 天、本月、自定义日期以及模型、最终执行账号、状态和完整请求编号筛选。时间区间包含起点、不包含终点，跨午夜请求归属进入服务的日期。

每行对应一次客户端调用，服务端内部重试可在详情的尝试列表中查看。详情包含接口、模型、账号、允许的生成设置、排队/首段输出/生成/总耗时、用量、价格来源与分项金额、完成情况及错误代码。请求正文、回答、工具描述、API Key 和 Cookie 不保存到请求记录中。流式 HTTP 200 仅表示响应已开始，最终状态还取决于生成结果和传输情况。上游内容拦截显示“失败 · 上游内容拦截”，计入失败统计；已收到的部分正文照常返回客户端，并附原接口的异常结束原因。生成设置使用中文名称和类型化数值，手机按名称在上、值在下排列。

概览与请求列表可携带当前筛选相互跳转。URL 保留页签、筛选和分页位置；分页固定查询边界，手动刷新返回最新第一页。今天的最新第一页在页面可见且详情关闭时每 10 秒顺序刷新，跨午夜重算日期；历史页暂停自动刷新。仍在执行的详情会单独刷新。

费用为 USD 参考价格估算。全部可确认时显示完整费用；部分尝试有可确认费用时显示“已知 $…”，并说明未完整计价的尝试数量或原因；完全未知显示“暂无可估算金额”。概览、分组和 CSV 的已知费用小计包含部分计价请求可确认的金额，同时区分完整、部分、未知的请求数量。已知零不会被当作未知，缺价格或用量也不会被当作免费。每次请求固定采用执行时的价表版本，更新参考价不会重算旧记录。概览中的“参考价格”可查看来源状态或手动更新。

明细默认保留 90 天，可通过 `request_retention_days` 调整；过期明细清理后累计用量与费用仍保留。按日期、状态或编号查询只统计可查明细，并显示可查起点。累计查询支持模型和账号筛选。启用此功能前的旧统计单独保留，失败次数可能包含内部重试，也没有对应逐条费用。

“重置统计”清空新旧累计、估算费用和已结束请求明细；存在进行中请求时服务端拒绝重置。价格目录与账号资料不受影响。

## 构建

WebUI 构建需要 Node.js `^20.19.0` 或 `>=22.12.0`（推荐 22.12 或更新），以及对应平台的 C++ 构建环境（见 [构建与打包](platforms.md)）。

```powershell
# Windows（开发者 PowerShell）
./scripts/build.ps1 -WebUI
```

```sh
# Linux
sh scripts/build.sh linux --webui
# Termux
pkg install nodejs npm
sh scripts/build.sh termux --webui
```

直接调用 CMake 时设置 `-DAIS2API_BUILD_WEBUI=ON`。构建会执行前端依赖安装（`npm ci`）、类型检查和生产构建，并把产物编码为 C++ 内嵌资源。默认值为 `OFF`，因此纯后端构建不需要 Node.js。构建脚本的其他选项（如 `--jobs`、`--skip-tests`、`--package`）照常可用。

## 前端开发

```sh
cd webui
npm ci
npm run dev        # http://localhost:5173，/api/admin/ 代理到 http://127.0.0.1:18451
npm run typecheck
npm test           # Vitest + happy-dom，模拟管理 API，不连接真实服务
npm run build
```

- 用环境变量 `AIS2API_URL` 指定开发服务器代理的后端地址。
- `npm run preview` 只预览构建产物。独立静态部署时，在登录页填写后端地址，并在后端 `admin_origins` 中加入页面的完整来源。
- 目录结构：`src/api` 为管理 API 与日志 SSE 客户端，`src/views` 为各页面，`src/components` 为 Fluent 风格组件，`src/styles` 为主题和控件样式；`embed.mjs` 在 CMake 构建时把 `dist/` 编码为 C++ 内嵌资源。

WebUI 源码采用 MPL-2.0；Vue、Vue Router 与 Fluent System Icons 的 MIT 许可见 [THIRD_PARTY_LICENSES.txt](../webui/public/THIRD_PARTY_LICENSES.txt)。
