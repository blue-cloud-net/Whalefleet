<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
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
    :total-label="t('mobile.containers.results', { count: links.length })"
    :actions="[]"
    :state="state"
    :state-action="stateAction"
  >
    <!--
      顶栏在手机上不存在，主题切换与账户菜单因此落在这里。
      放在卡片行的右侧，与桌面顶栏的位置感一致。
    -->
    <div class="app-card flex items-center justify-end gap-1 p-2">
      <ThemeSwitcher />
      <UserMenu />
    </div>

    <MobileResourceCard
      v-for="link in links"
      :key="link.name"
      :title="t(link.titleKey)"
      :actions="[]"
      @activate="open(link.name)"
    >
      <template #badge>
        <span v-if="link.icon" :class="link.icon" class="text-brand-500 text-xl leading-none" aria-hidden="true" />
      </template>
    </MobileResourceCard>
  </MobileResourceList>
</template>
