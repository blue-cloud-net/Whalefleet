import type {
  ContainerUsageEntry,
  ContainerUsageHistory,
  ContainerUsageResult,
  ContainerUsageSample
} from '@/types/api'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { formatByteRate, formatPercent } from '@/utils/host-metrics'

/**
 * 容器占用视图的**纯计算**（0.19.0 容器使用状态页）。
 *
 * ## 为什么单独成文件
 * 「谁占得最多」「这一格该显示什么」「覆盖率怎么措辞」「缺样怎么断线」全是判断，
 * 在组件里各写一遍就会漂——而漂的方向恰好是最坏的那种：
 * 一处把「首帧还没到」显示成 0%（读成「这个容器很闲」），
 * 另一处把「内存没设上限」显示成 0%（读成「上限是 0」）。
 *
 * 这些函数**只做判断，不产出文案**：需要 i18n 的地方返回 key 与参数，
 * 由组件去翻译。
 *
 * ## 口径纪律（与后端、api-spec 一致）
 * - **容器 CPU% 以单核 100% 计**，多核可超过 100 ⇒ 它**不是**宿主机的整机百分比，
 *   两者不可加总、不可相减；
 * - **首帧未到**时各项值为 `null` ⇒ 显示「采集中」，**不是** 0，也**不是**「—」
 *   （「—」表示「不可采集」）；
 * - **内存上限为 0** 表示守护进程未设限 ⇒ 占比**不可算** ⇒ 显示「未设限」，**不是** 0%；
 * - **网络速率** 需要前后两帧 ⇒ **首帧为 `null`** ⇒ 显示「—」；
 * - **采样覆盖率不足必须如实标注** ⇒ 绝不把「采样了 N 个」说成「全机 N 个」。
 */

/** 缺失值的统一占位符（与 `utils/host-metrics.ts` 的 `MISSING` 同义）。 */
export const MISSING_VALUE = '—'

/** 刷新档位（秒）。 */
export const USAGE_REFRESH_OPTIONS = [5, 15, 30, 60] as const

/** 一个具体的刷新档位（秒）。 */
export type UsageRefreshSeconds = (typeof USAGE_REFRESH_OPTIONS)[number]

/** 默认档位：15 秒。 */
export const USAGE_REFRESH_DEFAULT: UsageRefreshSeconds = 15

/** 刷新设置：`null` 表示**暂停**。 */
export type UsageRefreshSetting = UsageRefreshSeconds | null

/**
 * 趋势图的曲线数**可读性阈值**（12）。
 *
 * ⚠️ **这不是请求上限**：默认口径是「画全部容器」，硬砍到 6 个会让「默认画全部」
 * 变成「默认画前 6 个」——名义与实际不符。真正的上限在服务端
 * （`Usage:MaxHistoryContainers`，默认 100），本阈值只用来提示「曲线太多了」。
 */
export const USAGE_TREND_SERIES_WARN = 12

/**
 * 当前占用对比**不再截断**（0.19.0 改）。
 *
 * ⚠️ 改造前是「未勾选时取前 10 个」，于是 13 个容器里有 3 个**永远看不到**，
 * 而卡片底部那句「前 10／共 13」只是**说明了**这件事，没有解决它——
 * 用户要看第 11 个是谁，只能去表格里找。
 * <br/>
 * 现在画**全部**：条形图配了纵向 `dataZoom`（滚轮 + 右侧滑块），
 * 卡片高度不变、容器多了滚动看。上限仍然存在，但只在服务端
 * （`Usage:MaxContainersPerHost`，默认 100）——那里才是真正需要防的东西。
 */
export const USAGE_COMPARISON_MAX_CONTAINERS = Number.POSITIVE_INFINITY

/**
 * 可切换的占用指标。
 *
 * ⚠️ **磁盘只有速率、没有累计**：累计值单调上升，画出来是一条直线，看不出任何突变。
 */
export type UsageMetric =
  | 'cpu'
  | 'memory'
  | 'networkRx'
  | 'networkTx'
  | 'diskWrite'
  | 'diskRead'

/**
 * 指标清单（顺序即界面上的顺序）。
 *
 * ⚠️ **顺序是 2 列 × 3 行的行优先填充**：
 * CPU / 内存、网络收 / 网络发、磁盘写 / 磁盘读。
 */
export const USAGE_METRICS: readonly UsageMetric[] = [
  'cpu',
  'memory',
  'networkRx',
  'networkTx',
  'diskWrite',
  'diskRead'
]

/**
 * 指标 → i18n 词条键（**图表卡标题**用）。
 *
 * ## 为什么图表标题不能复用列头
 * 列头是「CPU %」——表格里那一列**只有**百分比，`%` 是单位提示，不能省。
 * 而图表卡的横轴刻度**已经**带 `%`（`axisFormatter`），标题再写一遍
 * 就成了「CPU %」+ 刻度「6%」，同一个单位出现两次；
 * 更关键的是**标题不是列头**：它回答的是「这张图画的是哪个指标」，单位归刻度管。
 * <br/>
 * ⚠️ 因此词条是**独立的一组**（`status.usage.chartLabels.*`），
 * 与 `status.usage.columns.*` 并存——改标题文案不会波及表格列头，反之亦然。
 */
export const USAGE_METRIC_CHART_LABEL_KEYS: Record<UsageMetric, string> = {
  cpu: 'status.usage.chartLabels.cpu',
  memory: 'status.usage.chartLabels.memory',
  networkRx: 'status.usage.chartLabels.networkRx',
  networkTx: 'status.usage.chartLabels.networkTx',
  diskWrite: 'status.usage.chartLabels.diskWrite',
  diskRead: 'status.usage.chartLabels.diskRead'
}

/**
 * 可排序的列。
 *
 * ⚠️ **文本列也参与排序**（镜像、状态）：容器的镜像名常常是一长串，
 * 按镜像排序能直接看出「哪几个容器跑的是同一个镜像」。
 */
export type UsageSortColumn =
  | 'name'
  | 'image'
  | 'state'
  | 'cpu'
  | 'memory'
  | 'networkRx'
  | 'networkTx'
  | 'sampledAt'

/**
 * 排序方向。
 *
 * ⚠️ **`default` 是第三个状态，不是「没有排序」**：
 * 它表示「恢复默认」，而默认就是 **CPU 降序**。
 * <br/>
 * 为什么不用「升序 → 降序 → 无排序」：本列的默认顺序**不是**「不排序」，
 * 而是 CPU 降序。用 EP 内建 `sortable="custom"` 的第三态（取消排序）会与
 * 「恢复默认」错位——用户点了三次回到的顺序不是他预期的那个。
 * <br/>
 * 把它单列成一个状态，箭头才有三种可辨认的样子（↑ / ↓ / ⇅），
 * 而 CPU 列的「默认」也不会和「降序」长得一模一样。
 */
export type UsageSortDirection = 'asc' | 'desc' | 'default'

/** 排序状态。 */
export interface UsageSortState {
  column: UsageSortColumn
  direction: UsageSortDirection
}

/** 默认排序：CPU 降序（方向状态为「默认」）。 */
export const DEFAULT_USAGE_SORT: UsageSortState = { column: 'cpu', direction: 'default' }

/**
 * 提示（i18n key + 参数）。
 *
 * @param key i18n key。
 * @param params 插值参数。
 */
export interface UsageHint {
  key: string
  params: Record<string, string | number>
}

/**
 * 某条占用记录是否**还没采到第一帧**。
 *
 * @param entry 占用条目。
 * @returns 是否处于「采集中」。
 */
export function isSampling(entry: ContainerUsageEntry): boolean {
  return entry.sampleTimestamp === null
}

/**
 * 内存占用占上限的比例（百分比）。
 *
 * @param entry 占用条目。
 * @returns 比例；未设限（上限为 0）或未采到时为 `null`。
 *
 * ⚠️ **未设限不是 0%**：上限为 0 时返回 `null`，界面显示「未设限」。
 */
export function memoryRatioPercent(entry: ContainerUsageEntry): number | null {
  if (entry.memoryUsage === null) return null
  if (!entry.memoryLimit) return null

  return (entry.memoryUsage / entry.memoryLimit) * 100
}

/**
 * 规整刷新档位。
 *
 * @param value 原始值（可能来自持久化数据）。
 * @returns 合法档位；`null` 表示暂停；非法值回落到默认。
 *
 * ⚠️ **暂停（`null`）必须与「非法值」区分开**：
 * 回落成默认会让用户的「暂停」在刷新页面后悄悄变成 15 秒轮询。
 */
export function normalizeRefreshSetting(value: unknown): UsageRefreshSetting {
  if (value === null) return null

  if (typeof value === 'number' && (USAGE_REFRESH_OPTIONS as readonly number[]).includes(value)) {
    return value as UsageRefreshSeconds
  }

  return USAGE_REFRESH_DEFAULT
}

/**
 * 取下一个排序状态（点击表头时）。
 *
 * @param current 当前排序状态。
 * @param column 被点击的列。
 * @returns 新的排序状态。
 *
 * ## 三态循环
 * 点一个**新的列** ⇒ 升序（用户先想看最小的？不——先给升序是因为
 * 「新的列」还没有方向约定，升序是最保守的起点）；<br/>
 * 同一列 **升序 → 降序 → 默认 → 升序**。
 */
export function nextUsageSort(current: UsageSortState, column: UsageSortColumn): UsageSortState {
  if (current.column !== column) {
    return { column, direction: 'asc' }
  }

  if (current.direction === 'asc') {
    return { column, direction: 'desc' }
  }

  if (current.direction === 'desc') {
    return { column, direction: 'default' }
  }

  return { column, direction: 'asc' }
}

/**
 * 排序列的取值。
 *
 * @param entry 占用条目。
 * @param column 排序列。
 * @returns 数值或文本；缺值时为 `null`。
 *
 * ⚠️ **采样时刻按原始时间排序**（`Date.parse` 的毫秒数），
 * 不是按显示出来的字符串——后者是本地化格式，字典序不等于时间序。
 */
export function usageSortValue(
  entry: ContainerUsageEntry,
  column: UsageSortColumn
): number | string | null {
  switch (column) {
    case 'name':
      return entry.containerName
    case 'image':
      return entry.image
    case 'state':
      return entry.state
    case 'cpu':
      return entry.cpuPercent
    case 'memory':
      return entry.memoryUsage
    case 'networkRx':
      return entry.networkRxBytesPerSecond
    case 'networkTx':
      return entry.networkTxBytesPerSecond
    case 'sampledAt':
      return entry.sampleTimestamp === null ? null : Date.parse(entry.sampleTimestamp)
    default:
      return null
  }
}

/**
 * 把排序状态换算成**实际生效**的排序（默认态 = CPU 降序）。
 *
 * @param state 排序状态。
 * @returns 生效的列与方向。
 */
export function effectiveUsageSort(state: UsageSortState): {
  column: UsageSortColumn
  direction: 'asc' | 'desc'
} {
  if (state.direction === 'default') {
    return { column: 'cpu', direction: 'desc' }
  }

  return { column: state.column, direction: state.direction }
}

/**
 * 按当前排序状态排序。
 *
 * @param entries 占用条目。
 * @param state 排序状态。
 * @returns 排好序的副本（不改动入参）。
 *
 * ⚠️ **缺值始终排在有效值之后**（升序降序都一样）：
 * 「还没采到数」不是「占用是 0」。把它当 0 处理，
 * 它就会挤在真正空闲的容器前面，把「谁在占资源」这个问题的答案指错方向。
 */
export function sortUsage(
  entries: readonly ContainerUsageEntry[],
  state: UsageSortState
): ContainerUsageEntry[] {
  const effective = effectiveUsageSort(state)
  const factor = effective.direction === 'asc' ? 1 : -1

  return [...entries].sort((a, b) => {
    const left = usageSortValue(a, effective.column)
    const right = usageSortValue(b, effective.column)

    if (left === null && right === null) return tieBreak(a, b)
    if (left === null) return 1
    if (right === null) return -1

    if (left !== right) {
      const compared =
        typeof left === 'string' && typeof right === 'string'
          ? left.localeCompare(right)
          : Number(left) - Number(right)

      return compared * factor
    }

    return tieBreak(a, b)
  })
}

/**
 * 并列时的稳定次序：容器名 → 容器 ID。
 *
 * @param a 左项。
 * @param b 右项。
 * @returns 比较结果。
 */
function tieBreak(a: ContainerUsageEntry, b: ContainerUsageEntry): number {
  const byName = a.containerName.localeCompare(b.containerName)

  return byName !== 0 ? byName : a.containerId.localeCompare(b.containerId)
}

/**
 * 取某个指标在条目上的取值。
 *
 * @param entry 占用条目。
 * @param metric 指标。
 * @returns 数值；缺值时为 `null`。
 *
 * ⚠️ **内存指标用字节数**（占用量），不是占上限的百分比：
 * 百分比在「未设上限」的容器上根本算不出来，
 * 而字节数对所有容器都成立、量纲也统一（图表的同一根轴上不能混两种单位）。
 */
export function usageMetricValue(entry: ContainerUsageEntry, metric: UsageMetric): number | null {
  switch (metric) {
    case 'cpu':
      return entry.cpuPercent
    case 'memory':
      return entry.memoryUsage
    case 'networkRx':
      return entry.networkRxBytesPerSecond
    case 'networkTx':
      return entry.networkTxBytesPerSecond
    case 'diskRead':
      return entry.diskReadBytesPerSecond
    case 'diskWrite':
      return entry.diskWriteBytesPerSecond
    default:
      return null
  }
}

/**
 * 客户端累积的短历史点数上限（300）。
 *
 * ⚠️ **为什么客户端要自己攒一份**：服务端的环形缓冲只保留最近
 * `Realtime:StatsHistoryPoints`（60）个采样点，而默认刷新档位是 15 秒——
 * 也就是说**每次刷新，窗口的四分之一就换了**。
 * 直接拿服务端那 60 个点画图，曲线每 15 秒就要整体滑掉一大截，
 * 用户看到的就是「图在抖」。
 * <br/>
 * 客户端把历次拿到的点按时刻去重累积，窗口就变成 5 分钟，
 * 每次刷新只推进 5% ⇒ 左边那一端不会消失，曲线形状保持可辨认。
 */
export const USAGE_HISTORY_CLIENT_POINTS = 300

/**
 * 从短时历史里取某个容器的采样点。
 *
 * @param result 占用快照。
 * @param containerId 容器标识。
 * @returns 采样点（旧 → 新）；没有时为空数组。
 */
export function usageHistoryOf(
  result: ContainerUsageResult | null,
  containerId: string
): ContainerUsageSample[] {
  if (!result) return []

  return result.history.find((item) => item.containerId === containerId)?.samples ?? []
}

/**
 * 把服务端这次返回的历史并进客户端累积的历史。
 *
 * @param current 客户端已累积的历史（按容器分组）。
 * @param incoming 服务端这次返回的历史。
 * @param limit 每个容器最多保留多少个采样点。
 * @returns 合并后的历史（按容器分组，组内按时刻升序）。
 *
 * ## 为什么按「时刻」去重
 * 服务端的环形缓冲每次返回的是**最近的一段**，两次返回会有重叠——
 * 同一个时刻出现两次是常态。不去重的话曲线会越画越粗。
 * <br/>
 * ## 为什么同组内要排序
 * 服务端保证组内升序，但**跨两次返回**拼起来就不一定了
 * （第二次的整段都比第一次新，但两段拼在一起仍需整体排序）。
 */
export function mergeUsageHistory(
  current: readonly ContainerUsageHistory[],
  incoming: readonly ContainerUsageHistory[],
  limit: number = USAGE_HISTORY_CLIENT_POINTS
): ContainerUsageHistory[] {
  const merged = new Map<string, ContainerUsageSample[]>()

  for (const group of current) {
    merged.set(group.containerId, [...group.samples])
  }

  for (const group of incoming) {
    const existing = merged.get(group.containerId) ?? []
    const byTimestamp = new Map<string, ContainerUsageSample>()

    for (const sample of existing) {
      byTimestamp.set(sample.timestamp, sample)
    }

    for (const sample of group.samples) {
      byTimestamp.set(sample.timestamp, sample)
    }

    const sorted = [...byTimestamp.values()].sort((a, b) =>
      a.timestamp.localeCompare(b.timestamp)
    )

    merged.set(
      group.containerId,
      sorted.length > limit ? sorted.slice(sorted.length - limit) : sorted
    )
  }

  return [...merged.entries()].map(([containerId, samples]) => ({
    containerId,
    samples
  }))
}

/**
 * 覆盖率与范围提示。
 *
 * @param result 占用快照。
 * @returns 提示列表（可为空）。
 *
 * ## 为什么区分「无匹配」与「采样未覆盖」
 * - **无匹配**：筛选条件太窄，一个都没命中 ⇒ 该改筛选条件；
 * - **采样未覆盖**：命中了 N 个，但只有 M 个被采样 ⇒ 该改采样上限。
 * <br/>
 * 两者都表现为「表格里没有几行」，但**要采取的行动完全不同**，
 * 合成一句话就等于让用户去猜。
 */
export function usageHints(result: ContainerUsageResult | null): UsageHint[] {
  if (!result) return []

  const hints: UsageHint[] = []
  const matched = result.matchedRunningCount
  const sampled = result.containers.length

  if (matched === 0) {
    if (result.runningCount > 0) {
      hints.push({ key: 'status.usage.noMatch', params: {} })
    }

    return hints
  }

  if (sampled < matched) {
    hints.push({ key: 'status.usage.coverage', params: { sampled, matched } })
  }

  if (matched < result.runningCount) {
    hints.push({ key: 'status.usage.scope', params: { matched, running: result.runningCount } })
  }

  return hints
}

/**
 * 当前占用对比的一行。
 *
 * @param containerId 容器标识。
 * @param containerName 容器名。
 * @param value 指标值；缺值时为 `null`。
 */
export interface UsageComparisonRow {
  containerId: string
  containerName: string
  value: number | null
}

/**
 * 当前占用对比的数据。
 *
 * @param rows 对比行。
 * @param total 可比较的容器总数。
 * @param limited 是否只取了前 N 个。
 */
export interface UsageComparison {
  rows: UsageComparisonRow[]
  total: number
  limited: boolean
}

/**
 * 算「当前占用对比」的数据。
 *
 * @param entries 当前筛选结果。
 * @param metric 指标。
 * @param selectedIds 已勾选的容器标识。
 * @param limit 最多展示多少个（未勾选时生效）。
 * @returns 对比数据。
 *
 * ## 为什么「未勾选」与「已勾选」是两套规则
 * - **已勾选**：勾选就是**比较范围** ⇒ 只比勾选的那些，
 *   且**保留缺值的容器**（它被选中了，得让人看见它「正在采样」而不是凭空消失）；
 * - **未勾选**：给一个有意义的默认视图 ⇒ 取该指标**有值**的前 N 个，
 *   缺值的容器不进榜（它们没有可比的数）。
 */
export function usageComparison(
  entries: readonly ContainerUsageEntry[],
  metric: UsageMetric,
  selectedIds: readonly string[],
  limit: number = USAGE_COMPARISON_MAX_CONTAINERS
): UsageComparison {
  if (selectedIds.length > 0) {
    const selected = new Set(selectedIds)
    const picked = entries.filter((entry) => selected.has(entry.containerId))

    return {
      rows: picked.map((entry) => ({
        containerId: entry.containerId,
        containerName: entry.containerName,
        value: usageMetricValue(entry, metric)
      })),
      total: picked.length,
      limited: false
    }
  }

  const withValue = entries
    .map((entry) => ({
      containerId: entry.containerId,
      containerName: entry.containerName,
      value: usageMetricValue(entry, metric)
    }))
    .filter((row) => row.value !== null)

  withValue.sort((a, b) => (b.value ?? 0) - (a.value ?? 0))

  return {
    rows: withValue.slice(0, limit),
    total: withValue.length,
    limited: withValue.length > limit
  }
}

/**
 * 趋势图的一条曲线。
 *
 * @param containerId 容器标识。
 * @param containerName 容器名。
 * @param points 数据点（值为 `null` 表示**缺样**）。
 */
export interface UsageTrendSeries {
  containerId: string
  containerName: string
  points: { timestamp: string; value: number | null }[]
}

/**
 * 算「短时趋势」的数据。
 *
 * @param result 占用快照。
 * @param metric 指标。
 * @param selectedIds 已勾选的容器标识。
 * @returns 曲线列表。
 *
 * ⚠️ **未勾选 = 画全部容器**（趋势图的默认口径）：
 * 服务端此时按「结果里的全部容器」返回历史，这里照单全收。
 * 勾选了则以选区为准——选区是「比较范围」，用户明确圈了就不该再塞别的容器。
 *
 * ⚠️ **缺样保持 `null`**：图表据此断线（`connectNulls: false`）。
 * 把缺样补成 0 会画出一条「掉到 0 又弹回来」的假曲线——
 * 而缺样意味着**没采到**，不是「占用为 0」。
 */
export function usageTrendSeries(
  result: ContainerUsageResult | null,
  metric: UsageMetric,
  selectedIds: readonly string[]
): UsageTrendSeries[] {
  if (!result) return []

  const names = new Map<string, string>()
  for (const entry of result.containers) {
    names.set(entry.containerId, entry.containerName)
  }

  // ⚠️ **未勾选 = 画全部容器**（趋势图的默认口径）：
  // 服务端此时按「结果里的全部容器」返回历史，这里照单全收。
  // 勾选了则以选区为准——选区是「比较范围」，用户明确圈了就不该再塞别的容器。
  const ids =
    selectedIds.length > 0 ? selectedIds : result.history.map((item) => item.containerId)

  return ids
    .map((containerId) => {
      const samples = usageHistoryOf(result, containerId)

      return {
        containerId,
        containerName: names.get(containerId) ?? containerId,
        points: samples.map((sample) => ({
          timestamp: sample.timestamp,
          value: usageMetricSampleValue(sample, metric)
        }))
      }
    })
    .filter((series) => series.points.length > 0)
}

/**
 * 某个指标在**比较对象**上的峰值（最大值）。
 *
 * @param rows 比较对象（当前对比的行）。
 * @returns 峰值；一个可比较的值都没有时返回 `null`。
 *
 * ⚠️ **取最大值，不求和**：
 * - 容器 CPU% 以单核 100% 计，多核容器可以超过 100% ⇒ 求和出来的数
 *   没有任何人能解释（100% + 250% = 350% 是什么意思？）；
 * - 内存同理，求和等于「这台机器上这些容器一共占了多少」，
 *   而那恰恰是「不可加总」这条纪律要防的事。
 * <br/>
 * ⇒ 峰值回答的是「谁最占、有多占」，这是这一页唯一要回答的问题。
 *
 * ⚠️ **缺值不参与**：没有采到的容器不是「占用 0」，
 * 把它按 0 参与比较不会改变最大值，但会让「无可比较的对象」被误判成「有」。
 */
export function usagePeakValue(rows: readonly UsageComparisonRow[]): number | null {
  let peak: number | null = null

  for (const row of rows) {
    if (row.value === null) continue
    if (peak === null || row.value > peak) peak = row.value
  }

  return peak
}

/**
 * 指标值的显示文本。
 *
 * @param value 指标值；缺值时为 `null`。
 * @param metric 指标。
 * @param units 字节单位文案（走 i18n）。
 * @returns 显示文本。
 *
 * ⚠️ **单位随量级变**：字节数可能是 B / KiB / MiB / GiB，
 * 速率可能是 B/s ~ TiB/s ⇒ 不能写死一个单位。
 */
export function usageMetricText(
  value: number | null,
  metric: UsageMetric,
  units: ByteUnits
): string {
  if (value === null) return MISSING_VALUE

  switch (metric) {
    case 'cpu':
      return formatPercent(value)
    case 'memory':
      return formatBytes(value, units)
    case 'networkRx':
    case 'networkTx':
    case 'diskRead':
    case 'diskWrite':
      return formatByteRate(value)
    default:
      return String(value)
  }
}

/**
 * 取历史采样点上的指标值。
 *
 * @param sample 采样点。
 * @param metric 指标。
 * @returns 数值；缺值时为 `null`。
 */
export function usageMetricSampleValue(
  sample: ContainerUsageSample,
  metric: UsageMetric
): number | null {
  switch (metric) {
    case 'cpu':
      return sample.cpuPercent
    case 'memory':
      return sample.memoryUsage
    case 'networkRx':
      return sample.networkRxBytesPerSecond
    case 'networkTx':
      return sample.networkTxBytesPerSecond
    case 'diskRead':
      return sample.diskReadBytesPerSecond
    case 'diskWrite':
      return sample.diskWriteBytesPerSecond
    default:
      return null
  }
}
