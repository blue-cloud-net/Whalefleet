<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import ContainerRowActions from '@/components/business/ContainerRowActions.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import { describePorts } from '@/utils/container-status'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import type { ContainerHealthSummary, ContainerSummary } from '@/types/api'

/**
 * 手机端的**容器卡片**（0.20.0 移动端适配，任务 A4 / A5）。
 *
 * ## 结构（对着设计稿 02 组第 1 / 5 / 6 帧）
 *
 * ```
 * ┌────────────────────────────────────────┬──────┐
 * │ web-api                       运行中   │      │
 * │ 镜像  ghcr.io/acme/web-api:1.8.2       │  ⋯   │
 * │ 端口  8080→8080/tcp                    │      │
 * └────────────────────────────────────────┴──────┘
 * ```
 *
 * - **主体进详情**：整块卡片（除右侧菜单外）是一个按钮 → 概览详情页。
 * - **右侧只有一个 `⋯`**：行级动作收进这个带文字的菜单，
 *   卡片上不再平铺一排图标按钮（手机屏幕放不下，且平铺图标在触屏上难点）。
 * - **选择模式下**：`⋯` 隐藏，主体与复选框都变成「切换选中」。
 *
 * ## 为什么行高是**固定**的
 *
 * 「全部」模式（1000 行）用固定行高窗口排布，
 * 窗口按 `行号 × 行高` 算位置——卡片高度一旦会变，位置就整体偏移。
 * 因此卡片**只画三行**（名称 + 状态 / 镜像 / 端口）：
 * 退出码、运行时长这类补充信息会撑高卡片，不能放进来。
 *
 * ## 端口为什么只显示**已映射**的
 *
 * `describePorts()` 已经把未映射端口（`publicPort` 为 null）滤掉了：
 * 镜像 `EXPOSE` 出来的端口守护进程也会一并报回来，
 * 而没映射到宿主的端口从宿主机外根本连不上——列出来只会让人以为「这里还有个服务」。
 */
const props = defineProps<{
  row: ContainerSummary
  health?: ContainerHealthSummary
  imageUpdate?: boolean
  selecting?: boolean
  selected?: boolean
  busy?: boolean
}>()

const emit = defineEmits<{
  open: []
  toggle: []
  action: [key: ContainerRowActionKey]
}>()

const { t } = useI18n()

const ports = computed(() => describePorts(props.row.ports))

/** 端口文案（一行一个映射，用「·」隔开）。 */
const portText = computed(() => ports.value.map((port) => port.text).join(' · '))
</script>

<template>
  <article
    class="mobile-container-card app-card"
    :class="{ 'is-selected': selected }"
    :data-mobile-container-id="row.id"
  >
    <!--
      选择模式的复选框。
      ⚠️ 它与卡片主体是**兄弟节点**而不是嵌在按钮里：
      按钮里再套一个可点控件，点击会同时触发「切换选中」两次（一次来自复选框、一次冒泡到按钮）。
    -->
    <label v-if="selecting" class="min-h-11 min-w-11 grid place-items-center">
      <input
        type="checkbox"
        :aria-label="row.name"
        :checked="selected"
        @change="emit('toggle')"
      />
    </label>

    <!--
      卡片主体：**一个**按钮包住全部信息。
      ⚠️ 选择模式下它不再是「进详情」，而是「切换选中」——
      与复选框等价（设计稿第 6 帧：点卡片主体或复选框都切换选中）。
    -->
    <button
      type="button"
      class="min-w-0 flex-1 grid self-stretch content-center gap-1 text-left"
      :aria-pressed="selecting ? !!selected : undefined"
      @click="selecting ? emit('toggle') : emit('open')"
    >
      <span class="flex min-w-0 items-center gap-2">
        <strong class="min-w-0 truncate flex-1" :title="row.name">{{ row.name }}</strong>
        <ContainerStatusBadge :status="row.state" :health="health?.healthStatus" :dot="false" />
      </span>

      <span class="flex min-w-0 items-baseline gap-1.5">
        <span class="shrink-0 text-xs text-content-faint">{{ t('container.col.image') }}</span>
        <span class="min-w-0 truncate text-sm text-content-muted" :title="row.image">{{ row.image }}</span>
        <span v-if="imageUpdate" class="shrink-0 text-xs text-status-warn">
          {{ t('container.imageUpdate.available') }}
        </span>
      </span>

      <!-- ⚠️ **没有已映射端口时这一行整个不画**：留一行「端口 —」只是噪声。 -->
      <span v-if="portText" class="flex min-w-0 items-baseline gap-1.5">
        <span class="shrink-0 text-xs text-content-faint">{{ t('container.col.ports') }}</span>
        <span class="min-w-0 truncate font-mono text-xs text-content-muted" :title="portText">{{ portText }}</span>
      </span>
    </button>

    <!--
      行级 `⋯`：**选择模式下不画**。
      理由：选择模式里卡片主体的点击语义已经变成「切换选中」，
      再留一个菜单入口会让人以为点它也是切换选中。
    -->
    <ContainerRowActions
      v-if="!selecting"
      mobile
      :row="row"
      :busy="busy"
      @action="emit('action', $event)"
    />
  </article>
</template>

<style scoped>
.mobile-container-card {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
  min-height: 88px;
  padding: .625rem;
}

.mobile-container-card.is-selected {
  border-color: rgb(var(--brand-500));
  background: var(--surface-card-hover);
}
</style>
