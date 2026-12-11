<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * 图标式视图切换（两枚常驻图标）。
 *
 * ## 与 `ViewModeSwitch` 的区别
 * 那个是**图标 + 文字**的分段控件，用在容器列表的「列表 / 按项目分组」上——
 * 那两个模式名不短（「按项目分组」），纯图标读不出来。
 * <br/>
 * 这里的两个模式是「表格 / 图表」，字面意思与图标一一对应
 * （表格图标就是一张表，图表图标就是一根柱子），因此按设计稿用**纯图标**。
 *
 * ## 为什么仍然是 `role="radiogroup"` / `role="radio"`
 * 两个视图**互斥**，不是两个独立按钮。读屏要念出「已选中」，
 * 而不是让用户以为可以同时开着表格和图表。
 *
 * ## 为什么每个图标都带 tooltip 与 `aria-label`
 * 纯图标按钮没有可见文字 ⇒ 没有 `aria-label` 就**没有无障碍名称**，
 * tooltip 也得单独给（它同时是 `aria-label` 的来源）。
 */
export interface IconViewOption {
  /** 模式值。 */
  value: string
  /** Carbon 图标类名。 */
  icon: string
  /** 模式名（tooltip 与无障碍名称）。 */
  label: string
}

defineOptions({ name: 'IconViewSwitch' })

const props = defineProps<{
  /** 可选模式。 */
  options: IconViewOption[]
}>()

const model = defineModel<string>({ required: true })

const { t } = useI18n()

/** 视图切换的分组标签（读屏读出「视图切换」）。 */
const groupLabel = computed(() => t('status.usage.viewSwitch'))
</script>

<template>
  <div
    class="inline-flex items-center gap-0.5 rounded-md bg-surface-sunken p-0.5 ring-1 ring-inset ring-line-subtle"
    role="radiogroup"
    :aria-label="groupLabel"
  >
    <el-tooltip
      v-for="option in props.options"
      :key="option.value"
      :content="option.label"
      placement="top"
      :show-after="300"
    >
      <button
        type="button"
        role="radio"
        :aria-checked="model === option.value"
        :aria-label="option.label"
        class="inline-flex h-7 w-7 items-center justify-center rounded text-sm transition-colors duration-200"
        :class="
          model === option.value
            ? 'bg-surface-card text-content-strong shadow-xs ring-1 ring-inset ring-line-subtle'
            : 'text-content-muted hover:text-content-strong'
        "
        @click="model = option.value"
      >
        <span :class="option.icon" aria-hidden="true" />
      </button>
    </el-tooltip>
  </div>
</template>
