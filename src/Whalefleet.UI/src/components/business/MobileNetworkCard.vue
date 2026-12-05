<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { isBuiltInNetwork } from '@/utils/resource-display'
import type { NetworkSummary } from '@/types/api'

/**
 * 手机端的**网络卡片**（0.20.0 移动端适配，任务 S7）。
 *
 * ## 结构（对着设计稿 07 组第 1 / 2 帧）
 *
 * ```
 * ┌────────────────────────────────────────┬──────┐
 * │ bridge                        [内置]   │      │
 * │ 驱动 bridge   范围 local                │  ⋯   │
 * └────────────────────────────────────────┴──────┘
 * ```
 *
 * - **卡片主体进详情**，右侧**只有一个** `⋯`：行级动作（查看详情 / 删除网络）都收进去。
 *   一张卡上只允许有一个行级入口——否则用户点一下到底进详情还是弹菜单，全靠猜。
 * - **「内置」徽标**必须在列表上就看得见：内置网络（`bridge` / `host` / `none`）受保护、
 *   根本删不掉。用户先点删除、再吃一个 1404，是界面没把话说清楚。
 * - **不显示「容器数」**：Docker 的列表接口不返回 `Containers`（只有详情接口返回），
 *   列表里写一个恒为 0 的「容器数」会被读成「这个网络没在用」——
 *   权威的接入情况在详情抽屉里（那里才有 `containers`）。
 * - **不显示子网**：设计稿只给「驱动 / 范围」；子网还可能是空数组（自定义驱动），
 *   摆在卡片上多半是一个「—」。
 */
const props = defineProps<{
  /** 列表项（`GET /networks` 的投影，**没有** `containers`） */
  row: NetworkSummary
  /** 行级动作（进卡片右侧唯一的 `⋯`） */
  actions: MobileResourceAction[]
}>()

const emit = defineEmits<{ activate: [] }>()

const { t } = useI18n()

/** 内置网络（`bridge` / `host` / `none`）——受保护，删不掉。 */
const builtIn = computed(() => isBuiltInNetwork(props.row))
</script>

<template>
  <MobileResourceCard :title="row.name" :actions="actions" @activate="emit('activate')">
    <!--
      「内置」徽标：内置网络没有删除入口，这个信息要**先于**用户去点删除就出现。
    -->
    <StatusBadge v-if="builtIn" tone="idle">{{ t('network.tag.builtIn') }}</StatusBadge>

    <!--
      键值对：驱动 / 范围。
      ⚠️ 键固定不压缩，值才允许省略——键被压缩会让「驱动 bridge」读成「动 bridge」。
    -->
    <span class="mobile-network-field">
      <span class="mobile-network-key">{{ t('network.col.driver') }}</span>
      <span class="mobile-network-value">{{ row.driver }}</span>
    </span>
    <span class="mobile-network-field">
      <span class="mobile-network-key">{{ t('network.detail.scope') }}</span>
      <span class="mobile-network-value">{{ row.scope }}</span>
    </span>
  </MobileResourceCard>
</template>

<style scoped>
/*
  摘要项由调用方经插槽传入 ⇒ 带着**本组件**的作用域标记，
  `MobileResourceCard` 的 scoped 样式够不着，只能在这里约束。
*/
.mobile-network-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.mobile-network-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.mobile-network-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
