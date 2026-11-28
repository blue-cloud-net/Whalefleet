<script setup lang="ts">
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import StatusDot from '@/components/common/StatusDot.vue'
import { formatBytes } from '@/utils/log-format'

/**
 * 侧栏底部的主机状态卡（控制台）。
 *
 * ## 数据从哪来
 * 全部取自 `useHostStore()` **已经缓存**的主机概览（`hosts[].counts` / `daemon` / `version`），
 * 由 store 的 `loadHostDetails()` 一次性补齐 → **本组件不发任何请求，也不新增轮询**。
 *
 * ## 为什么只给「上限」不给「占用」
 * Docker Engine API **没有宿主机级实时 CPU / 内存端点**
 * （`/info` 只有 `NCPU` 与 `MemTotal`，见 `HostDaemonDetail.cs`），
 * 所以这里的核数与内存都是**静态上限**，界面上必须写成「内存上限」——
 * 写成「内存 11 GB」会被读成「现在占了 11 GB」，那是谎报。
 *
 * ## 离线时显示「—」而不是 0
 * 主机离线时 `counts` / `daemon` 拿不到，界面上显示「—」：
 * 「0」是一个具体的数（这台机器确实没有容器），而「—」才是「不知道」。
 * 把不知道说成 0，是运维界面最常见也最有害的一种撒谎。
 */
const host = useHostStore()
const router = useRouter()
const { t } = useI18n()

/** 当前主机；全局作用域下为 null（此时整张卡不渲染）。 */
const current = computed(() => host.currentHost)

/** 离线时不展示任何数字（见上方说明）。 */
const isOffline = computed(() => current.value?.status === 'offline')

const running = computed(() => current.value?.counts?.containersRunning ?? null)
const total = computed(() => current.value?.counts?.containers ?? null)
const cpuCount = computed(() => current.value?.daemon?.cpuCount ?? null)

/** 内存上限（静态值，不是占用）。 */
const memoryLimit = computed(() => {
  const bytes = current.value?.daemon?.memoryBytes

  return typeof bytes === 'number' && bytes > 0 ? formatBytes(bytes) : null
})

/** 「运行 N / 共 M」；取不到就显示「—」。 */
const runningLabel = computed(() => {
  if (isOffline.value || running.value === null || total.value === null) return '—'

  return `${running.value} / ${total.value}`
})

const cpuLabel = computed(() => {
  if (isOffline.value || cpuCount.value === null) return '—'

  return t('sidebar.hostCard.cpuValue', { count: cpuCount.value })
})

const memoryLabel = computed(() => {
  if (isOffline.value || memoryLimit.value === null) return '—'

  return memoryLimit.value
})

/**
 * 进入该主机的概览页。
 *
 * ⚠️ 路由参数用 `id` 而不是 `name`：后端列表接口返回的 `id` 就是**路径里的 hostId**
 * （见 `api/host.ts` 的说明），与主机选择器拼 URL 用的是同一个值——
 * 用 `name` 拼会在真实后端上解析不到主机。
 */
function openDashboard(): void {
  const id = current.value?.id

  if (!id) return

  router.push({ name: 'host-dashboard', params: { hostId: id } })
}
</script>

<template>
  <!--
    全局作用域（无当前主机）时**整张卡不渲染**：
    没有主机上下文时编一个「聚合值」出来，比没有这张卡更糟。
  -->
  <div v-if="current" class="px-2 py-2 border-t border-line-subtle">
    <div class="rounded-md bg-surface-sunken px-2.5 py-2">
      <div class="flex items-center gap-1.5 min-w-0">
        <StatusDot :status="current.status" size="sm" :pulse="false" />
        <span class="text-xs font-medium text-content-strong app-truncate">{{ current.name }}</span>
      </div>

      <dl class="mt-1.5 space-y-0.5 text-[11px] text-content-muted">
        <div class="flex items-center justify-between gap-2">
          <dt>{{ t('sidebar.hostCard.running') }}</dt>
          <dd class="app-tabular text-content-strong">{{ runningLabel }}</dd>
        </div>
        <div class="flex items-center justify-between gap-2">
          <dt>{{ t('sidebar.hostCard.cpu') }}</dt>
          <dd class="app-tabular text-content-strong">{{ cpuLabel }}</dd>
        </div>
        <div class="flex items-center justify-between gap-2">
          <dt>{{ t('sidebar.hostCard.memoryLimit') }}</dt>
          <dd class="app-tabular text-content-strong">{{ memoryLabel }}</dd>
        </div>
      </dl>

      <button
        type="button"
        class="mt-1.5 inline-flex items-center gap-0.5 text-[11px] text-brand-600 dark:text-brand-400 hover:underline"
        @click="openDashboard"
      >
        {{ t('sidebar.hostCard.viewStatus') }}
        <span class="i-carbon-arrow-right text-xs" aria-hidden="true" />
      </button>
    </div>
  </div>
</template>
