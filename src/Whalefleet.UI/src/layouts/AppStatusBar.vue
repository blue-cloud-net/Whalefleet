<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { shouldUseMock } from '@/mocks/switch'

/**
 * 底部常驻状态栏（控制台）。
 *
 * ## 显示什么
 * - 左：mock 标记（**只在 mock 模式下出现**）
 * - 中：当前主机 · Docker 版本 · 运行/总数 · 核数
 * - 右：留空（预留）
 *
 * ## 明确不显示什么（都是「看起来该有、但没有数据源」的东西）
 * - **应用版本号**：仓库里没有版本来源（csproj 无 `<Version>`，也没有版本端点），
 *   写一个「v0.x.x」就是编造。
 * - **内存占用**：Docker Engine API 没有宿主机级实时内存端点（`/info` 只有 `MemTotal`），
 *   底栏与侧栏卡一样只给**静态上限**，且必须标明是上限。
 * - **后端连接状态**：应用里没有「连接健康度」这类状态（只有单次请求的成败），
 *   显示一个自己都没数据来源的绿点，比不显示更糟。
 *
 * ## 为什么只在 lg+ 显示
 * 窄屏上这 28px 会挤掉本就紧张的列表高度，而它承载的信息（主机名、核数）
 * 在窄屏另有出处（顶栏主机选择器 + 页面标题）。
 */
const host = useHostStore()
const { t } = useI18n()

/** mock 标记：口径与顶栏 `MockBadge` 完全一致（同一个判定函数 + 同样的 DEV 门控）。 */
const mockEnabled = import.meta.env.DEV && shouldUseMock()

/** 当前主机；全局作用域下为 null（主机段整段不渲染）。 */
const current = computed(() => host.currentHost)

/** 离线时数值显示「—」而不是 0（与侧栏主机卡同口径）。 */
const isOffline = computed(() => current.value?.status === 'offline')

const dockerVersion = computed(() => current.value?.version?.version ?? null)

const runningLabel = computed(() => {
  const counts = current.value?.counts

  if (isOffline.value || !counts) return '—'

  return `${counts.containersRunning} / ${counts.containers}`
})

const cpuLabel = computed(() => {
  const cpu = current.value?.daemon?.cpuCount

  if (isOffline.value || cpu === null || cpu === undefined) return '—'

  return t('statusbar.cpuValue', { count: cpu })
})
</script>

<template>
  <!--
    ⚠️ **用 fixed 定位，不用 flex 兄弟节点**：根布局是 `min-h-screen flex flex-col`
    ——「至少一屏」而不是「恰好一屏」。内容比一屏长时，整条高度链变成内容高度，
    滚的是**文档**而不是内容区，底栏作为 flex 最后一个子元素会被推到屏幕之外
    （症状是「底栏根本没渲染」，而它其实在页面最下面 thousands 像素处）。
    改成 fixed 后它恒定贴在视口底部，与滚动无关。
    内容区因此需要 `lg:pb-[var(--statusbar-h)]` 让出这 28px，否则最后一行永远被压在底下。
  -->
  <div
    class="fixed inset-x-0 bottom-0 z-30 hidden lg:flex h-[var(--statusbar-h)] items-center gap-3 px-4 border-t border-line-subtle bg-surface-card/95 backdrop-blur-sm text-[11px] text-content-faint select-none"
  >
    <!-- 左：mock 标记 -->
    <div class="flex items-center gap-1.5 min-w-0">
      <span
        v-if="mockEnabled"
        class="app-chip bg-amber-500/15 text-amber-600 dark:text-amber-400 ring-amber-500/40 font-semibold"
        role="status"
      >
        <span class="i-carbon-debug text-xs" aria-hidden="true" />
        {{ t('statusbar.mock') }}
      </span>
    </div>

    <!-- 中：当前主机上下文（全局作用域整段不渲染） -->
    <div v-if="current" class="flex-1 flex items-center justify-center gap-2 min-w-0 app-truncate">
      <span class="font-medium text-content-muted">{{ current.name }}</span>
      <span aria-hidden="true">·</span>
      <span class="app-tabular">
        {{ t('statusbar.docker') }} {{ dockerVersion ?? '—' }}
      </span>
      <span aria-hidden="true">·</span>
      <span class="app-tabular">
        {{ t('statusbar.running') }} {{ runningLabel }}
      </span>
      <span aria-hidden="true">·</span>
      <span class="app-tabular">{{ cpuLabel }}</span>
    </div>
    <div v-else class="flex-1" />

    <!-- 右：预留 -->
    <div class="flex items-center gap-2" />
  </div>
</template>
