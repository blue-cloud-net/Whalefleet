<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useHostStore } from '@/stores/host'
import { mobileHostTarget, mobileResourceRoutes } from '@/utils/mobile-navigation'
import { hostTone, HOST_TONE_LABEL_KEY } from '@/utils/host-status'

const { t } = useI18n()
const router = useRouter()
const route = useRoute()
const hosts = useHostStore()
const search = ref('')
const current = computed(() => hosts.currentHost)
watch(() => route.name, (name) => {
  if (name === 'mobile-resources') void hosts.loadNavigationHosts()
}, { immediate: true })
const filtered = computed(() => {
  const term = search.value.trim().toLowerCase()
  return hosts.navigationHosts.filter((host) => host.name.toLowerCase().includes(term))
})
const links = computed(() => current.value ? [...mobileResourceRoutes, 'host-status'].map((name) => {
  const to = { name, params: { hostId: current.value?.id ?? '' } }
  const meta = router.resolve(to).meta
  return { to, title: meta.title as string, icon: meta.icon }
}) : [])
</script>

<template>
  <section class="grid gap-3" aria-labelledby="mobile-resources-title">
    <h1 id="mobile-resources-title" class="text-xl font-semibold">
      {{ t(current ? 'mobile.resources' : 'mobile.chooseHost') }}
    </h1>
    <template v-if="current">
      <div class="app-card flex items-center justify-between gap-3 p-3">
        <div class="min-w-0">
          <div class="text-xs text-content-muted">{{ t('mobile.currentHost') }}</div>
          <div class="break-all font-semibold">{{ current.name }}</div>
        </div>
        <RouterLink class="mobile-link shrink-0" :to="{ name: 'mobile-resources' }">
          {{ t('mobile.switchHost') }}
        </RouterLink>
      </div>
      <RouterLink v-for="link in links" :key="link.to.name" class="mobile-link app-card" :to="link.to">
        <span aria-hidden="true" :class="link.icon" />{{ t(link.title) }}
      </RouterLink>
    </template>
    <template v-else>
      <input
        v-model="search"
        type="search"
        class="min-h-11 w-full rounded-md border border-line-subtle bg-surface-card px-3"
        :placeholder="t('mobile.searchHosts')"
        :aria-label="t('mobile.searchHosts')"
      />
      <p v-if="hosts.navigationError" role="alert">{{ hosts.navigationError }}</p>
      <button v-if="hosts.navigationError" class="mobile-link app-card" type="button" @click="hosts.loadNavigationHosts()">
        {{ t('mobile.retry') }}
      </button>
      <p v-else-if="!hosts.navigationLoading && !filtered.length" role="status">{{ t('mobile.noHosts') }}</p>
      <RouterLink
        v-for="host in filtered"
        :key="host.id"
        class="mobile-link app-card justify-between"
        :to="mobileHostTarget(host.id, route.query.list)"
      >
        <span class="min-w-0 break-all font-semibold">{{ host.name }}</span>
        <span class="shrink-0 text-content-muted">{{ t(HOST_TONE_LABEL_KEY[hostTone(host.status)]) }}</span>
      </RouterLink>
    </template>
  </section>
</template>

<style scoped>
.mobile-link {
  display: flex;
  align-items: center;
  gap: .625rem;
  min-height: 44px;
  padding-inline: .75rem;
  color: inherit;
}
</style>
