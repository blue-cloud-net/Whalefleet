import { http, HttpResponse, delay } from 'msw'
import { ErrorCode, fail, httpStatusOf, ok } from '../envelope'
import { delayFor, type MockScenario } from '../scenarios'
import {
  canWriteContainers,
  containerPermissionsOf,
  usernameFromAuthorization
} from '../data/accounts'
import {
  MOCK_COMPOSE_ONE_OFF_IDS,
  MOCK_COMPOSE_PROJECT_BY_ID,
  MOCK_CONTAINER_DETAILS,
  MOCK_CONTAINER_DETAILS_BULK,
  MOCK_CONTAINER_LOGS,
  MOCK_CONTAINERS_BULK,
  MOCK_CONTAINERS_DEFAULT
} from '../data/containers'
import type {
  ContainerDetail,
  ContainerLogLine,
  ContainerPort,
  ContainerState,
  ContainerSummary,
  ContainerTerminalToken
} from '@/types/api'
import {
  countContainerFacets,
  countContainerProjects,
  isFailedContainer,
  isRunningClass
} from '@/utils/container-status'

/**
 * 绑定地址的排序等级（与后端 `ContainerService.IpRank` 逐条对齐）。
 *
 * 具体 IPv4 → IPv4 通配 → 具体 IPv6 → IPv6 通配 → 未指定。
 */
function ipRank(ip: string | null): number {
  const value = (ip ?? '').trim()

  if (value.length === 0) return 4
  if (value === '0.0.0.0') return 1
  if (value === '::') return 3

  return value.includes(':') ? 2 : 0
}

/**
 * 给端口数组排序。
 *
 * ⚠️ **mock 必须复刻后端的排序**：守护进程返回的端口顺序是随机的（Go 的 map 迭代），
 * 后端会显式排序保证「同一容器每次刷新端口行的顺序一致」。
 * mock 不排的话，前端在 mock 模式下看到的顺序是夹具里的原始顺序，
 * 那条「顺序稳定」的守卫在 mock 模式下就永远测不出来。
 */
function sortPorts(ports: ContainerPort[]): ContainerPort[] {
  return [...ports].sort((a, b) => {
    if (a.privatePort !== b.privatePort) return a.privatePort - b.privatePort
    if (a.type !== b.type) return a.type.localeCompare(b.type)

    const byPublic = (a.publicPort ?? Number.MAX_SAFE_INTEGER) - (b.publicPort ?? Number.MAX_SAFE_INTEGER)
    if (byPublic !== 0) return byPublic

    const byRank = ipRank(a.ip) - ipRank(b.ip)
    if (byRank !== 0) return byRank

    return (a.ip ?? '').localeCompare(b.ip ?? '')
  })
}

/**
 * 每次读取追加的新行数（模拟「容器一直在打日志」）。
 */
const LIVE_LOG_LINES = 3

/** 会话内累计追加的日志行数（每次请求递增，保证「每次内容不同」）。 */
let liveLogSeq = 0

/**
 * 把 mock 的整段日志拆成**结构化行**（0.5.0）。
 *
 * 与后端保持一致：Docker CLI 那种 `2026/10/12 22:04:11 正文` 的前缀
 * 在后端会被剥离成独立的 `timestamp` 字段，正文里不再重复。
 * mock 不这么做的话，前端的时间戳列会整列空白。
 *
 * ⚠️ **每次调用都要有新内容**：日志页要验的是「增量追加」这条路径，
 * 而静态夹具每次返回同一段，看起来就像日志不刷新了。
 * 因此追加若干行带**当前时刻**时间戳、序号单调递增的行——
 * 夹具原有的那些行保持不变，`tail` 截断的语义因此也不受影响。
 */
function mockLogLines(): ContainerLogLine[] {
  const base = MOCK_CONTAINER_LOGS.split('\n')
    .filter((text) => text.length > 0)
    .map((text, index) => {
      const match = /^(\d{4})\/(\d{2})\/(\d{2}) (\d{2}:\d{2}:\d{2}) (.*)$/.exec(text)

      if (!match) {
        return { seq: index + 1, timestamp: null, line: text }
      }

      const [, year, month, day, time, rest] = match

      return {
        seq: index + 1,
        timestamp: new Date(`${year}-${month}-${day}T${time}Z`).toISOString(),
        line: rest ?? ''
      }
    })

  liveLogSeq += LIVE_LOG_LINES
  const now = Date.now()
  const first = liveLogSeq - LIVE_LOG_LINES + 1

  const live: ContainerLogLine[] = Array.from({ length: LIVE_LOG_LINES }, (_, index) => ({
    seq: base.length + first + index,
    timestamp: new Date(now - (LIVE_LOG_LINES - index) * 1000).toISOString(),
    line: `heartbeat: 存活检查通过（第 ${first + index} 次）`
  }))

  return [...base, ...live]
}

/**
 * 本次会话里「创建出来」的容器。
 *
 * ⚠️ 必须有这个东西，否则 mock 的「创建 → 启动」链路是断的：
 * `create` 只能返回一个编造的 ID，而紧接着的 `start` 去查容器列表时找不到它，
 * 于是回 1401——界面表现成「刚创建就启动失败」，让人以为是前端的 bug。
 * 真实守护进程当然不是这样（创建出来的容器立刻就可操作），mock 必须同样有记忆。
 *
 * 只存在内存里，不持久化：刷新页面重置是合理的（Mock 本来就是一次性夹具）。
 */
const createdInSession = new Map<string, CreatedContainer>()

/**
 * 本次会话里被**删除**的夹具容器 id。
 *
 * 与镜像那边的 `removedInSession` 同构：`createdInSession.delete()` 只对会话新建的容器有效，
 * 而夹具容器是模块级常量，删掉它就意味着改了夹具本身（会让下一次走查看到不同的数据）。
 * 因此用「已删除集合」过滤，让列表与删除结果保持自洽——
 * 否则删完刷新它又回来了，界面上看起来像删除没生效。
 */
const removedInSession = new Set<string>()

/**
 * 本次会话里被**重命名**的容器：`原 id → 新名字`。
 *
 * ⚠️ 为什么用「覆盖表」而不是直接改夹具：夹具是模块级常量，
 * 改了它就意味着「跑一次走查后夹具变了」——下一轮看到的状态与初始态不一致，
 * 平行跑测试时还会互相污染（和 `applyStateChange` 同一个理由）。
 *
 * 对追加挂载（重建）同样适用：旧容器被让位改名成 `whalefleet-replaced-*`，
 * 而它的 **id 不变**——这正是「让位而不是删除」在 mock 里的可观察形态。
 */
const renamedInSession = new Map<string, string>()

/**
 * 本次会话里被**热更新**过的容器，只记录本次改了的字段。
 *
 * 未出现在这里的字段表示「没改过」，读取时回落到夹具原值——
 * 这正是后端「先 inspect 再按当前值回填」语义在 mock 里的对应物：
 * 不记的话 mock 会把「只改重启策略」表现成「内存上限也被清空了」，
 * 而真实后端不会那样。
 */
const updatedInSession = new Map<string, ContainerUpdateOverride>()

/**
 * 本次会话里被**改过状态**的容器：`容器 id → 新状态`。
 *
 * ⚠️ **为什么需要它**：夹具是模块级常量，刻意不改（改了就是「跑一次走查后夹具变了」）。
 * 但生命周期动作（暂停 / 继续 / 终止）**必须看得见结果**——
 * 不改的话，走查时点「暂停」会弹「已暂停」，而列表行仍然显示「运行中」，
 * 看起来就像前端没刷新。
 *
 * 因此与 `renamedInSession` / `updatedInSession` 同构：**不改夹具，只记覆盖**，
 * 读的时候叠加上去。会话新建的容器则直接改它们自己的详情（它们本来就是可变的）。
 */
const stateInSession = new Map<string, ContainerState>()

/** 热更新覆盖项：未列出的字段保持原值。 */
interface ContainerUpdateOverride {
  restartPolicy?: string
  /** `null` = 取消限制（后端把它投影成 null），与「没改」是两种不同的状态 */
  memoryLimitBytes?: number | null
  nanoCpus?: number | null
}

/** 本次会话新建的容器：详情 + 列表项需要的端口映射（`ContainerDetail` 里没有端口字段）。 */
interface CreatedContainer {
  detail: ContainerDetail
  ports: ContainerSummary['ports']
}

/** 授权 mock 复用容器真实会话态，授予统一保存完整 ID。 */
export function resolveMockContainerId(value: string): string | null {
  const candidates = [
    ...MOCK_CONTAINER_DETAILS,
    ...[...createdInSession.values()].map(item => item.detail)
  ].filter(item => !removedInSession.has(item.id))
  const matches = candidates.filter(item => item.id === value || item.id.startsWith(value) || currentName(item.id, item.name) === value)
  return matches.length === 1 ? matches[0]!.id : null
}

/** 清空会话内创建的容器（供测试隔离用）。 */
export function resetSessionContainers(): void {
  createdInSession.clear()
  removedInSession.clear()
  renamedInSession.clear()
  updatedInSession.clear()
  stateInSession.clear()
}

/** 取容器当前的名字（应用本会话的重命名覆盖）。 */
function currentName(containerId: string, fallback: string): string {
  return renamedInSession.get(containerId) ?? fallback
}

/**
 * 把本会话的重命名覆盖应用到列表项上。
 *
 * 只有名字可改：<see cref="ContainerSummary"/> 不含 hostConfig 字段，
 * 所以热更新的结果只能从详情看到（列表上本来也不显示内存 / CPU 限制）。
 *
 * ⚠️ **状态覆盖也在这里叠加**：生命周期动作（暂停 / 终止）改了夹具容器的状态后，
 * 列表必须显示新状态——否则界面会说「已暂停」而行里仍是「运行中」。
 */
function applyOverrides(item: ContainerSummary): ContainerSummary {
  const name = currentName(item.id, item.name)
  const state = stateInSession.get(item.id)

  if (name === item.name && !state) return item

  return {
    ...item,
    name,
    state: state?.status ?? item.state,
    status: state ? statusTextOfState(state, item.status) : item.status
  }
}

/**
 * 由状态覆盖推导列表项的人类可读状态文案。
 *
 * ⚠️ **必须是英文**：后端原样给守护进程的文案，前端不翻译——
 * 因此这里产出的措辞必须与夹具里的 `Up 2 hours` / `Exited (137) 1 hour ago` 同一套。
 *
 * - 暂停：Docker 本身就是 `Up 2 hours (Paused)`，因此在原文后缀上 `(Paused)`。
 * - 退出：Docker 报的是「**距退出**多久」，而不是「跑了多久」，
 *   因此用 `Less than a second ago` 而不是原来的运行时长。
 */
function statusTextOfState(state: ContainerState, original: string): string {
  if (state.status === 'paused') {
    return original.startsWith('Up ') ? `${original} (Paused)` : `Up Less than a second (Paused)`
  }

  if (state.status === 'exited') {
    return `Exited (${state.exitCode ?? 0}) Less than a second ago`
  }

  if (state.status === 'dead') {
    return `Dead (${state.exitCode ?? 137}) Less than a second ago`
  }

  if (state.status === 'created') return 'Created'

  return 'Up Less than a second'
}

/**
 * 把本会话的重命名与热更新覆盖应用到详情上。
 *
 * ⚠️ `update` 的回显语义靠这里成立：后端在更新前先 inspect、把未改字段按当前值回填，
 * 因此详情里的 `memoryLimitBytes` 是**更新后**的值，而不是 0。
 */
function applyDetailOverrides(detail: ContainerDetail): ContainerDetail {
  const name = currentName(detail.id, detail.name)
  const override = updatedInSession.get(detail.id)
  const state = stateInSession.get(detail.id)

  if (name === detail.name && !override && !state) return detail

  return {
    ...detail,
    name,
    state: state ?? detail.state,
    hostConfig: {
      ...detail.hostConfig,
      restartPolicy: override?.restartPolicy ?? detail.hostConfig.restartPolicy,
      memoryLimitBytes:
        override?.memoryLimitBytes === undefined
          ? detail.hostConfig.memoryLimitBytes
          : override.memoryLimitBytes,
      nanoCpus:
        override?.nanoCpus === undefined ? detail.hostConfig.nanoCpus : override.nanoCpus
    }
  }
}

/**
 * 从请求路径里取主机名。
 *
 * ⚠️ 与 `parse()` 不同：这里**不要求路径以动作结尾**，
 * 因此 `containers/files/list` 这类多段路径也能取到主机。
 */
function hostIdOf(request: Request): string {
  const match = new URL(request.url).pathname.match(/\/hosts\/([^/]+)\//)
  const raw = match?.[1]

  return raw === undefined ? '' : decodeURIComponent(raw)
}

/**
 * 当前请求的登录用户。
 *
 * 取不到（没有 Authorization 头）时返回 null —— 表示「这次请求没带身份」，
 * 此时按**默认（admin）**处理：mock 的契约测试就是这么发请求的，
 * 它们验的是端点语义而不是权限模型，不能因为少了个头就全变成 403。
 */
function currentUsername(request: Request): string | null {
  return usernameFromAuthorization(request.headers.get('Authorization'))
}

/**
 * 该主机上当前用户的容器有效权限。
 *
 * 后端口径：`ContainerPermissionChecker.GetPermissionsAsync` 只把
 * `container.read` / `container.write` 投影到资源上（管理员也只给这两项）。
 */
function containerPermissionsFor(request: Request, hostName: string): string[] {
  const username = currentUsername(request)

  if (username === null) return ['container.read', 'container.write']

  return containerPermissionsOf(username, hostName)
}

/**
 * 容器端点 mock（对应后端 0.0.9 已实现的八个端点）。
 *
 * ## 复刻了后端的哪些「容易被忽略的语义」
 * mock 的价值不在于「返回一份假数据」，而在于**让前端的分支能被走查到**。
 * 因此这里刻意复刻：
 *
 * 1. **`force` 与 1404**：不带 force 删除运行中的容器 → 409/1404。
 *    前端据此提示「先停止」。不模拟它，那段提示永远测不到。
 * 2. **`pageSize` 夹紧**：请求 5000 时回 100。前端若用请求值算「还有没有下一页」，
 *    就在这里露馅（真实后端同样会夹紧）。
 * 3. **`logs` 的 `tail` 越界**：> 10000 → 1000/400（不是静默截断）。
 * 4. **容器不存在**：→ 1401/404。
 * 5. **`create` 的 warnings**：创建成功同时回带提示。
 */
export function containerHandlers(scenario: () => MockScenario) {
  /** 路径形如 `/api/v1/hosts/{hostId}/containers/{action}`，取 hostId 与 action。 */
  function parse(request: Request): { hostId: string; action: string } {
    const match = new URL(request.url).pathname.match(/\/hosts\/([^/]+)\/containers\/([^/]+)$/)
    const hostId = match?.[1]
    const action = match?.[2]

    return {
      hostId: hostId === undefined ? '' : decodeURIComponent(hostId),
      action: action ?? ''
    }
  }

  /**
   * 写操作的权限门禁。
   *
   * 后端口径：`ContainerAuthorizationService.EnsureAsync` → 缺权限时抛
   * `1502`（`OperationForbidden`）→ HTTP 403，
   * 文案是「缺少「container.write」权限，请联系管理员开通。」
   *
   * ⚠️ `forbidden` 场景下**一律拒绝**（连 admin 也拒）：
   * 这样「权限不足」的界面分支可以被稳定复现，而不必先换一个只读账号。
   */
  function denyContainerWrite(request: Request, hostName: string): Response | null {
    if (scenario() !== 'forbidden') {
      const username = currentUsername(request)

      if (username === null || canWriteContainers(username, hostName)) return null
    }

    return HttpResponse.json(
      fail(ErrorCode.OperationForbidden, '缺少「container.write」权限，请联系管理员开通。'),
      { status: httpStatusOf(ErrorCode.OperationForbidden) }
    )
  }

  /** 当前场景下的容器列表（含本次会话新建的，已删除的除外）。 */
  function containersFor(current: MockScenario): ContainerSummary[] {
    if (current === 'empty') return []

    // `bulk` 场景换用 1000 行夹具；默认场景**不能**被它污染。
    const fixtures = current === 'bulk' ? MOCK_CONTAINERS_BULK : MOCK_CONTAINERS_DEFAULT

    return [
      ...fixtures.filter((item) => !removedInSession.has(item.id)),
      ...[...createdInSession.values()].map((item) => toSummary(item))
    ].map(applyOverrides)
  }

  /** 全部可查详情的容器（夹具 + 会话新建，已删除的除外）。 */
  function detailsFor(current: MockScenario): ContainerDetail[] {
    if (current === 'empty') return []

    const fixtures = current === 'bulk' ? MOCK_CONTAINER_DETAILS_BULK : MOCK_CONTAINER_DETAILS

    return [
      ...fixtures.filter((item) => !removedInSession.has(item.id)),
      ...[...createdInSession.values()].map((item) => item.detail)
    ].map(applyDetailOverrides)
  }

  /**
   * 按名字查容器（复制时要避让重名、重命名要判占用）。
   *
   * ⚠️ 必须比的是**当前**名字而不是夹具里的原名：让位改名之后旧容器的名字已经变了，
   * 用原名比会让「它现在叫什么」与「这个名字有没有被占」对不上。
   */
  function findByName(current: MockScenario, name: string): ContainerSummary | undefined {
    return containersFor(current).find((item) => item.name === name)
  }

  /**
   * 在 `-copy` / `-copy-2` / `-copy-3` … 里找一个没被占用的名字。
   *
   * ⚠️ 必须避让而不是直接失败：复制最常见的用法就是「连点两次」，
   * 第二次拿到 409 会让人以为系统有问题。
   */
  function freeName(current: MockScenario, baseName: string): string {
    if (!findByName(current, baseName)) return baseName

    for (let attempt = 2; attempt <= 10; attempt += 1) {
      const candidate = `${baseName}-${attempt}`
      if (!findByName(current, candidate)) return candidate
    }

    return `${baseName}-${Date.now()}`
  }

  /** 取容器的端口映射（详情里没有端口字段，复制 / 重建都要带上它）。 */
  function portsOf(current: MockScenario, containerId: string): ContainerSummary['ports'] {
    return containersFor(current).find((item) => item.id === containerId)?.ports ?? []
  }

  /** 标记删除：会话新建的从会话态移除，夹具的进已删除集合（两种来源都要真的从列表里消失）。 */
  function markRemoved(containerId: string): void {
    createdInSession.delete(containerId)
    removedInSession.add(containerId)
    renamedInSession.delete(containerId)
    updatedInSession.delete(containerId)
  }

  async function readBody(request: Request): Promise<Record<string, unknown>> {
    try {
      return (await request.json()) as Record<string, unknown>
    } catch {
      return {}
    }
  }

  return [
    // 容器占用聚合（0.19.0 容器使用状态页）。
    //
    // ⚠️ **mock 必须复刻后端那些「容易被忽略」的语义**，否则前端分支测不到：
    // ① 采样覆盖率不足（只采样一部分 ⇒ truncated / sampledCount < runningCount）；
    // ② 首帧未到（sampleTimestamp = null ⇒ 界面显示「采集中」）；
    // ③ 首帧的网络速率为 null（需要前后两帧）；
    // ④ 内存未设限时上限是 **0** 而不是 null；
    // ⑤ CPU% 的首帧本身就是 0（缺前帧）。
    http.post('*/api/v1/hosts/:hostId/containers/usage', async ({ request }) => {
      await delay(delayFor(scenario()))

      if (scenario() === 'error') {
        return HttpResponse.json(fail(ErrorCode.InternalError), {
          status: httpStatusOf(ErrorCode.InternalError)
        })
      }

      // ⚠️ **请求体是可选的**：不带请求体（老调用方）与带请求体（新调用方）都要能走通。
      const body = await readBody(request)
      const search = String(body.search ?? '').trim().toLowerCase()
      const label = String(body.label ?? '').trim()
      const historyIds = Array.isArray(body.historyContainerIds)
        ? (body.historyContainerIds as unknown[]).filter(
            (item): item is string => typeof item === 'string'
          )
        : []

      // 采样范围 = 可见运行中全集（**不受筛选影响**）——与后端一致。
      const running = containersFor(scenario()).filter((item) => isRunningClass(item.state))

      // 标签只在详情里有（列表项不带标签），与后端从守护进程列表项读标签的口径对应。
      const labelsById = new Map(
        detailsFor(scenario()).map((detail) => [detail.id, detail.config.labels ?? {}])
      )

      const matched = running.filter((item) => {
        if (search) {
          const hit =
            item.name.toLowerCase().includes(search) ||
            item.image.toLowerCase().includes(search) ||
            item.id.toLowerCase().includes(search)

          if (!hit) return false
        }

        if (label) {
          const parts = label.split('=', 2)
          const key = parts[0] ?? ''
          const value = parts[1]
          const actual = key ? labelsById.get(item.id)?.[key] : undefined

          if (actual === undefined) return false
          if (value !== undefined && actual !== value) return false
        }

        return true
      })

      const matchedIds = new Set(matched.map((item) => item.id))

      // 采样也是从**全集**里取前 3 个（覆盖率不足的场景），返回的才是「匹配 ∩ 采样」。
      const sampledUniverse = running.slice(0, 3)
      const sampled = sampledUniverse.filter((item) => matchedIds.has(item.id))
      const now = new Date().toISOString()

      const containers = sampled.map((item, index) => ({
        containerId: item.id,
        containerName: item.name,
        image: item.image,
        state: item.state,
        // 首帧的 CPU% 本身就是 0（缺前帧）⇒ 0 不代表「没有占用」
        cpuPercent: index === 1 ? 0 : 12.5 * (index + 1),
        memoryUsage: 268435456,
        // 守护进程未设限时上限是 0，不是 null
        memoryLimit: index === 2 ? 0 : 536870912,
        // 网络速率需要前后两帧 ⇒ 首帧为 null
        networkRxBytesPerSecond: index === 0 ? null : 1024,
        networkTxBytesPerSecond: index === 0 ? null : 512,
        // 磁盘速率同样需要前后两帧 ⇒ 首帧为 null
        diskReadBytesPerSecond: index === 0 ? null : 2048,
        diskWriteBytesPerSecond: index === 0 ? null : 4096,
        // 首帧未到 ⇒ 界面显示「采集中」
        sampleTimestamp: index === 1 ? null : now
      }))

      // 短历史：**只给当前结果里的容器**，且复刻「缺样断线」——
      // 第二个采样点故意缺一个时刻，趋势图上就会出现断线。
      // ⚠️ **「全部容器」与「点名」两种请求都要复刻**：服务端对两者都只给「当前结果里」的容器。
      const historyTargets =
        body.historyAllContainers === true
          ? containers.map((item) => item.containerId)
          : historyIds

      const history = historyTargets
        .filter((id) => containers.some((item) => item.containerId === id))
        // 上限与后端 `Usage:MaxHistoryContainers` 的默认值一致
        .slice(0, 100)
        .map((id) => {
          const base = Date.now() - 40_000

          return {
            containerId: id,
            samples: [
              {
                timestamp: new Date(base).toISOString(),
                cpuPercent: 8,
                memoryUsage: 268435456,
                memoryLimit: 536870912,
                networkRxBytesPerSecond: 1024,
                networkTxBytesPerSecond: 512,
                diskReadBytesPerSecond: 2048,
                diskWriteBytesPerSecond: 4096
              },
              {
                timestamp: new Date(base + 10_000).toISOString(),
                cpuPercent: 12.5,
                memoryUsage: 268435456,
                memoryLimit: 536870912,
                networkRxBytesPerSecond: 2048,
                networkTxBytesPerSecond: 512,
                diskReadBytesPerSecond: 4096,
                diskWriteBytesPerSecond: 2048
              },
              {
                // ⚠️ **缺一个采样点**：趋势图据此断线
                timestamp: new Date(base + 30_000).toISOString(),
                cpuPercent: 18,
                memoryUsage: 268435456,
                memoryLimit: 536870912,
                networkRxBytesPerSecond: null,
                networkTxBytesPerSecond: null,
                diskReadBytesPerSecond: null,
                diskWriteBytesPerSecond: null
              }
            ]
          }
        })

      return HttpResponse.json(ok({
        containers,
        sampledCount: sampledUniverse.length,
        runningCount: running.length,
        // 匹配数：命中筛选的可见运行中容器数
        matchedRunningCount: matched.length,
        // ⚠️ 截断只表示「被每主机采样上限（100）挤掉了」；
        // 这里「只采样 3 个」是**覆盖率不足**（sampledCount < runningCount），不是截断——
        // 与后端 ContainerUsageAggregator 的口径保持一致，否则界面会误报「已达上限」。
        truncated: running.length > 100,
        // mock 的历史不会超过上限 ⇒ 不会截断
        historyTruncated: false,
        history
      }))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/list', async ({ request }) => {
      await delay(delayFor(scenario()))

      if (scenario() === 'error') {
        return HttpResponse.json(fail(ErrorCode.InternalError), {
          status: httpStatusOf(ErrorCode.InternalError)
        })
      }

      const body = await readBody(request)
      let pageIndex = Math.max(Number(body.pageIndex ?? 0) || 0, 0)
      let pageSize = Math.min(Math.max(Number(body.pageSize ?? 20) || 20, 1), 100)

      // ⚠️ **顺序与后端 ContainerService 一致**：项目范围 → 搜索 → 状态。
      //
      // 状态筛选放在**最后**，因为分面计数要统计「项目 + 搜索」之后、状态之前的集合——
      // 否则界面上的四个数字会随当前选中的那一档塌掉（点一下「运行中」，
      // 另外三个数字全变成 0，筛选条就失去了对照的意义）。
      const state = String(body.state ?? '').trim().toLowerCase()
      const all = body.all !== false

      const runningStates = ['running', 'paused', 'restarting']

      // ⚠️ **按 compose 项目过滤**（与后端 ContainerService 同口径）：
      // 只留属于该项目的容器，并剔除一次性容器（`docker compose run` 产生的）。
      //
      // 顺序与后端一致：项目过滤在**搜索之前**，
      // 而一次性容器的剔除在**分页之前**——否则 total 与实际命中数对不上。
      const project = String(body.project ?? '').trim()

      const scoped =
        project.length === 0
          ? containersFor(scenario())
          : containersFor(scenario()).filter(
              (item) =>
                MOCK_COMPOSE_PROJECT_BY_ID[item.id] === project &&
                !MOCK_COMPOSE_ONE_OFF_IDS.has(item.id)
            )

      // ⚠️ 搜索发生在**分页之前**（后端 Filter 在 Sort 之前）：
      // 匹配名称 / 镜像 / ID，不匹配启动命令。
      const search = String(body.search ?? '').trim().toLowerCase()

      const label = String(body.label ?? '').trim()
      const separator = label.indexOf('=')

      // ⚠️ 标签必须从**当前场景**的详情里取：批量容器自带标签，
      // 沿用全局 `MOCK_CONTAINER_DETAILS` 会让它们在按标签过滤时全部消失
      // （症状是「1000 行一加标签筛选就只剩 54 行」）。用 Map 而不是 `find`：
      // 1000 行 × 1000 次线性查找会退化成百万级比较。
      const labelsById = new Map(
        detailsFor(scenario()).map((detail) => [detail.id, detail.config.labels])
      )

      const labeled = label
        ? scoped.filter((item) => {
            const labels = labelsById.get(item.id)
            const key = separator === -1 ? label : label.slice(0, separator)
            const value = key === 'com.docker.compose.project'
              ? MOCK_COMPOSE_PROJECT_BY_ID[item.id]
              : labels?.[key]
            return value !== undefined && (separator === -1 || value === label.slice(separator + 1))
          })
        : scoped

      const searched =
        search.length === 0
          ? labeled
          : labeled.filter(
              (item) =>
                item.name.toLowerCase().includes(search) ||
                item.image.toLowerCase().includes(search) ||
                item.id.toLowerCase().includes(search)
            )

      // 分面计数：在状态筛选**之前**统计（与后端 CountFacets 同口径）。
      // 按项目计数同源——分组视图的组摘要要用它，分页在服务端时只有后端给得出跨页真实的数。
      const counts = {
        ...countContainerFacets(searched),
        byProject: countContainerProjects(searched)
      }

      // 状态筛选：四档**互斥**（全部 / 运行中 / 已停止 / 失败）。
      // `all: false` 是旧契约，等价 `state: running`。
      const filtered = searched.filter((item) => {
        const running = runningStates.includes(item.state)

        if (state === 'running') return running
        if (state === 'stopped') return !running && !isFailedContainer(item.state)
        if (state === 'failed') return isFailedContainer(item.state)
        if (state === 'all') return true

        return all || running
      })

      // ⚠️ 排序必须在**分页之前**，否则 total 不变而每页内容错位——
      // 这正是后端 Sort() 的位置，前端排序之所以正确全靠这一点。
      // 规则与后端 ContainerService.Sort 逐条对齐（同值用 id 兜底、未知字段回落 created）。
      const sortBy = String(body.sortBy ?? '').trim()
      const descending = String(body.sortDir ?? '').trim().toLowerCase() !== 'asc'

      let ordered = filtered
      if (sortBy.length > 0) {
        const pick = (item: ContainerSummary): string => {
          switch (sortBy) {
            case 'name':
              return item.name
            case 'image':
              return item.image
            case 'state':
              return item.state
            default:
              return item.created
          }
        }

        // ⚠️ **排的是 `filtered` 而不是 `searched`**：后端 `ContainerService.ListAsync`
        // 的顺序是「项目范围 → 搜索 → 状态 → 排序 → 分页」，
        // 排的是**状态筛选之后**的集合。排 `searched` 会让状态筛选在排序时失效——
        // 症状是「选了『失败』又点了表头排序，列表里又出现运行中的容器」。
        ordered = [...filtered].sort((a, b) => {
          const result = pick(a).localeCompare(pick(b))
          if (result !== 0) return descending ? -result : result
          return a.id.localeCompare(b.id)
        })
      }

      if (body.unpaged === true) {
        pageIndex = 0
        pageSize = ordered.length
      }

      // ⚠️ 主机作用域权限**不在登录用户的全局权限集里**，
      // 它只能由服务端按「当前用户 + 当前主机」算出来再投影到每一行。
      // 整页只算一次：列表可能上千行，逐行算会把权限查询放大成千倍。
      const effectivePermissions = containerPermissionsFor(request, hostIdOf(request))

      return HttpResponse.json(
        ok({
          items: ordered
            .slice(pageIndex * pageSize, (pageIndex + 1) * pageSize)
            .map((item) => ({
              ...item,
              ports: sortPorts(item.ports),
              effectivePermissions: [...effectivePermissions]
            })),
          total: ordered.length,
          pageIndex,
          // 回显**夹紧后**的值：前端必须用它而不是请求里的值。
          pageSize,
          // 分面计数：界面状态筛选条上那四个数字。
          counts
        })
      )
    }),

    http.post('*/api/v1/hosts/:hostId/containers/inspect-raw', async ({ request }) => {
      await delay(delayFor(scenario()))
      const body = await readBody(request)
      const id = String(body.containerId ?? '').trim().replace(/^\//, '')
      if (!/^[a-zA-Z0-9][a-zA-Z0-9_.-]*$/.test(id)) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const detail = detailsFor(scenario()).find((item) => item.id.startsWith(id) || item.name === id)
      if (!detail) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      const exposedPorts = Object.fromEntries(detail.ports.map((port) => [
        `${port.privatePort}/${port.type}`, {}
      ]))
      if (detail.image.startsWith('mysql:')) exposedPorts['33060/tcp'] = {}
      return new HttpResponse(JSON.stringify({
        Id: detail.id,
        Name: `/${detail.name}`,
        Created: detail.created,
        Image: detail.imageId ?? null,
        State: {
          Status: detail.state.status,
          Running: detail.state.running,
          ExitCode: detail.state.exitCode ?? 0
        },
        Config: {
          Image: detail.image,
          Env: detail.config.env,
          Cmd: detail.config.cmd,
          Entrypoint: detail.config.entrypoint,
          ExposedPorts: exposedPorts,
          Labels: detail.config.labels
        },
        HostConfig: { NetworkMode: detail.hostConfig.networkMode },
        Mounts: detail.mounts.map((mount) => ({
          Type: mount.type, Source: mount.source, Destination: mount.destination, RW: mount.readWrite
        })),
        NetworkSettings: {
          Networks: Object.fromEntries(detail.networks.map((network) => [
            network.name, { IPAddress: network.ipAddress, Gateway: network.gateway }
          ]))
        }
      }, null, 2), {
        headers: { 'Content-Type': 'application/json', 'Cache-Control': 'no-store' }
      })
    }),

    http.post('*/api/v1/hosts/:hostId/containers/inspect', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const id = String(body.containerId ?? '')
      const detail = detailsFor(scenario()).find((item) => item.id === id)

      if (!detail) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      return HttpResponse.json(
        ok({
          ...detail,
          effectivePermissions: containerPermissionsFor(request, hostIdOf(request))
        })
      )
    }),

    /**
     * 批量健康查询（0.6.0）。
     *
     * 复刻两条易忽略的语义：
     * 1. **查不到的容器直接缺席**（多半是被删掉了），不让整批失败；
     * 2. `healthStatus` 未配置健康检查是 `none` 而不是 null。
     */
    http.post('*/api/v1/hosts/:hostId/containers/health', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const ids = Array.isArray(body.containerIds) ? body.containerIds.map(String) : []

      if (ids.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const details = detailsFor(scenario())
      const items = ids
        .map((id) => details.find((item) => item.id === id))
        .filter((item): item is ContainerDetail => item !== undefined)
        .map((detail) => ({
          containerId: detail.id,
          name: detail.name,
          healthStatus: detail.state.healthStatus,
          restartCount: detail.state.restartCount,
          // 运行中的退出码恒为 null（后端的运行中固定 0 会被读成「正常退出」）
          exitCode: detail.state.exitCode,
          oomKilled: detail.state.oomKilled,
          running: detail.state.running
        }))

      return HttpResponse.json(ok({ items }))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/logs', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const tail = body.tail === undefined ? null : Number(body.tail)

      // 与后端一致：tail 越界是报错而不是静默截断。
      if (tail !== null && (!Number.isInteger(tail) || tail < 0 || tail > 10000)) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 0.5.0 起日志是**结构化行**（不再是一整段 content）。
      const all = mockLogLines()
      const limited = tail === null ? all : all.slice(Math.max(0, all.length - tail))

      return HttpResponse.json(
        ok({
          containerId: String(body.containerId ?? ''),
          lines: limited,
          // 拿满了就认为「可能还有更早的」——与后端判据一致。
          truncated: tail !== null && limited.length >= tail
        })
      )
    }),

    http.post('*/api/v1/hosts/:hostId/containers/logs/download', async () => {
      await delay(delayFor(scenario()))

      const text = mockLogLines()
        .map((item) => item.line)
        .join('\n')

      return new HttpResponse(text, {
        status: 200,
        headers: {
          'Content-Type': 'text/plain; charset=utf-8',
          'Content-Disposition': `attachment; filename="container.log"; filename*=UTF-8''container.log`
        }
      })
    }),

    /**
     * 申请终端令牌（0.8.0）。
     *
     * 后端口径（`ContainersController.CreateTerminalTokenAsync`）：
     * 容器不存在 → `1401`；容器**没在运行** → `1404`；缺 `container.write` → `1502`。
     * 令牌是一次性的短时票据，因此这里只给形状，不做真正的会话校验。
     */
    http.post('*/api/v1/hosts/:hostId/containers/terminal-token', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()

      if (containerId.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const detail = detailsFor(scenario()).find(
        (item) => item.id === containerId || item.name === containerId
      )

      if (!detail) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // 终端要求容器**正在运行**：exec 需要活着的进程，
      // 暂停中的容器虽然 Running 仍为 true，exec 却会挂在启动那一刻。
      if (detail.state.status !== 'running') {
        return HttpResponse.json(
          fail(ErrorCode.DockerResourceConflict, '容器未在运行，无法打开终端'),
          { status: httpStatusOf(ErrorCode.DockerResourceConflict) }
        )
      }

      const token: ContainerTerminalToken = {
        terminalToken: `terminal.mock.${detail.id}.${Date.now().toString(36)}`,
        expiresAt: new Date(Date.now() + 300_000).toISOString()
      }

      return HttpResponse.json(ok(token))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/create', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const image = String(body.image ?? '')

      if (image.trim().length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 镜像不在本地 → 1401（复刻后端：守护进程返回 404 时翻译成「资源不存在」）。
      if (image.startsWith('missing')) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // 记住这个容器：否则接下来的 `start` / `inspect` 会因找不到它而回 1401，
      // 界面表现成「刚创建就启动失败」，而真实守护进程并非如此。
      const containerId = `e5f6a7b8c9d0e1f2a3b4c5d6e7f8a9b0c1d2e3f4a5b6c7d8e9f0a1b2c3d4e5f6${createdInSession.size}`

      createdInSession.set(containerId, createFixture(containerId, body))
      return HttpResponse.json(
        ok({
          containerId,
          // 真实守护进程会在这里给提示（例如「端口未映射」）。
          // 前端必须把它当「提示」而不是「失败」渲染。
          warnings: body.ports ? [] : ['该容器没有端口映射，无法从宿主机访问']
        })
      )
    }),

    ...(['start', 'stop', 'restart'] as const).map((action) =>
      http.post(`*/api/v1/hosts/:hostId/containers/${action}`, async ({ request }) => {
        await delay(delayFor(scenario()))

        const { hostId } = parse(request)
        const body = await readBody(request)

        const denied = denyContainerWrite(request, hostId)
        if (denied) return denied
        const containerId = String(body.containerId ?? '')

        if (containerId.trim().length === 0) {
          return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
            status: httpStatusOf(ErrorCode.ValidationFailed)
          })
        }

        // 未知容器 → 1401；这三个端点都是**幂等**的，因此不需要模拟 304。
        if (!containersFor(scenario()).some((item) => item.id === containerId)) {
          return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
            status: httpStatusOf(ErrorCode.DockerResourceNotFound)
          })
        }

        // stop 的 waitSeconds 越界 → 1000（与后端一致：0–300）。
        if (action === 'stop' && body.waitSeconds != null) {
          const wait = Number(body.waitSeconds)
          if (!Number.isInteger(wait) || wait < 0 || wait > 300) {
            return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
              status: httpStatusOf(ErrorCode.ValidationFailed)
            })
          }
        }

        void hostId

        // 会话新建的容器要真的跟着变状态：否则界面会显示「启动成功」但行里仍是「已创建」，
        // 走查时看起来像前端没刷新，而真相是 mock 没记事。
        applyStateChange(containerId, action)

        return HttpResponse.json(ok(null))
      })
    ),

    http.post('*/api/v1/hosts/:hostId/containers/kill', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '')
      const signal = body.signal == null ? null : String(body.signal)

      if (containerId.trim().length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 信号含空白 → 1000（与后端一致）；空白串本身按「未指定」处理。
      if (signal !== null && /\s/.test(signal.trim()) && signal.trim().length > 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const container = containersFor(scenario()).find((item) => item.id === containerId)

      if (!container) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // ⚠️ 容器未运行时守护进程回 409 → 1404。
      // 前端要靠它提示「先启动容器」，因此 mock 必须能产生这个分支。
      if (!isRunningState(container.state)) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceConflict), {
          status: httpStatusOf(ErrorCode.DockerResourceConflict)
        })
      }

      applyStateChange(containerId, 'kill')

      return HttpResponse.json(ok(null))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/pause', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '')

      if (containerId.trim().length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const container = containersFor(scenario()).find((item) => item.id === containerId)

      if (!container) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      if (!isRunningState(container.state)) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceConflict), {
          status: httpStatusOf(ErrorCode.DockerResourceConflict)
        })
      }

      // 已暂停时后端按幂等处理（200），因此 mock 也不能报 409。
      applyStateChange(containerId, 'pause')

      return HttpResponse.json(ok(null))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/resume', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '')

      if (containerId.trim().length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const container = containersFor(scenario()).find((item) => item.id === containerId)

      if (!container) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      if (!isRunningState(container.state)) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceConflict), {
          status: httpStatusOf(ErrorCode.DockerResourceConflict)
        })
      }

      applyStateChange(containerId, 'resume')

      return HttpResponse.json(ok(null))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/remove', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '')
      const force = body.force === true
      const container = containersFor(scenario()).find((item) => item.id === containerId)

      if (!container) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // ⚠️ 这一条最容易漏：不带 force 删运行中的容器，守护进程返回 409。
      // 前端要靠它提示「先停止容器」，因此 mock 必须能产生这个分支。
      if (container.state === 'running' && !force) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceConflict), {
          status: httpStatusOf(ErrorCode.DockerResourceConflict)
        })
      }

      // 删除成功则从列表移除：否则删完再点「刷新」它又回来了。
      markRemoved(containerId)

      return HttpResponse.json(ok(null))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/rename', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()
      const name = String(body.name ?? '').trim()
      const current = scenario()

      if (containerId.length === 0 || name.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 名称规则与创建/复制一致（后端 RequireContainerName）。
      // ⚠️ 这条必须复刻：非法名称在真机上返回 1000，而「名字随便填」的前端
      // 在 mock 下永远走不到那个分支。
      if (!CONTAINER_NAME_PATTERN.test(name)) {
        return HttpResponse.json(
          fail(ErrorCode.ValidationFailed, '容器名只能包含字母、数字与 _ . -，且必须以字母或数字开头'),
          { status: httpStatusOf(ErrorCode.ValidationFailed) }
        )
      }

      const container = containersFor(current).find((item) => item.id === containerId)

      if (!container) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // 名字已被占用 → 1404/409（不是 1000）：改一下就能成功，属「换个名字」而不是「参数错了」
      if (findByName(current, name)) {
        return HttpResponse.json(
          fail(ErrorCode.DockerResourceConflict, `容器名「${name}」已被占用`),
          { status: httpStatusOf(ErrorCode.DockerResourceConflict) }
        )
      }

      renamedInSession.set(containerId, name)

      return HttpResponse.json(ok({ containerId, name }))
    }),

    http.post('*/api/v1/hosts/:hostId/containers/update', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()

      if (containerId.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const restartPolicy = body.restartPolicy
      const memoryLimitBytes = body.memoryLimitBytes
      const nanoCpus = body.nanoCpus

      // 全省略等于什么都不改 → 1000（真机也返回 1000）。
      // 不模拟它的话，「三个字段都没填就点保存」在 mock 下会显示成功。
      if (
        restartPolicy === undefined &&
        memoryLimitBytes === undefined &&
        nanoCpus === undefined
      ) {
        return HttpResponse.json(
          fail(
            ErrorCode.ValidationFailed,
            'restartPolicy / memoryLimitBytes / nanoCpus 至少要给一个（全省略等同于什么都不改）'
          ),
          { status: httpStatusOf(ErrorCode.ValidationFailed) }
        )
      }

      const valid = validateUpdate({ restartPolicy, memoryLimitBytes, nanoCpus })

      if (valid !== null) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed, valid), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const detail = detailsFor(scenario()).find((item) => item.id === containerId)

      if (!detail) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      const current = updatedInSession.get(containerId) ?? {}

      updatedInSession.set(containerId, {
        restartPolicy: (restartPolicy as string) ?? current.restartPolicy,
        // ⚠️ 只有**显式传了 0** 才写 null（取消限制）；没传就保持原值。
        // 这正是后端「先 inspect 再按当前值回填」的语义在 mock 里的对应物。
        memoryLimitBytes:
          memoryLimitBytes === undefined
            ? current.memoryLimitBytes
            : memoryLimitBytes === 0
              ? null
              : (memoryLimitBytes as number),
        nanoCpus:
          nanoCpus === undefined
            ? current.nanoCpus
            : nanoCpus === 0
              ? null
              : (nanoCpus as number)
      })

      // 回带**更新后实际生效**的值（未传的字段保持当前值），与后端一致
      const applied = applyDetailOverrides(detail)

      return HttpResponse.json(
        ok({
          containerId,
          restartPolicy: applied.hostConfig.restartPolicy,
          memoryLimitBytes: applied.hostConfig.memoryLimitBytes,
          nanoCpus: applied.hostConfig.nanoCpus
        })
      )
    }),

    http.post('*/api/v1/hosts/:hostId/containers/duplicate', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const current = scenario()
      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()

      const source = detailsFor(current).find((item) => item.id === containerId)

      if (!source) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      const requested = String(body.name ?? '').trim()
      const baseName = requested.length > 0 ? requested : `${source.name}-copy`

      if (!CONTAINER_NAME_PATTERN.test(baseName)) {
        return HttpResponse.json(
          fail(ErrorCode.ValidationFailed, '容器名只能包含字母、数字与 _ . -，且必须以字母或数字开头'),
          { status: httpStatusOf(ErrorCode.ValidationFailed) }
        )
      }

      // 连点两次必须都能成功：默认名被占用时自动递增 -2 / -3
      const name = freeName(current, baseName)
      const copyId = `d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7a8b9c0d1e2f3${createdInSession.size}`

      createdInSession.set(copyId, {
        detail: { ...structuredClone(source), id: copyId, name },
        ports: portsOf(current, containerId)
      })

      if (body.start === true) {
        applyStateChange(copyId, 'start')
      }

      // ⚠️ recreated=false：复制是「多了一个容器」，**原容器毫发无损**。
      // 前端据此把提示写成「已复制」，而不是「已替换」。
      return HttpResponse.json(
        ok({ containerId: copyId, name, replacedContainerId: null, running: body.start === true, warnings: [], recreated: false })
      )
    }),

    http.post('*/api/v1/hosts/:hostId/containers/add-volumes', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const current = scenario()
      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()
      const volumes = Array.isArray(body.volumes) ? body.volumes : []

      if (containerId.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 空列表意味着「重建了容器却什么也没加」——一次没有任何收益的重建
      if (volumes.length === 0) {
        return HttpResponse.json(
          fail(ErrorCode.ValidationFailed, 'volumes 不能为空（要追加的挂载不能为空列表）'),
          { status: httpStatusOf(ErrorCode.ValidationFailed) }
        )
      }

      const source = detailsFor(current).find((item) => item.id === containerId)

      if (!source) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      const added: Array<{ source: string; destination: string; readOnly?: boolean }> = []

      for (const item of volumes) {
        const entry = item as { source?: unknown; destination?: unknown; readOnly?: unknown }
        const from = String(entry.source ?? '').trim()
        const to = String(entry.destination ?? '').trim()

        if (from.length === 0 || to.length === 0) {
          return HttpResponse.json(
            fail(ErrorCode.ValidationFailed, 'volumes[].source 与 volumes[].destination 都不能为空'),
            { status: httpStatusOf(ErrorCode.ValidationFailed) }
          )
        }

        // 同一目标路径挂两次 → 1000。这种请求几乎总是配置错了（后端同样提前拒掉），
        // 而它的表现是「重建失败」，界面上看不出是哪里重了。
        if (source.mounts.some((mount) => mount.destination === to)) {
          return HttpResponse.json(
            fail(
              ErrorCode.ValidationFailed,
              `容器 ${source.name} 已经挂载了 ${to}；追加挂载不允许重复同一目标路径（要替换请先删掉原挂载）`
            ),
            { status: httpStatusOf(ErrorCode.ValidationFailed) }
          )
        }

        added.push({ source: from, destination: to, readOnly: entry.readOnly === true })
      }

      // ===== 重建：旧容器让位（改名保留）→ 新容器用原名建出来 =====
      // ⚠️ 顺序不能反：先让位才能用回原名，反过来会撞「名字被占用」。
      // 让位名带旧 ID 的前 12 位 —— 连续重建同一容器时，用户要能分辨「哪一代被换掉了」。
      const parkedName = `whalefleet-replaced-${containerId.slice(0, 12)}`

      renamedInSession.set(containerId, parkedName)

      const newId = `f0e1d2c3b4a5968778695a4b3c2d1e0f9a8b7c6d5e4f3a2b1c0d9e8f7a6b5c4d3e2f1${createdInSession.size}`

      createdInSession.set(newId, {
        detail: {
          ...structuredClone(source),
          id: newId,
          name: source.name,
          mounts: [
            ...source.mounts,
            ...added.map((volume) => ({
              type: 'bind',
              source: volume.source,
              destination: volume.destination,
              readWrite: volume.readOnly !== true
            }))
          ]
        },
        ports: portsOf(current, containerId)
      })

      // start 省略时**沿用原容器的运行状态**——不擅自启动一个本来没运行的容器
      const start = typeof body.start === 'boolean' ? body.start : source.state.running

      if (start) {
        applyStateChange(newId, 'start')
      }

      // recreated=true 且 replacedContainerId 指向旧容器：
      // 界面上那个「来历不明的容器」就是它，必须显式提示用户可以删。
      return HttpResponse.json(
        ok({ containerId: newId, name: source.name, replacedContainerId: containerId, running: start, warnings: [], recreated: true })
      )
    }),

    http.post('*/api/v1/hosts/:hostId/containers/recreate', async ({ request }) => {
      await delay(delayFor(scenario()))

      const denied = denyContainerWrite(request, hostIdOf(request))
      if (denied) return denied

      const current = scenario()
      const body = await readBody(request)
      const containerId = String(body.containerId ?? '').trim()

      if (containerId.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      const source = detailsFor(current).find((item) => item.id === containerId)

      if (!source) {
        return HttpResponse.json(fail(ErrorCode.DockerResourceNotFound), {
          status: httpStatusOf(ErrorCode.DockerResourceNotFound)
        })
      }

      // ⚠️ `config` 是**只覆盖出现的字段**的语义：没给的字段沿用原容器。
      // 因此这里只在请求里出现的字段上覆盖，其余原样带过去——
      // 整份替换会让界面上没展示的字段（能力集等）静默消失。
      const config = (body.config ?? null) as Record<string, unknown> | null
      const detail = structuredClone(source)

      if (config) {
        if (typeof config.image === 'string' && config.image.length > 0) {
          detail.config.image = config.image
          detail.image = config.image
        }
        if (Array.isArray(config.cmd)) detail.config.cmd = config.cmd as string[]
        if (Array.isArray(config.entrypoint)) detail.config.entrypoint = config.entrypoint as string[]
        if (Array.isArray(config.env)) detail.config.env = config.env as string[]
        if (typeof config.restartPolicy === 'string') {
          detail.hostConfig.restartPolicy = config.restartPolicy
        }
        if (typeof config.autoRemove === 'boolean') {
          detail.hostConfig.autoRemove = config.autoRemove
        }
        if (typeof config.hostname === 'string') detail.config.hostname = config.hostname
        if (typeof config.workingDir === 'string') detail.config.workingDir = config.workingDir
        if (typeof config.user === 'string') detail.config.user = config.user
        if (typeof config.tty === 'boolean') detail.config.tty = config.tty
        if (Array.isArray(config.volumes)) {
          detail.mounts = (config.volumes as Array<{ source?: string; destination?: string; readOnly?: boolean }>)
            .filter((volume) => !!volume.source && !!volume.destination)
            .map((volume) => ({
              type: 'bind',
              source: volume.source as string,
              destination: volume.destination as string,
              readWrite: volume.readOnly !== true
            }))
        }
      }

      // ===== 重建：旧容器让位（改名保留）→ 新容器用原名建出来 =====
      const parkedName = `whalefleet-replaced-${containerId.slice(0, 12)}`

      renamedInSession.set(containerId, parkedName)

      const newId = `e0f1a2b3c4d5e6f7a8b9c0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c8d9e0f1${createdInSession.size}`

      createdInSession.set(newId, {
        detail: { ...detail, id: newId, name: source.name },
        ports: portsOf(current, containerId)
      })

      // start 省略时**沿用原容器的运行状态**——不擅自启动一个本来没运行的容器
      const start = typeof body.start === 'boolean' ? body.start : source.state.running

      if (start) {
        applyStateChange(newId, 'start')
      }

      return HttpResponse.json(
        ok({ containerId: newId, name: source.name, replacedContainerId: containerId, running: start, warnings: [], recreated: true })
      )
    })
  ]
}

/** 容器名是否合法（与后端 `RequireContainerName` 同规则）。 */
const CONTAINER_NAME_PATTERN = /^[a-zA-Z0-9][a-zA-Z0-9_.-]*$/

/** 重启策略的合法取值（与后端 `BuildRestartPolicy` 一致）。 */
const RESTART_POLICIES = new Set(['no', 'always', 'on-failure', 'unless-stopped'])

/** 内存下限：6 MiB（守护进程硬性下限，实测 6291455 被拒）。 */
const MIN_MEMORY_LIMIT_BYTES = 6 * 1024 * 1024

/** CPU 配额上限：1024 核 × 10⁹。 */
const MAX_NANO_CPUS = 1024 * 1_000_000_000

/**
 * 校验热更新请求体，返回**具体**的失败原因（`null` 表示通过）。
 *
 * ⚠️ 三条最容易漏的规则都在这里，各对应一个真机上「返回成功但没生效」或「报错指错地方」：
 * 1. `0` 被拒——Docker 的 update 对 0 是「返回成功但不变」；
 * 2. 内存下限 6 MiB——低于它守护进程在创建时就回 400；
 * 3. CPU 上限——「把毫核当十亿分之一核」传 2e9 是常见错值。
 */
function validateUpdate(body: {
  restartPolicy?: unknown
  memoryLimitBytes?: unknown
  nanoCpus?: unknown
}): string | null {
  if (body.restartPolicy !== undefined) {
    const policy = String(body.restartPolicy)

    if (!RESTART_POLICIES.has(policy)) {
      return `restartPolicy「${policy}」非法，只能是 no / always / on-failure / unless-stopped`
    }
  }

  if (body.memoryLimitBytes !== undefined) {
    const memory = Number(body.memoryLimitBytes)

    if (!Number.isInteger(memory) || memory < 0) {
      return 'memoryLimitBytes 必须是非负整数'
    }

    if (memory === 0) {
      return 'memoryLimitBytes 不能为 0：Docker 的热更新把 0 当作「未指定」（会返回成功但不生效）。要取消内存上限必须重建容器'
    }

    if (memory < MIN_MEMORY_LIMIT_BYTES) {
      return `memoryLimitBytes 至少为 ${MIN_MEMORY_LIMIT_BYTES} 字节（6 MiB，Docker 守护进程的硬性下限），当前 ${memory}`
    }
  }

  if (body.nanoCpus !== undefined) {
    const cpus = Number(body.nanoCpus)

    if (!Number.isInteger(cpus) || cpus < 0) {
      return 'nanoCpus 必须是非负整数'
    }

    if (cpus === 0) {
      return 'nanoCpus 不能为 0：Docker 的热更新把 0 当作「未指定」（会返回成功但不生效）。要取消 CPU 限制必须重建容器'
    }

    if (cpus > MAX_NANO_CPUS) {
      return `nanoCpus 最多 ${MAX_NANO_CPUS}（1024 核 × 10⁹），当前 ${cpus}`
    }
  }

  return null
}

/**
 * 容器是否处于「运行类」状态（运行中 / 已暂停 / 重启中）。
 *
 * ⚠️ 与后端的 `ContainerService.ResolveStateFilter` 同口径：
 * 已暂停的容器在 Docker 语义里**仍在运行**，因此它算「运行类」。
 */
function isRunningState(state: string): boolean {
  return ['running', 'paused', 'restarting'].includes(state)
}

/**
 * 把状态变更应用到容器上。
 *
 * ⚠️ **两条路径**：
 * - 会话新建的容器 → 直接改它自己的详情（它本来就是可变的）；
 * - 夹具容器 → 记进 `stateInSession` 覆盖表（夹具是模块级常量，不能改）。
 *
 * 两者对外表现一致：列表与详情都会显示新状态。
 * 不做这个区分的话，「暂停夹具容器」会**没有任何可见效果**——
 * 界面弹了「已暂停」，行里却仍是「运行中」。
 */
function applyStateChange(
  containerId: string,
  action: 'start' | 'stop' | 'restart' | 'pause' | 'resume' | 'kill'
): void {
  const created = createdInSession.get(containerId)
  const current =
    created?.detail.state ??
    stateInSession.get(containerId) ??
    MOCK_CONTAINER_DETAILS.find((item) => item.id === containerId)?.state

  if (!current) return

  const next: ContainerState = { ...current }

  if (action === 'stop' || action === 'kill') {
    next.status = 'exited'
    next.running = false
    next.paused = false
    next.finishedAt = new Date().toISOString()
    // 优雅停止成功，Mock 固定给 0（真实场景可能是 137，那取决于进程是否响应 SIGTERM）。
    // ⚠️ **kill 不给 0**：SIGKILL 的退出码是 137，而给 0 会被读成「已正常退出」。
    next.exitCode = action === 'kill' ? 137 : 0
  } else if (action === 'pause') {
    // ⚠️ **暂停的容器仍在运行**（Docker 语义如此），因此 `running` 保持 true。
    next.status = 'paused'
    next.paused = true
  } else if (action === 'resume') {
    next.status = 'running'
    next.paused = false
  } else {
    next.status = 'running'
    next.running = true
    next.paused = false
    next.startedAt = next.startedAt ?? new Date().toISOString()
    next.finishedAt = null
    next.exitCode = null
  }

  if (created) {
    created.detail.state = next
    return
  }

  stateInSession.set(containerId, next)
}

/**
 * 由创建请求造出一个「已创建但未启动」的容器详情。
 *
 * 状态必须是 `created` 而**不是** `running`——「创建不自动启动」是后端的明确语义
 * （见 api-spec 的变更端点说明）。mock 若在这里返回 running，界面会立刻显示成运行中，
 * 用户点「启动」时反而看到「已启动」的空操作，把真实语义掩盖掉。
 */
function createFixture(id: string, body: Record<string, unknown>): CreatedContainer {
  const cmd = Array.isArray(body.cmd) ? (body.cmd as string[]) : []

  // 端口映射要一并推出来：新建的容器如果永远显示「无端口」，
  // 用户会以为端口映射没生效（而它其实生效了）。
  const ports: ContainerSummary['ports'] = Array.isArray(body.ports)
    ? (
        body.ports as Array<{ containerPort: number; hostPort?: number; type?: string; hostIp?: string }>
      ).map((port) => ({
        privatePort: port.containerPort,
        publicPort: port.hostPort ?? null,
        type: port.type ?? 'tcp',
        ip: port.hostIp ?? null
      }))
    : []

  const detail: ContainerDetail = {
  effectivePermissions: ['container.read', 'container.write'],
    id,
    name: String(body.name ?? 'generated-name'),
    created: new Date().toISOString(),
    image: String(body.image ?? ''),
    state: {
      status: 'created',
      running: false,
      paused: false,
      restarting: false,
      startedAt: null,
      finishedAt: null,
      exitCode: null,
      oomKilled: false,
      restartCount: 0,
      healthStatus: 'none'
    },
    config: {
      image: String(body.image ?? ''),
      cmd,
      entrypoint: Array.isArray(body.entrypoint) ? (body.entrypoint as string[]) : [],
      env: Array.isArray(body.env) ? (body.env as string[]) : [],
      labels: (body.labels as Record<string, string>) ?? {},
      workingDir: String(body.workingDir ?? ''),
      hostname: String(body.hostname ?? id.slice(0, 12)),
      user: '',
      tty: body.tty === true
    },
    hostConfig: {
      restartPolicy: String(body.restartPolicy ?? 'no'),
      autoRemove: body.autoRemove === true,
      networkMode: String(body.network ?? 'bridge'),
      privileged: false,
      memoryLimitBytes: null,
      nanoCpus: null
    },
    mounts: Array.isArray(body.volumes)
      ? (body.volumes as Array<{ source: string; destination: string; readOnly?: boolean }>).map(
          (volume) => ({
            type: 'bind',
            source: volume.source,
            destination: volume.destination,
            readWrite: volume.readOnly !== true
          })
        )
      : [],
    networks: [],
    // 端口与列表项同源：详情也要给出端口，否则「编辑并重建」预填不到端口编辑器。
    ports
  }

  return { detail, ports }
}

/**
 * 由详情派生列表项，端口由创建请求里的映射推出。
 *
 * 端口必须一起推出来：新建的容器如果永远显示「无端口」，用户会以为端口映射没生效。
 */
function toSummary(item: CreatedContainer): ContainerSummary {
  const { detail, ports } = item

  return {
    effectivePermissions: detail.effectivePermissions,
    id: detail.id,
    name: detail.name,
    image: detail.image,
    imageId: `sha256:${detail.id.slice(0, 32)}`,
    command: detail.config.cmd.join(' '),
    created: detail.created,
    state: detail.state.status,
    status: detail.state.running ? 'Up 0 seconds' : 'Created',
    ports,
    // 与后端同口径：服务名与项目名都从 compose 标签里取，没有就是 null
    composeService: detail.config.labels['com.docker.compose.service'] ?? null,
    composeProject: detail.config.labels['com.docker.compose.project'] ?? null,
    // 新建的容器还没退出过 → 没有退出码
    exitCode: null
  }
}
