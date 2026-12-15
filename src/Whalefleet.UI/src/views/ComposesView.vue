<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileComposeCard from '@/components/business/MobileComposeCard.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import ListPagination from '@/components/common/ListPagination.vue'
import ListToolbar from '@/components/common/ListToolbar.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import ComposeApplyDialog from '@/components/business/ComposeApplyDialog.vue'
import { useListSearch } from '@/composables/useListSearch'
import { useComposeTask } from '@/composables/useComposeTask'
import { deployComposeProject, inspectComposeProject, listComposeProjects, removeComposeProject, stopComposeProject, updateComposeProject } from '@/api/compose'
import { ApiRequestError } from '@/api'
import { formatDateTime } from '@/utils/datetime'
import { composeStatusKey, composeTone } from '@/utils/compose-display'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { PAGE_SIZE_ALL, resolvePageSize, usePreferencesStore } from '@/stores/preferences'
import type { ComposeProjectListResult, ComposeProjectStatus, ComposeProjectSummary } from '@/types/api'

/**
 * Compose 项目列表页（0.10.0）。
 *
 * ## 三处与其他列表页不同
 * 1. **主体是「项目」而不是「容器」**：一行一个 Compose 项目，
 *    状态是**聚合**出来的（`running` / `partial` / `stopped` / `unknown`）。
 * 2. **有两个来源**：本平台部署的（`managed=true`）与用户自己在命令行
 *    `docker compose up` 的（`managed=false`）。后者**不能更新**——
 *    界面必须把它标出来，否则用户点了必然失败。
 * 3. **所有写操作都是异步任务**：部署要拉镜像，HTTP 请求扛不住。
 *    因此点完立刻返回任务标识，进度靠实时通道 + 轮询任务快照。
 *
 * ## 为什么「停止」与「删除」分成两个按钮
 * 停止保留容器（可随时再起），删除会清掉容器与网络（数据卷默认保留）。
 * 两者后果不同，因此分开放，且删除要二次确认。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()

const composeProjects = ref<ComposeProjectSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
const pageSize = ref<number>(usePreferencesStore().pageSize)
const loading = ref(false)
const error = ref<string | null>(null)

/**
 * 失败时的错误码。
 *
 * ⚠️ 它和 `error`（给人看的那句话）是**两件事**：页面上要区分
 * 「你没权限」（1500 / 1501）与「主机连不上」（1301）——
 * 而这两者的下一步完全不同：前者是找管理员授权，后者是重连。
 */
const errorCode = ref<number | null>(null)

/** 状态筛选。 */
const statusFilter = ref<ComposeProjectStatus | 'all'>('all')

/** 正在执行操作的项目名：让对应按钮转圈，而不是整页转圈。 */
const busyNames = ref<Set<string>>(new Set())

/** 部署 / 更新对话框。 */
const applyVisible = ref(false)
const applySubmitting = ref(false)
const applyError = ref<string | null>(null)
watch(applyVisible, (open) => {
  if (open) applyError.value = null
})
/** 对话框模式：部署还是更新。 */
const applyMode = ref<'deploy' | 'update'>('deploy')
/** 对话框当前操作的 Compose 项目（更新时）。 */
const applyTarget = ref<ComposeProjectSummary | null>(null)
const applyContent = ref<string | null>(null)
const loadingApply = ref(false)

const { task, busy: taskBusy, error: taskError, percent, step, run } = useComposeTask()

/** URL 上的 hostId。**以它为准**而不是 store.currentId：深链进入时 store 可能还没被守卫写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

const isEmpty = computed(() => !loading.value && error.value === null && composeProjects.value.length === 0)

/**
 * 总页数。
 *
 * 必须用 `resolvePageSize` 而不是直接 `total / pageSize`：
 * `pageSize` 可能是 `PAGE_SIZE_ALL`（0，除以它得 Infinity），也可能被上限夹紧。
 */
const pageCount = computed(() =>
  Math.max(1, Math.ceil(total.value / resolvePageSize(pageSize.value, total.value)))
)

/** 状态筛选项。 */
const statusOptions = computed(() => [
  { value: 'all', label: t('compose.filter.statusAll') },
  { value: 'running', label: t('compose.status.running') },
  { value: 'partial', label: t('compose.status.partial') },
  { value: 'stopped', label: t('compose.status.stopped') },
  { value: 'unknown', label: t('compose.status.unknown') }
])

/**
 * 列表查询参数。
 *
 * ⚠️ 「全部」必须在这里换算成真实条数再发出去：0 传出去会被后端
 * `Math.Clamp(pageSize, 1, 100)` 夹成 1，用户选了「全部」却只看到一行。
 */
function listParams() {
  return {
    // ⚠️ 搜索与筛选都在**服务端**：分页也是服务端做，前端过滤只能筛到当前页。
    search: search.value.trim(),
    status: statusFilter.value === 'all' ? undefined : statusFilter.value,
    pageIndex: pageIndex.value,
    pageSize: resolvePageSize(pageSize.value, total.value)
  }
}

/** 搜索：输入去抖 + 回车即时；筛完必须回到第 0 页。 */
const { keyword: search, schedule: scheduleSearch, searchNow } = useListSearch(async () => {
  pageIndex.value = 0
  await load()
})

async function load(): Promise<void> {
  if (!hostId.value) return

  loading.value = true
  try {
    const result: ComposeProjectListResult = await listComposeProjects(hostId.value, listParams())

    // 删光当前页（如把最后一页的最后一个项目删了）时自动回退一页：
    // 否则用户会停在一片空白上，且「共 N 个」与空表同时显示，很容易被读成「全删完了」。
    if (result.items.length === 0 && result.pageIndex > 0 && result.total > 0) {
      pageIndex.value = result.pageIndex - 1
      await load()
      return
    }

    composeProjects.value = result.items
    total.value = result.total
    // ⚠️ 以**服务端回显**的页码 / 页数为准：请求写 pageSize=5000 时后端会夹到 100。
    pageIndex.value = result.pageIndex
    if (pageSize.value !== PAGE_SIZE_ALL) pageSize.value = result.pageSize

    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : t('compose.loadFailed')
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

async function goToPage(next: number): Promise<void> {
  if (next < 0 || next >= pageCount.value) return

  pageIndex.value = next
  await load()
}

/** 换每页条数。 */
function onPageSizeChange(size: number): void {
  usePreferencesStore().setPageSize(size)
  pageSize.value = size
}

/** 换状态筛选。 */
async function onStatusFilterChange(next: ComposeProjectStatus | 'all'): Promise<void> {
  statusFilter.value = next
  pageIndex.value = 0
  await load()
}

/** 打开部署对话框。 */
function openDeploy(): void {
  if (loadingApply.value) return
  applyMode.value = 'deploy'
  applyTarget.value = null
  applyContent.value = null
  applyVisible.value = true
}

/** 打开更新对话框。 */
async function openUpdate(compose: ComposeProjectSummary): Promise<void> {
  if (!compose.managed || loadingApply.value) return

  const targetHost = hostId.value
  loadingApply.value = true
  try {
    const inspect = await inspectComposeProject(targetHost, compose.name)
    if (hostId.value !== targetHost) return

    applyMode.value = 'update'
    applyTarget.value = inspect.summary
    applyContent.value = inspect.composeContent
    applyVisible.value = true
  } catch (err) {
    if (hostId.value === targetHost) {
      ElMessage.error(err instanceof ApiRequestError ? err.message : t('compose.loadFailed'))
    }
  } finally {
    loadingApply.value = false
  }
}

/**
 * 对话框提交后的执行。
 *
 * @param payload 提交内容。
 */
async function onApply(payload: {
  name: string
  composeContent: string
  pullAlways: boolean
  pruneOrphans: boolean
}): Promise<void> {
  if (applySubmitting.value || taskBusy.value) return
  applySubmitting.value = true
  applyError.value = null
  const targetHost = hostId.value
  const isUpdate = applyMode.value === 'update'
  const target = applyTarget.value?.name ?? payload.name

  busyNames.value = new Set([...busyNames.value, target])

  const snapshot = await run(
    targetHost,
    (taskId) =>
      isUpdate
        ? updateComposeProject(targetHost, {
            name: payload.name,
            composeContent: payload.composeContent,
            taskId,
            pullAlways: payload.pullAlways,
            pruneOrphans: payload.pruneOrphans
          })
        : deployComposeProject(targetHost, {
            name: payload.name,
            composeContent: payload.composeContent,
            taskId,
            pullAlways: payload.pullAlways,
            pruneOrphans: payload.pruneOrphans
          }),
    load
  )

  busyNames.value.delete(target)

  applySubmitting.value = false
  if (hostId.value !== targetHost) return
  if (snapshot?.status !== 'succeeded') {
    applyError.value = snapshot?.errorMessage || taskError.value || t('compose.task.failed')
    return
  }

  applyVisible.value = false

  ElMessage.success(t('compose.task.succeeded'))
}

/** 停止编排。 */
async function stopComposeProjectByName(compose: ComposeProjectSummary): Promise<void> {
  busyNames.value = new Set([...busyNames.value, compose.name])

  const snapshot = await run(
    hostId.value,
    (taskId) => stopComposeProject(hostId.value, { name: compose.name, taskId }),
    load
  )

  busyNames.value.delete(compose.name)

  if (snapshot?.status === 'failed') {
    ElMessage.error(snapshot.errorMessage || t('compose.task.failed'))
    return
  }

  if (snapshot) {
    ElMessage.success(t('compose.task.succeeded'))
  }
}

/** 删除编排。 */
async function removeComposeProjectByName(compose: ComposeProjectSummary): Promise<void> {
  try {
    await ElMessageBox.confirm(
      t('compose.remove.confirm', { name: compose.name }),
      t('compose.remove.title'),
      {
        type: 'warning',
        confirmButtonText: t('common.confirm'),
        cancelButtonText: t('common.cancel')
      }
    )
  } catch {
    return
  }

  busyNames.value = new Set([...busyNames.value, compose.name])

  const snapshot = await run(
    hostId.value,
    (taskId) => removeComposeProject(hostId.value, { name: compose.name, taskId, removeVolumes: false }),
    load
  )

  busyNames.value.delete(compose.name)

  if (snapshot?.status === 'failed') {
    ElMessage.error(snapshot.errorMessage || t('compose.task.failed'))
    return
  }

  if (snapshot) {
    ElMessage.success(t('compose.task.succeeded'))
  }
}

/** 进入详情。 */
function openDetail(compose: ComposeProjectSummary): void {
  // ⚠️ 传**原始**名字，不要自己 encodeURIComponent：vue-router 会再编码一次，
  // 详情页拿到的 id 永远对不上。
  void router.push({
    name: 'host-compose-detail',
    params: { hostId: hostId.value, name: compose.name }
  })
}

watch(
  () => route.params.hostId,
  () => {
    error.value = null
    errorCode.value = null
    statusFilter.value = 'all'
    pageIndex.value = 0
    void load()
  },
  { immediate: true }
)
const mobile = useMobileLayout()
useHideMobileBottomBar(() => mobile.value && (applyVisible.value))

const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('compose.action.deploy'), run: openDeploy },
  { label: t('common.refresh'), run: load }
])

/**
 * 行级动作（进卡片右侧唯一的 `⋯`）。
 *
 * ⚠️ **外部项目不给「更新」入口**：它没有 YAML，更新必然失败。
 * 手机端的菜单项放不下提示文案（桌面上那个按钮挂着「外部项目不能更新」的 hint），
 * 一个永远点不动的灰项只会被读成「功能坏了」——
 * 不给入口，让卡片上的「外部项目」标记去解释，语义更完整。
 */
function mobileRowActions(row: ComposeProjectSummary): MobileResourceAction[] {
  return [
    ...(row.managed
      ? [
          {
            label: t('compose.action.update'),
            disabled: loadingApply.value || busyNames.value.has(row.name),
            run: () => openUpdate(row)
          }
        ]
      : []),
    {
      label: t('compose.action.stop'),
      disabled: busyNames.value.has(row.name) || row.runningCount === 0,
      run: () => stopComposeProjectByName(row)
    },
    {
      label: t('common.delete'),
      danger: true,
      disabled: busyNames.value.has(row.name),
      run: () => removeComposeProjectByName(row)
    }
  ]
}

function applyMobileFilters(keyword: string, choice: string) {
  search.value = keyword
  statusFilter.value = (statusOptions.value.find(({ value }) => value === choice)?.value ?? 'all') as ComposeProjectStatus | 'all'
  searchNow()
}

/**
 * 手机端是否带着筛选条件。
 *
 * 只有「没有结果」这一种情况需要区分「本来就没有」与「筛掉了」——
 * 前者要给「部署第一个」的出口，后者要给「清除筛选」的出口。
 */
const hasMobileFilter = computed(() => search.value.trim().length > 0 || statusFilter.value !== 'all')

/**
 * 手机端的**反馈态**（六态）。
 *
 * | 情况 | 状态 | 为什么这么分 |
 * |------|------|-------------|
 * | 加载中 | `loading` | **只出骨架，不出文案** |
 * | 权限不足（1500 / 1501） | `forbidden` | 说清缺什么权限、找谁开，而不是一句「加载失败」 |
 * | 主机不可达（1301） | `offline` | 这里**没有快照** ⇒ 显示「状态未知」，绝不是 0 |
 * | 其它失败 | `error` | 显示服务端给的原因 |
 * | 有筛选但没结果 | `no-match` | 与「这台机器真的没有编排项目」区分开 |
 * | 什么都没有 | `empty` | 给「部署第一个」的出口 |
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    if (errorCode.value === 1500 || errorCode.value === 1501) return 'forbidden'
    if (errorCode.value === 1301) return 'offline'
    return 'error'
  }
  if (composeProjects.value.length === 0) return hasMobileFilter.value ? 'no-match' : 'empty'
  return null
})

/** 清除全部筛选条件（搜索 + 状态）并重新查询。 */
function clearMobileFilters(): void {
  search.value = ''
  statusFilter.value = 'all'
  searchNow()
}

/**
 * 反馈态的**下一步**。
 *
 * - **空清单** → 「部署编排项目」（不是「清除筛选」——后者会把用户引到一条走不通的路上）；
 * - **筛选无结果** → 「清除筛选」；
 * - **权限不足** → 「返回概览」（权限不足时待在这页没有出路）。
 *
 * 失败与离线不给这里：它们由 `MobileResourceList` 自己给「重试」。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty') {
    return { label: t('compose.action.deploy'), icon: 'i-carbon-add', run: openDeploy }
  }
  if (mobileState.value === 'no-match') {
    return {
      label: t('mobile.common.clearFilters'),
      icon: 'i-carbon-filter-remove',
      run: clearMobileFilters
    }
  }
  if (mobileState.value === 'forbidden') {
    return {
      label: t('mobile.common.backToOverview'),
      icon: 'i-carbon-arrow-left',
      run: () => {
        void router.push('/overview')
      }
    }
  }
  return undefined
})

</script>

<template>
  <div>
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-layers"
      :title="t('nav.composes')"
      :title-tip="t('page.composes.subtitle')"
      narrow
    >
      <template #actions>
        <el-button type="primary" @click="openDeploy">{{ t('compose.action.deploy') }}</el-button>
      </template>
    </PageHeader>

    <!--
      任务进度条：只在有任务在跑时出现。
      它挂在页面顶部而不是对话框里——用户点完「部署」后可能直接去干别的，
      进度条在这里才看得见。
    -->
    <div v-if="taskBusy" class="mb-4">
      <el-alert type="info" :closable="false" show-icon>
        <template #title>{{ t('compose.task.running') }}</template>
        <div class="mt-1 flex items-center gap-3">
          <el-progress
            :percentage="percent ?? 0"
            :status="task?.status === 'failed' ? 'exception' : undefined"
            class="flex-1"
          />
          <span class="text-xs text-content-muted">{{ step ?? '' }}</span>
        </div>
      </el-alert>
    </div>

    <!--
      手机端：**只挂载这一份**。
      ⚠️ 桌面端的 `<el-table>` 在下面（`v-else`），手机视口下**不会**被渲染——
      一千行表格挂到手机上会直接把页面拖垮。
    -->
    <MobileResourceList
      v-if="mobile"
      :title="t('nav.composes')"
      :total-label="t('compose.total', { total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-title="mobileState === 'empty' ? t('compose.empty') : undefined"
      :state-action="mobileStateAction"
      :search="search"
      :search-placeholder="t('compose.search.placeholder')"
      :filter-label="t('compose.column.status')"
      :filter-value="statusFilter"
      :filter-choices="statusOptions"
      :page-index="pageIndex"
      :page-count="pageCount"
      @apply="applyMobileFilters"
      @change-page="goToPage"
      @retry="load"
    >
      <MobileComposeCard
        v-for="row in composeProjects"
        :key="row.name"
        :row="row"
        :actions="mobileRowActions(row)"
        @activate="openDetail(row)"
      />
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <ListToolbar>
          <template #filters>
            <!-- ⚠️ `!w-40` 的 `!` 不能省：Element Plus 把 `el-input` / `el-select`
                 的宽度写死成 `var(--el-input-width)` / `var(--el-select-width)`（默认 100%），
                 同特异度下 EP 赢，工具类会被吃掉。 -->
            <el-input
              v-model="search"
              class="!w-40 sm:!w-64"
              clearable
              :placeholder="t('compose.search.placeholder')"
              @input="scheduleSearch"
              @keyup.enter="searchNow"
              @clear="searchNow"
            >
              <template #prefix><span class="i-carbon-search" /></template>
            </el-input>

            <el-select
              :model-value="statusFilter"
              class="!w-32"
              @change="onStatusFilterChange"
            >
              <el-option
                v-for="option in statusOptions"
                :key="option.value"
                :label="option.label"
                :value="option.value"
              />
            </el-select>

            <span class="text-xs text-content-muted">{{ loading && total === 0 ? t('common.loading') : t('compose.total', { total }) }}</span>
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
        <EmptyState
          v-if="isEmpty"
          icon="i-carbon-layers"
          :title="t('compose.empty')"
          :description="t('compose.emptyHint')"
        />

        <el-table v-else :data="composeProjects" v-loading="loading" row-key="name">
          <el-table-column :label="t('compose.column.name')" min-width="180">
            <template #default="{ row }">
              <button
                type="button"
                class="text-sm font-medium text-content-strong hover:text-brand-500"
                @click="openDetail(row)"
              >
                {{ row.name }}
              </button>
              <!--
                不受管的必须显式标出来：它意味着「这个项目不是本平台部署的，
                没有 YAML，不能更新」。不标的话用户点「更新」必然失败。
              -->
              <el-tag v-if="!row.managed" size="small" type="info" class="ml-2">
                {{ t('compose.managed.external') }}
              </el-tag>
            </template>
          </el-table-column>

          <el-table-column :label="t('compose.column.status')" width="120">
            <template #default="{ row }">
              <StatusBadge :tone="composeTone(row.status)">
                {{ t(composeStatusKey(row.status)) }}
              </StatusBadge>
            </template>
          </el-table-column>

          <el-table-column :label="t('compose.column.services')" width="100">
            <template #default="{ row }">
              <span class="text-sm text-content">{{ row.serviceCount }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('compose.column.containers')" width="140">
            <template #default="{ row }">
              <span class="text-sm text-content">
                {{ row.runningCount }} / {{ row.containerCount }}
              </span>
            </template>
          </el-table-column>

          <el-table-column :label="t('compose.column.resources')" width="150">
            <template #default="{ row }">
              <span class="text-sm text-content-muted">
                {{
                  t('compose.resources', {
                    networks: row.networkCount,
                    volumes: row.volumeCount
                  })
                }}
              </span>
            </template>
          </el-table-column>

          <el-table-column :label="t('compose.column.updatedAt')" width="180">
            <template #default="{ row }">
              <span class="text-xs text-content-muted">
                {{ row.updatedAt ? formatDateTime(row.updatedAt) : '—' }}
              </span>
            </template>
          </el-table-column>

          <el-table-column :label="t('common.actions')" width="124" align="right">
            <template #default="{ row }">
              <!--
                ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：
                方形描边按钮（28px 见方）。
                列宽 124px：三个 28px 按钮 + 两个 4px 间隙 = 92px，
                再加 EP `.cell` 的左右各 12px 内边距 → 124px 刚好。
              -->
              <div class="flex items-center justify-end gap-1">
                <IconActionButton
                  icon="i-carbon-edit"
                  :label="t('compose.action.update')"
                  placement="bottom"
                  :disabled="!row.managed || loadingApply || busyNames.has(row.name)"
                  :hint="row.managed ? undefined : t('compose.managed.hint')"
                  appearance="outlined"
                  @click="openUpdate(row)"
                />
                <IconActionButton
                  icon="i-carbon-pause"
                  :label="t('compose.action.stop')"
                  placement="bottom"
                  :disabled="busyNames.has(row.name) || row.runningCount === 0"
                  appearance="outlined"
                  @click="stopComposeProjectByName(row)"
                />
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  placement="bottom"
                  :disabled="busyNames.has(row.name)"
                  appearance="outlined"
                  @click="removeComposeProjectByName(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>
      </template>
    </SectionCard>

    <ListPagination
      v-if="!mobile && !isEmpty && !error"
      :total="total"
      :loading="loading"
      :page-index="pageIndex"
      :page-size="pageSize"
      :page-count="pageCount"
      @update:page-index="goToPage"
      @update:page-size="onPageSizeChange"
    />

    <ComposeApplyDialog
      v-model:visible="applyVisible"
      :host-id="hostId"
      :submitting="applySubmitting"
      :error-message="applyError"
      :mode="applyMode"
      :compose="applyTarget"
      :compose-content="applyContent"
      @submit="onApply"
    />
  </div>
</template>
