<script setup lang="ts">
import { AGENT_STATE_LABELS } from '@/utils/agent-status'
import { computed, ref } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { listAdminHosts } from '@/api/host'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useAuthStore } from '@/stores/auth'
import { useHostStore } from '@/stores/host'
import { groupLabel } from '@/utils/group-display'
import { hostTone, HOST_TONE_CHIP, HOST_TONE_LABEL_KEY, HOST_TONE_RAIL } from '@/utils/host-status'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import type { AdminHostSummary, HostOverview, HostCounts } from '@/types/api'
import StatusDot from '@/components/common/StatusDot.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceMenu, { type MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import HostFormDialog from '@/components/business/HostFormDialog.vue'

/**
 * 主机卡片：总览页（桌面）与总览页 / 主机管理页（移动端）共用。
 *
 * ## 两种形态
 * - **桌面**：一条长行（名称 / 类型 / 端点 / 版本 / 标签 / 四个资源磁贴 / 状态药丸 / 行内动作）。
 * - **移动端（0.20.0 A6-1）**：一张摘要卡，只给五件事——
 *   **名称 / 连接状态 / 连接方式 / 分组 / 观测时间**。
 *   窄屏上塞不下磁贴与端点全文，硬塞的结果是每样都看不清。
 *
 * 移动端形态是设计稿 `docs/v0.20.0/prototype/04-hosts.html` 的「主机卡片」。
 */

/**
 * 期望的离线快照结构（**后端尚未交付**，见本次交付报告的「跨代理请求」）。
 *
 * 0.19.0 规划过的「主机离线快照」（最后已知资源列表 + 观测时间）在本仓库里
 * **没有任何结构**——后端没有字段、前端没有类型。因此这里只能**按约定读**：
 * 字段不存在时一律走「无快照」分支（显示「状态未知」、不写 0、不留空白），
 * **绝不在 mock 里编一个时间戳当快照**。
 */
interface HostOfflineSnapshot {
  /** 最后已知状态的观测时刻（ISO 8601） */
  observedAt?: string | null
  /** 最后已知状态的资源计数 */
  counts?: {
    containers?: number | null
    containersRunning?: number | null
  } | null
}

const props = withDefaults(
  defineProps<{
    host: HostOverview
    /** 行菜单动作（移动端「主机管理」页用）；不给就只留一个箭头 */
    actions?: MobileResourceAction[]
    /** 观测时刻的覆盖值（ISO 8601）：主机管理页用自己的探测时刻 */
    observedAt?: string | null
    /** 分组名的覆盖值：主机管理页有自己那份分组列表，不必绕回 store */
    groupName?: string
    /** 点卡片主体是否进入该主机的资源入口；主机管理页关掉，改由外部处理 */
    enterOnActivate?: boolean
    /** 是否处于批量选择态 */
    selecting?: boolean
    /** 批量选择态下是否已选中 */
    selected?: boolean
  }>(),
  {
    /**
     * ⚠️ **必须显式给默认值 `true`**。
     *
     * Vue 的 **Boolean 缺省转换**：`?: boolean` 的 prop 在**没传**时会被转成 `false`
     * （不是 `undefined`）。而 `onActivate()` 判的是 `props.enterOnActivate !== false`，
     * 于是「没传」与「显式传 false」**不可区分** ⇒ 概览页（不传这个 prop）
     * 的手机主机卡**点了没反应**：既不跳转，也没有 `aria-label`。
     *
     * 给了默认值之后：概览页＝进入该主机，主机管理页显式传 `false`＝切选区 / 打开编辑，
     * 两种语义都恢复成各自本来的意思。
     */
    enterOnActivate: true
  }
)

const emit = defineEmits<{ activate: [] }>()

const router = useRouter()
const isMobile = useMobileLayout()
const { t } = useI18n()
const auth = useAuthStore()
const hostStore = useHostStore()

/** 编辑对话框（与「主机管理」页 HostsView 用的是同一个 `HostFormDialog`，`isEdit` 模式）。 */
const editorVisible = ref(false)
/** 编辑目标；null = 新建。本卡片只做编辑，因此恒为非 null 的 `AdminHostSummary`。 */
const editingHost = ref<AdminHostSummary | null>(null)
/** 正在取管理端数据：期间按钮转圈，避免连点开出两个对话框 */
const loadingEditor = ref(false)

/** 分组下拉的选项（store 的 `groups` 由 `loadHosts()` 一并拉取，与 HostsView 同源） */
const groupOptions = computed(() =>
  hostStore.groups.map((group) => ({ id: group.id, name: group.name }))
)

/**
 * 资源计数：由 store 的 `loadHostDetails()` 从单台概览端点（`POST /hosts/{hostId}/overview`）补齐。
 * 列表端点刻意不带计数，因此刚进页面时短暂为空 → 显示「—」。
 */
const stats = computed(() => [
  { key: 'containers', label: t('nav.containers'), icon: 'i-carbon-cube' },
  { key: 'images', label: t('nav.images'), icon: 'i-carbon-archive' },
  { key: 'volumes', label: t('nav.volumes'), icon: 'i-carbon-data-volume' },
  { key: 'networks', label: t('nav.networks'), icon: 'i-carbon-network-3' }
])

/**
 * 磁贴数值。
 *
 * 容器磁贴显示「运行 / 总数」而不是总数：单看 `37` 无法判断这台机器是不是已经挂了
 * 一大半容器，`12/37` 一眼就能看出来。运行数缺失时（离线主机 / 旧版后端响应）
 * 退回只显示总数，**绝不**拼出 `undefined/37`。
 */
function statValue(key: string): string {
  const counts = props.host.counts
  if (!counts) return '—'

  if (key === 'containers') {
    return typeof counts.containersRunning === 'number'
      ? `${counts.containersRunning}/${counts.containers}`
      : String(counts.containers)
  }

  const value = counts[key as keyof HostCounts]

  return typeof value === 'number' ? String(value) : '—'
}

/** 磁贴 tooltip：把「12/37」展开成完整语义，屏幕阅读器与悬停都能读到 */
function statTitle(key: string): string {
  const counts = props.host.counts
  if (!counts || key !== 'containers') return ''

  return t('host.counts.runningTotal', {
    running: counts.containersRunning,
    total: counts.containers
  })
}

/** 状态语义：ok / down / idle，配色与文案统一从 utils/host-status 取 */
const tone = computed(() => hostTone(props.host.status))

const statusLabel = computed(() => t(HOST_TONE_LABEL_KEY[tone.value]))

const typeIcon = computed(() =>
  props.host.type === 'socket' ? 'i-carbon-terminal' : 'i-carbon-cloud-satellite'
)

/**
 * 连接方式（移动端摘要的「连接」行）。
 *
 * - socket → 「本地 Docker socket」；
 * - tcp → 「TCP + 端点原文」（端点就是连接方式的一部分，单独列出来没有意义）；
 * - agent → 「Agent 接入」。
 *
 * ⚠️ **端点原文可能很长**（TLS 场景下的 `tcp://…:2376` 加凭据提示），
 * 因此由卡片用 `break-all` 折行，而不是截断成看不出端点的样子。
 */
const connectionLabel = computed(() => {
  const host = props.host

  if (host.type === 'agent') return t('mobile.hosts.connectionType.agent')
  if (host.type === 'socket') return t('mobile.hosts.connectionType.socket')

  const endpoint = host.endpoint?.trim()

  return endpoint ? `${t('mobile.hosts.connectionType.tcp')} ${endpoint}` : t('mobile.hosts.connectionType.tcp')
})

/**
 * 所属分组（移动端摘要的「分组」行）。
 *
 * 分组名取自 store 的 `groups`（与列表同源）；分组不存在（被删了）时按「未分组」处理——
 * 与 `stores/host.ts` 的 `groupedHosts` 口径一致（找不到归属的主机归「未分组」）。
 */
const groupName = computed(() => {
  if (props.groupName) return props.groupName

  const group = hostStore.groups.find((item) => item.id === props.host.groupId)

  return group ? groupLabel(group, t) : t('host.group.ungrouped')
})

/** 字节单位走 i18n：与镜像 / 卷体积的展示口径一致。 */
const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/**
 * 「机器性能」摘要：CPU 核数 · 内存总量。
 *
 * ⚠️ **两者都是静态规格，不是当前占用**：Docker Engine API 没有宿主机级实时指标端点
 * （`/info` 只给 `NCPU` / `MemTotal` 这样的上限）。写成「当前 CPU 8%」就是编数据。
 *
 * 拿不到时（离线主机 / 详情还没回来）给占位符「—」，**不写 0**——
 * 0 会被读成「这台机器没有内存」。
 */
const performanceLabel = computed(() => {
  const daemon = props.host.daemon
  const parts: string[] = []

  if (daemon && daemon.cpuCount > 0) {
    parts.push(t('mobile.hosts.cpuCores', { count: daemon.cpuCount }))
  }
  if (daemon && daemon.memoryBytes > 0) {
    parts.push(formatBytes(daemon.memoryBytes, byteUnits.value))
  }

  return parts.length > 0 ? parts.join(' · ') : '—'
})

/**
 * 「Docker 情况」摘要：引擎版本 · 容器运行/总数。
 *
 * 容器数用「运行 / 总数」而不是单一个数：只看总数看不出这台机器是不是已经挂了一半容器。
 */
const dockerLabel = computed(() => {
  const parts: string[] = []
  const version = props.host.version?.version
  const counts = props.host.counts

  if (version) parts.push(version)
  if (counts) {
    parts.push(
      t('mobile.hosts.containersRunning', {
        running: counts.containersRunning,
        total: counts.containers
      })
    )
  }

  return parts.length > 0 ? parts.join(' · ') : '—'
})

/**
 * 有没有「机器性能」这一行可显示。
 *
 * ⚠️ **没有就不画这一行**，而不是画一行「—」：
 * 主机管理页的卡片来自管理端摘要（`AdminHostSummary`），那里**没有** `daemon`，
 * 三台主机各挂一行破折号 ⇒ 整页都是「—」，看着像功能坏了。
 */
const hasPerformance = computed(() => {
  const daemon = props.host.daemon

  return !!daemon && (daemon.cpuCount > 0 || daemon.memoryBytes > 0)
})

/** 有没有「Docker 情况」这一行可显示（版本或计数任一存在即可）。 */
const hasDocker = computed(() => !!props.host.version?.version || !!props.host.counts)

/**
 * 观测时刻（移动端摘要的「观测」行）。
 *
 * ## 取值顺序（**只认真实存在的时间戳**）
 * 1. `observedAt`（外部传入）：主机管理页用它自己的探测时刻；
 * 2. `lastObservedAt`：后端为每台主机下发的「最近一次观测时刻」（**字段尚未交付**，见跨代理请求）；
 * 3. `snapshot.observedAt`：离线快照里的观测时刻（同样尚未交付）；
 * 4. `agentLastSeenAt`：Agent 主机最后一次被 Agent 服务端看到的时间（现有契约里已有）；
 * 5. 主机列表的同步时间：**在线**主机的连通性探测就是那次列表请求做的，
 *    请求完成的时刻就是这次观测的时刻——它是真实的，不是编出来的。
 *
 * ## 拿不到时
 * 离线且没有任何快照 → 「状态未知」。
 * **不写 0、不留空白**：0 会被读成「这台机器确实没有容器」，而真相是「不知道」。
 */
const effectiveObservedAt = computed<string | null>(() => {
  if (props.observedAt) return props.observedAt

  const host = props.host as HostOverview & {
    lastObservedAt?: string | null
    snapshot?: HostOfflineSnapshot | null
  }

  if (host.lastObservedAt) return host.lastObservedAt
  if (host.snapshot?.observedAt) return host.snapshot.observedAt
  if (props.host.agentLastSeenAt) return props.host.agentLastSeenAt

  return props.host.status === 'online' ? hostStore.lastSyncedAt : null
})

/**
 * 「观测」行的文案。
 *
 * 在线主机只给时刻（设计稿是「14:36」）；离线主机给「最后观测 14:32」——
 * 离线时那次观测指的是**最后一次拿到好数据**的时刻，与「刚探测到它连不上」不是一回事。
 */
const observedLabel = computed(() => {
  const at = effectiveObservedAt.value
  if (!at) return t('mobile.common.state.unknown')

  const clock = clockOf(at)

  return props.host.status === 'offline' ? t('mobile.hosts.lastObserved', { time: clock }) : clock
})

/**
 * 观测时刻只显示到分钟（设计稿是「14:36」）。
 *
 * ⚠️ 仓库里 `utils/datetime.ts` 只有到秒的 `formatTime()`，而这里要的是到分钟；
 * 本函数**刻意就地实现**而不去改那个工具文件——并行改动不该由本线顺手带过。
 */
function clockOf(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''

  const hours = String(date.getHours()).padStart(2, '0')
  const minutes = String(date.getMinutes()).padStart(2, '0')

  return `${hours}:${minutes}`
}

/**
 * 进入该主机的概览页，切换为主机作用域（整行点击时触发）。
 *
 * ⚠️ 手机端进的是**主机详情页**（`host-dashboard`）：它的上半是机器性能与
 * Docker 情况、下半是这台主机的容器列表——「这台机器怎么样」和
 * 「它上面跑着什么」在一屏里答完。
 * 资源入口页（`host-resources`）仍在详情页与底栏「资源」里可达。
 */
function enter() {
  router.push({ name: 'host-dashboard', params: { hostId: props.host.id } })
}

/** 跳转状态图页；总览卡片的「详情 / 状态图」按钮与该页面复用同一组件 */
function openStatus() {
  router.push({ name: 'host-status', params: { hostId: props.host.id } })
}

/**
 * 卡片主体被点中。
 *
 * 移动端卡片既可能是「进入该主机的资源入口」（总览页），也可能是「选中它」
 * （主机管理页的批量选择）——后者由外部通过 `activate` 事件接管，
 * 因此这里只负责**通知外部**，再按 `enterOnActivate` 决定要不要自己导航。
 */
function onActivate() {
  emit('activate')

  if (props.enterOnActivate !== false) enter()
}

/**
 * 打开编辑对话框。
 *
 * ⚠️ **必须先取 `listAdminHosts()`，不能拿卡片上的 `HostOverview` 顶替**：
 * 表单要显示**认证方式**（`authKind`）与所属分组，而 `HostOverview` 里没有 `authKind`。
 * 拿摘要硬凑会把 TLS / Basic 的主机显示成「无认证」，保存时更会把它已有的凭据清掉
 * （`clearCredentials`）。管理端列表是唯一带 `authKind` 的来源。
 *
 * 主键按**主机名**对齐：`HostOverview.id` 就是主机名，与 `AdminHostSummary.name` 同一标识。
 */
async function editHost(): Promise<void> {
  if (loadingEditor.value) return

  loadingEditor.value = true
  try {
    const target = (await listAdminHosts()).find((item) => item.name === props.host.name)

    // 卡片还在列表里、管理端却没有：只可能是两次请求之间被删了，如实说明而不是开空表单
    if (!target) {
      ElMessage.error(t('host.hero.notFound'))
      return
    }

    editingHost.value = target
    editorVisible.value = true
  } catch {
    // 失败提示由全局拦截器统一给出，这里保持卡片原样（不开一个字段全空的表单）
  } finally {
    loadingEditor.value = false
  }
}

/**
 * 保存成功后重拉列表：端点、启用状态与所属分组都可能已变。
 *
 * 走 store 而不是让父组件重新加载：`HostCard` 的数据源就是这份 store，
 * 重拉后卡片会自己更新，无需把事件一路冒泡到视图层。
 */
async function onHostSaved(): Promise<void> {
  editorVisible.value = false
  editingHost.value = null
  await hostStore.loadHosts()
}

/** 紧凑元信息：OS/Arch 与 Docker 版本；缺失时不渲染，避免塌版。
 *
 * ⚠️ **不再有「已运行 x」**：Docker Engine API 不提供守护进程启动时刻，
 * 旧字段算出来恒为 0 秒；0.6.0 直接删除而不换口径。
 */
const metaItems = computed(() => {
  const v = props.host.version
  const items: string[] = []
  if (v?.os) items.push(v.arch ? `${v.os}/${v.arch}` : v.os)
  if (v?.version) items.push(`Docker ${v.version}`)
  return items
})

/** 标签 chips：最多显示 3 个，其余折成「+N」——行高必须稳定，否则整个列表会跳。 */
const visibleTags = computed(() => (props.host.tags ?? []).slice(0, 3))
const extraTagCount = computed(() => Math.max((props.host.tags?.length ?? 0) - 3, 0))

/** 键盘可达性：div 不能像 button 一样默认响应 Enter/Space */
function onKeydown(e: KeyboardEvent) {
  if (e.key === 'Enter' || e.key === ' ') {
    e.preventDefault()
    enter()
  }
}
</script>

<template>
  <!--
    移动端主机卡（0.20.0 A6-1，设计稿 04-hosts）：
    名称 + 状态药丸一行，下面是「连接 / 分组 / 观测」三行摘要。

    ⚠️ 整张卡片是一个 **button**（触控目标 ≥ 44×44 CSS px），行菜单与它是**兄弟**
    而不是子节点——按钮里再套按钮是非法的 HTML，点起来也会互相冒泡。
  -->
  <article
    v-if="isMobile"
    class="app-card mobile-host-card"
    :class="{ 'mobile-host-card--selected': selected }"
  >
    <button
      type="button"
      class="mobile-host-card__body"
      :aria-label="enterOnActivate === false ? undefined : t('host.actions.enterLabel', { name: host.name })"
      :aria-pressed="selecting ? selected : undefined"
      @click="onActivate"
    >
      <!-- 批量选择态：勾选框在卡片主体左侧，与主体一起切换选区 -->
      <span v-if="selecting" class="mobile-host-card__check" aria-hidden="true">
        <span v-if="selected" class="i-carbon-checkmark" />
      </span>

      <span class="min-w-0 flex-1">
        <span class="flex items-start justify-between gap-2">
          <span class="min-w-0 flex-1 break-all text-sm font-semibold text-content-strong">
            {{ host.name }}
          </span>
          <span class="app-chip shrink-0" :class="HOST_TONE_CHIP[tone]">{{ statusLabel }}</span>
        </span>

        <span class="mt-2 grid gap-1 text-xs">
          <span class="flex gap-2">
            <span class="w-20 shrink-0 text-content-faint">{{ t('mobile.hosts.connection') }}</span>
            <span class="min-w-0 flex-1 break-all text-content-muted">{{ connectionLabel }}</span>
          </span>
          <span class="flex gap-2">
            <span class="w-20 shrink-0 text-content-faint">{{ t('mobile.hosts.group') }}</span>
            <span class="min-w-0 flex-1 break-all text-content-muted">{{ groupName }}</span>
          </span>
          <span class="flex gap-2">
            <span class="w-20 shrink-0 text-content-faint">{{ t('mobile.hosts.observed') }}</span>
            <span class="min-w-0 flex-1 break-words text-content-muted">{{ observedLabel }}</span>
          </span>
          <!--
            机器性能与 Docker 情况：概览页的第一判断是「这台机器还行不行」，
            光有名字与连接状态答不上来。标签列宽 `w-20` 是为了放得下「机器性能」四字。
            ⚠️ **没有数据就不画这一行**（管理端摘要里没有 `daemon` / `counts`）——
            画一行「—」只会被读成「这台机器没数据」，而不是「这里没取到」。
          -->
          <span v-if="hasPerformance" class="flex gap-2">
            <span class="w-20 shrink-0 text-content-faint">{{ t('mobile.hosts.performance') }}</span>
            <span class="min-w-0 flex-1 break-words text-content-muted">{{ performanceLabel }}</span>
          </span>
          <span v-if="hasDocker" class="flex gap-2">
            <span class="w-20 shrink-0 text-content-faint">{{ t('mobile.hosts.docker') }}</span>
            <span class="min-w-0 flex-1 break-words text-content-muted">{{ dockerLabel }}</span>
          </span>
        </span>
      </span>
    </button>

    <!--
      行菜单：主机管理页给的是「编辑 / 标签 / 启停 / 删除」这类**作用于当前卡片**的动作；
      总览页不给动作，只留一个箭头（点卡片主体就是进入该主机的资源入口）。
    -->
    <MobileResourceMenu
      v-if="!selecting && actions && actions.length > 0"
      :label="`${host.name} · ${t('common.actions')}`"
      :actions="actions"
    />
    <span v-else-if="!selecting" class="i-carbon-chevron-right shrink-0 text-content-faint" aria-hidden="true" />
  </article>

  <!--
    长条形主机条目：整行可点进入主机。
    行内按钮用 @click.stop 阻止冒泡，避免触发整行导航。
  -->
  <div
    v-else
    role="button"
    tabindex="0"
    :aria-label="t('host.actions.enterLabel', { name: host.name })"
    class="app-card app-card-interactive group relative overflow-hidden px-4 py-3.5 flex flex-wrap items-center gap-x-6 gap-y-3 cursor-pointer focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-500 focus-visible:ring-offset-2 focus-visible:ring-offset-surface-page"
    @click="enter"
    @keydown="onKeydown"
  >
    <!-- 左侧状态色条：整行的状态一目了然，hover 时加亮 -->
    <span
      class="absolute left-0 top-0 bottom-0 w-1 transition-opacity duration-300 opacity-60 group-hover:opacity-100"
      :class="HOST_TONE_RAIL[tone]"
      aria-hidden="true"
    />

    <!-- 主机标识 -->
    <div class="min-w-0 flex-1 basis-56 pl-2">
      <div class="flex items-center gap-2">
        <StatusDot :status="host.status" size="md" />
        <h3 class="text-sm font-semibold text-content-strong app-truncate">
          {{ host.name }}
        </h3>
        <span class="app-chip shrink-0 bg-surface-sunken text-content-muted ring-line-subtle">
          <span class="text-xs" :class="typeIcon" />
          {{ host.type === 'agent' ? 'Agent' : host.type === 'socket' ? t('host.type.socket') : t('host.type.tcp') }}
        </span>
      </div>

      <p v-if="host.agentState" class="mt-1 text-xs text-content-muted">
        {{ t(AGENT_STATE_LABELS[host.agentState]) }}<span v-if="host.agentVersion"> · {{ host.agentVersion }}</span>
      </p>
      <p v-if="host.endpoint" class="mt-1 text-xs text-content-muted app-truncate font-mono" :title="host.endpoint">
        {{ host.endpoint }}
      </p>

      <!-- 版本：缺失时整行不渲染 -->
      <p v-if="metaItems.length > 0" class="mt-1 text-xs text-content-faint app-truncate">
        {{ metaItems.join(' · ') }}
      </p>

      <!--
        标签 chips（0.6.0）：最多 3 个 + 「+N」。
        ⚠️ 数量固定为「最多 3 个」而不是「有多少显示多少」：行高必须稳定，
        否则筛选后整张列表会跳动。
      -->
      <div v-if="visibleTags.length > 0" class="mt-1.5 flex flex-wrap items-center gap-1">
        <span
          v-for="tag in visibleTags"
          :key="tag.id"
          class="app-chip bg-surface-sunken text-content-muted ring-line-subtle"
        >
          <span
            class="h-1.5 w-1.5 rounded-full shrink-0"
            :style="{ backgroundColor: tag.color ?? 'var(--brand-500)' }"
            aria-hidden="true"
          />
          {{ tag.name }}
        </span>
        <span v-if="extraTagCount > 0" class="app-chip bg-surface-sunken text-content-faint">
          +{{ extraTagCount }}
        </span>
      </div>
    </div>

    <!--
      资源计数（占位）：每项「图标 + 数值 + 名称」竖排对齐。

      宽度按断点给两档：窄屏保持 w-16，否则四块 96px + 12px 间隔 = 420px 会把
      整行撑破（390px 视口下卡片横向溢出 11px）；宽屏才放到 w-24 让「数据卷」
      这类三字标签有足够留白（实测 64px 时内容区仅余 4px）。
    -->
    <div class="flex items-stretch gap-1.5 sm:gap-3 shrink-0">
      <div
        v-for="s in stats"
        :key="s.key"
        class="app-stat-tile w-16 sm:w-24 flex flex-col items-center justify-center gap-0.5 sm:gap-1"
        :title="statTitle(s.key)"
      >
        <span class="text-base sm:text-lg leading-none text-content-faint" :class="s.icon" />
        <span
          class="text-sm sm:text-base font-semibold leading-tight app-tabular text-content-body whitespace-nowrap"
        >
          {{ statValue(s.key) }}
        </span>
        <span class="text-xs leading-none text-content-faint">{{ s.label }}</span>
      </div>
    </div>

    <!-- 状态 + 行内操作 -->
    <div class="flex items-center gap-1.5 shrink-0 ml-auto">
      <span class="app-chip" :class="HOST_TONE_CHIP[tone]">
        {{ statusLabel }}
      </span>

      <!--
        操作按钮：常态半透明，hover 整行时才完全显形，保持列表干净。

        早先这里是三个按钮，其中「查看详情」与「状态图」**绑的是同一个 openStatus()**
        （详情本该指概览，而整行点击已经能进概览），属于纯粹的冗余，已删除。
      -->
      <div
        class="flex items-center gap-0.5 opacity-60 sm:opacity-0 sm:group-hover:opacity-100 transition-opacity duration-200 focus-within:opacity-100"
      >
        <!--
          ⚠️ **与其它列表页的行内动作同一套外观**（`appearance="outlined"`）：
          方形描边按钮（28×28、8px 圆角、1px 描边）。

          早先这里是两个裸图标（`text` + `!px-1.5`）：无边框、常态半透明、
          悬停整行才显形——放在别的页面的方框按钮旁边读起来像两套控件，
          而「没有描边」也让它们**不像能点的东西**。
          外观定义见 `components/common/row-action-style.ts`。

          ⚠️ `@click.stop` 仍然要留：卡片整行可点，按钮必须拦住冒泡。
        -->
        <IconActionButton
          v-if="auth.isAdmin"
          icon="i-carbon-edit"
          :label="t('host.actions.edit')"
          appearance="outlined"
          :loading="loadingEditor"
          @click.stop="editHost"
        />

        <IconActionButton
          icon="i-carbon-activity"
          :label="t('host.actions.status')"
          appearance="outlined"
          @click.stop="openStatus"
        />
      </div>

      <span class="i-carbon-arrow-right text-sm text-content-faint shrink-0" aria-hidden="true" />
    </div>
  </div>

  <!--
    编辑对话框刻意放在可点击行**外面**（因此本组件是双根的 Fragment）。
    `el-dialog` 的 `append-to-body` 默认是 false，遮罩会就地渲染在卡片的父节点里，
    于是「点遮罩关闭」的事件会冒泡到整行的 `@click="enter"`——
    表现为关掉对话框的同时被导航进那台主机。
  -->
  <HostFormDialog
    v-if="auth.isAdmin"
    v-model="editorVisible"
    :host="editingHost"
    :groups="groupOptions"
    @saved="onHostSaved"
  />
</template>

<style scoped>
/* hover 时的操作按钮显形依赖父级 group，此处仅补 group 声明 */

/**
 * 移动端主机卡。
 *
 * ⚠️ **触控目标 ≥ 44×44 CSS px**：卡片主体是按钮，`min-height: 44px` 钉死；
 * 行菜单按钮由 `MobileResourceMenu` 自己保证 44×44。
 *
 * ⚠️ **零横向溢出**：主体 `min-width: 0` + 摘要行 `break-all`，
 * 主机名再长也只在自己的行里折断，不会把整页撑出横向滚动。
 */
.mobile-host-card {
  display: flex;
  align-items: stretch;
  min-width: 0;
  gap: .25rem;
  padding: .375rem;
}

.mobile-host-card--selected {
  border-color: rgb(var(--brand-500));
}

.mobile-host-card__body {
  display: flex;
  flex: 1 1 auto;
  min-width: 0;
  min-height: 44px;
  align-items: flex-start;
  gap: .625rem;
  padding: .5rem;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: inherit;
  text-align: start;
}

.mobile-host-card__body:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
}

.mobile-host-card__check {
  display: grid;
  place-items: center;
  width: 1.25rem;
  height: 1.25rem;
  flex: none;
  margin-top: .125rem;
  border: 1px solid var(--border-strong);
  border-radius: var(--radius-sm);
}
</style>
