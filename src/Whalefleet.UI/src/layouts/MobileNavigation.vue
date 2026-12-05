<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { containerSourceLocation } from '@/utils/container-list-source'
import { useHostStore } from '@/stores/host'
import { useNotificationStore } from '@/stores/notifications'
import {
  isMobileSelfHeaderRoute,
  mobileActivityTabs,
  mobileResourceParent,
  mobileResourceRoutes,
  readMobileHost
} from '@/utils/mobile-navigation'

defineProps<{ placement: 'header' | 'footer' }>()

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const hosts = useHostStore()
const notifications = useNotificationStore()

/**
 * 「动态」区的子页标签。
 *
 * ⚠️ **按权限过滤**：审计要 `audit.read`（内置 `auditor` 角色只有这一项），
 * 少了它标签页会指向一个会被路由守卫弹回总览的入口。
 */
const activityTabs = computed(() =>
  mobileActivityTabs
    .filter((tab) => !tab.permission || auth.hasPermission(tab.permission))
    .map((tab) => ({ name: tab.route, title: t(tab.titleKey) }))
)

/** 当前页归属哪个入口（决定底栏哪一项高亮）。 */
const section = computed(() => {
  if (route.name === 'overview') return 'overview'
  if (activityTabs.value.some(({ name }) => name === route.name)) return 'activity'
  if (route.name === 'mobile-manage') return 'manage'
  if (route.meta.scope === 'host' || route.name === 'mobile-resources') return 'resources'
  return 'manage'
})

/**
 * 是否是「一级」页面（底栏常驻、不需要额外的上下文页头）。
 *
 * 一级页面：概览 / 资源入口 / 动态 / 管理，以及它们直接下属的资源列表。
 * 二级页面（详情页、管理区子页）另有专门的返回条或由页面自己出页头。
 */
const isPrimary = computed(() => route.name === 'overview' || route.name === 'mobile-manage' ||
  route.name === 'mobile-resources' || route.name === 'host-resources' ||
  route.name === 'host-dashboard' || route.name === 'host-status' ||
  mobileResourceRoutes.some((name) => route.name === name) || section.value === 'activity')

/**
 * 当前页面是否**自带**手机页头。
 *
 * ⚠️ 这类页面（容器详情壳 / 镜像详情 / 卷文件）自己出「返回 + 名称」，
 * 全局页头必须让位——否则页面上会同时出现两个页头、两个「返回」，
 * 用户分不清点哪个才是真的回去。
 */
const selfHeader = computed(() => isMobileSelfHeaderRoute(route.name))

const hostId = computed(() => typeof route.params.hostId === 'string' ? route.params.hostId : '')
const activeList = computed(() => mobileResourceRoutes.find((name) => route.name === name) ?? mobileResourceParent(route.name))
const back = computed(() => {
  if (section.value !== 'resources') return { name: 'mobile-manage' }
  const source = containerSourceLocation(route, auth.user?.id)
  if (source) return source
  if (mobileResourceParent(route.name)) return { name: activeList.value, params: { hostId: hostId.value } }
  return hostId.value ? { name: 'host-resources', params: { hostId: hostId.value } } : { name: 'overview' }
})

/**
 * 底栏「资源」入口。
 *
 * ⚠️ 它是**按钮**而不是链接：目标是「当前主机」，而当前主机要么来自 URL，
 * 要么来自会话记忆（`readMobileHost`）——两者都可能是空的，
 * 空的时候没有可导航的目标，只能退回到「选主机」页。
 */
async function openResources() {
  const userId = auth.user?.id
  const from = route.fullPath
  const target = hostId.value || (userId && readMobileHost(userId))
  if (!target) {
    await router.push({ name: 'mobile-resources' })
    return
  }

  // 已经有列表就不重拉：底栏入口是高频点击，每次都发一次请求会明显拖慢切换。
  const authorized = hosts.navigationHosts.length
    ? hosts.navigationHosts
    : await hosts.loadNavigationHosts()
  if (auth.user?.id !== userId || route.fullPath !== from) return

  await router.push(authorized.some((host) => host.id === target)
    ? { name: 'host-resources', params: { hostId: target } }
    : { name: 'mobile-resources' })
}
</script>

<template>
  <template v-if="placement === 'header'">
    <!--
      全局手机页头。

      ⚠️ **自带页头的页面不渲染它**（`selfHeader`）：容器详情 / 镜像详情 / 卷文件
      自己出「返回 + 名称」，这里再出一条「返回 + 主机切换」就会变成两个页头。
    -->
    <template v-if="!selfHeader">
      <header v-if="section === 'activity'" class="mobile-header">
        <h1 class="px-3 text-lg font-semibold">{{ t('mobile.activity') }}</h1>
        <nav class="mobile-tabs" :aria-label="t('mobile.activity')">
          <RouterLink v-for="tab in activityTabs" :key="tab.name" :to="{ name: tab.name }">
            {{ tab.title }}
          </RouterLink>
        </nav>
      </header>
      <header v-else-if="!isPrimary || (section === 'resources' && hostId && route.name !== 'host-resources')" class="mobile-header mobile-context">
        <RouterLink :to="back" class="mobile-context-link">
          <span class="i-carbon-chevron-left" aria-hidden="true" />{{ t(section === 'resources' ? 'mobile.resources' : 'mobile.manage') }}
        </RouterLink>
        <RouterLink
          v-if="hostId"
          class="mobile-context-link mobile-host"
          :to="{ name: 'mobile-resources', query: activeList ? { list: activeList } : {} }"
          :aria-label="t('mobile.switchCurrentHost', { host: hostId })"
        >
          <span class="truncate">{{ hostId }}</span>
          <span class="i-carbon-chevron-down shrink-0" aria-hidden="true" />
        </RouterLink>
      </header>
    </template>
  </template>
  <!--
    底栏：概览 / 资源 / 动态 / 管理。

    ⚠️ **每个入口都是 ≥ 44×44 的触控目标**（`.mobile-bottom :is(a, button)`
    的 `min-height: 52px`，横屏时 44px）——手机上低于 44px 的点击目标
    在戴手套 / 颠簸的车上基本点不中。
  -->
  <nav v-else-if="isPrimary" class="mobile-bottom" :aria-label="t('mobile.navigation')">
    <RouterLink :to="{ name: 'overview' }" :aria-current="section === 'overview' ? 'page' : undefined">
      <span class="i-carbon-dashboard mobile-icon" aria-hidden="true" />{{ t('mobile.overview') }}
    </RouterLink>
    <button type="button" :aria-current="section === 'resources' ? 'page' : undefined" @click="openResources">
      <span class="i-carbon-cube mobile-icon" aria-hidden="true" />{{ t('mobile.resources') }}
    </button>
    <RouterLink
      :to="{ name: 'notifications' }"
      :aria-current="section === 'activity' ? 'page' : undefined"
      :aria-label="notifications.hasUnread ? t('mobile.activityUnread', { count: notifications.unreadTotal }) : undefined"
    >
      <span class="mobile-notification">
        <span class="i-carbon-notification mobile-icon" aria-hidden="true" />
        <span v-if="notifications.hasUnread" class="mobile-unread" aria-hidden="true" />
      </span>
      {{ t('mobile.activity') }}
    </RouterLink>
    <RouterLink :to="{ name: 'mobile-manage' }" :aria-current="section === 'manage' ? 'page' : undefined">
      <span class="i-carbon-settings mobile-icon" aria-hidden="true" />{{ t('mobile.manage') }}
    </RouterLink>
  </nav>
</template>

<style scoped>
.mobile-header,
.mobile-bottom {
  background: var(--surface-card);
  flex: none;
}

.mobile-header {
  border-block-end: 1px solid var(--border-subtle);
}

.mobile-header h1 {
  padding-block: .625rem .25rem;
}

.mobile-context {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  padding-inline: .5rem;
}

.mobile-context-link {
  display: inline-flex;
  align-items: center;
  gap: .25rem;
  min-height: 44px;
  padding-inline: .375rem;
  color: rgb(var(--text-body));
}

.mobile-host {
  min-width: 0;
}

.mobile-tabs,
.mobile-bottom {
  display: grid;
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
}

.mobile-tabs a,
.mobile-bottom :is(a, button) {
  min-height: 44px;
  display: flex;
  align-items: center;
  justify-content: center;
  font: inherit;
  color: rgb(var(--text-body));
  background: transparent;
  border: 0;
  text-decoration: none;
}

.mobile-tabs a[aria-current="page"] {
  box-shadow: inset 0 -2px rgb(var(--brand-500));
  font-weight: 600;
}

.mobile-bottom {
  border-block-start: 1px solid var(--border-subtle);
  padding-block-end: env(safe-area-inset-bottom);
}

.mobile-bottom :is(a, button) {
  flex-direction: column;
  gap: .2rem;
  min-height: 52px;
  padding: .25rem;
  font-size: .75rem;
}

.mobile-bottom :is(a, button)[aria-current="page"] {
  color: var(--el-color-primary);
  font-weight: 650;
  background: var(--surface-card-hover);
}

.mobile-bottom .mobile-icon {
  font-size: 1.25rem;
}

.mobile-notification { position: relative; display: flex; }
.mobile-unread {
  position: absolute;
  inset: 0 0 auto auto;
  width: .5rem;
  height: .5rem;
  border-radius: 50%;
  background: rgb(var(--status-down));
  outline: 2px solid var(--surface-card);
}

@media (orientation: landscape) {
  .mobile-bottom :is(a, button) {
    flex-direction: row;
    gap: .4rem;
    min-height: 44px;
  }
}
</style>
