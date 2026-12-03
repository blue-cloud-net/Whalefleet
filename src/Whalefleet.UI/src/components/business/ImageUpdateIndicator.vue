<script setup lang="ts">
/**
 * 容器镜像更新状态标记（0.15.0）。
 *
 * ## 为什么是图标 + 悬浮说明，而不是一列文字
 * 旧版在容器列表里占了一整列 160px，内容是「状态文字 + 检查链接」。
 * 但这一列对绝大多数容器给出的答案都是同一句「已是最新」——
 * 一列重复的绿字占掉十分之一的表格宽度，却不提供任何信息。
 * 标记压成一个 16px 图标后，「哪几个不一样」扫一眼就知道。
 *
 * ## 悬浮说明必须写清「这是什么」
 * 五个图标里有三个是灰/绿/橙，**颜色本身不构成解释**。
 * 因此每个图标都带一句说明，说明里带上原因——
 * 「查不到」和「检查失败」的处置完全不同，不写原因用户只能猜。
 *
 * ## 位置：镜像名的**前面**
 * 判定对象是「这个容器用的镜像」，
 * 把标记放在镜像名旁边等于让答案与被问的对象挨在一起；
 * 单独一列则需要用户在两列之间来回对照。
 */
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { describeImageUpdateState, imageUpdateReasonKey, shortDigest } from '@/utils/image-update'
import { formatDateTime } from '@/utils/datetime'
import type { ContainerImageUpdateReason, ContainerImageUpdateState } from '@/types/api'

const props = withDefaults(
  defineProps<{
    /** 状态。缺省按「未检查」画。 */
    state?: ContainerImageUpdateState
    /** 查不到 / 出错的原因。 */
    reason?: ContainerImageUpdateReason | null
    /** 本地镜像摘要。 */
    localDigest?: string | null
    /** 仓库里的远端摘要。 */
    remoteDigest?: string | null
    /** 仓库里这个标签当前指向的版本的发布时间（UTC 字符串）。 */
    publishedAt?: string | null
    /** 带文字（抽屉表格与详情页用）；不只出一个图标。 */
    showLabel?: boolean
  }>(),
  {
    state: 'unchecked',
    reason: null,
    localDigest: null,
    remoteDigest: null,
    publishedAt: null,
    showLabel: false
  }
)

const { t } = useI18n()

const descriptor = computed(() => describeImageUpdateState(props.state))

/**
 * 语义色调 → 文字色类。
 *
 * ⚠️ 类名写在 **.vue** 里（UnoCSS 默认不扫 `.ts`），
 * 写在 `utils/image-update.ts` 里会静默失效——图标变成默认色且没有任何报错。
 */
const TONE_TEXT: Record<string, string> = {
  ok: 'text-status-ok',
  warn: 'text-status-warn',
  idle: 'text-status-idle',
  down: 'text-status-down'
}

const toneClass = computed(() => TONE_TEXT[descriptor.value.tone] ?? TONE_TEXT.idle)

const label = computed(() => t(descriptor.value.labelKey))

/** 说明文案。只有「查不到 / 出错」两档需要带原因。 */
const hint = computed(() => {
  if (!descriptor.value.withReason) return t(descriptor.value.hintKey)
  return t(descriptor.value.hintKey, { reason: t(imageUpdateReasonKey(props.reason)) })
})

/** 摘要对比：本地 → 远端。两个前缀不同就足以说明「不是同一个」。 */
const digestLine = computed(() => {
  const local = shortDigest(props.localDigest)
  const remote = shortDigest(props.remoteDigest)
  if (!local && !remote) return ''
  return `${local || '—'} → ${remote || '—'}`
})

const hasDigest = computed(() => Boolean(props.localDigest || props.remoteDigest))

/**
 * 发布时间。
 *
 * ⚠️ **空值就不显示这一行**：发布时间是附注，
 * 查不到时显示「发布时间：—」反而像是在说「它没有发布时间」。
 */
const publishedLine = computed(() => {
  if (!props.publishedAt) return ''
  const time = formatDateTime(props.publishedAt)
  if (!time) return ''
  return t('container.imageUpdate.publishedAt', { time })
})
</script>

<template>
  <el-tooltip placement="top" :show-after="TIP_DELAY_MS">
    <template #content>
      <div class="max-w-72 space-y-1">
        <div class="font-medium">{{ label }}</div>
        <div>{{ hint }}</div>
        <div v-if="publishedLine" class="text-xs opacity-80">{{ publishedLine }}</div>
        <div v-if="hasDigest" class="font-mono text-xs opacity-80">{{ digestLine }}</div>
      </div>
    </template>
    <!--
      ⚠️ 根节点必须是**单一元素**：EP 的 tooltip 用 `ElOnlyChild` 取插槽第一个节点
      并挂 forwardRef 指令，多根 fragment 会让提示绑不上触发器。
    -->
    <span class="inline-flex items-center gap-1.5 align-middle">
      <span :class="[descriptor.icon, toneClass, '!w-[1em] !h-[1em] text-sm leading-none']" />
      <StatusBadge v-if="showLabel" :tone="descriptor.tone">{{ label }}</StatusBadge>
    </span>
  </el-tooltip>
</template>
