<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import IconViewSwitch from '@/components/common/IconViewSwitch.vue'
import { formatDateTime } from '@/utils/datetime'
import {
  USAGE_REFRESH_OPTIONS,
  type UsageRefreshSetting
} from '@/utils/container-usage'

/**
 * 容器占用页的**专有头部**（两行）。
 *
 * ## 为什么不用通用 `SectionCard` 的头
 * `SectionCard` 的头是「标题 + 右侧操作区」，一行。
 * 而这一页真正该一眼看到的是**三个读数**（运行中 / 已采样 / 覆盖率）——
 * 它们是状态，不是控件，塞进「操作区」会挤成一排图标与下拉。
 * <br/>
 * ⇒ 这一页自己渲染卡片头，`SectionCard` 保持通用、其它页面不受影响。
 *
 * ## 为什么改成两行
 * 原来是一行：标题 + 两个筛选框 + 刷新档位 + 刷新按钮 + 视图切换。
 * 挤的结果是：
 * - 「刷新频率」四个字被 flex 压成**竖排单字**（刷 / 新 / 频 / 率）——
 *   这不是字体问题，是标签没有 `shrink-0`；
 * - 两个筛选框被挤得**上下叠了两行**，头部高度撑到 ~200px。
 * <br/>
 * 两行之后：行 1 是「这是什么 + 现在什么状态」，行 2 是「我要找什么 + 我要刷新」。
 *
 * ## 读数为什么从正文升格成芯片
 * 「匹配 37 个容器，其中 3 个已纳入采样」原来藏在正文里的灰色小字里，
 * 而**覆盖率不足必须如实标注**——它是这一页最容易骗人的地方
 * （把「采样了 3 个」显示成「全机 3 个」＝ 界面在撒谎）。
 * 升格成芯片并带告警态之后，它才真的「一眼可见」。
 */
const props = defineProps<{
  /** 标题。 */
  title: string
  /** 一行说明。 */
  description: string
  /** 可见的运行中容器总数（筛选前）。 */
  runningCount: number
  /** 匹配当前筛选的运行中容器数。 */
  matchedCount: number
  /** 已纳入采样的容器数。 */
  sampledCount: number
  /** 覆盖率（0–100）；`null` 表示没有可比较的对象。 */
  coverage: number | null
  /** 最近一次成功更新的时刻（ISO 8601）。 */
  lastUpdatedAt: string | null
  /** 自动刷新是否已暂停。 */
  paused: boolean
  /** 是否正在取数。 */
  loading: boolean
  /** 已勾选的容器数。 */
  selectedCount: number
  /** 视图模式：表格 / 图表。 */
  viewMode: 'table' | 'chart'
  /** 关键字筛选。 */
  keyword: string
  /** Docker 标签筛选。 */
  labelKeyword: string
  /** 刷新档位；`null` 表示暂停。 */
  refreshSetting: UsageRefreshSetting
}>()

const emit = defineEmits<{
  'update:keyword': [value: string]
  'update:labelKeyword': [value: string]
  search: []
  'label-search': []
  refresh: []
  'refresh-change': [value: UsageRefreshSetting]
  'view-change': [value: 'table' | 'chart']
}>()

const { t } = useI18n()

/** 口径说明（长口径从正文挪进悬浮层）。 */
const caliberHint = computed(() => t('status.usage.caliberHint'))

/** 口径说明的无障碍名称。 */
const caliberTitle = computed(() => t('status.usage.caliberTitle'))

/** 覆盖率芯片的样式：不足 100% 时告警。 */
const coverageClass = computed(() => {
  const value = props.coverage
  if (value === null) return 'bg-surface-sunken text-content-muted ring-line-subtle'
  if (value < 100) return 'bg-status-warn/10 text-status-warn ring-status-warn/40'

  return 'bg-status-ok/10 text-status-ok ring-status-ok/40'
})

/** 覆盖率文本。 */
const coverageText = computed(() =>
  props.coverage === null ? '—' : `${props.coverage}%`
)

/**
 * 轮询指示点。
 *
 * ⚠️ **呼吸动画只在自动刷新时播**：暂停时它是一个灰点，
 * 说「这里没有在动」；自动刷新时它一呼一吸，说「这里在持续更新」。
 */
const dotClass = computed(() =>
  props.paused ? 'bg-content-faint' : 'wf-usage-dot--live bg-status-ok'
)

/** 更新状态文本。 */
const statusText = computed(() => {
  if (props.paused) return t('status.usage.pausedState')
  if (!props.lastUpdatedAt) return ''

  return t('status.usage.lastUpdated', { time: formatDateTime(props.lastUpdatedAt) })
})

/** 视图切换的两枚图标。 */
const viewOptions = computed(() => [
  { value: 'table', icon: 'i-carbon-table', label: t('status.usage.viewTable') },
  { value: 'chart', icon: 'i-carbon-chart-line', label: t('status.usage.viewChart') }
])

/** 视图切换的双向绑定。 */
const viewModeModel = computed({
  get: () => props.viewMode,
  set: (value: string) => emit('view-change', value === 'chart' ? 'chart' : 'table')
})

/**
 * 关键字输入。
 *
 * @param value 输入值。
 */
function onKeywordInput(value: string): void {
  emit('update:keyword', value)
}

/**
 * 标签输入。
 *
 * @param value 输入值。
 */
function onLabelInput(value: string): void {
  emit('update:labelKeyword', value)
}

/**
 * 刷新档位变化。
 *
 * @param value 档位（秒）；空串表示暂停。
 */
function onRefreshChange(value: unknown): void {
  if (value === '' || value === null || value === undefined) {
    emit('refresh-change', null)

    return
  }

  emit('refresh-change', Number(value) as (typeof USAGE_REFRESH_OPTIONS)[number])
}
</script>

<template>
  <header class="border-b border-line-subtle">
    <!-- ================= 行 1：这是什么 + 现在什么状态 ================= -->
    <div
      class="flex flex-wrap items-start justify-between gap-x-4 gap-y-2 px-4 pt-3 pb-2.5 sm:px-5"
    >
      <div class="flex min-w-0 items-start gap-2.5">
        <span
          class="flex h-8 w-8 shrink-0 items-center justify-center rounded-lg bg-brand-50 text-brand-600 dark:bg-brand-500/15 dark:text-brand-400"
        >
          <span class="i-carbon-meter text-base" aria-hidden="true" />
        </span>

        <div class="min-w-0">
          <div class="flex items-center gap-1.5">
            <h2 class="truncate text-sm font-semibold text-content-strong">{{ title }}</h2>
            <!--
              口径提示：长口径（CPU 单核 100%、内存未设上限、首帧缺样…）
              从正文挪进这里，正文只留一句话的说明。
            -->
            <el-tooltip :content="caliberHint" placement="top" :show-after="200">
              <button
                type="button"
                class="shrink-0 rounded p-0.5 text-content-muted transition-colors duration-200 hover:text-content-strong"
                :aria-label="caliberTitle"
              >
                <span class="i-carbon-information text-sm" aria-hidden="true" />
              </button>
            </el-tooltip>
          </div>
          <p class="mt-0.5 text-xs text-content-muted">{{ description }}</p>
        </div>
      </div>

      <div class="flex shrink-0 flex-wrap items-center gap-2">
        <!-- 三个读数芯片：运行中 / 已采样 / 覆盖率 -->
        <span class="app-chip bg-surface-sunken text-content-muted ring-line-subtle">
          {{ t('status.usage.chip.running') }}
          <b class="app-tabular font-semibold text-content-strong">{{ runningCount }}</b>
        </span>
        <span class="app-chip bg-surface-sunken text-content-muted ring-line-subtle">
          {{ t('status.usage.chip.sampled') }}
          <b class="app-tabular font-semibold text-content-strong">{{ sampledCount }}</b>
        </span>
        <span class="app-chip" :class="coverageClass">
          {{ t('status.usage.chip.coverage') }}
          <b class="app-tabular font-semibold">{{ coverageText }}</b>
        </span>

        <!-- 更新状态：呼吸点 + 时刻；暂停时点变灰、字样变「已暂停」 -->
        <span class="flex items-center gap-1.5 text-xs text-content-faint">
          <span class="h-1.5 w-1.5 rounded-full" :class="dotClass" aria-hidden="true" />
          {{ statusText }}
        </span>

        <IconViewSwitch v-model="viewModeModel" :options="viewOptions" />
      </div>
    </div>

    <!-- ================= 行 2：我要找什么 + 我要刷新 ================= -->
    <div
      class="flex flex-wrap items-center justify-between gap-x-4 gap-y-2 border-t border-line-subtle px-4 py-2.5 sm:px-5"
    >
      <div class="flex min-w-0 flex-wrap items-center gap-2">
        <!--
          「已选 N 项」在最左，且占**恒定宽度**槽位：
          它是状态读数，不是控件；宽度会变的话，勾一下整行控件就跟着平移
          （实测过：整排按钮左移 130 多像素，像界面抖了一下）。
        -->
        <span class="min-w-[4rem] shrink-0 text-xs font-medium text-content-strong">
          {{ selectedCount > 0 ? t('common.selected', { count: selectedCount }) : '' }}
        </span>

        <el-input
          :model-value="keyword"
          size="small"
          class="!w-56 shrink-0"
          clearable
          :placeholder="t('status.usage.searchPlaceholder')"
          @update:model-value="onKeywordInput"
          @keyup.enter="emit('search')"
        >
          <template #prefix>
            <span class="i-carbon-search" aria-hidden="true" />
          </template>
        </el-input>

        <el-input
          :model-value="labelKeyword"
          size="small"
          class="!w-48 shrink-0"
          clearable
          :placeholder="t('status.usage.labelPlaceholder')"
          @update:model-value="onLabelInput"
          @keyup.enter="emit('label-search')"
        >
          <template #prefix>
            <span class="i-carbon-tag" aria-hidden="true" />
          </template>
        </el-input>
      </div>

      <div class="flex items-center gap-2">
        <!--
          ⚠️ **删掉了「刷新频率」这个文字标签**。
          它原来被 flex 压成了竖排单字（刷 / 新 / 频 / 率）。
          现在改成「图标 + tooltip」：图标承担语义，tooltip 说明是什么。
        -->
        <el-tooltip :content="t('status.usage.refreshInterval')" placement="top" :show-after="200">
          <span class="i-carbon-time shrink-0 text-sm text-content-muted" aria-hidden="true" />
        </el-tooltip>

        <el-select
          :model-value="refreshSetting ?? ''"
          size="small"
          class="!w-24 shrink-0"
          @change="onRefreshChange"
        >
          <el-option
            v-for="option in USAGE_REFRESH_OPTIONS"
            :key="option"
            :value="option"
            :label="t('status.usage.refreshSeconds', { seconds: option })"
          />
          <!--
            ⚠️ **暂停用空串，不用 `null`**：`el-option` 不接受 `null` 作为 `:value`
            （控制台会刷类型检查失败）。提交时再把空串换回 `null`。
          -->
          <el-option value="" :label="t('status.usage.paused')" />
        </el-select>

        <!--
          ⚠️ 图标放在 `#icon` 插槽里（不是默认插槽）：EP 在 `loading` 时会用转圈图标
          **替换** `icon` 插槽的内容，两个都渲染就成了「转圈 + 图标」。
        -->
        <el-button size="small" :loading="loading" @click="emit('refresh')">
          <template #icon>
            <span class="i-carbon-renew" aria-hidden="true" />
          </template>
          {{ t('status.usage.refresh') }}
        </el-button>
      </div>
    </div>
  </header>
</template>

<style scoped>
/**
 * 轮询指示点的呼吸动画。
 *
 * ⚠️ **暂停时不播**：灰点 + 「已暂停」已经说清了状态，
 * 再加一个动效反而像「还在动」。
 */
@keyframes wf-usage-dot-breathe {
  0%,
  100% {
    opacity: 1;
    transform: scale(1);
  }
  50% {
    opacity: 0.4;
    transform: scale(0.75);
  }
}

.wf-usage-dot--live {
  animation: wf-usage-dot-breathe 2s ease-in-out infinite;
}

@media (prefers-reduced-motion: reduce) {
  .wf-usage-dot--live {
    animation: none;
  }
}
</style>
