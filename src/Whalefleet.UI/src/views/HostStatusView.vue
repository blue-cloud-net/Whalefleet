<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import { getHostDiskUsage } from '@/api/host'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import HostMetricsTrends from '@/components/business/HostMetricsTrends.vue'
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
 *
 * ## 实时指标
 *
 * 早先这里是三块「不支持」占位，理由是「Docker Engine API 没有宿主机级指标端点」。
 * 这个理由**曾经成立**，但 0.19 起平台有了 Agent：Agent 采集宿主机 CPU / 内存 / 负载
 * 并上报，`POST /api/v1/hosts/{hostId}/metrics` 能取到最近 60 个采样。
 * 于是这一块换成了**真实趋势图**（`HostMetricsTrends`）。
 *
 * ⚠️ 三张图（CPU / 内存 / 负载）**共用一条时间轴**：悬停任意一张，三张的读点一起动。
 */
const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const host = useHostStore()

const hostId = computed(() => String(route.params.hostId ?? ''))
const currentHost = computed(
  () => host.hosts.find((h) => h.id === hostId.value) ?? null
)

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

async function loadDiskUsage(): Promise<void> {
  if (!hostId.value) return

  diskLoading.value = true
  diskError.value = null

  try {
    disk.value = await getHostDiskUsage(hostId.value)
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
  void loadDiskUsage()
})

function goEvents() {
  router.push({ name: 'host-events', params: { hostId: hostId.value } })
}
</script>

<template>
  <div>
    <PageHeader
      icon="i-carbon-activity"
      :title="t('nav.status')"
      :subtitle="currentHost?.name ?? hostId"
      narrow
    />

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
    <SectionCard class="app-section" :title="t('status.events')">      <div class="py-6 text-center">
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
  </div>
</template>