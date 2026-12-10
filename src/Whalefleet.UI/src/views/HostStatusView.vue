<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import { getHostDiskUsage } from '@/api/host'
import { useMobileLayout } from '@/composables/useMobileLayout'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import HostMetricsTrends from '@/components/business/HostMetricsTrends.vue'
import ContainerUsagePanel from '@/components/business/ContainerUsagePanel.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import MobileResourceMenu from '@/components/common/MobileResourceMenu.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import MobileHostOfflineNotice from '@/components/business/MobileHostOfflineNotice.vue'
import { clockOf, resolveObservedAt } from '@/components/business/mobile-host-facts'
import { hostTone, HOST_TONE_CHIP, HOST_TONE_LABEL_KEY } from '@/utils/host-status'
import { formatBytes } from '@/utils/container-status'
import type { ByteUnits } from '@/utils/container-status'
import type { HostDiskUsage } from '@/types/api'

/**
 * 主机「状态」页。
 *
 * 与概览页的职责切分：**概览 = 这台机器是谁（身份、端点、版本、资源数量）；
 * 状态 = 它现在怎么样（实时指标、近期事件）**。
 *
 * 早先这一页把「运行状态 + 四类资源计数 + 运行时长」又抄了一遍，与概览页几乎
 * 逐字重复，用户在侧栏点「状态」看到的还是那四个破折号。这里把那些搬回概览页，
 * 本页只保留真正属于「实时性」的两块。
 */
const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const host = useHostStore()
const isMobile = useMobileLayout()

const hostId = computed(() => String(route.params.hostId ?? ''))
const currentHost = computed(
  () => host.hosts.find((h) => h.id === hostId.value) ?? null
)

/**
 * 当前页签（桌面端 0.19.0 容器使用状态页）。
 *
 * ⚠️ **组件本地 state，不用 `route.query`**：页签状态属于「看一眼」而不是
 * 「分享一个链接」，且全仓没有 `route.query` 的先例（`ContainerInspectView` 的页签
 * 也是本地 state）。刷新后回到默认页签是已知取舍。
 */
const activeTab = ref<'host' | 'usage'>('host')

/**
 * 宿主机指标的状态文案（与页脚、概览页同源）。
 *
 * ⚠️ **解构成顶层 ref**：模板只对 setup 返回的**顶层** ref 自动解包。
 */
const { text: metricsStatusText } = useHostMetricsStatus()

/**
 * 趋势图是否暂停滚动。
 *
 * ⚠️ **暂停只冻结图表**：页脚的读数继续刷新（设计稿明确要求），
 * 采集本身也照常进行——暂停的是「看这条曲线」这件事，不是「停止监控」。
 */
const paused = ref(false)

/**
 * 实时指标磁贴（**手机分支**用）。
 *
 * ⚠️ 桌面分支已改用真实趋势图（`HostMetricsTrends`，0.19.0 主机性能采集）；
 * 手机分支暂仍用这份「不支持」占位——手机侧的性能呈现属 0.20.0 移动端适配
 * 的后续批次（真实趋势图在窄屏下的可读性与触控目标需单独定稿）。
 */
const metrics = computed<{ label: string; icon: string; supported: boolean }[]>(
  () => [
    { label: t('status.cpu'), icon: 'i-carbon-meter', supported: false },
    // 早先误写成 `i-carbon-meter--alt`（双连字符），Carbon 里只有 `meter-alt`。
    { label: t('status.memory'), icon: 'i-carbon-meter-alt', supported: false },
    { label: t('status.network'), icon: 'i-carbon-network-4', supported: false }
  ]
)

/**
 * 磁盘用量（0.6.0）：四类资源的占用与可回收量。
 *
 * `null` 表示「守护进程没给」（与「确实是 0」不同），界面必须显示「—」。
 */
const disk = ref<HostDiskUsage | null>(null)
const diskLoading = ref(false)
const diskError = ref<string | null>(null)

const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

const diskBuckets = computed(() => {
  const value = disk.value
  if (!value) return []

  const buckets = [
    { key: 'images', label: t('status.diskUsage.images'), bucket: value.images },
    { key: 'containers', label: t('status.diskUsage.containers'), bucket: value.containers },
    { key: 'volumes', label: t('status.diskUsage.volumes'), bucket: value.volumes },
    { key: 'buildCache', label: t('status.diskUsage.buildCache'), bucket: value.buildCache }
  ]

  return buckets.map((item) => ({
    ...item,
    size: item.bucket ? formatBytes(item.bucket.totalSize, byteUnits.value) : '—',
    reclaimable: item.bucket?.reclaimable
      ? t('status.diskUsage.reclaimable', {
          value: formatBytes(item.bucket.reclaimable, byteUnits.value)
        })
      : null
  }))
})

/**
 * 磁盘用量的**类型筛选**（手机端）。
 *
 * 后端 `POST /hosts/{hostId}/system/df` 支持 `type` 过滤（`image` / `container` /
 * `volume` / `build-cache`），与后端 `HostDiskUsageService` 同形：带过滤时守护进程
 * **只统计那一类**，其余三类回 `null`。
 *
 * ⚠️ 为什么必须是**服务端**筛选：前端过滤只是把已经统计好的四类藏起来，
 * 守护进程那次的统计开销一分都省不下（`type=volume` 能省掉镜像层统计）。
 * 这与「列表的搜索与筛选一律走服务端」是同一条纪律。
 */
type DiskUsageType = 'image' | 'container' | 'volume' | 'build-cache'

/** 类型 → 磁盘用量分桶的字段名（后端返回体的形状）。 */
const DISK_TYPE_BUCKET: Record<DiskUsageType, 'images' | 'containers' | 'volumes' | 'buildCache'> = {
  image: 'images',
  container: 'containers',
  volume: 'volumes',
  'build-cache': 'buildCache'
}

/** 类型 → i18n key（显式映射，禁止在模板里拼 key）。 */
const DISK_TYPE_LABEL_KEY: Record<DiskUsageType, string> = {
  image: 'status.diskUsage.images',
  container: 'status.diskUsage.containers',
  volume: 'status.diskUsage.volumes',
  'build-cache': 'status.diskUsage.buildCache'
}

/** 当前选中的类型；`null` = 不带 `type`，四类都统计。 */
const diskType = ref<DiskUsageType | null>(null)

const diskTypeOptions = computed<{ value: DiskUsageType; label: string }[]>(() =>
  (['image', 'container', 'volume', 'build-cache'] as DiskUsageType[]).map((value) => ({
    value,
    label: t(DISK_TYPE_LABEL_KEY[value])
  }))
)

async function loadDiskUsage(): Promise<void> {
  if (!hostId.value) return

  diskLoading.value = true
  diskError.value = null

  try {
    // 筛选只在手机端生效：桌面端那一栏永远是四类全量（桌面分支一行不动）。
    disk.value = await getHostDiskUsage(
      hostId.value,
      isMobile.value ? (diskType.value ?? undefined) : undefined
    )
  } catch (err) {
    diskError.value = err instanceof Error ? err.message : String(err)
  } finally {
    diskLoading.value = false
  }
}

onMounted(() => {
  void loadDiskUsage()
})

// 切换主机时重拉：否则会把上一台机器的数字留在页面上
watch(hostId, () => {
  diskType.value = null
  void loadDiskUsage()
})

// 视口从手机切回桌面时清掉筛选：桌面那一栏是四类全量，带着筛选会少三类。
watch(isMobile, (mobile) => {
  if (!mobile && diskType.value !== null) {
    diskType.value = null
    void loadDiskUsage()
  }
})

function goEvents() {
  router.push({ name: 'host-events', params: { hostId: hostId.value } })
}

/* ==================================================================
 * 手机端（0.20.0 移动端适配）
 * ================================================================== */

/** 连接方式（socket / tcp / agent）的 i18n key：显式登记，不在模板里拼。 */
const CONNECTION_TYPE_KEY: Record<'socket' | 'tcp' | 'agent', string> = {
  socket: 'mobile.hosts.connectionType.socket',
  tcp: 'mobile.hosts.connectionType.tcp',
  agent: 'mobile.hosts.connectionType.agent'
}

const connectionTypeLabel = computed(() => {
  const target = currentHost.value
  if (!target) return '—'

  return t(CONNECTION_TYPE_KEY[target.type])
})

/** Docker 版本：守护进程没给时显示占位符（**不是 0**）。 */
const dockerVersion = computed(() => currentHost.value?.version?.version ?? '—')

/**
 * 最后观测时刻。
 *
 * ⚠️ socket / tcp 主机**没有**通用的「最后一次连上是什么时候」字段（现有后端契约里
 * 只有 Agent 模式专属的 `agentLastSeenAt`），所以这里只认真实存在的时间戳，
 * 拿不到就显示「状态未知」——**不编造**。
 */
const observedAt = computed(() => {
  const target = currentHost.value
  if (!target) return null

  return resolveObservedAt(target, host.lastSyncedAt)
})

/** 观测时刻只到分钟。 */
const observedClock = computed(() => {
  const at = observedAt.value
  if (!at) return ''

  return clockOf(at)
})

/** 观测时刻的展示：有就显示时刻，没有就显示「状态未知」。 */
const observedLabel = computed(() => {
  const clock = observedClock.value
  if (!clock) return t('mobile.common.state.unknown')

  return clock
})

const tone = computed(() => hostTone(currentHost.value?.status))
const statusLabel = computed(() => t(HOST_TONE_LABEL_KEY[tone.value]))

/**
 * 手机端的反馈态（六态）。
 *
 * - `loading`：主机列表或磁盘用量还在拿；
 * - `error`：主机列表加载失败 / 磁盘用量查询失败；
 * - `forbidden`：这台主机不在当前账号可见的主机列表里；
 * - `offline`：主机离线 —— **横幅形态**，页面内容照常展示（快照还要看）；
 * - `empty`：主机可见，但一个状态数据都没同步下来；
 * - `no-match`：按类型筛选后，守护进程没给这一类的数据。
 */
const mobileState = computed<
  'loading' | 'error' | 'forbidden' | 'offline' | 'empty' | 'no-match' | undefined
>(() => {
  if (host.loading && !currentHost.value) return 'loading'
  if (host.error) return 'error'
  if (!currentHost.value) return 'forbidden'
  if (currentHost.value.status === 'offline') return 'offline'
  if (diskType.value && disk.value && !disk.value[DISK_TYPE_BUCKET[diskType.value]]) {
    return 'no-match'
  }
  if (!diskLoading.value && !diskError.value) {
    const target = currentHost.value
    const hasAny = !!(target.counts || target.version || target.daemon)
    // 四类磁盘分桶**全为 null** = 守护进程一个字节都没给，
    // 与「这一类确实是 0」是两回事 —— 空态必须能分开这两者，
    // 否则「没数据」与「数据为 0」会被读成同一件事。
    const diskHasAny = disk.value
      ? (Object.keys(DISK_TYPE_BUCKET) as DiskUsageType[]).some(
          (type) => !!disk.value?.[DISK_TYPE_BUCKET[type]]
        )
      : false
    if (!hasAny && !diskHasAny) return 'empty'
  }

  return undefined
})

/**
 * 反馈态是否**整页替换**内容。
 *
 * ⚠️ `offline` 是唯一的例外：主机离线时页面上仍有「上次同步时它是什么样」，
 * 整页替换等于把用户要看的东西藏起来。离线走顶部横幅，内容照常展示。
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
        void loadDiskUsage()
      }
    }
  }

  if (blockingState.value === 'no-match') {
    return {
      label: t('mobile.common.clearFilters'),
      icon: 'i-carbon-filter-remove',
      run: () => {
        diskType.value = null
        void loadDiskUsage()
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

/** 页头 `⋯` 里的动作（每一项都带文字）。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: reload },
  { label: t('nav.events'), icon: 'i-carbon-events', run: goEvents }
])

/**
 * 重连：重拉主机列表（那一次请求会重新探测连通性）并重取磁盘用量。
 *
 * 离线时主机列表接口会给出新的 `status` 与新的同步时间——
 * 也就是「刚刚探测到它连上了」这个事实。
 */
async function reload(): Promise<void> {
  await host.loadHosts()
  await loadDiskUsage()
}

/**
 * 选中某个磁盘用量类型：服务端过滤，重新拉一次。
 *
 * 再点一次同一个类型 = 取消筛选（回到四类全量）——
 * 手机上没有「全部」按钮的位置，留一个可反复切换的入口更省。
 */
function selectDiskType(value: DiskUsageType): void {
  diskType.value = diskType.value === value ? null : value
  void loadDiskUsage()
}

/** 手机端要显示的磁盘用量分桶：选了类型就只显示那一类。 */
const mobileDiskBuckets = computed(() => {
  if (!diskType.value) return diskBuckets.value

  return diskBuckets.value.filter((item) => item.key === DISK_TYPE_BUCKET[diskType.value!])
})
</script>

<template>
  <div>
    <!--
      手机端（0.20.0 移动端适配）：
      单栏 = 一件事一件事看下去。
      页头只留标题与 `⋯`（页内动作），**不放常驻按钮**——
      手机上常驻按钮会把第一屏挤掉，而动作都还有别的入口。
    -->
    <template v-if="isMobile">
      <header class="mb-3 flex items-start justify-between gap-3">
        <div class="min-w-0">
          <h1 class="text-lg font-semibold text-content-strong app-truncate">
            {{ t('nav.status') }}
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
        用户来这一页就是为了看「上次同步时它是什么样」，把内容换成一句话
        等于把要看的东西藏起来；而快照的观测时刻必须同时被看见。
      -->
      <MobileHostOfflineNotice
        v-if="mobileState === 'offline'"
        class="mb-3"
        :observed-at="observedClock"
        @retry="reload"
      />

      <!-- 其余反馈态（loading / error / forbidden / empty / no-match）：整页替换。 -->
      <MobileStateBlock
        v-if="blockingState"
        :kind="blockingState"
        :description="blockingState === 'error' ? (diskError ?? host.error ?? undefined) : undefined"
        :action="stateAction"
      />

      <template v-else>
        <!--
          连接概览：连接状态 / 连接方式 / Docker 版本 / 最后观测时间。
          窄屏上这些是「一行一个」，标签定宽、值跟随——
          两列网格会让标签与值隔开半屏，读起来要横跨。
        -->
        <section class="app-card px-4 py-3.5">
          <dl class="grid gap-2.5">
            <div class="flex items-baseline gap-3">
              <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.col.reachable') }}</dt>
              <dd class="min-w-0 flex-1">
                <span class="app-chip" :class="HOST_TONE_CHIP[tone]">{{ statusLabel }}</span>
              </dd>
            </div>
            <div class="flex items-baseline gap-3">
              <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.form.type') }}</dt>
              <dd class="min-w-0 flex-1 text-[13px] text-content-body break-all">
                {{ connectionTypeLabel }}
              </dd>
            </div>
            <div class="flex items-baseline gap-3">
              <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.engine.version') }}</dt>
              <dd class="min-w-0 flex-1 text-[13px] text-content-body app-tabular">
                {{ dockerVersion }}
              </dd>
            </div>
            <div class="flex items-baseline gap-3">
              <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('mobile.hosts.observed') }}</dt>
              <dd class="min-w-0 flex-1 text-[13px] text-content-body app-tabular">
                {{ observedLabel }}
              </dd>
            </div>
            <div v-if="currentHost?.endpoint" class="flex items-baseline gap-3">
              <dt class="w-20 shrink-0 text-xs text-content-muted">{{ t('host.col.endpoint') }}</dt>
              <dd class="min-w-0 flex-1 text-[13px] font-mono text-content-muted break-all">
                {{ currentHost.endpoint }}
              </dd>
            </div>
          </dl>
        </section>

        <!-- 实时指标：宿主机级 CPU / 内存 / 网络**不支持**（单列列出，别做成磁贴网格） -->
        <section class="app-card mt-3 px-4 py-3.5">
          <h2 class="text-sm font-semibold text-content-strong">{{ t('status.realtime') }}</h2>
          <p class="mt-0.5 text-xs text-content-muted">{{ t('status.realtimeHint') }}</p>
          <ul class="mt-3 grid gap-2">
            <li
              v-for="m in metrics"
              :key="m.label"
              class="flex items-center gap-2.5 rounded-lg border border-dashed border-line-subtle px-3 py-2.5"
            >
              <span class="text-base text-content-faint" :class="m.icon" aria-hidden="true" />
              <span class="min-w-0 flex-1 text-xs text-content-muted">{{ m.label }}</span>
              <span class="shrink-0 text-xs text-content-faint">{{ t('status.unsupported') }}</span>
            </li>
          </ul>
        </section>

        <!--
          磁盘用量：类型筛选走服务端（`system/df` 的 `type` 参数）。
          筛选 chips 单行可横滑，触控目标不小于 44px。
        -->
        <section class="app-card mt-3 px-4 py-3.5">
          <h2 class="text-sm font-semibold text-content-strong">{{ t('status.diskUsage.title') }}</h2>
          <p class="mt-0.5 text-xs text-content-muted">{{ t('status.diskUsage.hint') }}</p>

          <div class="mt-3 -mx-1 flex gap-1.5 overflow-x-auto px-1 pb-1">
            <button
              v-for="option in diskTypeOptions"
              :key="option.value"
              type="button"
              class="min-h-11 shrink-0 rounded-md border px-3 text-xs transition-colors"
              :class="
                diskType === option.value
                  ? 'border-transparent bg-brand-500/10 text-brand-600 dark:text-brand-400'
                  : 'border-line-subtle text-content-muted'
              "
              @click="selectDiskType(option.value)"
            >
              {{ option.label }}
            </button>
          </div>

          <p v-if="diskLoading" class="mt-3 text-xs text-content-faint">{{ t('common.loading') }}</p>
          <p v-else-if="diskError" class="mt-3 text-xs text-status-down">
            {{ t('status.diskUsage.failed') }}：{{ diskError }}
          </p>

          <ul v-else class="mt-2 grid gap-2">
            <li
              v-for="item in mobileDiskBuckets"
              :key="item.key"
              class="rounded-lg border border-line-subtle px-3 py-2.5"
            >
              <div class="text-xs text-content-muted">{{ item.label }}</div>
              <div class="mt-0.5 text-base font-semibold app-tabular text-content-strong">
                {{ item.size }}
              </div>
              <div v-if="item.reclaimable" class="mt-0.5 text-xs text-content-faint">
                {{ item.reclaimable }}
              </div>
            </li>
          </ul>
        </section>

        <!-- 近期事件：尚未实现，给出明确去向而不是一片空白 -->
        <section class="app-card mt-3 px-4 py-4 text-center">
          <span class="i-carbon-events text-2xl text-content-faint" aria-hidden="true" />
          <p class="mt-2 text-sm text-content-muted">{{ t('status.eventsPending') }}</p>
          <p class="mx-auto mt-1.5 text-xs text-content-faint">{{ t('status.eventsHint') }}</p>
          <button
            type="button"
            class="mt-3 inline-flex min-h-11 items-center gap-1.5 rounded-md border border-line-subtle px-3 text-sm text-content-body"
            @click="goEvents"
          >
            <span class="i-carbon-arrow-right text-sm" aria-hidden="true" />
            {{ t('nav.events') }}
          </button>
        </section>
      </template>
    </template>

    <!--
      桌面端（0.19.0 性能监控）：两个页签——**主机指标**（宿主口径）与
      **容器占用**（容器口径）。
      ⚠️ 两套口径不同屏——宿主 CPU% 是整机百分比，容器 CPU% 以单核 100% 计，
      同屏摆在一起必然有人拿来做减法。
    -->
    <template v-else>
      <PageHeader
        icon="i-carbon-activity"
        :title="t('nav.status')"
        :subtitle="currentHost?.name ?? hostId"
        narrow
      />

      <el-tabs v-model="activeTab">
        <el-tab-pane :label="t('status.tab.hostMetrics')" name="host">
          <!--
            实时性能：CPU / 内存 / 平均负载三条真实趋势（数据来自 Agent 上报的采样）。

            ⚠️ 早先这里是三块「不支持」占位，理由是「Docker Engine API 没有宿主机级端点」。
            那个理由在 0.19 之后已经不成立——Agent 采集并上报了这些数据。
          -->
          <SectionCard class="app-section" :title="t('hostMetrics.title')" :description="metricsStatusText">
            <template #actions>
              <!--
                暂停 / 继续。
                ⚠️ 图标放在 `#icon` 插槽里（不是默认插槽）：EP 在 `loading` 时会用转圈图标
                **替换** `icon` 插槽的内容，两个都渲染就成了「转圈 + 图标」。
              -->
              <el-button size="small" @click="paused = !paused">
                <template #icon>
                  <span :class="paused ? 'i-carbon-play' : 'i-carbon-pause'" />
                </template>
                {{ paused ? t('hostMetrics.resume') : t('hostMetrics.pause') }}
              </el-button>
            </template>

            <HostMetricsTrends :paused="paused" />
          </SectionCard>

          <!--
            磁盘用量（0.6.0）：镜像 / 容器 / 卷 / 构建缓存。
            `null` 表示守护进程没给（与「确实是 0」不同），显示「—」。
          -->
          <SectionCard
            class="app-section"
            :title="t('status.diskUsage.title')"
            :description="t('status.diskUsage.hint')"
            density="dense"
          >
            <div v-loading="diskLoading" class="grid grid-cols-2 lg:grid-cols-4 gap-3">
              <div
                v-for="item in diskBuckets"
                :key="item.key"
                class="rounded-lg border border-line-subtle px-3 py-4"
              >
                <div class="text-xs text-content-muted">{{ item.label }}</div>
                <div class="mt-1 text-lg font-semibold app-tabular text-content-strong">
                  {{ item.size }}
                </div>
                <div v-if="item.reclaimable" class="mt-0.5 text-xs text-content-faint">
                  {{ item.reclaimable }}
                </div>
              </div>
            </div>

            <p v-if="diskError" class="mt-3 text-sm text-status-down">
              {{ t('status.diskUsage.failed') }}：{{ diskError }}
            </p>
          </SectionCard>

          <!-- 近期事件：尚未实现，给出明确去向而不是一片空白 -->
          <SectionCard class="app-section" :title="t('status.events')">
            <div class="py-6 text-center">
              <span class="i-carbon-events text-3xl text-content-faint" aria-hidden="true" />
              <p class="mt-3 text-sm text-content-muted">{{ t('status.eventsPending') }}</p>
              <p class="mx-auto mt-1.5 max-w-md text-xs text-content-faint">
                {{ t('status.eventsHint') }}
              </p>
              <el-button class="!mt-4" @click="goEvents">
                <span class="i-carbon-arrow-right text-sm" />
                {{ t('nav.events') }}
              </el-button>
            </div>
          </SectionCard>
        </el-tab-pane>

        <el-tab-pane :label="t('status.tab.containerUsage')" name="usage">
          <!--
            容器占用：只读面板。服务端聚合 + 前端轮询，不复用实时通道
            （每连接 20 个容器的订阅上限撑不起一张跨容器的表）。
          -->
          <ContainerUsagePanel :host-id="hostId" />
        </el-tab-pane>
      </el-tabs>
    </template>
  </div>
</template>
