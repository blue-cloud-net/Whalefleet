<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type FormInstance, type FormRules } from 'element-plus'
import type { TableInstance } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import ListPagination from '@/components/common/ListPagination.vue'
import ImageSize from '@/components/business/ImageSize.vue'
import ListToolbar from '@/components/common/ListToolbar.vue'
import PruneDialog from '@/components/business/PruneDialog.vue'
import type { SortDirection } from '@/api/container'
import { useListSearch } from '@/composables/useListSearch'
import {
  batchRemoveVolumes,
  createVolume,
  inspectVolume,
  listVolumes,
  removeVolume
} from '@/api/volume'
import { ApiRequestError } from '@/api'
import {
  hasVolumeRefCount,
  hasVolumeUsage,
  isValidResourceName,
  isVolumeInUse
} from '@/utils/resource-display'
import { formatDateTime } from '@/utils/datetime'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { PAGE_SIZE_ALL, usePreferencesStore } from '@/stores/preferences'
import type { BatchOperationFailure, VolumeDetail, VolumeSummary } from '@/types/api'

/**
 * 数据卷列表页（0.2.0，分页于 0.14.x 补齐）。
 *
 * ## 三处与镜像页刻意不同
 * 1. **分页与容器 / 镜像同一套口径**：服务端内存切片，`pageIndex` 从 0 开始，
 *    每页条数来自用户偏好、上限 100（超出由后端夹紧并回显）。
 * 2. **按名字操作，没有 ID**：数据卷用名字标识。别照搬镜像那套 ID 解析。
 * 3. **`size` / `refCount` 为 `null` 显示「—」，为 `0` 如实显示**：这两个字段可能
 *    因守护进程不报用量而缺失（`null`），但 `0` 是一个确切的答案（见 `hasVolumeUsage`）。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()

const volumes = ref<VolumeSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
const sortBy = ref<string>()
const sortDir = ref<SortDirection>()

function onSortChange({ prop, order }: { prop: string; order: string | null }): void {
  sortBy.value = order ? prop : undefined
  sortDir.value = order ? (order === 'ascending' ? 'asc' : 'desc') : undefined
  pageIndex.value = 0
  void load()
}
/**
 * 每页条数来自用户偏好（设置页可改），`PAGE_SIZE_ALL`（0）表示「全部」。
 *
 * 类型是 `number` 而不是 store 的 `PageSize` 联合：后端回显的 `result.pageSize`
 * 是任意 number，写回时需要接住它。「全部」靠与 `PAGE_SIZE_ALL` 相等来判断，不靠类型。
 */
const pageSize = ref<number>(usePreferencesStore().pageSize)
const warnings = ref<string[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
/** 正在删除的卷名：让对应按钮转圈，而不是整页转圈 */
const busyNames = ref<Set<string>>(new Set())

/** 批量删除选中的卷 */
const selected = ref<VolumeSummary[]>([])
const batchBusy = ref(false)
const tableRef = ref<TableInstance | null>(null)

/** 创建对话框 */
const createVisible = ref(false)

/** 清理对话框（0.7.0）：清理未被引用的数据卷，不可逆。 */
const pruneDialogVisible = ref(false)
const createBusy = ref(false)
const createFormRef = ref<FormInstance>()
const createForm = ref({ name: '', driver: '', labels: '' })

/** 详情抽屉 */
const detailVisible = ref(false)
const detail = ref<VolumeDetail | null>(null)
const detailBusy = ref(false)

/** URL 上的 hostId。**以它为准**而不是 store.currentId：深链进入时 store 可能还没被守卫写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

const isEmpty = computed(() => !loading.value && error.value === null && volumes.value.length === 0)

/**
 * 总页数。
 *
 * 「全部」固定只有一页。
 */
const pageCount = computed(() =>
  pageSize.value === PAGE_SIZE_ALL ? 1 : Math.max(1, Math.ceil(total.value / pageSize.value))
)

/**
 * 列表查询参数。
 *
 */
function listParams() {
  return {
    // ⚠️ 搜索在**服务端**过滤：分页也在服务端做，前端过滤只能筛到当前页。
    search: search.value.trim(),
    sortBy: sortBy.value,
    sortDir: sortDir.value,
    pageIndex: pageIndex.value,
    ...(pageSize.value === PAGE_SIZE_ALL ? { unpaged: true } : { pageSize: pageSize.value })
  }
}

/**
 * 搜索：输入去抖 + 回车即时；筛完必须回到第 0 页。
 */
const { keyword: search, schedule: scheduleSearch, searchNow } = useListSearch(async () => {
  pageIndex.value = 0
  await load()
})

/**
 * 创建表单的校验规则。
 *
 * 名字那条刻意返回自定义文案而不是纯 true/false：非法的形态有好几种
 * （以连字符开头、有空格、有斜杠），一句「格式不对」会让用户猜。
 * ⚠️ 前端校验只是为了**即时反馈**，后端那道永远在。
 */
const createRules = computed<FormRules>(() => ({
  name: [
    { required: true, message: t('volume.form.nameRequired'), trigger: 'blur' },
    {
      validator: (_rule, value: string, callback) => {
        callback(
          isValidResourceName(String(value ?? '').trim())
            ? undefined
            : new Error(t('volume.form.nameInvalid'))
        )
      },
      trigger: 'blur'
    }
  ]
}))

async function load(): Promise<void> {
  if (!hostId.value) return

  loading.value = true
  try {
    const result = await listVolumes(hostId.value, listParams())

    // 删光当前页（如把最后一页的最后一个卷删了）时自动回退一页：
    // 否则用户会停在一片空白上，且「共 N 个」与空表同时显示，很容易被读成「全删完了」。
    if (result.items.length === 0 && result.pageIndex > 0 && result.total > 0) {
      pageIndex.value = result.pageIndex - 1
      await load()
      return
    }

    volumes.value = result.items
    total.value = result.total
    // ⚠️ 以**服务端回显**的页码 / 页数为准：请求写 pageSize=5000 时后端会夹到 100，
    // 拿请求里的值去算「还有没有下一页」会得出错误结论。
    pageIndex.value = result.pageIndex
    // 「全部」不回写：回显的是换算后的真实条数（如 57），写回去就把「全部」降级成「57 条/页」。
    if (pageSize.value !== PAGE_SIZE_ALL) pageSize.value = result.pageSize

    // ⚠️ 必须回带 warnings：守护进程会用它说「某个卷的驱动没装」。
    // 丢掉的话用户只看到列表少了几个卷，却不知道为什么。
    warnings.value = result.warnings ?? []
    error.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : t('volume.loadFailed')
  } finally {
    loading.value = false
  }
}

async function goToPage(next: number): Promise<void> {
  if (next < 0 || next >= pageCount.value) return

  pageIndex.value = next
  await load()
}

/**
 * 换每页条数。
 *
 * ⚠️ 这里**只更新本地状态、不发请求**：`ListPagination` 在改页大小时会同时抛
 * `update:pageSize` 与 `update:pageIndex`(0)，两个事件各接一个处理器。
 * 若这里也 load()，一次改页大小就会打两遍请求。真正的查询统一由 `goToPage(0)` 触发。
 */
function onPageSizeChange(size: number): void {
  usePreferencesStore().setPageSize(size)
  pageSize.value = size
}

function openCreate(): void {
  createForm.value = { name: '', driver: '', labels: '' }
  createVisible.value = true
}

/** 把「每行一条 key=value」的文本解析成标签字典（无法解析的行静默跳过）。 */
function parseLabels(text: string): Record<string, string> {
  const result: Record<string, string> = {}

  for (const line of text.split('\n')) {
    const trimmed = line.trim()
    if (trimmed.length === 0) continue

    const separator = trimmed.indexOf('=')
    if (separator <= 0) continue

    result[trimmed.slice(0, separator).trim()] = trimmed.slice(separator + 1).trim()
  }

  return result
}

async function submitCreate(): Promise<void> {
  const valid = await createFormRef.value?.validate().catch(() => false)
  if (valid === false) return

  createBusy.value = true
  try {
    const driver = createForm.value.driver.trim()
    const labels = parseLabels(createForm.value.labels)

    const created = await createVolume(hostId.value, {
      name: createForm.value.name.trim(),
      ...(driver.length > 0 ? { driver } : {}),
      ...(Object.keys(labels).length > 0 ? { labels } : {})
    })

    createVisible.value = false

    // ⚠️ 必须刷新列表：Docker 的同名创建**不报错**，而是返回已存在的那一个。
    // 不刷新的话用户会以为自己凭空造出了一个卷。
    await load()

    ElMessage({ type: 'success', message: t('volume.created', { name: created.name }) })
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    createBusy.value = false
  }
}

/**
 * 删除一个卷。
 *
 * ⚠️ **`force` 不在这里出现**：实测它删不掉仍被引用的卷——
 * 只要还有容器挂着，守护进程就拒绝，带不带 force 都一样。
 * 二次确认因此说的是「先删掉使用它的容器」，而不是「勾选强制」。
 * `force` 只在「卷已经不存在」时有用（幂等重试），那条路径由批量删除承担。
 */
async function removeOne(volume: VolumeSummary): Promise<void> {
  const inUse = isVolumeInUse(volume)

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('volume.remove.confirm.message', { name: volume.name })),
        inUse
          ? h(
              'span',
              { class: 'text-status-warn text-xs' },
              t('volume.remove.confirm.inUse', { count: volume.refCount ?? 0 })
            )
          : null
      ]),
      t('volume.remove.confirm.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  busyNames.value = new Set(busyNames.value).add(volume.name)

  try {
    await removeVolume(hostId.value, volume.name)
    await load()
    ElMessage({ type: 'success', message: t('volume.removed', { name: volume.name }) })
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    const next = new Set(busyNames.value)
    next.delete(volume.name)
    busyNames.value = next
  }
}

/**
 * 批量删除（走服务端 `volumes/batch-remove`）。
 *
 * 与单条删除的差别在于**汇总而非中断**：服务端逐条删、逐条汇报，
 * 界面把 `failures` 列出来——中途报错会让用户既不知道删了几个，也不敢重试。
 *
 * 这里传 `force=true`：它的作用是「卷已经不在了也算成功」，
 * 这样上一轮已经删掉的项再提交一次不会让整批报错。
 */
async function batchRemove(): Promise<void> {
  const targets = [...selected.value]
  if (targets.length === 0) return

  const hasInUse = targets.some((volume) => isVolumeInUse(volume))

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('volume.batch.confirm.message', { count: targets.length })),
        hasInUse
          ? h('span', { class: 'text-status-warn text-xs' }, t('volume.batch.confirm.inUse'))
          : null
      ]),
      t('volume.batch.confirm.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  batchBusy.value = true

  const failures: BatchOperationFailure[] = []

  try {
    const result = await batchRemoveVolumes(
      hostId.value,
      targets.map((volume) => volume.name),
      true
    )

    failures.push(...result.failures)

    if (failures.length > 0) {
      ElMessage({
        type: 'warning',
        message: t('volume.batch.partial', {
          done: result.succeeded,
          failed: failures.length,
          names: failures.map((failure) => failure.resourceId).join('、')
        }),
        showClose: true
      })
    } else {
      ElMessage({ type: 'success', message: t('volume.batch.done', { count: result.succeeded }) })
    }

    await load()
  } catch (e) {
    // 只有入参非法（1000）与主机不可达（1301/1302）会走到这里
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    batchBusy.value = false
    clearSelection(tableRef.value)
  }
}

async function openDetail(volume: VolumeSummary): Promise<void> {
  detailVisible.value = true
  detailBusy.value = true
  detail.value = null

  try {
    detail.value = await inspectVolume(hostId.value, volume.name)
  } catch (e) {
    detailVisible.value = false
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    detailBusy.value = false
  }
}

function onSelectionChange(rows: VolumeSummary[]): void {
  selected.value = rows
}

function clearSelection(table: { clearSelection: () => void } | null): void {
  table?.clearSelection()
  selected.value = []
}

watch(
  () => route.params.hostId,
  () => {
    warnings.value = []
    error.value = null
    // 换主机等于换了一批完全不同的行：不清选择的话，批量删除会作用到上一台主机的卷上
    selected.value = []
    // 页码也必须归零：停在上一台主机的第 3 页，换过去很可能是一片空白
    pageIndex.value = 0
    void load()
  },
  { immediate: true }
)
const mobile = useMobileLayout()
useHideMobileBottomBar(() => mobile.value && (detailVisible.value || createVisible.value || pruneDialogVisible.value))

const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('volume.action.create'), run: openCreate },
  { label: t('prune.action.volumes'), danger: true, run: () => { pruneDialogVisible.value = true } },
  { label: t('common.refresh'), run: load }
])

function openVolumeFiles(name: string) {
  detailVisible.value = false
  void router.push({ name: 'host-volume-files', params: { hostId: hostId.value, name } })
}

function mobileRowActions(row: VolumeSummary): MobileResourceAction[] {
  return [
  { label: t('volume.action.detail'), run: () => openDetail(row) },
  { label: t('fileBrowser.title'), run: () => openVolumeFiles(row.name) },
  { label: t('volume.action.remove'), danger: true, disabled: busyNames.value.has(row.name), run: () => removeOne(row) }
  ]
}

const mobileSelecting = ref(false)
function exitMobileSelection() {
  mobileSelecting.value = false
  selected.value = []
}

function selectMobileRow(row: VolumeSummary) {
  if (!mobileSelecting.value) {
    void openDetail(row)
    return
  }

  selected.value = selected.value.some((item) => item.name === row.name)
    ? selected.value.filter((item) => item.name !== row.name)
    : [...selected.value, row]
}

watch(mobile, (active) => {
  if (!active) mobileSelecting.value = false
})

const mobileSortChoices = computed(() => [
  { value: '', label: '—' },
  ...[['name', 'volume.col.name'], ['driver', 'volume.col.driver']].flatMap(([field, label]) => [
    { value: field + ':asc', label: t(label ?? '') + ' ↑' },
    { value: field + ':desc', label: t(label ?? '') + ' ↓' }
  ])
])

function applyMobileFilters(keyword: string, choice: string) {
  search.value = keyword
  const [field, direction] = choice.split(':')
  sortBy.value = choice ? field : undefined
  sortDir.value = choice ? direction === 'asc' ? 'asc' : 'desc' : undefined
  searchNow()
}

</script>

<template>
  <div>
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-data-volume"
      :title="t('nav.volumes')"
      :title-tip="t('page.volumes.subtitle')"
      narrow
    >
      <template #actions>
        <!-- 清理是不可逆操作，因此单独一个按钮而不是挂在行内操作里 -->
        <el-button @click="pruneDialogVisible = true">
          {{ t('prune.action.volumes') }}
        </el-button>
        <el-button type="primary" @click="openCreate">{{ t('volume.action.create') }}</el-button>
      </template>
    </PageHeader>

    <MobileResourceList
      v-if="mobile"
      :title="t('nav.volumes')"
      :total-label="t('volume.total', { total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :empty="isEmpty ? t('volume.emptyHint') : undefined"
      :search="search"
      :search-placeholder="t('volume.search.placeholder')"
      :filter-value="sortBy && sortDir ? sortBy + ':' + sortDir : ''"
      :filter-choices="mobileSortChoices"
      :page-index="pageIndex"
      :page-count="pageCount"
      @apply="applyMobileFilters"
      @change-page="goToPage"
      :selecting="mobileSelecting"
      :selected-count="selected.length"
      :batch-action="{ label: t('common.delete'), run: batchRemove, disabled: !selected.length || batchBusy, danger: true }"
      @enter-selection="mobileSelecting = true"
      @exit-selection="exitMobileSelection"
      @retry="load"
    >
      <div v-if="warnings.length" class="px-2">
        <el-alert type="warning" :closable="false" show-icon>
          <template #title>{{ t('volume.warnings.title') }}</template>
          <ul class="mt-1 list-disc pl-4 text-xs">
            <li v-for="(warning, index) in warnings" :key="index">{{ warning }}</li>
          </ul>
        </el-alert>
      </div>
      <MobileResourceCard
        v-for="row in volumes"
        :key="row.name"
        :title="row.name"
        :actions="mobileRowActions(row)"
        :selecting="mobileSelecting"
        :selected="selected.some((item) => item.name === row.name)"
        @activate="selectMobileRow(row)"
      >
        <span>{{ row.driver }}</span>
        <ImageSize v-if="hasVolumeUsage(row)" :size="row.size" />
        <span v-else>—</span>
        <span v-if="hasVolumeRefCount(row)">{{ t('volume.col.refCount') }} {{ row.refCount }}</span>
      </MobileResourceCard>
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <ListToolbar :selected-count="selected.length" :busy="batchBusy">
          <template #filters>
            <!-- ⚠️ `!w-40` 的 `!` 不能省：Element Plus 把 `el-input` 的宽度写死成
                 `var(--el-input-width)`（默认 100%），同特异度下 EP 赢，工具类会被吃掉。 -->
            <el-input
              v-model="search"
              class="!w-40 sm:!w-64"
              clearable
              :placeholder="t('volume.search.placeholder')"
              @input="scheduleSearch"
              @keyup.enter="searchNow"
              @clear="searchNow"
            >
              <template #prefix><span class="i-carbon-search" /></template>
            </el-input>
            <span class="text-xs text-content-muted">
              {{ loading && total === 0 ? t('common.loading') : t('volume.total', { total }) }}
            </span>
          </template>

          <template #batch="{ count, busy }">
            <IconActionButton
              icon="i-carbon-trash-can"
              :label="t('common.delete')"
              tone="danger"
              show-label
              placement="bottom"
              :disabled="count === 0 || busy"
              :hint="count === 0 ? t('container.batch.selectFirst') : undefined"
              @click="batchRemove"
            />
          </template>

          <template #extra>
            <!--
              刷新按钮**用图标**：它是一个「随时可点」的高频动作，
              而「刷新」两个字占了整个按钮的宽度却不增加任何信息量。
              ⚠️ 图标放在 `icon` 插槽里（不是默认插槽）：EP 的 Button 在 `loading` 时
              会用转圈图标**替换** `icon` 插槽的内容，两个都渲染就成了「转圈 + 图标」。
            -->
            <el-tooltip
              :content="t('common.refresh')"
              placement="bottom"
              :show-after="TIP_DELAY_MS"
            >
              <span class="inline-flex">
                <el-button
                  text
                  circle
                  :loading="loading"
                  :aria-label="t('common.refresh')"
                  @click="load"
                >
                  <template #icon><span class="i-carbon-renew" /></template>
                </el-button>
              </span>
            </el-tooltip>
          </template>
        </ListToolbar>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <template v-else>
        <!-- 守护进程的告警必须显眼：它是「列表少了几个卷」的唯一解释 -->
        <div v-if="warnings.length > 0" class="px-4 pt-3">
          <el-alert type="warning" :closable="false" show-icon>
            <template #title>{{ t('volume.warnings.title') }}</template>
            <ul class="mt-1 list-disc pl-4 text-xs">
              <li v-for="(warning, index) in warnings" :key="index">{{ warning }}</li>
            </ul>
          </el-alert>
        </div>

        <EmptyState
          v-if="isEmpty"
          icon="i-carbon-data-volume"
          :title="t('volume.empty')"
          :description="t('volume.emptyHint')"
        />

        <el-table
          v-else
          ref="tableRef"
          v-loading="loading"
          :data="volumes"
          @sort-change="onSortChange"
          :row-key="(row: VolumeSummary) => row.name"
          empty-text=""
          @selection-change="onSelectionChange"
        >
          <el-table-column type="selection" width="44" reserve-selection />

          <el-table-column prop="name" sortable="custom" :label="t('volume.col.name')" min-width="220">
            <template #default="{ row }">
              <!--
                名称即详情入口，用 `<button>` 才可 Tab / 可读屏。
                ⚠️ 悬浮提示**始终**给：卷名可长可短，提示在不在与内容长短无关，
                读者才能把它当成可靠的入口。
              -->
              <el-tooltip :content="row.name" placement="top-start" :show-after="TIP_DELAY_MS">
                <button
                  type="button"
                  class="app-truncate block text-left font-medium text-content-strong hover:text-brand-500 hover:underline"
                  @click="openDetail(row)"
                >
                  {{ row.name }}
                </button>
              </el-tooltip>
              <el-tooltip
                v-if="row.mountpoint"
                :content="row.mountpoint"
                placement="top-start"
                :show-after="TIP_DELAY_MS"
              >
                <div class="app-truncate font-mono text-xs text-content-faint">
                  {{ row.mountpoint }}
                </div>
              </el-tooltip>
              <div v-else class="app-truncate font-mono text-xs text-content-faint">—</div>
            </template>
          </el-table-column>

          <el-table-column prop="driver" sortable="custom" :label="t('volume.col.driver')" width="120">
            <template #default="{ row }">
              <span class="text-xs">{{ row.driver }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('volume.col.size')" width="130">
            <template #default="{ row }">
              <!-- null 才是「不知道」：显示「—」而不是「0 B」；真实的 0 照常显示 -->
              <ImageSize v-if="hasVolumeUsage(row)" :size="row.size" />
              <span v-else class="text-content-faint">—</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('volume.col.refCount')" width="110">
            <template #default="{ row }">
              <span v-if="hasVolumeRefCount(row)" class="app-tabular">{{ row.refCount }}</span>
              <span v-else class="text-content-faint">—</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('volume.col.created')" width="170">
            <template #default="{ row }">
              <span class="text-xs text-content-muted">
                {{ row.created ? formatDateTime(row.created) : '—' }}
              </span>
            </template>
          </el-table-column>

          <el-table-column :label="t('common.actions')" width="120" align="right">
            <template #default="{ row }">
              <!--
                ⚠️ **prop 名是 `label` / `tone`，不是 `title` / `danger`**：
                早先这里写成了 `:title` 与 `danger`，而组件**从来没有**这两个 prop
                ⇒ 它们落成了普通 attribute ⇒
                ① `label` 缺失 ⇒ **既没有 tooltip 也没有 `aria-label`**
                   （屏幕阅读器读不出这个按钮是干什么的）；
                ② `tone` 缺失 ⇒ 危险色没生效，「删除」跟「详情」长得一样。
                这个错**编译期能抓到**（vue-tsc 报 TS2345），但 `pnpm typecheck`
                是空跑（见 AGENTS.md 陷阱 39），于是它一直没被发现。
              -->
              <div class="flex items-center justify-end gap-1">
                <IconActionButton
                  icon="i-carbon-information"
                  :label="t('volume.action.detail')"
                  appearance="outlined"
                  @click="openDetail(row)"
                />
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('volume.action.remove')"
                  tone="danger"
                  appearance="outlined"
                  :loading="busyNames.has(row.name)"
                  @click="removeOne(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>

        <!-- 分页条始终显示：翻到最后一页删光后仍能回到上一页，而不是对着一片空白猜。 -->
        <ListPagination
          supports-unpaged
          :total="total"
          :loading="loading"
          :page-index="pageIndex"
          :page-size="pageSize"
          :disabled="loading"
          @update:page-index="goToPage"
          @update:page-size="onPageSizeChange"
        />
      </template>
    </SectionCard>

    <!-- 创建对话框 -->
    <el-dialog v-model="createVisible" :title="t('volume.form.title')" width="480px" :fullscreen="mobile">
      <el-form ref="createFormRef" :model="createForm" :rules="createRules" label-width="96px">
        <el-form-item :label="t('volume.form.name')" prop="name">
          <el-input v-model="createForm.name" :placeholder="t('volume.form.namePlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('volume.form.driver')">
          <el-input v-model="createForm.driver" :placeholder="t('volume.form.driverPlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('volume.form.labels')">
          <el-input
            v-model="createForm.labels"
            type="textarea"
            :rows="3"
            :placeholder="t('volume.form.labelsPlaceholder')"
          />
        </el-form-item>
      </el-form>

      <template #footer>
        <el-button @click="createVisible = false">{{ t('common.cancel') }}</el-button>
        <el-button type="primary" :loading="createBusy" @click="submitCreate">
          {{ t('common.create') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 详情抽屉 -->
    <el-drawer v-model="detailVisible" :title="detail?.name ?? t('volume.detail.title')" :size="mobile ? '100%' : '480px'">
      <div v-loading="detailBusy">
        <div v-if="mobile && detail" class="mb-3">
          <el-button class="min-h-11" @click="openVolumeFiles(detail.name)">{{ t('fileBrowser.title') }}</el-button>
        </div>
        <el-descriptions v-if="detail" :column="1" border>
          <el-descriptions-item :label="t('volume.col.driver')">
            {{ detail.driver }}
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.detail.mountpoint')">
            <span class="font-mono text-xs">{{ detail.mountpoint || '—' }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.detail.scope')">
            {{ detail.scope }}
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.col.created')">
            {{ detail.created ? formatDateTime(detail.created) : '—' }}
          </el-descriptions-item>
        </el-descriptions>

        <div v-if="detail && Object.keys(detail.options).length > 0" class="mt-4">
          <p class="mb-2 text-sm font-medium">{{ t('volume.detail.options') }}</p>
          <el-descriptions :column="1" border>
            <el-descriptions-item v-for="(value, key) in detail.options" :key="key" :label="key">
              <span class="font-mono text-xs">{{ value }}</span>
            </el-descriptions-item>
          </el-descriptions>
        </div>

        <div v-if="detail && Object.keys(detail.labels).length > 0" class="mt-4">
          <p class="mb-2 text-sm font-medium">{{ t('volume.detail.labels') }}</p>
          <div class="flex flex-wrap gap-2">
            <el-tag v-for="(value, key) in detail.labels" :key="key" size="small" type="info">
              {{ key }}={{ value }}
            </el-tag>
          </div>
        </div>
      </div>
    </el-drawer>

    <PruneDialog
      v-model="pruneDialogVisible"
      :host-id="hostId"
      scope="volumes"
      @done="load"
    />
  </div>
</template>