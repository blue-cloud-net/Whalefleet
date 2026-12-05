<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useContainerIdentity } from '@/composables/useContainerIdentity'

const TerminalView = defineAsyncComponent(() => import('@/views/ContainerTerminalView.vue'))

const { t } = useI18n()
const route = useRoute()
const mobile = useMobileLayout()
const hostId = computed(() => String(route.params.hostId ?? ''))
const id = computed(() => String(route.params.id ?? ''))
const identity = useContainerIdentity(hostId, id, mobile)
const isTerminal = computed(() => route.name === 'host-container-terminal')
const terminalMounted = ref(false)

watch(isTerminal, (active) => {
  if (active || !mobile.value) terminalMounted.value = active
}, { immediate: true })

const tabs = [
  { name: 'host-container-inspect', title: 'mobile.overview' },
  { name: 'host-container-logs', title: 'mobile.logs' },
  { name: 'host-container-terminal', title: 'mobile.terminal' },
  { name: 'host-container-files', title: 'mobile.files' }
]
</script>

<template>
  <div :class="{ 'mobile-container-detail': mobile }">
    <header v-if="mobile" class="mobile-detail-header">
      <h1 class="truncate text-lg font-semibold" :title="identity?.name ?? id">
        {{ identity?.name ?? id }}
      </h1>
      <nav class="mobile-detail-tabs" :aria-label="t('mobile.containerDetail')">
        <RouterLink v-for="tab in tabs" :key="tab.name" :to="{ name: tab.name, params: { hostId, id } }">
          {{ t(tab.title) }}
        </RouterLink>
      </nav>
    </header>
    <TerminalView v-if="terminalMounted" v-show="isTerminal" :active="isTerminal" :embedded="mobile" />
    <RouterView v-if="!isTerminal" />
  </div>
</template>

<style scoped>
.mobile-detail-header {
  display: grid;
  gap: .5rem;
  margin-block-end: .75rem;
}

.mobile-detail-tabs {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  background: var(--surface-card);
  border-block-end: 1px solid var(--border-subtle);
}

.mobile-detail-tabs a {
  min-height: 44px;
  display: grid;
  place-items: center;
  color: rgb(var(--text-body));
  font-size: .875rem;
  text-decoration: none;
}

.mobile-detail-tabs a[aria-current="page"] {
  color: var(--el-color-primary);
  box-shadow: inset 0 -2px rgb(var(--brand-500));
  font-weight: 650;
}
</style>
