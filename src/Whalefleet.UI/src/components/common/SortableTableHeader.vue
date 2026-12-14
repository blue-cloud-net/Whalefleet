<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { UsageSortColumn, UsageSortState } from '@/utils/container-usage'

/**
 * 可排序的表头（**自绘**，不用 EP 的 `sortable="custom"`）。
 *
 * ## 为什么自己画箭头
 * EP 内建排序是三态循环：**升序 → 降序 → 无排序**。
 * 而这一页要的是 **升序 → 降序 → 恢复默认**，而「恢复默认」在本页
 * 指的是「**CPU 降序**」——它**不是**「无排序」。
 * <br/>
 * 用 EP 的第三态，用户点三次回到的顺序不是他预期的那个，
 * 而且表头箭头（EP 自己画的）与实际顺序**对不上**：
 * 箭头说「未排序」，实际却按 CPU 降序排着。
 * <br/>
 * 自绘还带来一个好处：三态可以**长得不一样**——
 * ↑（升序）/ ↓（降序）/ ⇅（默认）。若默认态与降序态同形，
 * 用户在 CPU 列上点第三次时看不出到底变了没有。
 *
 * ## 为什么用 `<button>` 而不是 `<span>`
 * 表头要能**键盘操作**（Tab 聚焦 + 回车触发），
 * 而 `<span onClick>` 做不到——读屏用户会拿到一个「没有名字的可点击文本」。
 */
const props = defineProps<{
  /** 列名（已翻译）。 */
  label: string
  /** 本列对应的排序键。 */
  column: UsageSortColumn
  /** 当前排序状态。 */
  sort: UsageSortState
}>()

const emit = defineEmits<{ sort: [column: UsageSortColumn] }>()

const { t } = useI18n()

/** 本列是否是当前排序列。 */
const active = computed(() => props.sort.column === props.column)

/**
 * 箭头：↑ 升序 / ↓ 降序 / ⇅ 默认。
 *
 * ⚠️ **非当前列不画箭头**：一排表头都带箭头会让人以为每列都排着。
 */
const arrow = computed(() => {
  if (!active.value) return ''

  if (props.sort.direction === 'asc') return '↑'
  if (props.sort.direction === 'desc') return '↓'

  return '⇅'
})

/**
 * 当前状态文案（tooltip 与无障碍名称共用）。
 *
 * ⚠️ **未排序的列也要有名字**：只说「容器名」的话，
 * 读屏用户不知道点下去会发生什么。
 */
const stateText = computed(() => {
  if (!active.value) return t('status.usage.sortHint')
  if (props.sort.direction === 'asc') return t('status.usage.sortAsc')
  if (props.sort.direction === 'desc') return t('status.usage.sortDesc')

  return t('status.usage.sortDefault')
})
</script>

<template>
  <el-tooltip :content="stateText" placement="top" :show-after="300">
    <button
      type="button"
      class="inline-flex cursor-pointer items-center gap-1 border-0 bg-transparent p-0 text-xs font-medium text-content-strong transition-colors duration-200 hover:text-brand-600"
      :aria-label="`${label}：${stateText}`"
      @click="emit('sort', column)"
    >
      <span>{{ label }}</span>
      <span v-if="arrow" class="text-[0.9em] leading-none" aria-hidden="true">{{ arrow }}</span>
    </button>
  </el-tooltip>
</template>
