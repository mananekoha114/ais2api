<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import EmptyState from './EmptyState.vue'
import { formatCompact, formatNumber, usageTotals } from '../utils/format'
import { dollars, niceTicks, trendMetrics, trendValue, type TrendMetric, type TrendSlot, type TrendUnit } from '../utils/usage'

// Single-series bar chart. Bars wear the accent; grid lines and labels stay in
// recessive tokens; the tooltip leads with the value; a data table mirrors the
// bars for keyboard, screen reader and copy use.
const props = defineProps<{ slots: TrendSlot[]; unit: TrendUnit; metric: TrendMetric; loading?: boolean }>()
const HEIGHT = 200, TOP = 8, AXIS = 24, RIGHT = 8, BOTTOM = HEIGHT - AXIS
const frame = ref<HTMLElement>(), width = ref(640), active = ref<number | null>(null)
let observer: ResizeObserver | undefined
onMounted(() => {
  const measure = () => { if (frame.value?.clientWidth) width.value = frame.value.clientWidth }
  measure()
  if (typeof ResizeObserver !== 'undefined' && frame.value) { observer = new ResizeObserver(measure); observer.observe(frame.value) }
})
onBeforeUnmount(() => observer?.disconnect())
watch(
  () => [props.slots, props.slots.length] as const,
  () => {
    active.value = null
  },
)

const metrics = Object.keys(trendMetrics) as TrendMetric[]
const values = computed(() => props.slots.map(slot => trendValue(slot.total, props.metric)))
const empty = computed(() => props.slots.every(slot => metrics.every(metric => !trendValue(slot.total, metric))))
const ticks = computed(() => niceTicks(Math.max(0, ...values.value)))
const axisText = (value: number) => props.metric === 'cost' ? dollars(value) : formatCompact(value)
const valueText = (value: number) => props.metric === 'requests' ? `${formatNumber(value)} 次请求`
  : props.metric === 'tokens' ? `${formatNumber(value)} Tokens` : dollars(value)

interface Bar { x: number; y: number; width: number; height: number; slotX: number; center: number }
const geometry = computed(() => {
  const left = Math.min(96, Math.max(32, 12 + Math.max(...ticks.value.map(tick => axisText(tick).length)) * 7))
  const plotWidth = Math.max(1, width.value - left - RIGHT), plotHeight = BOTTOM - TOP
  const slotWidth = plotWidth / Math.max(1, props.slots.length), barWidth = Math.max(1, Math.min(24, slotWidth - 2))
  const top = ticks.value[ticks.value.length - 1] || 1
  const bars: Bar[] = values.value.map((value, index) => {
    const height = value > 0 ? Math.max(2, value / top * plotHeight) : 0
    const slotX = left + index * slotWidth, x = slotX + (slotWidth - barWidth) / 2
    return { x, y: BOTTOM - height, width: barWidth, height, slotX, center: x + barWidth / 2 }
  })
  return { left, right: left + plotWidth, slotWidth, plotHeight, top, bars }
})
const tickY = (tick: number) => Math.round(BOTTOM - tick / geometry.value.top * geometry.value.plotHeight) + 0.5
/** Rounded 4px data end, square at the baseline. */
function barPath(bar: Bar) {
  const r = Math.min(4, bar.width / 2, bar.height), right = bar.x + bar.width
  return `M${bar.x},${BOTTOM}V${bar.y + r}A${r},${r} 0 0 1 ${bar.x + r},${bar.y}H${right - r}A${r},${r} 0 0 1 ${right},${bar.y + r}V${BOTTOM}Z`
}

const pad = (value: number) => String(value).padStart(2, '0')
const clock = (ms: number) => { const date = new Date(ms); return `${pad(date.getHours())}:${pad(date.getMinutes())}` }
const dayFormat = new Intl.DateTimeFormat('zh-CN', { year: 'numeric', month: 'long', day: 'numeric', weekday: 'short' })
const axisLabel = (start: number) => { const date = new Date(start); return props.unit === 'hour' ? `${pad(date.getHours())}:00` : `${date.getMonth() + 1}/${date.getDate()}` }
const period = (slot: TrendSlot) => props.unit === 'hour' ? `${clock(slot.start)}–${clock(slot.end)}` : dayFormat.format(slot.start)
const labelEvery = computed(() => Math.max(1, Math.ceil(44 / geometry.value.slotWidth)))
function detailLine(slot: TrendSlot) {
  const total = slot.total
  if (props.metric === 'requests') return `成功 ${formatNumber(total.success)} · 失败 ${formatNumber(total.failure)}`
  if (props.metric === 'tokens') { const usage = usageTotals(total.usage); return `输入 ${formatNumber(usage.prompt)} · 输出 ${formatNumber(usage.output)}` }
  return total.unpriced ? `${formatNumber(total.unpriced)} 次未完整计价` : `${formatNumber(total.priced)} 次完整计价`
}
const summary = computed(() => {
  const label = trendMetrics[props.metric]
  if (!props.slots.length) return `${label}趋势，没有数据`
  const peak = values.value.indexOf(Math.max(...values.value))
  return `${label}趋势，${props.slots.length} 个时段，合计 ${valueText(values.value.reduce((sum, value) => sum + value, 0))}，`
    + `最高 ${valueText(values.value[peak])}（${period(props.slots[peak])}）。用左右方向键逐个查看。`
})
const tip = computed(() => {
  const index = active.value
  if (index == null || !props.slots[index] || !geometry.value.bars[index]) return null
  const bar = geometry.value.bars[index], slot = props.slots[index]
  const side = bar.center > width.value / 2 ? { right: `${width.value - bar.x + 8}px` } : { left: `${bar.x + bar.width + 8}px` }
  return { style: { ...side, top: `${TOP}px` }, value: valueText(values.value[index]), period: period(slot), detail: detailLine(slot) }
})
function onKey(event: KeyboardEvent) {
  const last = props.slots.length - 1, current = active.value != null ? Math.min(active.value, last) : last
  const next = event.key === 'ArrowLeft' ? Math.max(0, current - 1) : event.key === 'ArrowRight' ? Math.min(last, current + 1)
    : event.key === 'Home' ? 0 : event.key === 'End' ? last : null
  if (next == null || last < 0) return
  event.preventDefault(); active.value = next
}
function onFocus() { if (active.value == null && props.slots.length) active.value = props.slots.length - 1 }
</script>

<template>
  <div class="trend" :class="{ loading }">
    <EmptyState v-if="empty" icon="data_bar_vertical" title="暂无趋势" message="这个范围内还没有已结束的请求。" />
    <template v-else>
      <div ref="frame" class="frame">
        <svg class="plot" :width="width" :height="HEIGHT" :viewBox="`0 0 ${width} ${HEIGHT}`" role="group" tabindex="0"
          :aria-label="summary" @keydown="onKey" @focus="onFocus" @blur="active = null" @mouseleave="active = null">
          <g class="grid" aria-hidden="true">
            <template v-for="tick in ticks" :key="tick">
              <line :x1="geometry.left" :x2="geometry.right" :y1="tickY(tick)" :y2="tickY(tick)" />
              <text class="tabular" :x="geometry.left - 8" :y="tickY(tick)" text-anchor="end" dominant-baseline="middle">{{ axisText(tick) }}</text>
            </template>
          </g>
          <rect v-if="active != null && geometry.bars[active]" class="column" :x="geometry.bars[active].slotX" :y="TOP" :width="geometry.slotWidth" :height="geometry.plotHeight" />
          <g aria-hidden="true">
            <template v-for="(bar, index) in geometry.bars" :key="slots[index].start">
              <path v-if="bar.height" class="bar" :d="barPath(bar)" />
              <text v-if="index % labelEvery === 0" class="tabular" :x="bar.center" :y="HEIGHT - 6" text-anchor="middle">{{ axisLabel(slots[index].start) }}</text>
              <rect class="hit" :x="bar.slotX" :y="TOP" :width="geometry.slotWidth" :height="HEIGHT - TOP" @mouseenter="active = index" />
            </template>
          </g>
        </svg>
        <div v-if="tip" class="tip" aria-live="polite" :style="tip.style">
          <strong class="tabular">{{ tip.value }}</strong>
          <span>{{ tip.period }}</span>
          <span class="tabular">{{ tip.detail }}</span>
        </div>
      </div>
      <details class="data">
        <summary class="t-caption">数据表</summary>
        <div class="table-wrap">
          <table class="table">
            <thead>
              <tr>
                <th>{{ unit === 'hour' ? '时段' : '日期' }}</th>
                <th class="num">请求</th>
                <th class="num">成功</th>
                <th class="num">失败</th>
                <th class="num">Tokens</th>
                <th class="num">已知费用</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="slot in slots" :key="slot.start">
                <td>{{ period(slot) }}</td>
                <td class="num tabular">{{ formatNumber(slot.total.success + slot.total.failure) }}</td>
                <td class="num tabular">{{ formatNumber(slot.total.success) }}</td>
                <td class="num tabular">{{ formatNumber(slot.total.failure) }}</td>
                <td class="num tabular">{{ formatNumber(usageTotals(slot.total.usage).total) }}</td>
                <td class="num tabular">{{ dollars(slot.total.known_amount_nano) }}</td>
              </tr>
            </tbody>
          </table>
        </div>
      </details>
    </template>
  </div>
</template>

<style scoped>
.trend {
  padding: 0 16px 16px;
  transition: opacity var(--motion-normal) var(--ease-decelerate);
}
.trend.loading {
  opacity: 0.5;
}
.frame {
  position: relative;
}
.plot {
  display: block;
  width: 100%;
  height: 200px;
  overflow: visible;
  border-radius: var(--radius-control);
}
.grid line {
  stroke: var(--divider);
  stroke-width: 1;
  shape-rendering: crispEdges;
}
text {
  fill: var(--text-secondary);
  font-size: 12px;
}
.bar {
  fill: var(--accent);
}
.column {
  fill: var(--subtle-secondary);
}
.hit {
  fill: transparent;
}
.tip {
  position: absolute;
  z-index: 1;
  display: grid;
  gap: 2px;
  max-width: min(260px, 60%);
  padding: 8px 10px;
  border: 1px solid var(--surface-stroke);
  border-radius: var(--radius-control);
  background: var(--solid-tertiary);
  box-shadow: var(--shadow-tooltip);
  color: var(--text-secondary);
  font-size: 12px;
  pointer-events: none;
}
.tip strong {
  color: var(--text-primary);
  font-size: 14px;
}
.data {
  margin-top: 8px;
}
.data summary {
  cursor: pointer;
  color: var(--text-secondary);
}
.data .table-wrap {
  max-height: 320px;
  margin-top: 8px;
  overflow: auto;
}
</style>
