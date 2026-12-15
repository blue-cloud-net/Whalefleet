<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useContainerUsageStore } from '@/stores/container-usage'
import {
  MISSING_VALUE,
  isSampling,
  sortUsage,
  usageHints,
  type UsageSortColumn
} from '@/utils/container-usage'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { formatByteRate, formatPercent } from '@/utils/host-metrics'
import type { ContainerUsageEntry } from '@/types/api'

/**
 * 手机版的容器占用列表（0.20.0 移动端适配 · 批次 B）。
 *
 * ## 它回答什么
 * 「这台机器上，容器占了多少、谁占得最多」——**只到容器粒度**。
 * 宿主粒度在同一个状态页的「实时性能」区里，两者的口径不同、**不可互相换算**：
 * 宿主 CPU% 是整机百分比，容器 CPU% 以单核 100% 计（多核可超过 100）。
 *
 * ## 为什么是卡片而不是表格
 * 桌面用 `el-table`（8 列，min-width 合计 ~1000px）。手机上横向滚动一张表，
 * 用户永远不知道自己看的是第几列——所以手机端改成**一行一个容器**的卡片：
 * 名称与镜像一行，状态与 CPU 一行，内存与网络一行。
 *
 * ## 为什么另建组件而不改 `ContainerUsagePanel`
 * `ContainerUsagePanel.vue` 是 0.19.0 的桌面实现，且 0.19 分支正在改它
 * （+523 行在途改动、另加图表视图与视图切换）。改它必然冲突 ⇒ 这里另起一个
 * 手机组件，**读同一个 store**（`stores/container-usage.ts`），
 * 数据与桌面同源同值。
 *
 * ## 为什么是只读
 * 「谁在占资源」是一个**观察**问题，不是「操作哪个」的问题 ⇒ 手机端不提供任何操作入口。
 */
const props = defineProps<{ hostId: string }>()

const { t } = useI18n()
const store = useContainerUsageStore()

/**
 * 排序列（手机端只给两个口径，与桌面一致）。
 *
 * ⚠️ 用 0.19 的 `UsageSortState` 口径（列 + 方向），而不是 0.20 自带的
 * `UsageSortMode`：桌面版（`ContainerUsagePanel.vue`）走的是 `sortUsage(entries, state)`，
 * 两套排序入口会让「手机按 CPU 排、桌面按名称排」这种不一致无从排查。
 */
const sortColumn = ref<UsageSortColumn>('cpu')

/** 字节单位走 i18n：与镜像 / 卷体积的展示口径一致。 */
const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

const entries = computed<ContainerUsageEntry[]>(() => store.usage?.containers ?? [])

const rows = computed(() =>
  sortUsage(entries.value, { column: sortColumn.value, direction: 'desc' })
)

/**
 * 覆盖率提示（i18n key + 参数）。
 *
 * ⚠️ 复用 0.19 的 `usageHints()`：它的口径是「匹配数 / 已采样数 / 可见运行中数」，
 * 与桌面版同一套措辞（`status.usage.coverage` / `scope` / `noMatch`），
 * 手机端自造一套文案只会让同一件事在两个页面上说成两句话。
 */
const hints = computed(() => usageHints(store.usage))

const truncated = computed(() => store.usage?.truncated ?? false)

/**
 * CPU 单元格。
 *
 * ⚠️ 首帧未到时是「采集中」，**不是** 0%——0 会被读成「这个容器很闲」。
 */
function cpuText(entry: ContainerUsageEntry): string {
  if (isSampling(entry)) return t('status.usage.sampling')
  if (entry.cpuPercent === null) return MISSING_VALUE

  return formatPercent(entry.cpuPercent)
}

/**
 * 内存单元格。
 *
 * ⚠️ 未设限（上限为 0）时占比**不可算** ⇒ 显示「未设限」而不是 0%。
 */
function memoryText(entry: ContainerUsageEntry): string {
  if (entry.memoryUsage === null) return isSampling(entry) ? t('status.usage.sampling') : MISSING_VALUE

  const usage = formatBytes(entry.memoryUsage, byteUnits.value)
  if (!entry.memoryLimit) return `${usage} / ${t('status.usage.noLimit')}`

  return `${usage} / ${formatBytes(entry.memoryLimit, byteUnits.value)}`
}

/** 网络速率单元格；缺值时是破折号，不是 0。 */
function rateText(value: number | null): string {
  if (value === null) return MISSING_VALUE

  return formatByteRate(value)
}

onMounted(() => {
  store.start(props.hostId)
})

onUnmounted(() => {
  store.stop()
})

// 切换主机时重新拉：否则会把上一台机器的数字留在页面上
watch(
  () => props.hostId,
  (value) => {
    store.start(value)
  }
)
</script>

<template>
  <div>
    <!--
      排序：**两个口径**的可横滑 chips。
      ⚠️ 触控目标不小于 44px（`min-h-11`），与其它手机页的筛选 chips 同一口径。

      ⚠️ **不要用 `-mx-1`**：负外边距让这个容器比父级宽 8px，
      而它的父级（`section.app-card` 的内容盒）没有对应的 padding 补偿
      ⇒ 容器**溢出到卡片外**（实测 320 视口：258 > 254，超 4px）。
      横向滚动的内容靠 `overflow-x-auto` 自己裁，不需要负外边距。
    -->
    <div class="flex gap-1.5 overflow-x-auto pb-1">
      <button
        v-for="option in [
          { value: 'cpu', label: t('status.usage.sortCpu') },
          { value: 'memory', label: t('status.usage.sortMemory') }
        ]"
        :key="option.value"
        type="button"
        class="min-h-11 shrink-0 rounded-md border px-3 text-xs transition-colors"
        :class="
          sortColumn === option.value
            ? 'border-transparent bg-brand-500/10 text-brand-600 dark:text-brand-400'
            : 'border-line-subtle text-content-muted'
        "
        @click="sortColumn = option.value as UsageSortColumn"
      >
        {{ option.label }}
      </button>
    </div>

    <!--
      覆盖率提示：**采样数少于可见运行中容器数时必须说**。
      把「采样了 100 个」显示成「全机 100 个」是失实——
      界面上的数字会因此被当成全量。
    -->
    <p
      v-for="hint in hints"
      :key="hint.key"
      class="mt-2 text-xs text-content-muted"
    >
      {{ t(hint.key, hint.params) }}
    </p>
    <p v-if="truncated" class="mt-1 text-xs text-content-muted">
      {{ t('status.usage.truncated') }}
    </p>

    <p v-if="store.loading && rows.length === 0" class="mt-3 text-xs text-content-faint">
      {{ t('common.loading') }}
    </p>

    <p v-if="store.error" class="mt-3 text-xs text-status-down">
      {{ t('status.usage.failed') }}
    </p>

    <p v-else-if="!store.loading && rows.length === 0" class="mt-3 text-xs text-content-muted">
      {{ t('status.usage.empty') }}
    </p>

    <!--
      一行一个容器：名字与镜像、状态与 CPU、内存与网络。
      ⚠️ **`grid-cols-1` 不是可省**：单列 `grid` 的隐式轨道按 max-content 算，
      容器名越长轨道越宽 ⇒ `truncate` 失效 ⇒ 内容溢出到卡片外。
      `grid-cols-1` = `minmax(0, 1fr)`，轨道宽度等于容器宽度。
    -->
    <ul v-if="rows.length > 0" class="mt-2 grid grid-cols-1 gap-2">
      <li
        v-for="row in rows"
        :key="row.containerId"
        class="min-w-0 rounded-lg border border-line-subtle px-3 py-2.5"
      >
        <div class="flex items-baseline justify-between gap-3">
          <span class="min-w-0 flex-1 truncate text-[13px] font-semibold text-content-strong">
            {{ row.containerName }}
          </span>
          <span class="shrink-0 text-xs text-content-muted">{{ row.state }}</span>
        </div>
        <p class="mt-0.5 truncate text-[11px] text-content-muted">{{ row.image }}</p>

        <dl class="mt-2 grid gap-1">
          <div class="flex items-baseline gap-3">
            <dt class="w-16 shrink-0 text-[11px] text-content-muted">
              {{ t('status.usage.columns.cpu') }}
            </dt>
            <dd class="min-w-0 flex-1 text-[13px] app-tabular text-content-body">
              {{ cpuText(row) }}
            </dd>
          </div>
          <div class="flex items-baseline gap-3">
            <dt class="w-16 shrink-0 text-[11px] text-content-muted">
              {{ t('status.usage.columns.memory') }}
            </dt>
            <dd class="min-w-0 flex-1 text-[13px] break-all app-tabular text-content-body">
              {{ memoryText(row) }}
            </dd>
          </div>
          <div class="flex items-baseline gap-3">
            <dt class="w-16 shrink-0 text-[11px] text-content-muted">
              {{ t('status.usage.columns.networkRx') }}
            </dt>
            <dd class="min-w-0 flex-1 text-[13px] app-tabular text-content-body">
              {{ rateText(row.networkRxBytesPerSecond) }}
            </dd>
          </div>
          <div class="flex items-baseline gap-3">
            <dt class="w-16 shrink-0 text-[11px] text-content-muted">
              {{ t('status.usage.columns.networkTx') }}
            </dt>
            <dd class="min-w-0 flex-1 text-[13px] app-tabular text-content-body">
              {{ rateText(row.networkTxBytesPerSecond) }}
            </dd>
          </div>
        </dl>
      </li>
    </ul>
  </div>
</template>
