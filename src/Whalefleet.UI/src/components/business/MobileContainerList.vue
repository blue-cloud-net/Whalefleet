<script setup lang="ts">
import { computed, nextTick, onScopeDispose, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useVirtualRows } from '@/composables/useVirtualRows'
import MobileContainerCard from '@/components/business/MobileContainerCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import { PAGE_SIZE_ALL, PAGE_SIZE_OPTIONS } from '@/stores/preferences'
import type { ContainerSortField, ContainerStateFilter } from '@/api/container'
import type { ContainerGrouping, ComposeGroup } from '@/utils/container-grouping'
import type { ContainerAction } from '@/utils/container-actions'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import type { ContainerHealthSummary, ContainerImageUpdateResult, ContainerSummary } from '@/types/api'

/**
 * 手机端的**容器列表**（0.20.0 移动端适配，任务 A4 / A5）。
 *
 * ## 页头只有两个入口
 *
 * - **一个「筛选」**：搜索 / 状态 / 标签 / 排序全在面板里；
 * - **一个页面级 `⋯`**：新建、刷新、列表↔分组切换、批量选择。
 *
 * 页头上**没有**常驻的搜索框、状态 chips、刷新按钮——它们在手机上会把
 * 390px 宽的页头塞满，真正要读的东西（条件摘要 + 命中数）反而被挤掉。
 *
 * ## 条件摘要与命中数是**两件事**
 *
 * - 摘要：用户**已经启用**了哪些条件（单行省略）；
 * - 命中数：**服务端**返回的命中条数（与分页同源）。
 *
 * ⚠️ 命中数不能用「本页渲染了几条」顶替：分页时那是 20，
 * 而用户问的是「这台主机上一共命中多少」。
 *
 * ## 「取消」不查询
 *
 * 筛选面板里的改动先落在草稿上，只有「应用」才写回共用查询；
 * 「取消」直接丢掉草稿——面板开着时列表仍是原条件。
 */
type Filter = {
  search: string
  label: string
  state: ContainerStateFilter
  sortField: ContainerSortField | null
  sortOrder: 'asc' | 'desc'
  pageSize: number
}

/** 列表行：容器行或组行（一个 Compose 项目）。 */
type ListRow =
  | { kind: 'container'; row: ContainerSummary; group?: string }
  | { kind: 'group'; group: ComposeGroup<ContainerSummary> }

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

/* ==================================================================
 * 筛选面板
 * ================================================================== */

const filterOpen = ref(false)

watch(filterOpen, (value) => emit('filterOpen', value))

/**
 * 面板里的**草稿**。
 *
 * ⚠️ 草稿与「已应用的条件」是两份：草稿改到一半时列表仍是原条件，
 * 只有点「应用」才写回。
 */
const draft = ref<Filter>({ ...props.filter })

/** 可选排序字段（与桌面表头的排序字段一致）。 */
const sorts = [
  ['name', 'container.col.name'],
  ['image', 'container.col.image'],
  ['state', 'container.col.state'],
  ['created', 'container.col.created']
] as const

/** 排序下拉的读写适配（一个字段 + 一个方向）。 */
const sortValue = computed({
  get: () => (draft.value.sortField ? `${draft.value.sortField}:${draft.value.sortOrder}` : ''),
  set: (value: string) => {
    const [field, direction] = value.split(':')
    draft.value.sortField = sorts.find(([key]) => field === key)?.[0] ?? null
    draft.value.sortOrder = direction === 'asc' ? 'asc' : 'desc'
  }
})

/** 打开面板：草稿回到「当前已应用的条件」。 */
function openFilters(): void {
  draft.value = { ...props.filter }
  filterOpen.value = true
}

/** 应用：把草稿写回共用查询（**唯一**会触发查询的入口）。 */
function applyFilter(): void {
  filterOpen.value = false
  emit('apply', { ...draft.value })
}

/** 取消：**不查询**，丢掉草稿，保留原条件。 */
function cancelFilter(): void {
  filterOpen.value = false
}

/** 清空筛选（空态里的出口）。 */
function clearFilters(): void {
  emit('apply', { ...props.filter, search: '', label: '', state: 'all' })
}

/* ==================================================================
 * 条件摘要与命中数
 * ================================================================== */

/** 当前状态档位的文案（与服务端计数同源）。 */
const stateLabel = computed(
  () => props.stateItems.find((item) => item.key === props.filter.state)?.label ?? ''
)

/**
 * **已启用条件**的单行摘要。
 *
 * ⚠️ 只放「用户自己改过」的东西 + 当前状态档位：
 * 摘要回答的是「我现在在看哪一类」，不是「这个页面有什么」。
 */
const summary = computed(() => {
  const parts: string[] = []

  if (props.grouped) parts.push(t('mobile.containers.summary.grouped'))
  if (props.filter.pageSize === PAGE_SIZE_ALL) parts.push(t('mobile.containers.summary.allMode'))

  parts.push(stateLabel.value)

  const label = props.filter.label.trim()
  if (label) parts.push(t('mobile.containers.summary.label', { value: label }))

  const search = props.filter.search.trim()
  if (search) parts.push(t('mobile.containers.summary.search', { value: search }))

  return parts.filter(Boolean).join(' · ')
})

/**
 * **已启用条件的个数**（筛选入口上的角标）。
 *
 * ⚠️ 状态档位的「全部」不算条件——它是默认值，
 * 否则列表永远挂着一个「1」，用户会以为有条件生效了。
 */
const appliedCount = computed(() => {
  let count = 0
  if (props.filter.state !== 'all') count += 1
  if (props.filter.label.trim()) count += 1
  if (props.filter.search.trim()) count += 1
  return count
})

/** 是否带着条件（空态据此决定给「清除筛选」还是「新建容器」）。 */
const hasCondition = computed(() => appliedCount.value > 0)

/* ==================================================================
 * 选择模式
 * ================================================================== */

const actionNotice = ref('')

watch(
  () => props.selected,
  () => {
    actionNotice.value = ''
  }
)

const selectedIds = computed(() => new Set(props.selected.map((row) => row.id)))

/**
 * 切换一批行的选中状态。
 *
 * 全选则取消、全不选则选中——与桌面表格的复选框语义一致。
 */
function toggleRows(rows: ContainerSummary[]): void {
  const rowIds = new Set(rows.map(({ id }) => id))
  const rest = props.selected.filter(({ id }) => !rowIds.has(id))
  emit('selection', rows.every(({ id }) => selectedIds.value.has(id)) ? rest : [...rest, ...rows])
}

/** 组是否**全选**。 */
function groupChecked(group: ComposeGroup<ContainerSummary>): boolean {
  return group.children.length > 0 && group.children.every(({ id }) => selectedIds.value.has(id))
}

/** 组是否**半选**（部分子行被选中）。 */
function groupPartial(group: ComposeGroup<ContainerSummary>): boolean {
  return !groupChecked(group) && group.children.some(({ id }) => selectedIds.value.has(id))
}

/** 批量动作栏上**平铺**的三个（高频 + 破坏性）。 */
const batchPrimary = [
  ['start', 'container.action.start'],
  ['stop', 'container.action.stop'],
  ['remove', 'container.action.remove']
] as const

/** 收进「更多」下拉的四个（低频）。 */
const batchOverflow = [
  ['restart', 'container.action.restart'],
  ['pause', 'container.action.pause'],
  ['resume', 'container.action.resume'],
  ['kill', 'container.action.kill']
] as const

/** 批量动作（不可用时只提示原因，不发请求）。 */
function runBatch(action: ContainerAction): void {
  actionNotice.value = props.batchReason(action) ?? ''
  if (!actionNotice.value) emit('batch', action)
}

/* ==================================================================
 * 行与虚拟窗口
 * ================================================================== */

/**
 * 列表行。
 *
 * ⚠️ 分组模式下**独立容器排在组之前**（与桌面表格一致）：
 * 它们不属于任何项目，不塞进任何组。
 */
const rows = computed<ListRow[]>(() => [
  ...props.grouping.standalone.map((row): ListRow => ({ kind: 'container', row })),
  ...props.grouping.groups.flatMap((group): ListRow[] => [
    { kind: 'group', group },
    ...(props.collapsed.has(group.key)
      ? []
      : group.children.map((row): ListRow => ({ kind: 'container', row, group: group.key })))
  ])
])

/**
 * 「全部」模式（不分页）用**固定行高窗口**。
 *
 * ⚠️ 行高是常量（卡片 88px + 间距 8px = 96px）：
 * 窗口按 `行号 × 行高` 算位置，卡片高度一变位置就整体偏移。
 */
const virtual = computed(() => props.filter.pageSize === PAGE_SIZE_ALL)
const ROW_HEIGHT = 96
const height = ref(570)
const viewport = ref<HTMLElement>()
let observer: ResizeObserver | undefined

const scroller = useVirtualRows({
  rowHeight: ROW_HEIGHT,
  viewportHeight: height,
  estimatedRowHeight: () => null,
  overscan: 4
})
const { view } = scroller

/**
 * 视口高度跟随容器（`68dvh` 之类）。
 *
 * ⚠️ jsdom / 隐藏容器下 `clientHeight` 是 0，此时用兜底值——
 * 否则窗口会算成「一屏 0 行」，列表看起来是空的。
 */
watch(
  viewport,
  (element) => {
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
  },
  { flush: 'post' }
)

onScopeDispose(() => observer?.disconnect())

watch(
  () => rows.value.length,
  (length) => scroller.reset(length),
  { immediate: true }
)

const renderedRows = computed(() =>
  virtual.value ? rows.value.slice(view.value.startIndex, view.value.endIndex) : rows.value
)

/**
 * 把**窗口里可见的容器**报给页面。
 *
 * ⚠️ 这条链路不是可选的：页面靠它统一刷新健康信息与指标订阅集合。
 * 漏报不会报错——只是健康与指标**静默停止更新**（界面上少一列数据）。
 */
watch(
  renderedRows,
  (items) => {
    emit('visibleRows', items.flatMap((item) => (item.kind === 'container' ? [item.row] : [])))
  },
  { immediate: true }
)

/** 滚到某个容器（切回桌面 / 恢复浏览位置时用）。 */
function scrollTo(id?: string): void {
  const container = viewport.value
  if (!container) return

  const index = rows.value.findIndex((item) => item.kind === 'container' && item.row.id === id)

  if (virtual.value) {
    container.scrollTop = Math.max(0, index) * ROW_HEIGHT
    scroller.onScroll(container.scrollTop)
    return
  }

  if (id && index >= 0) {
    const anchor = Array.from(
      container.querySelectorAll<HTMLElement>('[data-mobile-container-id]')
    ).find((node) => node.dataset.mobileContainerId === id)
    anchor?.scrollIntoView({ block: 'start' })
  } else {
    container.closest('main')?.scrollTo({ top: 0 })
  }
}

/** 当前视口里第一个可见容器的 id（切换布局时的滚动锚点）。 */
function firstVisibleId(): string | undefined {
  const container = viewport.value

  if (virtual.value) {
    const first = Math.floor(scroller.scrollTop.value / ROW_HEIGHT)
    const visible = rows.value.slice(first).find((row) => row.kind === 'container')
    return visible?.kind === 'container' ? visible.row.id : undefined
  }

  const top = container?.closest('main')?.getBoundingClientRect().top ?? 0
  return Array.from(container?.querySelectorAll<HTMLElement>('[data-mobile-container-id]') ?? [])
    .find((node) => node.getBoundingClientRect().bottom > top)?.dataset.mobileContainerId
}

watch(
  () => props.pageIndex,
  () => void nextTick(() => scrollTo())
)

defineExpose({ scrollTo, firstVisibleId })
</script>

<template>
  <section class="mobile-containers" :aria-label="t('nav.containers')" :aria-busy="loading">
    <!--
      页头：**一个标题 + 一个 `⋯`**。
      选择模式下换成「已选 N 项 + 退出选择」。
    -->
    <header class="flex items-start justify-between gap-2 min-w-0">
      <div v-if="selecting" aria-live="polite" class="min-w-0">
        <div class="font-semibold">{{ t('common.selected', { count: selected.length }) }}</div>
        <div class="text-xs text-content-muted truncate" :title="hostId">{{ hostId }}</div>
      </div>
      <h1 v-else class="min-w-0">
        <span class="font-semibold text-xl">{{ t('nav.containers') }}</span>
        <span class="block truncate text-xs text-content-muted" :title="hostId">{{ hostId }}</span>
      </h1>

      <div class="flex shrink-0 items-center gap-1.5">
        <!-- 退出选择：页头直接给一个入口（不必先展开菜单）。 -->
        <button
          v-if="selecting"
          type="button"
          class="touch-button"
          :disabled="batchBusy"
          @click="emit('selectMode', false)"
        >
          {{ t('mobile.containers.exit') }}
        </button>

        <!--
          页面级 `⋯`：新建 / 刷新 / 视图切换 / 批量选择。
          ⚠️ 页头上**不再有**常驻的刷新、视图切换与批量按钮——
          它们在手机上会把页头塞满，而这些动作都是低频的。
        -->
        <el-dropdown trigger="click" :persistent="false">
          <button
            type="button"
            class="touch-button size-11"
            :aria-label="t('mobile.containers.pageActions')"
          >
            <span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" />
          </button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item class="!min-h-11" @click="emit('create')">
                {{ t('container.action.create') }}
              </el-dropdown-item>
              <el-dropdown-item class="!min-h-11" :disabled="loading" @click="emit('refresh')">
                {{ t('common.refresh') }}
              </el-dropdown-item>
              <el-dropdown-item class="!min-h-11" @click="emit('changeView')">
                {{ t(grouped ? 'container.view.list' : 'container.view.group') }}
              </el-dropdown-item>
              <el-dropdown-item
                v-if="!selecting"
                class="!min-h-11"
                :disabled="total === 0"
                @click="emit('selectMode', true)"
              >
                {{ t('mobile.containers.batch') }}
              </el-dropdown-item>
              <el-dropdown-item v-else class="!min-h-11" @click="emit('selectMode', false)">
                {{ t('mobile.containers.exit') }}
              </el-dropdown-item>
              <el-dropdown-item class="!min-h-11" @click="emit('imageUpdates')">
                {{ t('container.imageUpdate.center') }}
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </div>
    </header>

    <!--
      列表头：**一个筛选入口 + 一行摘要 + 命中数**。
      ⚠️ 筛选按钮上的角标是**已启用条件的个数**，不是命中数——
      命中数在右边，两者是不同的量。
    -->
    <div v-if="!selecting && !error" class="flex min-w-0 items-center justify-between gap-2">
      <div class="flex shrink-0 items-center gap-1.5">
        <button type="button" class="touch-button" @click="openFilters">
          <span class="i-carbon-filter" aria-hidden="true" />{{ t('mobile.containers.filters') }}
        </button>
        <span v-if="appliedCount" class="app-chip app-tabular bg-surface-sunken text-content-muted ring-line-subtle">{{ appliedCount }}</span>
      </div>
      <span class="truncate min-w-0 text-sm text-content-muted" :title="summary">{{ summary }}</span>
      <span class="shrink-0 text-sm text-content-muted" role="status">
        {{ t('mobile.containers.results', { count: total }) }}
      </span>
    </div>

    <p v-if="loading && rows.length === 0" role="status" class="app-card p-4">
      {{ t('common.loading') }}
    </p>
    <EmptyState v-else-if="error" tone="error" compact :description="error">
      <button class="touch-button" type="button" @click="emit('refresh')">{{ t('common.retry') }}</button>
    </EmptyState>
    <EmptyState v-else-if="rows.length === 0" compact :description="emptyDescription">
      <button v-if="hasCondition" type="button" class="touch-button" @click="clearFilters">
        {{ t('mobile.containers.clear') }}
      </button>
      <button v-else type="button" class="touch-button" @click="emit('create')">
        {{ t('container.action.create') }}
      </button>
    </EmptyState>

    <div
      v-else
      ref="viewport"
      :class="{ 'mobile-container-window': virtual }"
      :style="virtual ? { '--container-card-step': `${ROW_HEIGHT}px` } : undefined"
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

        <!--
          **组行**（一个 Compose 项目）：项目名 + 跨页真实的运行数 + 折叠箭头。
          ⚠️ 组的计数用服务端给的 `total` / `running`（跨页真实），
          不是本页子行数——本页只有当前页的容器。
        -->
        <div v-else class="app-card flex items-center min-w-0 min-h-14 gap-2 px-2 w-full">
          <label v-if="selecting" class="min-h-11 min-w-11 grid place-items-center">
            <input
              type="checkbox"
              :checked="groupChecked(item.group)"
              :indeterminate="groupPartial(item.group)"
              :aria-label="item.group.project"
              @change="toggleRows(item.group.children)"
            />
          </label>
          <button
            type="button"
            class="min-h-11 min-w-0 flex-1 flex items-center gap-2 text-left"
            :aria-expanded="!collapsed.has(item.group.key)"
            @click="emit('toggleGroup', item.group.key, collapsed.has(item.group.key))"
          >
            <span
              :class="collapsed.has(item.group.key) ? 'i-carbon-chevron-right' : 'i-carbon-chevron-down'"
              aria-hidden="true"
            />
            <span class="min-w-0">
              <strong class="block truncate">{{ item.group.project }}</strong>
              <span class="text-xs text-content-muted">
                {{ t('container.group.runningOf', { running: item.group.running, total: item.group.total }) }}
              </span>
            </span>
          </button>
          <el-dropdown v-if="!selecting" trigger="click" :persistent="false">
            <button
              type="button"
              class="touch-button size-11"
              :aria-label="`${item.group.project}: ${t('container.action.more')}`"
            >
              <span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" />
            </button>
            <template #dropdown>
              <el-dropdown-menu>
                <el-dropdown-item class="!min-h-11" @click="emit('openGroup', item.group.project)">
                  {{ t('container.group.action.detail') }}
                </el-dropdown-item>
                <el-dropdown-item
                  class="!min-h-11"
                  :disabled="busyProjects.has(item.group.project) || item.group.running === 0"
                  @click="emit('stopGroup', item.group.project)"
                >
                  {{ t('container.group.action.stop') }}
                </el-dropdown-item>
              </el-dropdown-menu>
            </template>
          </el-dropdown>
        </div>
      </div>

      <div
        v-if="virtual"
        aria-hidden="true"
        :style="{ height: `${Math.max(0, view.totalHeight - view.endIndex * ROW_HEIGHT)}px` }"
      />
    </div>

    <!-- 分页（只在分页模式下出现；「全部」模式不分页）。 -->
    <nav
      v-if="!virtual && total && !error"
      :aria-label="t('common.pageSize')"
      class="flex items-center justify-center gap-2"
    >
      <button
        type="button"
        class="touch-button size-11"
        :aria-label="t('common.prev')"
        :disabled="loading || pageIndex === 0"
        @click="emit('page', pageIndex - 1)"
      >
        <span class="i-carbon-chevron-left" aria-hidden="true" />
      </button>
      <span aria-live="polite">{{ t('mobile.containers.page', { page: pageIndex + 1 }) }}</span>
      <button
        type="button"
        class="touch-button size-11"
        :aria-label="t('common.next')"
        :disabled="loading || pageIndex + 1 >= pageCount"
        @click="emit('page', pageIndex + 1)"
      >
        <span class="i-carbon-chevron-right" aria-hidden="true" />
      </button>
    </nav>

    <!--
      批量操作栏：选择模式下占据一级底栏的位置
      （`useHideMobileBottomBar` 会把应用底栏藏起来）。
    -->
    <footer v-if="selecting" class="mobile-container-actions">
      <p v-if="actionNotice" class="basis-full text-center text-sm text-content-muted" role="status">
        {{ actionNotice }}
      </p>
      <button
        v-for="[action, label] in batchPrimary"
        :key="action"
        type="button"
        class="touch-button"
        :class="{ 'text-status-down': action === 'remove' }"
        :aria-disabled="!!batchReason(action)"
        :title="batchReason(action)"
        @click="runBatch(action)"
      >
        {{ t(label) }}
      </button>
      <el-dropdown trigger="click" :persistent="false">
        <button type="button" class="touch-button" :aria-label="t('container.action.more')">
          {{ t('container.action.more') }}
        </button>
        <template #dropdown>
          <el-dropdown-menu>
            <el-dropdown-item
              v-for="[action, label] in batchOverflow"
              :key="action"
              class="!min-h-11"
              :disabled="!!batchReason(action)"
              @click="runBatch(action)"
            >
              {{ t(label) }}
            </el-dropdown-item>
          </el-dropdown-menu>
        </template>
      </el-dropdown>
    </footer>

    <!--
      筛选面板：搜索 / 状态 / 标签 / 排序（外加每页条数）集中在这里。
      ⚠️ **面板开着时列表仍是原条件**：草稿只在「应用」时写回。
    -->
    <el-dialog
      v-model="filterOpen"
      :title="t('mobile.containers.filters')"
      fullscreen
      append-to-body
    >
      <form class="grid gap-4" @submit.prevent="applyFilter">
        <label class="grid gap-1">
          {{ t('common.search') }}
          <input
            v-model="draft.search"
            class="touch-button w-full"
            type="search"
            :placeholder="t('container.search.placeholder')"
          />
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
          {{ t('mobile.containers.sort') }}
          <select v-model="sortValue" class="touch-button">
            <option value="">{{ t('mobile.containers.defaultOrder') }}</option>
            <template v-for="[key, label] in sorts" :key="key">
              <option :value="`${key}:asc`">
                {{ t('mobile.containers.ascending', { field: t(label) }) }}
              </option>
              <option :value="`${key}:desc`">
                {{ t('mobile.containers.descending', { field: t(label) }) }}
              </option>
            </template>
          </select>
        </label>
        <label class="grid gap-1">
          {{ t('common.pageSize') }}
          <select v-model.number="draft.pageSize" class="touch-button">
            <option v-for="size in PAGE_SIZE_OPTIONS" :key="size" :value="size">
              {{ t('common.pageSizeOption', { size }) }}
            </option>
            <option :value="PAGE_SIZE_ALL">{{ t('common.pageSizeAll') }}</option>
          </select>
        </label>

        <p class="text-xs text-content-faint">{{ t('mobile.containers.filterHint') }}</p>

        <div class="flex justify-end gap-2">
          <button type="button" class="touch-button" @click="cancelFilter">
            {{ t('common.cancel') }}
          </button>
          <button type="submit" class="touch-button touch-primary">
            {{ t('mobile.containers.apply') }}
          </button>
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
