<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { useMobileLayout } from '@/composables/useMobileLayout'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import type { MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import UserMenu from '@/layouts/UserMenu.vue'
import ThemeSwitcher from '@/components/common/ThemeSwitcher.vue'

/**
 * 手机端的「管理」入口页。
 *
 * ## 入口从路由表派生，**按权限过滤**
 *
 * 与桌面侧边栏同一套来源（路由表 + `meta.requiresAdmin` / `meta.requiresPermission`），
 * 但**判定口径必须与权限一致**：菜单里出现一个点进去会被守卫弹回总览的入口，
 * 比不显示更让人困惑——用户会以为功能坏了。
 *
 * ⚠️ 审计（`audit`）**不在这一页**：它是「我做了什么」的读，归「动态」区。
 * 混进管理区会让管理区既管配置又管日志。
 *
 * ## 这一页还带着两件「顶栏遗物」
 *
 * 手机上没有桌面顶栏，主题切换与账户菜单因此没有别的地方可去——
 * 「管理」是它们的自然归宿（这本来就是「管理这个实例 / 我的账户」的意思）。
 */

interface ManageLink {
  name: string
  titleKey: string
  icon?: string
}

const { t } = useI18n()
const router = useRouter()
const auth = useAuthStore()

/**
 * 是否处于手机形态（判定只有一个出处：`useMobileLayout()`）。
 *
 * ⚠️ 下面那排按钮（主题切换 / 账户菜单）**在桌面顶栏也在用**
 * （`layouts/AppLayout.vue`），所以命中区的放大必须限定在
 * 手机形态 —— 否则桌面端其它页面会被波及。
 */
const isMobile = useMobileLayout()

/** 管理区入口（按路由表声明顺序，与桌面侧边栏一致）。 */
const links = computed<ManageLink[]>(() => {
  const children = router.options.routes.find((item) => item.path === '/')?.children ?? []

  return children
    // 无标题的条目（重定向路由等）不进菜单，否则 t(undefined) 会抛错
    .filter((item) => typeof item.meta?.title === 'string')
    // 「设置」是独立分组，与管理组并列；审计归「动态」，因此排除
    .filter((item) => item.name === 'settings' || item.meta?.group === 'manage')
    .filter((item) => item.name !== 'audit')
    // 管理面三项权限（admin）
    .filter((item) => !item.meta?.requiresAdmin || auth.isAdmin)
    // 权限型入口：内置角色（如 auditor）可能只带单项权限
    .filter((item) => {
      const required = item.meta?.requiresPermission
      return typeof required !== 'string' || auth.hasPermission(required)
    })
    .map((item) => ({
      name: String(item.name),
      titleKey: item.meta?.title as string,
      icon: item.meta?.icon
    }))
})

/**
 * 反馈态。
 *
 * ⚠️ **一项都看不到 = 权限不足**，不是「这里空着」：
 * 普通用户的管理区本来就是空的（主机 / 用户 / 角色都要 admin），
 * 说「暂无数据」会让他以为自己漏看了什么；
 * 说「无权限访问此资源」才是实话。
 */
const state = computed<MobileStateKind | undefined>(() => (links.value.length ? undefined : 'forbidden'))

const stateAction = computed(() =>
  state.value === 'forbidden'
    ? {
        label: t('mobile.common.backToOverview'),
        icon: 'i-carbon-arrow-left',
        run: () => {
          void router.push('/overview')
        }
      }
    : undefined
)

function open(name: string): void {
  void router.push({ name })
}
</script>

<template>
  <MobileResourceList
    :title="t('mobile.manage')"
    :total-label="t('mobile.common.entries', { count: links.length })"
    :actions="[]"
    :state="state"
    :state-action="stateAction"
  >
    <!--
      主题切换与账户菜单：手机上没有桌面顶栏，它们落在**页头右侧**，
      位置感与桌面顶栏一致。

      ⚠️ 原来把它们放在正文第一行的一张卡里，结果是「右边两个孤零零的图标
      配一大片空白」——像一张没画完的卡。页头右侧才是它们该在的位置。
    -->
    <template #header-extra>
      <div class="manage-tools" :class="{ 'is-mobile': isMobile }">
        <ThemeSwitcher />
        <UserMenu />
      </div>
    </template>

    <!--
      入口列表：**一张卡 + 发丝线分隔的行**（设计稿 `entrylist` / `entry-row`）。

      ⚠️ 为什么不再复用通用资源卡：那张卡的徽标位在**标题行右侧**
      （`margin-inline-start: auto`），把图标放进去就变成
      「标题在最左、图标在最右、中间空一大片」——图标被顶到卡片对角，
      和标题不像一组东西。这里要的是**入口行**：图标在左、名称、右侧 caret。
    -->
    <div class="app-card manage-entrylist">
      <button
        v-for="link in links"
        :key="link.name"
        type="button"
        class="manage-entry-row"
        @click="open(link.name)"
      >
        <span v-if="link.icon" :class="link.icon" class="manage-entry-icon" aria-hidden="true" />
        <span class="manage-entry-name">{{ t(link.titleKey) }}</span>
        <span class="i-carbon-chevron-right manage-entry-caret" aria-hidden="true" />
      </button>
    </div>
  </MobileResourceList>
</template>

<style scoped>
/*
  页头右侧的工具（主题切换 / 账户菜单）。

  ⚠️ 触控目标只有 32px 高，手指点不准 —— 设计稿要求「常用触控目标
  至少 44 × 44 CSS px」。

  ⚠️ 为什么限定在 `.is-mobile`：
  这两个按钮来自共用组件（`ThemeSwitcher` / `layouts/UserMenu`），
  桌面顶栏也在用它们。放大必须只发生在手机形态，
  否则桌面端其它页面会被波及。

  ⚠️ 为什么用 `min-height` / `min-width` 而不是 `height` / `width`：
  EP 的按钮有自己的行高与内边距（`size="small"` 更是如此），
  硬写 `height` 会把内容挤偏；min-* 只抬下限。

  ⚠️ 主题按钮带 `!w-8 !h-8`（important），但 min-* 与 width/height
  是两套属性：最终使用值取 min 与 width 的较大者 ⇒ 仍然是 44px。
*/
.manage-tools {
  display: flex;
  flex: none;
  align-items: center;
  gap: .25rem;
}
.manage-tools.is-mobile :deep(.el-button) {
  min-width: 44px;
  min-height: 44px;
}

/*
  入口列表：一张卡 + 发丝线分隔的行（设计稿 `entrylist` / `entry-row`）。
  行高 52px、图标在左、名称、右侧 caret —— 每一行自成一组，
  不再出现「图标飘到卡片对角、和标题分家」的情况。
*/
.manage-entrylist {
  overflow: hidden;
}
.manage-entry-row {
  display: flex;
  align-items: center;
  gap: .625rem;
  width: 100%;
  min-height: 52px;
  padding: 0 .75rem;
  border: 0;
  border-bottom: 1px solid var(--border-subtle);
  background: transparent;
  color: rgb(var(--text-body));
  font: inherit;
  font-size: .9375rem;
  text-align: start;
}
.manage-entry-row:last-child {
  border-bottom: 0;
}
.manage-entry-row:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
  outline-offset: -2px;
}
/* 图标在**左**：它是入口的识别位，不是状态徽标 */
.manage-entry-icon {
  flex: none;
  font-size: 1.1875rem;
  color: rgb(var(--text-muted));
}
.manage-entry-name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-strong));
  font-weight: 600;
  text-overflow: ellipsis;
  white-space: nowrap;
}
/* 右侧 caret：说明这一行会「进去」 */
.manage-entry-caret {
  flex: none;
  font-size: 1rem;
  color: rgb(var(--text-faint));
}
</style>
