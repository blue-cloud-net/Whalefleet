import type { ContainerUsageEntry } from '@/types/api'

/**
 * 容器占用视图的**纯计算**（0.19.0 容器使用状态页）。
 *
 * ## 为什么单独成文件
 * 「谁占得最多」「这一格该显示什么」「覆盖率怎么措辞」全是判断，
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
 * - **采样覆盖率不足必须如实标注** ⇒ 绝不把「采样了 N 个」说成「全机 N 个」。
 */

/** 缺失值的统一占位符（与 `utils/host-metrics.ts` 的 `MISSING` 同义）。 */
export const MISSING_VALUE = '—'

/** 排序列的两种口径。 */
export type UsageSortMode = 'cpu' | 'memory'

/**
 * 覆盖率提示。
 *
 * @param key i18n key。
 * @param params 插值参数。
 */
export interface UsageCoverageHint {
  key: string
  params: { sampled: number; running: number }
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
 * 按 CPU 占用降序排序。
 *
 * @param entries 占用条目。
 * @returns 排好序的副本（不改动入参）。
 *
 * ⚠️ **未采到帧的排在最后**：它们的 CPU 是 `null`，
 * 若当 0 处理就会「没采到数的容器」挤在真正空闲的容器前面，
 * 把「谁在占资源」这个问题的答案指错方向。
 */
export function sortUsageByCpu(entries: readonly ContainerUsageEntry[]): ContainerUsageEntry[] {
  return [...entries].sort((a, b) => {
    const left = a.cpuPercent
    const right = b.cpuPercent

    if (left === null && right === null) return a.containerName.localeCompare(b.containerName)
    if (left === null) return 1
    if (right === null) return -1
    if (left !== right) return right - left

    return a.containerName.localeCompare(b.containerName)
  })
}

/**
 * 按内存占用降序排序。
 *
 * @param entries 占用条目。
 * @returns 排好序的副本（不改动入参）。
 */
export function sortUsageByMemory(entries: readonly ContainerUsageEntry[]): ContainerUsageEntry[] {
  return [...entries].sort((a, b) => {
    const left = a.memoryUsage
    const right = b.memoryUsage

    if (left === null && right === null) return a.containerName.localeCompare(b.containerName)
    if (left === null) return 1
    if (right === null) return -1
    if (left !== right) return right - left

    return a.containerName.localeCompare(b.containerName)
  })
}

/**
 * 按当前口径排序。
 *
 * @param entries 占用条目。
 * @param mode 排序列。
 * @returns 排好序的副本。
 */
export function sortUsage(entries: readonly ContainerUsageEntry[], mode: UsageSortMode): ContainerUsageEntry[] {
  return mode === 'memory' ? sortUsageByMemory(entries) : sortUsageByCpu(entries)
}

/**
 * 采样覆盖率提示。
 *
 * @param sampledCount 实际采样的容器数。
 * @param runningCount 可见的运行中容器数。
 * @param truncated 是否因上限被截断。
 * @returns 提示；覆盖率完整时为 `null`。
 *
 * ⚠️ **宁可多提示也不沉默**：采样数少于可见运行中容器数时必须说出来，
 * 否则「采样了 100 个」会被读成「全机就这 100 个」。
 */
export function usageCoverageHint(
  sampledCount: number,
  runningCount: number,
  truncated: boolean
): UsageCoverageHint | null {
  if (runningCount <= 0) return null
  if (!truncated && sampledCount >= runningCount) return null

  return { key: 'status.usage.coverage', params: { sampled: sampledCount, running: runningCount } }
}
