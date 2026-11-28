<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { ContainerViewMode } from '@/utils/container-grouping'

/**
 * 视图切换（分段控件）：`list` / `group`。
 *
 * ## 为什么是分段控件而不是下拉
 *
 * 两个选项都要**常驻可见**：
 * 下拉框会把「还有分组视图」藏起来，而分组视图恰恰是这一页新增的能力——
 * 藏起来的能力等于没有。分段控件一次把两个选项摆出来，
 * 「我现在在看哪种视图」也一眼可见。
 *
 * ## 为什么图标 + 文字
 *
 * 纯图标需要逐个悬停才知道是哪种视图（「这两个小方块是什么」）；
 * 纯文字没有图标紧凑。两样都给，是这里唯一没有取舍的写法。
 *
 * ## 文案 key 为什么是 `container.*` 而不是 `common.*`
 *
 * 这两个模式是**容器列表**的概念（按 Compose 项目分组），
 * 不是全站通用的「视图」概念。放进 `common` 只会让人以为别处也能用，
 * 而别处根本没有「按项目分组」这回事。
 */
const model = defineModel<ContainerViewMode>({ required: true })

const { t } = useI18n()

/** 两个模式：图标 + 文案 key（文案在模板里 `t()`，组件不硬编码任何语言）。 */
const OPTIONS: { value: ContainerViewMode; icon: string; labelKey: string }[] = [
  { value: 'list', icon: 'i-carbon-list', labelKey: 'container.view.list' },
  { value: 'group', icon: 'i-carbon-tree-view', labelKey: 'container.view.group' }
]
</script>

<template>
  <!--
    `role="radiogroup"` + 每段 `role="radio"`：这是互斥单选，不是两个独立按钮。
    读屏会因此念出「已选中」，而不是两个并列的按钮。
  -->
  <div
    class="inline-flex items-center gap-0.5 rounded-md bg-surface-sunken p-0.5 ring-1 ring-inset ring-line-subtle"
    role="radiogroup"
  >
    <button
      v-for="option in OPTIONS"
      :key="option.value"
      type="button"
      role="radio"
      :aria-checked="model === option.value"
      class="inline-flex items-center gap-1.5 rounded px-2 py-1 text-xs transition-colors duration-200"
      :class="
        model === option.value
          ? 'bg-surface-card text-content-strong shadow-xs ring-1 ring-inset ring-line-subtle'
          : 'text-content-muted hover:text-content-strong'
      "
      @click="model = option.value"
    >
      <span :class="option.icon" aria-hidden="true" />
      <span>{{ t(option.labelKey) }}</span>
    </button>
  </div>
</template>
