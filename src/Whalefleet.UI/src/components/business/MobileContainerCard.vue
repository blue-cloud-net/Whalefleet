<script setup lang="ts">
import { computed } from 'vue'
import ContainerRowActions from '@/components/business/ContainerRowActions.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import { describePorts } from '@/utils/container-status'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import type { ContainerHealthSummary, ContainerSummary } from '@/types/api'

const props = defineProps<{
  row: ContainerSummary
  health?: ContainerHealthSummary
  imageUpdate?: boolean
  selecting?: boolean
  selected?: boolean
  busy?: boolean
}>()

const emit = defineEmits<{
  open: []
  toggle: []
  action: [key: ContainerRowActionKey]
}>()

const ports = computed(() => describePorts(props.row.ports))
</script>

<template>
  <article
    class="mobile-container-card app-card"
    :class="{ 'is-selected': selected }"
    :data-mobile-container-id="row.id"
  >
    <label v-if="selecting" class="min-h-11 min-w-11 grid place-items-center">
      <input type="checkbox" :aria-label="row.name" :checked="selected" @change="emit('toggle')" />
    </label>
    <button
      type="button"
      class="min-w-0 flex-1 grid self-stretch content-center gap-1 text-left"
      :aria-pressed="selecting ? !!selected : undefined"
      @click="selecting ? emit('toggle') : emit('open')"
    >
      <span class="flex min-w-0 items-center gap-2">
        <strong class="min-w-0 truncate flex-1" :title="row.name">{{ row.name }}</strong>
        <ContainerStatusBadge :status="row.state" :health="health?.healthStatus" :dot="false" />
      </span>
      <span class="truncate text-sm text-content-muted" :title="row.image">
        {{ row.image }}
        <span v-if="imageUpdate" class="ml-1 text-status-warn">{{ $t('container.imageUpdate.available') }}</span>
      </span>
      <span v-if="ports.length" class="truncate text-xs text-content-muted" :title="ports.map((port) => port.text).join(' · ')">
        {{ ports.map((port) => port.text).join(' · ') }}
      </span>
    </button>
    <slot v-if="!selecting" name="actions">
      <ContainerRowActions mobile :row="row" :busy="busy" @action="emit('action', $event)" />
    </slot>
  </article>
</template>

<style scoped>
.mobile-container-card {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
  min-height: 88px;
  padding: .625rem;
}

.mobile-container-card.is-selected {
  border-color: rgb(var(--brand-500));
  background: var(--surface-card-hover);
}
</style>
