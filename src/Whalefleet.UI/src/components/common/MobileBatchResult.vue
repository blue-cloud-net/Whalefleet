<script lang="ts">
/**
 * 批量操作的**逐项结果**（0.20.0 移动端适配，任务 S12）。
 *
 * ## 为什么不能只给一条 toast
 *
 * 「失败 2 个」这句话不告诉用户**是哪两个**、**为什么**。
 * toast 还会消失，而「哪两个失败了」是用户接下来唯一要用的信息——
 * 它必须在结果面板里**留下来**，直到用户自己关掉它。
 *
 * ## 成功与失败必须**看起来不一样**
 *
 * 一屏里混着两种条目时，只靠文字颜色区分不够：
 * 失败项给左侧红条 + 警示图标 + 红色原因，成功项给对勾 + 次要色说明。
 * 扫一眼就能数出「有几个要重试」。
 */

/** 批量结果里的一项。 */
export interface MobileBatchResultItem {
  /** 对象名（容器名 / 镜像引用 / 卷名）。 */
  name: string
  /** 失败原因（**原文**，服务端给什么就显示什么）；为空表示成功。 */
  reason?: string
  /** 成功时的补充说明（可空）。 */
  detail?: string
}

/** 批量结果的三种判定（全成功 / 部分成功 / 全失败）各有一句文案。 */
export type MobileBatchVerdict = 'all-succeeded' | 'partial' | 'all-failed'
</script>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMobileLayout } from '@/composables/useMobileLayout'

/**
 * 批量结果面板（手机全屏单栏 / 桌面居中弹窗）。
 *
 * ## 失败项的出口
 *
 * 面板底部给两个出口：
 * - **返回列表**：关掉面板回到列表。失败项**仍留在选区里**（由调用方保证），
 *   用户可以直接再点一次批量动作重试，不用重新勾一遍。
 * - **刷新列表**：重新拉一次列表核对当前状态——
 *   超时、主机抖动这类失败，刷新一次往往就看到真实结果了。
 */
const props = withDefaults(
  defineProps<{
    /** 标题（已本地化，如「批量删除结果」）。 */
    title: string
    /** 副标题（已本地化，如「prod-nas-01 · 2 个镜像」）。 */
    subtitle?: string
    /** 逐项结果。 */
    items: MobileBatchResultItem[]
    /** 成功了几项。 */
    succeeded: number
    /** 失败了几项。 */
    failed: number
  }>(),
  { subtitle: '' }
)

const emit = defineEmits<{
  /** 回到列表（失败项保持在选区里，可直接重试）。 */
  back: []
  /** 刷新列表核对当前状态。 */
  refresh: []
}>()

/** 可见性（`v-model`）。 */
const visible = defineModel<boolean>({ required: true })

const { t } = useI18n()
const mobile = useMobileLayout()

/**
 * 三种判定各有各的文案。
 *
 * ⚠️ **不能共用一句**：「成功 2 项 · 失败 0 项」看不出这是「全部成功」，
 * 而「部分成功」与「全部失败」要采取的行动完全不同
 * （前者只需重试失败的那几个，后者多半是主机不可达）。
 */
const verdict = computed<MobileBatchVerdict>(() => {
  if (props.failed === 0) return 'all-succeeded'
  if (props.succeeded === 0) return 'all-failed'
  return 'partial'
})

/** 判定对应的标题。 */
const verdictLabel = computed(() => {
  if (verdict.value === 'all-succeeded') return t('mobile.batch.allSucceeded')
  if (verdict.value === 'all-failed') return t('mobile.batch.allFailed')
  return t('mobile.batch.partial')
})

/** 失败项的提示：告诉用户失败项还在选区里，可以直接重试。 */
const retryHint = computed(() =>
  props.failed > 0 ? t('mobile.batch.retryHint') : ''
)

/** 关掉面板。 */
function dismiss(): void {
  visible.value = false
}

/** 回到列表。 */
function back(): void {
  emit('back')
  dismiss()
}

/** 刷新列表。 */
function refresh(): void {
  emit('refresh')
  dismiss()
}
</script>

<template>
  <el-dialog
    v-model="visible"
    class="batch-result-dialog"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    width="560px"
    append-to-body
  >
    <template #header>
      <div class="batch-result-head">
        <h2 class="batch-result-title">{{ title }}</h2>
        <p v-if="subtitle" class="batch-result-subtitle">{{ subtitle }}</p>
      </div>
    </template>

    <div class="batch-result-body">
      <div class="batch-result-summary">
        <span class="batch-result-verdict" :class="`is-${verdict}`">{{ verdictLabel }}</span>
        <span class="app-chip bg-status-ok-soft/60 text-status-ok ring-status-ok/25">
          {{ t('mobile.batch.succeededBadge', { count: succeeded }) }}
        </span>
        <span class="app-chip bg-status-down-soft/60 text-status-down ring-status-down/25">
          {{ t('mobile.batch.failedBadge', { count: failed }) }}
        </span>
      </div>

      <ul class="batch-result-list m-0 list-none p-0">
        <li
          v-for="item in items"
          :key="item.name"
          class="batch-result-item"
          :class="item.reason ? 'is-failed' : 'is-ok'"
        >
          <span
            class="batch-result-icon"
            :class="item.reason ? 'i-carbon-warning-alt' : 'i-carbon-checkmark-outline'"
            aria-hidden="true"
          />
          <div class="batch-result-item-body">
            <span class="batch-result-name">{{ item.name }}</span>
            <span v-if="item.reason" class="batch-result-reason">{{ item.reason }}</span>
            <span v-else-if="item.detail" class="batch-result-detail">{{ item.detail }}</span>
          </div>
        </li>
      </ul>

      <p v-if="retryHint" class="batch-result-hint">{{ retryHint }}</p>
    </div>

    <template #footer>
      <div class="batch-result-actions">
        <button type="button" class="batch-result-button" @click="back">
          {{ t('mobile.batch.backToList') }}
        </button>
        <button type="button" class="batch-result-button is-primary" @click="refresh">
          <span class="i-carbon-renew batch-result-button-icon" aria-hidden="true" />
          {{ t('mobile.batch.refreshList') }}
        </button>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.batch-result-head {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .25rem;
}
.batch-result-title {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  font-weight: 600;
  line-height: 1.4;
}
.batch-result-subtitle {
  margin: 0;
  color: rgb(var(--text-muted));
  font-size: .8125rem;
  line-height: 1.55;
  overflow-wrap: anywhere;
}
.batch-result-body {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .75rem;
}
.batch-result-summary {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: .5rem;
}
.batch-result-verdict {
  font-size: .9375rem;
  font-weight: 600;
}
.batch-result-verdict.is-all-succeeded {
  color: rgb(var(--status-ok));
}
.batch-result-verdict.is-partial {
  color: rgb(var(--status-warn));
}
.batch-result-verdict.is-all-failed {
  color: rgb(var(--status-down));
}
/* 列表自己滚：手机全屏时页脚（返回列表 / 刷新列表）必须留在原处 */
.batch-result-list {
  max-height: 46vh;
  overflow-y: auto;
}
.batch-result-item {
  display: flex;
  align-items: flex-start;
  gap: .5rem;
  min-height: 44px;
  padding: .625rem .5rem;
  border-top: 1px solid var(--border-subtle);
}
.batch-result-item:last-child {
  border-bottom: 1px solid var(--border-subtle);
}
.batch-result-icon {
  flex: none;
  margin-top: .125rem;
  font-size: 1.0625rem;
}
.batch-result-item.is-ok .batch-result-icon {
  color: rgb(var(--status-ok));
}
.batch-result-item.is-failed .batch-result-icon {
  color: rgb(var(--status-down));
}
/* 失败项：左侧一道红条，扫一眼就能数出要重试的个数 */
.batch-result-item.is-failed {
  border-left: 3px solid rgb(var(--status-down));
  padding-left: .625rem;
  background: rgb(var(--status-down-soft) / .45);
}
.batch-result-item-body {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .1875rem;
}
.batch-result-name {
  color: rgb(var(--text-strong));
  font-size: .875rem;
  font-weight: 600;
  overflow-wrap: anywhere;
}
.batch-result-reason {
  color: rgb(var(--status-down));
  font-size: .8125rem;
  line-height: 1.5;
  overflow-wrap: anywhere;
}
.batch-result-detail {
  color: rgb(var(--text-muted));
  font-size: .8125rem;
  line-height: 1.5;
}
.batch-result-hint {
  margin: 0;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  line-height: 1.55;
}
/* 触控目标 ≥ 44px */
.batch-result-actions {
  display: flex;
  gap: .5rem;
}
.batch-result-button {
  display: inline-flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  gap: .375rem;
  min-height: 44px;
  padding: 0 .875rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: rgb(var(--text-body));
  font: inherit;
  font-size: .875rem;
  white-space: nowrap;
}
.batch-result-button.is-primary {
  border-color: transparent;
  background: rgb(var(--brand-500));
  color: #fff;
  font-weight: 600;
}
.batch-result-button-icon {
  font-size: 1.0625rem;
}
/* 手机全屏时内容区自己滚，页脚留在原处 */
.batch-result-dialog :deep(.el-dialog__body) {
  flex: 1 1 auto;
  min-height: 0;
  overflow-y: auto;
}
</style>
