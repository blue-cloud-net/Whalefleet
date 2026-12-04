import { http, HttpResponse, delay } from 'msw'
import { ErrorCode, fail, httpStatusOf, ok } from '../envelope'
import { delayFor, hostCountsFor, hostsFor, type MockScenario } from '../scenarios'
import { MOCK_HOST_GROUPS, MOCK_HOST_COUNTS, MOCK_HOST_TAGS } from '../data/hosts'
import { buildEmptyMetricsView, buildMockMetricsView } from '../data/host-metrics'
import { MOCK_CONTAINERS_DEFAULT } from '../data/containers'
import { MOCK_IMAGES_DEFAULT } from '../data/images'
import { MOCK_VOLUMES_DEFAULT } from '../data/resources'
import type { AdminHostSummary, HostDiskUsage, HostGroup, HostOverview, HostTag } from '@/types/api'

/**
 * 列表投影：与后端 `HostQueryService.ListVisibleAsync` 一致。
 *
 * **不含 `version` / `counts` / `daemon`**——它们要每台主机额外调守护进程，
 * 由 `POST /hosts/{hostId}/overview` 按需取。mock 若在列表里带上，
 * 就会出现「mock 里一屏齐全、接上真后端四类计数全是 —」的假验收。
 *
 * ⚠️ **标签在列表里是要给的**：它是过滤条件，而过滤在服务端做；
 * 列表不带标签，界面就没法在行上显示「这台主机凭什么被筛出来」。
 */
function listProjection(host: HostOverview): HostOverview {
  const { version: _version, counts: _counts, daemon: _daemon, ...rest } = host
  return rest
}

/**
 * 复刻后端的服务端过滤（`HostQueryService.ListVisibleAsync`）。
 *
 * ⚠️ **`groupId` 的三种形态必须区分**：缺失 / `null` = 不过滤，空串 = 只看未分组。
 * 这是 JSON 分不清「没给」与「给了 null」的直接后果，也是界面最容易写错的一处。
 * ⚠️ **标签是「任一命中」**：勾两个标签是并集，而不是交集。
 */
function applyFilter(hosts: HostOverview[], filter: Record<string, unknown>): HostOverview[] {
  let result = hosts

  if (typeof filter.groupId === 'string') {
    result =
      filter.groupId === ''
        ? result.filter((host) => !host.groupId)
        : result.filter((host) => host.groupId === filter.groupId)
  }

  if (Array.isArray(filter.tagIds) && filter.tagIds.length > 0) {
    const wanted = new Set(filter.tagIds.map(String))
    result = result.filter((host) => (host.tags ?? []).some((tag) => wanted.has(tag.id)))
  }

  if (typeof filter.status === 'string' && filter.status !== '') {
    result = result.filter((host) => host.status === filter.status)
  }

  if (typeof filter.search === 'string' && filter.search.trim() !== '') {
    const query = filter.search.trim().toLowerCase()

    result = result.filter(
      (host) =>
        host.name.toLowerCase().includes(query) || host.endpoint.toLowerCase().includes(query)
    )
  }

  return result
}

/**
 * 主机相关端点 mock。
 *
 * 覆盖四类端点：
 *  1. `POST /api/v1/hosts/list`              —— **当前用户可见**的主机（非 admin 也要能用）
 *  2. `POST /api/v1/admin/hosts/list`        —— 主机管理页专用（admin）
 *  3. `POST /api/v1/hosts/{hostId}/overview` —— 聚合 `version` / `counts`（较重，单独一个）
 *  4. `POST /api/v1/host-groups/*` 与 `admin/host-groups/*` —— 分组读与写（0.0.13）
 *
 * 为什么列表与聚合要分开：列表会对每台主机做**轻量 ping** 取连通状态（便宜），
 * 而 `version` / `counts` 需要完整调用 Docker API（贵）。若都塞进列表，
 * 主机一多就会明显变慢甚至超时。分开后总览页一个请求就能画出行与状态。
 *
 * 复刻后端 `CurrentHostMiddleware` / `HostGroupService` 的关键分支：
 *  - 主机不存在 → `1300` / 404；`enabled = false` → `1302` / 400
 *  - 分组名重复 → `1304` / 400；分组不存在 → `1305` / 404
 *  - 「测试连通性」连不上是 **200 + data=false**，不是错误响应
 *  - **删除分组不删主机**：组内主机回到未分组
 */

/** 运行中的容器数（磁盘用量的 `activeCount` 用；与容器列表夹具同一口径）。 */
const CONTAINER_RUNNING_COUNT = MOCK_CONTAINERS_DEFAULT.filter(
  (container) => container.state === 'running'
).length

/** 从请求路径里取 hostId（路径形如 `/api/v1/hosts/{hostId}/overview`）。 */
function hostIdFrom(request: Request): string {
  const m = new URL(request.url).pathname.match(/\/hosts\/([^/]+)\/overview$/)
  return m ? decodeURIComponent(m[1] ?? '') : ''
}

/** 从路径里取某个动作前的段（`/hosts/{hostId}/group`、`/host-groups/{groupId}/delete` 共用）。 */
function segmentBefore(request: Request, action: string): string {
  // ⚠️ 结尾不能多写一个 `/`：那会让模式要求「路径结束后还有一个斜杠」，永远匹配不上
  const m = new URL(request.url).pathname.match(new RegExp(`/([^/]+)/${action}$`))

  return m ? decodeURIComponent(m[1] ?? '') : ''
}

/**
 * 会话内新建的主机（管理端点返回**另一种形状**：`id` 是主键、状态是 `reachable`）。
 *
 * 与容器 / 镜像同一个理由：`create` 只返回结果的话，紧接着的列表看不到它，
 * 界面表现成「创建成功但列表里没有」。
 */
const createdHosts: AdminHostSummary[] = []
const removedHosts = new Set<string>()
const mockAgentHosts = new Map<string, AdminHostSummary>()
const agentCandidates = new Map<string, 'edge' | 'direct'>()

/** 会话内新建的分组。 */
const createdGroups: HostGroup[] = []
const removedGroups = new Set<string>()

/** 会话内的分组改名 / 改描述结果（分组主键 → 覆盖后的分组）。 */
const updatedGroups = new Map<string, HostGroup>()

/** 会话内的主机归属调整（主机名 → 分组主键 | null）。 */
const groupAssignments = new Map<string, string | null>()

/** 会话内新建的标签。 */
const createdTags: HostTag[] = []
const removedTags = new Set<string>()
const updatedTags = new Map<string, HostTag>()

/** 会话内的标签挂载（主机名 → 标签主键集合）；初始值从主机夹具的 `tags` 来。 */
const tagAssignments = new Map<string, Set<string>>()

/** 清空会话内的主机与分组改动（供测试隔离用）。 */
export function resetSessionHosts(): void {
  createdHosts.length = 0
  removedHosts.clear()
  mockAgentHosts.clear()
  agentCandidates.clear()
  createdGroups.length = 0
  removedGroups.clear()
  updatedGroups.clear()
  groupAssignments.clear()
  createdTags.length = 0
  removedTags.clear()
  updatedTags.clear()
  tagAssignments.clear()
}

export function hostHandlers(scenario: () => MockScenario) {
  /** 取当前场景下的主机，并按 id 查出单台。 */
  const findHost = (id: string) => hostsFor(scenario()).find((h) => h.id === id)

  /** 全量标签（叠加会话内的增删改）。 */
  const tags = (): HostTag[] =>
    [...MOCK_HOST_TAGS, ...createdTags]
      .filter((tag) => !removedTags.has(tag.id))
      .map((tag) => updatedTags.get(tag.id) ?? tag)

  /** 某台主机身上的标签主键（未改过则用夹具自带的那份）。 */
  const tagIdsOf = (host: HostOverview): string[] => {
    const assigned = tagAssignments.get(host.id)
    if (assigned) return [...assigned]

    return (host.tags ?? []).map((tag) => tag.id)
  }

  /** 把标签主键解析成对外引用（名称 / 颜色快照）。 */
  const resolveTags = (host: HostOverview) =>
    tagIdsOf(host)
      .map((id) => tags().find((tag) => tag.id === id))
      .filter((tag): tag is HostTag => tag !== undefined)
      .map((tag) => ({ id: tag.id, name: tag.name, color: tag.color }))

  /** 可见主机列表（叠加会话内的归属调整与标签）。 */
  const visibleHosts = (): HostOverview[] =>
    [
      ...hostsFor(scenario()).filter((host) => !mockAgentHosts.has(host.name)),
      ...[...mockAgentHosts.values()].filter((host) => !removedHosts.has(host.id)).map((host): HostOverview => ({
        ...host, id: host.name, groupId: host.groupId ?? undefined,
        status: host.reachable === null ? 'unknown' : host.reachable ? 'online' : 'offline'
      }))
    ].map((host) => {
      const withGroup = groupAssignments.has(host.id)
        ? { ...host, groupId: groupAssignments.get(host.id) ?? undefined }
        : host

      return { ...withGroup, tags: resolveTags(host) }
    })

  /** 主机列表（两个列表端点共用）。 */
  const listResponse = async ({ request }: { request: Request }) => {
    await delay(delayFor(scenario()))

    // error 场景：列表整体失败，用于验证页面的错误态 + 重试
    if (scenario() === 'error') {
      return HttpResponse.json(fail(ErrorCode.InternalError), {
        status: httpStatusOf(ErrorCode.InternalError)
      })
    }

    const filter = await readBody(request)

    return HttpResponse.json(ok(applyFilter(visibleHosts(), filter).map(listProjection)))
  }

  /** 管理端点的主机（主键 id + reachable，形状与展示列表不同）。 */
  const adminHosts = (): AdminHostSummary[] =>
    [
      ...visibleHosts().filter((host) => !mockAgentHosts.has(host.name)).map((host) => ({
        id: `00000000-0000-0000-0000-00000000000${
          host.id === 'local' ? 1 : host.id === 'prod-01' ? 2 : 3
        }`,
        name: host.name,
        type: host.type,
        endpoint: host.endpoint,
        enabled: host.enabled,
        // 未探测用 null 表示：把它当 false 会让界面显示成「离线」，把没测当成故障
        reachable: host.status === undefined ? null : host.status === 'online',
        authKind: host.type === 'tcp' ? ('basic' as const) : ('none' as const),
        groupId: host.groupId ?? null
      })),
      ...createdHosts.filter((host) => !mockAgentHosts.has(host.name)),
      ...mockAgentHosts.values()
    ].filter((host) => !removedHosts.has(host.id))

  /** 全部分组（叠加会话内的增删改）。 */
  const groups = (): HostGroup[] =>
    [...MOCK_HOST_GROUPS, ...createdGroups]
      .filter((group) => !removedGroups.has(group.id))
      .map((group) => updatedGroups.get(group.id) ?? group)

  /** 分组列表的 `hostCount` 按当前主机归属实时算：否则界面上的「N 台」会与主机列表互相矛盾。 */
  const groupsWithCounts = (): HostGroup[] => {
    const hosts = visibleHosts()

    return groups().map((group) => ({
      ...group,
      hostCount: hosts.filter((host) => host.groupId === group.id).length
    }))
  }

  /** 内置分组的改动要与夹具隔离（夹具是模块级常量，原地改会污染后续用例）。 */
  const storeGroupUpdate = (group: HostGroup): void => {
    const createdIndex = createdGroups.findIndex((item) => item.id === group.id)

    if (createdIndex >= 0) createdGroups[createdIndex] = group
    else updatedGroups.set(group.id, group)
  }

  async function readBody(request: Request): Promise<Record<string, unknown>> {
    try {
      return (await request.json()) as Record<string, unknown>
    } catch {
      return {}
    }
  }

  const groupListResponse = async () => {
    await delay(delayFor(scenario()))

    if (scenario() === 'error') {
      return HttpResponse.json(fail(ErrorCode.InternalError), {
        status: httpStatusOf(ErrorCode.InternalError)
      })
    }

    return HttpResponse.json(ok(groupsWithCounts()))
  }

  /** 标签列表（`hostCount` 按当前挂载实时算，与分组同一套口径）。 */
  const tagsWithCounts = (): HostTag[] => {
    const hosts = visibleHosts()

    return tags().map((tag) => ({
      ...tag,
      hostCount: hosts.filter((host) => tagIdsOf(host).includes(tag.id)).length
    }))
  }

  const tagListResponse = async () => {
    await delay(delayFor(scenario()))

    if (scenario() === 'error') {
      return HttpResponse.json(fail(ErrorCode.InternalError), {
        status: httpStatusOf(ErrorCode.InternalError)
      })
    }

    return HttpResponse.json(ok(tagsWithCounts()))
  }

  /**
   * 批量打标 / 清标（幂等）。
   *
   * 复刻后端的两个关键分支：主机不存在 → `1300`；标签不存在 → `1306`。
   * 幂等体现在「重复打同一个标签不报错」——界面允许「全选 + 批量打标」这种必然包含重复项的操作。
   */
  const applyTagChange = async (request: Request, action: 'assign' | 'revoke') => {
    const body = await readBody(request)
    const hostNames = Array.isArray(body.hostIds) ? body.hostIds.map(String) : []
    const tagIds = Array.isArray(body.tagIds) ? body.tagIds.map(String) : []

    if (hostNames.length === 0 || tagIds.length === 0) {
      return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
        status: httpStatusOf(ErrorCode.ValidationFailed)
      })
    }

    const known = new Set(tags().map((tag) => tag.id))

    if (tagIds.some((id) => !known.has(id))) {
      return HttpResponse.json(fail(ErrorCode.HostTagNotFound), {
        status: httpStatusOf(ErrorCode.HostTagNotFound)
      })
    }

    for (const hostName of hostNames) {
      const host = visibleHosts().find((item) => item.id === hostName)

      if (host === undefined) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      const next = new Set(tagIdsOf(host))

      for (const tagId of tagIds) {
        if (action === 'assign') next.add(tagId)
        else next.delete(tagId)
      }

      tagAssignments.set(hostName, next)
    }

    return HttpResponse.json(ok(null))
  }

  return [
    // ===== 当前用户可见主机（总览页 / 侧栏 HostSelector 都用它）=====
    http.post('*/api/v1/hosts/list', listResponse),

    // ===== 单台主机的聚合信息（version / counts）=====
    http.post('*/api/v1/hosts/:hostId/overview', async ({ request }) => {
      await delay(delayFor(scenario()))

      const hostId = hostIdFrom(request)
      const host = findHost(hostId)

      // 主机不存在 → 1300/404（与 CurrentHostMiddleware 一致）
      if (!host) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      // 主机已停用 → 1302/400（与 IDockerHostAccessor 校验一致）
      if (!host.enabled) {
        return HttpResponse.json(fail(ErrorCode.HostDisabled), {
          status: httpStatusOf(ErrorCode.HostDisabled)
        })
      }

      // 离线主机：连不上就没有 version / counts / daemon，与真实行为一致
      if (host.status === 'offline') {
        return HttpResponse.json(
          ok({ ...host, version: undefined, counts: undefined, daemon: undefined })
        )
      }

      // 在线主机：计数与守护进程信息只在概览端点下发（后端是实时问守护进程），列表永远不给
      return HttpResponse.json(
        ok({
          ...host,
          tags: resolveTags(host),
          counts: host.counts ?? hostCountsFor(scenario())[host.id],
          daemon: host.daemon
        })
      )
    }),

    // ===== 宿主机指标（主机性能展示改造 · 第一阶段）=====
    // ⚠️ 路径结尾**不能多写一个 `/`**：那会让模式要求「路径结束后还有一个斜杠」，永远匹配不上。
    http.post('*/api/v1/hosts/:hostId/metrics', async ({ params }) => {
      await delay(delayFor(scenario()))

      const hostId = decodeURIComponent(String(params.hostId))
      const host = findHost(hostId)

      // 主机不存在 → 1300/404（与 CurrentHostMiddleware 一致）
      if (!host) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      // 主机已停用 → 1302/400
      if (!host.enabled) {
        return HttpResponse.json(fail(ErrorCode.HostDisabled), {
          status: httpStatusOf(ErrorCode.HostDisabled)
        })
      }

      // 错误场景 → 9999/500：验证「更新失败 · 保留已有读数 + 重试入口」
      if (scenario() === 'error') {
        return HttpResponse.json(fail(ErrorCode.InternalError), {
          status: httpStatusOf(ErrorCode.InternalError)
        })
      }

      // ⚠️ **Agent 主机与本地 Socket 主机才有宿主机采样**（0.19.0）。
      //
      // - Agent 主机：Agent 采集后上报；
      // - Socket 主机：**平台自己**采它所在那台宿主机（容器内读 /proc），
      //   不需要额外装 Agent。
      //
      // TCP / 远程主机仍然没有：平台不在那台机器上，那条路上不会有样本。
      // 这里返回「不可用」而不是一套全 0 的读数：界面据此显示「需要 Agent」，
      // 而不是「负载 0、内存 0」（后者是撒谎）。
      if (host.type !== 'agent' && host.type !== 'socket') {
        return HttpResponse.json(ok(buildEmptyMetricsView()))
      }

      return HttpResponse.json(ok(buildMockMetricsView(host.id, Date.now() / 1000)))
    }),

    // ===== 分组：读（所有已登录用户，总览页要用）=====
    http.post('*/api/v1/host-groups/list', groupListResponse),

    // ===== 分组：管理（admin）=====
    http.post('*/api/v1/admin/host-groups/list', groupListResponse),

    http.post('*/api/v1/admin/host-groups/create', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const name = String(body.name ?? '').trim()

      if (name.length === 0 || name.length > 32) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed, '分组名长度须在 1-32 之间'), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // ⚠️ 必须与服务端一致地判重，否则界面会在「创建成功」与「列表里已有同名」之间矛盾
      if (groups().some((group) => group.name.toLowerCase() === name.toLowerCase())) {
        return HttpResponse.json(fail(ErrorCode.GroupNameAlreadyExists), {
          status: httpStatusOf(ErrorCode.GroupNameAlreadyExists)
        })
      }

      const created: HostGroup = {
        id: `00000000-0000-0000-0000-0000000000${(96 + createdGroups.length).toString(16)}`,
        name,
        description: String(body.description ?? '').trim() || null,
        sortOrder: Number(body.sortOrder ?? 0) || 0,
        hostCount: 0
      }

      createdGroups.push(created)

      return HttpResponse.json(ok(created))
    }),

    http.post('*/api/v1/admin/host-groups/:groupId/update', async ({ request }) => {
      await delay(delayFor(scenario()))

      const groupId = segmentBefore(request, 'update')
      const body = await readBody(request)
      const target = groups().find((group) => group.id === groupId)

      if (target === undefined) {
        return HttpResponse.json(fail(ErrorCode.GroupNotFound), {
          status: httpStatusOf(ErrorCode.GroupNotFound)
        })
      }

      const name = body.name === undefined ? target.name : String(body.name).trim()

      // 判重要**排除自己**：否则「只改描述」的保存会被自己的旧名字挡住
      const duplicate = groups().some(
        (group) => group.id !== target.id && group.name.toLowerCase() === name.toLowerCase()
      )

      if (duplicate) {
        return HttpResponse.json(fail(ErrorCode.GroupNameAlreadyExists), {
          status: httpStatusOf(ErrorCode.GroupNameAlreadyExists)
        })
      }

      const updated: HostGroup = {
        ...target,
        name,
        // 描述传空串表示清空（JSON 分不清「没给」与「给了 null」，用空串表达清空）
        description:
          body.description === undefined
            ? target.description
            : String(body.description).trim() || null,
        sortOrder: body.sortOrder === undefined ? target.sortOrder : Number(body.sortOrder) || 0
      }

      storeGroupUpdate(updated)

      return HttpResponse.json(ok(updated))
    }),

    http.post('*/api/v1/admin/host-groups/:groupId/delete', async ({ request }) => {
      await delay(delayFor(scenario()))

      const groupId = segmentBefore(request, 'delete')
      const target = groups().find((group) => group.id === groupId)

      if (target === undefined) {
        return HttpResponse.json(fail(ErrorCode.GroupNotFound), {
          status: httpStatusOf(ErrorCode.GroupNotFound)
        })
      }

      // ⚠️ 关键语义：删除分组**不**删主机，组内主机回到未分组。
      // 不复刻它，界面上「已把 N 台主机移出该分组」的提示就永远测不到。
      const members = visibleHosts().filter((host) => host.groupId === groupId)

      for (const member of members) {
        groupAssignments.set(member.id, null)
      }

      removedGroups.add(groupId)
      createdGroups.splice(
        createdGroups.findIndex((group) => group.id === groupId),
        1
      )

      return HttpResponse.json(ok(members.length))
    }),

    // ===== 主机管理（admin）=====
    http.post('*/api/v1/admin/hosts/list', async () => {
      await delay(delayFor(scenario()))

      if (scenario() === 'error') {
        return HttpResponse.json(fail(ErrorCode.InternalError), {
          status: httpStatusOf(ErrorCode.InternalError)
        })
      }

      return HttpResponse.json(ok(adminHosts()))
    }),

    http.post('*/api/v1/admin/hosts/agent/create', async ({ request }) => {
      const body = await readBody(request)
      const connection = body.connection as { mode?: 'edge' | 'direct'; endpoint?: string } | undefined
      const name = String(body.name ?? '').trim()
      if (!name || !connection?.mode) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), { status: 400 })
      }
      if (adminHosts().some((host) => host.name.toLowerCase() === name.toLowerCase())) {
        return HttpResponse.json(fail(ErrorCode.HostNameAlreadyExists), { status: 400 })
      }

      mockAgentHosts.set(name, {
        id: crypto.randomUUID(), name, type: 'agent', endpoint: connection.endpoint ?? '',
        agentMode: connection.mode, agentState: connection.mode === 'edge' ? 'unpaired' : 'connected',
        agentVersion: '0.17.0', enabled: true, reachable: null, authKind: 'none', groupId: null
      })
      return HttpResponse.json(ok({ name }))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/agent/migration/:action', async ({ request, params }) => {
      const name = String(params.hostId)
      const host = adminHosts().find((item) => item.name === name)
      if (!host) return HttpResponse.json(fail(ErrorCode.HostNotFound), { status: 404 })

      if (params.action === 'prepare') {
        const body = await readBody(request)
        agentCandidates.set(name, body.mode === 'direct' ? 'direct' : 'edge')
      } else if (params.action === 'cancel') {
        agentCandidates.delete(name)
        return HttpResponse.json(ok(null))
      } else if (params.action === 'confirm') {
        const mode = agentCandidates.get(name)
        if (!mode) return HttpResponse.json(fail(ErrorCode.ValidationFailed), { status: 400 })

        mockAgentHosts.set(name, { ...host, type: 'agent', agentMode: mode, agentState: 'connected', agentVersion: '0.17.0' })
        agentCandidates.delete(name)
        return HttpResponse.json(ok({ mode, state: 'connected', version: '0.17.0' }))
      }

      const mode = host.agentMode ?? agentCandidates.get(name) ?? null
      return HttpResponse.json(ok({
        mode, state: host.agentState ?? (mode === 'edge' ? 'unpaired' : mode === 'direct' ? 'connected' : 'offline'),
        version: host.agentVersion ?? null
      }))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/agent/pairing/create', ({ params }) => {
      const name = String(params.hostId)
      if (!mockAgentHosts.has(name) && !agentCandidates.has(name)) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), { status: 400 })
      }
      return HttpResponse.json(ok({
        code: '0'.repeat(64), expiresAt: new Date(Date.now() + 600_000).toISOString()
      }))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/agent/pairing/revoke', ({ params }) => {
      const name = String(params.hostId)
      const host = mockAgentHosts.get(name)
      if (!host) return HttpResponse.json(fail(ErrorCode.HostNotFound), { status: 404 })

      const state = 'unpaired'
      mockAgentHosts.set(name, { ...host, agentState: state, reachable: null })
      return HttpResponse.json(ok({ mode: host.agentMode, state, version: host.agentVersion }))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/agent/configure', async ({ request, params }) => {
      const name = String(params.hostId)
      const host = mockAgentHosts.get(name)
      if (!host) return HttpResponse.json(fail(ErrorCode.HostNotFound), { status: 404 })

      if (host.agentMode !== 'direct' || host.agentState !== 'unpaired') {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), { status: 400 })
      }

      const body = await readBody(request)
      mockAgentHosts.set(name, { ...host, endpoint: String(body.endpoint ?? ''), agentState: 'connected' })
      return HttpResponse.json(ok({ mode: 'direct', state: 'connected', version: host.agentVersion }))
    }),

    http.post('*/api/v1/hosts/:hostId/agent/connect', ({ params }) => {
      const name = String(params.hostId)
      const host = mockAgentHosts.get(name)
      if (!host) return HttpResponse.json(fail(ErrorCode.HostNotFound), { status: 404 })
      if (!host.enabled || host.agentState === 'unpaired') {
        return HttpResponse.json(fail(ErrorCode.HostUnreachable), { status: 502 })
      }
      mockAgentHosts.set(name, { ...host, agentState: 'connected', reachable: true })
      return HttpResponse.json(ok({ mode: host.agentMode, state: 'connected', version: host.agentVersion }))
    }),

    http.post('*/api/v1/admin/hosts/create', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const name = String(body.name ?? '').trim()
      const endpoint = String(body.endpoint ?? '').trim()

      if (name.length === 0 || endpoint.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      if (adminHosts().some((host) => host.name.toLowerCase() === name.toLowerCase())) {
        return HttpResponse.json(fail(ErrorCode.HostNameAlreadyExists), {
          status: httpStatusOf(ErrorCode.HostNameAlreadyExists)
        })
      }

      const created: AdminHostSummary = {
        id: `00000000-0000-0000-0000-0000000000${(48 + createdHosts.length).toString(16)}`,
        name,
        type: body.type === 'tcp' ? 'tcp' : 'socket',
        endpoint,
        enabled: true,
        // 创建**不探活**（写操作不该被网络超时拖住）：用 null 表示「未探测」，
        // 用 false 会让界面显示成「离线」，把没测当成故障
        reachable: null,
        authKind: body.tlsConfig ? 'tls' : body.basicAuth ? 'basic' : 'none',
        groupId: typeof body.groupId === 'string' ? body.groupId : null
      }

      createdHosts.push(created)

      return HttpResponse.json(ok(created))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/update', async ({ request }) => {
      await delay(delayFor(scenario()))

      const hostId = segmentBefore(request, 'update')
      const body = await readBody(request)
      const target = adminHosts().find((host) => host.name === hostId)

      if (target === undefined) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      const updated: AdminHostSummary = {
        ...target,
        endpoint: typeof body.endpoint === 'string' ? body.endpoint : target.endpoint,
        enabled: typeof body.enabled === 'boolean' ? body.enabled : target.enabled,
        // 更新与创建一样不探活：把「没测」如实标成 null
        reachable: null,
        authKind:
          body.clearCredentials === true
            ? 'none'
            : body.tlsConfig
              ? 'tls'
              : body.basicAuth
                ? 'basic'
                : target.authKind
      }

      const index = createdHosts.findIndex((host) => host.id === target.id)
      if (index >= 0) createdHosts[index] = updated
      if (mockAgentHosts.has(target.name)) {
        mockAgentHosts.set(target.name, {
          ...updated, agentState: updated.enabled ? target.agentState : 'disabled'
        })
      }

      return HttpResponse.json(ok(updated))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/delete', async ({ request }) => {
      await delay(delayFor(scenario()))

      const hostId = segmentBefore(request, 'delete')
      const target = adminHosts().find((host) => host.name === hostId)

      if (target === undefined) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      removedHosts.add(target.id)
      createdHosts.splice(
        createdHosts.findIndex((host) => host.id === target.id),
        1
      )

      return HttpResponse.json(ok(null))
    }),

    http.post('*/api/v1/admin/hosts/test', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const endpoint = String(body.endpoint ?? '').trim()

      if (endpoint.length === 0) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 端点里含 `unreachable` → 连不上，但**仍是 200 + data=false**（不是错误响应）：
      // 界面要把「连不上」显示成一个结论，而不是一个失败弹窗。
      // 这条不复刻，两种形态的区分就永远测不到。
      // 用「包含」而不是「前缀」：真实端点总是以 tcp:// 之类开头，前缀判据在界面上根本触发不了。
      return HttpResponse.json(ok(!endpoint.includes('unreachable')))
    }),

    http.post('*/api/v1/admin/hosts/:hostId/group', async ({ request }) => {
      await delay(delayFor(scenario()))

      const hostId = segmentBefore(request, 'group')
      const body = await readBody(request)
      const host = visibleHosts().find((item) => item.id === hostId)

      if (host === undefined) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      const groupId = body.groupId == null ? null : String(body.groupId)

      // 外键拦不住「指向一个已软删除的分组」，因此必须显式校验目标存在
      if (groupId !== null && !groups().some((group) => group.id === groupId)) {
        return HttpResponse.json(fail(ErrorCode.GroupNotFound), {
          status: httpStatusOf(ErrorCode.GroupNotFound)
        })
      }

      groupAssignments.set(hostId, groupId)

      return HttpResponse.json(ok(null))
    }),

    // ===== 主机标签（0.6.0）=====
    http.post('*/api/v1/host-tags/list', tagListResponse),
    http.post('*/api/v1/admin/host-tags/list', tagListResponse),

    http.post('*/api/v1/admin/host-tags/create', async ({ request }) => {
      await delay(delayFor(scenario()))

      const body = await readBody(request)
      const name = String(body.name ?? '').trim()

      if (name === '') {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 重名不区分大小写（与部分唯一索引同一口径）
      if (tags().some((tag) => tag.name.toLowerCase() === name.toLowerCase())) {
        return HttpResponse.json(fail(ErrorCode.HostTagNameAlreadyExists), {
          status: httpStatusOf(ErrorCode.HostTagNameAlreadyExists)
        })
      }

      const created: HostTag = {
        id: `10000000-0000-0000-0000-${(100 + createdTags.length).toString().padStart(12, '0')}`,
        name,
        description: body.description ? String(body.description) : null,
        color: body.color ? String(body.color).toUpperCase() : null,
        hostCount: 0
      }

      createdTags.push(created)

      return HttpResponse.json(ok(created))
    }),

    http.post('*/api/v1/admin/host-tags/:tagId/update', async ({ request }) => {
      await delay(delayFor(scenario()))

      const tagId = segmentBefore(request, 'update')
      const body = await readBody(request)
      const current = tags().find((tag) => tag.id === tagId)

      if (current === undefined) {
        return HttpResponse.json(fail(ErrorCode.HostTagNotFound), {
          status: httpStatusOf(ErrorCode.HostTagNotFound)
        })
      }

      const nextName = body.name === undefined ? current.name : String(body.name).trim()

      if (
        nextName !== current.name &&
        tags().some((tag) => tag.id !== tagId && tag.name.toLowerCase() === nextName.toLowerCase())
      ) {
        return HttpResponse.json(fail(ErrorCode.HostTagNameAlreadyExists), {
          status: httpStatusOf(ErrorCode.HostTagNameAlreadyExists)
        })
      }

      const updated: HostTag = {
        ...current,
        name: nextName,
        // 空串表示清空（与后端同一口径）
        description:
          body.description === undefined
            ? current.description
            : String(body.description).trim() === ''
              ? null
              : String(body.description).trim(),
        color:
          body.color === undefined
            ? current.color
            : String(body.color).trim() === ''
              ? null
              : String(body.color).toUpperCase()
      }

      updatedTags.set(tagId, updated)

      return HttpResponse.json(ok(updated))
    }),

    http.post('*/api/v1/admin/host-tags/:tagId/delete', async ({ request }) => {
      await delay(delayFor(scenario()))

      const tagId = segmentBefore(request, 'delete')

      if (!tags().some((tag) => tag.id === tagId)) {
        return HttpResponse.json(fail(ErrorCode.HostTagNotFound), {
          status: httpStatusOf(ErrorCode.HostTagNotFound)
        })
      }

      // 回带被解除关联的主机数：界面要据此提示「已把 N 台主机的该标签清除」
      let affected = 0

      for (const host of visibleHosts()) {
        if (tagIdsOf(host).includes(tagId)) affected += 1
      }

      removedTags.add(tagId)

      // 关联一并清除（否则「同名标签重建」会继承旧的关联）
      for (const host of hostsFor(scenario())) {
        tagAssignments.set(
          host.id,
          new Set(tagIdsOf(host).filter((id) => id !== tagId))
        )
      }

      return HttpResponse.json(ok(affected))
    }),

    http.post('*/api/v1/admin/hosts/tags/assign', async ({ request }) => {
      await delay(delayFor(scenario()))

      return applyTagChange(request, 'assign')
    }),

    http.post('*/api/v1/admin/hosts/tags/revoke', async ({ request }) => {
      await delay(delayFor(scenario()))

      return applyTagChange(request, 'revoke')
    }),

    // ===== 磁盘用量（0.6.0）=====
    http.post('*/api/v1/hosts/:hostId/system/df', async ({ request }) => {
      await delay(delayFor(scenario()))

      const m = new URL(request.url).pathname.match(/\/hosts\/([^/]+)\/system\/df$/)
      const hostId = m ? decodeURIComponent(m[1] ?? '') : ''
      const host = findHost(hostId)

      if (!host) {
        return HttpResponse.json(fail(ErrorCode.HostNotFound), {
          status: httpStatusOf(ErrorCode.HostNotFound)
        })
      }

      const type = new URL(request.url).searchParams.get('type')

      if (type !== null && !['image', 'container', 'volume', 'build-cache'].includes(type)) {
        return HttpResponse.json(fail(ErrorCode.ValidationFailed), {
          status: httpStatusOf(ErrorCode.ValidationFailed)
        })
      }

      // 「没查」与「确实是 0」必须能分开：未请求的类给 null
      const all: HostDiskUsage = {
        images: {
          totalCount: MOCK_IMAGES_DEFAULT.length,
          activeCount: MOCK_IMAGES_DEFAULT.filter((image) => image.containerCount > 0).length,
          totalSize: MOCK_IMAGES_DEFAULT.reduce((sum, image) => sum + image.size, 0),
          // 可回收量 = 没人用的那些（悬空镜像）——清理入口的「预计可回收」就靠它
          reclaimable: MOCK_IMAGES_DEFAULT.filter((image) => image.containerCount === 0).reduce(
            (sum, image) => sum + image.size,
            0
          ),
          items: MOCK_IMAGES_DEFAULT.map((image) => ({
            id: image.id,
            // 悬空镜像没有标签 → name 为 null（**不是**空串）
            name: image.repoTags[0] ?? null,
            size: image.size,
            // 被至少一个容器引用即算「在用」——清理入口据此区分「能删」与「删了会影响容器」
            inUse: image.containerCount > 0
          }))
        },
        containers: {
          totalCount: MOCK_CONTAINERS_DEFAULT.length,
          activeCount: CONTAINER_RUNNING_COUNT,
          totalSize: 0,
          reclaimable: 0,
          items: MOCK_CONTAINERS_DEFAULT.map((container) => ({
            id: container.id,
            name: container.name,
            size: null,
            inUse: true
          }))
        },
        volumes: {
          totalCount: MOCK_VOLUMES_DEFAULT.length,
          activeCount: MOCK_VOLUMES_DEFAULT.filter((volume) => (volume.refCount ?? 0) > 0).length,
          totalSize: MOCK_VOLUMES_DEFAULT.reduce((sum, volume) => sum + (volume.size ?? 0), 0),
          reclaimable: MOCK_VOLUMES_DEFAULT.filter(
            (volume) => volume.refCount === 0 && volume.driver === 'local'
          ).reduce((sum, volume) => sum + (volume.size ?? 0), 0),
          items: MOCK_VOLUMES_DEFAULT.map((volume) => ({
            id: volume.name,
            name: volume.name,
            size: volume.size,
            // refCount 为 0 才是「没人用」；拿不到时给 null（不知道）——
            // 「不知道」与「确实是 0」在界面上必须能分开
            inUse: volume.refCount === null ? null : volume.refCount > 0
          }))
        },
        buildCache: {
          totalCount: 2,
          activeCount: 0,
          totalSize: 536_870_912,
          reclaimable: 536_870_912,
          items: []
        }
      }

      switch (type) {
        case 'image':
          return HttpResponse.json(ok({ ...all, containers: null, volumes: null, buildCache: null }))
        case 'container':
          return HttpResponse.json(ok({ ...all, images: null, volumes: null, buildCache: null }))
        case 'volume':
          return HttpResponse.json(ok({ ...all, images: null, containers: null, buildCache: null }))
        case 'build-cache':
          return HttpResponse.json(ok({ ...all, images: null, containers: null, volumes: null }))
        default:
          return HttpResponse.json(ok(all))
      }
    })
  ]
}
