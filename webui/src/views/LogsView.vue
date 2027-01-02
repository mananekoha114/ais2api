<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter, type LocationQueryRaw } from 'vue-router'
import DebugLoggingBar from '../components/DebugLoggingBar.vue'
import FIcon from '../components/FIcon.vue'
import FInfoBar from '../components/FInfoBar.vue'
import FToggle from '../components/FToggle.vue'
import PageHeader from '../components/PageHeader.vue'
import ProgressRing from '../components/ProgressRing.vue'
import { ApiError, api, describeError } from '../api/client'
import { base64ToBytes, isRaw, readLogStream, readLogs, type LogBatch } from '../api/logs'
import type { DebugLoggingState, DiagnosticsResponse, JournalEntry, LogLevel, LogSource } from '../api/types'
import { downloadFile } from '../stores/ui'
import { formatTimestamp } from '../utils/format'
import {
  CATEGORY_OPTIONS,
  effectiveLevel,
  eventCategory,
  eventLabel,
  exportJournalJsonl,
  exportRawLog,
  formatSourceOption,
  isRoutineHttpRequest,
  journalTone,
  matchesLevelFilter,
  rawTone,
  searchableJournalText,
  summarizeJournal,
  visibleRawSources,
  type LevelFilter,
  type LogCategory,
  type LogTone,
} from '../utils/logs'

interface Line {
  n: number
  cursor?: string
  text: string
  /** Structured journal record; absent for raw sources. */
  record?: Record<string, unknown>
  event?: string
  label?: string
  level?: LogLevel
  category?: Exclude<LogCategory, 'all'>
  routineHttp?: boolean
  requestId?: string
  accountId?: string
  searchText: string
  time?: number
  timeText?: string
  tone: LogTone
}

const MAX_LINES = 20000
const TRIM_SLACK = 1024
const RENDER_LIMIT = 1500
const QUERY_DEBOUNCE_MS = 150
const JOURNAL_TAIL_COUNT = 500
const RAW_TAIL_BYTES = 262144

const route = useRoute()
const router = useRouter()

const sources = ref<LogSource[]>([])
const sourceId = ref('') // '' = structured management journal
const tailOnly = ref(true)
const following = ref(true)
const wrap = ref(true)
const query = ref('')
const debouncedQuery = ref('')
let queryTimer: ReturnType<typeof setTimeout> | undefined
const levelFilter = ref<LevelFilter>('all')
const category = ref<LogCategory>('all')
const hideRoutineHttp = ref(true)
const focusRequestId = ref('')
const focusAccountId = ref('')
const focusLoading = ref(false)
const focusError = ref('')
const rawTruncatedHead = ref(false)

const state = ref<'idle' | 'connecting' | 'live' | 'retrying' | 'paused'>('idle')
const error = ref('')
const notice = ref('')
const debugLogging = ref<DebugLoggingState | null>(null)
const debugLoading = ref(true)
const expanded = ref<number | null>(null)
const atBottom = ref(true)
const viewport = ref<HTMLElement>()

// Lines live outside Vue's reactivity; `version` is bumped once per frame.
// `lineHead` tracks the logical window start so full-buffer appends compact
// lazily every `TRIM_SLACK` evictions instead of slicing 20k items per batch.
let lines: Line[] = []
let lineHead = 0
let focusLines: Line[] = []
let counter = 0
const version = ref(0)
let frame = 0
const schedule = () => {
  if (frame) return
  frame = requestAnimationFrame(() => {
    frame = 0
    version.value++
  })
}

let controller: AbortController | null = null
let focusController: AbortController | null = null
let sourcesController: AbortController | null = null
let debugController: AbortController | null = null
let debugRevision = 0
let mountController: AbortController | null = null
let unmounted = false
let cursor = ''
let decoder = new TextDecoder()
let partial = ''

const filteredSources = computed(() => visibleRawSources(sources.value))
const hasFocus = computed(() => Boolean(focusRequestId.value || focusAccountId.value))

async function loadSources(signal?: AbortSignal) {
  if (unmounted || signal?.aborted) return
  sourcesController?.abort()
  const local = new AbortController()
  sourcesController = local
  const onExternalAbort = () => local.abort()
  if (signal) signal.addEventListener('abort', onExternalAbort, { once: true })
  try {
    const response = await api.get<{ sources: LogSource[] }>('/logs/sources', { signal: local.signal })
    if (unmounted || local.signal.aborted || signal?.aborted) return
    sources.value = response.sources ?? []
  } catch (e) {
    if (unmounted || local.signal.aborted || signal?.aborted || (e instanceof DOMException && e.name === 'AbortError')) return
    error.value = describeError(e)
  } finally {
    signal?.removeEventListener('abort', onExternalAbort)
    if (sourcesController === local) sourcesController = null
  }
}

function onDebugLoggingUpdated(next: DebugLoggingState) {
  debugRevision += 1
  debugController?.abort()
  debugController = null
  debugLoading.value = false
  debugLogging.value = next
}

async function loadDebugLogging(signal?: AbortSignal): Promise<DebugLoggingState | null> {
  if (unmounted || signal?.aborted) return null
  const rev = debugRevision
  if (debugLogging.value === null) debugLoading.value = true
  debugController?.abort()
  const local = new AbortController()
  debugController = local
  const onExternalAbort = () => local.abort()
  if (signal) signal.addEventListener('abort', onExternalAbort, { once: true })
  try {
    const response = await api.get<DiagnosticsResponse>('/diagnostics', { signal: local.signal })
    if (unmounted || local.signal.aborted || signal?.aborted || rev !== debugRevision) {
      return null
    }
    if (response && 'debug_logging' in response) {
      const next = response.debug_logging ?? null
      debugLogging.value = next
      return next
    }
    return null
  } catch {
    // Keep log streaming functional even if diagnostics is unavailable or aborted.
    return null
  } finally {
    signal?.removeEventListener('abort', onExternalAbort)
    if (debugController === local) debugController = null
    if (!unmounted) debugLoading.value = false
  }
}

function toJournalLine(entry: JournalEntry): Line {
  const record = entry.record ?? {}
  const event = String(record.event ?? 'record')
  const level = effectiveLevel(record)
  const text = summarizeJournal(record)
  const time = typeof record.timestamp === 'number' ? record.timestamp : undefined
  return {
    n: counter++,
    cursor: entry.cursor,
    record,
    event,
    label: eventLabel(record),
    level,
    category: eventCategory(event),
    routineHttp: isRoutineHttpRequest(record),
    requestId: typeof record.request_id === 'string' ? record.request_id : undefined,
    accountId: typeof record.account_id === 'string' ? record.account_id : undefined,
    searchText: searchableJournalText(record, text),
    time,
    timeText: formatTimestamp(time),
    text,
    tone: journalTone(record),
  }
}

const ANSI = /\x1b\[[0-9;]*[A-Za-z]/g

function append(batch: LogBatch) {
  if (isRaw(batch)) {
    if (batch.truncated_head) rawTruncatedHead.value = true
    if (!batch.data) return
    partial += decoder.decode(base64ToBytes(batch.data), { stream: true })
    const parts = partial.split('\n')
    partial = parts.pop() ?? ''
    for (let text of parts) {
      text = text.replace(/\r$/, '').replace(ANSI, '')
      lines.push({
        n: counter++,
        text,
        searchText: text.toLowerCase(),
        tone: rawTone(text),
      })
    }
  } else {
    for (const entry of batch.entries) {
      lines.push(toJournalLine(entry))
    }
  }
  const overflow = lines.length - lineHead - MAX_LINES
  if (overflow > 0) {
    lineHead += overflow
    if (lineHead >= TRIM_SLACK) {
      lines = lines.slice(lineHead)
      lineHead = 0
    }
  }
  schedule()
}

function resetBuffer() {
  lines = []
  lineHead = 0
  partial = ''
  decoder = new TextDecoder()
  rawTruncatedHead.value = false
  expanded.value = null
  version.value++
}

const sleep = (ms: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    if (signal.aborted) {
      resolve()
      return
    }
    const onAbort = () => {
      clearTimeout(t)
      resolve()
    }
    const t = setTimeout(() => {
      signal.removeEventListener('abort', onAbort)
      resolve()
    }, ms)
    signal.addEventListener('abort', onAbort, { once: true })
  })

function streamStartOptions() {
  const hasResumeCursor = cursor !== '' && cursor !== '0'
  if (!sourceId.value) {
    return {
      cursor: hasResumeCursor ? cursor : '0',
      tail: hasResumeCursor ? undefined : JOURNAL_TAIL_COUNT,
    }
  }
  return {
    source: sourceId.value,
    cursor: hasResumeCursor ? cursor : tailOnly.value ? undefined : '0',
    tail_bytes: !hasResumeCursor && tailOnly.value ? RAW_TAIL_BYTES : undefined,
  }
}

async function follow() {
  if (unmounted) return
  controller?.abort()
  const local = new AbortController()
  controller = local
  error.value = ''
  let delay = 1000
  while (!unmounted && !local.signal.aborted) {
    state.value = 'connecting'
    try {
      const start = streamStartOptions()
      cursor = await readLogStream({
        ...start,
        limit: 500,
        signal: local.signal,
        onOpen: () => {
          if (unmounted || local.signal.aborted) return
          state.value = 'live'
          error.value = ''
          delay = 1000
        },
        onBatch: (batch, next) => {
          if (unmounted || local.signal.aborted) return
          append(batch)
          cursor = next
        },
      })
    } catch (e) {
      if (unmounted || local.signal.aborted) break
      if (e instanceof ApiError && e.reason === 'log_truncated') {
        notice.value = '日志文件已被截断或轮换，已从头重新读取。'
        resetBuffer()
        cursor = ''
        continue
      }
      if (e instanceof ApiError && (e.status === 401 || e.status === 404)) {
        error.value = describeError(e)
        state.value = 'idle'
        return
      }
      error.value = describeError(e)
    }
    if (local.signal.aborted) break
    state.value = 'retrying'
    await sleep(delay, local.signal)
    delay = Math.min(delay * 2, 15000)
  }
}

function stop(paused = true) {
  controller?.abort()
  controller = null
  state.value = paused ? 'paused' : 'idle'
}

function restart() {
  if (unmounted) return
  stop(false)
  resetBuffer()
  notice.value = ''
  cursor = ''
  if (following.value) follow()
  else readOnce()
}

/** History-only mode: page through to the current end, then stop. */
async function readOnce() {
  if (unmounted) return
  controller?.abort()
  const local = new AbortController()
  controller = local
  state.value = 'connecting'
  try {
    for (;;) {
      if (unmounted || local.signal.aborted) return
      const start = streamStartOptions()
      const batch = await readLogs({
        ...start,
        limit: 500,
        signal: local.signal,
      })
      if (unmounted || local.signal.aborted) return
      append(batch)
      cursor = batch.next_cursor
      if (!batch.has_more || local.signal.aborted) break
    }
    if (!unmounted && !local.signal.aborted) state.value = 'paused'
  } catch (e) {
    if (!unmounted && !local.signal.aborted) {
      error.value = describeError(e)
      state.value = 'idle'
    }
  }
}

function singleQuery(value: unknown): string {
  if (typeof value === 'string') return value.trim()
  if (Array.isArray(value) && typeof value[0] === 'string') return value[0].trim()
  return ''
}

function syncFocusToRoute(reqId: string, accId: string) {
  const currentReq = singleQuery(route.query.request_id)
  const currentAcc = singleQuery(route.query.account_id)
  if (currentReq === reqId && currentAcc === accId) return
  const nextQuery: LocationQueryRaw = { ...route.query }
  if (reqId) nextQuery.request_id = reqId
  else delete nextQuery.request_id
  if (accId) nextQuery.account_id = accId
  else delete nextQuery.account_id
  void router.replace({ query: nextQuery }).catch(() => {})
}

async function fetchFocusHistory(reqId: string, accId: string) {
  if (unmounted) return
  focusController?.abort()
  if (!reqId && !accId) {
    focusController = null
    focusLines = []
    focusLoading.value = false
    focusError.value = ''
    version.value++
    return
  }
  const local = new AbortController()
  focusController = local
  focusLoading.value = true
  focusError.value = ''
  focusLines = []
  version.value++
  try {
    const batch = await readLogs({
      request_id: reqId || undefined,
      account_id: accId || undefined,
      tail: JOURNAL_TAIL_COUNT,
      signal: local.signal,
    })
    if (local.signal.aborted) return
    if (!isRaw(batch)) {
      focusLines = batch.entries.map(toJournalLine)
      version.value++
    }
  } catch (e) {
    if (!local.signal.aborted) focusError.value = describeError(e)
  } finally {
    if (focusController === local) focusLoading.value = false
  }
}

function applyFocus(reqId: string, accId: string, syncRoute = true) {
  const cleanReq = reqId.trim()
  const cleanAcc = accId.trim()
  if (!cleanReq && !cleanAcc) {
    clearFocus(syncRoute)
    return
  }
  const changed = focusRequestId.value !== cleanReq || focusAccountId.value !== cleanAcc
  focusRequestId.value = cleanReq
  focusAccountId.value = cleanAcc
  if (sourceId.value) sourceId.value = ''
  if (syncRoute) syncFocusToRoute(cleanReq, cleanAcc)
  if (changed || (!focusLines.length && !focusLoading.value)) {
    void fetchFocusHistory(cleanReq, cleanAcc)
  }
}

function focusRequest(id: string) {
  applyFocus(id, '', true)
}

function focusAccount(id: string) {
  applyFocus('', id, true)
}

function clearFocus(syncRoute = true) {
  focusController?.abort()
  focusController = null
  focusRequestId.value = ''
  focusAccountId.value = ''
  focusLoading.value = false
  focusError.value = ''
  focusLines = []
  if (syncRoute) syncFocusToRoute('', '')
  version.value++
}

watch(following, (value) => {
  if (value) follow()
  else stop()
})
watch([sourceId, tailOnly], restart)
watch(
  () => [singleQuery(route.query.request_id), singleQuery(route.query.account_id)] as const,
  ([reqId, accId]) => {
    if (reqId === focusRequestId.value && accId === focusAccountId.value) return
    applyFocus(reqId, accId, false)
  },
)

onMounted(async () => {
  const initialReq = singleQuery(route.query.request_id)
  const initialAcc = singleQuery(route.query.account_id)
  if (initialReq || initialAcc) {
    applyFocus(initialReq, initialAcc, false)
  }
  const localMount = new AbortController()
  mountController = localMount
  void loadDebugLogging(localMount.signal)
  await loadSources(localMount.signal)
  if (unmounted || localMount.signal.aborted) return
  restart()
})

watch(query, (value) => {
  if (queryTimer !== undefined) {
    clearTimeout(queryTimer)
    queryTimer = undefined
  }
  if (!value.trim()) {
    debouncedQuery.value = ''
    return
  }
  queryTimer = setTimeout(() => {
    queryTimer = undefined
    debouncedQuery.value = value
  }, QUERY_DEBOUNCE_MS)
})

onBeforeUnmount(() => {
  unmounted = true
  if (queryTimer !== undefined) {
    clearTimeout(queryTimer)
    queryTimer = undefined
  }
  mountController?.abort()
  mountController = null
  sourcesController?.abort()
  sourcesController = null
  debugController?.abort()
  debugController = null
  stop(false)
  focusController?.abort()
  focusController = null
  cancelAnimationFrame(frame)
})

// ---------- Filtering & Rendering ----------

interface DatasetWindow {
  readonly items: Line[]
  readonly start: number
  readonly length: number
}

const activeDataset = computed<DatasetWindow>(() => {
  void version.value
  if (!sourceId.value && hasFocus.value) {
    const req = focusRequestId.value
    const acc = focusAccountId.value
    const merged: Line[] = []
    const seen = new Set<string>()
    const keyOf = (line: Line) => line.cursor || (typeof line.record?.id === 'string' && line.record.id ? `id:${line.record.id}` : '')
    const matchesFocus = (line: Line) => (!req || line.requestId === req) && (!acc || line.accountId === acc)
    for (const line of focusLines) {
      if (!matchesFocus(line)) continue
      const key = keyOf(line)
      if (key) seen.add(key)
      merged.push(line)
    }
    for (let i = lineHead; i < lines.length; i++) {
      const line = lines[i]
      if (!matchesFocus(line)) continue
      const key = keyOf(line)
      if (key && seen.has(key)) continue
      if (key) seen.add(key)
      merged.push(line)
    }
    return { items: merged, start: 0, length: merged.length }
  }
  return { items: lines, start: lineHead, length: lines.length - lineHead }
})

const baseState = computed(() => {
  const { items, start } = activeDataset.value
  const raw = Boolean(sourceId.value)
  const hideHttp = hideRoutineHttp.value && !focusRequestId.value
  const cat = category.value
  const filterJournal = !raw && (hideHttp || cat !== 'all')
  let warn = 0
  let err = 0
  if (!filterJournal) {
    for (let i = start; i < items.length; i++) {
      const line = items[i]
      if (line.level === 'error' || (!line.level && line.tone === 'critical')) err++
      else if (line.level === 'warn' || (!line.level && line.tone === 'caution')) warn++
    }
    return { items, start, length: items.length - start, counts: { warn, error: err, warnAndError: warn + err } }
  }
  const filtered: Line[] = []
  for (let i = start; i < items.length; i++) {
    const line = items[i]
    if (hideHttp && line.routineHttp) continue
    if (cat !== 'all' && line.category !== cat) continue
    filtered.push(line)
    if (line.level === 'error' || (!line.level && line.tone === 'critical')) err++
    else if (line.level === 'warn' || (!line.level && line.tone === 'caution')) warn++
  }
  return { items: filtered, start: 0, length: filtered.length, counts: { warn, error: err, warnAndError: warn + err } }
})

const levelCounts = computed(() => baseState.value.counts)

const visible = computed(() => {
  const { items, start, length } = baseState.value
  const level = levelFilter.value
  const q = debouncedQuery.value.trim().toLowerCase()
  if (level === 'all' && !q) {
    const sliceStart = Math.max(start, items.length - RENDER_LIMIT)
    return { total: length, rows: items.slice(sliceStart) }
  }
  const matched: Line[] = []
  for (let i = start; i < items.length; i++) {
    const line = items[i]
    if (!matchesLevelFilter(line.level, line.tone, level)) continue
    if (q && !line.searchText.includes(q)) continue
    matched.push(line)
  }
  return { total: matched.length, rows: matched.length > RENDER_LIMIT ? matched.slice(-RENDER_LIMIT) : matched }
})

const hasBuffer = computed(() => activeDataset.value.length > 0)

function toggleExpand(n: number) {
  expanded.value = expanded.value === n ? null : n
}

function onScroll() {
  const el = viewport.value
  if (!el) return
  atBottom.value = el.scrollHeight - el.scrollTop - el.clientHeight < 32
}
function scrollToEnd() {
  const el = viewport.value
  if (el) el.scrollTop = el.scrollHeight
  atBottom.value = true
}
watch(version, async () => {
  if (!atBottom.value) return
  await nextTick()
  scrollToEnd()
})

const stateLabel = computed(
  () =>
    ({
      idle: { text: '未连接', tone: '' },
      connecting: { text: '连接中', tone: '' },
      live: { text: '实时', tone: 'success' },
      retrying: { text: '重连中', tone: 'caution' },
      paused: { text: '已暂停', tone: '' },
    })[state.value],
)

function download(redacted: boolean) {
  const isJournal = !sourceId.value
  const { items, start } = activeDataset.value
  const dataset = start === 0 ? items : items.slice(start)
  const body = isJournal
    ? exportJournalJsonl(
        dataset.map((l) => l.record ?? {}),
        redacted,
      )
    : exportRawLog(
        dataset.map((l) => l.text),
        redacted,
      )
  const stamp = new Date().toISOString().replace(/[:.]/g, '-')
  const suffix = redacted ? '-redacted' : ''
  downloadFile(`ais2api-${sourceId.value || 'journal'}${suffix}-${stamp}.${isJournal ? 'jsonl' : 'log'}`, body, 'text/plain')
}

function clearView() {
  lines = []
  lineHead = 0
  focusLines = []
  expanded.value = null
  version.value++
}
</script>

<template>
  <div class="logs-page">
    <PageHeader title="日志" subtitle="结构化事件与实时推送，支持按级别、分类与请求链路筛选。">
      <button type="button" class="btn" :disabled="!hasBuffer" @click="download(true)">
        <FIcon name="shield" />脱敏导出
      </button>
      <button type="button" class="btn" :disabled="!hasBuffer" @click="download(false)">
        <FIcon name="arrow_download" />原始导出
      </button>
      <button type="button" class="btn subtle" @click="clearView"><FIcon name="eraser" />清屏</button>
    </PageHeader>

    <div class="stack" style="--gap: 12px">
      <FInfoBar v-if="error && state !== 'live'" severity="error" :message="error" />
      <FInfoBar v-if="notice" severity="warning" :message="notice" closable @close="notice = ''" />

      <DebugLoggingBar
        :state="debugLogging"
        :loading="debugLoading"
        :refresh="() => loadDebugLogging()"
        :routine-http-hidden="!sourceId && hideRoutineHttp && !focusRequestId"
        @updated="onDebugLoggingUpdated"
        @show-all-http="hideRoutineHttp = false"
      />

      <div class="toolbar card">
        <div class="toolbar-row">
          <div class="field source">
            <label for="log-source" class="sr-only">日志源</label>
            <select id="log-source" v-model="sourceId" class="select">
              <option value="">结构化日志（管理 journal）</option>
              <option v-for="s in filteredSources" :key="s.id" :value="s.id">{{ formatSourceOption(s) }}</option>
            </select>
          </div>
          <button
            type="button"
            class="btn subtle icon-only"
            title="刷新日志源列表"
            aria-label="刷新日志源列表"
            @click="loadSources()"
          >
            <FIcon name="arrow_clockwise" />
          </button>
          <div class="input-group filter">
            <span class="lead"><FIcon name="filter" /></span>
            <input v-model="query" class="input has-lead" type="search" placeholder="搜索事件、模型、请求 ID 或账号 ID" aria-label="过滤日志" />
          </div>
          <div class="row toggles">
            <FToggle v-model="following" on-text="跟踪" off-text="跟踪" label="实时跟踪" />
            <FToggle v-model="wrap" on-text="换行" off-text="换行" label="自动换行" />
            <FToggle v-if="sourceId" v-model="tailOnly" on-text="仅末尾" off-text="全部" label="仅读取末尾 256 KiB" />
          </div>
          <span class="state badge" :class="stateLabel.tone">
            <ProgressRing v-if="state === 'connecting' || state === 'retrying'" :size="12" />
            <span v-else class="dot" :class="stateLabel.tone" />
            {{ stateLabel.text }}
          </span>
        </div>

        <div class="toolbar-row filters-row">
          <div class="segmented level-pills" role="group" aria-label="日志级别筛选">
            <button type="button" :aria-pressed="levelFilter === 'all'" @click="levelFilter = 'all'">全部</button>
            <button type="button" :aria-pressed="levelFilter === 'warn'" @click="levelFilter = 'warn'">
              警告+错误
              <span class="pill-count" :class="{ caution: levelCounts.warnAndError > 0 }">{{ levelCounts.warnAndError }}</span>
            </button>
            <button type="button" :aria-pressed="levelFilter === 'error'" @click="levelFilter = 'error'">
              仅错误
              <span class="pill-count" :class="{ critical: levelCounts.error > 0 }">{{ levelCounts.error }}</span>
            </button>
          </div>

          <span class="level-summary t-caption t-secondary" aria-label="警告与错误计数">
            警告 {{ levelCounts.warn }} · 错误 {{ levelCounts.error }}
          </span>

          <div v-if="!sourceId" class="segmented category-pills" role="group" aria-label="事件分类筛选">
            <button
              v-for="item in CATEGORY_OPTIONS"
              :key="item.value"
              type="button"
              :aria-pressed="category === item.value"
              @click="category = item.value"
            >
              {{ item.label }}
            </button>
          </div>

          <FToggle
            v-if="!sourceId"
            v-model="hideRoutineHttp"
            class="http-toggle"
            on-text="隐藏常规 HTTP"
            off-text="显示全部 HTTP"
            label="隐藏状态码小于 400 的常规 http_request"
          />
        </div>
      </div>

      <div v-if="hasFocus" class="focus-banner card" role="status">
        <FIcon name="search" />
        <span class="focus-text">
          <template v-if="focusRequestId">正在追踪请求 <code class="mono">{{ focusRequestId }}</code></template>
          <template v-if="focusRequestId && focusAccountId"> · </template>
          <template v-if="focusAccountId">仅看账号 <code class="mono">{{ focusAccountId }}</code></template>
        </span>
        <ProgressRing v-if="focusLoading" :size="14" label="正在查询匹配历史…" />
        <span v-else-if="focusError" class="t-caption focus-error">历史查询失败：{{ focusError }}</span>
        <button type="button" class="btn subtle clear-focus" @click="clearFocus()">
          <FIcon name="filter_dismiss" />清除聚焦
        </button>
      </div>

      <div class="viewer card" :class="{ wrap }">
        <div ref="viewport" class="viewport" role="log" aria-live="off" tabindex="0" @scroll.passive="onScroll">
          <p v-if="sourceId && rawTruncatedHead" class="truncated t-caption t-secondary">
            已从日志末尾 256 KiB 开始读取。关闭“仅末尾”可读取完整文件。
          </p>
          <p v-if="visible.total > visible.rows.length" class="truncated t-caption t-secondary">
            仅显示最近 {{ visible.rows.length }} 条（共 {{ visible.total }} 条匹配）。导出可获取当前缓冲内的全部日志。
          </p>
          <template v-if="!sourceId">
            <div
              v-for="line in visible.rows"
              :key="line.n"
              class="line journal"
              :class="[line.tone, { open: expanded === line.n }]"
              role="button"
              tabindex="0"
              :aria-expanded="expanded === line.n"
              @click="toggleExpand(line.n)"
              @keydown.enter.self="toggleExpand(line.n)"
              @keydown.space.self.prevent="toggleExpand(line.n)"
            >
              <span class="time">{{ line.timeText }}</span>
              <span class="event">{{ line.event }}</span>
              <span v-if="line.label" class="event-label">{{ line.label }}</span>
              <span class="text">{{ line.text }}</span>
              <div v-if="expanded === line.n" class="detail-box" @click.stop @keydown.enter.stop @keydown.space.stop>
                <div v-if="line.requestId || line.accountId" class="detail-actions">
                  <button
                    v-if="line.requestId"
                    type="button"
                    class="btn subtle"
                    @click="focusRequest(line.requestId)"
                  >
                    <FIcon name="search" />追踪此请求
                  </button>
                  <button
                    v-if="line.accountId"
                    type="button"
                    class="btn subtle"
                    @click="focusAccount(line.accountId)"
                  >
                    <FIcon name="people" />仅看此账号
                  </button>
                </div>
                <pre class="detail">{{ JSON.stringify(line.record, null, 2) }}</pre>
              </div>
            </div>
          </template>
          <template v-else>
            <div v-for="line in visible.rows" :key="line.n" class="line raw" :class="line.tone">{{ line.text || ' ' }}</div>
          </template>
          <p v-if="!visible.rows.length && state !== 'connecting' && !focusLoading" class="empty t-secondary">
            {{ debouncedQuery || levelFilter !== 'all' || category !== 'all' || hasFocus ? '没有匹配的日志' : '暂无日志' }}
          </p>
        </div>
        <button v-if="!atBottom" type="button" class="btn accent jump" @click="scrollToEnd"><FIcon name="arrow_down" />最新</button>
      </div>
    </div>
  </div>
</template>

<style scoped>
.toolbar {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 12px;
}
.toolbar-row {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 12px;
}
.filters-row {
  padding-top: 8px;
  border-top: 1px solid var(--divider);
}
.source {
  flex: 1 1 240px;
  max-width: 380px;
}
.filter {
  flex: 1 1 200px;
  max-width: 320px;
}
.toggles {
  gap: 16px;
  flex-wrap: wrap;
}
.state {
  margin-left: auto;
}
.pill-count {
  display: inline-block;
  margin-left: 4px;
  font-variant-numeric: tabular-nums;
  opacity: 0.85;
}
.pill-count.caution {
  color: var(--caution);
  font-weight: 600;
}
.pill-count.critical {
  color: var(--critical);
  font-weight: 600;
}
.level-summary {
  font-variant-numeric: tabular-nums;
}
.category-pills {
  flex-wrap: wrap;
}
.http-toggle {
  margin-left: auto;
}
.focus-banner {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px 12px;
  padding: 8px 12px;
  border-color: var(--accent);
}
.focus-text {
  font-size: 13px;
}
.focus-error {
  color: var(--critical);
}
.clear-focus {
  margin-left: auto;
}
.viewer {
  position: relative;
  overflow: hidden;
}
.viewport {
  height: calc(100dvh - 370px);
  min-height: 320px;
  overflow: auto;
  padding: 8px 0;
  font-family: var(--font-mono);
  font-size: 12.5px;
  line-height: 20px;
  background: var(--card-secondary);
}
.line {
  padding: 0 14px;
  white-space: pre;
  border-left: 3px solid transparent;
}
.wrap .line {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}
.line:hover {
  background: var(--subtle-secondary);
}
.line.critical {
  border-left-color: var(--critical);
}
.line.critical .event,
.raw.critical {
  color: var(--critical);
}
.line.caution {
  border-left-color: var(--caution);
}
.line.caution .event {
  color: var(--caution);
}
.journal {
  cursor: pointer;
}
.journal:focus-visible {
  outline: 2px solid var(--accent);
  outline-offset: -2px;
}
.journal .time {
  color: var(--text-tertiary);
  margin-right: 12px;
}
.journal .event {
  font-weight: 600;
  margin-right: 8px;
}
.journal .event-label {
  margin-right: 12px;
  font-family: var(--font-text);
  font-size: 12px;
  color: var(--text-secondary);
}
.journal .text {
  color: var(--text-secondary);
}
.journal.open {
  background: var(--subtle-secondary);
}
.detail-box {
  margin: 6px 0 8px;
  cursor: default;
}
.detail-actions {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-bottom: 6px;
  font-family: var(--font-text);
}
.detail {
  margin: 0;
  padding: 8px 12px;
  white-space: pre-wrap;
  border-radius: var(--radius-control);
  background: var(--control-alt-secondary);
  color: var(--text-primary);
  cursor: text;
}
.truncated,
.empty {
  padding: 4px 14px 8px;
  font-family: var(--font-text);
}
.empty {
  padding: 32px;
  text-align: center;
}
.jump {
  position: absolute;
  right: 16px;
  bottom: 16px;
  box-shadow: var(--shadow-flyout);
}
@media (max-width: 640px) {
  .viewport {
    height: calc(100dvh - 420px);
    font-size: 12px;
  }
  .source,
  .filter {
    max-width: none;
  }
  .http-toggle {
    margin-left: 0;
  }
  .journal .time {
    display: block;
    margin: 0;
    font-size: 11px;
  }
}
</style>
