<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/**
 * 主机离线横幅（主机状态页 / 主机面板页共用）。
 *
 * ## 为什么是横幅而不是整页替换
 * 主机离线时**页面上的内容仍然有意义**：那是「上次成功同步时它是什么样」，
 * 用户来这一页就是为了看那份快照。整页替换成一句话等于把要看的东西藏起来，
 * 而快照的**观测时刻**必须同时被看见（否则用户会把旧数据当成现在的）。
 *
 * ## 有快照 / 无快照
 * - **有观测时刻**：写清「这是 {time} 的最后已知状态」；
 * - **无观测时刻**（socket / tcp 主机没有这个字段）：明说「暂无可用快照」。
 *
 * 两种情况都给「重试连接」——离线是**可以恢复**的状态，出路必须是动作而不是一句道歉。
 */
defineProps<{
  /** 最后观测时刻（到分钟，如「14:36」）；不给 = 没有可用快照 */
  observedAt?: string
}>()

const emit = defineEmits<{ retry: [] }>()

const { t } = useI18n()
</script>

<template>
  <div
    class="rounded-lg border border-status-warn/40 bg-status-warn-soft/60 px-3 py-2.5"
    role="status"
  >
    <div class="flex items-start gap-2">
      <span class="i-carbon-cloud-offline mt-0.5 shrink-0 text-status-warn" aria-hidden="true" />
      <div class="min-w-0 flex-1">
        <p class="text-sm font-semibold text-status-warn">{{ t('mobile.common.state.offline') }}</p>
        <p class="mt-0.5 text-xs text-content-muted">
          {{
            observedAt
              ? t('mobile.common.state.offlineSnapshot', { time: observedAt })
              : t('mobile.common.state.offlineNoSnapshot')
          }}
        </p>
      </div>
    </div>

    <button
      type="button"
      class="mt-2 inline-flex min-h-11 w-full items-center justify-center gap-1.5 rounded-md border border-line-subtle px-3 text-xs text-content-body"
      @click="emit('retry')"
    >
      <span class="i-carbon-renew" aria-hidden="true" />
      {{ t('mobile.common.retryConnection') }}
    </button>
  </div>
</template>
