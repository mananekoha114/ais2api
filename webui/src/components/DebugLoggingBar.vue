<script setup lang="ts">
import { computed, onUnmounted, ref, watch } from 'vue'
import FIcon from './FIcon.vue'
import FInfoBar from './FInfoBar.vue'
import ProgressRing from './ProgressRing.vue'
import { describeError, setDebugLogging } from '../api/client'
import type { DebugLoggingState } from '../api/types'

const props = defineProps<{
  state: DebugLoggingState | null
  loading?: boolean
  refresh: () => Promise<DebugLoggingState | null>
  routineHttpHidden?: boolean
}>()

const emit = defineEmits<{
  updated: [state: DebugLoggingState]
  showAllHttp: []
}>()

const PRESETS = [5, 10, 30] as const
type PresetMinutes = (typeof PRESETS)[number]

const MAX_EXPIRY_RETRIES = 3
const EXPIRY_RETRY_DELAY_MS = 2000

const remainingSeconds = ref(0)
const busy = ref<'5' | '10' | '30' | 'stop' | null>(null)
const refreshing = ref(false)
const syncUncertain = ref(false)
const actionError = ref('')

let tickTimer: ReturnType<typeof setInterval> | null = null
let retryTimer: ReturnType<typeof setTimeout> | null = null
let deadlineMs: number | null = null
let visibilityBound = false
let expiryRetriesUsed = 0
let syncToken = 0
let unmounted = false

function unbindVisibility() {
  if (visibilityBound && typeof document !== 'undefined') {
    document.removeEventListener('visibilitychange', onVisibilityChange)
    visibilityBound = false
  }
}

function bindVisibility() {
  if (!visibilityBound && typeof document !== 'undefined') {
    document.addEventListener('visibilitychange', onVisibilityChange)
    visibilityBound = true
  }
}

function stopTimer() {
  if (tickTimer !== null) {
    clearInterval(tickTimer)
    tickTimer = null
  }
  unbindVisibility()
}

function clearRetryTimer() {
  if (retryTimer !== null) {
    clearTimeout(retryTimer)
    retryTimer = null
  }
}

function onVisibilityChange() {
  if (typeof document !== 'undefined' && document.visibilityState === 'visible') {
    recomputeRemaining()
  }
}

function recomputeRemaining() {
  if (deadlineMs === null) return
  const nextRemaining = Math.max(0, Math.ceil((deadlineMs - Date.now()) / 1000))
  remainingSeconds.value = nextRemaining
  if (nextRemaining <= 0) {
    deadlineMs = null
    stopTimer()
    void triggerExpirySync(false)
  }
}

function startTimer() {
  stopTimer()
  bindVisibility()
  tickTimer = setInterval(() => {
    recomputeRemaining()
  }, 1000)
}

async function triggerExpirySync(manual: boolean) {
  if (unmounted) return
  clearRetryTimer()
  if (manual) {
    expiryRetriesUsed = 0
  }
  const token = ++syncToken
  refreshing.value = true
  let settled = false
  try {
    const latest = await props.refresh()
    if (unmounted || token !== syncToken) return
    if (latest && (!latest.active || latest.remaining_seconds > 0)) {
      settled = true
      syncUncertain.value = false
      expiryRetriesUsed = 0
    }
  } catch {
    if (unmounted || token !== syncToken) return
  } finally {
    if (!unmounted && token === syncToken) {
      refreshing.value = false
    }
  }
  if (settled || unmounted || token !== syncToken) return
  if (!manual && expiryRetriesUsed < MAX_EXPIRY_RETRIES) {
    expiryRetriesUsed += 1
    retryTimer = setTimeout(() => {
      retryTimer = null
      if (unmounted || token !== syncToken) return
      void triggerExpirySync(false)
    }, EXPIRY_RETRY_DELAY_MS)
  } else {
    syncUncertain.value = true
  }
}

watch(
  () => props.state,
  (next) => {
    if (!next?.active) {
      remainingSeconds.value = 0
      deadlineMs = null
      stopTimer()
      clearRetryTimer()
      syncToken += 1
      refreshing.value = false
      syncUncertain.value = false
      expiryRetriesUsed = 0
      return
    }
    const nextRemaining = Math.max(0, Math.floor(next.remaining_seconds))
    remainingSeconds.value = nextRemaining
    if (nextRemaining <= 0) {
      deadlineMs = null
      stopTimer()
      if (!refreshing.value && retryTimer === null && !syncUncertain.value) {
        void triggerExpirySync(false)
      }
      return
    }
    clearRetryTimer()
    syncToken += 1
    refreshing.value = false
    syncUncertain.value = false
    expiryRetriesUsed = 0
    deadlineMs = Date.now() + nextRemaining * 1000
    startTimer()
  },
  { immediate: true },
)

onUnmounted(() => {
  unmounted = true
  deadlineMs = null
  stopTimer()
  clearRetryTimer()
  syncToken += 1
})

const isActive = computed(() => Boolean(props.state?.active))
const isUnknown = computed(() => props.state === null)
const liveStatusAnnouncement = computed(() => {
  if (syncUncertain.value) return '限时调试日志状态待确认'
  if (props.state === null) return ''
  return props.state.active ? '限时调试日志已开启' : '限时调试日志未开启'
})

function formatCountdown(totalSeconds: number): string {
  const s = Math.max(0, Math.floor(totalSeconds))
  const mins = Math.floor(s / 60)
  const secs = s % 60
  return `${String(mins).padStart(2, '0')}:${String(secs).padStart(2, '0')}`
}

const countdownText = computed(() => formatCountdown(remainingSeconds.value))

async function enable(minutes: PresetMinutes) {
  if (busy.value !== null) return
  busy.value = String(minutes) as '5' | '10' | '30'
  actionError.value = ''
  clearRetryTimer()
  syncToken += 1
  refreshing.value = false
  try {
    const next = await setDebugLogging({ enabled: true, duration_minutes: minutes })
    if (unmounted) return
    syncUncertain.value = false
    expiryRetriesUsed = 0
    emit('updated', next)
  } catch (e) {
    if (unmounted) return
    actionError.value = describeError(e)
    if (props.state?.active && remainingSeconds.value <= 0 && tickTimer === null && retryTimer === null) {
      syncUncertain.value = true
    }
  } finally {
    if (!unmounted) busy.value = null
  }
}

async function disable() {
  if (busy.value !== null) return
  busy.value = 'stop'
  actionError.value = ''
  clearRetryTimer()
  syncToken += 1
  refreshing.value = false
  try {
    const next = await setDebugLogging({ enabled: false })
    if (unmounted) return
    syncUncertain.value = false
    expiryRetriesUsed = 0
    emit('updated', next)
  } catch (e) {
    if (unmounted) return
    actionError.value = describeError(e)
    if (props.state?.active && remainingSeconds.value <= 0 && tickTimer === null && retryTimer === null) {
      syncUncertain.value = true
    }
  } finally {
    if (!unmounted) busy.value = null
  }
}
</script>

<template>
  <section class="debug-logging-bar card" :class="{ active: isActive }" aria-label="限时调试日志">
    <div class="bar-main">
      <div class="bar-info">
        <div class="bar-title">
          <FIcon name="timer" :size="18" class="bar-icon" />
          <strong>限时调试日志</strong>
          <span class="sr-only" role="status" aria-live="polite">{{ liveStatusAnnouncement }}</span>
          <span v-if="syncUncertain" class="badge caution countdown-badge" aria-live="off">
            <span class="dot caution" />
            状态待确认
          </span>
          <span v-else-if="isActive" class="badge caution countdown-badge" aria-live="off">
            <span class="dot caution" />
            已开启 · 剩余 <span class="mono">{{ countdownText }}</span>
          </span>
          <span v-else-if="isUnknown && loading" class="badge outline">读取中</span>
          <span v-else-if="isUnknown" class="badge outline">状态未知</span>
          <span v-else class="badge outline">未开启</span>
        </div>
        <div class="bar-meta t-caption t-secondary">
          <template v-if="state && isActive">
            当前生效：级别 <code class="mono">{{ state.effective_level }}</code> / HTTP 审计
            <code class="mono">{{ state.effective_http_audit }}</code>（配置值：<code class="mono">{{ state.configured_level }}</code>
            / <code class="mono">{{ state.configured_http_audit }}</code>）·
          </template>
          <template v-else-if="state">
            当前生效：级别 <code class="mono">{{ state.effective_level }}</code> / HTTP 审计
            <code class="mono">{{ state.effective_http_audit }}</code> ·
          </template>
          开关状态仅在内存生效、到期自动恢复，不写入 config.json；期间产生的日志仍会写入日志文件，但不会记录 Cookie、密钥、提示词或请求正文。
        </div>
        <div v-if="isActive && routineHttpHidden" class="bar-hint t-caption">
          <span>当前列表已隐藏常规 HTTP 请求，开启调试日志新增的 2xx 审计记录默认不可见。</span>
          <button type="button" class="btn-link" @click="emit('showAllHttp')">显示全部 HTTP</button>
        </div>
      </div>

      <div class="bar-actions" role="group" aria-label="限时调试日志控制">
        <button
          v-if="syncUncertain || (isUnknown && (!loading || refreshing))"
          type="button"
          class="btn subtle"
          :disabled="busy !== null || refreshing"
          @click="triggerExpirySync(true)"
        >
          <ProgressRing v-if="refreshing" :size="12" />
          <FIcon v-else name="arrow_clockwise" />
          刷新状态
        </button>
        <button
          v-for="minutes in PRESETS"
          :key="minutes"
          type="button"
          class="btn"
          :class="{ subtle: isActive }"
          :disabled="busy !== null"
          :title="isActive ? `重置限时调试日志为 ${minutes} 分钟` : `开启限时调试日志 ${minutes} 分钟`"
          @click="enable(minutes)"
        >
          <ProgressRing v-if="busy === String(minutes)" :size="12" />
          {{ minutes }} 分钟
        </button>
        <button
          v-if="isActive"
          type="button"
          class="btn danger"
          :disabled="busy !== null"
          @click="disable()"
        >
          <ProgressRing v-if="busy === 'stop'" :size="12" />
          <FIcon v-else name="stop" />
          立即关闭
        </button>
      </div>
    </div>

    <FInfoBar
      v-if="actionError"
      class="bar-error"
      severity="error"
      title="调试日志操作失败"
      :message="actionError"
      closable
      @close="actionError = ''"
    />
  </section>
</template>

<style scoped>
.debug-logging-bar {
  display: flex;
  flex-direction: column;
  gap: 8px;
  padding: 10px 14px;
}
.debug-logging-bar.active {
  border-color: color-mix(in srgb, var(--caution) 45%, var(--card-stroke));
  background: color-mix(in srgb, var(--caution-bg) 35%, var(--card-default));
}
.bar-main {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: 10px 16px;
}
.bar-info {
  flex: 1 1 320px;
  min-width: 0;
  display: flex;
  flex-direction: column;
  gap: 4px;
}
.bar-title {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}
.bar-icon {
  color: var(--text-secondary);
}
.debug-logging-bar.active .bar-icon {
  color: var(--caution);
}
.bar-meta {
  line-height: 1.45;
  overflow-wrap: anywhere;
}
.bar-hint {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
  color: var(--caution);
}
.btn-link {
  border: 0;
  background: transparent;
  padding: 0;
  color: inherit;
  font: inherit;
  font-weight: 600;
  text-decoration: underline;
  cursor: pointer;
}
.bar-actions {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 6px;
}
.bar-error {
  margin-top: 2px;
}
</style>
