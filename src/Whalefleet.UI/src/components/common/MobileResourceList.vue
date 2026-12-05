<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import MobileResourceMenu, { type MobileResourceAction } from './MobileResourceMenu.vue'

interface FilterChoice {
  value: string
  label: string
}

const props = defineProps<{
  title: string
  subsection?: boolean
  totalLabel: string
  actions: MobileResourceAction[]
  search?: string
  searchPlaceholder?: string
  filterLabel?: string
  filterValue?: string
  filterChoices?: FilterChoice[]
  loading?: boolean
  error?: string | null
  empty?: string
  pageIndex?: number
  pageCount?: number
  selecting?: boolean
  selectedCount?: number
  batchAction?: MobileResourceAction
}>()

const emit = defineEmits<{
  apply: [search: string, value: string]
  retry: []
  'change-page': [index: number]
  'exit-selection': []
  'enter-selection': []
}>()

const { t } = useI18n()
const { t: local } = useI18n({
  useScope: 'local',
  messages: {
    'zh-CN': { filter: '筛选', sort: '排序', apply: '应用', exit: '退出选择', select: '批量选择' },
    'en-US': { filter: 'Filter', sort: 'Sort', apply: 'Apply', exit: 'Exit selection', select: 'Select items' }
  }
})

const filterOpen = ref(false)
useHideMobileBottomBar(() => filterOpen.value || !!props.selecting)
const pageActions = computed(() => props.batchAction && !props.selecting
  ? [...props.actions, { label: local('select'), run: () => emit('enter-selection') }]
  : props.actions)
const draftSearch = ref('')
const draftChoice = ref('')

function openFilter() {
  draftSearch.value = props.search ?? ''
  draftChoice.value = props.filterValue ?? ''
  filterOpen.value = true
}

function submit() {
  filterOpen.value = false
  if (draftSearch.value.trim() === (props.search ?? '').trim() && draftChoice.value === (props.filterValue ?? '')) return
  emit('apply', draftSearch.value.trim(), draftChoice.value)
}
</script>

<template>
  <section class="mobile-resource-list" :aria-label="title">
    <div class="mobile-resource-heading">
      <component :is="subsection ? 'h2' : 'h1'" class="min-w-0 flex-1 break-words font-semibold" :class="subsection ? 'text-base' : 'text-xl'">{{ title }}</component>
      <MobileResourceMenu v-if="pageActions.length" :label="t('common.actions')" :actions="pageActions" />
    </div>
    <div v-if="selecting" class="mobile-resource-toolbar">
      <span>{{ t('common.selected', { count: selectedCount ?? 0 }) }}</span>
      <button class="mobile-text-button" type="button" @click="$emit('exit-selection')">{{ local('exit') }}</button>
    </div>
    <div v-else class="mobile-resource-toolbar">
      <button v-if="search !== undefined || filterChoices?.length" class="mobile-text-button" type="button" @click="openFilter">
        <span class="i-carbon-filter" aria-hidden="true" />{{ local('filter') }}
      </button>
      <span v-if="search || filterValue" class="mobile-filter-summary truncate">
        {{ [search, filterValue ? filterChoices?.find((choice) => choice.value === filterValue)?.label : ''].filter(Boolean).join(' · ') }}
      </span>
      <span class="ml-auto shrink-0 text-xs text-content-muted">{{ totalLabel }}</span>
    </div>
    <div v-if="error" role="alert" class="app-card p-4">
      <p class="break-words">{{ error }}</p>
      <button type="button" class="mobile-text-button mt-2" @click="$emit('retry')">{{ t('common.retry') }}</button>
    </div>
    <p v-else-if="loading" class="app-card p-4" role="status">{{ t('common.loading') }}</p>
    <p v-else-if="empty" class="app-card p-4" role="status">{{ empty }}</p>
    <slot v-else />

    <div v-if="!error && pageCount !== undefined && pageCount > 1 && pageIndex !== undefined" class="mobile-resource-pager">
      <button type="button" class="mobile-text-button" :disabled="loading || pageIndex === 0" @click="$emit('change-page', pageIndex - 1)">
        {{ t('common.prev') }}
      </button>
      <span aria-live="polite">{{ pageIndex + 1 }} / {{ pageCount }}</span>
      <button type="button" class="mobile-text-button" :disabled="loading || pageIndex + 1 >= pageCount" @click="$emit('change-page', pageIndex + 1)">
        {{ t('common.next') }}
      </button>
    </div>
    <div v-if="selecting && batchAction" class="mobile-resource-batch">
      <button type="button" class="mobile-text-button" :class="{ 'text-status-down': batchAction.danger }" :disabled="batchAction.disabled" @click="batchAction.run()">
        {{ batchAction.label }}
      </button>
    </div>
    <el-drawer v-model="filterOpen" :title="local('filter')" direction="btt" size="auto">
      <form class="grid gap-3" @submit.prevent="submit">
        <label v-if="search !== undefined" class="grid gap-1">
          <span>{{ t('common.search') }}</span>
          <input v-model="draftSearch" type="search" class="mobile-filter-input" :placeholder="searchPlaceholder" />
        </label>
        <label v-if="filterChoices?.length" class="grid gap-1">
          <span>{{ filterLabel ?? local('sort') }}</span>
          <select v-model="draftChoice" class="mobile-filter-input">
            <option v-for="choice in filterChoices" :key="choice.value" :value="choice.value">{{ choice.label }}</option>
          </select>
        </label>
        <div class="flex justify-end gap-2">
          <button type="button" class="mobile-text-button" @click="filterOpen = false">{{ t('common.cancel') }}</button>
          <button type="submit" class="mobile-text-button">{{ local('apply') }}</button>
        </div>
      </form>
    </el-drawer>
  </section>
</template>

<style scoped>
.mobile-resource-list {
  display: grid;
  gap: .625rem;
}
.mobile-resource-heading, .mobile-resource-toolbar, .mobile-resource-pager {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  min-width: 0;
}
.mobile-resource-pager {
  justify-content: center;
}
.mobile-filter-summary {
  color: rgb(var(--text-muted));
  font-size: .75rem;
}
.mobile-text-button, .mobile-filter-input {
  min-height: 44px;
  padding-inline: .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
}
.mobile-text-button {
  display: inline-flex;
  align-items: center;
  gap: .375rem;
}
.mobile-text-button:disabled {
  opacity: .5;
}
.mobile-resource-batch {
  position: sticky;
  inset-block-end: 0;
  display: flex;
  justify-content: flex-end;
  padding: .375rem;
  background: var(--surface-page);
}
</style>
