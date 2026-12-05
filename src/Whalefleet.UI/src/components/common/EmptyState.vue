<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * 空状态：这一块区域确实没有内容。
 *
 * 与另外两种「非正常态」的区别很重要，不要混用：
 *  - 空态（本组件）：接口通了、数据为空 → 该引导用户去创建 / 清除筛选
 *  - 预告（`PlaceholderSection`）：功能还没做 → 该说明排期
 *  - 加载中：**不用本组件**，按约定用 `el-skeleton`（骨架形状与真实布局一致，不出文案）
 *
 * `tone` 用于区分「空的正常原因」（neutral）与「出问题了」（error）：
 * 「没查到数据」和「请求失败」如果都画成灰色卡片，用户会以为是自己操作的问题。
 *
 * ## ⚠️ `title` 必须真的渲染成标题
 *
 * 之前 `title` **不是** prop：`:title="…"` 落到了根 `div` 的 HTML `title` 属性上，
 * 于是文案只在鼠标悬停时以原生气泡出现，页面上**一个字都看不见**——
 * 而「没有容器」这类信息恰恰是用户最需要看到的。
 * 现在它是真正的 prop，并渲染成标题元素。
 */
const props = withDefaults(
  defineProps<{
    /** 标题（渲染为标题元素；不给则只显示说明） */
    title?: string
    icon?: string
    description?: string
    /** 紧凑模式：用于卡片内的小空态 */
    compact?: boolean
    tone?: 'neutral' | 'warning' | 'error'
  }>(),
  { compact: false, tone: 'neutral' }
)

const TONE_RING: Record<string, string> = {
  neutral: 'ring-line-subtle text-content-faint',
  warning: 'ring-amber-500/25 text-amber-500',
  error: 'ring-status-down/25 text-status-down'
}

const TONE_TEXT: Record<string, string> = {
  neutral: 'text-content-muted',
  warning: 'text-amber-500',
  error: 'text-status-down'
}

/** 标题的配色：中性态用强色，异常态跟着色调走。 */
const TONE_TITLE: Record<string, string> = {
  neutral: 'text-content-strong',
  warning: 'text-amber-500',
  error: 'text-status-down'
}

/**
 * 要不要显示说明段落。
 *
 * ⚠️ 有标题时**不再**补一句「暂无数据」——两句话说同一件事，
 * 只会让人以为多了一条信息。
 */
const showDescription = computed(() => !!props.description || !props.title)

const { t } = useI18n()
</script>

<template>
  <div
    class="flex flex-col items-center justify-center text-center"
    :class="compact ? 'py-8' : 'py-16'"
  >
    <!--
      图标底盘：一圈细环而非大面积模糊光晕。
      模糊光晕（blur-sm + brand-500）在浅色背景上会糊成一团脏色，
      而且它在暗色下几乎不可见，等于白付了一次渲染开销。
    -->
    <span
      class="inline-grid place-items-center w-14 h-14 rounded-full ring-1 text-3xl"
      :class="TONE_RING[tone]"
      aria-hidden="true"
    >
      <span :class="icon ?? 'i-carbon-document'" />
    </span>

    <h3
      v-if="title"
      class="mt-4 text-sm leading-relaxed font-semibold"
      :class="TONE_TITLE[tone]"
    >
      {{ title }}
    </h3>

    <p
      v-if="showDescription"
      class="text-sm max-w-sm leading-relaxed"
      :class="[
        TONE_TEXT[tone],
        title ? 'mt-1.5' : 'mt-4',
        { 'font-medium': !compact && !title }
      ]"
    >
      {{ description ?? t('common.empty') }}
    </p>

    <div v-if="$slots.default" class="mt-5">
      <slot />
    </div>
  </div>
</template>
