<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import {
  MISSING,
  buildCpuSeries,
  buildLoadSeries,
  buildMemorySeries,
  formatPercent,
  formatSampleTime,
  segmentSeries,
  type HostMetricPoint
} from '@/utils/host-metrics'
import type { HostMetricsSnapshot } from '@/types/api'

/**
 * 宿主机性能的**时间趋势**（CPU / 内存 / 平均负载）。
 *
 * ## 为什么自己画 SVG 而不是复用 ECharts
 * 容器统计那张图（`MetricsChart.vue`）用 ECharts，因为它要「多指标叠加 + 时间窗切换」；
 * 而这里要的是另外三件事：
 * ① **三张图共用一条时间轴**——悬停任意一张，另外两张的标记也要跟着动；
 * ② **键盘可读点**——Tab 进入后用方向键逐点读出「几点几分、多少」；
 * ③ **漏采处断线**。
 * 这三件事在 ECharts 里要么没有现成做法、要么要绕一大圈，
 * 而自己画只需要一百来行，且**没有 canvas 主题色那套坑**
 * （SVG 认 `currentColor`，明暗主题自动跟随）。
 *
 * ## 坐标为什么用百分比而不是像素
 * SVG 用 `viewBox="0 0 100 100"` + `preserveAspectRatio="none"`：
 * 路径坐标是「占绘图区的百分比」，容器多宽多高都不用重算。
 * ⚠️ 代价是**横向与纵向的缩放比例不同**——所以**文字不能画在 SVG 里**，
 * 会被拉变形。刻度文字全部用 HTML 绝对定位放在 SVG 外面。
 *
 * ## 暂停只冻结图表
 * 页脚读数**继续刷新**（设计稿明确要求）：暂停的是「看曲线」这件事，
 * 不是「停止采集」。
 */
const props = defineProps<{
  /** 是否暂停滚动（暂停时冻结在按下那一刻的数据上）。 */
  paused: boolean
}>()

const metrics = useHostMetricsStore()
const { t } = useI18n()

/**
 * 暂停时冻结的数据快照。
 *
 * 暂停后 store 仍在刷新，而我们要看的是**按下暂停那一刻**的曲线——
 * 直接读 store 会让曲线继续动，暂停就名不副实了。
 */
const frozen = ref<HostMetricsSnapshot[] | null>(null)

watch(
  () => props.paused,
  (paused) => {
    frozen.value = paused ? [...metrics.history] : null
  },
  { immediate: true }
)

/** 当前用于绘图的采样序列。 */
const history = computed(() => frozen.value ?? metrics.history)

// ===== 序列 =====

const cpuSeries = computed(() => buildCpuSeries(history.value))
const memorySeries = computed(() => buildMemorySeries(history.value))
const load1Series = computed(() => buildLoadSeries(history.value, 'load1'))
const load5Series = computed(() => buildLoadSeries(history.value, 'load5'))
const load15Series = computed(() => buildLoadSeries(history.value, 'load15'))

/** 一个只含有效值的点（图上只画得出这种点）。 */
interface ChartPoint {
  timeSeconds: number
  value: number
}

/**
 * 把序列切成可绘制的分段（漏采处断线、缺值处断开）。
 *
 * @param points 序列。
 * @returns 分段；每段不足两点时画不成线，直接丢掉。
 */
function solidSegments(points: readonly HostMetricPoint[]): ChartPoint[][] {
  return segmentSeries(points)
    .map((segment) =>
      segment
        .filter((point): point is HostMetricPoint & { value: number } => point.value !== null)
        .map((point) => ({ timeSeconds: point.timeSeconds, value: point.value }))
    )
    .filter((segment) => segment.length > 1)
}

const cpuSegments = computed(() => solidSegments(cpuSeries.value))
const memorySegments = computed(() => solidSegments(memorySeries.value))
const load1Segments = computed(() => solidSegments(load1Series.value))
const load5Segments = computed(() => solidSegments(load5Series.value))
const load15Segments = computed(() => solidSegments(load15Series.value))

// ===== 时间轴（三张图共用） =====

/** 时间轴范围：采样覆盖的实际区间（不是「现在往前 15 分钟」）。 */
const timeRange = computed(() => {
  const times = history.value.map((snapshot) => snapshot.timeSeconds)

  if (times.length === 0) return { start: 0, end: 1 }

  return { start: Math.min(...times), end: Math.max(...times) }
})

/** 时刻 → 横轴百分比。 */
function xOf(timeSeconds: number): number {
  const { start, end } = timeRange.value
  const span = end - start

  if (span <= 0) return 0

  return Math.min(100, Math.max(0, ((timeSeconds - start) / span) * 100))
}

/** 数值 → 纵轴百分比（0 在底边）。 */
function yOf(value: number, max: number): number {
  if (max <= 0) return 100

  return 100 - Math.min(100, Math.max(0, (value / max) * 100))
}

/** 段 → polyline 的 points 属性。 */
function polylineOf(segment: ChartPoint[], max: number): string {
  return segment
    .map((point) => `${xOf(point.timeSeconds).toFixed(2)},${yOf(point.value, max).toFixed(2)}`)
    .join(' ')
}

/** 负载的纵轴上限（三条曲线共用一个刻度，否则彼此的高低无法比较）。 */
const loadMax = computed(() => {
  let peak = 0

  for (const series of [load1Series.value, load5Series.value, load15Series.value]) {
    for (const point of series) {
      if (point.value !== null && point.value > peak) peak = point.value
    }
  }

  return Math.max(peak, 1)
})

// ===== 读点（悬停 / 键盘） =====

/** 当前读点所在的采样下标；`null` 表示没有读点。 */
const activeIndex = ref<number | null>(null)

/** 读点时刻（Unix 秒）。 */
const activeTime = computed(() => {
  if (activeIndex.value === null) return null

  return history.value[activeIndex.value]?.timeSeconds ?? null
})

/**
 * 读点时刻的文本。
 *
 * 没有读点时显示**最新一次采样**的时刻——「当前值是多少、它是哪一刻的」
 * 本来就是同一个问题。
 */
const activeTimeText = computed(() => {
  const time = activeTime.value ?? history.value[history.value.length - 1]?.timeSeconds

  return time === undefined || time === null ? MISSING : formatSampleTime(time)
})

/** 横坐标 → 最接近的采样下标（按**时间**而不是下标，漏采时才对得上）。 */
function indexAtRatio(ratio: number): number | null {
  const count = history.value.length
  if (count === 0) return null

  const { start, end } = timeRange.value
  const target = start + Math.min(1, Math.max(0, ratio)) * (end - start)

  let best = 0
  let bestDelta = Number.POSITIVE_INFINITY

  for (const [index, snapshot] of history.value.entries()) {
    const delta = Math.abs(snapshot.timeSeconds - target)

    if (delta < bestDelta) {
      bestDelta = delta
      best = index
    }
  }

  return best
}

/** 鼠标移动 → 读点。 */
function onMove(event: MouseEvent): void {
  const element = event.currentTarget as HTMLElement | null
  if (!element) return

  const rect = element.getBoundingClientRect()
  if (rect.width <= 0) return

  activeIndex.value = indexAtRatio((event.clientX - rect.left) / rect.width)
}

/** 鼠标移出 → 收起读点（键盘读点不受影响）。 */
function onLeave(): void {
  activeIndex.value = null
}

/** 键盘：方向键逐点读，Home / End 跳到两端，Esc 收起。 */
function onKeydown(event: KeyboardEvent): void {
  const count = history.value.length
  if (count === 0) return

  const current = activeIndex.value

  switch (event.key) {
    case 'ArrowLeft':
      activeIndex.value = Math.max(0, (current === null ? count - 1 : current) - 1)
      event.preventDefault()
      break
    case 'ArrowRight':
      activeIndex.value = Math.min(count - 1, (current === null ? 0 : current) + 1)
      event.preventDefault()
      break
    case 'Home':
      activeIndex.value = 0
      event.preventDefault()
      break
    case 'End':
      activeIndex.value = count - 1
      event.preventDefault()
      break
    case 'Escape':
      activeIndex.value = null
      break
    default:
      break
  }
}

/**
 * 某条序列在读点处的值。
 *
 * @param points 序列。
 * @param format 数值格式化。
 * @returns 文本；读点处没有值时返回 `MISSING`。
 */
function readoutOf(points: readonly HostMetricPoint[], format: (value: number) => string): string {
  const index = activeIndex.value
  const point = index === null ? points[points.length - 1] : points[index]

  if (!point || point.value === null) return MISSING

  return format(point.value)
}

const cpuReadout = computed(() => readoutOf(cpuSeries.value, formatPercent))
const memoryReadout = computed(() => readoutOf(memorySeries.value, formatPercent))
const load1Readout = computed(() => readoutOf(load1Series.value, (value) => value.toFixed(2)))
const load5Readout = computed(() => readoutOf(load5Series.value, (value) => value.toFixed(2)))
const load15Readout = computed(() => readoutOf(load15Series.value, (value) => value.toFixed(2)))

/** 读点标记的横坐标（百分比）；没有读点时为 `null`。 */
const markerLeft = computed(() => {
  const time = activeTime.value
  if (time === null) return null

  return xOf(time)
})

/** 时间轴两端的文本。 */
const startLabel = computed(() => formatSampleTime(timeRange.value.start))
const endLabel = computed(() => formatSampleTime(timeRange.value.end))

/** 没有任何采样时的占位说明。 */
const empty = computed(() => history.value.length === 0)
</script>

<template>
  <div class="space-y-3">
    <!--
      ⚠️ 三张图**共用一条时间轴**：悬停任意一张，三张的读点标记同时移动。
      每张图各画各的刻度会让「同一时刻」这件事变得要靠眼力对齐。
    -->

    <!-- CPU -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-baseline justify-between gap-2">
        <span class="text-xs font-medium text-content-muted">{{ t('hostMetrics.cpu') }}</span>
        <span class="text-xs app-tabular text-content-faint">
          {{ activeTimeText }} · {{ cpuReadout }}
        </span>
      </div>

      <div v-if="empty" class="mt-3 h-24 flex items-center justify-center text-xs text-content-faint">
        {{ t('hostMetrics.noSample') }}
      </div>

      <div v-else class="mt-2 flex gap-2">
        <div class="relative w-9 shrink-0 h-24">
          <span class="absolute right-0 top-0 text-[10px] leading-none text-content-faint">100</span>
          <span class="absolute right-0 bottom-0 text-[10px] leading-none text-content-faint">0</span>
        </div>

        <div
          class="relative h-24 flex-1 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-400"
          tabindex="0"
          role="img"
          :aria-label="t('hostMetrics.cpuTrend')"
          @mousemove="onMove"
          @mouseleave="onLeave"
          @keydown="onKeydown"
        >
          <svg
            class="absolute inset-0 w-full h-full"
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            aria-hidden="true"
          >
            <line x1="0" y1="0" x2="100" y2="0" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />
            <line x1="0" y1="100" x2="100" y2="100" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />
            <polyline
              v-for="(segment, index) in cpuSegments"
              :key="index"
              :points="polylineOf(segment, 100)"
              fill="none"
              stroke="currentColor"
              stroke-width="1.5"
              stroke-linejoin="round"
              stroke-linecap="round"
              vector-effect="non-scaling-stroke"
              class="text-brand-500"
            />
          </svg>

          <div
            v-if="markerLeft !== null"
            class="absolute inset-y-0 w-px bg-brand-400"
            :style="{ left: `${markerLeft}%` }"
            aria-hidden="true"
          />
        </div>
      </div>

      <div v-if="!empty" class="mt-1 ml-11 flex justify-between text-[10px] text-content-faint">
        <span>{{ startLabel }}</span>
        <span>{{ endLabel }}</span>
      </div>
    </div>

    <!-- 内存 -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-baseline justify-between gap-2">
        <span class="text-xs font-medium text-content-muted">{{ t('hostMetrics.memory') }}</span>
        <span class="text-xs app-tabular text-content-faint">
          {{ activeTimeText }} · {{ memoryReadout }}
        </span>
      </div>

      <div v-if="empty" class="mt-3 h-24 flex items-center justify-center text-xs text-content-faint">
        {{ t('hostMetrics.noSample') }}
      </div>

      <div v-else class="mt-2 flex gap-2">
        <div class="relative w-9 shrink-0 h-24">
          <span class="absolute right-0 top-0 text-[10px] leading-none text-content-faint">100</span>
          <span class="absolute right-0 bottom-0 text-[10px] leading-none text-content-faint">0</span>
        </div>

        <div
          class="relative h-24 flex-1 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-400"
          tabindex="0"
          role="img"
          :aria-label="t('hostMetrics.memoryTrend')"
          @mousemove="onMove"
          @mouseleave="onLeave"
          @keydown="onKeydown"
        >
          <svg
            class="absolute inset-0 w-full h-full"
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            aria-hidden="true"
          >
            <line x1="0" y1="0" x2="100" y2="0" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />
            <line x1="0" y1="100" x2="100" y2="100" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />
            <polyline
              v-for="(segment, index) in memorySegments"
              :key="index"
              :points="polylineOf(segment, 100)"
              fill="none"
              stroke="currentColor"
              stroke-width="1.5"
              stroke-linejoin="round"
              stroke-linecap="round"
              vector-effect="non-scaling-stroke"
              class="text-status-warn"
            />
          </svg>

          <div
            v-if="markerLeft !== null"
            class="absolute inset-y-0 w-px bg-brand-400"
            :style="{ left: `${markerLeft}%` }"
            aria-hidden="true"
          />
        </div>
      </div>

      <div v-if="!empty" class="mt-1 ml-11 flex justify-between text-[10px] text-content-faint">
        <span>{{ startLabel }}</span>
        <span>{{ endLabel }}</span>
      </div>
    </div>

    <!-- 平均负载（1 / 5 / 15 分钟三条曲线） -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-baseline justify-between gap-2">
        <span class="text-xs font-medium text-content-muted">{{ t('hostMetrics.load') }}</span>
        <span class="text-xs app-tabular text-content-faint">
          {{ activeTimeText }} · {{ load1Readout }}
        </span>
      </div>

      <!-- 图例：三条线用**标签 + 线型**区分（颜色相近时靠线型也能认出来） -->
      <div class="mt-1.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-[10px] text-content-faint">
        <span class="flex items-center gap-1">
          <span class="inline-block w-4 border-t-2 border-brand-500" aria-hidden="true" />
          {{ t('hostMetrics.load1') }} {{ load1Readout }}
        </span>
        <span class="flex items-center gap-1">
          <span class="inline-block w-4 border-t-2 border-dashed border-brand-400" aria-hidden="true" />
          {{ t('hostMetrics.load5') }} {{ load5Readout }}
        </span>
        <span class="flex items-center gap-1">
          <span class="inline-block w-4 border-t-2 border-dotted border-brand-300" aria-hidden="true" />
          {{ t('hostMetrics.load15') }} {{ load15Readout }}
        </span>
      </div>

      <div v-if="empty" class="mt-3 h-24 flex items-center justify-center text-xs text-content-faint">
        {{ t('hostMetrics.noSample') }}
      </div>

      <div v-else class="mt-2 flex gap-2">
        <div class="relative w-9 shrink-0 h-24">
          <span
            class="absolute right-0 top-0 text-[10px] leading-none text-content-faint app-tabular"
          >{{ loadMax.toFixed(1) }}</span>
          <span class="absolute right-0 bottom-0 text-[10px] leading-none text-content-faint">0</span>
        </div>

        <div
          class="relative h-24 flex-1 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-400"
          tabindex="0"
          role="img"
          :aria-label="t('hostMetrics.loadTrend')"
          @mousemove="onMove"
          @mouseleave="onLeave"
          @keydown="onKeydown"
        >
          <svg
            class="absolute inset-0 w-full h-full"
            viewBox="0 0 100 100"
            preserveAspectRatio="none"
            aria-hidden="true"
          >
            <line x1="0" y1="0" x2="100" y2="0" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />
            <line x1="0" y1="100" x2="100" y2="100" stroke="currentColor" stroke-width="1"
              vector-effect="non-scaling-stroke" class="text-line-subtle" />

            <polyline
              v-for="(segment, index) in load15Segments"
              :key="`15-${index}`"
              :points="polylineOf(segment, loadMax)"
              fill="none"
              stroke="currentColor"
              stroke-width="1"
              stroke-dasharray="2 3"
              stroke-linejoin="round"
              vector-effect="non-scaling-stroke"
              class="text-brand-300"
            />
            <polyline
              v-for="(segment, index) in load5Segments"
              :key="`5-${index}`"
              :points="polylineOf(segment, loadMax)"
              fill="none"
              stroke="currentColor"
              stroke-width="1.25"
              stroke-dasharray="6 3"
              stroke-linejoin="round"
              vector-effect="non-scaling-stroke"
              class="text-brand-400"
            />
            <polyline
              v-for="(segment, index) in load1Segments"
              :key="`1-${index}`"
              :points="polylineOf(segment, loadMax)"
              fill="none"
              stroke="currentColor"
              stroke-width="1.5"
              stroke-linejoin="round"
              stroke-linecap="round"
              vector-effect="non-scaling-stroke"
              class="text-brand-500"
            />
          </svg>

          <div
            v-if="markerLeft !== null"
            class="absolute inset-y-0 w-px bg-brand-400"
            :style="{ left: `${markerLeft}%` }"
            aria-hidden="true"
          />
        </div>
      </div>

      <div v-if="!empty" class="mt-1 ml-11 flex justify-between text-[10px] text-content-faint">
        <span>{{ startLabel }}</span>
        <span>{{ endLabel }}</span>
      </div>
    </div>
  </div>
</template>
