<script setup lang="ts">
import { computed, defineAsyncComponent, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import ContainerUsageCard from '@/components/business/ContainerUsageCard.vue'
import ContainerUsageHeader from '@/components/business/ContainerUsageHeader.vue'
import SortableTableHeader from '@/components/common/SortableTableHeader.vue'
import { useContainerUsageStore } from '@/stores/container-usage'
import { useListSearch } from '@/composables/useListSearch'
import {
  DEFAULT_USAGE_SORT,
  MISSING_VALUE,
  USAGE_METRIC_CHART_LABEL_KEYS,
  USAGE_METRICS,
  USAGE_REFRESH_OPTIONS,
  USAGE_TREND_SERIES_WARN,
  isSampling,
  nextUsageSort,
  sortUsage,
  usageComparison,
  usageHints,
  usagePeakValue,
  usageTrendSeries,
  type UsageComparisonRow,
  type UsageMetric,
  type UsageSortColumn,
  type UsageSortState,
  type UsageTrendSeries
} from '@/utils/container-usage'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { resetChartPalette } from '@/utils/chart-palette'
import { formatByteRate, formatPercent } from '@/utils/host-metrics'
import { formatDateTime } from '@/utils/datetime'
import type { ContainerUsageEntry } from '@/types/api'

/**
 * 容器占用面板（0.19.0 容器使用状态页的「容器占用」页签）。
 *
 * ## 它回答什么
 * 「这台机器上，容器占了多少、谁占得最多」——**只到容器粒度**。
 * 宿主粒度在同一个状态页的「主机指标」页签里，两者的口径不同、**不可互相换算**：
 * 宿主 CPU% 是整机百分比，容器 CPU% 以单核 100% 计（多核可超过 100）。
 *
 * ## 为什么是只读页
 * 它不做任何变更操作 ⇒ 没有行内动作列、没有批量动作。
 * 「谁在占资源」是一个**观察**问题，不是「操作哪个」的问题。
 *
 * ## 三种「没有值」
 * - **采集中**：订阅刚建立、采样泵还没跑出第一帧 ⇒ 显示「采集中」；
 * - **不可采集**（`—`）：采样器给了值但这一项算不出来（如首帧的网络速率）；
 * - **未设限**：内存上限为 0 ⇒ 占比不可算，显示「未设限」而不是 0%。
 *
 * ## 表格与图表共享同一份选区
 * 勾选是**比较范围**：表格用它决定「哪些行被选中」，
 * 图表用它决定「比较谁」。两处读写的是 store 里同一份 `selectedIds`，
 * 因此视图切换、排序、轮询更新都不会让两处对不上。
 */
const props = defineProps<{ hostId: string }>()

/**
 * 图表组件**懒加载**。
 *
 * ⚠️ **不懒加载的代价很大**：ECharts 的 canvas 渲染器是一块 515 KB 的 chunk，
 * 静态引入它 ⇒ **打开主机状态页就会把这 515 KB 一起下载**，
 * 而绝大多数人进这一页只想看表格。
 * <br/>
 * 懒加载把它拆成独立 chunk，只有真正切到图表视图时才拉取——
 * 与容器详情页对 `MetricsChart` 的做法一致。
 */
const ContainerUsageChart = defineAsyncComponent(
  () => import('@/components/business/ContainerUsageChart.vue')
)

const { t } = useI18n()
const store = useContainerUsageStore()

/** 视图模式：表格 / 图表。 */
const viewMode = ref<'table' | 'chart'>('table')

/** 排序状态（默认 CPU 降序）。 */
const sort = ref<UsageSortState>({ ...DEFAULT_USAGE_SORT })

const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

const entries = computed<ContainerUsageEntry[]>(() => store.usage?.containers ?? [])

const rows = computed(() => sortUsage(entries.value, sort.value))

const hints = computed(() => usageHints(store.usage))

const truncated = computed(() => store.usage?.truncated ?? false)

/**
 * 正文里有没有「提示文字」。
 *
 * ⚠️ **存在性判定要单独算**：提示文字装在一个带内边距的容器里，
 * 而那个容器在**一条提示都没有时不该渲染**——
 * 否则它会留下 12px 的空白，看上去像「上面少了一段文字」。
 */
const hasNotes = computed(
  () =>
    hints.value.length > 0 ||
    truncated.value ||
    store.refreshSetting === null
)

/**
 * 是否显示加载遮罩。
 *
 * ⚠️ **只在「还没有数据」时显示**：轮询每 15 秒来一次，
 * 每次都闪一下遮罩 ⇒ 用户看到的就是「图在抖」。
 * 有旧数据时继续显示旧数据（降级），比遮住更好——
 * 数字过期一两秒，远好过画面被盖住又露出来。
 */
const showLoading = computed(
  () =>
    store.loading &&
    (store.usage === null ||
      (store.chartMode === 'trend' && (store.usage?.history.length ?? 0) === 0))
)

/**
 * 图表视图里的**每一张图**。
 *
 * ⚠️ **6 个指标各一张图，同时显示**——不再有「指标切换器」。
 * 一次看全部，比「一次看一个、再点着切」少一次来回。
 * 宽屏 2 列、窄屏 1 列（见模板里的 `grid-cols-1 lg:grid-cols-2`）。
 */
interface UsageChartCard {
  /** 指标。 */
  metric: UsageMetric
  /** 指标名（图表标题）。 */
  label: string
  /** 当前对比的行（仅「当前」模式有内容）。 */
  rows: UsageComparisonRow[]
  /** 趋势的曲线（仅「趋势」模式有内容）。 */
  series: UsageTrendSeries[]
  /** 图上角的小注（如「前 10／共 57」）；没有则不显示。 */
  note: string | null
  /** 概览数字：这批对象里该指标的峰值（最大值，不是总和）。 */
  peak: number | null
  /** 内容指纹：变了就说明这张卡上的数变了（用来做高亮脉冲）。 */
  signature: string
}

const chartCards = computed<UsageChartCard[]>(() =>
  USAGE_METRICS.map((metric) => {
    // ⚠️ **图表标题用 `chartLabels`，不是列头 `columns`**（0.19.0 改）：
    // 列头是「CPU %」（那一列只有百分比，`%` 是单位提示，不能省），
    // 而图表的横轴刻度**已经**带 `%` ⇒ 标题再写一遍就成了同一个单位出现两次。
    const label = t(USAGE_METRIC_CHART_LABEL_KEYS[metric])

    if (store.chartMode === 'trend') {
      const series = usageTrendSeries(store.usage, metric, store.selectedIds)

      // 趋势图的概览数字取**各曲线最新一点的峰值**：
      // 取整条曲线的历史最大值回答的是「过去最高过多少」，
      // 而卡片要回答的是「现在谁最占」。
      const latest = series.map((item) => ({
        containerId: item.containerId,
        containerName: item.containerName,
        value: item.points[item.points.length - 1]?.value ?? null
      }))

      return {
        metric,
        label,
        rows: [],
        series,
        note: null,
        peak: usagePeakValue(latest),
        // 指纹只取**最新一点**：采样点每轮都会多一个，
        // 拿整条曲线当指纹 ⇒ 每轮都「变了」⇒ 高亮脉冲变成噪音，
        // 用户会学会忽略它。
        signature: latest.map((item) => `${item.containerId}:${item.value ?? ''}`).join(',')
      }
    }

    const comparison = usageComparison(entries.value, metric, store.selectedIds)

    return {
      metric,
      label,
      rows: comparison.rows,
      series: [],
      // 「前 10／共 N」必须**逐图**说明：不同指标有值的容器数不同，
      // 合起来说一句会让人以为每个图都是全部。
      note: comparison.limited
        ? t('status.usage.comparisonLimited', {
            shown: comparison.rows.length,
            total: comparison.total
          })
        : comparison.total === 0
          ? t('status.usage.comparisonEmpty')
          : null,
      peak: usagePeakValue(comparison.rows),
      signature: comparison.rows.map((row) => `${row.containerId}:${row.value ?? ''}`).join(',')
    }
  })
)

/**
 * 采样覆盖率（0–100）。
 *
 * ⚠️ **分母是「匹配当前筛选的运行中容器数」**，不是「全机的运行中容器数」：
 * 筛选先于计数——用户筛出 2 个容器时，覆盖率说的是「这 2 个里采到了几个」。
 * <br/>
 * ⚠️ **一个都没匹配时是 `null`（显示「—」）**，不是 0%：
 * 「没有可比的对象」与「覆盖率是零」是两件事。
 */
const coverage = computed(() => {
  const usage = store.usage
  if (!usage || usage.matchedRunningCount === 0) return null

  return Math.round((usage.containers.length / usage.matchedRunningCount) * 100)
})

/**
 * 趋势图的曲线数超过可读性阈值。
 *
 * ⚠️ **这只是提示，不是上限**：默认口径是「画全部容器」，
 * 真正截断的是服务端的上限（`Usage:MaxHistoryContainers`）。
 */
const trendMany = computed(
  () => store.chartMode === 'trend' && trendSeriesCount.value > USAGE_TREND_SERIES_WARN
)

/**
 * 趋势图的曲线数。
 *
 * ⚠️ **取各指标里的最大值**：各指标的容器集合其实相同，
 * 但某个指标恰好一个容器都没有值时，曲线数会差一个——
 * 取最大值才是「一共画了几条线」。
 */
const trendSeriesCount = computed(() =>
  Math.max(0, ...chartCards.value.map((card) => card.series.length))
)

/** 短历史被服务端上限截断（必须如实说）。 */
const historyTruncated = computed(
  () => store.chartMode === 'trend' && (store.usage?.historyTruncated ?? false)
)

/** 是否全选 / 半选（表头复选框）。 */
const allSelected = computed(
  () => rows.value.length > 0 && rows.value.every((row) => store.selectedIds.includes(row.containerId))
)

const someSelected = computed(
  () => !allSelected.value && rows.value.some((row) => store.selectedIds.includes(row.containerId))
)

/** 筛选：关键字（去抖）与 Docker 标签。 */
const { keyword, schedule, searchNow } = useListSearch(() => applyFilters())
const { keyword: labelKeyword, schedule: scheduleLabel, searchNow: searchNowLabel } = useListSearch(
  () => applyFilters()
)

/**
 * 应用筛选条件。
 */
function applyFilters(): void {
  store.setFilters(keyword.value, labelKeyword.value)
}

/**
 * 关键字输入。
 *
 * @param value 输入值。
 */
function onKeywordInput(value: string): void {
  keyword.value = value
  schedule()
}

/**
 * 标签输入。
 *
 * @param value 输入值。
 */
function onLabelInput(value: string): void {
  labelKeyword.value = value
  scheduleLabel()
}

/**
 * 点击表头：切换排序状态。
 *
 * @param column 列。
 */
function onSort(column: UsageSortColumn): void {
  sort.value = nextUsageSort(sort.value, column)
}

/**
 * 行复选框。
 *
 * @param containerId 容器标识。
 * @param value 勾选态。
 */
function onToggleRow(containerId: string, value: unknown): void {
  store.setSelected(containerId, value === true)
}

/**
 * 表头复选框：全选 / 全不选当前结果。
 *
 * @param value 勾选态。
 */
function onToggleAll(value: unknown): void {
  store.setAllSelected(
    rows.value.map((row) => row.containerId),
    value === true
  )
}

/**
 * 切换视图（表格 / 图表）。
 *
 * @param value 视图模式。
 */
function onViewChange(value: 'table' | 'chart'): void {
  viewMode.value = value
}

/**
 * 切换图表模式。
 *
 * @param value 模式。
 */
function onChartModeChange(value: unknown): void {
  store.setChartMode(value === 'trend' ? 'trend' : 'current')
}

/**
 * 图表里的容器多选。
 *
 * @param value 选中的容器标识。
 */
function onChartSelectionChange(value: unknown): void {
  if (!Array.isArray(value)) return

  store.setSelection(value.filter((item): item is string => typeof item === 'string'))
}

/**
 * 刷新档位。
 *
 * @param value 档位（秒）；空串表示暂停。
 */
function onRefreshChange(value: unknown): void {
  if (value === '' || value === null || value === undefined) {
    store.setRefreshSetting(null)

    return
  }

  store.setRefreshSetting(Number(value) as (typeof USAGE_REFRESH_OPTIONS)[number])
}

/**
 * CPU 单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function cpuCell(entry: ContainerUsageEntry): string {
  if (isSampling(entry)) return t('status.usage.sampling')
  if (entry.cpuPercent === null) return MISSING_VALUE

  return formatPercent(entry.cpuPercent)
}

/**
 * 内存单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function memoryCell(entry: ContainerUsageEntry): string {
  if (entry.memoryUsage === null) return isSampling(entry) ? t('status.usage.sampling') : MISSING_VALUE

  const usage = formatBytes(entry.memoryUsage, byteUnits.value)
  if (!entry.memoryLimit) return `${usage} / ${t('status.usage.noLimit')}`

  return `${usage} / ${formatBytes(entry.memoryLimit, byteUnits.value)}`
}

/**
 * 网络速率单元格。
 *
 * @param value 速率（字节/秒）。
 * @returns 显示文本。
 */
function rateCell(value: number | null): string {
  if (value === null) return MISSING_VALUE

  return formatByteRate(value)
}

/**
 * 采样时刻单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function sampledAtCell(entry: ContainerUsageEntry): string {
  if (entry.sampleTimestamp === null) return isSampling(entry) ? t('status.usage.sampling') : MISSING_VALUE

  return formatDateTime(entry.sampleTimestamp)
}

onMounted(() => {
  store.start(props.hostId)
})

onUnmounted(() => {
  store.stop()
})

// 切换主机时重新拉：否则会把上一台机器的数字留在页面上
watch(
  () => props.hostId,
  (value) => {
    // 换主机 ⇒ 分类色板重置：槽位是全局的，
    // 不重置的话新主机的容器会接着上一台的槽位排（颜色看着像重名）。
    resetChartPalette()
    store.start(value)
  }
)
</script>

<template>
  <section class="app-card app-section overflow-hidden">
    <ContainerUsageHeader
      :title="t('status.usage.title')"
      :description="t('status.usage.hint')"
      :running-count="store.usage?.runningCount ?? 0"
      :matched-count="store.usage?.matchedRunningCount ?? 0"
      :sampled-count="store.usage?.containers.length ?? 0"
      :coverage="coverage"
      :last-updated-at="store.lastUpdatedAt"
      :paused="store.refreshSetting === null"
      :loading="store.loading"
      :selected-count="store.selectedCount"
      :view-mode="viewMode"
      :keyword="keyword"
      :label-keyword="labelKeyword"
      :refresh-setting="store.refreshSetting"
      @update:keyword="onKeywordInput"
      @update:label-keyword="onLabelInput"
      @search="searchNow"
      @label-search="searchNowLabel"
      @refresh="store.refreshNow()"
      @refresh-change="onRefreshChange"
      @view-change="onViewChange"
    />

    <!--
      覆盖率提示：**采样数少于匹配数时必须说**。
      把「采样了 100 个」显示成「全机 100 个」是失实——
      界面上的数字会因此被当成全量。

      ⚠️ **内边距与卡片头同档**（`px-4 sm:px-5`）：这些是**卡片正文**，
      贴着卡片边框排字会读成「边框的一部分」；
      而上面两行卡片头是内缩的——两者的左边缘对不齐，整张卡就散了。
    -->
    <div v-if="hasNotes" class="wf-usage-notes px-4 pt-3 sm:px-5">
      <p v-for="hint in hints" :key="hint.key" class="mb-2 text-xs text-content-muted">
        {{ t(hint.key, hint.params) }}
      </p>
      <p v-if="truncated" class="mb-2 text-xs text-content-muted">
        {{ t('status.usage.truncated') }}
      </p>

      <!-- 暂停时才补一句说明：自动刷新停着时要说「可点刷新手动取数」 -->
      <p v-if="store.refreshSetting === null" class="mb-2 text-xs text-content-faint">
        {{ t('status.usage.pausedHint') }}
      </p>
    </div>

    <!-- ================= 表格视图 ================= -->
    <el-table v-if="viewMode === 'table'" v-loading="showLoading" :data="rows" class="app-table" size="small">
      <!--
        勾选列：**自己画复选框**，不用 EP 的 `type="selection"`。
        理由：选区是**表格与图表共享**的一份状态，
        EP 的选择列有自己内部的勾选状态，两份状态必然要对一次账——
        而那份账在「表格切到图表再切回来」「轮询更新了行」时最容易错位。
        自己画 ⇒ 唯一事实来源是 store。
      -->
      <el-table-column width="46" align="center">
        <template #header>
          <el-checkbox
            :model-value="allSelected"
            :indeterminate="someSelected"
            :aria-label="t('status.usage.selectAll')"
            @change="onToggleAll"
          />
        </template>
        <template #default="{ row }">
          <el-checkbox
            :model-value="store.selectedIds.includes(row.containerId)"
            :aria-label="t('status.usage.selectContainer', { name: row.containerName })"
            @change="(value: unknown) => onToggleRow(row.containerId, value)"
          />
        </template>
      </el-table-column>

      <el-table-column min-width="160">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.name')"
            column="name"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">{{ row.containerName }}</template>
      </el-table-column>

      <el-table-column min-width="160">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.image')"
            column="image"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">{{ row.image }}</template>
      </el-table-column>

      <el-table-column width="110">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.state')"
            column="state"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">{{ row.state }}</template>
      </el-table-column>

      <el-table-column width="110" align="right">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.cpu')"
            column="cpu"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">
          <span class="app-tabular">{{ cpuCell(row) }}</span>
        </template>
      </el-table-column>

      <el-table-column min-width="180" align="right">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.memory')"
            column="memory"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">
          <span class="app-tabular">{{ memoryCell(row) }}</span>
        </template>
      </el-table-column>

      <el-table-column width="120" align="right">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.networkRx')"
            column="networkRx"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">
          <span class="app-tabular">{{ rateCell(row.networkRxBytesPerSecond) }}</span>
        </template>
      </el-table-column>

      <el-table-column width="120" align="right">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.networkTx')"
            column="networkTx"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">
          <span class="app-tabular">{{ rateCell(row.networkTxBytesPerSecond) }}</span>
        </template>
      </el-table-column>

      <el-table-column width="170">
        <template #header>
          <SortableTableHeader
            :label="t('status.usage.columns.sampledAt')"
            column="sampledAt"
            :sort="sort"
            @sort="onSort"
          />
        </template>
        <template #default="{ row }">
          <span class="app-tabular">{{ sampledAtCell(row) }}</span>
        </template>
      </el-table-column>

      <template #empty>
        <div class="py-6 text-center text-sm text-content-muted">
          {{ store.usage && store.usage.matchedRunningCount === 0 && store.usage.runningCount > 0
            ? t('status.usage.noMatch')
            : t('status.usage.empty') }}
        </div>
      </template>
    </el-table>

    <!--
      ================= 图表视图 =================

      ⚠️ **这一块必须自己带内边距**（`px-4 pt-4 pb-4 sm:px-5`）：
      - **左右**：里面是 6 张**带边框的子卡片**（`app-card`），
        不留边距的话它们会**直接贴在外层卡片的边框上**——
        两道边框挨在一起，看着像「边框画粗了」，而不是「卡片里有卡片」；
        同时「当前 / 趋势」切换按钮也会顶到外框，左边缘与上面两行卡片头对不齐。
      - **上下**：卡片头第二行下面就是这条分隔线，
        不留上边距的话切换按钮会**贴在分隔线上**（实测只差 2px）。
      <br/>
      ⚠️ `space-y-4`（16px）而不是 `space-y-3`：上边距 16px、
      切换按钮到图表 16px、末行图表到卡片下边缘 16px——三处一致。
    -->
    <div
      v-else
      v-loading="showLoading"
      class="wf-usage-chart-view space-y-4 px-4 pt-4 pb-4 sm:px-5"
    >
      <div class="flex flex-wrap items-center gap-3">
        <el-radio-group
          :model-value="store.chartMode"
          size="small"
          @change="onChartModeChange"
        >
          <el-radio-button value="current">{{ t('status.usage.chartCurrent') }}</el-radio-button>
          <el-radio-button value="trend">{{ t('status.usage.chartTrend') }}</el-radio-button>
        </el-radio-group>

        <!--
          图表里的「容器」多选：与表格**共享同一份选区**。
          ⚠️ `el-option` 的 `:value` 必须是字符串（容器 ID），不能是 `null`。
        -->
        <el-select
          :model-value="store.selectedIds"
          multiple
          collapse-tags
          collapse-tags-tooltip
          size="small"
          class="min-w-64 flex-1"
          :placeholder="t('status.usage.selectContainers')"
          @change="onChartSelectionChange"
        >
          <el-option
            v-for="entry in entries"
            :key="entry.containerId"
            :label="entry.containerName"
            :value="entry.containerId"
          />
        </el-select>
      </div>

      <!--
        ⚠️ **不再提示「需选择容器」**：趋势图的默认口径就是画全部容器。
      -->
      <p v-if="trendMany" class="text-xs text-content-muted">
        {{ t('status.usage.trendManySeries', { count: trendSeriesCount }) }}
      </p>
      <p v-if="historyTruncated" class="text-xs text-status-warn">
        {{ t('status.usage.historyTruncated') }}
      </p>

      <!--
        **6 个指标各一张图，同时显示**：宽屏 2 列、窄屏 1 列。
        ⚠️ **没有「指标切换器」**——一次看全部，不用点着换来换去。
        ⚠️ `min-w-0`：网格项默认 `min-width: auto`，
        长容器名会把整列撑破、把网格顶成一条——必须显式放开。
      -->
      <div class="grid grid-cols-1 gap-4 lg:grid-cols-2">
        <ContainerUsageCard
          v-for="card in chartCards"
          :key="card.metric"
          class="min-w-0"
          :metric="card.metric"
          :label="card.label"
          :peak="card.peak"
          :note="card.note"
          :signature="card.signature"
        >
          <ContainerUsageChart
            :mode="store.chartMode"
            :metric="card.metric"
            :rows="card.rows"
            :series="card.series"
            :context-key="props.hostId"
          />
        </ContainerUsageCard>
      </div>
    </div>

    <!-- ⚠️ 与卡片头同档内边距：错误提示是正文，不能贴着卡片边框。 -->
    <p v-if="store.error" class="mt-3 px-4 pb-4 text-sm text-status-down sm:px-5">
      {{ t('status.usage.failed') }}：{{ store.error }}
    </p>
  </section>
</template>
