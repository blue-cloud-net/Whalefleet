<script setup lang="ts">
/**
 * 移动端的**行菜单**（`⋯`）。
 *
 * ## 卡片上只有一个行级入口
 *
 * 一张资源卡上**只允许有一个**行级入口，就是这个 `⋯`：
 * 卡片主体进详情，行菜单放动作。
 * 动作再多也不外扩成第二排按钮——那会把卡片撑成一堵按钮墙。
 *
 * ## 菜单项**必须带文字**
 *
 * 纯图标的菜单项在手机上没法读（图标要靠猜），
 * 因此这里的每一项都是「图标 + 文字」，文字是主体，图标只是辅助。
 *
 * ## ⚠️ 触发器必须是**根为单一元素**的组件
 *
 * Element Plus 的 `el-dropdown` 用 `ElOnlyChild` 取插槽里的第一个节点，
 * 克隆后挂上 EP 的 forwardRef **运行时指令**，靠指令的 `mounted` 钩子
 * 把真正的 DOM 元素交回给下拉。若那个节点是**多根 fragment 的组件**，
 * 指令就挂不上去 ⇒ **菜单永远点不开**，而且**没有任何报错**
 * （见 AGENTS.md 陷阱 56 / `tests/dropdown-trigger.spec.ts`）。
 *
 * 因此这里的 tooltip **只能包在按钮内部的图标上**，不能与按钮并列，
 * 也不能把 tooltip 提到按钮外面（`tests/popover-reference.spec.ts` 守着这条）。
 */

/** 行菜单里的一项。 */
export interface MobileResourceAction {
  /** 菜单项文字（必带文字） */
  label: string
  /** 执行动作 */
  run: () => void | Promise<void>
  /** 禁用（置灰但仍可读） */
  disabled?: boolean
  /** 危险动作（删除等）：文字与图标转 `--status-down` */
  danger?: boolean
  /** 菜单项图标（Carbon 类名，如 `i-carbon-trash-can`），可选 */
  icon?: string
}

defineProps<{
  /** 触发器的可访问名称（`aria-label` 与 tooltip 文案），如「blog-db 的操作」 */
  label: string
  /** 菜单项 */
  actions: MobileResourceAction[]
}>()
</script>

<template>
  <el-dropdown trigger="click" placement="bottom-end" :persistent="false">
    <!--
      触发器：根为**单一元素**的 `<button>`，tooltip 挂在按钮**内部**的图标上。
      触控目标 44×44（手机上的最低可点尺寸）。
    -->
    <button type="button" class="resource-menu-button" :aria-label="label">
      <el-tooltip :content="label" placement="bottom" :show-after="400">
        <span class="i-carbon-overflow-menu-vertical" aria-hidden="true" />
      </el-tooltip>
    </button>

    <template #dropdown>
      <el-dropdown-menu>
        <el-dropdown-item
          v-for="item in actions"
          :key="item.label"
          :disabled="item.disabled"
          class="resource-menu-item"
          :class="{ 'text-status-down': item.danger }"
          @click="item.run()"
        >
          <span v-if="item.icon" class="resource-menu-icon" :class="item.icon" aria-hidden="true" />
          <span>{{ item.label }}</span>
        </el-dropdown-item>
      </el-dropdown-menu>
    </template>
  </el-dropdown>
</template>

<style scoped>
.resource-menu-button {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  flex: none;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--text-muted));
  font-size: 1.125rem;
}
.resource-menu-button:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
  outline-offset: 2px;
}
/* 菜单项：图标 + 文字，整行可点，高度不低于 44px */
.resource-menu-item {
  display: flex;
  align-items: center;
  gap: 10px;
  min-height: 44px;
  padding: 0 10px;
  text-align: start;
}
.resource-menu-icon {
  flex: none;
  color: rgb(var(--text-muted));
  font-size: 1.0625rem;
}
/* 危险动作：图标跟着文字一起转红（框体始终是中性色） */
.text-status-down .resource-menu-icon {
  color: currentColor;
}
</style>
