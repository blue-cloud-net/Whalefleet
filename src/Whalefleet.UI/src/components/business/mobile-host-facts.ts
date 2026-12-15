import type { HostOverview } from '@/types/api'

/**
 * 主机状态页 / 主机面板页共用的「观测时刻」口径（纯逻辑，无 vue-i18n 依赖）。
 *
 * ## 为什么单独成文件
 * 这两个页面都要回答同一个问题——**「这些数字是什么时候的」**。
 * 口径一旦各写一份就会漂移（一个按分钟、一个按秒，一个有 Agent 回退、一个没有），
 * 而这类漂移在界面上表现为「同一台主机在两个页面显示的观测时间不一样」。
 */

/**
 * 观测时刻只显示到分钟（设计稿是「14:36」）。
 *
 * ⚠️ 仓库里 `utils/datetime.ts` 只有到秒的 `formatTime()`，而这里要的是到分钟；
 * 本函数**刻意就地实现**而不去改那个工具文件——并行改动不该由本线顺手带过。
 */
export function clockOf(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''

  const hours = String(date.getHours()).padStart(2, '0')
  const minutes = String(date.getMinutes()).padStart(2, '0')

  return `${hours}:${minutes}`
}

/**
 * 最后一次「拿到这台主机真实数据」的时刻。
 *
 * ## 取值顺序（**只认真实存在的时间戳**）
 * 1. `agentLastSeenAt`：Agent 主机最后一次被 Agent 服务端看到的时间——现有契约里就有；
 * 2. 在线主机的 `lastSyncedAt`：主机列表那次请求**探测过**它，请求完成的时刻
 *    就是这次观测的时刻（它是真的，不是编出来的）；
 * 3. 其余情况（离线且非 Agent 主机）——**这个字段不存在**，返回 `null`。
 *
 * ## 拿不到时
 * 返回 `null`，由界面显示「状态未知」。
 * ⚠️ **绝不编造**：socket / tcp 主机在现有后端契约里没有「最后一次连上是什么时候」
 * 这个字段（只有 Agent 模式专属的 `AgentLastSeenAt`），硬造一个时间戳等于
 * 把「不知道」说成「知道」。
 */
export function resolveObservedAt(
  host: HostOverview,
  lastSyncedAt: string | null | undefined
): string | null {
  if (host.agentLastSeenAt) return host.agentLastSeenAt
  if (host.status === 'online') return lastSyncedAt ?? null

  return null
}
