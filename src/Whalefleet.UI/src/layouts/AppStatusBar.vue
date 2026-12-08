<script setup lang="ts">
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import { shouldUseMock } from '@/mocks/switch'
import {
  CONNECTION_ICON,
  CONNECTION_LABEL_KEY,
  MISSING,
  formatPercent
} from '@/utils/host-metrics'

/**
 * 底部常驻**性能页脚**（主机性能展示改造 · 第一阶段）。
 *
 * ## 它承担什么
 * 进入主机后，用户在容器 / 镜像 / 终端等页面操作时，仍然要能一眼看到
 * 「这台机器现在忙不忙」。原先这些信息在**侧栏左下角的主机卡**上，
 * 而侧栏可以折叠、可以收起成图标条，主机卡随之消失——
 * 于是「切到容器列表看一眼 CPU」这件事做不到了。
 *
 * 现在固定页脚承担这个任务：它恒在视口底部，与页面无关。
 * 侧栏左下角的主机卡随之移除（「概览」「状态」两个入口仍留在侧栏里）。
 *
 * ## 中间那组字段为什么以**视口**为基准居中
 * 用 `grid-cols-[1fr_auto_1fr]`（与顶栏同一手法），而不是「左块 flex-1 + 中块 justify-center」：
 * 后者的中块在**左右两块宽度不等**时并不落在视口中线上——
 * 而左边是 mock 标记、右边是更新时间与「查看趋势」，两边宽度天然不同，
 * 页脚因此会在「有 mock 标记 / 无 mock 标记」之间左右漂移。
 * 两侧各占 1fr，中列的宽度由它自己决定 ⇒ 中列永远落在视觉中线。
 *
 * ## 字段顺序（设计稿口径）
 * 连接方式图标 → 主机名 → Docker 版本 → CPU → 内存 → 1 分钟负载 → 磁盘使用率 → 网络下行 / 上行。
 *
 * ⚠️ **原页脚里的「运行数」与「核数」被移走了**：容器数归概览页的资源磁贴，
 * 核数与容量归主机信息卡。页脚只留**性能**，否则它会变成一锅端。
 *
 * ## 缺失值一律显示 `—`
 * 磁盘使用率与网络速率在**采集接入前**恒为 `—`（第二阶段补齐）。
 * 「—」在这里是「还没采到」，不是「确实是 0」——
 * 把不知道说成 0 是运维界面最常见也最有害的一种撒谎。
 */
const host = useHostStore()
const metrics = useHostMetricsStore()
const router = useRouter()
const { t } = useI18n()

/** mock 标记：口径与顶栏 `MockBadge` 完全一致（同一个判定函数 + 同样的 DEV 门控）。 */
const mockEnabled = import.meta.env.DEV && shouldUseMock()

/** 当前主机；全局作用域下为 null（页脚整段不渲染）。 */
const current = computed(() => host.currentHost)

/** 连接方式图标与文案（文案走 i18n key，utils 只给 key 不给成品）。 */
const connectionIcon = computed(() => CONNECTION_ICON[metrics.connection])
const connectionLabel = computed(() => t(CONNECTION_LABEL_KEY[metrics.connection]))

/**
 * 中间那组的字段。
 *
 * `title` 给「这个数字是什么 / 为什么没有」——悬停与聚焦都能读到。
 */
const fields = computed<{ key: string; label: string; value: string; title?: string }[]>(() => {
  const dockerVersion = current.value?.version?.version ?? null

  return [
    {
      key: 'docker',
      label: t('statusbar.docker'),
      value: dockerVersion ?? MISSING
    },
    {
      key: 'cpu',
      label: t('hostMetrics.cpu'),
      value: formatPercent(metrics.cpuPercent)
    },
    {
      key: 'memory',
      label: t('hostMetrics.memory'),
      value: formatPercent(metrics.memory?.percent ?? null)
    },
    {
      key: 'load',
      label: t('hostMetrics.load1'),
      value: metrics.load === null ? MISSING : metrics.load.load1.toFixed(2)
    },
    {
      key: 'disk',
      label: t('hostMetrics.disk'),
      value: MISSING,
      // 采集接入前恒为空：告诉用户「不是 0，是还没采」。
      title: t('hostMetrics.pendingHint')
    },
    {
      key: 'network',
      label: t('hostMetrics.network'),
      value: `↓ ${MISSING} ↑ ${MISSING}`,
      title: t('hostMetrics.pendingHint')
    }
  ]
})

/**
 * 右侧的状态文本与语义色。
 *
 * ⚠️ 状态文案收口在 `useHostMetricsStatus` 里：页脚、概览区、状态页
 * 说的是同一件事，三处各写一遍 switch 迟早会漂移。
 *
 * ⚠️ **必须解构成顶层 ref**：模板只对 setup 返回的**顶层** ref 自动解包，
 * `status.text` 里的 `text` 是对象里的属性，模板会把它当普通对象渲染成
 * `[object Object]`（而且 vue-tsc 对插值不报错，只有 `:description` 这类
 * 属性绑定才会报出来——这类坑只能靠解构根治）。
 */
const {
  text: statusText,
  tone: statusTone,
  absoluteTime: statusAbsoluteTime,
  title: statusTitle
} = useHostMetricsStatus()

/** 状态文本的语义色：异常态比正常态更显眼，正常态保持弱化。 */
const statusToneClass = computed(() => {
  switch (statusTone.value) {
    case 'down':
      return 'text-status-down'
    case 'warn':
      return 'text-status-warn'
    default:
      return 'text-content-faint'
  }
})

/** 进入该主机的趋势页。 */
function goTrends(): void {
  const id = current.value?.id
  if (!id) return

  router.push({ name: 'host-status', params: { hostId: id } })
}
</script>

<template>
  <!--
    ⚠️ **用 fixed 定位，不用 flex 兄弟节点**：根布局是 `min-h-screen flex flex-col`
    ——「至少一屏」而不是「恰好一屏」。内容比一屏长时，整条高度链变成内容高度，
    滚的是**文档**而不是内容区，底栏作为 flex 最后一个子元素会被推到屏幕之外
    （症状是「底栏根本没渲染」，而它其实在页面最下面 thousands 像素处）。
    改成 fixed 后它恒定贴在视口底部，与滚动无关。
    内容区因此需要 `lg:pb-[var(--statusbar-h)]` 让出这 32px，否则最后一行永远被压在底下。

    ⚠️ **全局页整段不渲染**：页脚随当前主机显示，返回全局页面时收起。
    高度令牌由 `AppLayout` 的 `.statusbar-hidden` 一并归零（见 main.css），
    否则主内容与侧栏会一直给一个不存在的页脚留白。
  -->
  <div
    v-if="current"
    class="fixed inset-x-0 bottom-0 z-30 hidden lg:grid h-[var(--statusbar-h)] grid-cols-[1fr_auto_1fr] items-center gap-3 px-4 border-t border-line-subtle bg-surface-card/95 backdrop-blur-sm text-[11px] text-content-faint select-none"
  >
    <!-- 左：mock 标记（占位但保留网格列，中列才落在视口中线上） -->
    <div class="flex min-w-0 items-center gap-1.5">
      <span
        v-if="mockEnabled"
        class="app-chip bg-amber-500/15 text-amber-600 dark:text-amber-400 ring-amber-500/40 font-semibold"
        role="status"
      >
        <span class="i-carbon-debug text-xs" aria-hidden="true" />
        {{ t('statusbar.mock') }}
      </span>
    </div>

    <!-- 中：性能读数整组（视口居中） -->
    <div class="flex min-w-0 items-center justify-center gap-2 overflow-hidden">
      <!-- 连接方式：图标 + 可读名称（悬停与读屏都能拿到具体方式） -->
      <span
        class="flex shrink-0 items-center gap-1"
        :title="connectionLabel"
        :aria-label="connectionLabel"
      >
        <span class="leading-none" :class="connectionIcon" aria-hidden="true" />
      </span>

      <!-- 主机名 -->
      <span class="shrink-0 font-medium text-content-muted app-truncate">
        {{ current.name }}
      </span>

      <!-- 其余字段 -->
      <template v-for="field in fields" :key="field.key">
        <span class="shrink-0 text-content-faint" aria-hidden="true">·</span>
        <span class="flex shrink-0 items-center gap-1" :title="field.title">
          <span class="text-content-faint">{{ field.label }}</span>
          <span class="app-tabular text-content-muted">{{ field.value }}</span>
        </span>
      </template>
    </div>

    <!-- 右：更新时间与趋势入口 -->
    <div class="flex min-w-0 items-center justify-end gap-2">
      <span class="truncate" :class="statusToneClass" :title="statusTitle">
        {{ statusText }}
      </span>

      <!--
        首次请求失败时给一个重试入口。
        ⚠️ 只在「失败」时出现：「更新中断」不该催着重试（重试也拿不到新数据，
        该做的是去查 Agent），而「正在读取」时更不该有。
      -->
      <button
        v-if="metrics.state === 'failed'"
        type="button"
        class="flex shrink-0 items-center gap-0.5 text-brand-600 dark:text-brand-400 hover:underline"
        @click="metrics.retry()"
      >
        <span class="i-carbon-renew" aria-hidden="true" />
        {{ t('hostMetrics.retry') }}
      </button>

      <!-- 窄桌面收起独立更新时间，详情在悬停提示里 -->
      <span class="hidden shrink-0 app-tabular text-content-faint xl:inline">
        {{ statusAbsoluteTime }}
      </span>

      <button
        type="button"
        class="flex shrink-0 items-center gap-0.5 text-brand-600 dark:text-brand-400 hover:underline"
        @click="goTrends"
      >
        {{ t('hostMetrics.trend') }}
        <span class="i-carbon-arrow-right text-xs" aria-hidden="true" />
      </button>
    </div>
  </div>
</template>
