<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import FIcon from '../components/FIcon.vue'
import FInfoBar from '../components/FInfoBar.vue'
import FToggle from '../components/FToggle.vue'
import PageHeader from '../components/PageHeader.vue'
import ProgressRing from '../components/ProgressRing.vue'
import SecretInput from '../components/SecretInput.vue'
import { ApiError, api, describeError } from '../api/client'
import type {
  CatalogsConfig,
  Config,
  ConfigPatch,
  ConfigSaved,
  ConfigView,
  CooldownConfig,
  DownloadsConfig,
  Limits,
  LoggingConfig,
  ProxyNodeStatus,
  ProxyPoolConfig,
  ProxyPoolEntry,
  ProxyPoolStatus,
} from '../api/types'
import type { IconName } from '../icons'
import { session, signIn } from '../stores/session'
import { confirm, copyText, notify, notifyError } from '../stores/ui'
import { proxyStatusMeta } from '../utils/accounts'
import { formatBytes } from '../utils/format'

type ScalarKey =
  | 'bind'
  | 'port'
  | 'proxy'
  | 'browser_proxy_relay'
  | 'data_dir'
  | 'default_account_backend'
  | 'browser_executable'
  | 'headless'
  | 'ignore_unsupported_parameters'
  | 'search_model_drop_functions'
  | 'expose_search_variants'
  | 'default_safety_threshold'
  | 'continuation_retry_enabled'
  | 'browser_idle_seconds'
  | 'backend_failover_seconds'
  | 'nonstream_keepalive_seconds'
  | 'request_retention_days'
  | 'cookie_import_max_accounts'
  | 'cookie_import_timeout_seconds'
type ProxyPoolScalarKey = Exclude<keyof ProxyPoolConfig, 'proxies'>
type FieldKey =
  | ScalarKey
  | `limits.${keyof Limits}`
  | `cooldown.${keyof CooldownConfig}`
  | `logging.${keyof LoggingConfig}`
  | `downloads.${keyof DownloadsConfig}`
  | `catalogs.${keyof CatalogsConfig}`
  | `proxy_pool.${ProxyPoolScalarKey}`

interface FieldDef {
  key: FieldKey
  label: string
  desc: string
  type: 'text' | 'number' | 'bool' | 'select'
  restart?: boolean
  min?: number
  max?: number
  unit?: 'bytes' | 's' | 'days' | 'mb'
  placeholder?: string
  options?: { value: string; label: string }[]
  enabledBy?: FieldKey
  defaultValue?: string | number | boolean
}

const U32 = 4294967295
const DEFAULT_PRICING_URL = 'https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json'
const DEFAULT_QUOTA_URL = 'https://raw.githubusercontent.com/mananekoha114/ais2api/main/quotas/aistudio.json'
const DEFAULT_HEALTH_CHECK_URL = 'https://www.gstatic.com/generate_204'
const MAX_PROXY_ENTRIES = 64
const PROXY_ID_PATTERN = /^[A-Za-z0-9._-]+$/
const PROXY_SCHEMES = new Set(['http', 'https', 'socks4', 'socks4a', 'socks5', 'socks5h'])
const RESERVED_PROXY_IDS = new Set(['auto', 'direct', 'global'])
const utf8Encoder = new TextEncoder()

const groups: { title: string; icon: IconName; fields: FieldDef[] }[] = [
  {
    title: 'API 兼容性',
    icon: 'globe',
    fields: [
      { key: 'ignore_unsupported_parameters', label: '忽略不支持的参数', desc: '默认关闭。开启后，数据 API 会丢弃上游明确不支持的可选参数；保存后立即生效。', type: 'bool' },
      { key: 'search_model_drop_functions', label: '搜索模型舍弃自定义函数', desc: '默认开启。上游不允许 Google 搜索与自定义函数同时使用：开启时，*-search 模型收到自定义函数会舍弃函数、保留搜索；关闭时保留客户端传来的工具，不再自动加入搜索。保存后立即生效。', type: 'bool' },
      { key: 'expose_search_variants', label: '模型列表展开搜索变体', desc: '默认开启。控制模型列表接口是否展开 *-search 变体；关闭后直接请求 *-search 模型仍可正常使用。保存后立即生效。', type: 'bool', defaultValue: true },
      {
        key: 'default_safety_threshold',
        label: '默认安全过滤阈值',
        desc: '默认 OFF。请求未显式提供安全设置时应用的默认安全过滤级别；保存后立即生效。',
        type: 'select',
        defaultValue: 'OFF',
        options: [
          { value: 'OFF', label: 'OFF（关闭过滤，默认）' },
          { value: 'BLOCK_NONE', label: 'BLOCK_NONE（不拦截）' },
          { value: 'BLOCK_ONLY_HIGH', label: 'BLOCK_ONLY_HIGH（仅拦截高风险）' },
          { value: 'BLOCK_MEDIUM_AND_ABOVE', label: 'BLOCK_MEDIUM_AND_ABOVE（拦截中高风险）' },
          { value: 'BLOCK_LOW_AND_ABOVE', label: 'BLOCK_LOW_AND_ABOVE（拦截低及以上风险）' },
          { value: 'UNSET', label: 'UNSET（使用上游默认策略）' },
        ],
      },
    ],
  },
  {
    title: '续接重试',
    icon: 'arrow_sync',
    fields: [
      { key: 'continuation_retry_enabled', label: '续接失败自动重试', desc: '默认开启。续接尚未收到生成数据时，遇到符合条件的 403 拒绝可自动补试；关闭不影响正常续接。保存后从下一次生成生效。', type: 'bool' },
      { key: 'limits.max_continuation_retries', label: '最大重试次数', desc: '默认 1 次，可设 0–16 次（0 等价不补试）。整条回答共享额外补试次数，不含每轮首次发送；关闭自动重试时保留此值。', type: 'number', min: 0, max: 16, enabledBy: 'continuation_retry_enabled', defaultValue: 1 },
    ],
  },
  {
    title: '账号冷却',
    icon: 'timer',
    fields: [
      { key: 'cooldown.enabled', label: '启用账号冷却', desc: '默认开启。关闭后不再写入临时冷却且选号立即跳过现有冷却，但仍保留手动禁用、登录失效与订阅等级限制；保存后立即生效。', type: 'bool', defaultValue: true },
      { key: 'cooldown.rate_limit_minute_seconds', label: '每分钟限流冷却', desc: '默认 60 秒，可设 0–86400 秒（0 表示该类不冷却）。上游返回明确的每分钟额度 429 时生效。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 60 },
      { key: 'cooldown.rate_limit_model_seconds', label: '模型限流冷却基数', desc: '默认 20 秒，可设 0–86400 秒（0 表示该类不冷却）。单账号模型级 429 按 1×/2×/4× 递增，成功一次即清零。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 20 },
      { key: 'cooldown.rate_limit_day_seconds', label: '每日限流冷却基数', desc: '默认 60 秒，可设 0–86400 秒（0 表示该类不冷却）。未触发日重置直冷时按 1×/1×/5×/5×/10× 递增。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 60 },
      { key: 'cooldown.daily_reset_cooldown_enabled', label: '日额度耗尽直冷至重置', desc: '默认开启。遇到每日额度 429 且本地估算今日额度已用尽时，直接冷却至太平洋时间零点重置。', type: 'bool', enabledBy: 'cooldown.enabled', defaultValue: true },
      { key: 'cooldown.permission_seconds', label: '临时 403 冷却', desc: '默认 300 秒，可设 0–86400 秒（0 表示该类不冷却）。上游返回临时权限拒绝时生效。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 300 },
      { key: 'cooldown.auth_seconds', label: '认证异常冷却', desc: '默认 300 秒，可设 0–86400 秒（0 表示该类不冷却）。可恢复的认证错误触发临时冷却，不影响已证实登录失效。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 300 },
      { key: 'cooldown.terms_seconds', label: '需同意条款冷却', desc: '默认 3600 秒，可设 0–86400 秒（0 表示该类不冷却）。账号触发 AI Studio 条款确认提示时的临时冷却时长。', type: 'number', min: 0, max: 86400, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 3600 },
      { key: 'cooldown.respect_retry_after', label: '尊重上游 Retry-After', desc: '默认开启。优先采纳上游返回的 Retry-After 或 RetryInfo 建议时长，可缩短或延长限流冷却（下限 5 秒）。', type: 'bool', enabledBy: 'cooldown.enabled', defaultValue: true },
      { key: 'cooldown.probe_interval_seconds', label: '全员冷却探针间隔', desc: '默认 20 秒，可设 0–3600 秒（0 表示关闭）。全部可用账号处于临时冷却时，每隔此时间放行最早到期的账号试探恢复。', type: 'number', min: 0, max: 3600, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 20 },
      { key: 'cooldown.congestion_window_seconds', label: '上游拥塞关联窗口', desc: '默认 30 秒，可设 0–300 秒（0 表示关闭）。窗口内出现 503/429 混出或跨账号模糊 429 时判定为上游拥塞，避免连坐误冷却。', type: 'number', min: 0, max: 300, unit: 's', enabledBy: 'cooldown.enabled', defaultValue: 30 },
    ],
  },
  {
    title: '网络',
    icon: 'globe',
    fields: [
      { key: 'bind', label: '监听地址', desc: '默认 127.0.0.1；改为 0.0.0.0 会对局域网开放。', type: 'text', restart: true },
      { key: 'port', label: '端口', desc: '默认 18451。', type: 'number', restart: true, min: 1, max: 65535 },
      { key: 'proxy', label: '上游代理', desc: '浏览器访问 Google 以及服务端下载请求中的远程图片时使用的代理，例如 http://127.0.0.1:7890。凭据显示为 ***，修改时需完整重填。浏览器不能直接使用带用户名密码的代理，需要开启下面的「本机转发代理」。', type: 'text', restart: true, placeholder: '不使用代理' },
      { key: 'browser_proxy_relay', label: '本机转发代理', desc: '默认关闭。开启后浏览器改为连接 ais2api 在本机开的转发代理，由它向上游代理认证，支持 http:// 和 socks5:// 代理，带不带用户名密码都可以；凭据只留在 ais2api 进程里。转发只允许访问 443 端口。', type: 'bool', restart: true },
    ],
  },
  {
    title: '浏览器与存储',
    icon: 'desktop',
    fields: [
      {
        key: 'default_account_backend',
        label: '默认账号后端',
        desc: '默认 auto。新导入账号或设置为「自动」的账号默认采用的浏览器后端；保存后立即生效。',
        type: 'select',
        defaultValue: 'auto',
        options: [
          { value: 'auto', label: '自动（auto，按平台默认并支持故障切换）' },
          { value: 'spidermonkey', label: 'SpiderMonkey（轻量内嵌引擎）' },
          { value: 'camoufox', label: 'Camoufox（完整 Firefox 浏览器）' },
        ],
      },
      { key: 'backend_failover_seconds', label: '后端故障切换时长', desc: '默认 21600 秒（6 小时），可设 0–604800 秒（0 表示禁用自动切换）。自动模式下后端异常时临时切换到备用后端的持续时长；保存后立即生效。', type: 'number', min: 0, max: 604800, unit: 's', defaultValue: 21600 },
      { key: 'headless', label: '无头模式', desc: '关闭后会显示浏览器窗口，便于排查登录问题。', type: 'bool', restart: true },
      { key: 'browser_executable', label: '浏览器路径', desc: '可选自定义 Camoufox 可执行文件路径；留空则自动使用打包或 setup 安装的 Camoufox。', type: 'text', restart: true, placeholder: '自动检测' },
      { key: 'data_dir', label: '数据目录', desc: '数据库、日志、浏览器资料所在目录。相对路径以配置文件所在目录为基准。', type: 'text', restart: true },
      { key: 'browser_idle_seconds', label: '空闲时回收浏览器', desc: '激进的内存优化，0 表示关闭（默认）。连续这么多秒没有任何请求时关闭浏览器以释放内存，关闭前会写回 Cookie；之后的第一个请求需要重新启动浏览器、打开页面并引导，会明显变慢。可设为 10–86400 秒，建议不低于 600。保存后立即生效。', type: 'number', min: 0, max: 86400, unit: 's' },
      { key: 'request_retention_days', label: '请求记录保留天数', desc: '默认 90 天，可设 1–3650 天。超过保留期限的历史请求明细会被自动清理；保存后立即生效。', type: 'number', min: 1, max: 3650, unit: 'days', defaultValue: 90 },
    ],
  },
  {
    title: '日志',
    icon: 'document_text',
    fields: [
      {
        key: 'logging.level',
        label: '日志级别',
        desc: '默认 info。控制写入持久化日志与控制台输出的最低级别；临时排障可在「日志」或「诊断」页开启限时调试日志（开关仅在内存生效、到期自动恢复，不修改 config.json；期间产生的日志仍会写入日志文件）。保存后立即生效。',
        type: 'select',
        defaultValue: 'info',
        options: [
          { value: 'debug', label: 'debug（调试）' },
          { value: 'info', label: 'info（信息，默认）' },
          { value: 'warn', label: 'warn（警告）' },
          { value: 'error', label: 'error（仅错误）' },
        ],
      },
      {
        key: 'logging.http_audit',
        label: 'HTTP 请求审计',
        desc: '默认 errors。控制写入结构化日志的 HTTP 请求范围：off 关闭审计，errors 仅记录错误与管理写操作，all 记录全部请求。保存后立即生效。',
        type: 'select',
        defaultValue: 'errors',
        options: [
          { value: 'off', label: 'off（关闭）' },
          { value: 'errors', label: 'errors（仅错误与管理写操作，默认）' },
          { value: 'all', label: 'all（全部请求）' },
        ],
      },
      {
        key: 'logging.rotate_mb',
        label: '单文件轮转上限',
        desc: '默认 8 MiB，可设 1–128 MiB。结构化日志达到此体积后自动轮转归档；保存后立即生效。',
        type: 'number',
        min: 1,
        max: 128,
        unit: 'mb',
        defaultValue: 8,
      },
      {
        key: 'logging.keep_files',
        label: '保留归档文件数',
        desc: '默认 2 个，可设 1–10 个。轮转后保留的历史归档数量，超出自动清理；保存后立即生效。',
        type: 'number',
        min: 1,
        max: 10,
        defaultValue: 2,
      },
      {
        key: 'logging.mirror_to_service_log',
        label: '镜像写入 service.log',
        desc: '默认关闭，避免后台运行重定向标准输出时与 service.log 重复双写；仅在确需保留额外副本时开启。保存后立即生效。',
        type: 'bool',
        defaultValue: false,
      },
    ],
  },
  {
    title: '镜像与远程目录',
    icon: 'arrow_download',
    fields: [
      { key: 'downloads.github_mirror', label: 'GitHub 下载镜像', desc: '留空直连 GitHub；可填 https://... 或私网/回环 http://...（不含账密、查询参数与片段，支持前缀拼接或 {url} 模板），下载仍强制校验 SHA-256；保存后立即生效。', type: 'text', placeholder: '留空直连，如 https://mirror.example.com/', defaultValue: '' },
      { key: 'catalogs.pricing_url', label: '价格目录地址', desc: '远程模型价格 JSON 地址；留空（""）进入离线模式，仅使用内嵌快照且不再联网刷新；允许 https:// 或私网/回环 http://；保存后立即生效。', type: 'text', placeholder: '留空进入离线模式（仅使用内嵌快照）', defaultValue: DEFAULT_PRICING_URL },
      { key: 'catalogs.quota_url', label: '额度目录地址', desc: '远程订阅等级额度 JSON 地址；留空（""）进入离线模式，仅使用内嵌快照且不再联网刷新；允许 https:// 或私网/回环 http://；保存后立即生效。', type: 'text', placeholder: '留空进入离线模式（仅使用内嵌快照）', defaultValue: DEFAULT_QUOTA_URL },
    ],
  },
  {
    title: '队列与超时',
    icon: 'timer',
    fields: [
      { key: 'limits.max_connections', label: '最大并发连接数', desc: '默认 32，可设 1–1024。服务端同时受理的 HTTP 连接上限；保存后立即生效。', type: 'number', min: 1, max: 1024, defaultValue: 32 },
      { key: 'limits.http_read_seconds', label: 'HTTP 读取超时', desc: '默认 30 秒，可设 1–3600 秒。等待客户端发送完整请求的最长时间；保存后立即生效。', type: 'number', min: 1, max: 3600, unit: 's', defaultValue: 30 },
      { key: 'limits.queue_size', label: '队列长度', desc: '同时排队等待的最大请求数。', type: 'number', min: 1, max: 4096 },
      { key: 'limits.queue_seconds', label: '排队超时', desc: '请求在队列中等待的最长时间。', type: 'number', min: 1, max: U32, unit: 's' },
      { key: 'limits.response_header_seconds', label: '响应头超时', desc: '等待上游返回生成响应头的最长时间。保存后立即生效。', type: 'number', min: 1, max: U32, unit: 's' },
      { key: 'limits.generation_seconds', label: '生成超时', desc: '单次生成的最长时间。保存后立即生效。', type: 'number', min: 1, max: U32, unit: 's' },
      { key: 'nonstream_keepalive_seconds', label: '非流式保活', desc: '0 表示关闭（默认）。经过反向代理时，非流式请求等待过久可能被代理断开：开启后，等待超过这么多秒仍没有结果就先返回 200，之后每隔这么多秒写一个换行，结果就绪后再写入 JSON 正文；之后出现的错误也写在 200 的正文里。可设为 1–120 秒，建议 10。保存后立即生效。', type: 'number', min: 0, max: 120, unit: 's' },
      { key: 'limits.stream_idle_seconds', label: '流空闲超时', desc: '流式响应两次输出之间允许的最长间隔。保存后立即生效。', type: 'number', min: 1, max: U32, unit: 's' },
      { key: 'limits.max_attempts', label: '最大尝试次数', desc: '失败时切换账号重试的次数上限。', type: 'number', min: 1, max: 16 },
    ],
  },
  {
    title: '传输限额',
    icon: 'database',
    fields: [
      { key: 'limits.request_bytes', label: '请求体上限', desc: '单个 HTTP 请求体的最大字节数（最大 64 MiB）。', type: 'number', min: 1, max: 64 * 1024 * 1024, unit: 'bytes' },
      { key: 'limits.object_bytes', label: '对象上限', desc: '内联媒体与非流式响应的单对象上限。保存后立即生效。', type: 'number', min: 1, max: U32, unit: 'bytes' },
      { key: 'limits.relay_bytes', label: '中继块上限', desc: '浏览器桥接每次转发的数据块大小，不得大于对象上限。保存后立即生效。', type: 'number', min: 1, max: U32, unit: 'bytes' },
      { key: 'limits.admission_memory_bytes', label: '准入内存上限', desc: '默认 256 MiB，可设 1 MiB–4 GiB 且不得小于请求体上限（request_bytes）。限制在途请求占用的总缓冲内存；保存后立即生效。', type: 'number', min: 1048576, max: U32, unit: 'bytes', defaultValue: 268435456 },
      { key: 'limits.tool_registry_size', label: '工具签名缓存上限', desc: '默认 4096，可设 64–65536。跨轮次工具调用签名 LRU 缓存条目上限；保存后立即生效。', type: 'number', min: 64, max: 65536, defaultValue: 4096 },
    ],
  },
  {
    title: 'Cookie 导入',
    icon: 'arrow_upload',
    fields: [
      { key: 'cookie_import_max_accounts', label: '单次最多账号数', desc: '未指定 authuser 时依次探测的账号索引数量。', type: 'number', min: 1, max: 32 },
      { key: 'cookie_import_timeout_seconds', label: '导入超时', desc: '单次导入验证的最长时间。', type: 'number', min: 1, max: 240, unit: 's' },
    ],
  },
]

const proxyPoolFields: FieldDef[] = [
  {
    key: 'proxy_pool.enabled',
    label: '启用代理池',
    desc: '默认关闭。开启后按账号粘性或固定分配代理池出口，未启用时账号跟随全局上游代理（固定直连除外）；保存后立即生效。',
    type: 'bool',
    defaultValue: false,
  },
  {
    key: 'proxy_pool.failover_policy',
    label: '故障切换策略',
    desc: '默认 strict。strict 模式下绑定节点不可用时直接报错，严格保证单账号单出口 IP；sticky_failover 模式下临时切换至其他健康节点并保留原绑定，原节点恢复后切回。保存后立即生效。',
    type: 'select',
    defaultValue: 'strict',
    options: [
      { value: 'strict', label: 'strict（严格单 IP 绑定）' },
      { value: 'sticky_failover', label: 'sticky_failover（粘性故障切换）' },
    ],
  },
  {
    key: 'proxy_pool.health_check_interval_seconds',
    label: '定期健康检查间隔',
    desc: '默认 300 秒，设为 0 关闭定期后台探测，开启时可设 30–86400 秒；保存后立即生效。',
    type: 'number',
    min: 0,
    max: 86400,
    unit: 's',
    defaultValue: 300,
  },
  {
    key: 'proxy_pool.health_check_timeout_seconds',
    label: '健康检查超时',
    desc: '默认 10 秒，可设 1–60 秒。每次主动健康检查等待代理响应的最长时间。',
    type: 'number',
    min: 1,
    max: 60,
    unit: 's',
    defaultValue: 10,
  },
  {
    key: 'proxy_pool.health_check_url',
    label: '健康检查地址',
    desc: '默认 https://www.gstatic.com/generate_204。主动健康检查探测的 URL，仅允许 https:// 或本机/私网 http://，不能包含凭据或片段 (#)。',
    type: 'text',
    placeholder: DEFAULT_HEALTH_CHECK_URL,
    defaultValue: DEFAULT_HEALTH_CHECK_URL,
  },
  {
    key: 'proxy_pool.failure_threshold',
    label: '连续失败阈值',
    desc: '默认 3 次，可设 1–20 次。连续失败达到此次数后将节点标记为不可用。',
    type: 'number',
    min: 1,
    max: 20,
    defaultValue: 3,
  },
  {
    key: 'proxy_pool.recovery_seconds',
    label: '不可用恢复时长',
    desc: '默认 300 秒，可设 10–86400 秒。节点被标记为不可用后，经过此时长重新允许尝试恢复。',
    type: 'number',
    min: 10,
    max: 86400,
    unit: 's',
    defaultValue: 300,
  },
]

const allFieldDefs: FieldDef[] = [...groups.flatMap((g) => g.fields), ...proxyPoolFields]

interface ProxyDraft {
  key: number
  id: string
  name: string
  url: string
  enabled: boolean
  relay: boolean | null
}
let nextProxyKey = 1

const view = ref<ConfigView | null>(null)
const base = ref<Config>({})
const form = reactive<Record<string, unknown>>({})
const proxyEntries = ref<ProxyDraft[]>([])
const proxyStatus = ref<ProxyPoolStatus | null>(null)
const proxyCheckBusy = ref<string | null>(null)
const proxyCheckError = ref('')
const aliases = ref<{ from: string; to: string }[]>([])
const origins = ref<string[]>([])
const apiOriginsText = ref('')
const adminHttpEnabled = ref(true)
const configuredModelsText = ref('')
const modelDefaultsText = ref('')
const tierQuotasText = ref('')
const secrets = reactive({ admin_key: '', cookie_import_key: '', clearCookieKey: false })
const loading = ref(true)
const loadError = ref('')
const saving = ref(false)
const validation = ref<{ ok: boolean; message: string } | null>(null)

function hasRedactedProxyCredentials(raw: string): boolean {
  const proxy = raw.trim()
  const schemeIdx = proxy.indexOf('://')
  const begin = schemeIdx === -1 ? 0 : schemeIdx + 3
  const rest = proxy.slice(begin)
  const end = rest.search(/[/?#]/)
  const authority = end === -1 ? rest : rest.slice(0, end)
  const at = authority.lastIndexOf('@')
  return at !== -1 && authority.slice(0, at) === '***'
}

interface ParsedProxyUrl {
  scheme: string
  host: string
  port: number
  usernameBytes: number
  passwordBytes: number
  credentials: boolean
}

function parseHexNibble(byte: number): number {
  if (byte >= 0x30 && byte <= 0x39) return byte - 0x30
  if (byte >= 0x41 && byte <= 0x46) return byte - 0x41 + 10
  if (byte >= 0x61 && byte <= 0x66) return byte - 0x61 + 10
  return -1
}

function decodePercentBytes(value: string): Uint8Array | null {
  const out: number[] = []
  const encoded = utf8Encoder.encode(value)
  for (let i = 0; i < encoded.length; i++) {
    if (encoded[i] !== 0x25) {
      out.push(encoded[i])
      continue
    }
    if (i + 2 >= encoded.length) return null
    const hi = parseHexNibble(encoded[i + 1])
    const lo = parseHexNibble(encoded[i + 2])
    if (hi < 0 || lo < 0) return null
    out.push((hi << 4) | lo)
    i += 2
  }
  return new Uint8Array(out)
}

/** Mirrors backend `parse_proxy` (include/ais2api/proxy.hpp): supports standard proxy schemes and bare host[:port] (as HTTP). */
function parseProxyUrl(raw: string): { parsed?: ParsedProxyUrl; error?: string } {
  let text = raw.trim()
  let scheme = 'http'
  const separator = text.indexOf('://')
  if (separator !== -1) {
    scheme = text.slice(0, separator).toLowerCase()
    text = text.slice(separator + 3)
  }
  if (!PROXY_SCHEMES.has(scheme)) {
    return { error: '协议仅支持 http://、https://、socks4://、socks4a://、socks5://、socks5h:// 或省略协议（默认 http）' }
  }
  const restIdx = text.search(/[/?#]/)
  let authority = restIdx === -1 ? text : text.slice(0, restIdx)
  const rest = restIdx === -1 ? '' : text.slice(restIdx)
  if (rest && rest !== '/') {
    return { error: '代理地址不能包含路径、查询参数 (?) 或片段 (#)' }
  }
  let credentials = false
  let usernameBytes = 0
  let passwordBytes = 0
  const at = authority.lastIndexOf('@')
  if (at !== -1) {
    const userinfo = authority.slice(0, at)
    const colon = userinfo.indexOf(':')
    const rawUser = colon === -1 ? userinfo : userinfo.slice(0, colon)
    const rawPass = colon === -1 ? '' : userinfo.slice(colon + 1)
    const decodedUser = decodePercentBytes(rawUser)
    const decodedPass = decodePercentBytes(rawPass)
    if (!decodedUser || !decodedPass) return { error: '凭据中的百分号转义 (%XX) 格式无效' }
    usernameBytes = decodedUser.length
    passwordBytes = decodedPass.length
    credentials = true
    authority = authority.slice(at + 1)
  }
  let host = ''
  let portText = ''
  if (authority.startsWith('[')) {
    const end = authority.indexOf(']')
    if (end === -1 || end === 1) return { error: 'IPv6 主机格式无效' }
    host = authority.slice(1, end)
    if (!/^[0-9A-Fa-f:.]+$/.test(host)) return { error: 'IPv6 主机包含非法字符' }
    const after = authority.slice(end + 1)
    if (after) {
      if (!after.startsWith(':') || after.length === 1) return { error: '端口格式无效' }
      portText = after.slice(1)
    }
  } else {
    const colon = authority.indexOf(':')
    host = colon === -1 ? authority : authority.slice(0, colon)
    if (colon !== -1) {
      portText = authority.slice(colon + 1)
      if (!portText) return { error: '端口不能为空' }
    }
    if (!host || host.length > 253 || !/^[A-Za-z0-9._-]+$/.test(host)) {
      return { error: '主机名格式无效' }
    }
  }
  let port = scheme === 'http' ? 80 : scheme === 'https' ? 443 : 1080
  if (portText) {
    if (!/^[0-9]+$/.test(portText)) return { error: '端口必须为 1–65535 的整数' }
    port = Number(portText)
    if (!Number.isInteger(port) || port < 1 || port > 65535) return { error: '端口必须为 1–65535 的整数' }
  }
  return { parsed: { scheme, host, port, usernameBytes, passwordBytes, credentials } }
}

function normalizeProxyEntries(list: readonly Partial<ProxyPoolEntry>[]): ProxyPoolEntry[] {
  return list.map((entry) => ({
    id: (entry.id ?? '').trim(),
    name: (entry.name ?? '').trim(),
    url: (entry.url ?? '').trim(),
    enabled: entry.enabled ?? true,
    relay: entry.relay ?? null,
  }))
}

function read(config: Config, key: string): unknown {
  if (key.startsWith('limits.')) return config.limits?.[key.slice(7) as keyof Limits]
  if (key.startsWith('cooldown.')) return config.cooldown?.[key.slice(9) as keyof CooldownConfig]
  if (key.startsWith('logging.')) return config.logging?.[key.slice(8) as keyof LoggingConfig]
  if (key.startsWith('downloads.')) return config.downloads?.[key.slice(10) as keyof DownloadsConfig]
  if (key.startsWith('catalogs.')) return config.catalogs?.[key.slice(9) as keyof CatalogsConfig]
  if (key.startsWith('proxy_pool.')) return config.proxy_pool?.[key.slice(11) as ProxyPoolScalarKey]
  return config[key as keyof Config]
}

function fieldDefault(field: FieldDef): unknown {
  if (field.defaultValue !== undefined) return field.defaultValue
  return field.type === 'bool' ? false : ''
}

function baseline(config: Config, field: FieldDef): unknown {
  return read(config, field.key) ?? fieldDefault(field)
}

const isDisabled = (field: FieldDef) => field.enabledBy !== undefined && !form[field.enabledBy]

const pretty = (value: unknown) => JSON.stringify(value ?? null, null, 2)

function fill(config: Config) {
  base.value = config
  for (const field of allFieldDefs) form[field.key] = baseline(config, field)
  proxyEntries.value = normalizeProxyEntries(config.proxy_pool?.proxies ?? []).map((entry) => ({
    key: nextProxyKey++,
    ...entry,
  }))
  proxyCheckError.value = ''
  aliases.value = Object.entries(config.model_aliases ?? {}).map(([from, to]) => ({ from, to }))
  origins.value = [...(config.admin_origins ?? [])]
  apiOriginsText.value = (config.api_origins ?? []).join('\n')
  adminHttpEnabled.value = config.admin_http_enabled ?? true
  configuredModelsText.value = pretty(config.configured_models ?? [])
  modelDefaultsText.value = pretty(config.model_defaults ?? {})
  tierQuotasText.value = pretty(config.tier_quotas ?? {})
  secrets.admin_key = ''
  secrets.cookie_import_key = ''
  secrets.clearCookieKey = false
  validation.value = null
}

async function loadProxyStatus() {
  try {
    const next = await api.get<ProxyPoolStatus>('/proxies')
    proxyStatus.value = next && Array.isArray(next.proxies) ? next : null
  } catch {
    // Keep configuration editing functional even if /proxies is unavailable.
  }
}

async function load() {
  try {
    const [cfg] = await Promise.all([api.get<ConfigView>('/config'), loadProxyStatus()])
    view.value = cfg
    // Later patches build on the pending configuration when one is saved.
    fill(view.value.saved_config ?? view.value.config)
    loadError.value = ''
  } catch (e) {
    loadError.value = describeError(e)
  } finally {
    loading.value = false
  }
}
onMounted(load)

// ---------- Patch construction ----------
const jsonErrors = computed(() => {
  const errors: Record<string, string> = {}
  try {
    if (!Array.isArray(JSON.parse(configuredModelsText.value))) errors.configured_models = '必须是数组'
  } catch {
    errors.configured_models = 'JSON 格式无效'
  }
  try {
    const v = JSON.parse(modelDefaultsText.value)
    if (!v || typeof v !== 'object' || Array.isArray(v)) errors.model_defaults = '必须是对象'
  } catch {
    errors.model_defaults = 'JSON 格式无效'
  }
  try {
    const v = JSON.parse(tierQuotasText.value)
    if (!v || typeof v !== 'object' || Array.isArray(v)) errors.tier_quotas = '必须是对象'
  } catch {
    errors.tier_quotas = 'JSON 格式无效'
  }
  return errors
})

const ORIGIN = /^https?:\/\/(?:\[[0-9A-Fa-f:]+\]|[A-Za-z0-9](?:[A-Za-z0-9.-]*[A-Za-z0-9.])?)(?::[0-9]{1,5})?$/

function isValidOrigin(origin: string): boolean {
  if (!ORIGIN.test(origin)) return false
  const portMatch = /:([0-9]{1,5})$/.exec(origin)
  if (portMatch) {
    const port = Number(portMatch[1])
    if (port < 1 || port > 65535) return false
  }
  return true
}

function isPrivateOrLoopbackHost(host: string): boolean {
  const lower = host.toLowerCase()
  if (lower === 'localhost') return true
  const bare = lower.startsWith('[') && lower.endsWith(']') ? lower.slice(1, -1) : lower
  const v4 = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(bare)
  if (v4) {
    const parts = v4.slice(1).map(Number)
    if (parts.some((n) => n > 255)) return false
    const [a, b] = parts
    return (
      a === 127 ||
      a === 10 ||
      (a === 172 && b >= 16 && b <= 31) ||
      (a === 192 && b === 168) ||
      (a === 169 && b === 254)
    )
  }
  if (bare === '::1') return true
  if (bare.startsWith('::ffff:')) {
    const mapped = bare.slice(7)
    if (isPrivateOrLoopbackHost(mapped)) return true
    const hex = /^([0-9a-f]{1,4}):([0-9a-f]{1,4})$/.exec(mapped)
    if (hex) {
      const hi = parseInt(hex[1], 16)
      const a = (hi >> 8) & 0xff
      const b = hi & 0xff
      return (
        a === 127 ||
        a === 10 ||
        (a === 172 && b >= 16 && b <= 31) ||
        (a === 192 && b === 168) ||
        (a === 169 && b === 254)
      )
    }
  }
  const firstGroup = /^([0-9a-f]{1,4}):/.exec(bare)
  if (firstGroup) {
    const n = parseInt(firstGroup[1], 16)
    if ((n & 0xfe00) === 0xfc00 || (n & 0xffc0) === 0xfe80) return true
  }
  return false
}

function validateRemoteUrl(raw: string, allowQuery: boolean): string {
  if (!raw) return ''
  if (raw.length > 2048) return 'URL 长度不能超过 2048'
  if (!raw.startsWith('https://') && !raw.startsWith('http://')) return '仅支持小写 https:// 或私网/回环 http://'
  if (/[\x00-\x20\x7f-\uffff\\]/.test(raw)) return '不能包含空白、非 ASCII、反斜杠或控制字符'
  if (raw.includes('#')) return '不能包含片段 (#)'
  if (!allowQuery && raw.includes('?')) return '不能包含查询参数 (?)'
  const schemeEnd = raw.indexOf('://')
  const afterScheme = raw.slice(schemeEnd + 3)
  const authority = afterScheme.split(/[/?#]/, 1)[0] ?? ''
  if (!authority || authority.includes('@') || authority.includes('*')) return '不能包含用户名、密码或通配符'
  let parsed: URL
  try {
    parsed = new URL(raw)
  } catch {
    return 'URL 格式无效'
  }
  if (parsed.username || parsed.password) return '不能包含用户名或密码'
  if (!parsed.hostname) return '缺少主机名'
  if (raw.startsWith('https://')) return ''
  return isPrivateOrLoopbackHost(parsed.hostname) ? '' : '公网地址必须使用 https://，http:// 仅允许本机或私网地址'
}

function fieldError(field: FieldDef): string {
  const value = form[field.key]
  if (field.type === 'bool') return ''
  if (field.type === 'select') {
    return field.options && !field.options.some((o) => o.value === value) ? '请选择有效选项' : ''
  }
  if (field.type === 'text') {
    const raw = String(value ?? '')
    if ((field.key === 'bind' || field.key === 'data_dir') && !raw.trim()) return '不能为空'
    if (field.key === 'downloads.github_mirror') return validateRemoteUrl(raw, false)
    if (field.key === 'catalogs.pricing_url' || field.key === 'catalogs.quota_url') return validateRemoteUrl(raw, true)
    if (field.key === 'proxy_pool.health_check_url') return !raw.trim() ? '不能为空' : validateRemoteUrl(raw, true)
    return ''
  }
  if (value === '' || typeof value !== 'number' || !Number.isInteger(value)) return '请输入整数'
  if (field.min !== undefined && value < field.min) return `不能小于 ${field.min}`
  if (field.max !== undefined && value > field.max) return `不能大于 ${field.max}`
  if (field.key === 'browser_idle_seconds' && value > 0 && value < 10) return '0 表示关闭，开启时不能小于 10'
  if (field.key === 'proxy_pool.health_check_interval_seconds' && value > 0 && value < 30) return '0 表示关闭，开启时不能小于 30'
  if (field.key === 'limits.relay_bytes') {
    const objectBytes = form['limits.object_bytes']
    if (typeof objectBytes === 'number' && Number.isInteger(objectBytes) && value > objectBytes) return '不能大于对象上限 (object_bytes)'
  }
  if (field.key === 'limits.admission_memory_bytes') {
    const requestBytes = form['limits.request_bytes']
    if (typeof requestBytes === 'number' && Number.isInteger(requestBytes) && value < requestBytes) return '不能小于请求体上限 (request_bytes)'
  }
  return ''
}

const originErrors = computed(() => origins.value.map((o) => (o && !isValidOrigin(o) ? '格式应为 http(s)://主机[:端口]，不含路径' : '')))
const parsedApiOrigins = computed(() =>
  apiOriginsText.value
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter(Boolean),
)
const apiOriginsError = computed(() => {
  const bad = parsedApiOrigins.value.find((o) => o !== '*' && !isValidOrigin(o))
  return bad ? `无效来源 "${bad}"：应为 * 或 http(s)://主机[:端口]（不含路径）` : ''
})
const secretPattern = /^[!-~]*$/
const adminKeyError = computed(() => {
  const key = secrets.admin_key
  if (!key) return ''
  if (!secretPattern.test(key)) return '仅支持可见 ASCII 字符，不含空格'
  if (key.length < 8 || key.length > 4096) return '管理密钥需为 8–4096 个字符'
  if (key === 'admin') return '不能使用默认密钥 admin'
  return ''
})

const baseProxies = computed(() => normalizeProxyEntries(base.value.proxy_pool?.proxies ?? []))
const baseProxiesById = computed(() => new Map(baseProxies.value.map((entry) => [entry.id, entry])))
const liveProxies = computed(() => normalizeProxyEntries(view.value?.config.proxy_pool?.proxies ?? []))
const liveProxiesById = computed(() => new Map(liveProxies.value.map((entry) => [entry.id, entry])))
const proxyStatusById = computed(() => new Map((proxyStatus.value?.proxies ?? []).map((item) => [item.id, item])))
const liveHasEnabledProxies = computed(() => liveProxies.value.some((entry) => entry.enabled))
const proxiesChanged = computed(
  () => JSON.stringify(normalizeProxyEntries(proxyEntries.value)) !== JSON.stringify(baseProxies.value),
)
const hasPendingLiveProxyDiff = computed(
  () => JSON.stringify(normalizeProxyEntries(proxyEntries.value)) !== JSON.stringify(liveProxies.value),
)
const canCheckAllProxies = computed(
  () => liveHasEnabledProxies.value && !proxiesChanged.value && !hasPendingLiveProxyDiff.value,
)
const checkAllTooltip = computed(() => {
  if (!liveHasEnabledProxies.value) return '请先保存至少一个已启用的代理节点'
  if (proxiesChanged.value) return '有未保存的代理修改，请先保存后再检测'
  if (hasPendingLiveProxyDiff.value) return '待生效配置与当前运行配置存在代理差异，请重启服务后再检测'
  return '立即检测全部已启用的代理节点'
})
const proxyPoolSummary = computed(() => {
  const list = proxyStatus.value?.proxies ?? []
  if (!list.length) return ''
  let enabled = 0
  let healthy = 0
  let degraded = 0
  let unhealthy = 0
  for (const item of list) {
    if (item.enabled) enabled++
    if (item.status === 'healthy') healthy++
    else if (item.status === 'degraded') degraded++
    else if (item.status === 'unhealthy') unhealthy++
  }
  const parts = [`健康 ${healthy} / 已启用 ${enabled}`]
  if (degraded > 0) parts.push(`降级 ${degraded}`)
  if (unhealthy > 0) parts.push(`不可用 ${unhealthy}`)
  return parts.join(' · ')
})
const proxyPoolLimitError = computed(() =>
  proxyEntries.value.length > MAX_PROXY_ENTRIES ? `代理节点最多 ${MAX_PROXY_ENTRIES} 个` : '',
)
const proxyEntryErrors = computed(() => {
  const idCounts = new Map<string, number>()
  for (const entry of proxyEntries.value) {
    const id = entry.id.trim()
    if (id) idCounts.set(id, (idCounts.get(id) ?? 0) + 1)
  }
  const effectiveGlobalRelay = Boolean(form.browser_proxy_relay)
  return proxyEntries.value.map((entry) => {
    const id = entry.id.trim()
    const name = entry.name.trim()
    const url = entry.url.trim()
    let idError = ''
    if (!id) idError = '节点 ID 不能为空'
    else if (id.length > 64) idError = 'ID 长度不能超过 64'
    else if (!PROXY_ID_PATTERN.test(id)) idError = '仅支持 ASCII 字母、数字、.、_ 和 -'
    else if (RESERVED_PROXY_IDS.has(id.toLowerCase())) idError = '不能使用保留 ID（auto、direct、global）'
    else if ((idCounts.get(id) ?? 0) > 1) idError = '节点 ID 不能重复'

    let nameError = ''
    if (utf8Encoder.encode(name).length > 128) nameError = '名称不能超过 128 字节'

    let urlError = ''
    if (!url) urlError = '代理地址不能为空'
    else if (url.length > 2048) urlError = '地址长度不能超过 2048'
    else if (/\s/.test(url)) urlError = '地址不能包含空白字符'
    else {
      const saved = id ? baseProxiesById.value.get(id) : undefined
      const redacted = hasRedactedProxyCredentials(url)
      const preservingRedacted = Boolean(redacted && saved && saved.url === url)
      if (redacted && !preservingRedacted) {
        urlError = '不能保存脱敏占位符 ***@；新增节点或修改主机/端口时请填写完整 URL'
      } else {
        const result = parseProxyUrl(url)
        if (!result.parsed) {
          urlError = result.error ?? '代理地址格式无效'
        } else {
          const effectiveRelay = entry.enabled && (entry.relay === true || (entry.relay === null && effectiveGlobalRelay))
          if (effectiveRelay) {
            const { scheme, credentials, usernameBytes, passwordBytes } = result.parsed
            if (scheme !== 'http' && scheme !== 'socks5' && scheme !== 'socks5h') {
              urlError = '启用本机转发代理 (relay) 时仅支持 http://、socks5:// 或 socks5h:// 代理'
            } else if (
              (scheme === 'socks5' || scheme === 'socks5h') &&
              !preservingRedacted &&
              (usernameBytes > 255 || passwordBytes > 255 || (credentials && usernameBytes === 0))
            ) {
              urlError = 'SOCKS5 转发代理的用户名不能为空，且用户名与密码各自不能超过 255 字节'
            }
          }
        }
      }
    }
    return { id: idError, name: nameError, url: urlError }
  })
})

const proxyRows = computed(() =>
  proxyEntries.value.map((entry, index) => {
    const id = entry.id.trim()
    const url = entry.url.trim()
    const saved = id ? baseProxiesById.value.get(id) : undefined
    const live = id ? liveProxiesById.value.get(id) : undefined
    const runtime: ProxyNodeStatus | undefined = id ? proxyStatusById.value.get(id) : undefined
    const preservingCredentials = Boolean(saved && hasRedactedProxyCredentials(url) && saved.url === url)
    const hasCredentials = Boolean(runtime?.has_credentials || preservingCredentials)
    const canCheck = Boolean(live && live.enabled && entry.enabled && live.url === url)
    const checkTooltip = !saved
      ? '请先保存配置后再检测新增节点'
      : !live
        ? '该节点尚未在当前运行配置中生效，请重启服务后再检测'
        : !entry.enabled || !live.enabled
          ? '请先启用并保存该节点后再检测'
          : live.url !== url
            ? '有未保存的代理修改，请先保存后再检测'
            : '立即检测此节点连通性'
    return {
      entry,
      index,
      id,
      saved: Boolean(saved),
      runtime,
      statusMeta: proxyStatusMeta(runtime?.status),
      preservingCredentials,
      hasCredentials,
      canCheck,
      checkTooltip,
      error: proxyEntryErrors.value[index] ?? { id: '', name: '', url: '' },
    }
  }),
)

const relaySelectValue = (relay: boolean | null): 'inherit' | 'true' | 'false' =>
  relay === null ? 'inherit' : relay ? 'true' : 'false'
const parseRelaySelect = (value: string): boolean | null =>
  value === 'true' ? true : value === 'false' ? false : null

function addProxyEntry() {
  if (proxyEntries.value.length >= MAX_PROXY_ENTRIES) return
  proxyEntries.value.push({
    key: nextProxyKey++,
    id: '',
    name: '',
    url: '',
    enabled: true,
    relay: null,
  })
}

async function removeProxyEntry(index: number) {
  const entry = proxyEntries.value[index]
  if (!entry) return
  const id = entry.id.trim()
  const runtime = id ? proxyStatusById.value.get(id) : undefined
  if (runtime && runtime.bound_accounts > 0) {
    const ok = await confirm({
      title: '移除已绑定账号的代理节点',
      message: `节点「${id}」当前绑定了 ${runtime.bound_accounts} 个账号。移除并保存后，固定绑定到此节点的账号在 strict 模式下将因节点缺失而无法使用，需在「账号」页重新分配出口代理。确定移除？`,
      confirmText: '移除',
      danger: true,
    })
    if (!ok) return
  }
  const current = proxyEntries.value.findIndex((e) => e.key === entry.key)
  if (current >= 0) proxyEntries.value.splice(current, 1)
}

async function checkAllProxies() {
  if (proxyCheckBusy.value || !canCheckAllProxies.value) return
  proxyCheckBusy.value = '__all__'
  proxyCheckError.value = ''
  try {
    const next = await api.post<ProxyPoolStatus>('/proxies/check', {})
    if (next && Array.isArray(next.proxies)) proxyStatus.value = next
    const list = next?.proxies ?? []
    const enabled = list.filter((item) => item.enabled)
    const healthy = enabled.filter((item) => item.status === 'healthy').length
    const degraded = enabled.filter((item) => item.status === 'degraded').length
    const unhealthy = enabled.filter((item) => item.status === 'unhealthy').length
    const unknown = enabled.length - healthy - degraded - unhealthy
    const parts = [`健康 ${healthy} / ${enabled.length}`]
    if (degraded > 0) parts.push(`降级 ${degraded}`)
    if (unhealthy > 0) parts.push(`不可用 ${unhealthy}`)
    if (unknown > 0) parts.push(`未确认 ${unknown}`)
    const allHealthy = enabled.length > 0 && healthy === enabled.length
    notify(
      allHealthy ? 'success' : 'warning',
      '代理池检测完成',
      enabled.length ? parts.join('，') : '当前没有已启用的代理节点',
    )
  } catch (e) {
    proxyCheckError.value = describeError(e)
    notifyError('代理池检测失败', e)
  } finally {
    proxyCheckBusy.value = null
  }
}

async function checkSingleProxy(id: string) {
  if (!id || proxyCheckBusy.value) return
  proxyCheckBusy.value = id
  proxyCheckError.value = ''
  try {
    const next = await api.post<ProxyPoolStatus>('/proxies/check', { proxy_id: id })
    if (next && Array.isArray(next.proxies)) proxyStatus.value = next
    const updated = next?.proxies?.find((item) => item.id === id)
    const statusText = proxyStatusMeta(updated?.status).text
    if (updated?.status === 'healthy') {
      const detail =
        updated.last_checked_at > 0 && updated.last_latency_ms >= 0
          ? `当前状态为${statusText}（${updated.last_latency_ms} ms）`
          : `当前状态为${statusText}`
      notify('success', `节点 ${id} 检测完成`, detail)
    } else {
      const reason = updated?.last_error ? `：${updated.last_error}` : ''
      notify('warning', `节点 ${id} 检测完成`, `当前状态为${statusText}${reason}`)
    }
  } catch (e) {
    proxyCheckError.value = describeError(e)
    notifyError(`节点 ${id} 检测失败`, e)
  } finally {
    proxyCheckBusy.value = null
  }
}

const hasErrors = computed(
  () =>
    allFieldDefs.some((f) => fieldError(f)) ||
    !!proxyPoolLimitError.value ||
    proxyEntryErrors.value.some((e) => !!(e.id || e.name || e.url)) ||
    Object.keys(jsonErrors.value).length > 0 ||
    originErrors.value.some(Boolean) ||
    !!apiOriginsError.value ||
    aliases.value.some((a) => (a.from.trim() && !a.to.trim()) || (!a.from.trim() && a.to.trim())) ||
    !!adminKeyError.value ||
    !secretPattern.test(secrets.cookie_import_key),
)

const patch = computed<ConfigPatch>(() => {
  const out: Record<string, unknown> = {}
  const limits: Record<string, unknown> = {}
  const cooldown: Record<string, unknown> = {}
  const logging: Record<string, unknown> = {}
  const downloads: Record<string, unknown> = {}
  const catalogs: Record<string, unknown> = {}
  const proxyPool: Record<string, unknown> = {}
  for (const field of allFieldDefs) {
    const value = form[field.key]
    if (value === baseline(base.value, field)) continue
    if (field.key.startsWith('limits.')) limits[field.key.slice(7)] = value
    else if (field.key.startsWith('cooldown.')) cooldown[field.key.slice(9)] = value
    else if (field.key.startsWith('logging.')) logging[field.key.slice(8)] = value
    else if (field.key.startsWith('downloads.')) downloads[field.key.slice(10)] = value
    else if (field.key.startsWith('catalogs.')) catalogs[field.key.slice(9)] = value
    else if (field.key.startsWith('proxy_pool.')) proxyPool[field.key.slice(11)] = value
    else out[field.key] = value
  }
  if (proxiesChanged.value) proxyPool.proxies = normalizeProxyEntries(proxyEntries.value)
  if (Object.keys(limits).length) out.limits = limits
  if (Object.keys(cooldown).length) out.cooldown = cooldown
  if (Object.keys(logging).length) out.logging = logging
  if (Object.keys(downloads).length) out.downloads = downloads
  if (Object.keys(catalogs).length) out.catalogs = catalogs
  if (Object.keys(proxyPool).length) out.proxy_pool = proxyPool

  const aliasMap = Object.fromEntries(aliases.value.filter((a) => a.from.trim()).map((a) => [a.from.trim(), a.to.trim()]))
  if (JSON.stringify(aliasMap) !== JSON.stringify(base.value.model_aliases ?? {})) out.model_aliases = aliasMap

  const originList = origins.value.map((o) => o.trim()).filter(Boolean)
  if (JSON.stringify(originList) !== JSON.stringify(base.value.admin_origins ?? [])) out.admin_origins = originList
  if (JSON.stringify(parsedApiOrigins.value) !== JSON.stringify(base.value.api_origins ?? [])) out.api_origins = parsedApiOrigins.value
  if (adminHttpEnabled.value !== (base.value.admin_http_enabled ?? true)) out.admin_http_enabled = adminHttpEnabled.value

  if (!jsonErrors.value.configured_models) {
    const value = JSON.parse(configuredModelsText.value)
    if (JSON.stringify(value) !== JSON.stringify(base.value.configured_models ?? [])) out.configured_models = value
  }
  if (!jsonErrors.value.model_defaults) {
    const value = JSON.parse(modelDefaultsText.value)
    if (JSON.stringify(value) !== JSON.stringify(base.value.model_defaults ?? {})) out.model_defaults = value
  }
  if (!jsonErrors.value.tier_quotas) {
    const value = JSON.parse(tierQuotasText.value)
    if (JSON.stringify(value) !== JSON.stringify(base.value.tier_quotas ?? {})) out.tier_quotas = value
  }

  if (secrets.admin_key) out.admin_key = secrets.admin_key
  if (secrets.clearCookieKey) out.cookie_import_key = ''
  else if (secrets.cookie_import_key) out.cookie_import_key = secrets.cookie_import_key
  return out as Config
})

const changeCount = computed(() => {
  const p = patch.value as Record<string, unknown>
  return Object.keys(p).reduce(
    (n, k) =>
      n +
      (k === 'limits' || k === 'cooldown' || k === 'logging' || k === 'downloads' || k === 'catalogs' || k === 'proxy_pool'
        ? Object.keys(p[k] as object).length
        : 1),
    0,
  )
})

const restartKeys = new Set(allFieldDefs.filter((f) => f.restart).map((f) => f.key))

const pendingDiff = computed(() => {
  if (!view.value?.saved_config) return []
  const diffs: string[] = []
  for (const field of allFieldDefs)
    if (JSON.stringify(baseline(view.value.config, field)) !== JSON.stringify(baseline(view.value.saved_config, field))) diffs.push(field.label)
  if (
    JSON.stringify(normalizeProxyEntries(view.value.config.proxy_pool?.proxies ?? [])) !==
    JSON.stringify(normalizeProxyEntries(view.value.saved_config.proxy_pool?.proxies ?? []))
  ) {
    diffs.push('代理节点')
  }
  return diffs
})

// ---------- Actions ----------
async function validate() {
  try {
    const result = await api.post<{ valid: boolean; restart_required?: boolean }>('/config/validate', patch.value)
    validation.value = { ok: true, message: result.restart_required ? '校验通过。保存后需要重启服务才能生效。' : '校验通过，保存后立即生效。' }
  } catch (e) {
    validation.value = { ok: false, message: describeError(e) }
  }
}

async function save() {
  if (secrets.admin_key) {
    const ok = await confirm({
      title: '更换管理密钥',
      message: '新的管理密钥生效后，所有使用旧密钥的会话（包括其他设备）都会失效。请确认已妥善保存新密钥。',
      confirmText: '保存',
    })
    if (!ok) return
  }
  const disablingAdminHttp = patch.value.admin_http_enabled === false
  if (disablingAdminHttp) {
    const ok = await confirm({
      title: '关闭 HTTP 管理与 WebUI',
      message: '关闭后将立即停用内置 WebUI、HTTP 管理 API 和远程 WebSocket ACP，仅保留本机 IPC（桌面客户端 / CLI）管理权限。确定继续？',
      confirmText: '确认关闭',
      danger: true,
    })
    if (!ok) return
  }
  saving.value = true
  const newAdminKey = secrets.admin_key
  const payload = disablingAdminHttp ? { ...patch.value, confirm_remote_lockout: true } : patch.value
  try {
    const result = await api.patch<ConfigSaved>('/config', payload)
    if (newAdminKey && result.applied) signIn(session.baseUrl, newAdminKey, session.remember)
    notify(
      result.restart_required ? 'warning' : 'success',
      result.restart_required ? '已保存，需重启后生效' : '配置已保存并生效',
      result.restart_required ? '包含监听、代理、浏览器或数据目录的变更；在重启前其余更改也不会应用。' : undefined,
      result.restart_required ? 9000 : 4000,
    )
    await load()
  } catch (e) {
    notifyError('保存失败', e)
  } finally {
    saving.value = false
  }
}

async function reloadFromDisk() {
  try {
    await api.post('/config/reload')
    notify('success', '已从配置文件重新加载')
    await load()
  } catch (e) {
    if (e instanceof ApiError && e.reason === 'restart_required') notify('warning', '无法热重载', '配置文件中包含需要重启才能生效的变更。')
    else notifyError('重新加载失败', e)
  }
}

async function discard() {
  if (await confirm({ title: '放弃更改', message: `将放弃 ${changeCount.value} 项未保存的更改。`, confirmText: '放弃' })) fill(base.value)
}

const consoleOrigin = location.origin
const bytesHint = (field: FieldDef) => (field.unit === 'bytes' && typeof form[field.key] === 'number' ? formatBytes(form[field.key] as number) : '')
</script>

<template>
  <div class="config-page" :class="{ dirty: changeCount > 0 }">
    <PageHeader title="服务配置" subtitle="编辑 ais2api 的 config.json。保存前会校验完整配置；部分项需重启服务才能生效。">
      <button class="btn" @click="reloadFromDisk"><FIcon name="arrow_sync" />从文件重新加载</button>
    </PageHeader>

    <div class="stack" style="--gap: 12px">
      <FInfoBar v-if="loadError" severity="error" title="加载失败" :message="loadError" />
      <FInfoBar v-if="view?.restart_required" severity="warning" title="有已保存但尚未生效的配置">
        <span>
          需要重启服务（<code>ais2api stop</code> 后 <code>ais2api start</code>）才能应用。
          <template v-if="pendingDiff.length">涉及：{{ pendingDiff.join('、') }}。</template>
          下方表单显示的是待生效的配置。
        </span>
      </FInfoBar>

      <div v-if="loading" class="stack" style="--gap: 4px">
        <div v-for="i in 6" :key="i" class="skeleton" style="height: 68px; border-radius: 8px" />
      </div>

      <template v-else-if="view">
        <div class="setting file">
          <FIcon name="document_text" :size="20" />
          <div class="setting-text">
            <div>配置文件</div>
            <div class="desc mono break">{{ view.config_file }}</div>
          </div>
          <div class="setting-control">
            <button class="btn subtle icon-only" aria-label="复制路径" title="复制路径" @click="copyText(view.config_file)"><FIcon name="copy" /></button>
          </div>
        </div>

        <template v-for="group in groups" :key="group.title">
          <section class="settings-group">
            <h3>{{ group.title }}</h3>
            <div v-for="field in group.fields" :key="field.key" class="setting" :class="{ stacked: field.type === 'text', dimmed: isDisabled(field) }">
              <FIcon :name="group.icon" :size="20" class="t-secondary" />
              <div class="setting-text">
                <label :for="`f-${field.key}`" class="label-row">
                  {{ field.label }}
                  <span v-if="restartKeys.has(field.key)" class="badge outline">需重启</span>
                  <span v-if="form[field.key] !== baseline(base, field)" class="badge accent">已修改</span>
                </label>
                <div class="desc">{{ field.desc }}</div>
              </div>
              <div class="setting-control">
                <FToggle
                  v-if="field.type === 'bool'"
                  :model-value="!!form[field.key]"
                  :label="field.label"
                  :disabled="isDisabled(field)"
                  @update:model-value="form[field.key] = $event"
                />
                <div v-else-if="field.type === 'select'" class="input-wrap">
                  <select
                    :id="`f-${field.key}`"
                    v-model="form[field.key]"
                    class="select"
                    :disabled="isDisabled(field)"
                    :aria-invalid="!!fieldError(field) || undefined"
                  >
                    <option v-for="opt in field.options" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
                  </select>
                  <span v-if="fieldError(field)" class="error-text t-caption">{{ fieldError(field) }}</span>
                </div>
                <div v-else class="input-wrap">
                  <input
                    :id="`f-${field.key}`"
                    v-model.trim="form[field.key]"
                    class="input"
                    :class="{ mono: field.type === 'text' }"
                    :type="field.type === 'number' ? 'number' : 'text'"
                    :inputmode="field.type === 'number' ? 'numeric' : undefined"
                    :min="field.min"
                    :max="field.max"
                    :disabled="isDisabled(field)"
                    :placeholder="field.placeholder"
                    :aria-invalid="!!fieldError(field) || undefined"
                    autocomplete="off"
                    spellcheck="false"
                  />
                  <span v-if="fieldError(field)" class="error-text t-caption">{{ fieldError(field) }}</span>
                  <span v-else-if="field.unit" class="t-caption t-tertiary unit">{{ field.unit === 's' ? '秒' : field.unit === 'days' ? '天' : field.unit === 'mb' ? 'MiB' : bytesHint(field) }}</span>
                </div>
              </div>
            </div>
          </section>

          <section v-if="group.title === '网络'" class="settings-group proxy-pool-section">
            <h3>代理池</h3>
            <div v-for="field in proxyPoolFields" :key="field.key" class="setting" :class="{ stacked: field.type === 'text' }">
              <FIcon name="globe" :size="20" class="t-secondary" />
              <div class="setting-text">
                <label :for="`f-${field.key}`" class="label-row">
                  {{ field.label }}
                  <span v-if="form[field.key] !== baseline(base, field)" class="badge accent">已修改</span>
                </label>
                <div class="desc">{{ field.desc }}</div>
              </div>
              <div class="setting-control">
                <FToggle
                  v-if="field.type === 'bool'"
                  :model-value="!!form[field.key]"
                  :label="field.label"
                  @update:model-value="form[field.key] = $event"
                />
                <div v-else-if="field.type === 'select'" class="input-wrap">
                  <select
                    :id="`f-${field.key}`"
                    v-model="form[field.key]"
                    class="select"
                    :aria-invalid="!!fieldError(field) || undefined"
                  >
                    <option v-for="opt in field.options" :key="opt.value" :value="opt.value">{{ opt.label }}</option>
                  </select>
                  <span v-if="fieldError(field)" class="error-text t-caption">{{ fieldError(field) }}</span>
                </div>
                <div v-else class="input-wrap">
                  <input
                    :id="`f-${field.key}`"
                    v-model.trim="form[field.key]"
                    class="input"
                    :class="{ mono: field.type === 'text' }"
                    :type="field.type === 'number' ? 'number' : 'text'"
                    :inputmode="field.type === 'number' ? 'numeric' : undefined"
                    :min="field.min"
                    :max="field.max"
                    :placeholder="field.placeholder"
                    :aria-invalid="!!fieldError(field) || undefined"
                    autocomplete="off"
                    spellcheck="false"
                  />
                  <span v-if="fieldError(field)" class="error-text t-caption">{{ fieldError(field) }}</span>
                  <span v-else-if="field.unit" class="t-caption t-tertiary unit">{{ field.unit === 's' ? '秒' : field.unit === 'days' ? '天' : field.unit === 'mb' ? 'MiB' : bytesHint(field) }}</span>
                </div>
              </div>
            </div>

            <div class="setting stacked">
              <FIcon name="server" :size="20" class="t-secondary" />
              <div class="setting-text">
                <div class="label-row">
                  代理节点 proxy_pool.proxies
                  <span class="badge outline">{{ proxyEntries.length }} / {{ MAX_PROXY_ENTRIES }}</span>
                  <span v-if="proxiesChanged" class="badge accent">已修改</span>
                </div>
                <div class="desc">
                  配置代理池上游节点（支持 http://、https://、socks4://、socks4a://、socks5://、socks5h:// 以及无协议前缀的 host:port，最多 64 个）。带凭据地址读取时会脱敏为 <code>***@</code>：保持已保存节点的脱敏地址不变会自动保留密码，新增节点或修改主机/端口时请填写完整 URL。保存后立即生效。
                </div>
              </div>
              <div class="setting-control column">
                <div class="proxy-toolbar">
                  <button type="button" class="btn proxy-add-btn" :disabled="proxyEntries.length >= MAX_PROXY_ENTRIES" @click="addProxyEntry">
                    <FIcon name="add" />添加节点
                  </button>
                  <button
                    type="button"
                    class="btn proxy-check-all-btn"
                    :disabled="!!proxyCheckBusy || !canCheckAllProxies"
                    :title="checkAllTooltip"
                    @click="checkAllProxies"
                  >
                    <ProgressRing v-if="proxyCheckBusy === '__all__'" /><FIcon v-else name="pulse" />全池检测
                  </button>
                  <span v-if="proxyPoolSummary" class="t-caption t-secondary proxy-summary">{{ proxyPoolSummary }}</span>
                </div>

                <FInfoBar v-if="proxyCheckError" severity="error" title="代理检测失败" :message="proxyCheckError" />
                <span v-if="proxyPoolLimitError" class="error-text t-caption">{{ proxyPoolLimitError }}</span>

                <div v-if="!proxyRows.length" class="proxy-empty t-caption t-secondary">
                  尚未配置代理池节点。点击「添加节点」创建第一个代理出口。
                </div>

                <div v-else class="proxy-node-list">
                  <div
                    v-for="row in proxyRows"
                    :key="row.entry.key"
                    class="proxy-node-card"
                    :class="{ disabled: !row.entry.enabled }"
                    :data-proxy-id="row.id || undefined"
                  >
                    <div class="proxy-node-head">
                      <div class="proxy-node-meta">
                        <span v-if="row.runtime" class="badge" :class="row.statusMeta.tone !== 'neutral' ? row.statusMeta.tone : ''">
                          <span class="dot" :class="row.statusMeta.tone !== 'neutral' ? row.statusMeta.tone : ''" />
                          {{ row.statusMeta.text }}
                        </span>
                        <span v-else-if="!row.saved" class="badge outline">未保存</span>
                        <span v-else class="badge">未检测</span>
                        <span v-if="row.runtime && row.runtime.last_checked_at > 0 && (row.runtime.last_latency_ms > 0 || row.runtime.status === 'healthy')" class="t-caption t-secondary mono">
                          {{ row.runtime.last_latency_ms }} ms
                        </span>
                        <span v-if="row.runtime" class="t-caption t-secondary">
                          绑定 {{ row.runtime.bound_accounts }} 个账号
                        </span>
                        <span v-if="row.hasCredentials" class="badge outline" title="后端已保存代理凭据；保持脱敏地址不变可保留密码">
                          <FIcon name="lock_closed" :size="12" />已保存凭据
                        </span>
                      </div>
                      <div class="proxy-node-actions">
                        <FToggle v-model="row.entry.enabled" :label="`启用节点 ${row.id || row.index + 1}`" />
                        <button
                          type="button"
                          class="btn subtle proxy-check-btn"
                          :disabled="!!proxyCheckBusy || !row.canCheck"
                          :title="row.checkTooltip"
                          @click="checkSingleProxy(row.id)"
                        >
                          <ProgressRing v-if="proxyCheckBusy === row.id" /><FIcon v-else name="pulse" />检测
                        </button>
                        <button
                          type="button"
                          class="btn subtle icon-only proxy-remove-btn"
                          :aria-label="`移除节点 ${row.id || row.index + 1}`"
                          title="移除节点"
                          @click="removeProxyEntry(row.index)"
                        >
                          <FIcon name="delete" />
                        </button>
                      </div>
                    </div>

                    <div class="proxy-node-grid">
                      <div class="proxy-field">
                        <label :for="`proxy-id-${row.entry.key}`" class="t-caption t-secondary">节点 ID</label>
                        <input
                          :id="`proxy-id-${row.entry.key}`"
                          v-model="row.entry.id"
                          class="input mono"
                          maxlength="64"
                          placeholder="例如 us-west-1"
                          :aria-label="`节点 ${row.index + 1} ID`"
                          :aria-invalid="!!row.error.id || undefined"
                          autocomplete="off"
                          spellcheck="false"
                        />
                        <span v-if="row.error.id" class="error-text t-caption">{{ row.error.id }}</span>
                      </div>

                      <div class="proxy-field">
                        <label :for="`proxy-name-${row.entry.key}`" class="t-caption t-secondary">显示名称</label>
                        <input
                          :id="`proxy-name-${row.entry.key}`"
                          v-model="row.entry.name"
                          class="input"
                          maxlength="128"
                          placeholder="可选备注，如 美西住宅 1"
                          :aria-label="`节点 ${row.index + 1} 名称`"
                          :aria-invalid="!!row.error.name || undefined"
                          autocomplete="off"
                        />
                        <span v-if="row.error.name" class="error-text t-caption">{{ row.error.name }}</span>
                      </div>

                      <div class="proxy-field">
                        <label :for="`proxy-relay-${row.entry.key}`" class="t-caption t-secondary">本机转发代理 (relay)</label>
                        <select
                          :id="`proxy-relay-${row.entry.key}`"
                          class="select"
                          :value="relaySelectValue(row.entry.relay)"
                          :aria-label="`节点 ${row.index + 1} 转发代理`"
                          @change="row.entry.relay = parseRelaySelect(($event.target as HTMLSelectElement).value)"
                        >
                          <option value="inherit">继承全局（browser_proxy_relay）</option>
                          <option value="true">强制开启</option>
                          <option value="false">强制关闭</option>
                        </select>
                      </div>

                      <div class="proxy-field full">
                        <label :for="`proxy-url-${row.entry.key}`" class="t-caption t-secondary">代理地址</label>
                        <input
                          :id="`proxy-url-${row.entry.key}`"
                          v-model="row.entry.url"
                          class="input mono"
                          maxlength="2048"
                          placeholder="例如 socks5://user:pass@proxy.example.com:1080"
                          :aria-label="`节点 ${row.index + 1} 代理地址`"
                          :aria-invalid="!!row.error.url || undefined"
                          autocomplete="off"
                          spellcheck="false"
                        />
                        <span v-if="row.error.url" class="error-text t-caption">{{ row.error.url }}</span>
                        <span v-else-if="row.preservingCredentials" class="t-caption t-tertiary">
                          已保存凭据，保持脱敏地址不变可保留密码；修改主机或端口时请填写完整 URL。
                        </span>
                      </div>
                    </div>

                    <div v-if="row.runtime?.last_error" class="proxy-node-error t-caption t-critical">
                      <FIcon name="warning" :size="12" />
                      <span>
                        最近错误：{{ row.runtime.last_error }}
                        <template v-if="row.runtime.consecutive_failures > 0">（连续失败 {{ row.runtime.consecutive_failures }} 次）</template>
                      </span>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </section>
        </template>

        <section class="settings-group">
          <h3>访问控制</h3>
          <div class="setting">
            <FIcon name="shield" :size="20" class="t-secondary" />
            <div class="setting-text">
              <div class="label-row">HTTP 管理与 WebUI（admin_http_enabled）</div>
              <div class="desc">默认开启。关闭后将立即停用内置 WebUI、/api/admin/v1/* 与远程 WebSocket ACP，仅保留本机 IPC 管理权限；保存后立即生效。</div>
            </div>
            <div class="setting-control">
              <FToggle v-model="adminHttpEnabled" label="启用 HTTP 管理与 WebUI" />
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="shield" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-admin-key" class="label-row">网关管理密钥 admin_key</label>
              <div class="desc">服务端 config.json 配置，修改后立即生效并使其他设备旧会话失效；留空表示保持不变（需 8–4096 个可见 ASCII 字符且不能为 admin）。更换后当前浏览器会话会自动更新，如需退出当前浏览器请前往 <RouterLink to="/settings">设置</RouterLink>。</div>
            </div>
            <div class="setting-control column">
              <SecretInput id="f-admin-key" v-model="secrets.admin_key" placeholder="已隐藏（保持不变）" :invalid="!!adminKeyError" />
              <span v-if="adminKeyError" class="error-text t-caption">{{ adminKeyError }}</span>
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="arrow_upload" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-cookie-key" class="label-row">Cookie 导入密钥 cookie_import_key</label>
              <div class="desc">供 userscript 推送 Cookie 使用，不授予生成权限。留空表示保持不变。</div>
            </div>
            <div class="setting-control column">
              <SecretInput
                id="f-cookie-key"
                v-model="secrets.cookie_import_key"
                :placeholder="secrets.clearCookieKey ? '将被清空（禁用导入）' : '已隐藏（保持不变）'"
                :invalid="!secretPattern.test(secrets.cookie_import_key)"
              />
              <label class="check">
                <input v-model="secrets.clearCookieKey" type="checkbox" />
                <span>清空此密钥，禁用 userscript 导入</span>
              </label>
            </div>
          </div>
          <div class="setting">
            <FIcon name="key_multiple" :size="20" class="t-secondary" />
            <div class="setting-text">
              <div class="label-row">生成 API 密钥 api_key</div>
              <div class="desc">在「API 密钥」页面设置、轮换或清除。</div>
            </div>
            <div class="setting-control"><RouterLink to="/keys" class="btn">前往 API 密钥</RouterLink></div>
          </div>
          <div class="setting stacked">
            <FIcon name="globe" :size="20" class="t-secondary" />
            <div class="setting-text">
              <div class="label-row">允许的管理来源 admin_origins</div>
              <div class="desc">跨域访问管理 API 的完整来源，例如 http://localhost:5173。为空时只允许同源访问；内置控制台和开发服务器代理均可同源访问。</div>
            </div>
            <div class="setting-control column">
              <div v-for="(_, index) in origins" :key="index" class="list-row">
                <input
                  v-model.trim="origins[index]"
                  class="input mono"
                  placeholder="https://example.com:8443"
                  :aria-label="`来源 ${index + 1}`"
                  :aria-invalid="!!originErrors[index] || undefined"
                />
                <button class="btn subtle icon-only" :aria-label="`移除来源 ${index + 1}`" @click="origins.splice(index, 1)"><FIcon name="delete" /></button>
                <span v-if="originErrors[index]" class="error-text t-caption full">{{ originErrors[index] }}</span>
              </div>
              <div class="row wrap">
                <button class="btn" @click="origins.push('')"><FIcon name="add" />添加来源</button>
                <button v-if="!origins.includes(consoleOrigin)" class="btn subtle" @click="origins.push(consoleOrigin)">添加当前控制台 {{ consoleOrigin }}</button>
              </div>
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="globe" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-api-origins" class="label-row">允许的推理 API 来源 api_origins</label>
              <div class="desc">为 OpenAI / Anthropic / Gemini 推理接口配置跨域 CORS 来源，每行一项：可填 <code>*</code> 允许任意来源，或填精确的 <code>http(s)://主机[:端口]</code>（不含路径）；留空不发送 CORS 响应头。不影响管理 API；保存后立即生效。</div>
            </div>
            <div class="setting-control column">
              <textarea
                id="f-api-origins"
                v-model="apiOriginsText"
                class="textarea mono"
                rows="3"
                spellcheck="false"
                placeholder="例如：&#10;https://chat.example.com&#10;*"
                :aria-invalid="!!apiOriginsError || undefined"
              />
              <span v-if="apiOriginsError" class="error-text t-caption">{{ apiOriginsError }}</span>
            </div>
          </div>
        </section>

        <section class="settings-group">
          <h3>模型</h3>
          <div class="setting stacked">
            <FIcon name="branch" :size="20" class="t-secondary" />
            <div class="setting-text">
              <div class="label-row">模型别名 model_aliases</div>
              <div class="desc">把客户端请求的模型名映射到实际模型；实际模型在模型目录中时，别名也会列在模型列表里。实际模型可带思考强度后缀，如 <code>gemini-4-argon(low)</code>；请求 <code>别名(high)</code> 时以请求的后缀为准。整体替换保存。</div>
            </div>
            <div class="setting-control column">
              <div v-for="(alias, index) in aliases" :key="index" class="list-row alias">
                <input v-model="alias.from" class="input mono" placeholder="请求名，如 gpt-4o" :aria-label="`别名 ${index + 1} 请求名`" />
                <FIcon name="arrow_next" class="t-tertiary arrow" />
                <input v-model="alias.to" class="input mono" placeholder="实际模型 ID" :aria-label="`别名 ${index + 1} 实际模型`" />
                <button class="btn subtle icon-only" :aria-label="`移除别名 ${index + 1}`" @click="aliases.splice(index, 1)"><FIcon name="delete" /></button>
              </div>
              <div><button class="btn" @click="aliases.push({ from: '', to: '' })"><FIcon name="add" />添加别名</button></div>
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="cube" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-configured-models" class="label-row">显式配置的模型 configured_models</label>
              <div class="desc">没有已保存列表时使用，支持模型 ID 字符串或对象。</div>
            </div>
            <div class="setting-control column">
              <textarea id="f-configured-models" v-model="configuredModelsText" class="textarea mono" rows="5" spellcheck="false" :aria-invalid="!!jsonErrors.configured_models || undefined" />
              <span v-if="jsonErrors.configured_models" class="error-text t-caption">{{ jsonErrors.configured_models }}</span>
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="options" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-model-defaults" class="label-row">模型默认参数 model_defaults</label>
              <div class="desc">按模型设置的默认生成参数（JSON 对象，保存时校验结构）。支持使用 <code>"*"</code> 作为全局默认，请求时按精确模型 → <code>"*"</code> → 内置默认值顺序合并。</div>
            </div>
            <div class="setting-control column">
              <textarea id="f-model-defaults" v-model="modelDefaultsText" class="textarea mono" rows="5" spellcheck="false" :aria-invalid="!!jsonErrors.model_defaults || undefined" />
              <span v-if="jsonErrors.model_defaults" class="error-text t-caption">{{ jsonErrors.model_defaults }}</span>
            </div>
          </div>
          <div class="setting stacked">
            <FIcon name="timer" :size="20" class="t-secondary" />
            <div class="setting-text">
              <label for="f-tier-quotas" class="label-row">订阅等级额度覆盖 tier_quotas</label>
              <div class="desc">按模型整条替换额度目录中的条目，例如 {"gemini-4-argon": {"free": null, "pro": {"requests": 50, "tokens": 15000000}}}；null 表示该等级不能使用。</div>
            </div>
            <div class="setting-control column">
              <textarea id="f-tier-quotas" v-model="tierQuotasText" class="textarea mono" rows="5" spellcheck="false" :aria-invalid="!!jsonErrors.tier_quotas || undefined" />
              <span v-if="jsonErrors.tier_quotas" class="error-text t-caption">{{ jsonErrors.tier_quotas }}</span>
            </div>
          </div>
        </section>
      </template>
    </div>

    <Transition name="bar">
      <div v-if="changeCount > 0" class="save-bar" role="region" aria-label="未保存的更改">
        <div class="save-inner">
          <div class="grow save-text">
            <strong>{{ changeCount }} 项未保存的更改</strong>
            <span v-if="validation" class="t-caption" :class="validation.ok ? 't-success' : 't-critical'">{{ validation.message }}</span>
            <span v-else-if="hasErrors" class="t-caption t-critical">请先修正标红的字段</span>
          </div>
          <button class="btn subtle" :disabled="saving" @click="discard">放弃</button>
          <button class="btn" :disabled="saving || hasErrors" @click="validate">校验</button>
          <button class="btn accent" :disabled="saving || hasErrors" @click="save"><ProgressRing v-if="saving" class="on-accent" />保存</button>
        </div>
      </div>
    </Transition>
  </div>
</template>

<style scoped>
.config-page.dirty {
  padding-bottom: 72px;
}
.label-row {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 6px 8px;
}
.input-wrap {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: 2px;
}
.input-wrap .input[type='number'] {
  width: 180px;
  text-align: right;
}
.unit,
.input-wrap .error-text {
  min-height: 16px;
}
.setting.stacked .input-wrap {
  align-items: stretch;
}
.setting.stacked .input-wrap .input {
  width: 100%;
}
.setting.dimmed .setting-text,
.setting.dimmed > .icon {
  opacity: 0.55;
}
.setting-control.column {
  flex-direction: column;
  align-items: stretch;
  gap: 8px;
}
.list-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.list-row .input {
  flex: 1 1 200px;
  width: auto;
}
.list-row .full {
  flex-basis: 100%;
}
.alias .arrow {
  flex: none;
}
.proxy-toolbar {
  flex: none;
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.proxy-summary {
  margin-left: auto;
}
.proxy-empty {
  flex: none;
  padding: 12px 14px;
  border-radius: var(--radius-overlay);
  border: 1px dashed var(--control-stroke-secondary);
  background: var(--card-secondary);
}
.proxy-node-list {
  flex: none;
  display: flex;
  flex-direction: column;
  gap: 10px;
}
.proxy-node-card {
  display: flex;
  flex-direction: column;
  gap: 10px;
  padding: 12px;
  border-radius: var(--radius-overlay);
  border: 1px solid var(--card-stroke);
  background: var(--card-secondary);
}
.proxy-node-card.disabled .proxy-node-grid {
  opacity: 0.72;
}
.proxy-node-head {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 8px 12px;
}
.proxy-node-meta,
.proxy-node-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.proxy-node-grid {
  display: grid;
  grid-template-columns: repeat(3, minmax(0, 1fr));
  gap: 8px 10px;
}
.proxy-field {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
}
.proxy-field.full {
  grid-column: 1 / -1;
}
.proxy-node-error {
  display: flex;
  align-items: flex-start;
  gap: 6px;
  padding-top: 6px;
  border-top: 1px solid var(--divider);
  word-break: break-word;
}
.save-bar {
  position: fixed;
  z-index: 25;
  left: 0;
  right: 0;
  bottom: 0;
  padding: 0 16px calc(12px + var(--safe-bottom));
  pointer-events: none;
}
.save-inner {
  pointer-events: auto;
  max-width: 880px;
  margin: 0 auto;
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 8px;
  padding: 10px 12px 10px 16px;
  border-radius: var(--radius-overlay);
  border: 1px solid var(--surface-stroke);
  background: var(--acrylic);
  backdrop-filter: blur(30px) saturate(150%);
  -webkit-backdrop-filter: blur(30px) saturate(150%);
  box-shadow: var(--shadow-flyout);
}
.save-text {
  display: flex;
  flex-direction: column;
  min-width: 160px;
}
.on-accent {
  color: var(--text-on-accent);
}
.bar-enter-active {
  transition:
    opacity var(--motion-normal) linear,
    transform var(--motion-slow) var(--ease-decelerate);
}
.bar-leave-active {
  transition: opacity var(--motion-fast) linear;
}
.bar-enter-from {
  opacity: 0;
  transform: translateY(24px);
}
.bar-leave-to {
  opacity: 0;
}
@media (max-width: 640px) {
  .setting {
    flex-wrap: wrap;
  }
  .setting .setting-text {
    flex-basis: calc(100% - 40px);
  }
  .setting .setting-control {
    flex-basis: 100%;
    justify-content: flex-start;
  }
  .input-wrap,
  .input-wrap .input[type='number'] {
    width: 100%;
    align-items: stretch;
    text-align: left;
  }
  .config-page.dirty {
    padding-bottom: 120px;
  }
  .proxy-node-grid {
    grid-template-columns: 1fr;
  }
  .proxy-summary {
    margin-left: 0;
    flex-basis: 100%;
  }
}
</style>
