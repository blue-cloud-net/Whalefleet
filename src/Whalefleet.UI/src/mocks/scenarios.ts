import {
  MOCK_HOST_COUNTS,
  MOCK_HOST_COUNTS_BULK,
  MOCK_HOSTS_ALL_OFFLINE,
  MOCK_HOSTS_DEFAULT,
  MOCK_HOSTS_WITH_AGENT,
  MOCK_HOSTS_WITH_COUNTS,
  MOCK_HOSTS_WITH_DISABLED,
  MOCK_HOSTS_WITH_OFFLINE_SNAPSHOT
} from './data/hosts'
import type { HostCounts, HostOverview } from '@/types/api'

/**
 * mock 场景。
 *
 * 目的是让「后端还没实现」这件事**可测试**：缺失态、离线态、空态、错误态、
 * 加载态都能在无后端的情况下稳定复现，而不是靠删数据/断网去凑。
 *
 * 切换优先级：`?mock=` query > `VITE_MOCK_SCENARIO` 环境变量 > `default`。
 * query 优先是因为它能直接分享链接与截图，不需要重启 dev server
 * （Vite 只在启动时读 `.env*`）。
 */
export type MockScenario =
  | 'default'
  | 'empty'
  | 'all-offline'
  | 'counts'
  | 'slow'
  | 'error'
  | 'unauthorized'
  | 'disabled'
  | 'agent'
  | 'bulk'
  | 'scoped'
  // ===== 0.20.0 移动端基线（B1 失败场景 / C1 复现数据）=====
  | 'forbidden'
  | 'partial'
  | 'compose-fail'
  | 'notify'
  | 'long-paths'
  | 'offline-snapshot'

export const MOCK_SCENARIOS: MockScenario[] = [
  'default',
  'empty',
  'all-offline',
  'counts',
  'slow',
  'error',
  'unauthorized',
  'disabled',
  'agent',
  'bulk',
  'scoped',
  'forbidden',
  'partial',
  'compose-fail',
  'notify',
  'long-paths',
  'offline-snapshot'
]

/** 场景 → 中文说明，渲染在 MOCK 角标的 tooltip 里。 */
export const MOCK_SCENARIO_LABELS: Record<MockScenario, string> = {
  default: '默认：3 台主机，其中 staging-01 离线且无 version/counts',
  empty: '空态：零主机（走 EmptyState + CTA）',
  'all-offline': '全离线：验证离线提示条',
  counts: '带计数：验证 4 个资源磁贴的「有值」形态',
  slow: '慢响应：延迟 3s（验证骨架屏）',
  error: '错误态：主机列表返回 9999 / 500',
  unauthorized: '未授权：access token 过期 → 刷新失败（验证 1101 → 1102 链路）',
  disabled: '停用主机：验证后端 1302「主机已停用」分支',
  agent: 'Agent 主机：验证宿主机性能页脚与趋势（正常采样 / 单点采样 / 断采 / 平台本地采集）',
  bulk: '长列表：1000 个容器（验证「全部」模式、虚拟窗口与滚动）',
  scoped: '授权收窄：只可见 local 与 prod-01，staging-01 不可见（深链回退总览）',
  forbidden: '操作拒绝：写操作一律 1502/403（验证「权限不足」的提示与禁用态）',
  partial: '批量部分成功：批量删除必定部分失败（failures 非空、succeeded < requested）',
  'compose-fail': '编排任务失败：apply / update 的任务终态为 failed（1901）',
  notify: '通知递增：每次请求新增一条通知（验证「新通知」链路）',
  'long-paths': '超长路径：文件浏览返回超长目录与文件路径（路径格滑动 / 渐隐）',
  'offline-snapshot': '离线快照：带「最后观测时间」的离线主机（Agent 模式）'
}

const DEFAULT_SCENARIO: MockScenario = 'default'

/** 传入值是否是一个合法场景名（供 mock 开关判定复用，避免两处各写一份白名单）。 */
export function isScenario(value: string | null | undefined): value is MockScenario {
  return !!value && (MOCK_SCENARIOS as string[]).includes(value)
}

/**
 * 解析当前场景。
 *
 * query（`?mock=<场景>`）优先于环境变量（`VITE_MOCK_SCENARIO`），再回退 `default`。
 * 非法值**静默回退**而非抛错——输错一个字符不该让整个应用起不来。
 *
 * 注意：只要 query 带了一个**合法场景名**，它同时隐含「开启 mock」，
 * 这层判定在 `switch.ts` 的 `isMockRuntimeEnabled`。
 */
export function resolveScenario(search: string, env?: string): MockScenario {
  const fromQuery = new URLSearchParams(search).get('mock')
  if (isScenario(fromQuery)) return fromQuery
  if (isScenario(env)) return env
  return DEFAULT_SCENARIO
}

/** 场景 → 主机列表。`error` / `unauthorized` 仍返回基础数据（供 /me 等其他端点使用）。 */
export function hostsFor(scenario: MockScenario): HostOverview[] {
  switch (scenario) {
    case 'empty':
      return []
    case 'all-offline':
      return MOCK_HOSTS_ALL_OFFLINE
    case 'counts':
    case 'slow':
      return MOCK_HOSTS_WITH_COUNTS
    case 'disabled':
      return MOCK_HOSTS_WITH_DISABLED
    case 'agent':
      return MOCK_HOSTS_WITH_AGENT
    case 'bulk':
      return MOCK_HOSTS_DEFAULT
    case 'offline-snapshot':
      return MOCK_HOSTS_WITH_OFFLINE_SNAPSHOT
    case 'scoped':
      // 「不可见主机」：staging-01 不在授权列表里。
      //
      // ⚠️ 刻意**只**收窄 `hostsFor`：前端路由守卫在 `host.ensureLoaded()` 之后
      // 会把不在列表里的 hostId 判为未知主机并回退总览（`router/index.ts`），
      // 所以深链 `/hosts/staging-01/containers` 已经会被正确拦下。
      // 主机作用域的**资源**端点（容器 / 镜像 / 卷 / 网络 / 编排）仍会返回数据——
      // mock 没有服务端中间件，这一点记在 A1 基线文档的已知缺口里。
      return MOCK_HOSTS_DEFAULT.filter((host) => host.id !== 'staging-01')
    default:
      return MOCK_HOSTS_DEFAULT
  }
}

/**
 * 场景 → 概览端点的主机计数。
 *
 * 默认场景刻意**不带计数**（`MOCK_HOSTS_DEFAULT` 的 `counts` 缺失，磁贴显示「—」），
 * 走的是「数据缺失」那条路径；`bulk` 必须换一份，否则概览说 54、列表说 1000。
 */
export function hostCountsFor(scenario: MockScenario): Record<string, HostCounts> {
  return scenario === 'bulk' ? MOCK_HOST_COUNTS_BULK : MOCK_HOST_COUNTS
}

/** `slow` 场景的响应延迟（毫秒）；其余场景立即返回。 */
export function delayFor(scenario: MockScenario): number {
  return scenario === 'slow' ? 3000 : 0
}