<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { composeStatusKey, composeTone } from '@/utils/compose-display'
import type { ComposeProjectSummary } from '@/types/api'

/**
 * 手机端的**编排项目卡片**（0.20.0 移动端适配，任务 S8）。
 *
 * ## 结构
 *
 * ```
 * +------------------------------------------+------+
 * | shop                       [running]     |      |
 * | services 3  containers 2 / 3  networks 1 |  ... |
 * +------------------------------------------+------+
 * ```
 *
 * - **卡片主体进详情**，右侧**只有一个** `...`：更新 / 停止 / 删除都收进去。
 *   一张卡上只允许有一个行级入口——否则用户点一下到底进详情还是弹菜单，全靠猜。
 * - **状态徽标在标题行右侧**：状态说的是「这条记录现在怎么样」，
 *   而服务数 / 容器数说的是「这条记录是什么」，两者不该挤在同一行里比邻。
 * - **「外部项目」必须显式标出来**：它意味着「这个项目不是本平台部署的，
 *   没有 YAML，不能更新」。不标的话用户点「更新」必然失败。
 * - **不显示更新时间**：卡片上已经有四样摘要，再加一列时间会把它撑成一张表；
 *   时间在详情页里有完整的。
 */
defineProps<{
  /** 列表项（`GET /composes/list` 的投影） */
  row: ComposeProjectSummary
  /** 行级动作（进卡片右侧唯一的 `...`） */
  actions: MobileResourceAction[]
}>()

const emit = defineEmits<{ activate: [] }>()

const { t } = useI18n()
</script>

<template>
  <MobileResourceCard :title="row.name" :actions="actions" @activate="emit('activate')">
    <!--
      徽标位：状态 + 「外部项目」。
      ⚠️ 「外部项目」放这里而不是摘要行：它是**这条记录能不能被本平台改动**的
      事实位，必须和状态一起在标题附近才读得出来；混进摘要行会被当成第四项计数。
    -->
    <template #badge>
      <StatusBadge :tone="composeTone(row.status)">{{ t(composeStatusKey(row.status)) }}</StatusBadge>
      <el-tag v-if="!row.managed" size="small" type="info">
        {{ t('compose.managed.external') }}
      </el-tag>
    </template>

    <!--
      键值对：服务 / 容器 / 网络 / 数据卷。
      ⚠️ 键固定不压缩，值才允许省略——键被压缩会让「服务 3」读成「务 3」。
    -->
    <span class="mobile-compose-field">
      <span class="mobile-compose-key">{{ t('compose.column.services') }}</span>
      <span class="mobile-compose-value">{{ row.serviceCount }}</span>
    </span>
    <span class="mobile-compose-field">
      <span class="mobile-compose-key">{{ t('compose.column.containers') }}</span>
      <span class="mobile-compose-value">{{ row.runningCount }} / {{ row.containerCount }}</span>
    </span>
    <span class="mobile-compose-field">
      <span class="mobile-compose-key">{{ t('compose.column.networks') }}</span>
      <span class="mobile-compose-value">{{ row.networkCount }}</span>
    </span>
    <span class="mobile-compose-field">
      <span class="mobile-compose-key">{{ t('compose.column.volumes') }}</span>
      <span class="mobile-compose-value">{{ row.volumeCount }}</span>
    </span>
  </MobileResourceCard>
</template>

<style scoped>
/*
  摘要项由调用方经插槽传入 ⇒ 带着**本组件**的作用域标记，
  `MobileResourceCard` 的 scoped 样式够不着，只能在这里约束。
*/
.mobile-compose-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.mobile-compose-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.mobile-compose-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
