<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { containerSourceLocation } from '@/utils/container-list-source'
import { useHostStore } from '@/stores/host'
import { useNotificationStore } from '@/stores/notifications'
import { mobileResourceParent, mobileResourceRoutes, readMobileHost } from '@/utils/mobile-navigation'

defineProps<{ placement: 'header' | 'footer' }>()

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const hosts = useHostStore()
const notifications = useNotificationStore()

const activityTabs = computed(() => [
  { name: 'notifications', title: 'nav.notifications' },
  ...(auth.hasPermission('audit.read') ? [{ name: 'audit', title: 'nav.audit' }] : []),
  { name: 'mobile-recent-logs', title: 'mobile.logs' }
])
const section = computed(() => {
  if (route.name === 'overview') return 'overview'
  if (activityTabs.value.some(({ name }) => name === route.name)) return 'activity'
  if (route.name === 'mobile-manage') return 'manage'
  if (route.meta.scope === 'host' || route.name === 'mobile-resources') return 'resources'
  return 'manage'
})
const isPrimary = computed(() => route.name === 'overview' || route.name === 'mobile-manage' ||
  route.name === 'mobile-resources' || route.name === 'host-resources' ||
  route.name === 'host-dashboard' || route.name === 'host-status' ||
  mobileResourceRoutes.some((name) => route.name === name) || section.value === 'activity')
const hostId = computed(() => typeof route.params.hostId === 'string' ? route.params.hostId : '')
const activeList = computed(() => mobileResourceRoutes.find((name) => route.name === name) ?? mobileResourceParent(route.name))
const back = computed(() => {
  if (section.value !== 'resources') return { name: 'mobile-manage' }
  const source = containerSourceLocation(route, auth.user?.id)
  if (source) return source
  if (mobileResourceParent(route.name)) return { name: activeList.value, params: { hostId: hostId.value } }
  return hostId.value ? { name: 'host-resources', params: { hostId: hostId.value } } : { name: 'overview' }
})

async function openResources() {
  const userId = auth.user?.id
  const from = route.fullPath
  const target = hostId.value || (userId && readMobileHost(userId))
  if (!target) {
    await router.push({ name: 'mobile-resources' })
    return
  }

  const authorized = await hosts.loadNavigationHosts()
  if (auth.user?.id !== userId || route.fullPath !== from) return

  await router.push(authorized.some((host) => host.id === target)
    ? { name: 'host-resources', params: { hostId: target } }
    : { name: 'mobile-resources' })
}
</script>

<template>
  <template v-if="placement === 'header'">
    <header v-if="section === 'activity'" class="mobile-header">
      <h1 class="px-3 text-lg font-semibold">{{ t('mobile.activity') }}</h1>
      <nav class="mobile-tabs" :aria-label="t('mobile.activity')">
        <RouterLink v-for="tab in activityTabs" :key="tab.name" :to="{ name: tab.name }">
          {{ t(tab.title) }}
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
