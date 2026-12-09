<script setup lang="ts">
import { computed, onMounted, onUnmounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import SectionCard from '@/components/common/SectionCard.vue'
import { useContainerUsageStore } from '@/stores/container-usage'
import {
  MISSING_VALUE,
  isSampling,
  sortUsage,
  usageCoverageHint,
  type UsageSortMode
} from '@/utils/container-usage'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { formatByteRate, formatPercent } from '@/utils/host-metrics'
import { formatDateTime } from '@/utils/datetime'
import type { ContainerUsageEntry } from '@/types/api'

/**
 * 容器占用面板（0.19.0 容器使用状态页的「容器占用」页签）。
 *
 * ## 它回答什么
 * 「这台机器上，容器占了多少、谁占得最多」——**只到容器粒度**。
 * 宿主粒度在同一个状态页的「主机指标」页签里，两者的口径不同、**不可互相换算**：
 * 宿主 CPU% 是整机百分比，容器 CPU% 以单核 100% 计（多核可超过 100）。
 *
 * ## 为什么是只读页
 * 它不做任何变更操作 ⇒ 没有行内动作列、没有批量动作。
 * 「谁在占资源」是一个**观察**问题，不是「操作哪个」的问题。
 *
 * ## 三种「没有值」
 * - **采集中**：订阅刚建立、采样泵还没跑出第一帧 ⇒ 显示「采集中」；
 * - **不可采集**（`—`）：采样器给了值但这一项算不出来（如首帧的网络速率）；
 * - **未设限**：内存上限为 0 ⇒ 占比不可算，显示「未设限」而不是 0%。
 */
const props = defineProps<{ hostId: string }>()

const { t } = useI18n()
const store = useContainerUsageStore()

/** 排序列。 */
const sortMode = ref<UsageSortMode>('cpu')

const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

const entries = computed<ContainerUsageEntry[]>(() => store.usage?.containers ?? [])

const rows = computed(() => sortUsage(entries.value, sortMode.value))

const coverage = computed(() => {
  const usage = store.usage
  if (!usage) return null

  return usageCoverageHint(usage.sampledCount, usage.runningCount, usage.truncated)
})

const truncated = computed(() => store.usage?.truncated ?? false)

/**
 * CPU 单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function cpuCell(entry: ContainerUsageEntry): string {
  if (isSampling(entry)) return t('status.usage.sampling')
  if (entry.cpuPercent === null) return MISSING_VALUE

  return formatPercent(entry.cpuPercent)
}

/**
 * 内存单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function memoryCell(entry: ContainerUsageEntry): string {
  if (entry.memoryUsage === null) return isSampling(entry) ? t('status.usage.sampling') : MISSING_VALUE

  const usage = formatBytes(entry.memoryUsage, byteUnits.value)
  if (!entry.memoryLimit) return `${usage} / ${t('status.usage.noLimit')}`

  return `${usage} / ${formatBytes(entry.memoryLimit, byteUnits.value)}`
}

/**
 * 网络速率单元格。
 *
 * @param value 速率（字节/秒）。
 * @returns 显示文本。
 */
function rateCell(value: number | null): string {
  if (value === null) return MISSING_VALUE

  return formatByteRate(value)
}

/**
 * 采样时刻单元格。
 *
 * @param entry 占用条目。
 * @returns 显示文本。
 */
function sampledAtCell(entry: ContainerUsageEntry): string {
  if (entry.sampleTimestamp === null) return isSampling(entry) ? t('status.usage.sampling') : MISSING_VALUE

  return formatDateTime(entry.sampleTimestamp)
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
  <SectionCard
    class="app-section"
    :title="t('status.usage.title')"
    :description="t('status.usage.hint')"
  >
    <template #actions>
      <el-radio-group v-model="sortMode" size="small">
        <el-radio-button value="cpu">{{ t('status.usage.sortCpu') }}</el-radio-button>
        <el-radio-button value="memory">{{ t('status.usage.sortMemory') }}</el-radio-button>
      </el-radio-group>
    </template>

    <!--
      覆盖率提示：**采样数少于可见运行中容器数时必须说**。
      把「采样了 100 个」显示成「全机 100 个」是失实——
      界面上的数字会因此被当成全量。
    -->
    <p v-if="coverage" class="mb-2 text-xs text-content-muted">
      {{ t(coverage.key, coverage.params) }}
    </p>
    <p v-if="truncated" class="mb-2 text-xs text-content-muted">
      {{ t('status.usage.truncated') }}
    </p>

    <el-table v-loading="store.loading" :data="rows" class="app-table" size="small">
      <el-table-column :label="t('status.usage.columns.name')" min-width="160">
        <template #default="{ row }">{{ row.containerName }}</template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.image')" min-width="160">
        <template #default="{ row }">{{ row.image }}</template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.state')" width="110">
        <template #default="{ row }">{{ row.state }}</template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.cpu')" width="110" align="right">
        <template #default="{ row }">
          <span class="app-tabular">{{ cpuCell(row) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.memory')" min-width="180" align="right">
        <template #default="{ row }">
          <span class="app-tabular">{{ memoryCell(row) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.networkRx')" width="120" align="right">
        <template #default="{ row }">
          <span class="app-tabular">{{ rateCell(row.networkRxBytesPerSecond) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.networkTx')" width="120" align="right">
        <template #default="{ row }">
          <span class="app-tabular">{{ rateCell(row.networkTxBytesPerSecond) }}</span>
        </template>
      </el-table-column>
      <el-table-column :label="t('status.usage.columns.sampledAt')" width="170">
        <template #default="{ row }">
          <span class="app-tabular">{{ sampledAtCell(row) }}</span>
        </template>
      </el-table-column>

      <template #empty>
        <div class="py-6 text-center text-sm text-content-muted">
          {{ t('status.usage.empty') }}
        </div>
      </template>
    </el-table>

    <p v-if="store.error" class="mt-3 text-sm text-status-down">
      {{ t('status.usage.failed') }}：{{ store.error }}
    </p>
  </SectionCard>
</template>
