<script setup lang="ts">
import { computed, nextTick, onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useVirtualRows } from '@/composables/useVirtualRows'
import MobileContainerCard from '@/components/business/MobileContainerCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import { mobileContainerMessages } from '@/components/business/mobile-container-messages'
import { PAGE_SIZE_ALL, PAGE_SIZE_OPTIONS } from '@/stores/preferences'
import type { ContainerSortField, ContainerStateFilter } from '@/api/container'
import type { ContainerGrouping, ComposeGroup } from '@/utils/container-grouping'
import type { ContainerAction } from '@/utils/container-actions'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import type { ContainerHealthSummary, ContainerImageUpdateResult, ContainerSummary } from '@/types/api'

type Filter = { search: string; label: string; state: ContainerStateFilter; sortField: ContainerSortField | null; sortOrder: 'asc' | 'desc'; pageSize: number }
type ListRow = { kind: 'container'; row: ContainerSummary; group?: string } | { kind: 'group'; group: ComposeGroup<ContainerSummary> }

const props = defineProps<{
  hostId: string
  filter: Filter
  stateItems: { key: ContainerStateFilter; label: string; count: number }[]
  loading: boolean
  error: string | null
  emptyDescription: string
  total: number
  pageIndex: number
  pageCount: number
  grouping: ContainerGrouping<ContainerSummary>
  grouped: boolean
  collapsed: ReadonlySet<string>
  selecting: boolean
  batchBusy: boolean
  selected: ContainerSummary[]
  busyIds: ReadonlySet<string>
  busyProjects: ReadonlySet<string>
  health: Record<string, ContainerHealthSummary>
  imageUpdates: Record<string, ContainerImageUpdateResult>
  batchReason: (action: ContainerAction) => string | undefined
}>()

const emit = defineEmits<{
  apply: [filter: Filter]
  refresh: []
  create: []
  imageUpdates: []
  changeView: []
  selectMode: [active: boolean]
  selection: [rows: ContainerSummary[]]
  page: [index: number]
  open: [row: ContainerSummary]
  action: [key: ContainerRowActionKey, row: ContainerSummary]
  batch: [action: ContainerAction]
  visibleRows: [rows: ContainerSummary[]]
  toggleGroup: [group: string, expanded: boolean]
  openGroup: [project: string]
  stopGroup: [project: string]
  filterOpen: [open: boolean]
}>()

const { t } = useI18n({ useScope: 'global' })
const { t: tMobile } = useI18n({ useScope: 'local', messages: mobileContainerMessages })
const filterOpen = ref(false)
watch(filterOpen, (value) => emit('filterOpen', value))
const draft = ref<Filter>({ ...props.filter })
const sorts = [
  ['name', 'container.col.name'], ['image', 'container.col.image'],
  ['state', 'container.col.state'], ['created', 'container.col.created']
] as const
const sortValue = computed({
  get: () => draft.value.sortField ? `${draft.value.sortField}:${draft.value.sortOrder}` : '',
  set: (value: string) => {
    const [field, direction] = value.split(':')
    draft.value.sortField = sorts.find(([key]) => field === key)?.[0] ?? null
    draft.value.sortOrder = direction === 'asc' ? 'asc' : 'desc'
  }
})
const summary = computed(() => [
  props.filter.state === 'all' ? '' : props.stateItems.find((item) => item.key === props.filter.state)?.label,
  props.filter.search, props.filter.label
].filter(Boolean).join(' · '))
const actionNotice = ref('')
watch(() => props.selected, () => { actionNotice.value = '' })
const selectedIds = computed(() => new Set(props.selected.map((row) => row.id)))
const batchPrimary = [
  ['start', 'container.action.start'], ['stop', 'container.action.stop'], ['remove', 'container.action.remove']
] as const
const batchOverflow = [
  ['restart', 'container.action.restart'], ['pause', 'container.action.pause'],
  ['resume', 'container.action.resume'], ['kill', 'container.action.kill']
] as const

function openFilters() {
  draft.value = { ...props.filter }
  filterOpen.value = true
}

function applyFilter() {
  filterOpen.value = false
  emit('apply', draft.value)
}

function clearFilters() {
  emit('apply', { ...props.filter, search: '', label: '', state: 'all' })
}

function runBatch(action: ContainerAction) {
  actionNotice.value = props.batchReason(action) ?? ''
  if (!actionNotice.value) emit('batch', action)
}

function toggleRows(rows: ContainerSummary[]) {
  const rowIds = new Set(rows.map(({ id }) => id))
  const rest = props.selected.filter(({ id }) => !rowIds.has(id))
  emit('selection', rows.every(({ id }) => selectedIds.value.has(id)) ? rest : [...rest, ...rows])
}

function groupChecked(group: ComposeGroup<ContainerSummary>): boolean {
  return group.children.every(({ id }) => selectedIds.value.has(id))
}

const rows = computed<ListRow[]>(() => [
  ...props.grouping.standalone.map((row): ListRow => ({ kind: 'container', row })),
  ...props.grouping.groups.flatMap((group): ListRow[] => [
    { kind: 'group', group },
    ...(props.collapsed.has(group.key) ? [] :
      group.children.map((row): ListRow => ({ kind: 'container', row, group: group.key })))
  ])
])
const virtual = computed(() => props.filter.pageSize === PAGE_SIZE_ALL)
const rowHeight = 96
const height = ref(570)
const viewport = ref<HTMLElement>()
let observer: ResizeObserver | undefined
const scroller = useVirtualRows({ rowHeight, viewportHeight: height, estimatedRowHeight: () => null, overscan: 4 })
const { view } = scroller

watch(viewport, (element) => {
  observer?.disconnect()
  if (!element) return
  const measure = () => {
    height.value = element.clientHeight || 570
    scroller.onScroll(element.scrollTop)
  }
  measure()
  if (typeof ResizeObserver === 'function') {
    observer = new ResizeObserver(measure)
    observer.observe(element)
  }
}, { flush: 'post' })
onScopeDispose(() => observer?.disconnect())

watch(() => rows.value.length, (length) => scroller.reset(length), { immediate: true })
const renderedRows = computed(() => virtual.value ? rows.value.slice(view.value.startIndex, view.value.endIndex) : rows.value)
watch(renderedRows, (items) => {
  emit('visibleRows', items.flatMap((item) => item.kind === 'container' ? [item.row] : []))
}, { immediate: true })

function scrollTo(id?: string) {
  const container = viewport.value
  if (!container) return
  const index = rows.value.findIndex((item) => item.kind === 'container' && item.row.id === id)
  if (virtual.value) {
    container.scrollTop = Math.max(0, index) * rowHeight
    scroller.onScroll(container.scrollTop)
    return
  }
  if (id && index >= 0) {
    const anchor = Array.from(container.querySelectorAll<HTMLElement>('[data-mobile-container-id]'))
      .find((node) => node.dataset.mobileContainerId === id)
    anchor?.scrollIntoView({ block: 'start' })
  } else {
    container.closest('main')?.scrollTo({ top: 0 })
  }
}

function firstVisibleId() {
  const container = viewport.value
  if (virtual.value) {
    const first = Math.floor(scroller.scrollTop.value / rowHeight)
    const visible = rows.value.slice(first).find((row) => row.kind === 'container')
    return visible?.kind === 'container' ? visible.row.id : undefined
  }

  const top = container?.closest('main')?.getBoundingClientRect().top ?? 0
  return Array.from(container?.querySelectorAll<HTMLElement>('[data-mobile-container-id]') ?? [])
    .find((node) => node.getBoundingClientRect().bottom > top)?.dataset.mobileContainerId
}

watch(() => props.pageIndex, () => void nextTick(() => scrollTo()))
defineExpose({ scrollTo, firstVisibleId })
</script>

<template>
  <section class="mobile-containers" :aria-label="t('nav.containers')" :aria-busy="loading">
    <header class="flex items-center justify-between gap-2 min-w-0">
      <div v-if="selecting" aria-live="polite" class="min-w-0">
        <div class="font-semibold">{{ t('common.selected', { count: selected.length }) }}</div>
        <div class="text-xs text-content-muted truncate" :title="hostId">{{ hostId }}</div>
      </div>
      <h1 v-else class="min-w-0">
        <span class="font-semibold text-xl">{{ t('nav.containers') }}</span>
        <span class="block truncate text-xs text-content-muted" :title="hostId">{{ hostId }}</span>
      </h1>
      <button v-if="selecting" type="button" class="touch-button" :disabled="batchBusy" @click="emit('selectMode', false)">
        {{ tMobile('mobileContainers.exit') }}
      </button>
      <el-dropdown v-else trigger="click" :persistent="false">
        <button type="button" class="touch-button size-11" :aria-label="tMobile('mobileContainers.pageActions')">
          <span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" />
        </button>
        <template #dropdown>
          <el-dropdown-menu>
            <el-dropdown-item class="!min-h-11" @click="emit('create')">{{ t('container.action.create') }}</el-dropdown-item>
            <el-dropdown-item class="!min-h-11" :disabled="loading" @click="emit('refresh')">{{ t('common.refresh') }}</el-dropdown-item>
            <el-dropdown-item class="!min-h-11" @click="emit('changeView')">{{ t(grouped ? 'container.view.list' : 'container.view.group') }}</el-dropdown-item>
            <el-dropdown-item class="!min-h-11" :disabled="total === 0" @click="emit('selectMode', true)">{{ tMobile('mobileContainers.batch') }}</el-dropdown-item>
            <el-dropdown-item class="!min-h-11" @click="emit('imageUpdates')">{{ t('container.imageUpdate.center') }}</el-dropdown-item>
          </el-dropdown-menu>
        </template>
      </el-dropdown>
    </header>

    <div v-if="!selecting && !error" class="flex min-w-0 items-center justify-between gap-2">
      <button type="button" class="touch-button shrink-0" @click="openFilters">
        <span class="i-carbon-filter" aria-hidden="true" />{{ tMobile('mobileContainers.filters') }}
      </button>
      <span v-if="summary" class="truncate min-w-0 text-sm text-content-muted" :title="summary">{{ summary }}</span>
      <span class="shrink-0 text-sm text-content-muted" role="status">{{ tMobile('mobileContainers.results', { count: total }) }}</span>
    </div>

    <p v-if="loading && rows.length === 0" role="status" class="app-card p-4">{{ t('common.loading') }}</p>
    <EmptyState v-else-if="error" tone="error" compact :description="error">
      <button class="touch-button" type="button" @click="emit('refresh')">{{ t('common.retry') }}</button>
    </EmptyState>
    <EmptyState v-else-if="rows.length === 0" compact :description="emptyDescription">
      <button v-if="summary" type="button" class="touch-button" @click="clearFilters">{{ tMobile('mobileContainers.clear') }}</button>
      <button v-else type="button" class="touch-button" @click="emit('create')">{{ t('container.action.create') }}</button>
    </EmptyState>
    <div
      v-else
      ref="viewport"
      :class="{ 'mobile-container-window': virtual }"
      :style="virtual ? { '--container-card-step': `${rowHeight}px` } : undefined"
      :tabindex="virtual ? 0 : undefined"
      @scroll.passive="scroller.onScroll(($event.currentTarget as HTMLElement).scrollTop)"
    >
      <div v-if="virtual" aria-hidden="true" :style="{ height: `${view.offsetY}px` }" />
      <div
        v-for="item in renderedRows"
        :key="item.kind === 'group' ? `group:${item.group.key}` : item.row.id"
        class="mobile-container-item"
        :class="{ 'is-group': item.kind === 'group', 'is-group-member': item.kind === 'container' && item.group }"
      >
        <MobileContainerCard
          v-if="item.kind === 'container'"
          :row="item.row"
          :health="health[item.row.id]"
          :image-update="imageUpdates[item.row.id]?.state === 'available'"
          :selecting="selecting"
          :selected="selectedIds.has(item.row.id)"
          :busy="busyIds.has(item.row.id)"
          @open="emit('open', item.row)"
          @toggle="toggleRows([item.row])"
          @action="emit('action', $event, item.row)"
        />
        <div v-else class="app-card flex items-center min-w-0 min-h-14 gap-2 px-2 w-full">
          <label v-if="selecting" class="min-h-11 min-w-11 grid place-items-center">
            <input type="checkbox" :checked="groupChecked(item.group)" :indeterminate="!groupChecked(item.group) && item.group.children.some(({ id }) => selectedIds.has(id))" :aria-label="item.group.project" @change="toggleRows(item.group.children)" />
          </label>
          <button
            type="button"
            class="min-h-11 min-w-0 flex-1 flex items-center gap-2 text-left"
            :aria-expanded="!collapsed.has(item.group.key)"
            @click="emit('toggleGroup', item.group.key, collapsed.has(item.group.key))"
          >
            <span :class="collapsed.has(item.group.key) ? 'i-carbon-chevron-right' : 'i-carbon-chevron-down'" aria-hidden="true" />
            <span class="min-w-0">
              <strong class="block truncate">{{ item.group.project }}</strong>
              <span class="text-xs text-content-muted">{{ t('container.group.runningOf', { running: item.group.running, total: item.group.total }) }}</span>
            </span>
          </button>
          <el-dropdown v-if="!selecting" trigger="click" :persistent="false">
            <button type="button" class="touch-button size-11" :aria-label="`${item.group.project}: ${t('container.action.more')}`"><span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" /></button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item class="!min-h-11" @click="emit('openGroup', item.group.project)">{{ t('container.group.action.detail') }}</el-dropdown-item>
                <el-dropdown-item class="!min-h-11" :disabled="busyProjects.has(item.group.project) || item.group.running === 0" @click="emit('stopGroup', item.group.project)">{{ t('container.group.action.stop') }}</el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
        </div>
      </div>
      <div v-if="virtual" aria-hidden="true" :style="{ height: `${Math.max(0, view.totalHeight - view.endIndex * rowHeight)}px` }" />
    </div>

    <nav v-if="!virtual && total && !error" :aria-label="t('common.pageSize')" class="flex items-center justify-center gap-2">
      <button type="button" class="touch-button size-11" :aria-label="t('common.prev')" :disabled="loading || pageIndex === 0" @click="emit('page', pageIndex - 1)">
        <span class="i-carbon-chevron-left" aria-hidden="true" />
      </button>
      <span aria-live="polite">{{ tMobile('mobileContainers.page', { page: pageIndex + 1 }) }}</span>
      <button type="button" class="touch-button size-11" :aria-label="t('common.next')" :disabled="loading || pageIndex + 1 >= pageCount" @click="emit('page', pageIndex + 1)">
        <span class="i-carbon-chevron-right" aria-hidden="true" />
      </button>
    </nav>

    <footer v-if="selecting" class="mobile-container-actions">
      <p v-if="actionNotice" class="basis-full text-center text-sm text-content-muted" role="status">{{ actionNotice }}</p>
      <button v-for="[action, label] in batchPrimary" :key="action" type="button" class="touch-button" :class="{ 'text-status-down': action === 'remove' }" :aria-disabled="!!batchReason(action)" :title="batchReason(action)" @click="runBatch(action)">
        {{ t(label) }}
      </button>
      <el-dropdown trigger="click" :persistent="false">
        <button type="button" class="touch-button" :aria-label="t('container.action.more')">{{ t('container.action.more') }}</button>
        <template #dropdown>
          <el-dropdown-menu>
            <el-dropdown-item v-for="[action, label] in batchOverflow" :key="action" class="!min-h-11" :disabled="!!batchReason(action)" @click="runBatch(action)">{{ t(label) }}</el-dropdown-item>
          </el-dropdown-menu>
        </template>
      </el-dropdown>
    </footer>

    <el-dialog v-model="filterOpen" :title="tMobile('mobileContainers.filters')" fullscreen append-to-body>
      <form class="grid gap-4" @submit.prevent="applyFilter">
        <label class="grid gap-1">
          {{ t('common.search') }}
          <input v-model="draft.search" class="touch-button w-full" type="search" :placeholder="t('container.search.placeholder')" />
        </label>
        <label class="grid gap-1">
          {{ t('container.filter.label') }}
          <input v-model="draft.label" class="touch-button w-full" type="search" />
        </label>
        <fieldset class="grid grid-cols-2 gap-2">
          <legend class="mb-1">{{ t('container.col.state') }}</legend>
          <label v-for="item in stateItems" :key="item.key" class="touch-button">
            <input v-model="draft.state" type="radio" name="mobile-container-state" :value="item.key" />
            {{ item.label }} {{ item.count }}
          </label>
        </fieldset>
        <label class="grid gap-1">
          {{ tMobile('mobileContainers.sort') }}
          <select v-model="sortValue" class="touch-button">
            <option value="">{{ tMobile('mobileContainers.defaultOrder') }}</option>
            <template v-for="[key, label] in sorts" :key="key">
              <option :value="`${key}:asc`">{{ tMobile('mobileContainers.ascending', { field: t(label) }) }}</option>
              <option :value="`${key}:desc`">{{ tMobile('mobileContainers.descending', { field: t(label) }) }}</option>
            </template>
          </select>
        </label>
        <label class="grid gap-1">
          {{ t('common.pageSize') }}
          <select v-model.number="draft.pageSize" class="touch-button">
            <option v-for="size in PAGE_SIZE_OPTIONS" :key="size" :value="size">{{ t('common.pageSizeOption', { size }) }}</option>
            <option :value="PAGE_SIZE_ALL">{{ t('common.pageSizeAll') }}</option>
          </select>
        </label>
        <div class="flex justify-end gap-2">
          <button type="button" class="touch-button" @click="filterOpen = false">{{ t('common.cancel') }}</button>
          <button type="submit" class="touch-button touch-primary">{{ tMobile('mobileContainers.apply') }}</button>
        </div>
      </form>
    </el-dialog>
  </section>
</template>

<style scoped>
.mobile-containers {
  display: grid;
  gap: .75rem;
  min-width: 0;
}
.touch-button {
  display: inline-flex;
  min-height: 44px;
  justify-content: center;
  align-items: center;
  gap: .35rem;
  padding: .35rem .65rem;
  border: 1px solid var(--border-subtle);
  border-radius: .5rem;
  background: var(--surface-card);
  color: rgb(var(--text-body));
}
.touch-button:disabled,
.touch-button[aria-disabled="true"] { opacity: .55; }
.touch-button.text-status-down { color: rgb(var(--status-down)); }
.touch-primary {
  background: var(--el-color-primary);
  color: var(--el-color-white);
}
.mobile-container-item { margin-bottom: .5rem; }
.mobile-container-item.is-group-member { padding-inline-start: .5rem; }
.mobile-container-window {
  height: min(68dvh, 42rem);
  overflow-y: auto;
}
.mobile-container-window .mobile-container-item {
  box-sizing: border-box;
  display: flex;
  align-items: stretch;
  height: var(--container-card-step);
  margin-bottom: 0;
  padding-bottom: .5rem;
}
.mobile-container-window .mobile-container-item > :first-child { width: 100%; }
.mobile-container-actions {
  position: fixed;
  z-index: 5;
  inset: auto env(safe-area-inset-right) 0 env(safe-area-inset-left);
  display: flex;
  justify-content: center;
  gap: .25rem;
  flex-wrap: wrap;
  padding: .5rem .25rem calc(.5rem + env(safe-area-inset-bottom));
  border-top: 1px solid var(--border-subtle);
  background: var(--surface-card);
}
.mobile-containers:has(.mobile-container-actions) {
  padding-bottom: calc(5.5rem + env(safe-area-inset-bottom));
}
</style>
