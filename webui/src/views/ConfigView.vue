<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import FIcon from '../components/FIcon.vue'
import FInfoBar from '../components/FInfoBar.vue'
import FToggle from '../components/FToggle.vue'
import PageHeader from '../components/PageHeader.vue'
import ProgressRing from '../components/ProgressRing.vue'
import SecretInput from '../components/SecretInput.vue'
import { ApiError, api, describeError } from '../api/client'
import type { CatalogsConfig, Config, ConfigSaved, ConfigView, CooldownConfig, DownloadsConfig, Limits } from '../api/types'
import type { IconName } from '../icons'
import { session, signIn } from '../stores/session'
import { confirm, copyText, notify, notifyError } from '../stores/ui'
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
type FieldKey =
  | ScalarKey
  | `limits.${keyof Limits}`
  | `cooldown.${keyof CooldownConfig}`
  | `downloads.${keyof DownloadsConfig}`
  | `catalogs.${keyof CatalogsConfig}`

interface FieldDef {
  key: FieldKey
  label: string
  desc: string
  type: 'text' | 'number' | 'bool' | 'select'
  restart?: boolean
  min?: number
  max?: number
  unit?: 'bytes' | 's' | 'days'
  placeholder?: string
  options?: { value: string; label: string }[]
  enabledBy?: FieldKey
  defaultValue?: string | number | boolean
}

const U32 = 4294967295
const DEFAULT_PRICING_URL = 'https://raw.githubusercontent.com/mananekoha114/ais2api/pricing-data/gemini.json'
const DEFAULT_QUOTA_URL = 'https://raw.githubusercontent.com/mananekoha114/ais2api/main/quotas/aistudio.json'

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

const view = ref<ConfigView | null>(null)
const base = ref<Config>({})
const form = reactive<Record<string, unknown>>({})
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

function read(config: Config, key: string): unknown {
  if (key.startsWith('limits.')) return config.limits?.[key.slice(7) as keyof Limits]
  if (key.startsWith('cooldown.')) return config.cooldown?.[key.slice(9) as keyof CooldownConfig]
  if (key.startsWith('downloads.')) return config.downloads?.[key.slice(10) as keyof DownloadsConfig]
  if (key.startsWith('catalogs.')) return config.catalogs?.[key.slice(9) as keyof CatalogsConfig]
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
  for (const group of groups) for (const field of group.fields) form[field.key] = baseline(config, field)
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

async function load() {
  try {
    view.value = await api.get<ConfigView>('/config')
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
    return ''
  }
  if (value === '' || typeof value !== 'number' || !Number.isInteger(value)) return '请输入整数'
  if (field.min !== undefined && value < field.min) return `不能小于 ${field.min}`
  if (field.max !== undefined && value > field.max) return `不能大于 ${field.max}`
  if (field.key === 'browser_idle_seconds' && value > 0 && value < 10) return '0 表示关闭，开启时不能小于 10'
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

const hasErrors = computed(
  () =>
    groups.some((g) => g.fields.some((f) => fieldError(f))) ||
    Object.keys(jsonErrors.value).length > 0 ||
    originErrors.value.some(Boolean) ||
    !!apiOriginsError.value ||
    aliases.value.some((a) => (a.from.trim() && !a.to.trim()) || (!a.from.trim() && a.to.trim())) ||
    !!adminKeyError.value ||
    !secretPattern.test(secrets.cookie_import_key),
)

const patch = computed<Config>(() => {
  const out: Record<string, unknown> = {}
  const limits: Record<string, unknown> = {}
  const cooldown: Record<string, unknown> = {}
  const downloads: Record<string, unknown> = {}
  const catalogs: Record<string, unknown> = {}
  for (const group of groups)
    for (const field of group.fields) {
      const value = form[field.key]
      if (value === baseline(base.value, field)) continue
      if (field.key.startsWith('limits.')) limits[field.key.slice(7)] = value
      else if (field.key.startsWith('cooldown.')) cooldown[field.key.slice(9)] = value
      else if (field.key.startsWith('downloads.')) downloads[field.key.slice(10)] = value
      else if (field.key.startsWith('catalogs.')) catalogs[field.key.slice(9)] = value
      else out[field.key] = value
    }
  if (Object.keys(limits).length) out.limits = limits
  if (Object.keys(cooldown).length) out.cooldown = cooldown
  if (Object.keys(downloads).length) out.downloads = downloads
  if (Object.keys(catalogs).length) out.catalogs = catalogs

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
    (n, k) => n + (k === 'limits' || k === 'cooldown' || k === 'downloads' || k === 'catalogs' ? Object.keys(p[k] as object).length : 1),
    0,
  )
})

const restartKeys = new Set(groups.flatMap((g) => g.fields.filter((f) => f.restart).map((f) => f.key)))

const pendingDiff = computed(() => {
  if (!view.value?.saved_config) return []
  const diffs: string[] = []
  for (const group of groups)
    for (const field of group.fields)
      if (JSON.stringify(baseline(view.value.config, field)) !== JSON.stringify(baseline(view.value.saved_config, field))) diffs.push(field.label)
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

        <section v-for="group in groups" :key="group.title" class="settings-group">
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
                <span v-else-if="field.unit" class="t-caption t-tertiary unit">{{ field.unit === 's' ? '秒' : field.unit === 'days' ? '天' : bytesHint(field) }}</span>
              </div>
            </div>
          </div>
        </section>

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
}
</style>
