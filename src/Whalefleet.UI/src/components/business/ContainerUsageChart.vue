<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import * as echarts from 'echarts/core'
import { BarChart, LineChart } from 'echarts/charts'
import { DataZoomComponent, GridComponent, LegendComponent, TooltipComponent } from 'echarts/components'
import { CanvasRenderer } from 'echarts/renderers'
import { storeToRefs } from 'pinia'
import { useThemeStore } from '@/stores/theme'
import { useReducedMotion } from '@/composables/useAnimatedNumber'
import type { ByteUnits } from '@/utils/container-status'
import { chartCategoryColor, chartLineStyle } from '@/utils/chart-palette'
import { chartTooltipStyle, cssColor, cssVar } from '@/utils/chart-theme'
import {
  usageMetricText,
  type UsageComparisonRow,
  type UsageMetric,
  type UsageTrendSeries
} from '@/utils/container-usage'

/**
 * 容器占用的两张图（0.19.0 容器使用状态页的图表视图）。
 *
 * ## 两张图，一套数据
 * - **当前占用对比**：横向条形图，按当前指标降序，直接标出容器名与数值；
 * - **短时趋势**：折线图，横轴是**实际采样时刻**，每个容器一条曲线。
 *
 * ## ⚠️ 缺值一律不画成 0
 * 「没采到」与「确实是 0」是两件事：
 * - 条形图里缺值的容器**保留名字**并标注状态（它是用户选中的对象）；
 * - 折线图里缺值是 `null` ⇒ 曲线**断开**。
 *   补成 0 会画出一条「掉到 0 又弹回来」的假曲线。
 *
 * ## ⚠️ 主题色必须运行时读取 CSS 变量
 * canvas 不继承 CSS 变量。硬编码颜色会让暗色模式下的网格与文字看不清，
 * 而主题切换时若不重新 setOption，图会停在旧配色上——因此这里 watch 主题。
 *
 * ## ⚠️ 「刷新时抖动」是怎么消掉的
 * 抖动有三个来源，这里逐个对应：
 * 1. **趋势图用类目轴** ⇒ 每次刷新「时间戳并集」整体位移，曲线看起来在左右跳。
 *    ⇒ 改用 **时间轴**（`type: 'time'`），每个点按自己的时刻定位，永不错位。
 * 2. **条形图每次按值重排** ⇒ 数值一动两根条就换位。
 *    ⇒ 记住上次的次序（`barOrder`），同一批容器不再换位。
 * 3. **每次都 `setOption(option, true)` 全量重建** ⇒ 整张图销毁重画。
 *    ⇒ 改成**合并更新**，只在切换图表模式时才整体重建。
 *
 * ## ⚠️ 动画为什么曾经「没有」
 * 两个原因叠在一起：
 * 1. 两处 option 都写着 `animation: false` ⇒ 任何刷新都是「啪」地换一批像素；
 * 2. 刷新走 `replaceMerge: ['series', ...]` ⇒ **整组 series 被销毁重建**，
 *    而 ECharts 的数据过渡动画是**在同一个 series 模型上**做的
 *    （`node_modules/echarts/lib/model/Global.js` 的 `mappingById`
 *    会把带相同 `id` 的 series 映射回原模型）——
 *    series 一被重建，就没有「旧值 → 新值」可插值了。
 * <br/>
 * ⇒ 现在：**每个 series 带 `id`（容器 ID）**，刷新时**合并更新**，
 * 只在「形状变了」时才整体重建（见 `render`）。
 */
echarts.use([
  BarChart,
  LineChart,
  GridComponent,
  TooltipComponent,
  LegendComponent,
  DataZoomComponent,
  CanvasRenderer
])

const props = defineProps<{
  /** 图表模式：当前对比 / 短时趋势。 */
  mode: 'current' | 'trend'
  /** 当前指标。 */
  metric: UsageMetric
  /** 当前对比的行。 */
  rows: UsageComparisonRow[]
  /** 趋势的曲线。 */
  series: UsageTrendSeries[]
  /**
   * 上下文标识（主机名）。
   *
   * ⚠️ **换主机时必须重置内部状态**：条形图的次序表与「上一次渲染的形状」
   * 都是按容器记的，不重置的话新主机的容器会顶着旧主机的次序与形状，
   * 触发一次不必要的整体重建（视觉上就是「图闪一下」）。
   */
  contextKey?: string
}>()

const { t } = useI18n()
const theme = useThemeStore()
const { resolvedMode, color } = storeToRefs(theme)

const host = ref<HTMLDivElement | null>(null)
let chart: echarts.ECharts | null = null

/**
 * 上一次渲染用的图表模式。
 *
 * ⚠️ **只有切换模式才整体重建**：两张图的横纵轴类型、栅格、提示都不一样，
 * 合并更新会把上一种模式的残留留在图上。
 */
let lastMode: 'current' | 'trend' | null = null

/**
 * 上一次渲染的**图表种类**（条形 / 折线）。
 *
 * ⚠️ **种类变了必须整体重建**：合并更新时 ECharts 按 **series 的 id** 把新 series
 * 映射回旧模型，而条形的 id 是 `usage-bars`、折线是 `usage-<容器ID>` ⇒ **互不相干**。
 * 又因为 `replaceMerge` 里**刻意没有 `series`**（带上它就没有插值动画了），
 * 旧模型里那个 id 的 series **不会消失** ⇒ 切到趋势后条形图还留在图上
 * （症状：「选了趋势，CPU 和内存还是当前模式」）。
 */
let lastKind: 'bar' | 'line' | null = null

/**
 * 上一次渲染的**形状**（容器集合与它们的顺序）。
 *
 * ⚠️ **形状变了 ⇒ 整体重建**：容器启停会让 series 的数量变化，
 * 合并更新时旧 series 会留在图上（类目轴上多出几个没有条的名字）。
 */
let lastShape = ''

/** 上一次渲染的数据长度（条形数 / 趋势图里最长那条曲线的点数）。 */
let lastDataLength = 0

/** 是否必须整体重建（首次渲染、换主机）。 */
let dirty = true


const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/** 是否处于暗色模式（分类色板有两套）。 */
const isDark = computed(() => resolvedMode.value === 'dark')

/**
 * 系统是否要求减少动效。
 *
 * ⚠️ **必须是响应式的**：用户改了系统设置后，图表要立刻跟着停掉动画，
 * 而不是等到下次刷新页面。
 */
const reducedMotion = useReducedMotion()

/** 是否允许动画（系统要求减少动效时不播）。 */
const motionEnabled = computed(() => !reducedMotion.value)

/**
 * 每个指标下条形图的**稳定次序**。
 *
 * ⚠️ **为什么必须记住**：条形图每次刷新都按「当前值降序」重排的话，
 * 数值的一点点变化就会把两根条对调位置——每 15 秒动一次，
 * 用户根本没法把视线停在某根条上。
 * <br/>
 * 现在的做法：**同一批容器保持上次的次序**，新出现的容器接在后面。
 * 首次渲染仍按值降序（所以一开始看到的是排名），之后位置就稳住了。
 * <br/>
 * 按指标分开存：换指标等于换一张排名榜，次序理应重算。
 */
const barOrder = new Map<UsageMetric, string[]>()

/** 品牌色是「RGB 通道」形式（`64 158 255`），canvas 需要完整的 rgb()。 */
function brand(alpha = 1): string {
  return `rgb(${cssVar('--brand-500', '64 158 255')} / ${alpha})`
}

/**
 * 指标值的显示文本。
 *
 * @param value 指标值；缺值时为 `null`。
 * @returns 显示文本。
 */
function formatValue(value: number | null): string {
  return usageMetricText(value, props.metric, byteUnits.value)
}

/**
 * 坐标轴上的刻度文本。
 *
 * @param value 轴上的原始值。
 * @returns 显示文本。
 *
 * ⚠️ **按指标换算单位**：内存是字节、网络与磁盘是字节/秒、CPU 是百分比——
 * 一根轴上混两种单位时，读数会差出 8 个数量级。
 * <br/>
 * ⚠️ **CPU 在轴上取整**：轴刻度是「尺子」不是「读数」，
 * `23.4%` 这种一位小数只会让刻度互相压字（窄屏上尤其明显）。
 */
function axisFormatter(value: number): string {
  if (props.metric === 'cpu') return `${Math.round(value)}%`

  return usageMetricText(value, props.metric, byteUnits.value)
}

/**
 * 把条形行排成**稳定次序**。
 *
 * @param rows 传入的行（按值降序）。
 * @returns 排好序的行。
 *
 * ⚠️ **已存在的容器沿用上次的次序，新来的接在后面**：
 * 这样「数值变了」不会导致「位置变了」——位置一动，眼睛就得重新找那一根条。
 */
function stableRows(rows: UsageComparisonRow[]): UsageComparisonRow[] {
  const previous = barOrder.get(props.metric) ?? []
  const previousIndex = new Map(previous.map((id, index) => [id, index]))

  const known = rows.filter((row) => previousIndex.has(row.containerId))
  const fresh = rows.filter((row) => !previousIndex.has(row.containerId))

  known.sort(
    (a, b) => (previousIndex.get(a.containerId) ?? 0) - (previousIndex.get(b.containerId) ?? 0)
  )

  const next = [...known, ...fresh]
  barOrder.set(
    props.metric,
    next.map((row) => row.containerId)
  )

  return next
}

/**
 * 趋势图里**最长那条曲线**的点数。
 *
 * @returns 点数；没有曲线时为 0。
 *
 * ⚠️ 只用来判断「数据是不是变短了」（变短时合并会按下标留下旧数据点）。
 * 改造前用的是「所有曲线时刻并集的大小」，但并集已经不再用于画线
 * （见 `buildTrendOption` 里的说明），用它当长度会让判断与实际数据脱节。
 */
function trendPointCount(): number {
  return props.series.reduce((max, item) => Math.max(max, item.points.length), 0)
}

/**
 * 当前占用对比的 option。
 *
 * @param rows 稳定次序后的行。
 * @returns echarts 配置。
 *
 * ⚠️ **不写死返回类型**：echarts 6 的 `echarts/core` 不再导出 `EChartsOption`
 * （只有 `EChartsCoreOption`），写死会在类型检查时直接报错。
 */
function buildCurrentOption(rows: UsageComparisonRow[]) {
  const text = cssColor('--text-muted', '#64748b')
  const line = cssColor('--border-subtle', '#e2e8f0')

  // echarts 的类目轴**自下而上**排列 ⇒ 反转一次，最大的就在最上面。
  const ordered = [...rows].reverse()

  return {
    animation: motionEnabled.value,
    animationDuration: 300,
    animationDurationUpdate: 600,
    animationEasing: 'cubicOut' as const,
    animationEasingUpdate: 'cubicOut' as const,
    grid: { left: 8, right: 72, top: 12, bottom: 24, containLabel: true },
    // ⚠️ **纵向滚动**：当前模式展示**全部**容器（不再只取前 10），
    // 而卡片高度固定 ⇒ 容器多时必须能滚，否则第 11 个之后就看不见了。
    // `inside` 是鼠标滚轮 / 拖拽（无 UI），`slider` 是右侧那条可拖的窄条。
    dataZoom: [
      { type: 'inside' as const, yAxisIndex: 0, start: 0, end: 100 },
      {
        type: 'slider' as const,
        yAxisIndex: 0,
        width: 10,
        right: 2,
        start: 0,
        end: 100,
        brushSelect: false,
        showDetail: false,
        borderColor: 'transparent',
        fillerColor: line,
        handleSize: '60%'
      }
    ],
    tooltip: {
      trigger: 'item' as const,
      // ⚠️ **必须给主题化样式**：ECharts 内置的 tooltip 是**白底深字**，
      // 且不读 CSS 变量 ⇒ 暗色下鼠标一移上去就弹出一块纯白。
      ...chartTooltipStyle(),
      formatter: (params: unknown) => {
        const item = params as { name?: string; value?: number | null }
        const value = typeof item.value === 'number' ? item.value : null

        return `${item.name ?? ''}<br/>${formatValue(value)}`
      }
    },
    xAxis: {
      type: 'value' as const,
      min: 0,
      axisLabel: {
        color: text,
        fontSize: 10,
        // ⚠️ **按单位格式化**：内存轴原本显示 `50,000,000` 这样的原始字节数，
        // 窄屏上还会互相压字糊成一团。
        formatter: (value: number) => axisFormatter(value),
        hideOverlap: true
      },
      splitLine: { lineStyle: { color: line } }
    },
    yAxis: {
      type: 'category' as const,
      data: ordered.map((row) => row.containerName),
      axisLabel: { color: text, fontSize: 11, width: 110, overflow: 'truncate' as const },
      axisLine: { lineStyle: { color: line } }
    },
    series: [
      {
        // ⚠️ **稳定的 id**：ECharts 用 `id` 把新的 series 映射回旧模型，
        // 数据过渡动画正是在同一个模型上做的。没有 id ⇒ 每次都是新模型 ⇒ 没有动画。
        id: 'usage-bars',
        name: 'usage',
        type: 'bar' as const,
        data: ordered.map((row) => row.value),
        barMaxWidth: 18,
        itemStyle: {
          // 右端圆角：条形的「箭头」指向数值标签。
          borderRadius: [0, 4, 4, 0],
          // 横向渐变：条形本身就有方向感，不再是一块死板的平色。
          color: {
            type: 'linear' as const,
            x: 0,
            y: 0,
            x2: 1,
            y2: 0,
            colorStops: [
              { offset: 0, color: brand(0.95) },
              { offset: 1, color: brand(0.55) }
            ]
          }
        },
        emphasis: {
          itemStyle: {
            color: {
              type: 'linear' as const,
              x: 0,
              y: 0,
              x2: 1,
              y2: 0,
              colorStops: [
                { offset: 0, color: brand(1) },
                { offset: 1, color: brand(0.8) }
              ]
            }
          }
        },
        label: {
          show: true,
          position: 'right' as const,
          color: text,
          fontSize: 11,
          formatter: (params: unknown) => {
            const item = params as { value?: number | null }

            return formatValue(typeof item.value === 'number' ? item.value : null)
          }
        }
      }
    ]
  }
}

/**
 * 短时趋势的 option。
 *
 * @returns echarts 配置。
 *
 * ## 为什么横轴是**时间轴**而不是类目轴
 * 类目轴按**下标**定位：刷新一次，「所有曲线的采样时刻并集」就整体位移，
 * 同一个数值会跑到不同的横坐标上 ⇒ 曲线看起来在左右乱跳。
 * 时间轴按**真实时刻**定位，每个点永远在自己的位置上。
 *
 * ## ⚠️ 为什么时刻必须先**对齐到秒**（0.19.0 修）
 * 每个容器是**各自独立采样**的，时刻带毫秒、互相错开几十毫秒。
 * 改造前直接取「所有曲线时刻的**精确**并集」：
 * 13 个容器 × 60 个点 ⇒ 并集 **780** 个时刻，而每条曲线只在**自己的 60 个**
 * 时刻上有值 ⇒ 相邻两个真实点之间夹着 **12 个 null**
 * ⇒ `connectNulls: false` 把每一段都打断 ⇒ **整张图只剩一堆孤立的点**。
 * <br/>
 * 对齐到**秒**后：13 个容器都按秒取整 ⇒ 并集回到 ~60 个时刻，
 * 每条曲线在**几乎每个**时刻上都有值 ⇒ 线连得上，
 * 而真正缺样的那一秒仍然是 `null` ⇒ 该断的地方照样断。
 * <br/>
 * ⚠️ **一秒内多次采样取最后一个**：采样间隔约 1 秒，正常不会撞；
 * 撞上了取最新的，否则同一秒会出现两个点（线会原地折返）。
 */
function buildTrendOption() {
  const text = cssColor('--text-muted', '#64748b')
  const line = cssColor('--border-subtle', '#e2e8f0')

  // 时刻并集（已按秒取整）——见函数注释里「为什么时刻必须先对齐到秒」。
  const stamps = [
    ...new Set(
      props.series.flatMap((item) =>
        item.points
          .map((point) => Date.parse(point.timestamp))
          .filter((ms) => !Number.isNaN(ms))
          .map((ms) => Math.floor(ms / 1000) * 1000)
      )
    )
  ].sort((a, b) => a - b)

  return {
    animation: motionEnabled.value,
    animationDuration: 300,
    animationDurationUpdate: 600,
    animationEasing: 'cubicOut' as const,
    animationEasingUpdate: 'cubicOut' as const,
    grid: { left: 52, right: 16, top: 34, bottom: 28 },
    // ⚠️ 同样要主题化：ECharts 的内置 tooltip 是白底深字（见 `chartTooltipStyle`）。
    tooltip: { trigger: 'axis' as const, ...chartTooltipStyle() },
    legend: {
      top: 0,
      textStyle: { color: text, fontSize: 10 },
      itemWidth: 10,
      itemHeight: 8,
      // ⚠️ **`type: 'scroll'` 是必需的**：容器可能有十几个，
      // 普通图例会把图例区撑成好几行，把图整个压扁。
      // 滚动图例只占一行，两侧出箭头。
      type: 'scroll' as const
    },
    xAxis: {
      type: 'time' as const,
      axisLabel: {
        color: text,
        fontSize: 10,
        // ⚠️ **时间轴的刻度是毫秒数，不是 ISO 字符串**：
        // 类目轴时可以 `slice(11, 19)` 取时分秒，换成时间轴必须自己格式化。
        // 按 **UTC** 格式化才与采样时刻（UTC）一致。
        formatter: (value: number) => new Date(value).toISOString().slice(11, 19),
        // ⚠️ **窄屏上刻度会互相压字**（`18:17:4418:17:46…` 糊成一片），
        // 由 ECharts 自己丢掉放不下的那些。
        hideOverlap: true
      },
      axisLine: { lineStyle: { color: line } },
      splitLine: { lineStyle: { color: line } }
    },
    yAxis: {
      type: 'value' as const,
      min: 0,
      axisLabel: {
        color: text,
        fontSize: 10,
        formatter: (value: number) => axisFormatter(value),
        hideOverlap: true
      },
      splitLine: { lineStyle: { color: line } }
    },
    series: props.series.map((item) => {
      const color = chartCategoryColor(item.containerId, isDark.value)

      // ⚠️ **先按秒对齐，再对齐到并集**（0.19.0 修，理由见函数注释）：
      // - 对齐到秒 ⇒ 13 个容器的时刻落在同一批「秒」上 ⇒ 并集回到 ~60 个；
      // - 仍对齐到并集 ⇒ 同一秒里别的容器有值而这个容器缺样时补 `null`，
      //   于是 `trigger: 'axis'` 的 tooltip 能在同一时刻列出**全部**曲线。
      const bySecond = new Map<number, number | null>()
      for (const point of item.points) {
        const ms = Date.parse(point.timestamp)
        if (Number.isNaN(ms)) continue

        // 同一秒内多次采样 ⇒ 取最后一个（points 已按时刻升序）
        bySecond.set(Math.floor(ms / 1000) * 1000, point.value)
      }

      const data = stamps.map((stamp) => {
        const value = bySecond.get(stamp)

        // ⚠️ **没有采样点 = null（断线）**，不是 0。
        return [stamp, value === undefined ? null : value]
      })

      const valid = data.filter((point) => point[1] !== null).length

      return {
        // ⚠️ **稳定的 id = 容器 ID**：这是趋势图能插值的前提。
        id: `usage-${item.containerId}`,
        name: item.containerName,
        type: 'line' as const,
        smooth: false,
        // ⚠️ `connectNulls: false` ⇒ 缺样处断线（这是「缺样断线」的实现处）
        connectNulls: false,
        // 单点（或两点）时必须画出点，否则曲线「什么都没有」
        showSymbol: valid <= 2,
        symbolSize: 6,
        data,
        lineStyle: {
          width: 2,
          // ⚠️ **线型是第二通道**：颜色之外还能分辨，色觉障碍下也读得出。
          type: chartLineStyle(item.containerId),
          color
        },
        itemStyle: { color },
        emphasis: { focus: 'series' as const, lineStyle: { width: 3 } }
      }
    })
  }
}

function render(): void {
  if (!host.value) return

  chart ??= echarts.init(host.value)

  const mode = props.mode

  // 条形图要先排好稳定次序，形状（也就是「哪些容器、什么顺序」）才算得出来。
  const ordered = mode === 'current' ? stableRows(props.rows) : []

  const shape =
    mode === 'trend'
      ? props.series.map((item) => item.containerId).join(',')
      : ordered.map((row) => row.containerId).join(',')

  const dataLength = mode === 'trend' ? trendPointCount() : ordered.length

  /**
   * **什么时候必须整体重建？**
   *
   * - **模式变了**：两张图的轴类型、栅格、提示都不一样；
   * - **图表种类变了**（条形 ↔ 折线）：见 `lastKind` 的说明——
   *   两者的 series id 互不相干，而 `replaceMerge` 里没有 `series`，
   *   合并会让另一种的 series 留在图上；
   * - **形状变了**：容器启停 ⇒ series 数量变了 ⇒ 合并更新会留下旧 series；
   * - **数据变短了**：合并是按下标进行的，变短会让末尾留下旧数据点
   *   （趋势图的历史被清空时就会这样）。
   *
   * **值变了不重建**——那正是要插值的情形。
   */
  const kind: 'bar' | 'line' = mode === 'trend' ? 'line' : 'bar'
  const modeChanged = lastMode !== null && lastMode !== mode
  const kindChanged = lastKind !== null && lastKind !== kind
  const shapeChanged = lastShape !== '' && lastShape !== shape
  const shrank = lastDataLength > 0 && dataLength < lastDataLength
  const rebuild = dirty || modeChanged || kindChanged || shapeChanged || shrank

  lastMode = mode
  lastKind = kind
  lastShape = shape
  lastDataLength = dataLength
  dirty = false

  chart.setOption(mode === 'trend' ? buildTrendOption() : buildCurrentOption(ordered), {
    // ⚠️ **重建时用 notMerge**：整张图换掉，不留任何上一模式的残留。
    notMerge: rebuild,
    // ⚠️ **合并时必须 replaceMerge 这几个组件**：合并是**按下标**合并的，
    // 容器的数量变少时旧的下标会残留 ⇒ 类目轴上多出几个没有条的名字。
    replaceMerge: rebuild ? [] : ['xAxis', 'yAxis', 'legend']
  })
}

function resize(): void {
  chart?.resize()
}

/**
 * 容器尺寸观察者。
 *
 * ⚠️ **只监听 `window.resize` 是不够的**：侧栏折叠、视图切换导致布局回流——
 * 这些都会改变容器宽度却**不**触发 window resize，
 * 图表会停在旧宽度（右侧留白或左侧被裁）。`ResizeObserver` 观察容器本身，覆盖全部情形。
 */
let observer: ResizeObserver | null = null

onMounted(() => {
  render()

  if (typeof ResizeObserver !== 'undefined' && host.value) {
    observer = new ResizeObserver(resize)
    observer.observe(host.value)

    return
  }

  // 兜底：极老的环境没有 ResizeObserver（jsdom 也没有），退回窗口级监听
  window.addEventListener('resize', resize)
})

onBeforeUnmount(() => {
  observer?.disconnect()
  observer = null

  window.removeEventListener('resize', resize)
  chart?.dispose()
  chart = null
})

// 数据或模式变化：只重设数据（不重建实例）
watch(() => [props.mode, props.metric, props.rows, props.series], render)

// 换主机：内部状态（条形次序、上一次形状）全部作废
watch(
  () => props.contextKey,
  () => {
    barOrder.clear()
    lastShape = ''
    lastDataLength = 0
    lastMode = null
    lastKind = null
    dirty = true
  }
)

// 主题切换：canvas 不继承 CSS 变量，必须重新取色重绘
watch([resolvedMode, color], render)
</script>

<template>
  <div
    ref="host"
    class="w-full"
    :class="mode === 'trend' ? 'h-[17rem]' : 'h-[15rem]'"
    role="img"
    :aria-label="mode === 'trend' ? t('status.usage.trendChart') : t('status.usage.comparisonChart')"
  />
</template>
