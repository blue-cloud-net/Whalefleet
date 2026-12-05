<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * 移动端的**统一浏览反馈态**（0.20.0 移动端适配，任务 A7）。
 *
 * ## 六种反馈态各回答一个问题
 *
 * | 状态 | 回答的问题 | 出口 |
 * |------|-----------|------|
 * | `loading` | 正在拿数据 | 无（**只出骨架，不出文案**） |
 * | `empty` | 这台机器真的没有 | `action` / 插槽：创建第一个 |
 * | `no-match` | 有，但当前条件不匹配 | `action`：清除筛选 |
 * | `forbidden` | 没权限看 | 说明缺什么权限、找谁开 |
 * | `error` | 请求失败了 | `action`：重试 |
 * | `offline` | 主机连不上 | 有快照 → 横幅标观测时间 + 刷新；无快照 → 「状态未知」 |
 *
 * ## 为什么加载态**不出文案**
 *
 * 「加载中…」既占位置，又会在慢请求时反复闪烁；
 * 骨架的形状与真实资源卡一一对应（名称行 + 状态药丸 + 两行摘要 + 右侧 ⋯），
 * 用户看到的是「列表会长成什么样」，而不是一条会跳动的提示。
 *
 * ## 为什么失败态**不显示命中数**
 *
 * 请求没成功时，「命中 0 项」是**假的**——用户会以为真的没有数据。
 * 所以失败态的命中数由调用方换成「结果不可用」（见 `MobileResourceList`）。
 *
 * ## 离线态的两副面孔
 *
 * - **有快照**（给了 `observedAt`）：主机连不上，但缓存里还有上次的状态 ⇒
 *   内容照常展示，顶部挂一条横幅，写清**实际观测时间**（不是「刚刚」），
 *   并给「刷新」。⚠️ 不自动轮询——假装是实时数据比明说「这是旧的」更糟。
 * - **无快照**（没给 `observedAt`）：什么都没有 ⇒ 显示「状态未知」+「重试连接」。
 *   ⚠️ 绝不能显示 0 或空白：用户会以为「主机上什么都没有」。
 */

/** 反馈态类型。 */
export type MobileStateKind = 'loading' | 'empty' | 'no-match' | 'forbidden' | 'error' | 'offline'

/** 反馈态里的一个动作（必带文字）。 */
export interface MobileStateAction {
  /** 动作文字 */
  label: string
  /** 执行动作 */
  run: () => void | Promise<void>
  /** 图标（Carbon 类名，如 `i-carbon-renew`），可选 */
  icon?: string
  /** 危险动作（删除等）：文字转 `--status-down` */
  danger?: boolean
  /** 禁用 */
  disabled?: boolean
}

const props = withDefaults(
  defineProps<{
    /** 反馈态类型 */
    kind: MobileStateKind
    /** 标题（不给则用该状态的默认文案） */
    title?: string
    /** 说明（不给则用该状态的默认文案；`error` 态一般传服务端错误信息） */
    description?: string
    /** 图标（Carbon 类名，不给则用该状态的默认图标） */
    icon?: string
    /**
     * 离线态的**实际观测时间**（如 `14:32`）。
     *
     * 给了 = 有快照（内容照常展示 + 顶部横幅）；不给 = 无快照（显示「状态未知」）。
     */
    observedAt?: string
    /** 主动作 */
    action?: MobileStateAction
    /** 次动作 */
    secondaryAction?: MobileStateAction
  }>(),
  { title: '', description: '', icon: '', observedAt: '' }
)

const { t } = useI18n()

/**
 * 各状态的默认图标。
 *
 * ⚠️ 必须是 Carbon 里**真实存在**的名字：`uno.config.ts` 的 `assertIconsExist`
 * 会在 dev / build 期直接抛错（写错图标名在这里就会当场失败，而不是上线后少个图形）。
 */
const DEFAULT_ICON: Record<MobileStateKind, string> = {
  loading: 'i-carbon-document',
  empty: 'i-carbon-cube',
  'no-match': 'i-carbon-filter-remove',
  forbidden: 'i-carbon-locked',
  error: 'i-carbon-error-outline',
  offline: 'i-carbon-cloud-offline'
}

/** 各状态的默认标题（i18n key）。 */
const DEFAULT_TITLE: Record<MobileStateKind, string> = {
  loading: '',
  empty: 'mobile.common.state.empty',
  'no-match': 'mobile.common.state.noMatch',
  forbidden: 'mobile.common.state.forbidden',
  error: 'mobile.common.state.error',
  offline: 'mobile.common.state.offline'
}

/** 离线且**有快照** ⇒ 内容照常展示，顶部挂横幅（而不是替换内容）。 */
const isOfflineBanner = computed(() => props.kind === 'offline' && !!props.observedAt)

const resolvedTitle = computed(() => {
  if (props.title) return props.title
  if (props.kind === 'loading') return ''
  // 离线无快照时说的是「状态未知」——不是 0，也不是空白。
  if (props.kind === 'offline') {
    return props.observedAt ? t('mobile.common.state.offline') : t('mobile.common.state.unknown')
  }
  return t(DEFAULT_TITLE[props.kind])
})

const resolvedDescription = computed(() => {
  if (props.description) return props.description
  if (props.kind === 'offline') {
    return props.observedAt
      ? t('mobile.common.state.offlineSnapshot', { time: props.observedAt })
      : t('mobile.common.state.offlineNoSnapshot')
  }
  return ''
})

/**
 * 权限态额外给一句「找谁开」——
 * 只说「没权限」等于把用户堵死在原地。
 */
const resolvedHint = computed(() =>
  props.kind === 'forbidden' ? t('mobile.common.state.forbiddenHint') : ''
)

const resolvedIcon = computed(() => props.icon || DEFAULT_ICON[props.kind])

/** 主动作的样式：危险动作只换文字颜色，其余一律主按钮。 */
function actionClass(action: MobileStateAction): string {
  return action.danger ? 'mobile-state-button--danger' : 'mobile-state-button--primary'
}
</script>

<template>
  <!--
    加载态：**只出骨架，不出任何文案**。
    骨架的形状与真实资源卡一一对应（名称行 + 状态药丸 + 两行摘要 + 右侧 ⋯），
    这样内容到达时页面不会「跳一下」。
  -->
  <div v-if="kind === 'loading'" class="mobile-state-skeleton" aria-hidden="true">
    <article v-for="index in 4" :key="index" class="app-card mobile-state-card">
      <div class="mobile-state-card-body">
        <div class="mobile-state-card-top">
          <span class="mobile-state-bar mobile-state-bar--name" />
          <span class="mobile-state-bar mobile-state-bar--badge" />
        </div>
        <div class="mobile-state-card-meta">
          <span class="mobile-state-bar mobile-state-bar--key" />
          <span class="mobile-state-bar mobile-state-bar--value" />
        </div>
        <div class="mobile-state-card-meta">
          <span class="mobile-state-bar mobile-state-bar--key" />
          <span class="mobile-state-bar mobile-state-bar--value" />
        </div>
      </div>
      <span class="mobile-state-more">
        <span class="mobile-state-bar mobile-state-bar--more" />
      </span>
    </article>
  </div>

  <!--
    离线且有快照：横幅 + 内容照常展示。
    ⚠️ 横幅必须写**实际观测时间**，不能写「刚刚」——
    用户要判断的是「这份数据有多旧」。
  -->
  <div v-else-if="isOfflineBanner" class="mobile-state-banner" role="status">
    <span class="i-carbon-cloud-offline mobile-state-banner-icon" aria-hidden="true" />
    <div class="mobile-state-banner-body">
      <p class="mobile-state-banner-text">
        <b>{{ resolvedTitle }}</b>
        <span>{{ resolvedDescription }}</span>
      </p>
      <button
        v-if="action"
        type="button"
        class="mobile-state-button mobile-state-button--primary"
        :disabled="action.disabled"
        @click="action.run()"
      >
        <span v-if="action.icon" :class="action.icon" aria-hidden="true" />
        {{ action.label }}
      </button>
    </div>
  </div>

  <!-- 其余状态：居中的反馈块（图标 + 文案 + 下一步）。 -->
  <div
    v-else
    class="mobile-state"
    role="status"
    :class="{ 'mobile-state--error': kind === 'error' }"
  >
    <span class="mobile-state-ring" aria-hidden="true">
      <span :class="resolvedIcon" />
    </span>

    <p class="mobile-state-text">
      <span v-if="resolvedTitle" class="mobile-state-title">{{ resolvedTitle }}</span>
      <span v-if="resolvedDescription" class="mobile-state-description">{{ resolvedDescription }}</span>
      <span v-if="resolvedHint" class="mobile-state-hint">{{ resolvedHint }}</span>
    </p>

    <div v-if="action || secondaryAction || $slots.default" class="mobile-state-actions">
      <button
        v-if="action"
        type="button"
        class="mobile-state-button"
        :class="actionClass(action)"
        :disabled="action.disabled"
        @click="action.run()"
      >
        <span v-if="action.icon" :class="action.icon" aria-hidden="true" />
        {{ action.label }}
      </button>
      <button
        v-if="secondaryAction"
        type="button"
        class="mobile-state-button"
        :disabled="secondaryAction.disabled"
        @click="secondaryAction.run()"
      >
        <span v-if="secondaryAction.icon" :class="secondaryAction.icon" aria-hidden="true" />
        {{ secondaryAction.label }}
      </button>
      <slot />
    </div>
  </div>
</template>

<style scoped>
/* ---------- 加载骨架 ---------- */
.mobile-state-skeleton {
  display: grid;
  gap: .5rem;
}
.mobile-state-card {
  display: flex;
  align-items: flex-start;
  gap: .25rem;
  padding: .625rem .375rem .625rem .75rem;
}
.mobile-state-card-body {
  display: flex;
  flex: 1 1 auto;
  min-width: 0;
  flex-direction: column;
  gap: .5rem;
}
.mobile-state-card-top {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
}
.mobile-state-card-meta {
  display: flex;
  align-items: center;
  gap: .375rem;
  min-width: 0;
}
.mobile-state-more {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  flex: none;
}
.mobile-state-bar {
  display: block;
  height: .75rem;
  border-radius: var(--radius-sm);
  background: linear-gradient(
    90deg,
    var(--border-subtle) 25%,
    color-mix(in srgb, var(--border-subtle) 45%, transparent) 37%,
    var(--border-subtle) 63%
  );
  background-size: 400% 100%;
}
.mobile-state-bar--name {
  width: 46%;
  height: 1.125rem;
}
.mobile-state-bar--badge {
  width: 52px;
  height: 22px;
  flex: none;
  border-radius: 999px;
}
.mobile-state-bar--key {
  width: 34px;
  flex: none;
}
.mobile-state-bar--value {
  width: 58%;
}
.mobile-state-bar--more {
  width: 18px;
  height: 18px;
}
/* 宽度逐条错开，骨架才不会像一份复制粘贴的表格 */
.mobile-state-card:nth-child(2) .mobile-state-bar--name { width: 38%; }
.mobile-state-card:nth-child(3) .mobile-state-bar--name { width: 52%; }
.mobile-state-card:nth-child(4) .mobile-state-bar--name { width: 42%; }
.mobile-state-card:nth-child(2) .mobile-state-bar--value { width: 64%; }
.mobile-state-card:nth-child(3) .mobile-state-bar--value { width: 50%; }
.mobile-state-card:nth-child(4) .mobile-state-bar--value { width: 60%; }
.mobile-state-card:nth-child(2) .mobile-state-bar--more,
.mobile-state-card:nth-child(4) .mobile-state-bar--more { width: 14px; height: 14px; }

/* ---------- 反馈块 ---------- */
.mobile-state {
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  gap: .75rem;
  padding: 1.5rem 1rem;
  text-align: center;
}
.mobile-state-ring {
  display: grid;
  place-items: center;
  width: 3.5rem;
  height: 3.5rem;
  border-radius: 999px;
  box-shadow: inset 0 0 0 1px var(--border-subtle);
  color: rgb(var(--text-faint));
  font-size: 1.625rem;
}
.mobile-state-text {
  display: flex;
  max-width: 16.25rem;
  margin: 0;
  flex-direction: column;
  gap: .25rem;
  font-size: .875rem;
  line-height: 1.6;
}
.mobile-state-title {
  font-weight: 500;
  color: rgb(var(--text-muted));
}
.mobile-state-description {
  color: rgb(var(--text-muted));
}
.mobile-state-hint {
  font-size: .8125rem;
  color: rgb(var(--text-faint));
}
/* 失败态整块转红：出错了与「没数据」不能长得一样 */
.mobile-state--error .mobile-state-ring {
  box-shadow: inset 0 0 0 1px rgb(var(--status-down) / .25);
  color: rgb(var(--status-down));
}
.mobile-state--error .mobile-state-title,
.mobile-state--error .mobile-state-description {
  color: rgb(var(--status-down));
}
.mobile-state-actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: .5rem;
}

/* ---------- 按钮（触控目标 ≥44px）---------- */
.mobile-state-button {
  display: inline-flex;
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
.mobile-state-button:disabled {
  opacity: .55;
}
.mobile-state-button--primary {
  border-color: transparent;
  background: rgb(var(--brand-500));
  color: #fff;
  font-weight: 600;
}
.mobile-state-button--danger {
  color: rgb(var(--status-down));
}

/* ---------- 离线横幅 ---------- */
.mobile-state-banner {
  display: flex;
  align-items: flex-start;
  gap: .5rem;
  padding: .625rem .75rem;
  border-radius: var(--radius-md);
  background: rgb(var(--status-warn-soft) / .7);
  box-shadow: inset 0 0 0 1px rgb(var(--status-warn) / .25);
  color: rgb(var(--text-body));
  font-size: .8125rem;
  line-height: 1.55;
}
.mobile-state-banner-icon {
  flex: none;
  margin-top: 1px;
  color: rgb(var(--status-warn));
  font-size: 1.0625rem;
}
.mobile-state-banner-body {
  display: flex;
  flex: 1;
  min-width: 0;
  flex-direction: column;
  align-items: flex-start;
  gap: .5rem;
}
.mobile-state-banner-text {
  margin: 0;
}
.mobile-state-banner-text b {
  font-weight: 650;
}
</style>
