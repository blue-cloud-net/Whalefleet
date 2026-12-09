<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import {
  MISSING,
  buildCpuSeries,
  buildDiskSeries,
  buildLoadSeries,
  buildMemorySeries,
  buildNetworkSeries,
  formatPercent,
  formatRate,
  formatRateShort,
  formatSampleTime,
  segmentSeries,
  type HostMetricPoint
} from '@/utils/host-metrics'
import type { HostMetricsSnapshot } from '@/types/api'

/**
 * 宿主机性能的**时间趋势**（CPU / 内存 / 平均负载 / 磁盘 / 双向网速）。
 *
 * ## 为什么自己画 SVG 而不是复用 ECharts
 * 容器统计那张图（`MetricsChart.vue`）用 ECharts，因为它要「多指标叠加 + 时间窗切换」；
 * 而这里要的是另外三件事：
 * ① **多张图共用一条时间轴**——悬停任意一张，另外几张的标记也要跟着动；
 * ② **键盘可读点**——Tab 进入后用方向键逐点读出「几点几分、多少」；
 * ③ **漏采处断线**。
 * 这三件事在 ECharts 里要么没有现成做法、要么要绕一大圈，
 * 而自己画只需要一百来行，且**没有 canvas 主题色那套坑**
 * （SVG 认 `currentColor`，明暗主题自动跟随）。
 *
 * ## 为什么是「数据驱动的一张模板」而不是五段复制粘贴
 * 五张图的骨架完全一样（标题行、纵轴刻度、绘图区、读点标记、时间轴两端的时刻），
 * 差别只有：标题、序列、颜色、纵轴上限、有没有图例。
 * 早先这里是三段几乎逐字相同的模板，加到第五张时几乎必然出现
 * 「改了 CPU 的断线逻辑、忘了改磁盘的」这类漂移——
 * 而漂移出来的不是「样式不一致」，是**同一种缺值在两张图上表现不同**。
 * 现在骨架只有一份，图表只是一组数据。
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
const diskSeries = computed(() => buildDiskSeries(history.value))
const networkRxSeries = computed(() => buildNetworkSeries(history.value, 'rx'))
const networkTxSeries = computed(() => buildNetworkSeries(history.value, 'tx'))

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
const diskSegments = computed(() => solidSegments(diskSeries.value))
const networkRxSegments = computed(() => solidSegments(networkRxSeries.value))
const networkTxSegments = computed(() => solidSegments(networkTxSeries.value))

// ===== 时间轴（所有图共用） =====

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

/**
 * 网速的纵轴上限。
 *
 * ⚠️ **收发共用一个刻度**：两条线各用各的峰值时，
 * 「下行 1 MiB/s」与「上行 1 KiB/s」会画得一样高——那张图就彻底骗人了。
 */
const networkMax = computed(() => {
  let peak = 0

  for (const series of [networkRxSeries.value, networkTxSeries.value]) {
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
const diskReadout = computed(() => readoutOf(diskSeries.value, formatPercent))
const networkRxReadout = computed(() => readoutOf(networkRxSeries.value, formatRate))
const networkTxReadout = computed(() => readoutOf(networkTxSeries.value, formatRate))

// ===== 图表定义 =====

/** 一条曲线。 */
interface ChartSeries {
  /** 稳定 key（同一张图里唯一）。 */
  key: string
  /** 已切好的分段。 */
  segments: ChartPoint[][]
  /** 描边色（语义色类名）。 */
  colorClass: string
  /** 虚线样式（`stroke-dasharray`）。 */
  dasharray?: string
  /** 线宽。 */
  width?: number
}

/** 图例条目。 */
interface ChartLegend {
  key: string
  /** 文字（i18n 后的成品）。 */
  label: string
  /** 该条目在读点处的值。 */
  value: string
  /** 图例里那段线的样式类。 */
  legendClass: string
}

/** 一张图。 */
interface ChartDef {
  key: string
  /** 标题。 */
  title: string
  /** 无障碍文本（aria-label）。 */
  ariaLabel: string
  /** 右上角读数。 */
  readout: string
  /** 纵轴上限。 */
  max: number
  /** 纵轴上限的刻度文本。 */
  maxLabel: string
  /** 曲线。 */
  series: ChartSeries[]
  /** 图例（可选）。 */
  legend?: ChartLegend[]
}

/**
 * 五张图。
 *
 * ⚠️ **绘制顺序即叠放顺序**：后画的压在上面。
 * 负载那三条要按「细的先画、粗的后画」，否则 15 分钟那条会把 1 分钟那条盖掉。
 */
const charts = computed<ChartDef[]>(() => [
  {
    key: 'cpu',
    title: t('hostMetrics.cpu'),
    ariaLabel: t('hostMetrics.cpuTrend'),
    readout: cpuReadout.value,
    max: 100,
    maxLabel: '100',
    series: [
      { key: 'cpu', segments: cpuSegments.value, colorClass: 'text-brand-500', width: 1.5 }
    ]
  },
  {
    key: 'memory',
    title: t('hostMetrics.memory'),
    ariaLabel: t('hostMetrics.memoryTrend'),
    readout: memoryReadout.value,
    max: 100,
    maxLabel: '100',
    series: [
      { key: 'memory', segments: memorySegments.value, colorClass: 'text-status-warn', width: 1.5 }
    ]
  },
  {
    key: 'load',
    title: t('hostMetrics.load'),
    ariaLabel: t('hostMetrics.loadTrend'),
    readout: load1Readout.value,
    max: loadMax.value,
    maxLabel: loadMax.value.toFixed(1),
    series: [
      {
        key: 'load15',
        segments: load15Segments.value,
        colorClass: 'text-brand-300',
        dasharray: '2 3',
        width: 1
      },
      {
        key: 'load5',
        segments: load5Segments.value,
        colorClass: 'text-brand-400',
        dasharray: '6 3',
        width: 1.25
      },
      { key: 'load1', segments: load1Segments.value, colorClass: 'text-brand-500', width: 1.5 }
    ],
    legend: [
      {
        key: 'load1',
        label: t('hostMetrics.load1'),
        value: load1Readout.value,
        legendClass: 'border-brand-500'
      },
      {
        key: 'load5',
        label: t('hostMetrics.load5'),
        value: load5Readout.value,
        legendClass: 'border-dashed border-brand-400'
      },
      {
        key: 'load15',
        label: t('hostMetrics.load15'),
        value: load15Readout.value,
        legendClass: 'border-dotted border-brand-300'
      }
    ]
  },
  {
    key: 'disk',
    title: t('hostMetrics.disk'),
    ariaLabel: t('hostMetrics.diskTrend'),
    readout: diskReadout.value,
    max: 100,
    maxLabel: '100',
    series: [
      { key: 'disk', segments: diskSegments.value, colorClass: 'text-status-warn', width: 1.5 }
    ]
  },
  {
    key: 'network',
    title: t('hostMetrics.network'),
    ariaLabel: t('hostMetrics.networkTrend'),
    readout: networkRxReadout.value,
    max: networkMax.value,
    // ⚠️ 刻度用**短**文本（「1.2M」）：纵轴只有 36px 宽，
    //    带单位的「1.2 MiB/s」塞进去会把绘图区挤窄。
    maxLabel: formatRateShort(networkMax.value),
    series: [
      {
        key: 'rx',
        segments: networkRxSegments.value,
        colorClass: 'text-status-ok',
        width: 1.5
      },
      {
        key: 'tx',
        segments: networkTxSegments.value,
        colorClass: 'text-brand-400',
        dasharray: '6 3',
        width: 1.25
      }
    ],
    legend: [
      {
        key: 'rx',
        label: t('hostMetrics.networkRx'),
        value: networkRxReadout.value,
        legendClass: 'border-status-ok'
      },
      {
        key: 'tx',
        label: t('hostMetrics.networkTx'),
        value: networkTxReadout.value,
        legendClass: 'border-dashed border-brand-400'
      }
    ]
  }
])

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
      ⚠️ 所有图**共用一条时间轴**：悬停任意一张，其余几张的读点标记同时移动。
      每张图各画各的刻度会让「同一时刻」这件事变得要靠眼力对齐。
    -->
    <div
      v-for="chart in charts"
      :key="chart.key"
      class="rounded-lg border border-line-subtle px-3 py-3"
    >
      <div class="flex items-baseline justify-between gap-2">
        <span class="text-xs font-medium text-content-muted">{{ chart.title }}</span>
        <span class="text-xs app-tabular text-content-faint">
          {{ activeTimeText }} · {{ chart.readout }}
        </span>
      </div>

      <!-- 图例：多条线时用**标签 + 线型**区分（颜色相近时靠线型也能认出来） -->
      <div
        v-if="chart.legend"
        class="mt-1.5 flex flex-wrap items-center gap-x-3 gap-y-1 text-[10px] text-content-faint"
      >
        <span v-for="item in chart.legend" :key="item.key" class="flex items-center gap-1">
          <span class="inline-block w-4 border-t-2" :class="item.legendClass" aria-hidden="true" />
          {{ item.label }} {{ item.value }}
        </span>
      </div>

      <div v-if="empty" class="mt-3 h-24 flex items-center justify-center text-xs text-content-faint">
        {{ t('hostMetrics.noSample') }}
      </div>

      <div v-else class="mt-2 flex gap-2">
        <div class="relative w-9 shrink-0 h-24">
          <span class="absolute right-0 top-0 text-[10px] leading-none text-content-faint">
            {{ chart.maxLabel }}
          </span>
          <span class="absolute right-0 bottom-0 text-[10px] leading-none text-content-faint">0</span>
        </div>

        <div
          class="relative h-24 flex-1 rounded-sm focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-400"
          tabindex="0"
          role="img"
          :aria-label="chart.ariaLabel"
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

            <template v-for="series in chart.series" :key="series.key">
              <polyline
                v-for="(segment, index) in series.segments"
                :key="`${series.key}-${index}`"
                :points="polylineOf(segment, chart.max)"
                fill="none"
                stroke="currentColor"
                :stroke-width="series.width ?? 1.5"
                :stroke-dasharray="series.dasharray"
                stroke-linejoin="round"
                stroke-linecap="round"
                vector-effect="non-scaling-stroke"
                :class="series.colorClass"
              />
            </template>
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
