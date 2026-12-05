<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import MobileResourceMenu, { type MobileResourceAction } from './MobileResourceMenu.vue'

defineProps<{
  title: string
  actions: MobileResourceAction[]
  selecting?: boolean
  selected?: boolean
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
      <span v-if="selecting" class="mobile-resource-check" aria-hidden="true">
        <span v-if="selected" class="i-carbon-checkmark" />
      </span>
      <span class="min-w-0 flex-1">
        <span class="block break-all font-semibold">{{ title }}</span>
        <span class="mt-1 flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-content-muted">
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
  align-items: center;
  min-width: 0;
  gap: .25rem;
  padding: .375rem;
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
  padding: .375rem;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: inherit;
  text-align: start;
}
.mobile-resource-body:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
}
.mobile-resource-check {
  display: grid;
  place-items: center;
  width: 1.25rem;
  height: 1.25rem;
  flex: none;
  border: 1px solid var(--border-strong);
  border-radius: var(--radius-sm);
}
</style>
