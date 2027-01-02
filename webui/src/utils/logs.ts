import type { LogLevel, LogSource } from '../api/types'
import { formatBytes, formatDuration, formatRelative, formatTimestamp } from './format'

export type LogTone = 'critical' | 'caution' | ''
export type LevelFilter = 'all' | 'warn' | 'error'
export type LogCategory = 'all' | 'generation' | 'accounts' | 'backend' | 'system'

export const CATEGORY_OPTIONS: ReadonlyArray<{ value: LogCategory; label: string }> = [
  { value: 'all', label: '全部' },
  { value: 'generation', label: '生成链路' },
  { value: 'accounts', label: '账号与冷却' },
  { value: 'backend', label: '后端与浏览器' },
  { value: 'system', label: 'HTTP 与系统' },
]

/** Chinese display labels for all gateway structured journal events. */
export const EVENT_LABELS: Readonly<Record<string, string>> = {
  // Lifecycle, HTTP & system
  listening: '服务开始监听',
  stopped: '服务已停止',
  http_request: 'HTTP 请求',
  config_saved: '配置已保存',
  admin_password_changed: '管理密码已修改',
  journal_rotated: '日志已轮换',
  debug_logging_changed: '调试日志状态变更',
  runtime_leftovers_removed: '已清理残留的临时目录',
  request_history_error: '请求记录写入失败',
  maintenance_started: '维护任务开始',
  maintenance_done: '维护任务完成',
  maintenance_failed: '维护任务失败',
  model_discovery_scheduled: '已安排模型同步',
  model_discovery_not_scheduled: '未能安排模型同步',
  setup_stage: '安装阶段',
  setup_download: '安装下载',
  setup_download_interrupted: '安装下载中断',

  // Generation pipeline
  generation: '生成完成',
  generation_attempt: '生成尝试',
  generation_attempt_failed: '生成尝试失败',
  generation_stream_terminal: '流式生成终止',
  generation_continuation: '自动续接',
  generation_continuation_retry: '续接重试',
  generation_parameters_ignored: '已忽略不支持的参数',
  upstream_fields_ignored: '已忽略上游字段',
  anthropic_parts_dropped: '已丢弃不支持的内容块',
  output_budget_exceeded: '输出超出预算上限',
  upstream_retry: '上游重试',
  upstream_congestion: '上游拥塞',

  // Accounts & cooldown
  account_failure: '账号失败并冷却',
  cooldown_probe: '冷却探针',
  tier_skip: '跳过不匹配等级账号',
  session_recovery: '会话就地恢复后重试',
  template_refresh: '刷新请求模板',
  cookie_import: 'Cookie 导入',
  cookie_import_failed: 'Cookie 导入失败',

  // Backend & browser
  browser_failure: '浏览器适配失败',
  browser_recycled: '已回收浏览器进程',
  browser_idle_released: '空闲浏览器已释放',
  backend_switch: '已切换浏览器后端',
  backend_deprecated: '仍在使用已弃用的浏览器后端',
  backend_migrated: '浏览器后端配置已迁移',
  spidermonkey_vm: 'SpiderMonkey 虚拟机',
  spidermonkey_vm_refresh_timeout: 'SpiderMonkey 刷新超时',
  spidermonkey_redirect: 'SpiderMonkey 重定向',
  spidermonkey_interpreter: 'SpiderMonkey 解释器',
  spidermonkey_identity: 'SpiderMonkey 身份校验',
  camoufox_identity: 'Camoufox 身份校验',
  camoufox_properties_dropped: 'Camoufox 已丢弃属性',
}

const GENERATION_EVENTS = new Set([
  'generation',
  'generation_attempt',
  'generation_attempt_failed',
  'generation_stream_terminal',
  'generation_continuation',
  'generation_continuation_retry',
  'generation_parameters_ignored',
  'upstream_fields_ignored',
  'anthropic_parts_dropped',
  'output_budget_exceeded',
  'upstream_retry',
  'upstream_congestion',
])

const ACCOUNT_EVENTS = new Set([
  'account_failure',
  'cooldown_probe',
  'tier_skip',
  'session_recovery',
  'template_refresh',
  'cookie_import',
  'cookie_import_failed',
])

const BACKEND_EVENTS = new Set([
  'browser_failure',
  'browser_recycled',
  'browser_idle_released',
  'backend_switch',
  'backend_deprecated',
  'backend_migrated',
  'spidermonkey_vm',
  'spidermonkey_vm_refresh_timeout',
  'spidermonkey_redirect',
  'spidermonkey_interpreter',
  'spidermonkey_identity',
  'camoufox_identity',
  'camoufox_properties_dropped',
])

const str = (value: unknown): string => (typeof value === 'string' ? value.trim() : '')
const num = (value: unknown): number | undefined => (typeof value === 'number' && Number.isFinite(value) ? value : undefined)

function normalizeLevel(value: unknown): LogLevel | undefined {
  if (typeof value !== 'string') return undefined
  const lower = value.toLowerCase()
  if (lower === 'debug' || lower === 'info' || lower === 'warn' || lower === 'error') return lower
  if (lower === 'warning') return 'warn'
  return undefined
}

/**
 * Resolves the effective severity level of a journal record.
 * Explicit `record.level` takes precedence; legacy records fall back to event/status/error heuristics.
 */
export function effectiveLevel(record: Record<string, unknown>): LogLevel {
  const explicit = normalizeLevel(record.level)
  if (explicit) return explicit

  const event = str(record.event)
  const error = str(record.error)
  const status = num(record.status) ?? num(record.http_status) ?? 0

  if (event === 'generation') {
    if (error === 'cancelled') return 'warn'
    if (error) return 'error'
    return 'info'
  }
  if (event === 'account_failure') return 'warn'
  if (/fail|error|exceeded|timeout/.test(event) || status >= 500) return 'error'
  if (status >= 400 || /ignored|cooldown|retry|expired|recovery|deprecated|congestion|dropped|skip|switch|interrupted/.test(event)) {
    return 'warn'
  }
  return 'info'
}

export function journalTone(record: Record<string, unknown>): LogTone {
  const level = effectiveLevel(record)
  if (level === 'error') return 'critical'
  if (level === 'warn') return 'caution'
  return ''
}

export function rawTone(text: string): LogTone {
  if (/\b(error|fatal|fail(ed|ure)?)\b/i.test(text)) return 'critical'
  if (/\bwarn(ing)?\b/i.test(text)) return 'caution'
  return ''
}

export function eventLabel(record: Record<string, unknown>): string {
  const event = str(record.event)
  if (event === 'generation') {
    const error = str(record.error)
    if (error === 'cancelled') return '生成已取消'
    if (error) return '生成失败'
    return '生成完成'
  }
  if (event === 'debug_logging_changed') {
    if (record.active === true) return '调试日志已开启'
    if (record.active === false) return '调试日志已关闭'
  }
  return EVENT_LABELS[event] ?? ''
}

export function eventCategory(event: string): Exclude<LogCategory, 'all'> {
  if (GENERATION_EVENTS.has(event)) return 'generation'
  if (ACCOUNT_EVENTS.has(event)) return 'accounts'
  if (BACKEND_EVENTS.has(event) || /^(spidermonkey|camoufox|browser)_/.test(event)) return 'backend'
  return 'system'
}

const MUTATION_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE'])

export function isRoutineHttpRequest(record: Record<string, unknown>): boolean {
  if (str(record.event) !== 'http_request') return false
  if (str(record.error)) return false
  const status = num(record.status)
  if (status !== undefined && status >= 400) return false
  const method = str(record.method).toUpperCase()
  const category = str(record.category).toLowerCase()
  const route = str(record.route) || str(record.path)
  // Keep intentional management/admin write audits visible by default.
  if (MUTATION_METHODS.has(method) && category !== 'api' && !route.startsWith('/v1')) {
    return false
  }
  return true
}

export function matchesLevelFilter(level: LogLevel | undefined, tone: LogTone, filter: LevelFilter): boolean {
  if (filter === 'all') return true
  if (level) {
    if (filter === 'error') return level === 'error'
    return level === 'warn' || level === 'error'
  }
  if (filter === 'error') return tone === 'critical'
  return tone === 'critical' || tone === 'caution'
}

function formatMs(ms: number): string {
  if (ms < 1000) return `${Math.round(ms)}ms`
  return `${(ms / 1000).toFixed(ms < 10000 ? 2 : 1)}s`
}

function formatBackend(value: unknown): string {
  const raw = str(value)
  if (!raw) return ''
  if (raw === 'spidermonkey') return 'SpiderMonkey'
  if (raw === 'camoufox') return 'Camoufox'
  return raw
}

function formatEndpoint(value: unknown): string {
  const raw = str(value)
  if (!raw) return ''
  if (raw === 'chat_completions') return 'Chat'
  if (raw === 'responses') return 'Responses'
  if (raw === 'messages') return 'Messages'
  if (raw === 'gemini') return 'Gemini'
  return raw
}

function formatAction(value: unknown): string {
  const raw = str(value)
  if (!raw) return ''
  const labels: Record<string, string> = {
    retry: '重试',
    retry_same: '原地重试',
    switch_account: '切换账号',
    cool_and_switch: '冷却并切换账号',
    switch_backend: '切换后端',
    backend_switch: '切换后端',
    cooldown: '冷却账号',
    fail: '中止失败',
    recover: '恢复会话',
    rebuild_session: '重建会话',
    restart_browser: '重启浏览器',
    refresh_template: '刷新模板',
    tier_skip: '跳过不匹配等级',
    cancelled: '已取消',
  }
  return labels[raw] ?? raw
}

function joinParts(parts: Array<string | false | undefined | null>): string {
  return parts.filter((part): part is string => Boolean(part && part.trim())).join(' · ')
}

function fallbackSummarize(record: Record<string, unknown>): string {
  return Object.entries(record)
    .filter(([key, value]) => !['timestamp', 'event', 'id', 'level'].includes(key) && value !== '' && value !== null && value !== undefined)
    .map(([key, value]) => `${key}=${typeof value === 'object' ? JSON.stringify(value) : String(value)}`)
    .join('  ')
}

/** Builds a concise, human-readable Chinese one-line summary for a structured journal record. */
export function summarizeJournal(record: Record<string, unknown>): string {
  const event = str(record.event)
  const model = str(record.model)
  const backend = formatBackend(record.backend)
  const accountId = str(record.account_id)
  const elapsed = num(record.elapsed_ms)
  const ttft = num(record.ttft_ms)
  const status = num(record.status)
  const httpStatus = num(record.http_status)
  const upstreamStatus = num(record.upstream_status)
  const rpcCode = num(record.rpc_code)
  const code = str(record.code)
  const error = str(record.error)
  const phase = str(record.phase)
  const networkDetail = str(record.network_detail)
  const finishReason = str(record.finish_reason)

  switch (event) {
    case 'generation': {
      const endpoint = formatEndpoint(record.endpoint)
      const stream = typeof record.stream === 'boolean' ? (record.stream ? '流式' : '非流式') : ''
      const genMs = num(record.generation_ms)
      const normMs = num(record.normalize_ms)
      const totalMs = elapsed ?? (genMs !== undefined ? genMs + (normMs ?? 0) : undefined)
      const inTokens = num(record.input_tokens)
      const outTokens = num(record.output_tokens)
      const thoughtTokens = num(record.thought_tokens)
      const rounds = num(record.rounds)
      const attempts = num(record.attempts)
      let tokens = ''
      if (inTokens !== undefined || outTokens !== undefined) {
        tokens = `输入 ${inTokens ?? 0} / 输出 ${outTokens ?? 0}`
        if (thoughtTokens && thoughtTokens > 0) tokens += ` / 思考 ${thoughtTokens}`
      }
      const summary = joinParts([
        model,
        backend,
        endpoint && stream ? `${endpoint} ${stream}` : endpoint || stream,
        ttft !== undefined ? `首字 ${formatMs(ttft)}` : '',
        totalMs !== undefined ? `总计 ${formatMs(totalMs)}` : '',
        rounds && rounds > 1 ? `${rounds} 轮` : '',
        attempts && attempts > 1 ? `${attempts} 次尝试` : '',
        tokens,
        finishReason && finishReason !== 'STOP' ? `结束 ${finishReason}` : finishReason ? finishReason : '',
        error ? `错误 ${error}` : '',
        error && httpStatus !== undefined ? `HTTP ${httpStatus}` : '',
        upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : '',
        rpcCode !== undefined ? `RPC ${rpcCode}` : '',
        phase ? `阶段 ${phase}` : '',
        networkDetail,
      ])
      return summary || fallbackSummarize(record)
    }

    case 'generation_attempt': {
      const attempt = num(record.attempt)
      const probed = str(record.probed)
      return (
        joinParts([
          attempt !== undefined ? `第 ${attempt} 次` : '',
          model,
          backend,
          accountId,
          probed ? `探针 ${probed}` : record.probed === true ? '探针探测' : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'generation_attempt_failed': {
      const attempt = num(record.attempt)
      const round = num(record.round)
      const action = formatAction(record.action)
      const quotaScope = str(record.quota_scope)
      return (
        joinParts([
          attempt !== undefined ? `第 ${attempt} 次` : '',
          round && round > 1 ? `第 ${round} 轮` : '',
          model,
          backend,
          code || error,
          status !== undefined ? `HTTP ${status}` : '',
          upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : '',
          rpcCode !== undefined ? `RPC ${rpcCode}` : '',
          quotaScope ? `范围 ${quotaScope}` : '',
          phase ? `阶段 ${phase}` : '',
          networkDetail,
          action ? `决策 ${action}` : '',
          record.delivered === true ? '已开始输出' : '',
          elapsed !== undefined ? formatMs(elapsed) : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'generation_stream_terminal': {
      return (
        joinParts([
          model,
          finishReason ? `终态 ${finishReason}` : '',
          code || error,
          upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : '',
          rpcCode !== undefined ? `RPC ${rpcCode}` : '',
          phase ? `阶段 ${phase}` : '',
          accountId,
        ]) || fallbackSummarize(record)
      )
    }

    case 'generation_continuation':
    case 'generation_continuation_retry': {
      const round = num(record.round) ?? num(record.attempt)
      return (
        joinParts([
          round !== undefined ? `第 ${round} 轮` : '',
          model,
          finishReason,
          str(record.reason) || error || code,
          accountId,
        ]) || fallbackSummarize(record)
      )
    }

    case 'account_failure': {
      const cooldown = num(record.cooldown_seconds)
      const kind = str(record.kind) || str(record.reason) || code
      const scope = str(record.quota_scope) || str(record.scope)
      return (
        joinParts([
          accountId,
          kind,
          model,
          scope ? `范围 ${scope}` : '',
          cooldown !== undefined ? `冷却 ${formatDuration(cooldown)}` : '',
          upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : '',
          rpcCode !== undefined ? `RPC ${rpcCode}` : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'cooldown_probe': {
      const cooldown = num(record.cooldown_seconds)
      const outcome = str(record.outcome) || str(record.result) || str(record.status)
      return (
        joinParts([
          accountId,
          model,
          outcome,
          cooldown !== undefined ? `剩余 ${formatDuration(cooldown)}` : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'upstream_congestion': {
      const cooldown = num(record.cooldown_seconds)
      const windowSec = num(record.window_seconds)
      const reverted = num(record.reverted_accounts)
      const affected = num(record.accounts_affected) ?? num(record.count)
      return (
        joinParts([
          model,
          upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : status !== undefined ? `HTTP ${status}` : '',
          rpcCode !== undefined ? `RPC ${rpcCode}` : '',
          reverted !== undefined ? `恢复 ${reverted} 个账号` : '',
          affected !== undefined ? `影响 ${affected} 个账号` : '',
          windowSec !== undefined ? `窗口 ${formatDuration(windowSec)}` : '',
          cooldown !== undefined ? `冷却 ${formatDuration(cooldown)}` : '',
          formatAction(record.action),
        ]) || fallbackSummarize(record)
      )
    }

    case 'upstream_retry': {
      const attempt = num(record.attempt)
      const delay = num(record.delay_ms)
      return (
        joinParts([
          model,
          attempt !== undefined ? `第 ${attempt} 次` : '',
          code || str(record.reason),
          upstreamStatus !== undefined ? `上游 ${upstreamStatus}` : status !== undefined ? `HTTP ${status}` : '',
          rpcCode !== undefined ? `RPC ${rpcCode}` : '',
          delay !== undefined ? `等待 ${formatMs(delay)}` : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'tier_skip': {
      const tier = str(record.tier) || str(record.account_tier)
      const required = str(record.required_tier)
      return (
        joinParts([
          accountId,
          model,
          tier ? `等级 ${tier}` : '',
          required ? `需要 ${required}` : '',
          str(record.reason),
        ]) || fallbackSummarize(record)
      )
    }

    case 'browser_failure': {
      return (
        joinParts([
          code || error,
          backend,
          phase ? `阶段 ${phase}` : '',
          networkDetail,
          accountId,
        ]) || fallbackSummarize(record)
      )
    }

    case 'backend_switch':
    case 'backend_migrated': {
      const from = formatBackend(record.from_backend ?? record.from)
      const to = formatBackend(record.to_backend ?? record.to) || backend
      const cooldown = num(record.cooldown_seconds) ?? num(record.duration_seconds)
      return (
        joinParts([
          from && to ? `${from} → ${to}` : to,
          str(record.reason) || code,
          accountId,
          cooldown !== undefined ? `持续 ${formatDuration(cooldown)}` : '',
        ]) || fallbackSummarize(record)
      )
    }

    case 'http_request': {
      const method = str(record.method)
      const route = str(record.route) || str(record.path)
      const category = str(record.category)
      return (
        joinParts([
          method && route ? `${method} ${route}` : method || route,
          status !== undefined ? `HTTP ${status}` : '',
          elapsed !== undefined ? formatMs(elapsed) : '',
          category,
          error,
        ]) || fallbackSummarize(record)
      )
    }

    case 'listening': {
      const bind = str(record.bind)
      const port = num(record.port)
      return bind && port !== undefined ? `${bind}:${port}` : fallbackSummarize(record)
    }

    case 'config_saved':
      return record.restart_required === true ? '需要重启生效' : '已热更新生效'

    case 'debug_logging_changed': {
      const active = record.active === true
      const duration = num(record.duration_seconds)
      const reason = str(record.reason)
      const reasonLabel = reason === 'expired' ? '到期自动关闭' : reason === 'manual' ? '手动操作' : reason
      const durationLabel =
        active && duration !== undefined && duration > 0
          ? `时长 ${duration % 60 === 0 ? `${duration / 60} 分钟` : formatDuration(duration)}`
          : ''
      return (
        joinParts([
          active ? '已开启限时调试日志' : record.active === false ? '已关闭限时调试日志' : '',
          durationLabel,
          reasonLabel,
        ]) || fallbackSummarize(record)
      )
    }

    case 'browser_recycled':
      return record.force === true ? '强制回收浏览器' : '常规回收浏览器'

    case 'browser_idle_released': {
      const idle = num(record.idle_seconds)
      return idle !== undefined ? `空闲 ${formatDuration(idle)} 后释放` : fallbackSummarize(record)
    }

    case 'output_budget_exceeded': {
      const bytes = num(record.bytes) ?? num(record.output_bytes)
      return joinParts([model, bytes !== undefined ? `已达 ${formatBytes(bytes)}` : '', accountId]) || fallbackSummarize(record)
    }

    case 'spidermonkey_redirect': {
      const target = str(record.to) || str(record.target) || str(record.location) || `${str(record.host)}${str(record.path)}`
      return joinParts([status !== undefined ? `HTTP ${status}` : '', target, accountId]) || fallbackSummarize(record)
    }

    default:
      return fallbackSummarize(record)
  }
}

/** Filters out duplicate raw journal sources (`kind === 'raw_journal'` or legacy `management`). */
export function visibleRawSources(sources: LogSource[]): LogSource[] {
  return sources.filter((source) => {
    if (source.kind === 'raw_journal') return false
    if (source.kind === undefined && source.id === 'management') return false
    return true
  })
}

/** Formats a raw log source option label with kind, size, and modified time. */
export function formatSourceOption(source: LogSource, now = Date.now() / 1000): string {
  const name =
    source.kind === 'service' || source.id === 'service'
      ? `服务 stderr（${source.id}）`
      : source.kind === 'browser'
        ? `浏览器 · ${source.id}`
        : source.id
  const parts = [name, formatBytes(source.bytes)]
  if (source.modified) {
    const relative = formatRelative(source.modified, now)
    parts.push(relative !== '—' ? `${relative} · ${formatTimestamp(source.modified)}` : formatTimestamp(source.modified))
  }
  return parts.join(' · ')
}

/** Extracts searchable text for a journal record (summary + labels + key identifiers). */
export function searchableJournalText(record: Record<string, unknown>, summary: string): string {
  const parts = [
    str(record.event),
    eventLabel(record),
    summary,
    str(record.request_id),
    str(record.account_id),
    str(record.model),
    str(record.code),
    str(record.error),
    str(record.route),
    str(record.operation_id),
  ]
  return parts.filter(Boolean).join(' ').toLowerCase()
}

// ---------- Redaction for safe export ----------

interface RedactionState {
  accounts: Map<string, string>
  requests: Map<string, string>
}

function createRedactionState(): RedactionState {
  return { accounts: new Map(), requests: new Map() }
}

function mapAccount(id: string, state: RedactionState): string {
  let mapped = state.accounts.get(id)
  if (!mapped) {
    mapped = `account-${state.accounts.size + 1}`
    state.accounts.set(id, mapped)
  }
  return mapped
}

function mapRequest(id: string, state: RedactionState): string {
  let mapped = state.requests.get(id)
  if (!mapped) {
    mapped = `r${state.requests.size + 1}`
    state.requests.set(id, mapped)
  }
  return mapped
}

const TOKEN_COUNT_KEYS = new Set([
  'tokens',
  'input_tokens',
  'output_tokens',
  'thought_tokens',
  'prompt_tokens',
  'completion_tokens',
  'total_tokens',
  'cached_tokens',
  'max_tokens',
  'promptTokenCount',
  'candidatesTokenCount',
  'thoughtsTokenCount',
  'totalTokenCount',
  'cachedContentTokenCount',
])

const SENSITIVE_KEY_RE =
  /cookie|authorization|secret|password|api[_-]?key|admin[_-]?key|private[_-]?key|(?:access|refresh|session|id|auth)[_-]?token|bearer|sapisid(?:1p|3p)?hash/i

const EMAIL_RE = /\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b/g
const HEADER_SECRET_RE =
  /\b(Set-Cookie|Cookie|Proxy-Authorization|Authorization|X-Goog-Api-Key|X-Api-Key|X-Cookie-Import-Key)\s*:\s*([^\r\n]+)/gi
const COOKIE_PAIR_RE = /\b((?:__Secure-[13]PSID(?:TS|CC)?|__Secure-[13]PAPISID|SAPISID|APISID|HSID|SSID|SID|NID|SIDCC|OSID))=([^;\s"'}\]]+)/g
const SAPISIDHASH_RE = /\b(SAPISID(?:1P|3P)?HASH)([\s=:]+)[A-Za-z0-9._~+/=-]+/gi
const BEARER_RE = /\bBearer\s+[A-Za-z0-9._~+/=-]{6,}/gi
const PROXY_URL_CRED_RE = /\b((?:https?|socks5h?):\/\/)([^/\s@"'`]+):([^/\s@"'`]*)@/gi
const QUERY_SECRET_RE = /([?&](?:key|api_key|token|access_token)=)([^&\s"'#)}\]>,;]+)/gi
const API_KEY_RE = /\b(?:sk-[A-Za-z0-9_-]{12,}|AIza[A-Za-z0-9_-]{20,})\b/g
const WIN_USER_BACKSLASH_SUB_RE = /[A-Za-z]:\\Users\\[^\\/\r\n"'`]+(?=\\)/gi
const WIN_USER_SLASH_SUB_RE = /[A-Za-z]:\/Users\/[^\\/\r\n"'`]+(?=\/)/gi
const POSIX_USER_SUB_RE = /\/(?:home|Users)\/[^\\/\r\n"'`]+(?=\/)/g
const WIN_USER_BACKSLASH_RE = /[A-Za-z]:\\Users\\[^\\\s"'`]+/gi
const WIN_USER_SLASH_RE = /[A-Za-z]:\/Users\/[^/\s"'`]+/gi
const POSIX_USER_RE = /\/(?:home|Users)\/[^/\s"'`]+/g
const ACC_ID_RE = /\bacc_[A-Za-z0-9_-]+\b/g

function redactStringWithState(text: string, state: RedactionState): string {
  return text
    .replace(HEADER_SECRET_RE, (_, name: string) => `${name}: [redacted]`)
    .replace(COOKIE_PAIR_RE, (_, name: string) => `${name}=[redacted]`)
    .replace(SAPISIDHASH_RE, (_, name: string, sep: string) => `${name}${sep}[redacted]`)
    .replace(BEARER_RE, 'Bearer [redacted]')
    .replace(PROXY_URL_CRED_RE, (_, scheme: string) => `${scheme}[redacted]@`)
    .replace(QUERY_SECRET_RE, (_, prefix: string) => `${prefix}[redacted]`)
    .replace(API_KEY_RE, '[redacted-key]')
    .replace(EMAIL_RE, '[redacted-email]')
    .replace(WIN_USER_BACKSLASH_SUB_RE, '<USER_HOME>')
    .replace(WIN_USER_SLASH_SUB_RE, '<USER_HOME>')
    .replace(POSIX_USER_SUB_RE, '<USER_HOME>')
    .replace(WIN_USER_BACKSLASH_RE, '<USER_HOME>')
    .replace(WIN_USER_SLASH_RE, '<USER_HOME>')
    .replace(POSIX_USER_RE, '<USER_HOME>')
    .replace(ACC_ID_RE, (match) => mapAccount(match, state))
}

function redactValueWithState(value: unknown, key: string, state: RedactionState, inheritedSensitive = false): unknown {
  const sensitive = inheritedSensitive || (Boolean(key) && !TOKEN_COUNT_KEYS.has(key) && SENSITIVE_KEY_RE.test(key))
  if (typeof value === 'string') {
    if (!value) return value
    if (!inheritedSensitive && (key === 'account_id' || key === 'account')) return mapAccount(value, state)
    if (!inheritedSensitive && key === 'request_id') return mapRequest(value, state)
    if (!inheritedSensitive && key === 'email') return '[redacted-email]'
    if (sensitive) return '[redacted]'
    return redactStringWithState(value, state)
  }
  if (Array.isArray(value)) {
    return value.map((item) => redactValueWithState(item, key === 'email' ? 'email' : '', state, sensitive))
  }
  if (value && typeof value === 'object') {
    const out: Record<string, unknown> = {}
    for (const [k, v] of Object.entries(value as Record<string, unknown>)) {
      out[k] = redactValueWithState(v, k, state, sensitive)
    }
    return out
  }
  return value
}

/** Redacts a list of journal records deterministically (`account-N`, `rN`, emails/cookies/paths). */
export function redactJournalRecords(records: ReadonlyArray<Record<string, unknown>>): Record<string, unknown>[] {
  const state = createRedactionState()
  return records.map((record) => redactValueWithState(record, '', state) as Record<string, unknown>)
}

/** Redacts raw log text lines deterministically (account IDs, emails, cookies, user paths). */
export function redactRawLines(lines: ReadonlyArray<string>): string[] {
  const state = createRedactionState()
  return lines.map((line) => redactStringWithState(line, state))
}

export function exportJournalJsonl(records: ReadonlyArray<Record<string, unknown>>, redacted: boolean): string {
  const items = redacted ? redactJournalRecords(records) : records
  return items.map((record) => JSON.stringify(record)).join('\n') + (items.length ? '\n' : '')
}

export function exportRawLog(lines: ReadonlyArray<string>, redacted: boolean): string {
  const items = redacted ? redactRawLines(lines) : lines
  return items.join('\n') + (items.length ? '\n' : '')
}
