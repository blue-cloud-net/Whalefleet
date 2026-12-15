<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'

/**
 * 手机端的**「配置帮助」出口**（0.20.0 移动端适配 · 批次 C2）。
 *
 * ## 它补的是哪个洞
 *
 * 桌面端每一项读数为「—」时，页脚浮层里会给出**原因**与**「打开配置帮助 ↗」**。
 * 手机端没有页脚 ⇒ 原来既没有原因，也没有出口——
 * 用户只看到一个破折号，不知道该等、该找 Agent、还是该改配置。
 *
 * ## 为什么只在状态不正常时出现
 *
 * 与桌面 `AppStatusBar.vue` 的 `needsHelp()` **同一口径**：
 * 一切正常时不显示（帮助页是「出问题时的出口」，
 * 一直挂着一个链接会让人以为「每次都要配置点什么」）。
 *
 * ⚠️ **`loading` 不算「不正常」**：还在读的时候该等，不是该配置。
 *
 * ## 为什么跳「缺值原因对照」这一节
 *
 * 状态文案已经说清了「为什么没有」（需要 Agent / 暂未收到采样 / 更新失败…），
 * 链接要回答的是**接下来怎么办**——而那正是「缺值原因对照」表里的内容。
 */
const metrics = useHostMetricsStore()
const { t } = useI18n()

/** 状态不正常 ⇒ 需要一个「怎么办」的出口。 */
const needsHelp = computed(() => metrics.state !== 'ok' && metrics.state !== 'loading')
</script>

<template>
  <!--
    ⚠️ **站内跳转**（`RouterLink`），不是 `target="_blank"`：
    桌面端开新标签页是为了「留着页脚继续看」，手机上没有页脚，
    而新标签页在手机上是个用户不知道怎么处理的东西。
  -->
  <RouterLink
    v-if="needsHelp"
    :to="{ name: 'host-metrics-help', hash: '#reasons' }"
    class="inline-flex min-h-11 min-w-11 items-center gap-1 text-xs text-brand-600 dark:text-brand-400"
  >
    {{ t('hostMetrics.help.open') }}
    <span class="i-carbon-launch text-xs" aria-hidden="true" />
  </RouterLink>
</template>
