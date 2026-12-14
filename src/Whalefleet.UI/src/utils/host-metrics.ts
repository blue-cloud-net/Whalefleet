import type {
  HostInfo,
  HostMetricItemStatus,
  HostMetricsSnapshot,
  HostMetricsView
} from '@/types/api'

/**
 * 宿主机性能读数的**纯计算**（主机性能展示改造 · 第一阶段）。
 *
 * ## 为什么单独成文件
 * 「CPU 用了多少」「内存占多少」「这条数据是不是过期了」全是**算术**，
 * 却在页脚、概览卡、状态页三处各写一遍就会漂移——而漂移的方向恰好是最坏的那种：
 * 一处把「计数回退」当成 0% CPU（看着像「这台机器很闲」），
 * 另一处把「没采到」当成 0 负载（看着像「确实没负载」）。
 *
 * 这些函数全部返回 `number | null`：**「不知道」必须是 `null`，不能是 0**。
 * 0 是一个具体的数（「确实没有」），而 `null` 才是「没取到」——
 * 把不知道说成 0 是运维界面最常见也最有害的一种撒谎。
 *
 * ## 口径（与后端 Agent 采集、node_exporter 对齐）
 * - **CPU**：相邻两份采样**相减**，合计**非 guest** 模式的累计时间差，
 *   按空闲时间差算出使用率。guest 时间已经含在 user 里（与 node_exporter 同口径），
 *   所以 guest 那一族只是**额外**的一族，再加进来才会重复统计。
 * - **内存**：`MemTotal_bytes − MemAvailable_bytes`（不是 `MemFree`——
 *   `MemFree` 不含可回收的缓存，会把「缓存多」读成「内存快满了」）。
 * - **负载**：原值直出（1 / 5 / 15 分钟平均负载）。
 */

/** 缺失值的统一占位符（与 `utils/datetime.ts` 的 `EMPTY` 同义）。 */
export const MISSING = '—'

/**
 * 采样过期阈值：45 秒。
 *
 * 覆盖三个 15 秒刷新周期——连续三轮都没收到新样本，才算「更新中断」。
 * 取更短的值会把一次网络抖动误报成故障；取更长则「中断」提示迟到，
 * 用户会在数据已经停更的页面上继续以为它是活的。
 */
export const STALE_AFTER_MS = 45_000

/** 建议的刷新间隔（毫秒）。 */
export const REFRESH_INTERVAL_MS = 15_000

/**
 * 相邻两个采样之间允许的最大间隔（秒）；超过它就认为**中间漏采了**。
 *
 * 取 40 秒：Agent 直连是 5 秒一轮、Edge 是 15 秒一轮，
 * 40 秒足够容纳几次抖动，又不至于把一次真正的断采当成正常。
 */
export const MAX_SAMPLE_GAP_SECONDS = 40

/** CPU 的「空闲」mode 名（node_exporter 口径）。 */
const IDLE_MODE = 'idle'

/**
 * 主机的**连接方式**。
 *
 * 用来区分三种页脚图标与三段文案（Agent 直连 / Agent Edge / Docker 直连）。
 * 取值来自主机资料本身，不另存一份。
 */
export type HostConnectionKind = 'agent-direct' | 'agent-edge' | 'docker'

/**
 * 连接方式 → i18n key。
 *
 * ⚠️ 这里给的是 **key** 而不是文案：纯逻辑不许产出最终文案，
 * 否则同一句话在页脚与提示里会出现两种语言版本。
 */
export const CONNECTION_LABEL_KEY: Record<HostConnectionKind, string> = {
  'agent-direct': 'hostMetrics.connection.agentDirect',
  'agent-edge': 'hostMetrics.connection.agentEdge',
  docker: 'hostMetrics.connection.docker'
}

/**
 * 连接方式 → 页脚图标类名。
 *
 * Agent 主机用「脉冲」图标表示有心跳在跳，Docker 直连用插头图标
 * （Carbon 没有 `pulse` 图标，脉冲语义由 `connection-signal` 承担）。
 */
export const CONNECTION_ICON: Record<HostConnectionKind, string> = {
  'agent-direct': 'i-carbon-connection-signal',
  'agent-edge': 'i-carbon-connection-signal',
  docker: 'i-carbon-plug'
}

/**
 * 由主机资料推出连接方式。
 *
 * @param host 主机资料（`HostOverview` 满足此结构）。
 * @returns 连接方式；`agentMode` 为空时按 Agent 直连处理（资料未同步时的保守默认）。
 */
export function connectionKindOf(host: HostInfo | null | undefined): HostConnectionKind {
  if (!host || host.type !== 'agent') return 'docker'

  return host.agentMode === 'edge' ? 'agent-edge' : 'agent-direct'
}

/**
 * CPU 使用率（相邻两份采样之间）。
 *
 * @param prev 较早的一份采样。
 * @param cur 较晚的一份采样。
 * @returns 使用率（0–100）；无法计算时返回 `null`。
 *
 * @remarks
 * **三种情形必须留空**（返回 `null`），不能给 0：
 * 1. **重启**：`bootTimeSeconds` 变了 ⇒ 累计计数从头开始，相减无意义；
 * 2. **计数回退**：某个累计值比上一次小 ⇒ 计数器被重置（换核、重启、
 *    Agent 重连），差值会变成负数；
 * 3. **无有效时间间隔**：两份采样的时刻相同或倒流 ⇒ 没有「一段时间」可算。
 */
export function cpuUsagePercent(
  prev: HostMetricsSnapshot | null | undefined,
  cur: HostMetricsSnapshot | null | undefined
): number | null {
  if (!prev || !cur) return null

  // 重启：累计量归零，相减得到的是负数或巨大的假值。
  if (prev.bootTimeSeconds !== cur.bootTimeSeconds) return null

  // 无有效时间间隔。
  const elapsed = cur.timeSeconds - prev.timeSeconds
  if (!Number.isFinite(elapsed) || elapsed <= 0) return null

  // 把 (核, mode) 摊平成一张表：累计时间是**累计量**，必须逐项相减。
  const before = new Map<string, number>()
  for (const item of prev.cpu) {
    if (item.guest) continue
    before.set(`${item.cpu}|${item.mode}`, item.seconds)
  }

  let total = 0
  let idle = 0
  let matched = 0

  for (const item of cur.cpu) {
    // guest 那一族是虚拟机时间：计进去会把宿主机的使用率算高。
    if (item.guest) continue

    const key = `${item.cpu}|${item.mode}`
    const beforeValue = before.get(key)

    // 该项在上一份采样里不存在 ⇒ 不是同一个计数器，跳过（不猜）。
    if (beforeValue === undefined) continue

    const delta = item.seconds - beforeValue

    // 计数回退：差值为负说明计数器被重置过，这一段的使用率不可信。
    if (!Number.isFinite(delta) || delta < 0) return null

    total += delta
    matched += 1

    if (item.mode === IDLE_MODE) idle += delta
  }

  if (matched === 0 || total <= 0) return null

  const usage = ((total - idle) / total) * 100

  if (!Number.isFinite(usage)) return null

  return Math.min(100, Math.max(0, usage))
}

/**
 * 内存占用。
 *
 * @param snapshot 一次采样。
 * @returns 已用字节、总字节与百分比；原始字段缺失时返回 `null`。
 */
export interface HostMemoryUsage {
  /** 已用字节（`MemTotal − MemAvailable`）。 */
  usedBytes: number
  /** 总字节。 */
  totalBytes: number
  /** 使用率（0–100）。 */
  percent: number
}

/**
 * 从一次采样里取内存占用。
 *
 * @param snapshot 一次采样。
 * @returns 内存占用；`MemTotal_bytes` 或 `MemAvailable_bytes` 缺失时返回 `null`。
 */
export function memoryUsageOf(
  snapshot: HostMetricsSnapshot | null | undefined
): HostMemoryUsage | null {
  if (!snapshot) return null

  let totalBytes: number | null = null
  let availableBytes: number | null = null

  for (const item of snapshot.memory) {
    if (item.key === 'MemTotal_bytes') totalBytes = item.value
    if (item.key === 'MemAvailable_bytes') availableBytes = item.value
  }

  if (totalBytes === null || availableBytes === null) return null
  if (totalBytes <= 0) return null

  const usedBytes = totalBytes - availableBytes

  // available 大于 total 属于脏数据：宁可留空，也不显示一个负占用。
  if (usedBytes < 0) return null

  return {
    usedBytes,
    totalBytes,
    percent: Math.min(100, (usedBytes / totalBytes) * 100)
  }
}

/**
 * 一条趋势序列上的一点。
 *
 * `value` 为 `null` 表示**这一点不可用**（算不出 / 缺样）——
 * 图表据此断线，而不是拿 0 连出一条「掉到零」的假曲线。
 */
export interface HostMetricPoint {
  /** 采样时刻（Unix 秒）；来自 Agent 的采样时刻，不是平台接收时刻。 */
  timeSeconds: number
  /** 数值；`null` 表示不可用。 */
  value: number | null
}

/**
 * 由采样序列算出 CPU 使用率序列。
 *
 * @param history 采样序列（旧 → 新）。
 * @returns 与 `history` **等长**的序列：下标 0 恒为 `null`
 * （它没有「上一份采样」，无从相减），其余为相邻两份之差。
 */
export function buildCpuSeries(history: readonly HostMetricsSnapshot[]): HostMetricPoint[] {
  return history.map((snapshot, index) => ({
    timeSeconds: snapshot.timeSeconds,
    value: index === 0 ? null : cpuUsagePercent(history[index - 1], snapshot)
  }))
}

/**
 * 由采样序列算出内存使用率序列。
 *
 * @param history 采样序列（旧 → 新）。
 * @returns 与 `history` 等长的序列；字段缺失的点为 `null`。
 */
export function buildMemorySeries(history: readonly HostMetricsSnapshot[]): HostMetricPoint[] {
  return history.map((snapshot) => {
    const usage = memoryUsageOf(snapshot)

    return {
      timeSeconds: snapshot.timeSeconds,
      value: usage ? usage.percent : null
    }
  })
}

/** 负载曲线取哪一条。 */
export type HostLoadSeries = 'load1' | 'load5' | 'load15'

/**
 * 由采样序列算出负载序列。
 *
 * @param history 采样序列（旧 → 新）。
 * @param series 取 1 / 5 / 15 分钟中的哪一条。
 * @returns 与 `history` 等长的序列。
 */
export function buildLoadSeries(
  history: readonly HostMetricsSnapshot[],
  series: HostLoadSeries
): HostMetricPoint[] {
  return history.map((snapshot) => ({
    timeSeconds: snapshot.timeSeconds,
    value: Number.isFinite(snapshot[series]) ? snapshot[series] : null
  }))
}

/**
 * 宿主机指标在界面上的**状态**。
 *
 * 每一种都对应一种**不同的用户处境**，不能用同一句「暂无数据」糊过去：
 * 正在读、还没收到、需要装 Agent、读失败了、停更了、主机下线了——
 * 用户要做的事完全不同（等 / 查 Agent / 找运维 / 重试 / 查机器）。
 */
export type HostMetricsState =
  /** 有新鲜的读数。 */
  | 'ok'
  /** 正在读取（且还没有任何读数）。 */
  | 'loading'
  /** 还没收到过 Agent 采样。 */
  | 'no-sample'
  /** 已知是 Socket / TCP 连接：宿主机性能指标需要 Agent。 */
  | 'needs-agent'
  /** 有旧读数，但超过阈值没收到新样本：更新中断。 */
  | 'stale'
  /** 请求失败，且没有任何读数可保留。 */
  | 'failed'
  /** 主机离线。 */
  | 'offline'

/**
 * 指标视图的新鲜度判定结果。
 */
export interface HostMetricsFreshness {
  /** 界面该显示什么状态。 */
  state: HostMetricsState
  /** 是否已有可展示的读数（失败 / 停更时旧读数要保留）。 */
  hasReadings: boolean
  /** 平台最近一次**收到**采样的时刻（ISO）；从未收到时为 `null`。 */
  lastSeenAt: string | null
  /** 距上次接收的秒数；从未收到时为 `null`。 */
  ageSeconds: number | null
}

/**
 * 判定指标视图的新鲜度与状态。
 *
 * @param params 判定所需的输入。
 * @returns 状态与新鲜度信息。
 *
 * @remarks
 * **顺序有讲究**：主机离线优先于一切——机器都连不上了，
 * 「更新中断」这种说法会把它引向错误的方向（去查 Agent，而问题在网络）。
 */
export function evaluateHostMetrics(params: {
  /** 是否正在请求。 */
  loading: boolean
  /** 请求错误信息；`null` 表示没有错误。 */
  error: string | null
  /** 指标视图；`null` 表示还没拿到。 */
  view: HostMetricsView | null
  /** 主机连接方式。 */
  connection: HostConnectionKind
  /** 主机是否离线。 */
  offline: boolean
  /** 当前时刻（毫秒时间戳）。 */
  now: number
}): HostMetricsFreshness {
  const { loading, error, view, connection, offline, now } = params

  const lastSeenAt = view?.lastSeenAt ?? null
  const ageMs = lastSeenAt ? now - new Date(lastSeenAt).getTime() : null
  const ageSeconds = ageMs === null || !Number.isFinite(ageMs) ? null : Math.max(0, Math.round(ageMs / 1000))

  const hasReadings = view?.available === true && view.current !== null

  if (offline) {
    return { state: 'offline', hasReadings, lastSeenAt, ageSeconds }
  }

  if (hasReadings) {
    // 有读数但很久没收到新的 ⇒ 停更。旧读数要保留，但提示要降级。
    const stale = ageMs !== null && ageMs > STALE_AFTER_MS
    return { state: stale ? 'stale' : 'ok', hasReadings: true, lastSeenAt, ageSeconds }
  }

  if (error) return { state: 'failed', hasReadings: false, lastSeenAt, ageSeconds }

  if (loading) return { state: 'loading', hasReadings: false, lastSeenAt, ageSeconds }

  // Socket / TCP 主机**永远**不会有宿主机采样：不是「还没收到」，
  // 而是「这条路上不会有」——说成「暂未收到」会让人一直等下去。
  if (connection === 'docker') {
    return { state: 'needs-agent', hasReadings: false, lastSeenAt, ageSeconds }
  }

  return { state: 'no-sample', hasReadings: false, lastSeenAt, ageSeconds }
}

/**
 * 把 Unix 秒（带小数）转成「HH:MM:SS」文本。
 *
 * @param timeSeconds Unix 秒。
 * @returns 形如 `14:32:45` 的文本；入参非法时返回空串。
 */
export function formatSampleTime(timeSeconds: number): string {
  if (!Number.isFinite(timeSeconds)) return ''

  const date = new Date(timeSeconds * 1000)
  if (Number.isNaN(date.getTime())) return ''

  const pad = (value: number): string => String(value).padStart(2, '0')

  return `${pad(date.getHours())}:${pad(date.getMinutes())}:${pad(date.getSeconds())}`
}

/**
 * 把字节数格式化成速率文本（如 `1.2 MiB/s`）。
 *
 * ⚠️ 单位用 **MiB/s**（1024 进制）而不是 `MB/s`（1000 进制）：
 * 与本项目其它地方的字节展示（`formatBytes`）保持同一套刻度，
 * 否则同一份数据在页脚与状态页会显示出两个不同的数。
 *
 * @param bytesPerSecond 每秒字节数。
 * @returns 形如 `1.2 MiB/s` 的文本；入参非法时返回空串。
 */
export function formatByteRate(bytesPerSecond: number): string {
  if (!Number.isFinite(bytesPerSecond)) return ''

  const units = ['B/s', 'KiB/s', 'MiB/s', 'GiB/s', 'TiB/s']
  let value = bytesPerSecond
  let unit = 0

  while (Math.abs(value) >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit += 1
  }

  const rounded = unit === 0 ? String(Math.round(value)) : value.toFixed(1)

  return `${rounded} ${units[unit]}`
}

/**
 * 把百分比格式化成一位小数的文本。
 *
 * @param percent 百分比（0–100）；`null` 表示不可知。
 * @returns 形如 `23.4%` 的文本；不可知时返回 `MISSING`。
 */
export function formatPercent(percent: number | null | undefined): string {
  if (percent === null || percent === undefined || !Number.isFinite(percent)) return MISSING

  return `${percent.toFixed(1)}%`
}

/**
 * 把序列按「漏采处断线」切成若干段。
 *
 * ## 为什么要断线
 * 采样是 15 秒（或 5 秒）一次。中间漏掉几轮时，两端的数据**仍然有效**，
 * 但把中间连起来会画出一条「看起来一直有值」的斜线——
 * 它会让用户以为那段时间机器一直在慢慢变热，而不是「那段时间没有数据」。
 *
 * 断线的判据有两个：
 * 1. **时间跳变**：相邻两点的间隔超过 `maxGapSeconds` ⇒ 中间漏采；
 * 2. **值不可用**：`value` 为 `null`（算不出 / 缺样）⇒ 这点本身不能连线。
 *
 * @param points 序列（旧 → 新）。
 * @param maxGapSeconds 允许的最大间隔（秒）。
 * @returns 分段后的序列；每段至少两个点才画得出线（调用方可自行忽略更短的段）。
 */
export function segmentSeries(
  points: readonly HostMetricPoint[],
  maxGapSeconds: number = MAX_SAMPLE_GAP_SECONDS
): HostMetricPoint[][] {
  const segments: HostMetricPoint[][] = []
  let current: HostMetricPoint[] = []

  for (const point of points) {
    const previous = current[current.length - 1]

    const gapBroken =
      previous !== undefined && point.timeSeconds - previous.timeSeconds > maxGapSeconds

    if (point.value === null) {
      // 这一点本身不可用：收尾当前段，它自己不入任何段。
      if (current.length > 0) segments.push(current)
      current = []
      continue
    }

    if (gapBroken) {
      if (current.length > 0) segments.push(current)
      current = []
    }

    current.push(point)
  }

  if (current.length > 0) segments.push(current)

  return segments
}

/**
 * 取一组点里最晚与最早的时刻（时间轴范围）。
 *
 * @param points 序列（旧 → 新）。
 * @returns `{ start, end }`（Unix 秒）；序列为空时两项都是 `null`。
 */
export function timeRangeOf(
  points: readonly HostMetricPoint[]
): { start: number | null; end: number | null } {
  if (points.length === 0) return { start: null, end: null }

  const times = points.map((point) => point.timeSeconds)

  return { start: Math.min(...times), end: Math.max(...times) }
}

// ===== 磁盘与网络（0.19 阶段二） =====

/**
 * 磁盘容量口径。
 */
export interface HostDiskUsage {
  /** 被测路径（同一文件系统上的任意路径）。 */
  path: string
  /** 总字节。 */
  totalBytes: number
  /** 已用字节。 */
  usedBytes: number
  /** 非特权用户可用的剩余字节。 */
  availableBytes: number
  /** 使用率（0–100）。 */
  percent: number
}

/**
 * 从一次采样里取磁盘容量口径。
 *
 * @param snapshot 一次采样。
 * @returns 磁盘口径；采样没有磁盘数据（或数据不完整）时返回 `null`。
 */
export function diskUsageOf(
  snapshot: HostMetricsSnapshot | null | undefined
): HostDiskUsage | null {
  const disk = snapshot?.disk
  if (!disk) return null

  const { path, totalBytes, usedBytes, availableBytes, usedPercent } = disk

  if (!Number.isFinite(totalBytes) || totalBytes <= 0) return null
  if (!Number.isFinite(usedBytes) || !Number.isFinite(availableBytes)) return null
  if (!Number.isFinite(usedPercent)) return null

  return { path, totalBytes, usedBytes, availableBytes, percent: usedPercent }
}

/**
 * 取一次采样的接收速率（字节/秒）。
 *
 * ⚠️ **速率由平台侧算好后随采样下发**（后端 `HostMetricsStore` 用相邻两份
 * 同来源、同接口集合的采样差分），前端只读不算——
 * 「同来源、同接口集合」这个前提只有持有完整序列的一侧知道。
 *
 * @param snapshot 一次采样。
 * @returns 接收速率；算不出来时返回 `null`（**不是 0**）。
 */
export function networkRxRateOf(
  snapshot: HostMetricsSnapshot | null | undefined
): number | null {
  const rate = snapshot?.networkRxBytesPerSecond
  if (rate === null || rate === undefined) return null
  return Number.isFinite(rate) ? rate : null
}

/**
 * 取一次采样的发送速率（字节/秒）。
 *
 * @param snapshot 一次采样。
 * @returns 发送速率；算不出来时返回 `null`（**不是 0**）。
 */
export function networkTxRateOf(
  snapshot: HostMetricsSnapshot | null | undefined
): number | null {
  const rate = snapshot?.networkTxBytesPerSecond
  if (rate === null || rate === undefined) return null
  return Number.isFinite(rate) ? rate : null
}

/**
 * 构造磁盘使用率的趋势序列。
 *
 * @param history 采样历史（旧 → 新）。
 * @returns 与历史等长的序列；没有磁盘数据的点为 `null`（图表据此断线）。
 */
export function buildDiskSeries(
  history: readonly HostMetricsSnapshot[]
): HostMetricPoint[] {
  return history.map((snapshot) => ({
    timeSeconds: snapshot.timeSeconds,
    value: diskUsageOf(snapshot)?.percent ?? null
  }))
}

/**
 * 构造网速的趋势序列。
 *
 * @param history 采样历史（旧 → 新）。
 * @param direction 取接收还是发送方向。
 * @returns 与历史等长的序列；算不出速率的点为 `null`（图表据此断线）。
 */
export function buildNetworkSeries(
  history: readonly HostMetricsSnapshot[],
  direction: 'rx' | 'tx'
): HostMetricPoint[] {
  return history.map((snapshot) => ({
    timeSeconds: snapshot.timeSeconds,
    value:
      direction === 'rx'
        ? networkRxRateOf(snapshot)
        : networkTxRateOf(snapshot)
  }))
}

/**
 * 逐项缺值原因码 → i18n key 的**显式**映射。
 *
 * ⚠️ **不要在模板里拼 i18n key**（`` t(`metric.reason.${code}`) ``）：
 * key 不存在时 vue-i18n 只告警不报错，界面会直接显示
 * `metric.reason.not-mounted` 这种原始路径。
 *
 * @param reason 后端给的原因码；为空时返回 `null`（没有可解释的原因）。
 * @returns i18n key；原因码不认识时返回 `null`（**不猜**）。
 */
export const METRIC_REASON_KEYS: Record<string, string> = {
  'collection-disabled': 'hostMetrics.reason.collectionDisabled',
  'not-mounted': 'hostMetrics.reason.notMounted',
  'permission-denied': 'hostMetrics.reason.permissionDenied',
  'path-mismatch': 'hostMetrics.reason.pathMismatch',
  'interface-missing': 'hostMetrics.reason.interfaceMissing',
  'agent-too-old': 'hostMetrics.reason.agentTooOld',
  'unsupported-platform': 'hostMetrics.reason.unsupportedPlatform',
  'awaiting-sample': 'hostMetrics.reason.awaitingSample',
  'parse-failed': 'hostMetrics.reason.parseFailed'
}

/**
 * 缺值原因码 → **处理办法**的 i18n key。
 *
 * 与 `METRIC_REASON_KEYS` 分开：那边是「为什么没有」（一句话，浮层里显示），
 * 这边是「我该改什么」（两三句，配置帮助页的表格里显示）。
 * 两者放在同一张表里会让人以为「原因」和「办法」是同一句话。
 *
 * @param reason 原因码。
 * @returns i18n key；不认识时返回 `null`（**不猜**）。
 */
export function metricReasonActionKey(reason: string | null | undefined): string | null {
  if (!reason) return null
  return METRIC_REASON_ACTION_KEYS[reason] ?? null
}

/**
 * 缺值原因码 → 处理办法的 i18n key 表。
 */
export const METRIC_REASON_ACTION_KEYS: Record<string, string> = {
  'collection-disabled': 'hostMetricsHelp.reasons.collectionDisabled.action',
  'not-mounted': 'hostMetricsHelp.reasons.notMounted.action',
  'permission-denied': 'hostMetricsHelp.reasons.permissionDenied.action',
  'path-mismatch': 'hostMetricsHelp.reasons.pathMismatch.action',
  'interface-missing': 'hostMetricsHelp.reasons.interfaceMissing.action',
  'agent-too-old': 'hostMetricsHelp.reasons.agentTooOld.action',
  'unsupported-platform': 'hostMetricsHelp.reasons.unsupportedPlatform.action',
  'awaiting-sample': 'hostMetricsHelp.reasons.awaitingSample.action',
  'parse-failed': 'hostMetricsHelp.reasons.parseFailed.action'
}

/**
 * 把原因码翻成 i18n key。
 *
 * @param reason 原因码。
 * @returns i18n key；不认识或没有原因时返回 `null`。
 */
export function metricReasonKey(reason: string | null | undefined): string | null {
  if (!reason) return null
  return METRIC_REASON_KEYS[reason] ?? null
}

/**
 * 找出某个指标项的状态。
 *
 * @param items 逐项状态列表。
 * @param item 指标项名（`cpu` / `memory` / `load` / `disk` / `network`）。
 * @returns 该项的状态；列表里没有这一项时返回 `null`。
 */
export function metricItemStatusOf(
  items: readonly HostMetricItemStatus[] | null | undefined,
  item: string
): HostMetricItemStatus | null {
  if (!items) return null
  return items.find((entry) => entry.item === item) ?? null
}

// ===== 逐项状态、缺值原因与帮助定位（0.19 阶段三） =====

/**
 * 指标项名 → i18n key 的**显式**映射。
 *
 * ⚠️ 与 `METRIC_REASON_KEYS` 同理：**不做模板拼接**。
 * 后端给的是 `cpu` / `network` 这类短码，界面要的是「CPU 使用率」「网络」；
 * 直接把短码当文案显示，用户看到的是 `network` 而不是「网络」。
 *
 * @param item 指标项名。
 * @returns i18n key；不认识时返回 `null`（**不猜**）。
 */
export function metricItemKey(item: string | null | undefined): string | null {
  if (!item) return null
  return METRIC_ITEM_KEYS[item] ?? null
}

/**
 * 指标项名 → i18n key 的**显式**映射表。
 */
export const METRIC_ITEM_KEYS: Record<string, string> = {
  cpu: 'hostMetrics.item.cpu',
  memory: 'hostMetrics.item.memory',
  load: 'hostMetrics.item.load',
  disk: 'hostMetrics.item.disk',
  network: 'hostMetrics.item.network'
}

/**
 * 逐项状态 → i18n key 的**显式**映射。
 *
 * ⚠️ **状态与原因码不是一回事**：
 * 状态说「这一项现在怎么样」（缺值 / 不支持 / 已禁用 / 失败），
 * 原因码说「为什么」（没挂载 / 权限不足 / 路径不一致 / Agent 太旧）。
 * 两者要分开说，合成一句就会出现「缺值：因为旧」这种读起来莫名其妙的话。
 *
 * @param state 状态码。
 * @returns i18n key；不认识时返回 `null`（**不猜**）。
 */
export function metricStateKey(state: string | null | undefined): string | null {
  if (!state) return null
  return METRIC_STATE_KEYS[state] ?? null
}

/**
 * 逐项状态的 i18n key 表。
 */
export const METRIC_STATE_KEYS: Record<string, string> = {
  ok: 'hostMetrics.state.ok',
  missing: 'hostMetrics.state.missing',
  unsupported: 'hostMetrics.state.unsupported',
  'awaiting-sample': 'hostMetrics.state.awaitingSample',
  disabled: 'hostMetrics.state.disabled',
  failed: 'hostMetrics.state.failed'
}

/**
 * 指标项 → 配置帮助页的**章节锚点**。
 *
 * ## 为什么要按项分开
 * 「打开配置帮助」如果永远指向帮助页开头，用户到了那里还得自己找是哪一节——
 * 而缺值的原因恰恰是分项的（磁盘缺 ⇒ 看磁盘那节；网络缺 ⇒ 看网络那节）。
 * 锚点错了比没有锚点更糟：它会让人以为「这节里没有我的问题」。
 *
 * @param item 指标项名。
 * @returns 锚点（形如 `#disk`）；没有对应章节时返回 `null`。
 */
export function metricHelpAnchor(item: string | null | undefined): string | null {
  if (!item) return null
  return METRIC_HELP_ANCHORS[item] ?? null
}

/**
 * 指标项 → 帮助页章节锚点的映射表。
 */
export const METRIC_HELP_ANCHORS: Record<string, string> = {
  cpu: '#collection',
  memory: '#collection',
  load: '#collection',
  disk: '#disk',
  network: '#network'
}

/**
 * 把速率（字节/秒）格式化成展示文本。
 *
 * 与 `formatByteRate` 的区别：**缺值返回 `—` 而不是空串**。
 * 空串会让「磁盘 — · 网络 ↓ ↑」看起来像「网络这一项整个没有」，
 * 而实际是「两个方向都没采到」——`—` 才能把「不知道」和「没有」分开。
 *
 * @param rate 每秒字节数；`null` / `undefined` 表示算不出来。
 * @returns 形如 `1.2 MiB/s` 的文本；算不出来时返回 `MISSING`。
 */
export function formatRate(rate: number | null | undefined): string {
  if (rate === null || rate === undefined || !Number.isFinite(rate)) return MISSING

  return formatByteRate(rate)
}

/**
 * 把速率格式化成**极短**的文本（纵轴刻度用）。
 *
 * ## 为什么要有「短」这一档
 * 纵轴刻度只有 36px 宽（`w-9`），`1.2 MiB/s` 这种带单位的文本塞不进去——
 * 硬塞的结果是刻度换行、或者把绘图区挤窄。
 * 而刻度上只需要「多大」这个数量级，单位在图例与读数里已经写明了。
 *
 * @param bytesPerSecond 每秒字节数。
 * @returns 形如 `1.2M` 的文本；入参非法时返回空串。
 */
export function formatRateShort(bytesPerSecond: number): string {
  if (!Number.isFinite(bytesPerSecond)) return ''

  const units = ['B', 'K', 'M', 'G', 'T']
  let value = bytesPerSecond
  let unit = 0

  while (Math.abs(value) >= 1024 && unit < units.length - 1) {
    value /= 1024
    unit += 1
  }

  const rounded = unit === 0 ? String(Math.round(value)) : value.toFixed(1)

  return `${rounded}${units[unit]}`
}
