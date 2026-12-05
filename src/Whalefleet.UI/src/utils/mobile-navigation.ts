import type { RouteLocationRaw } from 'vue-router'

export const mobileResourceRoutes = [
  'host-containers', 'host-composes', 'host-images', 'host-volumes', 'host-networks'
] as const

export function mobileResourceParent(name: unknown): string {
  switch (name) {
    case 'host-container-inspect':
    case 'host-container-logs':
    case 'host-container-terminal':
    case 'host-container-files':
      return 'host-containers'
    case 'host-compose-detail':
      return 'host-composes'
    case 'host-image-inspect':
      return 'host-images'
    case 'host-volume-files':
      return 'host-volumes'
    default:
      return ''
  }
}

export function mobileHostTarget(hostId: string, list: unknown): RouteLocationRaw {
  const name = mobileResourceRoutes.find((route) => route === list) ?? 'host-resources'
  return { name, params: { hostId } }
}

const hostKey = 'whalefleet:mobile-host'

export function readMobileHost(userId: string): string | undefined {
  try {
    const record = JSON.parse(sessionStorage.getItem(hostKey) ?? 'null')
    if (record?.userId === userId && typeof record.hostId === 'string') return record.hostId
  } catch {
    // Storage may be unavailable in private browsing.
  }
}

export function rememberMobileHost(userId?: string, hostId?: string): void {
  try {
    if (userId && hostId) {
      sessionStorage.setItem(hostKey, JSON.stringify({ userId, hostId }))
    } else if (!userId) {
      sessionStorage.removeItem(hostKey)
    }
  } catch {
    // Navigation still works when storage is unavailable.
  }
}

interface RecentContainer {
  hostId: string
  id: string
  name: string
}

const logsKey = 'whalefleet:mobile-recent-logs'

export function readRecentContainerLogs(userId?: string): RecentContainer[] {
  if (!userId) return []

  try {
    const record = JSON.parse(sessionStorage.getItem(logsKey) ?? 'null')
    if (record?.userId !== userId || !Array.isArray(record.entries)) return []
    return record.entries.filter((entry: RecentContainer | null) =>
      entry && typeof entry.hostId === 'string' && typeof entry.id === 'string' &&
      typeof entry.name === 'string'
    )
  } catch {
    return []
  }
}

export function updateRecentContainerLogs(userId: string, entry: RecentContainer, remove = false): void {
  const other = readRecentContainerLogs(userId).filter(
    (item) => item.hostId !== entry.hostId || item.id !== entry.id
  )
  const entries = remove ? other : [entry, ...other].slice(0, 20)

  try {
    sessionStorage.setItem(logsKey, JSON.stringify({ userId, entries }))
  } catch {
    // Logs can still be opened when storage is unavailable.
  }
}

export function clearMobileNavigation(): void {
  rememberMobileHost()
  try {
    sessionStorage.removeItem(logsKey)
  } catch {
    // Storage is unavailable.
  }
}

/* ==================================================================
 * 手机端的「资源」入口清单
 * ================================================================== */

/** 资源入口（手机端「资源」页的一张磁贴）。 */
export interface MobileResourceEntry {
  /** 路由名 */
  route: string
  /** 标题的 i18n key（显式登记，不在模板里拼） */
  titleKey: string
  /** Carbon 图标类名 */
  icon: string
}

/**
 * 资源入口清单（手机端「资源」页的磁贴顺序）。
 *
 * ⚠️ 与 `mobileResourceRoutes` 是**同一组路由的两个视角**，不是两份清单：
 * 那里是「集合」——判断当前停在哪个列表、详情页该回哪儿；
 * 这里是「有序清单」——磁贴按什么顺序摆给用户看。
 * 增删资源类型时两处都要动。
 *
 * ## 顺序为什么是这样
 *
 * 容器 → 镜像 → 卷 → 网络 → 编排，**不是按依赖排的**，是按日常动线排的：
 * 「这台机器上跑着什么」是绝大多数人进主机后的第一问，编排放最后——
 * 它是「按项目看」的另一条动线（从编排往下看容器 / 卷 / 网络），
 * 混在资源类别里会让人以为编排是另一种资源而不是另一种**视角**。
 */
export const mobileResourceEntries: readonly MobileResourceEntry[] = [
  { route: 'host-containers', titleKey: 'nav.containers', icon: 'i-carbon-cube' },
  { route: 'host-images', titleKey: 'nav.images', icon: 'i-carbon-archive' },
  { route: 'host-volumes', titleKey: 'nav.volumes', icon: 'i-carbon-data-volume' },
  { route: 'host-networks', titleKey: 'nav.networks', icon: 'i-carbon-network-3' },
  { route: 'host-composes', titleKey: 'nav.composes', icon: 'i-carbon-layers' }
]

/* ==================================================================
 * 「动态」区的子页
 * ================================================================== */

/** 「动态」区的一个子页。 */
export interface MobileActivityTab {
  /** 路由名 */
  route: string
  /** 标题的 i18n key（显式登记） */
  titleKey: string
  /** 需要的权限；不给 = 所有登录用户可见 */
  permission?: string
}

/**
 * 「动态」区的三个子页：通知中心 / 操作审计 / 最近容器日志。
 *
 * ⚠️ **审计在这一区而不是「管理」区**：审计是「我做了什么」的**读**，
 * 和通知（发生了什么）同属动态反馈；把它放进「管理」会让管理区变成
 * 一个既管配置又管日志的大杂烩。
 *
 * ⚠️ 审计按 `audit.read` 权限出现：内置 `auditor` 角色只带这一项，
 * 没有管理面三项——因此这里必须按**权限**过滤，不能按「是不是 admin」过滤。
 */
export const mobileActivityTabs: readonly MobileActivityTab[] = [
  { route: 'notifications', titleKey: 'nav.notifications' },
  { route: 'audit', titleKey: 'nav.audit', permission: 'audit.read' },
  { route: 'mobile-recent-logs', titleKey: 'mobile.recentLogs' }
]

/* ==================================================================
 * 自带手机页头的路由
 * ================================================================== */

/**
 * 这些路由上的页面**自己出手机页头**。
 *
 * ⚠️ 全局手机页头必须在这些路由上让位，否则页面上会出现**两个页头**：
 * 容器详情壳出「返回 + 容器名 + ⋯」，镜像详情出「返回 + 镜像名」，
 * 卷文件出「返回 + 卷名」——而全局页头出的是「返回 + 主机切换」。
 * 两个「返回」并排，用户分不清点哪个才是真的回去；
 * 两行标题也把首屏最值钱的位置吃掉一截。
 */
export const mobileSelfHeaderRoutes: readonly string[] = [
  'host-container-inspect',
  'host-container-logs',
  'host-container-terminal',
  'host-container-files',
  'host-image-inspect',
  'host-volume-files'
]

/** 当前路由是否自带手机页头（全局页头据此让位）。 */
export function isMobileSelfHeaderRoute(name: unknown): boolean {
  return typeof name === 'string' && mobileSelfHeaderRoutes.includes(name)
}
