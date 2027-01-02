# 命令行

可执行文件为 `ais2api`（Windows 为 `ais2api.exe`）。除命令行外，服务还可以通过独立鉴权的 [管理 API](management-api.md) 和启用 WebUI 构建中的 [网页控制台](webui.md) 管理。

## 命令速查

```text
ais2api init | serve | start | stop | status | setup [--backend BACKEND] | doctor
ais2api browser update [BACKEND] | browser rollback [BACKEND]
ais2api accounts list
ais2api accounts import (--file PATH | --stdin) [--name NAME]
ais2api accounts select ID | remove ID | reset ID | probe (ID | all)
ais2api accounts backend (ID | --all) (auto | camoufox | spidermonkey) [--yes]
ais2api keys list
ais2api stats | diagnostics
ais2api models list
ais2api config show | config validate | config reload
ais2api logs [--tail N] [-f|--follow] [--level LEVEL] [--event E1,E2] [--request ID] [--account ID] [--grep TEXT] [--source NAME] [--json|--text]
ais2api operations status ID
ais2api --help
```

## 输出格式

- 成功时向 stdout 输出一个 JSON 对象，退出码 0；失败时向 stderr 输出结构化 JSON 错误，退出码 1。`--help` 输出普通文本。
- 在交互式控制台中，输出改为便于阅读的形式：命令结果为缩进 JSON；错误为一行文字（`错误：message（reason，HTTP status）`）；`serve` 与 `setup` 的日志为带本地时间、级别（信息/提示/警告/错误）、事件和关键字段的中文单行，例如：

  ```text
  10-24 22:35:43 信息 生成完成  chatcmpl-1cdf…  gemini-3.1-flash-lite  耗时 2.4s
  ```

  成功的 HTTP 请求不在控制台显示，失败的才显示。
- 输出被重定向到文件或管道时（包括 `start` 写入的 `service.log`），命令结果仍为单行 JSON，日志仍为每行一条 JSON 记录，便于脚本处理。
- `AIS2API_CONSOLE_FORMAT=json` 或 `text` 可强制指定格式（默认 `auto`）；设置 `NO_COLOR` 关闭颜色。`AIS2API_LOG_LEVEL=debug|info|warn|error`（不区分大小写，默认 `info`）控制 `serve` 前台输出到 stderr 的最低日志级别，并覆盖配置文件中的 `logging.level`。管理 API 的日志接口不受影响。
- `ais2api logs` 直接流式输出日志行（NDJSON 或文本），不包裹外层命令结果对象；出错时仍向 stderr 输出结构化错误并返回退出码 1。
- 所有输出都会隐藏密钥。

## 初始化与服务生命周期

```text
ais2api init      创建配置和数据库
ais2api setup     准备浏览器和系统依赖（--yes 授权安装系统包）
ais2api doctor    检查本地环境
ais2api serve     在当前终端前台运行
ais2api start     后台启动
ais2api status    查看运行状态
ais2api stop      停止服务
```

### init

写入初始配置并初始化存储。它**不会生成或输出 API Key**；结果中的 `api_key_configured`、`next_step` 提示当前状态和下一步。新写入的配置使用默认管理密码 `admin`，此时结果中的 `admin_password_default` 为 `true`，`management_next_step` 说明如何登录控制台并修改密码。重复执行 `init` 不会覆盖已有的密钥。

### serve 与 start

- `serve` 在当前终端运行，日志写到 stderr。
- `start` 启动后台进程，并最多等待约 5 秒确认本地控制通道就绪；日志写入数据目录的 `service.log`。
- `status` 返回 `running: true` 表示进程和本地控制通道可达。它描述的是本地状态，不代表 Google 生成已经成功。
- `stop` 请求有序关闭；可轮询 `status` 直到 `running: false`。

`start` 超时时请查看 `data/service.log`。监听失败的日志会包含操作、地址、端口和系统错误码；常见原因见 [故障排查](troubleshooting.md#端口无法监听)。服务不会静默更换端口。

### setup、doctor 与浏览器版本

- `setup` 准备当前平台的浏览器和依赖，需要联网；`--yes` 授权本次列出的系统包变更，`--backend BACKEND` 可指定只准备单个后端（`camoufox` 或 `spidermonkey`）。未指定 `--backend` 时，它准备“需要的后端”：默认后端（`browser_backend`），加上已保存账号用到的后端。在包含 SpiderMonkey 的 Termux 构建上，`auto` 默认只需要 `spidermonkey`，因此默认只下载 fpgen 模型，不创建 `proot` 容器，也不下载 Camoufox；若需要把 Camoufox 作为手动后端或 403 自动切换备选，可运行 `ais2api setup --backend camoufox --yes`。返回的 `backends` 列出准备了哪些，第一个之外的结果放在以后端命名的字段中。
- `doctor` 检查本地前提，并列出实际使用的程序、配置、下载、数据与日志路径。`backends_needed` 列出需要的后端，全部就绪时 `browser_exists` 才为 true；`deprecations` 当前返回空数组。浏览器文件存在不代表 Google 调用成功。
- `browser update` 与 `browser rollback` 管理运行时版本，可以用 `camoufox` 或 `spidermonkey` 指定后端：`update` 默认准备所有需要的后端，`rollback` 默认退回默认后端（`spidermonkey` 内置在主程序中，不支持单独退回）。
- 执行 `setup`、`browser update`、`browser rollback` 前需先停止服务，它们与服务使用同一把数据目录独占锁。
- 需要 `camoufox` 后端时（新建配置的默认后端），`setup` 安装以下两项，都按 `runtime-manifest.json` 锁定的版本下载并核对 SHA-256，也不改写 `browser_executable`：
  - 生成 Firefox 身份所需的 fpgen 模型，逐个文件核对；
  - Camoufox，支持 Windows x64、Linux x64、Linux ARM64 和 Termux（ARM64）：
    - 压缩包约 1.3 GB，下载时需要约 3 GiB 空闲空间；
    - 安装到 `<data_dir>/runtime/camoufox/<版本>-<平台>/`，Windows 约 400 MB，Linux 与 Termux 约 1.3 GB；
    - 身份总是呈现本机 OS，解压时据此裁剪自带的字体。Windows 上 Camoufox 用系统字体，只保留 Firefox 本身也带的 emoji 字体 `TwemojiMozilla.ttf`；Linux 上只保留 Linux 身份读取的字体组和 Linux 的 fontconfig。如果新版本的字体分组与此不符，安装会以 `camoufox_layout_changed` 失败；
    - uBlock Origin 从不加载，所以不解压；
    - Linux 上先检查 Camoufox 需要的系统包，只安装缺少的，缺包时需要 `--yes`，见 [构建与打包](platforms.md#camoufox-后端)；Termux 上检查的是 `ais2api-browser` 容器内的包，没有容器时先创建，见 [浏览器容器](platforms.md#浏览器容器)；
    - 无界面验证通过后才切换为当前版本，并删除下载的压缩包；
    - `browser_executable` 指向 Camoufox（`camoufox[.exe]` 或 `camoufox-bin`）时不下载，只验证该程序。
  - [开发版](platforms.md#构建开发版)嵌入了模型、附带了 Camoufox，`setup` 两样都不下载，只验证打包的 Camoufox。
- Camoufox 的使用顺序：指向 Camoufox 的 `browser_executable`；开发版打包在程序旁 `camoufox-runtime/<版本>-<平台>/` 中的锁定版本；`setup` 安装的当前版本。
- `camoufox` 后端的 `doctor`：
  - `build_mode` 为 `release` 或 `dev`（开发版）；
  - 显示模型的来源（`setup` 或开发版的 `embedded`）和状态：`installed`、`missing`、`damaged`，或不是 `setup` 创建的 `foreign`；
  - 显示 Camoufox 的来源（`browser_executable`、`bundle` 或 `setup`）、当前版本、上一版本和锁定版本；程序旁有打包目录时，`camoufox.bundle` 给出它的位置和状态；
  - 使用 `setup` 安装的版本时，如果当前版本不是锁定版本，或锁定版本的安装与本程序的解压规则不符，`camoufox.setup_needed` 为 true、`browser_exists` 为 false，因此程序升级后启动脚本会自动运行 `setup`。
- 需要 `spidermonkey` 后端时：
  - `setup` 只下载并核对 fpgen 模型（约几 MB），不调用系统包管理器、不创建 Termux `proot-distro` 容器、不下载 Camoufox，也无需 `--yes`；
  - `doctor` 的 `spidermonkey` 字段给出 `available`、`state`（`ready`、`missing`、`damaged`、`foreign` 或 `unavailable`）与 `setup_needed`。
- `camoufox` 后端会保留上一个 Camoufox：
  - `browser rollback` 退回上一版本并保持，启动脚本不再自动升级；
  - `browser update` 重新安装锁定版本，并解除保持；
  - 使用开发版打包的 Camoufox 时，`browser rollback` 返回 409 `bundled_runtime`：要退回请换用上一个开发版包，或让 `browser_executable` 指向另一个 Camoufox。

### 一键启动脚本

运行包根目录的 `start.sh`（Linux、Termux）与 `start.cmd`（Windows）依次执行 `init`、`doctor`，在没有浏览器时执行 `setup`，最后运行 `serve`（加 `--background` 时为 `start`），其他参数原样转发。详见 [快速开始](getting-started.md#2-一键启动)。

## 全局选项

选项可以写在命令之前或之后，值可以用空格或 `=` 连接：

```text
--config PATH          --data-dir PATH       --bind ADDRESS
--port PORT            --browser PATH        --proxy URL
--browser-proxy-relay=true|false
--headless=true|false                        --browser-idle-seconds N
--request-bytes N      --object-bytes N      --relay-bytes N
--queue-size N         --queue-seconds N     --generation-seconds N
--stream-idle-seconds N                      --max-attempts N
```

生效配置依次叠加默认值、配置文件、`AIS2API_*` 环境变量和命令行参数。`start` 会把生效设置传给子进程，但不会把代理凭据写进子进程命令行。对同一个服务执行的所有命令都要使用相同的 `--data-dir`。各选项的含义见 [配置参考](configuration.md)。

## 账号

```text
ais2api accounts import --file ./accounts.json --name "Imported account"
ais2api accounts import --stdin --name "Imported account"
ais2api accounts list
ais2api accounts select ACCOUNT_ID
ais2api accounts remove ACCOUNT_ID
ais2api accounts reset ACCOUNT_ID
ais2api accounts backend ACCOUNT_ID camoufox
ais2api accounts backend --all auto
ais2api accounts probe ACCOUNT_ID
ais2api accounts probe all
```

- **import**：输入可以是 Cookie 请求头文本、Netscape Cookie 文本、Cookie JSON、storage state 或已有凭据包。只有显式指定 `--stdin` 才会读取标准输入。不要把 Cookie 写在命令参数里，避免进入 shell 历史。导入与列表结果不包含 Cookie 值，但账号名称和邮箱对本机用户可见。
- **list**：服务运行与否结果相同，每个账号带订阅等级 `benefit_tier` 与今日额度 `daily_usage`，顶层带下次重置时间 `quota_resets_at`，见 [订阅等级与每日额度](quotas.md)。
- **select**：设为首选账号。
- **backend**：修改账号的浏览器后端；`--all` 一次修改所有账号。`auto`、`camoufox`、`spidermonkey` 共用同一 Firefox 身份，可以直接切换（为兼容旧脚本，`--yes` 仍保留并忽略）。`spidermonkey` 是实验性后端，只有开启 `AIS2API_SPIDERMONKEY` 编译的版本接受它，见 [SpiderMonkey 后端](browser.md#spidermonkey-后端实验性原型)。见 [按账号选择后端](browser.md#按账号选择后端)。
- **reset**：清除账号记录的失败/禁用状态和今日用量（保留订阅等级），不能修复已过期的 Google Cookie。账号因“需要同意条款”冷却时（欢迎对话框会自动继续，这里指其他条款对话框），先用该账号在普通浏览器中登录 AI Studio 并同意条款，再执行 reset。
- **probe**：使用账号凭据实际访问上游，需要服务正在运行，可能会启动浏览器。不要把它当作离线健康检查。

账号 ID 来自 `accounts list`。

## 密钥

```text
ais2api keys list
```

返回 `source: "config"`、`configured` 和元数据，不包含密钥原文或其哈希。命令行不提供创建/撤销：`keys create` 与 `keys revoke` 返回 `reason: "keys_managed_in_config"`，请直接编辑 `config.json` 的 `api_key` 后重新加载。旧版本数据库中的密钥记录会保留，但不再用于 HTTP 鉴权。通过管理 API 创建的托管密钥存放在独立的表中，见 [管理 API](management-api.md)。

## 配置、模型与异步操作

```text
ais2api config show
ais2api config validate
ais2api config reload
ais2api stats
ais2api diagnostics
ais2api models list
ais2api operations status OPERATION_ID
```

- **config show**：隐藏 `api_key`、代理用户信息等凭据，其余设置原样显示。
- **config validate**：在本地校验配置。
- **config reload**：需要服务正在运行，应用可热更新的设置（包括 `api_key`，修改后旧 Key 立即失效）；存在需要重启的差异时返回 `restart_required`。
- **stats**：显示按客户端请求计数的累计结果、usage 和 USD 估算费用。`records` 为账号/模型分组，`totals` 为合计，`legacy_records` 单列功能启用前的原口径累计。`amount_nano` 为完整计价请求的小计，`known_amount_nano` 为含部分计价请求的已知小计，单位均为十亿分之一美元；`priced` / `unpriced` 区分完整与未完整计价请求，`partially_priced` 为后者中有已知金额的请求数。累计不随明细到期而清空，逐条请求与价格状态见 WebUI 或管理 API。
- **diagnostics**：输出安全诊断报告（JSON），内容与 WebUI“导出报告”相同，只含白名单字段，不含 Cookie、邮箱、账号 ID、请求 ID、请求内容和本机路径，可直接附在问题反馈中。报告里有最近 50 条故障和最近 300 条事件的时间线（`timeline`），字段说明见[管理接口](management-api.md)。服务未运行时用本地数据生成，浏览器部分标为 `not_running`。
- **models list**：服务运行时请求实时发现并保存完整结果，可能启动浏览器；失败报错并保留之前保存的结果。客户端模型列表只读取本地，不发起发现。服务未运行时本命令只能返回 `configured_models`。

模型发现和账号探测以排队的异步操作执行，使状态查询和停止命令保持响应。命令行每 200 毫秒查询一次结果，最多等待 120 秒；仍未完成时以 `operation_pending` 退出，可以用返回的 ID 执行 `operations status` 继续查询。操作结果只临时保留。

## 日志查看（logs）

```text
ais2api logs
ais2api logs --tail 200 --level warn
ais2api logs -f --event http_request,generation --text
ais2api logs --request chatcmpl-1 --json
ais2api logs --source service -f --grep timeout
```

### 选项说明

| 选项 | 默认值 | 说明 |
| --- | --- | --- |
| `--tail N` | `100` | 返回末尾最多 `N` 条匹配记录/行，范围 `1..2000`（结构化 `journal` 匹配结果累计最多返回 2 MiB，原始日志源单次最多扫描末尾 1 MiB；若原始日志截断且未凑满会向 stderr 提示） |
| `-f`, `--follow` | 关闭 | 持续跟踪新增日志；收到 Ctrl+C / `SIGINT` / `SIGTERM` 后正常退出（退出码 0） |
| `--level LEVEL` | 无 | 最低严重级别：`debug`、`info`、`warn`、`error`（不区分大小写，仅 `journal` 可用） |
| `--event E1,E2` | 无 | 按事件名精确过滤，支持逗号分隔或重复传入，单名不超过 64 字符、总数不超过 64 个（仅 `journal` 可用） |
| `--request ID` | 无 | 按 `request_id` 精确过滤（仅 `journal` 可用） |
| `--account ID` | 无 | 按 `account_id` 精确过滤（仅 `journal` 可用） |
| `--grep TEXT` | 无 | 不区分大小写的子串匹配；结构化 `journal` 与原始日志源均支持 |
| `--source NAME` | `journal` | 日志源：`journal` 读取结构化日志；其他值按原始日志源读取（如 `service`、`management`、`browser-*.log`、`camoufox-*.log`） |
| `--json` | 自动 | 强制输出每行一条 JSON（NDJSON）；与 `--text` 互斥 |
| `--text` | 自动 | 强制输出人类可读文本；与 `--json` 互斥 |

全局选项（如 `--config`、`--data-dir`）同样可写在 `logs` 之前或之后。以上日志专用选项不能用于其他子命令。

### 离线与在线读取

- `logs` 直接读取 `data_dir` 下的日志文件，**不获取实例锁**，服务运行或停止时均可执行。
- 当 `--source journal` 且 `<data_dir>/management.log` 尚未生成时，命令不会创建空日志文件：非跟踪模式直接空输出并退出（退出码 0）；`-f` 模式会以 200 毫秒间隔轮询等待文件出现，期间可随时被中断。
- 原始日志源严格通过白名单枚举（`service`、`management` 及 `logs/` 下的 `browser-*.log` / `camoufox-*.log`），绝不直接拼接用户输入路径；传入路径穿越（如 `../config.json`）或未知名称将返回 `404 log_missing`。原始日志源不支持 `--level`、`--event`、`--request`、`--account`（传入会返回 `400 invalid_filter`），支持 `--grep` 按行不区分大小写过滤。

### 轮转安全的持续跟踪（`-f` / `--follow`）

- **结构化 `journal`**：初始读取末尾 `--tail` 条记录并记录全局字节游标（跨 `management.log` 与连续轮转的 `management.<k>.log` 代际），随后按游标增量拉取，轮转发生时自动衔接不丢行、不重复，并对跨进程轮转导致的短暂读取竞争自动重试；若日志文件被外部清空重建，会自动从头重同步并向 stderr 提示。
- **原始日志源**：跟踪字节偏移与文件头 128 字节指纹（读取前后双重核验）；文件被截断或被新文件（即便新文件大于等于旧文件）替换时自动重置到新文件开头继续输出，未以换行符结束的半行会缓存至完整换行到达后再输出（超过 256 KiB 的单行会分段刷出）。

### 输出格式与 `AIS2API_LOG_LEVEL`

- 未显式指定 `--json` 或 `--text` 时，沿用 `AIS2API_CONSOLE_FORMAT` 与 stdout 终端检测：交互式 TTY 默认 `--text`，管道或文件重定向默认 `--json`。
- **结构化 `journal`**：`--json` 每行输出一条原始 JSON 记录对象；`--text` 使用与控制台一致的中文格式化（在支持颜色的终端自动着色，受 `NO_COLOR` 控制），且会显示常规 2xx `http_request` 记录（便于查看 `http_audit=all` 的审计日志）。
- **原始日志源**：`--text` 原样输出匹配行；`--json` 每行输出 `{"source":"<NAME>","line":"<LINE>"}`。
- **`AIS2API_LOG_LEVEL`**：接受 `debug`、`info`、`warn`、`error`（不区分大小写），在配置加载时覆盖 `logging.level`（`config show` 可见），并在 `ais2api serve` 启动时生效，控制服务写往 stderr 的控制台最低级别。`ais2api logs` 读取的是已落盘日志，按命令行 `--level` 独立过滤。

## 本地控制通道

运行中的服务独占数据库，并通过仅限当前用户访问的本地通道（Windows 命名管道或 Unix 域套接字）接受命令。命令行先尝试连接运行中的服务；只有确认服务未运行（`not_running`）时，支持离线执行的命令才会在取得实例锁后直接打开数据库。超时或授权失败不会绕过服务直接访问数据库。

## 开发者冒烟测试

```text
python tests/cli_smoke.py --exe build/windows/ais2api.exe
```

只使用 Python 标准库，在工作区 `.tools/smoke-*` 下创建隔离的配置和数据目录，检查 CLI、本地控制通道和 HTTP。它不输出密钥、不准备浏览器、不访问 Google；结束后停止服务并删除临时目录。Python 只是开发工具，不是运行依赖。
