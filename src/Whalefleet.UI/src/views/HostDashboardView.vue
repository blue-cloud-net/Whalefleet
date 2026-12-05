<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import type { HostOverview } from '@/types/api'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { formatDateTime } from '@/utils/datetime'
import { useMobileLayout } from '@/composables/useMobileLayout'
import HostHero from '@/components/business/HostHero.vue'
import HostPerformanceCards from '@/components/business/HostPerformanceCards.vue'
import MobileResourceMenu from '@/components/common/MobileResourceMenu.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import MobileHostOfflineNotice from '@/components/business/MobileHostOfflineNotice.vue'
import { clockOf, resolveObservedAt } from '@/components/business/mobile-host-facts'
import { hostTone, HOST_TONE_CHIP, HOST_TONE_LABEL_KEY } from '@/utils/host-status'
import ResourceTile from '@/components/business/ResourceTile.vue'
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
const hostRows = computed<InfoRow[]>(() => {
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
    { label: t('host.info.kernel'), value: d?.kernelVersion ?? MISSING },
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
 * 手机端的信息分组。
 *
 * 与桌面的 `infoSections` 的差别：**三张卡恒在**（哪怕没有内容）。
 * 桌面上没有内容的卡直接不渲染，是因为桌面一屏放得下；
 * 手机上是**筛选器**，选中的那一组没内容时用户要看到「无匹配」而不是空白，
 * 所以没内容的组也必须能被选中。
 */
interface MobileSection {
  key: string
  title: string
  description: string
  groups: InfoGroup[]
}

const mobileSections = computed<MobileSection[]>(() => [
  {
    key: 'host',
    title: t('host.info.title'),
    description: t('host.info.hint'),
    groups: [{ rows: hostRows.value }]
  },
  {
    key: 'engine',
    title: t('host.engine.title'),
    description: t('host.engine.hint'),
    groups: engineGroups.value
  },
  {
    key: 'security',
    title: t('host.security.title'),
    description: t('host.security.hint'),
    groups: [{ rows: securityRows.value }]
  }
])

/** 选中的分组；`null` = 全部都看。 */
const mobileSectionKey = ref<string | null>(null)

/** 分组筛选 chips：标题来自三张卡自己的标题，不另造一套文案。 */
const mobileSectionChips = computed(() =>
  mobileSections.value.map((section) => ({ key: section.key, label: section.title }))
)

/** 当前选中的分组（`null` = 全部）。 */
const mobileSelectedSection = computed(
  () => mobileSections.value.find((section) => section.key === mobileSectionKey.value) ?? null
)

/** 手机端要渲染的分组：选了哪组就只渲染那组，否则三组都渲染。 */
const mobileVisibleSections = computed(() =>
  mobileSectionKey.value
    ? mobileSelectedSection.value
      ? [mobileSelectedSection.value]
      : []
    : mobileSections.value
)

/**
 * 一行算不算「有数据」。
 *
 * ⚠️ 占位符「—」表示的是「守护进程没给这一项」（**未同步**），
 * 不是「这台机器没有这项」。两者混算的话每组恒有几行，
 * 「无匹配」这一态就永远出不来。
 */
function isFilledRow(row: InfoRow): boolean {
  return row.value !== MISSING && row.value.trim() !== ''
}

/** 当前可见的**有效行数**：选了分组就只看那一组，否则三组都算。 */
const mobileVisibleRows = computed(() => {
  const sections = mobileSectionKey.value ? [mobileSelectedSection.value] : mobileSections.value

  return sections.reduce(
    (total, section) => {
      if (!section) return total
      return (
        total +
        section.groups.reduce((sum, group) => sum + group.rows.filter(isFilledRow).length, 0)
      )
    },
    0
  )
})

/** 这台主机一个状态字段都没同步下来（离线且没有概览数据）。 */
const hasAnyHostData = computed(() => {
  const target = currentHost.value
  if (!target) return false

  return !!(target.counts || target.version || target.daemon)
})

/**
 * 手机端的反馈态（六态）。
 *
 * - `loading`：主机列表还在加载；
 * - `error`：主机列表加载失败；
 * - `forbidden`：这台主机不在当前账号可见的主机列表里；
 * - `offline`：主机离线 —— **横幅形态**，页面内容照常展示（快照还要看）；
 * - `empty`：主机可见，但一条状态数据都没同步下来；
 * - `no-match`：选中的信息分组在这台主机上没有数据。
 */
const mobileState = computed<
  'loading' | 'error' | 'forbidden' | 'offline' | 'empty' | 'no-match' | undefined
>(() => {
  if (host.loading && !currentHost.value) return 'loading'
  if (host.error) return 'error'
  if (!currentHost.value) return 'forbidden'
  if (currentHost.value.status === 'offline') return 'offline'
  if (mobileSectionKey.value && mobileVisibleRows.value === 0) return 'no-match'
  if (!hasAnyHostData.value && mobileVisibleRows.value === 0) return 'empty'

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

  if (blockingState.value === 'no-match') {
    return {
      label: t('mobile.common.clearFilters'),
      icon: 'i-carbon-filter-remove',
      run: () => {
        mobileSectionKey.value = null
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

/**
 * 切换主机时清掉分组筛选。
 *
 * 否则会拿着上一台主机的筛选去看下一台——选中的分组在新主机上多半没内容，
 * 用户看到的是一片空白，还以为这台主机什么都不知道。
 */
watch(hostId, () => {
  mobileSectionKey.value = null
})

</script>

<template>

  <template v-if="isMobile">
    <header class="mb-3 flex items-start justify-between gap-3">
      <div class="min-w-0">
        <h1 class="text-lg font-semibold text-content-strong app-truncate">
          {{ t('nav.hostDashboard') }}
        </h1>
        <p class="mt-0.5 text-xs text-content-muted app-truncate">
          {{ currentHost?.name ?? hostId }}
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
        主机身份：名称 + 状态药丸 + 连接方式 + 端点。
        窄屏上一行放不下「名称 + 药丸 + 类型 + 端点」，所以端点单独一行并折行。
      -->
      <section class="app-card px-4 py-3.5">
        <div class="flex items-start justify-between gap-2">
          <h2 class="min-w-0 flex-1 break-all text-base font-semibold text-content-strong">
            {{ currentHost?.name ?? hostId }}
          </h2>
          <span class="app-chip shrink-0" :class="HOST_TONE_CHIP[mobileTone]">
            {{ mobileStatusLabel }}
          </span>
        </div>

        <dl class="mt-2.5 grid gap-1.5">
          <div class="flex items-baseline gap-3">
            <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.form.type') }}</dt>
            <dd class="min-w-0 flex-1 text-[13px] text-content-body break-all">
              {{ mobileTypeLabel }}
            </dd>
          </div>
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
        资源概览：四个计数磁贴，**双列**。
        触控目标 ≥ 44px（`min-h-11`），点击直达对应资源页；
        计数缺失时显示「—」而不是 0（0 会被读成「真的没有」）。
      -->
      <section class="app-card mt-3 px-4 py-3.5">
        <h2 class="text-sm font-semibold text-content-strong">{{ t('mobile.resources') }}</h2>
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
      </section>

      <!--
        分组筛选：主机信息 / 引擎信息 / 仓库与安全。
        手机上三张卡纵向堆起来很长，所以给一组可横滑的 chips 切换看哪一张；
        选中的那组没内容时显示「无匹配」，而不是一片空白。
      -->
      <div class="app-card mt-3 px-1 py-1">
        <div class="-mx-1 flex gap-1.5 overflow-x-auto px-1 pb-1">
          <button
            v-for="chip in mobileSectionChips"
            :key="chip.key"
            type="button"
            class="min-h-11 shrink-0 rounded-md border px-3 text-xs transition-colors"
            :class="
              mobileSectionKey === chip.key
                ? 'border-transparent bg-brand-500/10 text-brand-600 dark:text-brand-400'
                : 'border-line-subtle text-content-muted'
            "
            @click="mobileSectionKey = mobileSectionKey === chip.key ? null : chip.key"
          >
            {{ chip.label }}
          </button>
        </div>
      </div>

      <!--
        信息卡：每组一张，标题用**该组自己的** i18n key
        （主机信息 / 引擎信息 / 仓库与安全），不另造一个统称。
        值允许折行而不是截断：存储驱动、插件列表这些值本来就长。
      -->
      <section v-for="section in mobileVisibleSections" :key="section.key" class="app-card mt-3 px-4 py-3.5">
        <h2 class="text-sm font-semibold text-content-strong">{{ section.title }}</h2>
        <p class="mt-0.5 text-xs text-content-muted">{{ section.description }}</p>

        <div v-for="group in section.groups" :key="group.title ?? '_'" class="mt-3 first:mt-0">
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
