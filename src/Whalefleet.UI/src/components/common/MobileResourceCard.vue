<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import MobileResourceMenu, { type MobileResourceAction } from './MobileResourceMenu.vue'

/**
 * 移动端的**通用资源卡**（镜像 / 卷 / 网络 / 主机 / Compose 共用）。
 *
 * ## 卡片上只有两个可点区
 *
 * 1. **卡片主体** → 进详情（`passive` 时不可点，用于「这一行没有详情」的场合）；
 * 2. **右侧唯一的 `⋯`** → 行菜单（动作）。
 *
 * ⚠️ 主体与菜单**不能合成一个**：
 * 合起来之后，用户点一下到底进详情还是弹菜单，全靠猜——
 * 而这两件事的误触代价完全不对称（误开详情只是白看一眼，误触「删除」是丢数据）。
 *
 * ## 名称**两行截断**
 *
 * 名称是明确的详情入口，长名称在卡片里截断（详情页可完整读取）。
 * 截断必须靠 `line-clamp` 而不是 `truncate`：
 * `truncate` 只留一行，容器名、镜像名这类两行才读得全的名字会被砍掉后半截。
 *
 * ## 零页面级横向溢出
 *
 * 标题、摘要行、行菜单三样都要能收缩：
 * 标题 `min-width: 0` + `line-clamp`；摘要行 `min-width: 0` + 逐项省略；
 * 行菜单 `flex: none` 且宽度固定 44px。
 * 少任何一样，一个长名字就能把整页撑出横向滚动条。
 */

defineProps<{
  /** 资源名称（卡片标题） */
  title: string
  /** 行菜单里的动作 */
  actions: MobileResourceAction[]
  /** 是否处于批量选择模式（此时不显示行菜单，主体变成勾选区） */
  selecting?: boolean
  /** 是否已选中（仅 `selecting` 时有意义） */
  selected?: boolean
  /** 主体不可点（这一行没有详情页） */
  passive?: boolean
}>()
defineEmits<{ activate: [] }>()

const { t } = useI18n()
</script>

<template>
  <article class="app-card mobile-resource-card" :class="{ 'mobile-resource-card--selected': selected }">
    <component
      :is="passive ? 'div' : 'button'"
      :type="passive ? undefined : 'button'"
      class="mobile-resource-body"
      :aria-pressed="selecting ? selected : undefined"
      @click="!passive && $emit('activate')"
    >
      <span
        v-if="selecting"
        class="mobile-resource-check"
        :class="{ 'is-selected': selected }"
        aria-hidden="true"
      >
        <span v-if="selected" class="i-carbon-checkmark" />
      </span>

      <span class="mobile-resource-main">
        <span class="mobile-resource-heading">
          <span class="mobile-resource-title" :title="title">{{ title }}</span>
          <!--
            标题行右侧的徽标位（设计稿：镜像的「可更新」在名称右边）。

            ⚠️ 徽标放在**标题行**而不是摘要行：摘要行是「 / 值」的事实位，
            塞一个状态进去会让摘要变成三样，破坏「摘要固定几样」的约定。
            「可更新」是**状态**，不是事实。
          -->
          <span class="mobile-resource-badge">
            <slot name="badge" />
          </span>
        </span>
        <span class="mobile-resource-meta">
          <slot />
        </span>
      </span>
    </component>

    <MobileResourceMenu
      v-if="!selecting && actions.length"
      :label="`${title} · ${t('common.actions')}`"
      :actions="actions"
    />
  </article>
</template>

<style scoped>
.mobile-resource-card {
  display: flex;
  align-items: flex-start;
  min-width: 0;
  gap: .25rem;
  padding: .625rem .375rem .625rem .75rem;
}
.mobile-resource-card--selected {
  border-color: rgb(var(--brand-500));
}
.mobile-resource-body {
  display: flex;
  flex: 1 1 auto;
  min-width: 0;
  min-height: 44px;
  align-items: center;
  gap: .625rem;
  padding: 0;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: inherit;
  text-align: start;
}
.mobile-resource-body:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
}
.mobile-resource-main {
  display: flex;
  flex: 1 1 auto;
  min-width: 0;
  flex-direction: column;
  gap: .5rem;
}
/* 标题行：名称 + 右侧徽标。徽标 `flex: none`，不参与压缩。 */
.mobile-resource-heading {
  display: flex;
  align-items: flex-start;
  gap: .5rem;
  min-width: 0;
}
.mobile-resource-badge {
  display: flex;
  flex: none;
  align-items: center;
  gap: .375rem;
  margin-inline-start: auto;
}

/* 名称：两行截断（`truncate` 只留一行，会砍掉容器名 / 镜像名的后半截） */
.mobile-resource-title {
  display: -webkit-box;
  min-width: 0;
  overflow: hidden;
  overflow-wrap: anywhere;
  color: rgb(var(--text-strong));
  font-size: .9375rem;
  font-weight: 600;
  line-height: 1.35;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 2;
}
/* 摘要行：逐项省略，绝不把卡片撑宽 */
.mobile-resource-meta {
  display: flex;
  min-width: 0;
  flex-wrap: wrap;
  align-items: center;
  gap: .25rem .75rem;
  color: rgb(var(--text-muted));
  font-size: .75rem;
}
/*
  摘要项由调用方通过默认插槽传入 ⇒ 它们带着**调用方**的作用域标记，
  本组件的 scoped 样式够不着，必须用 `:deep()` 才能约束住。
*/
.mobile-resource-meta :deep(> *) {
  min-width: 0;
  max-width: 100%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.mobile-resource-check {
  display: grid;
  place-items: center;
  width: 20px;
  height: 20px;
  flex: none;
  border-radius: 5px;
  background: var(--surface-card);
  box-shadow: inset 0 0 0 1.5px var(--border-strong);
  color: #fff;
  font-size: .8125rem;
}
.mobile-resource-check.is-selected {
  background: rgb(var(--brand-500));
  box-shadow: none;
}
</style>
