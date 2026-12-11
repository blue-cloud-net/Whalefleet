<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import ContainerRawInspect from '@/components/business/ContainerRawInspect.vue'
import ContainerRoleAssignments from '@/components/business/ContainerRoleAssignments.vue'
import { useAuthStore } from '@/stores/auth'
import ReverseProxyDialog from '@/components/business/ReverseProxyDialog.vue'
import { tcpPorts } from '@/utils/reverse-proxy'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import ImageUpdateIndicator from '@/components/business/ImageUpdateIndicator.vue'
import ContainerOperationDialogs from '@/components/business/ContainerOperationDialogs.vue'
import {
  inspectContainer,
  pauseContainer,
  removeContainer,
  restartContainer,
  resumeContainer,
  startContainer,
  stopContainer
} from '@/api/container'
import { ApiRequestError } from '@/api'
import { probeContainerImageUpdates, updateContainerImages } from '@/api/image-update'
import { useContainerStats } from '@/composables/useContainerStats'
import { useMobileLayout } from '@/composables/useMobileLayout'
import {
  useRegisterContainerDetailActions,
  type ContainerDetailAction
} from '@/composables/useContainerIdentity'
import { usePreferencesStore } from '@/stores/preferences'
import { describePorts, formatBytes } from '@/utils/container-status'
import { formatDateTime } from '@/utils/datetime'
import { splitEnvEntry } from '@/utils/env'
import { formatMemory, formatNetwork, formatPercent, memoryPercent } from '@/utils/log-format'
import { actionDisabledReason, canPerform, isActive, type ContainerAction } from '@/utils/container-actions'
import { shortDigest } from '@/utils/image-update'
import type { ByteUnits } from '@/utils/container-status'
import type { ContainerDetail, ContainerImageUpdateResult } from '@/types/api'

/**
 * 指标图**懒加载**：ECharts 只在容器详情页用到，放进主包会白送给所有用户。
 * `defineAsyncComponent` 让 Vite 把它拆成单独的 chunk。
 */
const MetricsChart = defineAsyncComponent(
  () => import('@/components/business/MetricsChart.vue')
)

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const preferences = usePreferencesStore()

const auth = useAuthStore()
const mobile = useMobileLayout()
const hostId = computed(() => String(route.params.hostId ?? ''))
const containerId = computed(() => String(route.params.id ?? ''))

const detail = ref<ContainerDetail | null>(null)
const loading = ref(false)
const activeTab = ref('overview')
const ports = computed(() => describePorts(detail.value?.ports ?? []))
let loadSequence = 0
const error = ref<string | null>(null)

/**
 * 正在执行的写操作：让页头按钮转圈并禁用。
 *
 * ⚠️ **不用 `loading`**：那个是「详情还在拉」，而写操作期间详情并没有重新拉取，
 * 用同一个标志会让刷新按钮也转起来，而它转起来的样子与「正在停止容器」毫无关系。
 */
const acting = ref(false)

/** 七个操作对话框的宿主（与列表页共用同一个组件）。 */
const operationDialogs = ref<InstanceType<typeof ContainerOperationDialogs> | null>(null)

/** 当前操作对象（详情页只有一个容器，因此固定是它）。 */
const operationTarget = computed(() =>
  detail.value ? { id: detail.value.id, name: detail.value.name } : null
)

/** 容器是否处于「已暂停」状态。 */
const isPaused = computed(() => detail.value?.state.paused === true)

/** 容器是否处于「活动」一侧（运行中 / 已暂停 / 重启中）。 */
const isRunning = computed(() => (detail.value ? isActive(detail.value.state.status) : false))

/** 容器作用域的写权限（全局权限不在其中）。 */
const canWrite = computed(() => detail.value?.effectivePermissions.includes('container.write') ?? false)

/**
 * 页头主按钮的动作。
 *
 * ⚠️ **按状态取**而不是给三个按钮：页头放三个「启动 / 停止 / 继续」会让用户
 * 面对一个永远有一半不可点的按钮组，而不可点的那些没有存在的意义。
 */
type PrimaryAction = 'start' | 'stop' | 'resume'

const primaryAction = computed<PrimaryAction>(() => {
  if (isPaused.value) return 'resume'
  if (isRunning.value) return 'stop'

  return 'start'
})

const primaryLabelKey = computed(() => `container.action.${primaryAction.value}`)

/**
 * 实时指标（0.5.0）。
 *
 * 开关在「设置 → 实时更新 → 容器详情页指标」里；关掉时**根本不建连接**——
 * 那是一条到守护进程的长连接，默认连着总归是不对。
 */
const stats = useContainerStats({
  hostId: () => hostId.value,
  containerId: () => containerId.value,
  enabled: () => preferences.realtimeStats
})

/** 最近一次采样。 */
const sample = stats.sample

/** 内存占用百分比（上限未知时为 null）。 */
const memoryUsagePercent = computed(() =>
  sample.value ? memoryPercent(sample.value.memoryUsage, sample.value.memoryLimit) : null
)

/**
 * 指标图的时间窗（秒）；0 = 全部缓冲（约两分钟）。
 *
 * 只做「从右往左切一段」：服务端环形缓冲只有 60 点，切更早的窗口本就无数据。
 */
const windowSeconds = ref(60)

/** 按时间窗截取的采样（旧 → 新）。 */
const visibleSamples = computed(() => {
  const all = stats.samples.value
  if (windowSeconds.value <= 0 || all.length === 0) return all

  const latest = Date.parse(all[all.length - 1]!.timestamp)
  if (Number.isNaN(latest)) return all

  const floor = latest - windowSeconds.value * 1000

  return all.filter((item) => Date.parse(item.timestamp) >= floor)
})

/** 健康状态 → i18n key（**显式映射**，不在模板里拼 key——拼错只会告警不报错）。 */
const HEALTH_LABEL_KEY = {
  none: 'container.health.none',
  starting: 'container.health.starting',
  healthy: 'container.health.healthy',
  unhealthy: 'container.health.unhealthy'
} as const

const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/** 「字段为空」与「值为空串」要区分：前者显示占位符，后者可能是用户刻意设的空值。 */
function orDash(value: string | null | undefined): string {
  return value && value.length > 0 ? value : '—'
}

/**
 * 环境变量拆成「键 / 值」两列（展示用）。
 *
 * 后端给的是 `KEY=VALUE` 的字符串数组，直接逐行输出的话值里的连接串会把一行拉得很长，
 * 而键与值本来是两个独立的列。拆分规则见 `utils/env.ts`。
 */
const envEntries = computed(() =>
  (detail.value?.config.env ?? []).map((entry) => splitEnvEntry(entry))
)

async function load(): Promise<void> {
  if (!hostId.value || !containerId.value) return

  const sequence = ++loadSequence
  loading.value = true
  error.value = null
  try {
    const result = await inspectContainer(hostId.value, containerId.value)
    if (sequence === loadSequence) detail.value = result
  } catch (e) {
    if (sequence !== loadSequence) return
    error.value = e instanceof ApiRequestError ? e.message : String(e)
    detail.value = null
  } finally {
    if (sequence === loadSequence) loading.value = false
  }
  if (sequence === loadSequence) void loadImageUpdate()
}

/**
 * 镜像更新结论（0.15.0）。
 *
 * ## 为什么详情页要单独查一遍
 * 列表里的标记是「这台主机上所有容器」的结论，写在每个容器的 map 里；
 * 详情页是**按需打开**的，容器可能早就换了 ID——
 * 直接复用列表的缓存会读到别人的结论。
 * 而且详情页是「处置」发生的地方：用户在这里决定要不要重建。
 */
const imageUpdate = ref<ContainerImageUpdateResult | null>(null)
const checkingImageUpdate = ref(false)
const updatingImage = ref(false)

/** 手动重新检查这个容器的镜像更新。 */
async function checkImageUpdate(): Promise<void> {
  if (checkingImageUpdate.value) return
  checkingImageUpdate.value = true
  try {
    await loadImageUpdate()
  } finally {
    checkingImageUpdate.value = false
  }
}

async function loadImageUpdate(): Promise<void> {
  if (!hostId.value || !containerId.value) {
    imageUpdate.value = null
    return
  }
  const host = hostId.value
  const id = containerId.value
  try {
    const results = await probeContainerImageUpdates(host, [id])
    if (hostId.value !== host || containerId.value !== id) return
    imageUpdate.value = results[0] ?? null
  } catch {
    // 查不到不是错误：可能没有读权限，也可能守护进程暂时不可达。
    // 页面上已经有别的地方在报错，这里不再叠加一条。
    if (hostId.value === host && containerId.value === id) imageUpdate.value = null
  }
}

/**
 * 拉取最新版镜像并重建这个容器。
 *
 * ⚠️ **重建会换掉容器 ID**：旧容器改名成 `whalefleet-replaced-…` 保留，
 * 当前页面的路由参数会指向一个已经不存在的容器——
 * 因此重建成功后要**跳回列表**，而不是留在原地显示一个失效的详情页。
 */
async function updateImage(): Promise<void> {
  if (!hostId.value || !containerId.value || updatingImage.value) return
  try {
    await ElMessageBox.confirm(
      t('container.imageUpdate.confirmUpdate', { count: 1 }),
      t('container.imageUpdate.confirmTitle'),
      {
        type: 'warning',
        confirmButtonText: t('container.imageUpdate.updateOne'),
        cancelButtonText: t('common.cancel')
      }
    )
  } catch {
    return
  }
  updatingImage.value = true
  try {
    const results = await updateContainerImages(hostId.value, [containerId.value])
    const result = results[0]
    if (result?.status === 'updated') {
      ElMessage.success(t('container.imageUpdate.updateDone', { count: 1 }))
      await router.push({ name: 'containers', params: { hostId: hostId.value } })
      return
    }
    if (result?.status === 'skipped') {
      ElMessage.warning(t('container.imageUpdate.updateSkipped'))
      await loadImageUpdate()
      return
    }
    ElMessage.error(result?.message ?? t('container.imageUpdate.updateFailed'))
    await loadImageUpdate()
  } catch {
    ElMessage.error(t('container.imageUpdate.updateFailed'))
  } finally {
    updatingImage.value = false
  }
}

function backToList(): void {
  void router.push({ name: 'host-containers', params: { hostId: hostId.value } })
}

/**
 * 重启策略的线上写法 → i18n key。
 *
 * 必须显式映射，**不能**用模板字符串拼：Docker 给的是 `unless-stopped` / `on-failure`，
 * 而 i18n key 用的是 `unlessStopped` / `onFailure`。拼出来的 key 不存在，
 * 界面上会直接显示 `container.restartPolicy.unless-stopped` 这种原始 key——
 * 难看，且只有真看到界面才会发现（vue-i18n 找不到 key 时是警告不报错）。
 */
const RESTART_POLICY_KEYS: Record<string, string> = {
  no: 'container.restartPolicy.no',
  always: 'container.restartPolicy.always',
  'on-failure': 'container.restartPolicy.onFailure',
  'unless-stopped': 'container.restartPolicy.unlessStopped'
}

function restartPolicyLabel(policy: string): string {
  const key = RESTART_POLICY_KEYS[policy]

  // 未登记的写法（将来 Docker 新增）直接显示原文，而不是一个 key 路径。
  return key ? t(key) : policy
}

function openLogs(): void {
  void router.push({
    name: 'host-container-logs',
    params: { hostId: hostId.value, id: containerId.value }
  })
}

/**
 * 打开终端（0.10.1 起是**独立页面**，不再嵌在详情页底部）。
 *
 * 终端是一次长时间的双向会话，而详情页是一份快照：两者混在一页里时，
 * 刷新 / 状态变化会把会话的「断开」和页面的重绘混为一谈。
 */
function openTerminal(): void {
  void router.push({
    name: 'host-container-terminal',
    params: { hostId: hostId.value, id: containerId.value }
  })
}

/**
 * 执行一个写操作，然后刷新详情。
 *
 * ⚠️ **成功也刷新**：状态变化不会推给这个页面（实时通道只推「异常退出」），
 * 而「点了没变」是最容易被当成按钮坏了的现象。
 */
async function runAction(action: () => Promise<void>): Promise<void> {
  acting.value = true
  try {
    await action()
    await load()
  } catch {
    // 错误已由全局拦截器提示
  } finally {
    acting.value = false
  }
}

/** 页头主按钮（启动 / 停止 / 继续）。 */
async function onPrimary(): Promise<void> {
  const id = containerId.value

  await runAction(() => {
    if (primaryAction.value === 'start') return startContainer(hostId.value, id)
    if (primaryAction.value === 'stop') return stopContainer(hostId.value, id)

    return resumeContainer(hostId.value, id)
  })
}

/** 重启容器。 */
async function onRestart(): Promise<void> {
  await runAction(() => restartContainer(hostId.value, containerId.value))
}

/** 暂停容器。 */
async function onPause(): Promise<void> {
  await runAction(() => pauseContainer(hostId.value, containerId.value))
}

/**
 * 终止容器（等价于 `docker kill`）。
 *
 * ⚠️ **单条也走信号对话框**：默认 SIGKILL，但用户可以指定别的信号，
 * 而非终止信号可能不会真的终止容器。
 */
function onKill(): void {
  operationDialogs.value?.openKill([
    { id: containerId.value, name: detail.value?.name ?? containerId.value }
  ])
}

/**
 * 删除容器。
 *
 * 运行中的容器需要 `force`，而 force 会跳过优雅停止——未落盘的数据会丢，
 * 因此提示必须出现在确认框里而不是藏进按钮的 tooltip。
 */
async function onRemove(): Promise<void> {
  const running = isRunning.value

  try {
    await ElMessageBox.confirm(
      t('container.confirm.remove.message', { name: detail.value?.name ?? '' }),
      t('container.confirm.remove.title'),
      {
        confirmButtonText: running ? t('container.confirm.remove.force') : t('common.confirm'),
        cancelButtonText: t('common.cancel'),
        type: running ? 'warning' : 'info'
      }
    )
  } catch {
    return
  }

  await runAction(() => removeContainer(hostId.value, containerId.value, running))
}

/**
 * 重建 / 编辑完成后的处理。
 *
 * ⚠️ **必须换到新容器的 ID 上**：重建后旧容器已让位（改名保留），
 * 而本页的 URL 还指着旧 ID——不换的话刷新一下就是 404，
 * 而用户看到的是「重建完页面坏了」。
 */
async function onRecreated(result: { containerId: string; replacedContainerId: string | null }): Promise<void> {
  await router.replace({
    name: 'host-container-inspect',
    params: { hostId: hostId.value, id: result.containerId }
  })

  await load()
}

/** 对话框里的其它操作完成后刷新详情。 */
async function onOperationDone(): Promise<void> {
  await load()
}

/**
 * NanoCpus 是「十亿分之一核」，展示时必须换算成核数——直接显示 1500000000 没人看得懂。
 *
 * 小于 1 核时保留两位小数（0.25 核这种配额很常见）；大于等于 1 核时用整数 + 一位小数
 * （8 核不必写成「8.00」）。
 */
function cpuQuota(nanoCpus: number | null): string {
  if (nanoCpus == null || nanoCpus === 0) return t('container.detail.unlimited')

  const cores = nanoCpus / 1_000_000_000

  return `${cores >= 1 ? cores.toFixed(1) : cores.toFixed(2)} ${t('container.detail.cores')}`
}

/**
 * 手机端页头「⋯」菜单的条目。
 *
 * ## 为什么动作集合与桌面端一致
 * 桌面端把它们平铺在页头，手机端收进菜单——**判定必须同一套**：
 * 同一套 `canPerform` / `actionDisabledReason` / `effectivePermissions`，
 * 否则两个端会出现「桌面能点、手机点不动（或反过来）」的分裂。
 *
 * ## 禁用原因要摆出来
 * 置灰但仍可读：用户只知道「点不动」是不够的，
 * 还要知道「先把容器启动起来」——所以菜单项右侧带一句原因。
 */
const mobileActions = computed<ContainerDetailAction[]>(() => {
  const current = detail.value
  if (!mobile.value || !current) return []

  const state = current.state.status
  const items: ContainerDetailAction[] = []

  function reason(action: ContainerAction): string | undefined {
    if (!canWrite.value) return t('container.action.disabled.permission')
    const key = actionDisabledReason(action, state)

    return key ? t(key) : undefined
  }

  // **镜像更新**（0.15.0）：有更新时才出现。
  if (imageUpdate.value?.state === 'available') {
    items.push({
      label: t('container.imageUpdate.updateOne'),
      icon: 'i-carbon-renew',
      run: () => { void updateImage() },
      disabled: !canWrite.value,
      disabledReason: canWrite.value ? undefined : t('container.action.disabled.permission')
    })
  }

  // **刷新**：桌面端它是页头的一个按钮，手机端页头放不下，收进菜单。
  items.push({
    label: t('container.action.refresh'),
    icon: 'i-carbon-renew',
    run: () => { void load() },
    disabled: loading.value
  })

  // 主操作（按状态取一个：启动 / 停止 / 继续）。
  items.push({
    label: t(primaryLabelKey.value),
    icon: primaryAction.value === 'stop' ? 'i-carbon-stop' : 'i-carbon-play',
    run: () => { void onPrimary() },
    disabled: !canWrite.value || !canPerform(primaryAction.value, state),
    disabledReason: reason(primaryAction.value)
  })

  // ⚠️ **已暂停时不显示「重启」**：暂停的进程收不到 SIGTERM，
  // 点了会先等满超时（默认 10 秒）才 SIGKILL——界面看起来就像卡住了。
  if (!isPaused.value) {
    items.push({
      label: t('container.action.restart'),
      icon: 'i-carbon-restart',
      run: () => { void onRestart() },
      disabled: !canWrite.value || !canPerform('restart', state),
      disabledReason: reason('restart')
    })
  }

  items.push({
    label: t('container.action.pause'),
    icon: 'i-carbon-pause',
    run: () => { void onPause() },
    disabled: !canWrite.value || !canPerform('pause', state),
    disabledReason: reason('pause')
  })

  items.push({
    label: t('container.action.kill'),
    icon: 'i-carbon-warning',
    run: onKill,
    disabled: !canWrite.value || !canPerform('kill', state),
    disabledReason: reason('kill')
  })

  items.push({
    label: t('container.action.edit'),
    icon: 'i-carbon-edit',
    run: () => { operationDialogs.value?.openEdit() },
    disabled: !canWrite.value
  })

  items.push({
    label: t('container.action.recreate'),
    icon: 'i-carbon-renew',
    run: () => { operationDialogs.value?.openRecreate() },
    disabled: !canWrite.value
  })

  items.push({
    label: t('container.action.duplicate'),
    icon: 'i-carbon-copy',
    run: () => { operationDialogs.value?.openDuplicate() },
    disabled: !canWrite.value
  })

  items.push({
    label: t('container.action.remove'),
    icon: 'i-carbon-trash-can',
    danger: true,
    divided: true,
    run: () => { void onRemove() },
    disabled: !canWrite.value
  })

  return items
})

/** 把动作登记到详情壳的「⋯」菜单（桌面端登记的是空数组，菜单不出现）。 */
useRegisterContainerDetailActions(mobileActions)

/** 手机端「原始 JSON」折叠区是否展开（展开后才去拉原文）。 */
const rawOpen = ref(false)

function onRawToggle(event: Event): void {
  rawOpen.value = (event.target as HTMLDetailsElement).open
}

watch([hostId, containerId], () => {
  activeTab.value = 'overview'
  detail.value = null
  imageUpdate.value = null
  void load()
}, { immediate: true })

// 容器变了 → 重订阅指标；开关变了 → 跟着开关建/断连接。
watch(
  [hostId, containerId, () => preferences.realtimeStats],
  () => {
    void stats.stop()
    if (preferences.realtimeStats) {
      void stats.start()
    }
  },
  { immediate: true }
)
</script>

<template>
  <div v-loading="loading">
    <!--
      ⚠️ **桌面端才用这一行页头**：手机端的页头由详情壳给
      （返回 + 容器名 + 一个「⋯」），动作全在那个菜单里——
      平铺一排按钮在手机上会把容器名挤没。
    -->
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-cube"
      :title="t('container.detail.title')"
      :resource-name="detail?.name"
      :resource-image="detail?.image"
      narrow
    >
      <template #actions>
        <!--
          **镜像更新**（0.15.0）：有更新时才出现。

          ⚠️ **放在页头而不是「更多」下拉**：它是用户来这个页面的最常见原因之一
          （「我的容器是不是该更新了」），藏进下拉等于让功能自己隐身。
          ⚠️ **按钮文字写明「重建」**：重建会换掉容器 ID 并短暂中断服务，
          只写「更新」会让人以为那是一次无害的刷新。
        -->
        <el-button
          v-if="imageUpdate?.state === 'available'"
          type="primary"
          :loading="updatingImage"
          :disabled="!detail?.effectivePermissions.includes('container.write')"
          @click="updateImage"
        >
          {{ t('container.imageUpdate.updateOne') }}
        </el-button>

        <el-button @click="backToList">{{ t('container.backToList') }}</el-button>
        <el-button @click="openLogs">{{ t('container.action.logs') }}</el-button>
        <!--
          终端与日志并列：两者都是「对同一个容器再开一个视图」的导航，
          而不是生命周期动作——后者会改变容器，前者只换个看它的角度。
          状态不满足时置灰（暂停中的容器同样打不开：exec 会挂住）。
        -->
        <el-button
          :disabled="!detail?.effectivePermissions.includes('container.write') || !detail || !canPerform('terminal', detail.state.status)"
          @click="openTerminal"
        >
          {{ t('container.action.terminal') }}
        </el-button>

        <!--
          生命周期操作（0.7.0）：详情页**自成一体**，不用回列表页才能操作容器。

          ⚠️ **主按钮按状态取**（启动 / 停止 / 继续）：页头放三个「启动 / 停止 / 继续」
          会让用户面对一组永远有一半不可点的按钮，而不可点的那些没有存在的意义。

          ⚠️ **已暂停时不显示「重启」**：暂停的进程收不到 SIGTERM，
          点了会先等满超时（默认 10 秒）才 SIGKILL——界面看起来就像卡住了。
        -->
        <el-button
          v-if="detail"
          :loading="acting"
          :disabled="!detail?.effectivePermissions.includes('container.write') || !canPerform(primaryAction, detail.state.status)"
          @click="onPrimary"
        >
          {{ t(primaryLabelKey) }}
        </el-button>

        <el-button
          v-if="detail && !isPaused"
          :loading="acting"
          :disabled="!detail?.effectivePermissions.includes('container.write') || !canPerform('restart', detail.state.status)"
          @click="onRestart"
        >
          {{ t('container.action.restart') }}
        </el-button>

        <!--
          低频与危险操作收进「更多」下拉：终止 / 暂停 / 继续 / 复制 / 重建 / 编辑 / 删除。

          ⚠️ **重建与编辑带警告色**：它们会**替换**容器（ID 变了），
          而下拉菜单里没有二次确认对话框的停留时间，必须一眼看出它不一样。
        -->
        <el-dropdown v-if="detail" trigger="click">
          <el-button :disabled="acting || !detail?.effectivePermissions.includes('container.write')">{{ t('container.action.more') }}</el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item
                :disabled="acting || !detail?.effectivePermissions.includes('container.write') || !canPerform('kill', detail.state.status)"
                @click="onKill"
              >
                <span class="i-carbon-warning" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.kill') }}</span>
              </el-dropdown-item>

              <el-dropdown-item
                :disabled="acting || !detail?.effectivePermissions.includes('container.write') || !canPerform('pause', detail.state.status)"
                @click="onPause"
              >
                <span class="i-carbon-pause" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.pause') }}</span>
              </el-dropdown-item>

              <el-dropdown-item
                :disabled="acting || !detail?.effectivePermissions.includes('container.write') || !canPerform('resume', detail.state.status)"
                @click="onPrimary"
              >
                <span class="i-carbon-play" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.resume') }}</span>
              </el-dropdown-item>

              <el-dropdown-item :disabled="acting || !detail?.effectivePermissions.includes('container.write')" @click="operationDialogs?.openDuplicate()">
                <span class="i-carbon-copy" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.duplicate') }}</span>
              </el-dropdown-item>

              <el-dropdown-item :disabled="acting || !detail?.effectivePermissions.includes('container.write')" @click="operationDialogs?.openRecreate()">
                <span class="i-carbon-renew" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.recreate') }}</span>
                <span class="ml-2 text-xs text-status-warn">{{ t('container.recreate.warning') }}</span>
              </el-dropdown-item>

              <el-dropdown-item :disabled="acting || !detail?.effectivePermissions.includes('container.write')" @click="operationDialogs?.openEdit()">
                <span class="i-carbon-edit" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.edit') }}</span>
                <span class="ml-2 text-xs text-status-warn">{{ t('container.recreate.warning') }}</span>
              </el-dropdown-item>

              <el-dropdown-item
                divided
                :disabled="acting || !detail?.effectivePermissions.includes('container.write')"
                class="text-status-down"
                @click="onRemove"
              >
                <span class="i-carbon-trash-can" aria-hidden="true" />
                <span class="ml-2">{{ t('container.action.remove') }}</span>
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>

        <el-button :loading="loading" type="primary" @click="load">
          {{ t('container.action.refresh') }}
        </el-button>
      </template>

      <template v-if="detail" #badge>
        <ContainerStatusBadge :status="detail.state.status" class="ml-2 align-middle" />
        <!--
          **镜像更新标记**（0.15.0）：与状态徽标并排。

          ⚠️ **「未检查」不画**：没有结论时留一个灰虚线圆环只会让人以为
          「查过了但查不出」——那是「查不到」档才该表达的事。
        -->
        <ImageUpdateIndicator
          v-if="imageUpdate && imageUpdate.state !== 'unchecked'"
          class="ml-2 align-middle"
          :state="imageUpdate.state"
          :reason="imageUpdate.reason"
          :local-digest="imageUpdate.localDigest"
          :remote-digest="imageUpdate.remoteDigest"
          :published-at="imageUpdate.publishedAt"
        />
      </template>
    </PageHeader>

    <!--
      桌面端：角色分配在页头之下（与 0.7.0 起的布局一致）。

      ⚠️ **手机端不在这里**：它是一个管理块，抢在资源信息前面会把首屏占掉——
      手机端它被收进页面末尾的折叠区（见下方）。
    -->
    <ContainerRoleAssignments
      v-if="!mobile && auth.hasPermission('role.read')"
      :host="hostId"
      :container-id="containerId"
    />

    <div v-if="error" class="app-section">
      <EmptyState
        icon="i-carbon-warning-alt"
        :title="t('container.inspect.failed')"
        :description="error"
      >
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </EmptyState>
    </div>

    <template v-else-if="detail">
      <!--
        ⚠️ **桌面端保留内层标签页**（概览 / 配置 / Inspect JSON）：
        那是桌面端的信息架构，手机端不适用。
      -->
      <el-tabs v-if="!mobile" v-model="activeTab">
        <el-tab-pane :label="t('container.detail.overview')" name="overview">
          <div class="flex flex-col gap-4">
            <SectionCard :title="t('container.detail.basic')">
              <div class="mb-3">
                <ReverseProxyDialog :key="detail.id" :services="[{ name: detail.name, ports: tcpPorts(detail.ports.map(port => ({ protocol: port.type, containerPort: port.privatePort }))) }]" />
              </div>
              <dl class="app-facts">
                <div v-if="detail.imageId"><dt>{{ t('container.detail.imageId') }}</dt><dd class="font-mono text-xs">{{ detail.imageId }}</dd></div>
                <div v-if="detail.state.healthFailingStreak != null">
                  <dt>{{ t('container.detail.healthFailingStreak') }}</dt>
                  <dd>{{ detail.state.healthFailingStreak }}</dd>
                </div>
                <div v-if="detail.state.healthLastCheckedAt">
                  <dt>{{ t('container.detail.healthLastCheckedAt') }}</dt>
                  <dd>{{ formatDateTime(detail.state.healthLastCheckedAt) }}</dd>
                </div>
                <div><dt>{{ t('container.id') }}</dt><dd class="font-mono text-xs">{{ detail.id }}</dd></div>
                <div><dt>{{ t('container.col.created') }}</dt><dd>{{ formatDateTime(detail.created) }}</dd></div>
                <div>
                  <dt>{{ t('container.detail.startedAt') }}</dt>
                  <dd>{{ formatDateTime(detail.state.startedAt) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.detail.finishedAt') }}</dt>
                  <dd>{{ formatDateTime(detail.state.finishedAt) }}</dd>
                </div>
                <!-- ⚠️ 运行中时后端刻意把 exitCode 抹成 null（Docker 给的 0 会被读成「已正常退出」），
                     因此这里只在已停止时展示，不能给个 0 糊弄过去。 -->
                <div v-if="!detail.state.running">
                  <dt>{{ t('container.detail.exitCode') }}</dt>
                  <dd :class="{ 'text-status-down': detail.state.exitCode !== 0 }">
                    {{ detail.state.exitCode ?? '—' }}
                  </dd>
                </div>
                <div v-if="detail.state.healthStatus">
                  <dt>{{ t('container.detail.health') }}</dt>
                  <dd
                    :class="{
                      'text-status-ok': detail.state.healthStatus === 'healthy',
                      'text-status-down': detail.state.healthStatus === 'unhealthy'
                    }"
                  >
                    {{ t(HEALTH_LABEL_KEY[detail.state.healthStatus]) }}
                  </dd>
                </div>
                <!-- 重启计数：反复重启的容器靠这一行才能被看见（退出码为 0 时尤其如此） -->
                <div v-if="detail.state.restartCount > 0">
                  <dt>{{ t('container.detail.restartCount') }}</dt>
                  <dd class="text-status-warn">{{ detail.state.restartCount }}</dd>
                </div>
                <div v-if="detail.state.oomKilled">
                  <dt>{{ t('container.detail.oomKilled') }}</dt>
                  <dd class="text-status-down">{{ t('container.detail.yes') }}</dd>
                </div>
              </dl>
            </SectionCard>

            <SectionCard
              v-if="detail.state.running"
              :title="t('container.detail.metrics')"
              :description="t('container.detail.metricsHint')"
            >
              <div v-if="sample" class="flex flex-col gap-3">
                <div class="flex items-center justify-between gap-4">
                  <span class="text-sm text-content-muted">{{ t('container.detail.cpu') }}</span>
                  <span class="font-mono text-sm">{{ formatPercent(sample.cpuPercent) }}</span>
                </div>

                <div class="flex flex-col gap-1">
                  <div class="flex items-center justify-between gap-4">
                    <span class="text-sm text-content-muted">{{ t('container.detail.memory') }}</span>
                    <span class="font-mono text-sm">
                      {{ formatMemory(sample.memoryUsage, sample.memoryLimit) }}
                    </span>
                  </div>
                  <!-- ⚠️ 上限未知（守护进程没设限）时不画进度条：一条空条会被读成「没占内存」。 -->
                  <el-progress
                    v-if="memoryUsagePercent !== null"
                    :percentage="memoryUsagePercent"
                    :stroke-width="6"
                    :show-text="false"
                  />
                </div>

                <div class="flex items-center justify-between gap-4">
                  <span class="text-sm text-content-muted">{{ t('container.detail.networkIo') }}</span>
                  <span class="font-mono text-sm">
                    {{ formatNetwork(sample.networkRxBytes, sample.networkTxBytes) }}
                  </span>
                </div>

                <!--
                  多指标叠加图（0.6.0）：CPU / 内存走左轴（百分比），网络速率走右轴（字节/秒）。
                  量纲不同不能共用一个轴——否则网络曲线会把 CPU 压成一条直线。
                -->
                <div class="mt-2">
                  <div class="mb-1.5 flex items-center justify-between gap-3">
                    <span class="text-xs text-content-muted">{{ t('container.detail.metricsChart') }}</span>
                    <el-radio-group v-model="windowSeconds" size="small">
                      <el-radio-button :value="60">1m</el-radio-button>
                      <el-radio-button :value="120">2m</el-radio-button>
                      <el-radio-button :value="0">{{ t('container.detail.all') }}</el-radio-button>
                    </el-radio-group>
                  </div>

                  <MetricsChart :samples="visibleSamples" />
                </div>
              </div>

              <p v-else class="text-sm text-content-faint">
                {{ stats.status.value === 'error' ? (stats.error.value ?? '—') : t('container.detail.metricsWaiting') }}
              </p>
            </SectionCard>

            <SectionCard :title="t('container.detail.publishedPorts')">
              <ul v-if="ports.length" class="grid gap-2 font-mono text-xs">
                <li v-for="port in ports" :key="port.text">
                  {{ port.text }}<span v-if="port.extraIps.length"> · {{ port.extraIps.join(', ') }}</span>
                </li>
              </ul>
              <p v-else class="text-sm text-content-faint">—</p>
            </SectionCard>

            <SectionCard :title="t('container.detail.mounts')">
              <div v-if="detail.mounts.length > 0" class="app-table-wrap">
                <table class="app-table">
                  <thead>
                    <tr>
                      <th>{{ t('container.detail.mountType') }}</th>
                      <th>{{ t('container.detail.mountSource') }}</th>
                      <th>{{ t('container.detail.mountTarget') }}</th>
                      <th class="text-right">{{ t('container.detail.mountMode') }}</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="(mount, index) in detail.mounts" :key="index">
                      <td>{{ mount.type }}</td>
                      <td class="font-mono text-xs">{{ mount.source || '—' }}</td>
                      <td class="font-mono text-xs">{{ mount.destination }}</td>
                      <td class="text-right text-xs">
                        {{ mount.readWrite ? t('container.detail.readWrite') : t('container.detail.readOnly') }}
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
              <p v-else class="text-sm text-content-faint">—</p>
            </SectionCard>

            <SectionCard :title="t('container.detail.networks')">
              <div v-if="detail.networks.length > 0" class="app-table-wrap">
                <table class="app-table">
                  <thead>
                    <tr>
                      <th>{{ t('nav.networks') }}</th>
                      <th>{{ t('container.detail.networkIp') }}</th>
                      <th>{{ t('container.detail.networkGateway') }}</th>
                      <th>{{ t('container.detail.networkMac') }}</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="network in detail.networks" :key="network.name">
                      <td>{{ network.name }}</td>
                      <td class="font-mono text-xs">{{ orDash(network.ipAddress) }}</td>
                      <td class="font-mono text-xs">{{ orDash(network.gateway) }}</td>
                      <td class="font-mono text-xs">{{ orDash(network.macAddress) }}</td>
                    </tr>
                  </tbody>
                </table>
              </div>
              <p v-else class="text-sm text-content-faint">—</p>
            </SectionCard>

            <SectionCard :title="t('container.imageUpdate.title')">
              <div class="flex flex-col gap-3">
                <div class="flex items-center gap-2">
                  <ImageUpdateIndicator
                    :state="imageUpdate?.state ?? 'unchecked'"
                    :reason="imageUpdate?.reason ?? null"
                    :local-digest="imageUpdate?.localDigest ?? null"
                    :remote-digest="imageUpdate?.remoteDigest ?? null"
                    :published-at="imageUpdate?.publishedAt ?? null"
                    show-label
                  />
                  <span
                    v-if="imageUpdate?.checkedAt"
                    class="text-xs text-content-muted"
                  >{{ formatDateTime(imageUpdate.checkedAt) }}</span>
                </div>

                <dl class="app-facts">
                  <div>
                    <dt>{{ t('container.imageUpdate.colLocalDigest') }}</dt>
                    <dd class="font-mono text-xs">{{ shortDigest(imageUpdate?.localDigest) || '—' }}</dd>
                  </div>
                  <div>
                    <dt>{{ t('container.imageUpdate.colRemoteDigest') }}</dt>
                    <dd class="font-mono text-xs">{{ shortDigest(imageUpdate?.remoteDigest) || '—' }}</dd>
                  </div>
                  <!--
                    发布时间：仓库里那个版本的构建时刻。
                    ⚠️ **查不到就显示「—」**：它是附注，
                    显示成「未知」会让人以为这个版本没有发布时间。
                  -->
                  <div>
                    <dt>{{ t('container.imageUpdate.colPublishedAt') }}</dt>
                    <dd class="text-xs">{{ imageUpdate?.publishedAt ? formatDateTime(imageUpdate.publishedAt) : '—' }}</dd>
                  </div>
                </dl>

                <div class="flex items-center gap-2">
                  <el-button :loading="checkingImageUpdate" @click="checkImageUpdate">
                    {{ t('container.imageUpdate.check') }}
                  </el-button>
                  <el-button
                    v-if="imageUpdate?.state === 'available'"
                    type="primary"
                    :loading="updatingImage"
                    :disabled="!detail?.effectivePermissions.includes('container.write')"
                    @click="updateImage"
                  >
                    {{ t('container.imageUpdate.updateOne') }}
                  </el-button>
                </div>
              </div>
            </SectionCard>
          </div>
        </el-tab-pane>
        <el-tab-pane :label="t('container.detail.settings')" name="config" lazy>
          <div class="flex flex-col gap-4">
            <SectionCard :title="t('container.detail.hostConfig')">
              <dl class="app-facts">
                <div>
                  <dt>{{ t('container.create.restartPolicy') }}</dt>
                  <dd>{{ restartPolicyLabel(detail.hostConfig.restartPolicy) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.create.autoRemove') }}</dt>
                  <dd>{{ detail.hostConfig.autoRemove ? t('container.detail.yes') : t('container.detail.no') }}</dd>
                </div>
                <div><dt>{{ t('container.create.network') }}</dt><dd>{{ orDash(detail.hostConfig.networkMode) }}</dd></div>
                <div>
                  <dt>{{ t('container.detail.memoryLimit') }}</dt>
                  <dd>{{ formatBytes(detail.hostConfig.memoryLimitBytes, byteUnits) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.detail.nanoCpus') }}</dt>
                  <dd>{{ cpuQuota(detail.hostConfig.nanoCpus) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.detail.privileged') }}</dt>
                  <dd>{{ detail.hostConfig.privileged ? t('container.detail.yes') : t('container.detail.no') }}</dd>
                </div>
                <div v-if="detail.hostConfig.logDriver">
                  <dt>{{ t('container.advanced.logDriver') }}</dt><dd>{{ detail.hostConfig.logDriver }}</dd>
                </div>
                <div v-if="detail.hostConfig.readOnlyRootFilesystem != null">
                  <dt>{{ t('container.detail.readOnlyRootFilesystem') }}</dt>
                  <dd>{{ detail.hostConfig.readOnlyRootFilesystem ? t('container.detail.yes') : t('container.detail.no') }}</dd>
                </div>
              </dl>
            </SectionCard>

            <SectionCard :title="t('container.detail.config')">
              <dl class="app-facts">
                <div>
                  <dt>{{ t('container.create.cmd') }}</dt>
                  <dd class="font-mono text-xs">{{ orDash(detail.config.cmd.join(' ')) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.create.entrypoint') }}</dt>
                  <dd class="font-mono text-xs">{{ orDash(detail.config.entrypoint.join(' ')) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.create.workingDir') }}</dt>
                  <dd class="font-mono text-xs">{{ orDash(detail.config.workingDir) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.create.hostname') }}</dt>
                  <dd class="font-mono text-xs">{{ orDash(detail.config.hostname) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.advanced.user') }}</dt><dd>{{ orDash(detail.config.user) }}</dd>
                </div>
                <div>
                  <dt>{{ t('container.create.tty') }}</dt>
                  <dd>{{ detail.config.tty ? t('container.detail.yes') : t('container.detail.no') }}</dd>
                </div>
              </dl>
            </SectionCard>

            <SectionCard :title="t('container.detail.env')" :description="t('container.detail.envHint')">
              <!--
                环境变量用**两列表格**而不是逐行原文：
                `KEY=VALUE` 逐行输出时，值里的连接串会把一行拉到几百字符，
                键与值其实是两列信息，混在一行里就没法比对（同一组键的值长短参差）。
                ⚠️ 值列必须 `break-all`：token / 连接串里没有断行点，否则卡片会被撑破。
              -->
              <div v-if="envEntries.length > 0" class="app-table-wrap">
                <table class="app-table">
                  <thead>
                    <tr>
                      <th class="w-1/3">{{ t('common.key') }}</th>
                      <th>{{ t('common.value') }}</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="(entry, index) in envEntries" :key="`${entry.key}-${index}`">
                      <td class="font-mono text-xs break-all">{{ entry.key }}</td>
                      <td class="font-mono text-xs break-all">
                        <!-- 空值是合法配置（`FOO=`），给一个浅色占位符比留空更容易辨认 -->
                        <span v-if="entry.value">{{ entry.value }}</span>
                        <span v-else class="text-content-faint">—</span>
                      </td>
                    </tr>
                  </tbody>
                </table>
              </div>
              <p v-else class="text-sm text-content-faint">—</p>
            </SectionCard>

            <SectionCard v-if="Object.keys(detail.config.labels).length > 0" :title="t('container.detail.labels')">
              <!-- 标签的键是动态的（`com.docker.compose.*` 之类），同样走两列表 -->
              <div class="app-table-wrap">
                <table class="app-table">
                  <thead>
                    <tr>
                      <th class="w-1/3">{{ t('common.key') }}</th>
                      <th>{{ t('common.value') }}</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="(value, key) in detail.config.labels" :key="key">
                      <td class="font-mono text-xs break-all">{{ key }}</td>
                      <td class="font-mono text-xs break-all">{{ value }}</td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </SectionCard>
          </div>
        </el-tab-pane>
        <el-tab-pane :label="t('container.detail.inspectJson')" name="raw">
          <ContainerRawInspect
            v-if="activeTab === 'raw'"
            :key="JSON.stringify([hostId, detail.id])"
            :host-id="hostId"
            :container-id="detail.id"
          />
        </el-tab-pane>
      </el-tabs>

      <!--
        ============ 手机端：单一滚动流 ============

        ⚠️ **不套内层标签页**：壳里已经有「概览 / 日志 / 终端 / 文件」四个标签，
        再套一层「概览 / 配置 / Inspect JSON」就是**两层标签嵌套**——
        用户要在一个 44px 高的标签行里再找另一个标签行。
        这里改成「一条向下的滚动流 + 折叠区」：
        首屏是资源本身的信息（标识 / 状态 / 镜像 / 端口 / 指标），
        完整配置收进折叠区，角色分配挪到最末尾。
      -->
      <div v-else class="flex flex-col gap-4">
        <SectionCard :title="t('container.detail.overview')">
          <!--
            **反代配置入口**（0.19.0 · 批次 C3）：与桌面同一个组件、同一位置。
            ⚠️ 手机端原先**完全不可达**——组件只在桌面标签页里，
            于是「生成反代配置」这个功能在手机上根本找不到入口。
            这里只补入口，行为与桌面完全同源（同组件、同 store）。
          -->
          <div class="mb-3">
            <ReverseProxyDialog :key="detail.id" :services="[{ name: detail.name, ports: tcpPorts(detail.ports.map(port => ({ protocol: port.type, containerPort: port.privatePort }))) }]" />
          </div>
          <dl class="app-facts">
            <div>
              <dt>{{ t('container.col.state') }}</dt>
              <dd>
                <ContainerStatusBadge
                  :status="detail.state.status"
                  :health="detail.state.healthStatus"
                  size="md"
                />
              </dd>
            </div>
            <div>
              <dt>{{ t('container.col.image') }}</dt>
              <dd class="font-mono text-xs">
                {{ detail.image }}
                <ImageUpdateIndicator
                  v-if="imageUpdate && imageUpdate.state !== 'unchecked'"
                  class="ml-2 align-middle"
                  :state="imageUpdate.state"
                  :reason="imageUpdate.reason"
                  :local-digest="imageUpdate.localDigest"
                  :remote-digest="imageUpdate.remoteDigest"
                  :published-at="imageUpdate.publishedAt"
                />
              </dd>
            </div>
            <div>
              <dt>{{ t('container.col.ports') }}</dt>
              <dd class="font-mono text-xs">
                <span v-if="ports.length">
                  <span
                    v-for="port in ports"
                    :key="port.text"
                    class="mr-2 inline-block"
                  >{{ port.text }}<span v-if="port.extraIps.length"> · {{ port.extraIps.join(', ') }}</span></span>
                </span>
                <span v-else class="text-content-faint">—</span>
              </dd>
            </div>
            <div>
              <dt>{{ t('container.id') }}</dt>
              <dd class="font-mono text-xs">{{ detail.id }}</dd>
            </div>
            <div>
              <dt>{{ t('container.col.created') }}</dt>
              <dd>{{ formatDateTime(detail.created) }}</dd>
            </div>
            <div v-if="detail.state.startedAt">
              <dt>{{ t('container.detail.startedAt') }}</dt>
              <dd>{{ formatDateTime(detail.state.startedAt) }}</dd>
            </div>
            <div v-if="!detail.state.running">
              <dt>{{ t('container.detail.exitCode') }}</dt>
              <dd :class="{ 'text-status-down': detail.state.exitCode !== 0 }">
                {{ detail.state.exitCode ?? '—' }}
              </dd>
            </div>
            <div v-if="detail.state.healthStatus">
              <dt>{{ t('container.detail.health') }}</dt>
              <dd
                :class="{
                  'text-status-ok': detail.state.healthStatus === 'healthy',
                  'text-status-down': detail.state.healthStatus === 'unhealthy'
                }"
              >
                {{ t(HEALTH_LABEL_KEY[detail.state.healthStatus]) }}
              </dd>
            </div>
            <div v-if="detail.state.restartCount > 0">
              <dt>{{ t('container.detail.restartCount') }}</dt>
              <dd class="text-status-warn">{{ detail.state.restartCount }}</dd>
            </div>
          </dl>
        </SectionCard>

        <SectionCard
          v-if="detail.state.running"
          :title="t('container.detail.metrics')"
          :description="t('container.detail.metricsHint')"
        >
          <div v-if="sample" class="flex flex-col gap-3">
            <div class="flex items-center justify-between gap-4">
              <span class="text-sm text-content-muted">{{ t('container.detail.cpu') }}</span>
              <span class="font-mono text-sm">{{ formatPercent(sample.cpuPercent) }}</span>
            </div>

            <div class="flex flex-col gap-1">
              <div class="flex items-center justify-between gap-4">
                <span class="text-sm text-content-muted">{{ t('container.detail.memory') }}</span>
                <span class="font-mono text-sm">
                  {{ formatMemory(sample.memoryUsage, sample.memoryLimit) }}
                </span>
              </div>
              <el-progress
                v-if="memoryUsagePercent !== null"
                :percentage="memoryUsagePercent"
                :stroke-width="6"
                :show-text="false"
              />
            </div>

            <div class="flex items-center justify-between gap-4">
              <span class="text-sm text-content-muted">{{ t('container.detail.networkIo') }}</span>
              <span class="font-mono text-sm">
                {{ formatNetwork(sample.networkRxBytes, sample.networkTxBytes) }}
              </span>
            </div>

            <div class="mt-2">
              <div class="mb-1.5 flex items-center justify-between gap-3">
                <span class="text-xs text-content-muted">{{ t('container.detail.metricsChart') }}</span>
                <el-radio-group v-model="windowSeconds" size="small">
                  <el-radio-button :value="60">1m</el-radio-button>
                  <el-radio-button :value="120">2m</el-radio-button>
                  <el-radio-button :value="0">{{ t('container.detail.all') }}</el-radio-button>
                </el-radio-group>
              </div>

              <MetricsChart :samples="visibleSamples" />
            </div>
          </div>

          <p v-else class="text-sm text-content-faint">
            {{ stats.status.value === 'error' ? (stats.error.value ?? '—') : t('container.detail.metricsWaiting') }}
          </p>
        </SectionCard>

        <SectionCard :title="t('mobile.containerDetail.mainConfig')">
          <dl class="app-facts">
            <div>
              <dt>{{ t('container.create.restartPolicy') }}</dt>
              <dd>{{ restartPolicyLabel(detail.hostConfig.restartPolicy) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.autoRemove') }}</dt>
              <dd>{{ detail.hostConfig.autoRemove ? t('container.detail.yes') : t('container.detail.no') }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.network') }}</dt>
              <dd>{{ orDash(detail.hostConfig.networkMode) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.detail.memoryLimit') }}</dt>
              <dd>{{ formatBytes(detail.hostConfig.memoryLimitBytes, byteUnits) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.detail.nanoCpus') }}</dt>
              <dd>{{ cpuQuota(detail.hostConfig.nanoCpus) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.detail.privileged') }}</dt>
              <dd>{{ detail.hostConfig.privileged ? t('container.detail.yes') : t('container.detail.no') }}</dd>
            </div>
            <div v-if="detail.hostConfig.logDriver">
              <dt>{{ t('container.create.logDriver') }}</dt>
              <dd>{{ detail.hostConfig.logDriver }}</dd>
            </div>
            <div v-if="detail.hostConfig.readOnlyRootFilesystem != null">
              <dt>{{ t('container.detail.readOnlyRootFilesystem') }}</dt>
              <dd>{{ detail.hostConfig.readOnlyRootFilesystem ? t('container.detail.yes') : t('container.detail.no') }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.cmd') }}</dt>
              <dd class="font-mono text-xs">{{ orDash(detail.config.cmd.join(' ')) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.entrypoint') }}</dt>
              <dd class="font-mono text-xs">{{ orDash(detail.config.entrypoint.join(' ')) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.workingDir') }}</dt>
              <dd class="font-mono text-xs">{{ orDash(detail.config.workingDir) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.hostname') }}</dt>
              <dd class="font-mono text-xs">{{ orDash(detail.config.hostname) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.user') }}</dt>
              <dd>{{ orDash(detail.config.user) }}</dd>
            </div>
            <div>
              <dt>{{ t('container.create.tty') }}</dt>
              <dd>{{ detail.config.tty ? t('container.detail.yes') : t('container.detail.no') }}</dd>
            </div>
          </dl>
        </SectionCard>

        <!--
          折叠区：完整配置默认收起。

          ⚠️ **环境变量要提示**：它常含密码 / Token，手机上截图分享的概率更高。
        -->
        <details class="mobile-detail-fold">
          <summary>
            <span>{{ t('container.detail.env') }}</span>
            <span class="text-xs text-content-muted">{{ envEntries.length }}</span>
          </summary>
          <div class="mobile-detail-fold-body">
            <p class="mb-2 text-xs text-content-muted">{{ t('container.detail.envHint') }}</p>
            <div v-if="envEntries.length > 0" class="app-table-wrap">
              <table class="app-table">
                <thead>
                  <tr>
                    <th class="w-1/3">{{ t('common.key') }}</th>
                    <th>{{ t('common.value') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(entry, index) in envEntries" :key="`${entry.key}-${index}`">
                    <td class="font-mono text-xs break-all">{{ entry.key }}</td>
                    <td class="font-mono text-xs break-all">
                      <span v-if="entry.value">{{ entry.value }}</span>
                      <span v-else class="text-content-faint">—</span>
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
            <p v-else class="text-sm text-content-faint">—</p>
          </div>
        </details>

        <details class="mobile-detail-fold">
          <summary>
            <span>{{ t('container.detail.mounts') }}</span>
            <span class="text-xs text-content-muted">{{ detail.mounts.length }}</span>
          </summary>
          <div class="mobile-detail-fold-body">
            <div v-if="detail.mounts.length > 0" class="app-table-wrap">
              <table class="app-table">
                <thead>
                  <tr>
                    <th>{{ t('container.detail.mountType') }}</th>
                    <th>{{ t('container.detail.mountSource') }}</th>
                    <th>{{ t('container.detail.mountTarget') }}</th>
                    <th class="text-right">{{ t('container.detail.mountMode') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(mount, index) in detail.mounts" :key="index">
                    <td>{{ mount.type }}</td>
                    <td class="font-mono text-xs">{{ mount.source || '—' }}</td>
                    <td class="font-mono text-xs">{{ mount.destination }}</td>
                    <td class="text-right text-xs">
                      {{ mount.readWrite ? t('container.detail.readWrite') : t('container.detail.readOnly') }}
                    </td>
                  </tr>
                </tbody>
              </table>
            </div>
            <p v-else class="text-sm text-content-faint">—</p>
          </div>
        </details>

        <details class="mobile-detail-fold">
          <summary>
            <span>{{ t('container.detail.networks') }}</span>
            <span class="text-xs text-content-muted">{{ detail.networks.length }}</span>
          </summary>
          <div class="mobile-detail-fold-body">
            <div v-if="detail.networks.length > 0" class="app-table-wrap">
              <table class="app-table">
                <thead>
                  <tr>
                    <th>{{ t('nav.networks') }}</th>
                    <th>{{ t('container.detail.networkIp') }}</th>
                    <th>{{ t('container.detail.networkGateway') }}</th>
                    <th>{{ t('container.detail.networkMac') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="network in detail.networks" :key="network.name">
                    <td>{{ network.name }}</td>
                    <td class="font-mono text-xs">{{ orDash(network.ipAddress) }}</td>
                    <td class="font-mono text-xs">{{ orDash(network.gateway) }}</td>
                    <td class="font-mono text-xs">{{ orDash(network.macAddress) }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
            <p v-else class="text-sm text-content-faint">—</p>
          </div>
        </details>

        <details v-if="Object.keys(detail.config.labels).length > 0" class="mobile-detail-fold">
          <summary>
            <span>{{ t('container.detail.labels') }}</span>
            <span class="text-xs text-content-muted">{{ Object.keys(detail.config.labels).length }}</span>
          </summary>
          <div class="mobile-detail-fold-body">
            <div class="app-table-wrap">
              <table class="app-table">
                <thead>
                  <tr>
                    <th class="w-1/3">{{ t('common.key') }}</th>
                    <th>{{ t('common.value') }}</th>
                  </tr>
                </thead>
                <tbody>
                  <tr v-for="(value, key) in detail.config.labels" :key="key">
                    <td class="font-mono text-xs break-all">{{ key }}</td>
                    <td class="font-mono text-xs break-all">{{ value }}</td>
                  </tr>
                </tbody>
              </table>
            </div>
          </div>
        </details>

        <!--
          ⚠️ **原始 JSON 展开后才拉**：折叠区里的组件照样会挂载，
          不加这一层的话每次打开概览都要多一次 inspect 原文请求。
        -->
        <details class="mobile-detail-fold" @toggle="onRawToggle">
          <summary>
            <span>{{ t('container.detail.inspectJson') }}</span>
          </summary>
          <div class="mobile-detail-fold-body">
            <ContainerRawInspect
              v-if="rawOpen"
              :key="JSON.stringify([hostId, detail.id])"
              :host-id="hostId"
              :container-id="detail.id"
            />
          </div>
        </details>

        <!--
          **角色分配放到最后**：它是管理块，不是资源信息。
          放在首屏会把「这是哪个容器、跑得怎么样」挤到屏幕外。
        -->
        <details v-if="auth.hasPermission('role.read')" class="mobile-detail-fold">
          <summary>
            <span>{{ t('containerRbac.title') }}</span>
          </summary>
          <div class="mobile-detail-fold-body mobile-rbac-fold">
            <ContainerRoleAssignments :host="hostId" :container-id="containerId" />
          </div>
        </details>
      </div>
    </template>

    <!--
      七个操作对话框的**统一宿主**（0.7.0），与列表页共用同一个组件。

      ⚠️ **重建后要换到新容器 ID 上**：旧容器已让位，而本页的 URL 还指着它——
      不换的话用户看到的会是「重建完页面 404 了」。
    -->
    <ContainerOperationDialogs
      ref="operationDialogs"
      :host-id="hostId"
      :target="operationTarget"
      @done="onOperationDone"
      @recreated="onRecreated"
    />
  </div>
</template>

<style scoped>
/*
 * 折叠区：`<details>` 的默认标记（▸）在窄屏上很小，
 * 换成整行 44px 的可点区域——手机上折叠区是主要导航手段。
 */
.mobile-detail-fold {
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
}

.mobile-detail-fold > summary {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  min-height: 44px;
  padding: 0 .75rem;
  cursor: pointer;
  font-size: .875rem;
  list-style: none;
}

.mobile-detail-fold > summary::-webkit-details-marker {
  display: none;
}

.mobile-detail-fold[open] > summary {
  border-block-end: 1px solid var(--border-subtle);
}

.mobile-detail-fold-body {
  padding: .75rem;
}

/*
  手机端「角色分配」区块的触控目标（0.20.0 移动端规范：常用触控目标 >= 44x44 CSS px）。

  ⚠️ 为什么写在这里，而不是写进 `styles/main.css`：
  全局窄屏块只该管**通用**控件，而这一块是**页面自己的排布**——
  全局块一旦开始管页面级排布，别的页面会跟着被改。

  ⚠️ 为什么这里不用再写一份媒体查询：
  这块内容**只在手机分支里渲染**（桌面分支在页头下另有一处），
  「是不是手机」已经由 JS 用同一个媒体查询（`utils/mobile-breakpoint.ts`）判过了；
  在这里再写一份媒体查询就多出一处可能漂移的副本，
  漂移的后果不是「多了一行 CSS」，而是「手机壳配桌面尺寸」。

  ⚠️ 为什么用 `min-height` 不用 `height`：
  Element Plus 的输入框 / 下拉默认 32px 高（`min-height`），低于 44px 门槛；
  `height` 会把文字挤偏，`min-height` 只抬下限、不改宽度，因此不会引起横向溢出。
*/
.mobile-rbac-fold :deep(.el-input__wrapper),
.mobile-rbac-fold :deep(.el-select__wrapper) {
  min-height: 44px;
}

.mobile-rbac-fold :deep(.el-button) {
  min-height: 44px;
}
</style>
