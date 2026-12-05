<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'
import { readRecentContainerLogs } from '@/utils/mobile-navigation'

const { t } = useI18n()
const auth = useAuthStore()
const entries = computed(() => readRecentContainerLogs(auth.user?.id))
</script>

<template>
  <section class="grid gap-3">
    <h2 class="text-lg font-semibold">{{ t('mobile.recentLogs') }}</h2>
    <template v-if="!entries.length">
      <p class="text-content-muted">{{ t('mobile.noRecentLogs') }}</p>
      <RouterLink class="min-h-11 inline-flex items-center" :to="{ name: 'mobile-resources' }">
        {{ t('mobile.chooseContainer') }}
      </RouterLink>
    </template>
    <RouterLink
      v-for="entry in entries"
      :key="JSON.stringify([entry.hostId, entry.id])"
      :to="{ name: 'host-container-logs', params: { hostId: entry.hostId, id: entry.id } }"
      class="app-card min-h-11 flex items-center justify-between gap-3 p-3 text-content-body"
    >
      <span class="min-w-0">
        <strong class="block truncate">{{ entry.name }}</strong>
        <span class="block truncate text-sm text-content-muted">{{ entry.hostId }}</span>
      </span>
      <span class="i-carbon-chevron-right shrink-0" aria-hidden="true" />
    </RouterLink>
  </section>
</template>
