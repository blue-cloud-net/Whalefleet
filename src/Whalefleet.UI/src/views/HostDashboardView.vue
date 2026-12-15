<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import { listContainers } from '@/api/container'
import type { ContainerSummary, HostOverview } from '@/types/api'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { formatDateTime } from '@/utils/datetime'
import { useMobileLayout } from '@/composables/useMobileLayout'
import HostHero from '@/components/business/HostHero.vue'
import HostPerformanceCards from '@/components/business/HostPerformanceCards.vue'
import MobileResourceMenu from '@/components/common/MobileResourceMenu.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import MetricsHelpLink from '@/components/business/MetricsHelpLink.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import MobileHostOfflineNotice from '@/components/business/MobileHostOfflineNotice.vue'
import { clockOf, resolveObservedAt } from '@/components/business/mobile-host-facts'
import { hostTone, HOST_TONE_CHIP, HOST_TONE_LABEL_KEY } from '@/utils/host-status'
import ResourceTile from '@/components/business/ResourceTile.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import SectionCard from '@/components/common/SectionCard.vue'

/**
 * 主机落地页（`/hosts/:hostId/dashboard`）。
 *
 * 职责刻意收窄为**这台机器的身份与技术信息**：连接端点、运行时长、Docker 版本，
 * 以及四类资源计数作为通往各资源页的入口。实时指标与事件归「状态」页，
 * 两页不再重复同一块内容（0.0.7 时它们几乎一模一样）。
 *
 * 这一页此前的问题不是样式，而是**缺失态没有被设计**：`counts` / `version` 缺失时
 * 信息卡整块不渲染、计数位只剩一个裸「—」，下半屏全白，看起来像加载失败。
 * 现在信息卡恒显、缺失字段显示弱化的占位符并在末尾给出统一说明。
 */
const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const host = useHostStore()
const isMobile = useMobileLayout()

const hostId = computed(() => String(route.params.hostId ?? ''))
const currentHost = computed<HostOverview | null>(
  () => host.hosts.find((h) => h.id === hostId.value) ?? null
)

type ResourceKey = 'containers' | 'images' | 'volumes' | 'networks'

/** 四类资源磁贴的图标与文案；顺序即页面顺序 */
const resources = computed<{ key: ResourceKey; label: string; icon: string }[]>(() => [
  { key: 'containers', label: t('nav.containers'), icon: 'i-carbon-cube' },
  { key: 'images', label: t('nav.images'), icon: 'i-carbon-archive' },
  { key: 'volumes', label: t('nav.volumes'), icon: 'i-carbon-data-volume' },
  { key: 'networks', label: t('nav.networks'), icon: 'i-carbon-network-3' }
])

/** 计数缺失（离线或聚合接口未就绪）时给磁贴一句原因，避免「—」被误读成「零」 */
const missingHint = computed(() =>
  currentHost.value?.status === 'offline'
    ? t('host.counts.unavailable')
    : t('host.info.pending')
)

function countOf(key: ResourceKey): number | null {
  return currentHost.value?.counts?.[key] ?? null
}

/**
 * 容器磁贴的状态明细：运行 / 停止 / 健康 / 不健康。
 *
 * 与「容器总数」并列显示而不是塞进 tooltip：这四个数字回答的是不同问题——
 * 运行 + 停止 = 总量（这台机器上有没有挂掉的），健康 + 不健康只覆盖**配了健康检查**
 * 的那部分（服务真的还活着吗）。只看总数会把「37 个都在跑，但 1 个已经不健康」
 * 完全藏起来。
 *
 * 计数缺失（离线主机 / 概览未取到）时返回 null，磁贴退回「—」占位，不显示一排 0。
 */
const containerBreakdown = computed<
  { key: string; icon: string; tone: string; value: number; label: string }[] | null
>(() => {
  const counts = currentHost.value?.counts
  if (!counts) return null

  return [
    {
      key: 'running',
      icon: 'i-carbon-power',
      tone: 'text-status-ok',
      value: counts.containersRunning,
      label: t('container.state.running')
    },
    {
      key: 'stopped',
      icon: 'i-carbon-power',
      tone: 'text-status-down',
      value: counts.containersStopped,
      label: t('container.state.stopped')
    },
    {
      key: 'healthy',
      icon: 'i-carbon-favorite',
      tone: 'text-status-ok',
      value: counts.containersHealthy,
      label: t('container.health.healthy')
    },
    {
      key: 'unhealthy',
      icon: 'i-carbon-favorite',
      tone: 'text-status-down',
      value: counts.containersUnhealthy,
      label: t('container.health.unhealthy')
    }
  ]
})

/**
 * 宿主机性能的状态文案（与页脚、状态页同源）。
 *
 * ⚠️ 这一段说明的是**数据的新鲜度**，不是页面的加载状态：
 * 「更新中断」时读数还在（只是不新了），「暂未收到采样」时压根没有读数。
 *
 * ⚠️ **解构成顶层 ref**：模板只对 setup 返回的**顶层** ref 自动解包。
 */
const { text: metricsStatusText } = useHostMetricsStatus()

/**
 * 是否拿得到**真实读数**（而不是静态规格）。
 *
 * ⚠️ 判据是 store 的 `hasReadings`（新鲜度判定里算出来的），
 * 不是「state 是不是 ok」：
 * 「更新中断」（stale）时**旧读数仍然要显示**——那比退回静态规格有用；
 * 而「还没采到 / 需要 Agent / 查询失败」这三种状态本来就没有读数，
 * 这时才退回静态规格（核数 / 内存总量）。
 *
 * 状态文案由 `useHostMetricsStatus` 给出，七种状态各说各的处境，
 * 不在这里另写一套。
 */
const hostMetrics = useHostMetricsStore()
const hasRealMetrics = computed(() => hostMetrics.hasReadings)

/** 进入趋势页（状态页）。 */
function goTrends(): void {
  router.push({ name: 'host-status', params: { hostId: hostId.value } })
}

/** 字节单位走 i18n：与镜像 / 卷体积的展示口径一致 */
const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/**
 * 镜像磁贴的副信息：镜像层占用的磁盘空间。
 *
 * 只显示大小、不写「磁盘占用」四个字：磁贴本身就在「镜像」下面，右侧的数字只可能是
 * 体积；多一行文案反而要挤占宽度。单位已自带语义，无须再解释。
 *
 * 取 `null`（守护进程查不到）时交给 `formatBytes` 显示「—」——**不能显示 0**：
 * 0 字节会被读成「这台机器上没有镜像」。
 */
const imagesDiskUsage = computed(() => {
  const counts = currentHost.value?.counts
  if (!counts) return null

  return formatBytes(counts.imagesSizeBytes, byteUnits.value)
})

function goResource(key: ResourceKey) {
  router.push({ name: `host-${key}`, params: { hostId: hostId.value } })
}

/**
 * 刷新：重新拉取主机列表。
 *
 * 列表本来就走真接口（`POST /api/v1/hosts/list`，见 store 的 `loadHosts()`），
 * `loadHosts()` 会连带重取版本 / 计数（`loadHostDetails()`），因此刷新后
 * 本页的四个磁贴与信息卡都会跟着变。
 *
 * 失败时 store **不抛异常**而是把错误写进 `error` 并保留旧数据，
 * 页面上又没有任何一处渲染它——不提示的话，用户面对一个毫无变化的页面
 * 只会以为按钮坏了，因此这里补一条失败提示。
 */
async function onRefresh(): Promise<void> {
  // 已经在拉了就直接返回：主机多时一次列表往返要数秒，连点会把请求堆起来
  if (host.loading) return

  await host.loadHosts()

  // 手机端的下半部分是容器列表：刷新必须连它一起重拉，否则数字与列表会不同步
  if (isMobile.value) await loadContainers()

  if (host.error !== null) {
    ElMessage({ type: 'error', message: t('state.loadFailed'), showClose: true })
    return
  }

  // 成功也报一声：刷新按钮没有任何视觉状态（`HostHero` 只有一个图标），
  // 不提示的话「点了到底生效没」无从判断。用同步时间当作回执。
  ElMessage({
    type: 'success',
    message: t('state.updatedAt', { time: formatDateTime(host.lastSyncedAt) })
  })
}

/** 缺失值的统一占位符，避免各处各写一个长得不一样的破折号 */
const MISSING = '—'

/** 一行「标签 → 值」 */
type InfoRow = { label: string; value: string }

/** 一组行；`title` 用于在同一张卡里区分内容层次（如「仓库与安全」） */
interface InfoGroup {
  title?: string
  rows: InfoRow[]
}

/** 一张信息卡 */
interface InfoSection {
  key: string
  title: string
  description?: string
  groups: InfoGroup[]
  /** 末尾给出「字段尚未同步」的统一说明 */
  pendingNote?: boolean
}

/**
 * 宿主机的**规格**三行（操作系统 / 架构 / 内核）。
 *
 * ⚠️ 这三行是**规格**，不是性能——它们永远有值（守护进程给不给都是「—」），
 * 与「当前 CPU 用了多少」不是一回事。所以它们**常驻显示**，
 * 不参与「真实指标来了就让位」那套取舍。
 */
const hostSpecRows = computed<InfoRow[]>(() => {
  const h = currentHost.value
  if (!h) return []

  const d = h.daemon
  const v = h.version

  // 守护进程给的是完整发行版串（Ubuntu 24.04.5 LTS · 24.04 · linux）；
  // 取不到时退回 /version 的 `os`（linux）。
  const osText = d
    ? [d.operatingSystem, d.osVersion, d.osType].filter(Boolean).join(' · ')
    : ''

  return [
    { label: t('host.info.os'), value: osText || v?.os || MISSING },
    { label: t('host.info.arch'), value: d?.architecture || v?.arch || MISSING },
    { label: t('host.info.kernel'), value: d?.kernelVersion ?? MISSING }
  ]
})

/**
 * 宿主机的**容量**两行（CPU 核数 / 内存总量）。
 *
 * ⚠️ 这两行是**上限**而不是当前占用。
 * 有真实采样时由性能卡接管（同一台机器出现两个内存数字只会让人怀疑），
 * 只有在**采不到**真实读数时才作为降级态显示——这时它们仍比「—」有用。
 */
const hostCapacityRows = computed<InfoRow[]>(() => {
  const h = currentHost.value
  if (!h) return []

  const d = h.daemon

  return [
    {
      label: t('host.info.cpus'),
      value: d && d.cpuCount > 0 ? String(d.cpuCount) : MISSING
    },
    {
      label: t('host.info.memory'),
      value: d && d.memoryBytes > 0 ? formatBytes(d.memoryBytes, byteUnits.value) : MISSING
    }
  ]
})

/**
 * 主机信息：**这台机器本身**（操作系统 / 架构 / 内核 / CPU / 内存）。
 *
 * 早先这些字段与存储驱动、运行时、插件混在同一张卡里，看上去像是
 * 「Docker 引擎的配置」——其实它们描述的是**宿主操作系统**。
 * 守护进程只是**恰好知道**这些值（`/info` 顺带返回），并不代表它们属于引擎配置：
 * 把「24 核」「62.5 GiB」放在「引擎信息」里，读者的第一反应是「引擎用了多少核」。
 *
 * 缺失字段用占位符而非跳过整行：离线主机这块直接消失、页面只剩四个破折号，
 * 看起来像加载失败。
 */
const hostRows = computed<InfoRow[]>(() => [...hostSpecRows.value, ...hostCapacityRows.value])

/**
 * 引擎信息：**Docker 引擎自身**的版本与配置。
 *
 * 全部来自 `/version` 与 `/info`，不新增任何 Docker 调用。
 *
 * ⚠️ **CPU / 内存不在这里**：它们是宿主机的静态上限，不是引擎配置
 * （见上方 `hostRows`）。
 *
 * 卡内分四个小组：版本 / 存储与驱动 / 运行时与组件 / 插件。
 * 不平铺成一长串，是因为「Docker 版本 27.3.1」与「网络插件 bridge, host, …」
 * 回答的是完全不同的问题，混排时后者会被挤到最后一行。
 */
const engineGroups = computed<InfoGroup[]>(() => {
  const h = currentHost.value
  if (!h) return []

  const d = h.daemon
  const v = h.version

  // ===== 版本 =====
  const versionRows: InfoRow[] = [
    { label: t('host.engine.version'), value: v?.version ?? MISSING },
    { label: t('host.engine.apiVersion'), value: v?.apiVersion ?? MISSING },
    { label: t('host.engine.goVersion'), value: v?.goVersion ?? MISSING }
  ]
  // 预留：0.17.0 Agent 接入后，由后端返回 agentVersion
  if (h.agentVersion) {
    versionRows.push({ label: t('host.engine.agentVersion'), value: h.agentVersion })
  }

  // ===== 存储与驱动 =====
  const storageRows: InfoRow[] = []
  if (d?.storageDriver) {
    storageRows.push({
      label: t('host.engine.storage'),
      value:
        d.storageDriverStatus.length > 0
          ? `${d.storageDriver} (${d.storageDriverStatus.map((pair) => pair.join('=')).join(', ')})`
          : d.storageDriver
    })
  }
  if (d?.loggingDriver) storageRows.push({ label: t('host.engine.logging'), value: d.loggingDriver })
  if (d?.cgroupDriver) {
    storageRows.push({
      label: t('host.engine.cgroup'),
      value: d.cgroupVersion ? `${d.cgroupDriver} v${d.cgroupVersion}` : d.cgroupDriver
    })
  }
  if (d?.dockerRootDir) storageRows.push({ label: t('host.engine.rootDir'), value: d.dockerRootDir })

  // ===== 运行时与组件 =====
  const runtimeRows: InfoRow[] = []
  if (d?.defaultRuntime) {
    runtimeRows.push({
      label: t('host.engine.runtime'),
      value:
        d.runtimes.length > 0 ? `${d.defaultRuntime} (${d.runtimes.join(', ')})` : d.defaultRuntime
    })
  }
  if (d && (d.containerdVersion || d.runcVersion)) {
    runtimeRows.push({
      label: t('host.engine.components'),
      value: [
        d.containerdVersion ? `containerd ${d.containerdVersion}` : null,
        d.runcVersion ? `runc ${d.runcVersion}` : null
      ].filter(Boolean).join(' · ')
    })
  }
  if (d && (d.initBinary || d.initVersion)) {
    runtimeRows.push({
      label: t('host.engine.init'),
      value: [d.initBinary ?? null, d.initVersion ?? null].filter(Boolean).join(' ')
    })
  }
  if (d?.firewallBackend) {
    runtimeRows.push({ label: t('host.engine.firewall'), value: d.firewallBackend })
  }
  // 布尔量恒显：「未启用」也是确定的事实，不该被当成「没取到」
  if (d) {
    runtimeRows.push({
      label: t('host.engine.liveRestore'),
      value: d.liveRestoreEnabled ? t('host.engine.enabled') : t('host.engine.disabled')
    })
  }

  // ===== 插件 =====
  // 空列表写「无」而不是「—」——「没装授权插件」是确定的事实，
  // 而「—」在这套界面里表示「没取到」，两者不能混。
  const pluginRows: InfoRow[] = []
  if (d) {
    const pluginGroups: { label: string; list: string[] }[] = [
      { label: t('host.engine.pluginVolume'), list: d.plugins.volume },
      { label: t('host.engine.pluginNetwork'), list: d.plugins.network },
      { label: t('host.engine.pluginLog'), list: d.plugins.log },
      { label: t('host.engine.pluginAuth'), list: d.plugins.authorization }
    ]
    for (const group of pluginGroups) {
      pluginRows.push({
        label: group.label,
        value: group.list.length > 0 ? group.list.join(', ') : t('host.engine.none')
      })
    }
  }

  return [
    { title: t('host.engine.groupVersion'), rows: versionRows },
    { title: t('host.engine.groupStorage'), rows: storageRows },
    { title: t('host.engine.groupRuntime'), rows: runtimeRows },
    { title: t('host.engine.groupPlugins'), rows: pluginRows }
  ].filter((group) => group.rows.length > 0)
})

/**
 * 仓库与安全：**镜像仓库与网络 / 安全配置**。
 *
 * 独立成卡而不是并进引擎信息：这几项是**运维要经常改的配置**
 * （换镜像加速器、加不安全仓库、调代理），混在一堆只读的引擎版本信息里会被淹没。
 *
 * ⚠️ 代理 URL 的 userinfo 已由服务端遮蔽，这里直接展示。
 */
const securityRows = computed<InfoRow[]>(() => {
  const d = currentHost.value?.daemon
  if (!d) return []

  const rows: InfoRow[] = []

  if (d.registryMirrors.length > 0) {
    rows.push({ label: t('host.security.mirrors'), value: d.registryMirrors.join(', ') })
  }

  if (d.insecureRegistries.length > 0) {
    rows.push({
      label: t('host.security.insecureRegistries'),
      value: d.insecureRegistries.join(', ')
    })
  }

  if (d.indexServerAddress) {
    rows.push({ label: t('host.security.indexServer'), value: d.indexServerAddress })
  }

  if (d.httpProxy || d.httpsProxy || d.noProxy) {
    rows.push({
      label: t('host.security.proxy'),
      value: [
        d.httpProxy ? `HTTP ${d.httpProxy}` : null,
        d.httpsProxy ? `HTTPS ${d.httpsProxy}` : null,
        d.noProxy ? `NO_PROXY ${d.noProxy}` : null
      ].filter(Boolean).join(' · ')
    })
  }

  if (d.securityOptions.length > 0) {
    rows.push({
      label: t('host.security.securityOptions'),
      value: d.securityOptions.join(', ')
    })
  }

  if (d.cdiSpecDirs.length > 0) {
    rows.push({ label: t('host.security.cdiDirs'), value: d.cdiSpecDirs.join(', ') })
  }

  return rows
})

/**
 * 「字段尚未同步」的说明只出现在**最后一张**有缺失字段的卡上。
 *
 * 每张卡各写一遍会出现两段一模一样的文字（离线主机：主机信息卡与引擎信息卡
 * 都有占位符），像是重复渲染出了 bug。
 */
const lastPendingKey = computed(() => {
  const pending = infoSections.value.filter((section) => section.pendingNote)
  return pending.length > 0 ? pending[pending.length - 1]!.key : null
})

/** 引擎自报的告警；单独成块，因为它们要的是「被看见」而不是「被查到」 */
const engineWarnings = computed(() => currentHost.value?.daemon?.warnings ?? [])

/**
 * 信息卡：**主机信息** / **引擎信息** / **仓库与安全**，三张。
 *
 * 分界依据是**「这条信息描述的是谁」**：
 * - 主机信息 = 这台机器（操作系统、内核、架构、CPU、内存）
 * - 引擎信息 = Docker 引擎（版本、驱动、运行时、插件）
 * - 仓库与安全 = 引擎与外部世界的连接配置（镜像仓库、代理、安全选项）
 *
 * 早先按**数据来源**分（`/version` vs `/info`），结果宿主操作系统的字段
 * 落进了「引擎信息」——来源相同不等于语义相同。
 *
 * 卡内按**单列**排：每个字段独占一行。两列网格在宽屏下会把「标签」与「值」
 * 拉到两半，读者必须横跨半屏才能把它们配对——技术字段一多，这种扫描成本
 * 立刻变成负担。
 */
const infoSections = computed<InfoSection[]>(() => {
  const sections: InfoSection[] = []

  if (currentHost.value) {
    sections.push({
      key: 'host',
      title: t('host.info.title'),
      description: t('host.info.hint'),
      groups: [{ rows: hostRows.value }],
      pendingNote: hostRows.value.some((r) => r.value === MISSING)
    })
  }

  if (engineGroups.value.length > 0) {
    sections.push({
      key: 'engine',
      title: t('host.engine.title'),
      description: t('host.engine.hint'),
      groups: engineGroups.value,
      pendingNote: engineGroups.value.some((g) => g.rows.some((r) => r.value === MISSING))
    })
  }

  if (securityRows.value.length > 0) {
    sections.push({
      key: 'security',
      title: t('host.security.title'),
      description: t('host.security.hint'),
      groups: [{ rows: securityRows.value }]
    })
  }

  return sections
})

/* ==================================================================
 * 手机端（0.20.0 移动端适配）
 * ================================================================== */

/**
 * 手机端页头 `⋯` 里的动作（每一项都带文字——纯图标在手机上没法读）。
 *
 * ⚠️ 不放「编辑主机」：那属于主机管理页（`HostsView`），
 * 这一页是「看这台机器」的，看的人未必有管理权限。
 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: onRefresh },
  { label: t('host.actions.status'), icon: 'i-carbon-activity', run: openStatusView }
])

/** 跳到该主机的状态页（手机端与桌面端同一条路）。 */
function openStatusView(): void {
  void router.push({ name: 'host-status', params: { hostId: hostId.value } })
}

/** 连接方式（socket / tcp / agent）的 i18n key：显式登记，不在模板里拼。 */
const CONNECTION_TYPE_KEY: Record<'socket' | 'tcp' | 'agent', string> = {
  socket: 'mobile.hosts.connectionType.socket',
  tcp: 'mobile.hosts.connectionType.tcp',
  agent: 'mobile.hosts.connectionType.agent'
}

const mobileTypeLabel = computed(() => {
  const target = currentHost.value
  if (!target) return '—'

  return t(CONNECTION_TYPE_KEY[target.type])
})

const mobileTone = computed(() => hostTone(currentHost.value?.status))
const mobileStatusLabel = computed(() => t(HOST_TONE_LABEL_KEY[mobileTone.value]))

/**
 * 最后观测时刻。
 *
 * ⚠️ socket / tcp 主机**没有**通用的「最后一次连上是什么时候」字段（后端契约里
 * 只有 Agent 模式专属的 `agentLastSeenAt`），拿不到就显示「状态未知」——
 * **不编造**。
 */
const mobileObservedAt = computed(() => {
  const target = currentHost.value
  if (!target) return null

  return resolveObservedAt(target, host.lastSyncedAt)
})

const mobileObservedClock = computed(() => {
  const at = mobileObservedAt.value
  if (!at) return ''

  return clockOf(at)
})

/**
 * 手机端「Docker 情况」卡里的分组行。
 *
 * 引擎信息（版本 / 存储与驱动 / 运行时与组件 / 插件）与「仓库与安全」合并成一张卡：
 * 它们回答的是同一个问题——**这台机器上的 Docker 是什么状况**。
 * 拆成两张卡只会让人以为「仓库与安全」是另一件事。
 */
const dockerGroups = computed<InfoGroup[]>(() => {
  const groups: InfoGroup[] = [...engineGroups.value]

  if (securityRows.value.length > 0) {
    groups.push({ title: t('host.security.title'), rows: securityRows.value })
  }

  return groups
})

/* ==================================================================
 * 容器列表（详情页下半部分）
 * ================================================================== */

/**
 * 详情页只预览前 N 个容器。
 *
 * 这一页回答的是「这台机器上跑着什么」，不是「全部容器」——
 * 翻页、筛选、批量操作属于容器列表页（卡片右上角「查看全部容器」）。
 */
const CONTAINER_PREVIEW_SIZE = 20

const containerRows = ref<ContainerSummary[]>([])
const containerTotal = ref(0)
const containersLoading = ref(false)
const containersError = ref<string | null>(null)

/**
 * 拉取该主机的容器清单。
 *
 * ⚠️ 离线主机上这次请求必然失败——而失败**不整页替换**：
 * 上半部分的性能与 Docker 情况仍然要看（那是上次同步时的样子），
 * 容器列表只在自己的卡里显示错误原因。
 */
async function loadContainers(): Promise<void> {
  if (!hostId.value) return

  containersLoading.value = true
  containersError.value = null

  try {
    const result = await listContainers(hostId.value, {
      all: true,
      pageIndex: 0,
      pageSize: CONTAINER_PREVIEW_SIZE
    })

    containerRows.value = result.items
    containerTotal.value = result.total
  } catch (err) {
    containersError.value = err instanceof Error ? err.message : String(err)
    containerRows.value = []
    containerTotal.value = 0
  } finally {
    containersLoading.value = false
  }
}

/** 进容器详情（手机端的容器详情是独立路由页，自带页头）。 */
function openContainer(row: ContainerSummary): void {
  void router.push({ name: 'host-container-inspect', params: { hostId: hostId.value, id: row.id } })
}

onMounted(() => {
  // ⚠️ **只在手机端拉**：桌面分支不显示容器列表，
  // 多发一次 `containers/list` 就是白花一次 RTT（而且它不便宜）。
  if (isMobile.value) void loadContainers()
})

// 切换主机时重拉：否则会把上一台机器的容器留在页面上
watch(hostId, () => {
  if (isMobile.value) void loadContainers()
})

// 从桌面切到手机时补拉一次：容器列表只存在于手机分支
watch(isMobile, (mobile) => {
  if (mobile && containerRows.value.length === 0) void loadContainers()
})

/** 这台主机一个状态字段都没同步下来（离线且没有概览数据）。 */
const hasAnyHostData = computed(() => {
  const target = currentHost.value
  if (!target) return false

  return !!(target.counts || target.version || target.daemon)
})

/**
 * 手机端的反馈态（五态）。
 *
 * - `loading`：主机列表还在加载；
 * - `error`：主机列表加载失败；
 * - `forbidden`：这台主机不在当前账号可见的主机列表里；
 * - `offline`：主机离线 —— **横幅形态**，页面内容照常展示（快照还要看）；
 * - `empty`：主机可见，但一条状态数据都没同步下来。
 *
 * ⚠️ 容器列表的失败**不算**页面级反馈态：上半部分的性能与 Docker 情况
 * 仍然有值，整页替换会把要看的东西藏起来。
 */
const mobileState = computed<
  'loading' | 'error' | 'forbidden' | 'offline' | 'empty' | undefined
>(() => {
  if (host.loading && !currentHost.value) return 'loading'
  if (host.error) return 'error'
  if (!currentHost.value) return 'forbidden'
  if (currentHost.value.status === 'offline') return 'offline'
  if (!hasAnyHostData.value) return 'empty'

  return undefined
})

/**
 * 反馈态是否**整页替换**内容。
 *
 * ⚠️ `offline` 是唯一的例外：离线时页面上仍是「上次同步时的样子」，
 * 整页替换等于把用户要看的东西藏起来。
 */
const blockingState = computed(() => {
  const state = mobileState.value
  if (state === undefined || state === 'offline') return undefined

  return state
})

/** 反馈态的下一步：每一种都有一条走得通的路。 */
const stateAction = computed(() => {
  if (blockingState.value === 'error') {
    return {
      label: t('common.retry'),
      icon: 'i-carbon-renew',
      run: () => {
        void host.loadHosts()
      }
    }
  }

  if (blockingState.value === 'forbidden') {
    return {
      label: t('mobile.common.backToOverview'),
      icon: 'i-carbon-arrow-left',
      run: () => {
        void router.push('/overview')
      }
    }
  }

  return undefined
})


</script>

<template>

  <template v-if="isMobile">
    <!--
      页头：**主机名**当标题（这就是「这台机器」），副标题给状态与连接方式。
      ⚠️ 标题字号与其它手机页一致（`text-xl`）——先前这里用的是 `text-lg`，
      于是主机页比容器页 / 资源页矮一号，看着像另一个层级。
    -->
    <header class="mb-3 flex items-start justify-between gap-3">
      <div class="min-w-0">
        <h1 class="text-xl font-semibold text-content-strong break-all">
          {{ currentHost?.name ?? hostId }}
        </h1>
        <p class="mt-1 flex min-w-0 items-center gap-1.5 text-xs text-content-muted">
          <span class="app-chip shrink-0" :class="HOST_TONE_CHIP[mobileTone]">
            {{ mobileStatusLabel }}
          </span>
          <span class="min-w-0 truncate">{{ mobileTypeLabel }}</span>
        </p>
      </div>
      <MobileResourceMenu
        :label="`${currentHost?.name ?? hostId} · ${t('common.actions')}`"
        :actions="mobilePageActions"
      />
    </header>

    <!--
      离线横幅：**不整页替换**。
      快照里的计数与信息仍然要看得到，只是必须标清「这是什么时候的」。
    -->
    <MobileHostOfflineNotice
      v-if="mobileState === 'offline'"
      class="mb-3"
      :observed-at="mobileObservedClock"
      @retry="onRefresh"
    />

    <!-- 其余反馈态（loading / error / forbidden / empty / no-match）：整页替换。 -->
    <MobileStateBlock
      v-if="blockingState"
      :kind="blockingState"
      :description="blockingState === 'error' ? (host.error ?? undefined) : undefined"
      :action="stateAction"
    />

    <template v-else>
      <!--
        身份：**端点与观测时刻**。
        主机名与连接状态在页头，这里只留页头放不下的两行——
        端点可能很长（TCP + TLS），必须折行而不是截断。
      -->
      <section class="app-card px-4 py-3.5">
        <dl class="grid gap-2">
          <div v-if="currentHost?.endpoint" class="flex items-baseline gap-3">
            <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.col.endpoint') }}</dt>
            <dd class="min-w-0 flex-1 text-[13px] font-mono text-content-muted break-all">
              {{ currentHost.endpoint }}
            </dd>
          </div>
          <div class="flex items-baseline gap-3">
            <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('mobile.hosts.observed') }}</dt>
            <dd class="min-w-0 flex-1 text-[13px] text-content-body app-tabular">
              {{ mobileObservedClock || t('mobile.common.state.unknown') }}
            </dd>
          </div>
        </dl>
      </section>

      <!--
        **机器性能**（上半）：这台机器现在怎么样。
        ⚠️ 0.19.0 之后这里显示的是**真实读数**（与桌面概览页同组件同数据），
        不再是只有「核数 / 内存总量」的静态规格——后者在采不到读数时降级显示。
      -->
      <section class="app-card mt-3 px-4 py-3.5">
        <h2 class="text-sm font-semibold text-content-strong">{{ t('mobile.hosts.performance') }}</h2>

        <!--
          状态文案（与页脚、状态页同源）：说清这些数字**什么时候**的，
          以及**为什么是破折号**。

          ⚠️ **两种状态都给它**：有真实读数时是「多久前更新」，
          没有时是「需要 Agent / 暂未收到采样 / 更新失败」——
          后者正是降级态缺的那句「为什么」。
        -->
        <p class="mt-0.5 text-xs text-content-muted">{{ metricsStatusText }}</p>

        <!--
          「配置帮助」出口（批次 C2）：状态不正常时才出现，
          与桌面页脚浮层的 `needsHelp()` 同一口径。
        -->
        <MetricsHelpLink class="mt-1" />

        <!--
          真实读数：与桌面概览页**同一个组件**（`HostPerformanceCards`），
          手机上是单列。数值与桌面逐项一致。
        -->
        <HostPerformanceCards v-if="hasRealMetrics" class="mt-3" />

        <!--
          降级态：**没有真实读数**时（还没采到 / 需要 Agent / 查询失败），
          退回静态规格——上限也比一片破折号有用。
          ⚠️ 显示破折号而不是 0：0 是「确实没有」的意思。
        -->
        <dl v-else class="mt-3 grid gap-2">
          <div
            v-for="row in hostCapacityRows"
            :key="row.label"
            class="flex items-baseline gap-3"
          >
            <dt class="w-20 shrink-0 text-xs text-content-muted">{{ row.label }}</dt>
            <dd
              class="min-w-0 flex-1 text-[13px] break-all"
              :class="row.value === MISSING ? 'text-content-faint' : 'text-content-body'"
            >
              {{ row.value }}
            </dd>
          </div>
        </dl>

        <!--
          降级态的补充说明：**这两行是静态规格**，不是实时占用。
          ⚠️ 措辞不能再说「Docker API 不提供宿主机级实时占用」——
          0.19 之后平台本地采集与 Agent 都已提供真实读数，
          那句话会让用户以为这台机器采不到性能（这正是批次 A1 要纠正的「假话」）。
        -->
        <p v-if="!hasRealMetrics" class="mt-2 text-xs text-content-faint">
          {{ t('mobile.hosts.performanceHint') }}
        </p>

        <!--
          **规格**三行（操作系统 / 架构 / 内核）：**常驻**。
          它们描述的是「这台机器是什么」，不是「它现在怎么样」——
          与有没有采到性能读数无关，所以不参与上面那套取舍。
        -->
        <dl class="mt-3 grid gap-2">
          <div
            v-for="row in hostSpecRows"
            :key="row.label"
            class="flex items-baseline gap-3"
          >
            <dt class="w-20 shrink-0 text-xs text-content-muted">{{ row.label }}</dt>
            <dd
              class="min-w-0 flex-1 text-[13px] break-all"
              :class="row.value === MISSING ? 'text-content-faint' : 'text-content-body'"
            >
              {{ row.value }}
            </dd>
          </div>
        </dl>
      </section>

      <!--
        **Docker 情况**（上半）：引擎版本、存储驱动、运行时与四类资源占用。
        四个计数磁贴点击直达对应资源页；计数缺失时显示「—」而不是 0
        （0 会被读成「真的没有」）。
      -->
      <section class="app-card mt-3 px-4 py-3.5">
        <h2 class="text-sm font-semibold text-content-strong">{{ t('mobile.hosts.docker') }}</h2>
        <p class="mt-0.5 text-xs text-content-muted">{{ t('mobile.hosts.dockerHint') }}</p>

        <div class="mt-2.5 grid grid-cols-2 gap-2">
          <button
            v-for="r in resources"
            :key="r.key"
            type="button"
            class="app-card app-card-interactive flex min-h-11 flex-col items-start gap-0.5 px-3 py-2.5 text-left"
            :title="missingHint"
            @click="goResource(r.key)"
          >
            <span class="flex w-full items-center gap-1.5">
              <span class="text-sm text-content-faint" :class="r.icon" aria-hidden="true" />
              <span class="min-w-0 flex-1 text-xs text-content-muted app-truncate">{{ r.label }}</span>
            </span>
            <span
              class="text-xl font-semibold leading-none app-tabular"
              :class="countOf(r.key) == null ? 'text-content-faint' : 'text-content-strong'"
            >
              {{ countOf(r.key) ?? MISSING }}
            </span>
          </button>
        </div>

        <!--
          容器状态明细：运行 / 停止 / 健康 / 不健康。
          四个数回答的是不同的问题（有没有挂掉的、服务还活着吗），
          所以单独一行列出，不塞进磁贴里挤成一团。
        -->
        <ul v-if="containerBreakdown" class="mt-3 grid grid-cols-2 gap-x-3 gap-y-1.5">
          <li
            v-for="item in containerBreakdown"
            :key="item.key"
            class="flex items-center gap-1.5"
          >
            <span class="shrink-0 text-xs leading-none" :class="[item.icon, item.tone]" aria-hidden="true" />
            <span class="text-xs font-semibold app-tabular text-content-body">{{ item.value }}</span>
            <span class="min-w-0 truncate text-xs text-content-muted">{{ item.label }}</span>
          </li>
        </ul>

        <!-- 镜像层占用的磁盘空间：只给大小，单位自带语义 -->
        <p v-if="imagesDiskUsage" class="mt-3 flex items-center gap-1.5 text-xs text-content-muted">
          <span class="i-carbon-data-base shrink-0 text-sm text-content-faint" aria-hidden="true" />
          <span class="app-tabular">{{ imagesDiskUsage }}</span>
        </p>

        <!--
          引擎与安全：分组行。
          值允许折行而不是截断——存储驱动、插件列表这些值本来就长。
        -->
        <div v-for="group in dockerGroups" :key="group.title ?? '_'" class="mt-3 first:mt-0">
          <h3 v-if="group.title" class="mb-1 text-xs font-medium text-content-muted">
            {{ group.title }}
          </h3>
          <dl class="grid gap-2">
            <div
              v-for="row in group.rows"
              :key="row.label"
              class="border-b border-dashed border-line-subtle pb-2 last:border-0 last:pb-0"
            >
              <dt class="text-xs text-content-muted">{{ row.label }}</dt>
              <dd
                class="mt-0.5 text-[13px] font-mono break-all"
                :class="row.value === MISSING ? 'text-content-faint' : 'text-content-body'"
              >
                {{ row.value }}
              </dd>
            </div>
          </dl>
        </div>

        <!--
          全部资源入口：镜像 / 卷 / 网络 / 编排的完整清单在资源页。
          ⚠️ `min-w-11`：宽度不足 44px（实测 42×44）——
          高度达标了，宽度还差一点，于是它在 44px 的尺子上仍然不合格。
        -->
        <RouterLink
          :to="{ name: 'host-resources', params: { hostId } }"
          class="mt-3 inline-flex min-h-11 min-w-11 items-center gap-1 text-xs text-brand-600 dark:text-brand-400"
        >
          {{ t('mobile.resources') }}
          <span class="i-carbon-chevron-right" aria-hidden="true" />
        </RouterLink>
      </section>

      <!--
        **容器列表**（下半）：这台主机上跑着什么。
        只预览前 N 个——这一页回答的是「这台机器上有什么」，
        翻页 / 筛选 / 批量操作属于容器列表页（右上角「查看全部容器」）。
      -->
      <section class="app-card mt-3 px-4 py-3.5">
        <div class="flex items-center justify-between gap-2">
          <h2 class="text-sm font-semibold text-content-strong">{{ t('nav.containers') }}</h2>
          <RouterLink
            :to="{ name: 'host-containers', params: { hostId } }"
            class="inline-flex min-h-11 shrink-0 items-center text-xs text-brand-600 dark:text-brand-400"
          >
            {{ t('mobile.hosts.allContainers') }} ›
          </RouterLink>
        </div>
        <!--
          命中数：**只在拿到结果时显示**。
          ⚠️ 加载中与失败时都显示「命中 0 项」会被读成「这台机器没有容器」——
          而真相是「还没查到 / 查不到」；容器一张都没有时下面另有空态说明。
        -->
        <p
          v-if="!containersLoading && !containersError && containerTotal > 0"
          class="mt-0.5 text-xs text-content-muted"
        >
          {{ t('mobile.containers.results', { count: containerTotal }) }}
        </p>

        <p v-if="containersLoading" class="mt-3 text-xs text-content-faint">{{ t('common.loading') }}</p>
        <p v-else-if="containersError" class="mt-3 text-xs text-status-down">{{ containersError }}</p>
        <p v-else-if="containerRows.length === 0" class="mt-3 text-xs text-content-muted">
          {{ t('mobile.hosts.noContainers') }}
        </p>

        <!--
          ⚠️ **`grid-cols-1` 不是可省**：单列 `grid` 的隐式轨道是 `auto`，
          尺寸按 max-content 算 ⇒ 容器名越长，轨道越宽 ⇒
          里面的 `truncate` 失去作用（`truncate` 要的是**被约束**的宽度），
          内容于是溢出到卡片外（实测 320 视口：281 > 254，超 27px）。
          `grid-cols-1` = `minmax(0, 1fr)`，轨道宽度等于容器宽度，`truncate` 才生效。
        -->
        <ul v-else class="mt-2 grid grid-cols-1 gap-1">
          <li v-for="row in containerRows" :key="row.id" class="min-w-0">
            <button
              type="button"
              class="flex min-h-11 w-full flex-col gap-0.5 rounded-lg px-2 py-1.5 text-left hover:bg-surface-card-hover"
              @click="openContainer(row)"
            >
              <span class="flex min-w-0 items-center gap-2">
                <span class="min-w-0 flex-1 truncate text-sm text-content-strong">{{ row.name }}</span>
                <ContainerStatusBadge :status="row.state" :dot="false" />
              </span>
              <span class="min-w-0 truncate text-xs text-content-muted">{{ row.image }}</span>
            </button>
          </li>
        </ul>
      </section>

      <!-- 引擎自报的告警：单独成块，样式上区别于普通信息卡 -->
      <div
        v-if="engineWarnings.length > 0"
        class="app-card mt-3 border-status-warn/40 bg-status-warn-soft/60 px-4 py-3"
      >
        <p class="flex items-center gap-2 text-sm font-semibold text-status-warn">
          <span class="i-carbon-warning-alt" aria-hidden="true" />
          {{ t('host.engine.warnings') }}
        </p>
        <ul class="mt-2 space-y-1 text-xs text-content-body">
          <li v-for="(warning, i) in engineWarnings" :key="i" class="break-all">{{ warning }}</li>
        </ul>
      </div>
    </template>
  </template>

  <template v-else>
  <div class="app-stack">
    <HostHero :host="currentHost" :host-id="hostId" @refresh="onRefresh" />

    <!--
      实时性能（主机性能展示改造 · 第一阶段）：页头与资源卡之间。

      ⚠️ **放在资源卡之前**：资源卡回答「这台机器上有多少东西」，
      实时性能回答「这台机器现在忙不忙」——后者是进入主机后最常问的第一个问题，
      埋在四张资源磁贴下面会让人以为这一页没有性能信息。

      三张摘要卡 + 短趋势；完整的时间轴在「状态」页（右上角「查看趋势」）。
    -->
    <SectionCard
      :title="t('hostMetrics.title')"
      :description="metricsStatusText"
    >
      <template #actions>
        <button
          type="button"
          class="flex items-center gap-0.5 text-xs text-brand-600 dark:text-brand-400 hover:underline"
          @click="goTrends"
        >
          {{ t('hostMetrics.trend') }}
          <span class="i-carbon-arrow-right" aria-hidden="true" />
        </button>
      </template>

      <HostPerformanceCards />
    </SectionCard>

    <!-- 四类资源：点击直达对应资源页 -->
    <div class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-4 gap-3">
      <ResourceTile
        v-for="r in resources"
        :key="r.key"
        :icon="r.icon"
        :label="r.label"
        :value="countOf(r.key)"
        :missing-hint="missingHint"
        @click="goResource(r.key)"
      >
        <!--
          容器磁贴的副信息是 2×2 明细（运行 / 停止 / 健康 / 不健康），排在数值**右侧**：
          左边是「一共多少」，右边是「分别什么状态」，横向读才连得起来。
        -->
        <template v-if="r.key === 'containers' && containerBreakdown" #side>
          <span class="grid grid-cols-2 gap-x-3 gap-y-1 border-l border-line-subtle pl-3">
            <span
              v-for="item in containerBreakdown"
              :key="item.key"
              class="flex min-w-0 items-center gap-1"
            >
              <span
                class="shrink-0 text-xs leading-none"
                :class="[item.icon, item.tone]"
                aria-hidden="true"
              />
              <span class="text-xs font-semibold app-tabular text-content-body">
                {{ item.value }}
              </span>
              <span class="app-truncate text-xs">{{ item.label }}</span>
            </span>
          </span>
        </template>

        <!-- 镜像磁贴：右侧只给大小（单位自带语义，不写「磁盘占用」） -->
        <template v-else-if="r.key === 'images' && imagesDiskUsage" #side>
          <span
            class="flex items-center gap-1.5 border-l border-line-subtle pl-3 text-xs text-content-muted"
          >
            <span class="i-carbon-data-base shrink-0 text-sm text-content-faint" aria-hidden="true" />
            <span class="whitespace-nowrap app-tabular">{{ imagesDiskUsage }}</span>
          </span>
        </template>
      </ResourceTile>
    </div>

    <!--
      信息卡：主机信息 / 引擎信息 / 仓库与安全三张，由 infoSections 驱动
      而不是写三段重复的 `dl`。

      ⚠️ **单列**：每个字段独占一行。两列网格在宽屏下会把「标签」与「值」拉到
      相距半屏的地方，读者得横跨半屏才能把它们配对——技术字段一多，这种扫描
      成本立刻变成负担。

      ⚠️ 值**允许折行**而不是截断：存储驱动、组件版本、镜像加速器这些值本来就长，
      截断等于没给（`overlayfs (driver-type:io.containerd.snapsh…` 就是这么来的）。
    -->
    <SectionCard
      v-for="(section, index) in infoSections"
      :key="section.key"
      :class="index > 0 ? 'app-section' : ''"
      :title="section.title"
      :description="section.description"
      density="dense"
    >
      <div v-for="group in section.groups" :key="group.title ?? '_'" class="mt-4 first:mt-0">
        <!-- 分组标题：同一张卡里区分内容层次（如「仓库与安全」） -->
        <h3 v-if="group.title" class="mb-1 text-xs font-medium text-content-muted">
          {{ group.title }}
        </h3>

        <dl>
          <!--
            标签定宽、值紧随其后（而非 justify-between 右对齐）：
            右对齐会让「标签」到「值」隔出几百像素，眼睛必须横跨整行才能把两者
            关联起来。这里按定义列表的常规形态排布。
          -->
          <div
            v-for="row in group.rows"
            :key="row.label"
            class="flex items-baseline gap-4 py-2.5 border-b border-dashed border-line-subtle last:border-0"
          >
            <dt class="w-24 sm:w-32 shrink-0 text-xs text-content-muted">{{ row.label }}</dt>
            <dd
              class="min-w-0 flex-1 text-[13px] font-mono break-words"
              :class="row.value === MISSING ? 'text-content-faint' : 'text-content-body'"
              :title="row.value === MISSING ? t('host.info.pending') : row.value"
            >
              {{ row.value }}
            </dd>
          </div>
        </dl>
      </div>

      <p
        v-if="section.key === lastPendingKey"
        class="mt-3 flex items-start gap-1.5 text-xs text-content-faint"
      >
        <span class="i-carbon-information shrink-0 mt-px" aria-hidden="true" />
        <span>{{ t('host.info.pending') }}</span>
      </p>
    </SectionCard>

    <!-- 引擎自报的告警：单独成块，样式上区别于普通信息卡 -->
    <div
      v-if="engineWarnings.length > 0"
      class="app-section rounded-lg border border-status-warn/40 bg-status-warn-soft/60 px-4 py-3"
    >
      <p class="flex items-center gap-2 text-sm font-semibold text-status-warn">
        <span class="i-carbon-warning-alt" aria-hidden="true" />
        {{ t('host.engine.warnings') }}
      </p>
      <ul class="mt-2 space-y-1 text-xs text-content-body">
        <li v-for="(warning, i) in engineWarnings" :key="i" class="break-words">{{ warning }}</li>
      </ul>
    </div>
  </div>
  </template>
</template>
