<script setup lang="ts">
import { probeContainerImageUpdates, updateContainerImages } from '@/api/image-update'
import type { ContainerImageUpdateResult } from '@/types/api'
import { computed, h, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import ListPagination from '@/components/common/ListPagination.vue'
import ListToolbar from '@/components/common/ListToolbar.vue'
import StatusFilterChips from '@/components/common/StatusFilterChips.vue'
import ViewModeSwitch from '@/components/common/ViewModeSwitch.vue'
import CreateContainerDialog from '@/components/business/CreateContainerDialog.vue'
import ContainerBatchActions from '@/components/business/ContainerBatchActions.vue'
import ContainerListTable from '@/components/business/ContainerListTable.vue'
import ContainerOperationDialogs from '@/components/business/ContainerOperationDialogs.vue'
import ContainerRowActions from '@/components/business/ContainerRowActions.vue'
import MobileContainerList from '@/components/business/MobileContainerList.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import MobileBatchResult from '@/components/common/MobileBatchResult.vue'
import type { MobileBatchResultItem } from '@/components/common/MobileBatchResult.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { useContainerListReturn } from '@/composables/useContainerListReturn'
import ImageUpdateDrawer from '@/components/business/ImageUpdateDrawer.vue'
import TransferExportDialog from '@/components/business/TransferExportDialog.vue'
import { onActionRequest } from '@/composables/useActionBus'
import { useListSearch } from '@/composables/useListSearch'
import { useComposeTask } from '@/composables/useComposeTask'
import {
  getContainerHealth,
  killContainer,
  listContainers,
  pauseContainer,
  removeContainer,
  restartContainer,
  resumeContainer,
  startContainer,
  stopContainer,
  type ContainerSortField,
  type ContainerStateFilter
} from '@/api/container'
import { ApiRequestError } from '@/api'
import { stopComposeProject } from '@/api/compose'
import { groupContainers, type ContainerViewMode } from '@/utils/container-grouping'
import { batchDisabledReason, canPerform, isActive, type ContainerAction } from '@/utils/container-actions'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { summarizeImageUpdates, type ImageUpdateRow } from '@/utils/image-update'
import { useContainerStatsBoard } from '@/composables/useContainerStatsBoard'
import { subscribeContainerDied } from '@/realtime/notification'
import {
  CONTAINER_BASIC_COLUMNS,
  CONTAINER_METRIC_COLUMNS,
  PAGE_SIZE_ALL,
  usePreferencesStore,
  type ContainerColumn
} from '@/stores/preferences'
import type {
  ContainerHealthSummary,
  ContainerListCounts,
  ContainerSummary
} from '@/types/api'

/**
 * 容器列表页（0.0.11）。
 *
 * ## 为什么自己管数据而不用通用请求 composable
 * 页面要同时处理三件互相牵连的事：**轮询**（状态会变）、**操作后立即刷新**（启动后不该等下一轮）、
 * **主机切换时重置**。把它们塞进一个通用 composable，刷新时机就变成「谁最后调用谁生效」，
 * 那段代码比这三行显式逻辑难读得多。
 *
 * ## 轮询的四个决定
 * - **5 秒**：容器状态变化以「人操作后看结果」为主，5 秒足够跟手，又不至于把 API 打满。
 * - **页面隐藏时跳过**：`document.hidden` 时不发请求。后台标签页每 5 秒发一次毫无意义。
 * - **失败不打断轮询**：单次抖动只静默忽略，继续下一轮；连续失败才升级为错误态。
 * - **切换主机立即重取**：`watch(hostId)` 里先 `stopPolling()` 再 `load()`，
 *   避免把 A 主机的数据画在 B 主机的页面上——那是最容易引发误操作的一类 bug
 *   （对着错误的主机点删除）。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const isMobile = useMobileLayout()

const REFRESH_INTERVALS = [0, 5, 10, 30, 60]

const containers = ref<ContainerSummary[]>([])
const visibleContainers = ref<ContainerSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
const { sourcePage, restoreScroll } = useContainerListReturn(() => pageIndex.value)
/**
 * 每页条数来自用户偏好（设置页可改），`PAGE_SIZE_ALL`（0）表示「全部」。
 *
 * 类型是 `number` 而不是 store 的 `PageSize` 联合：后端回显的 `result.pageSize`
 * 是任意 number，写回时需要接住它。「全部」靠与 `PAGE_SIZE_ALL` 相等来判断，不靠类型。
 */
const pageSize = ref<number>(usePreferencesStore().pageSize)

/** 偏好 store（实时更新开关、列开关、状态筛选）。 */
const prefs = usePreferencesStore()

/**
 * 状态筛选。
 *
 * ⚠️ **初值取自用户偏好**（持久化）：状态筛选是「我这次要看哪一类容器」的延续，
 * 不是一次性开关——用户切到「仅未运行」排查完问题后，下次进页面往往还是想看那类。
 */
function queryString(value: unknown): string {
  return typeof value === 'string' ? value : ''
}

function queryState(value: unknown): ContainerStateFilter {
  return value === 'all' || value === 'running' || value === 'stopped' || value === 'failed'
    ? value
    : prefs.containerStateFilter
}

const stateFilter = ref<ContainerStateFilter>(queryState(route.query.status))
const labelFilter = ref(queryString(route.query.tag))

/**
 * 服务端的**分面计数**（页头那四个 chips 上的数字 + 按项目计数）。
 *
 * ⚠️ **口径是「搜索命中集合」**：服务端在状态筛选**之前**统计，
 * 因此选中「运行中」之后其余三档的数字仍然在——否则 chips 就失去了对照意义。
 *
 * ⚠️ **零值也要显示**：查不到时给 0 而不是「—」——
 * 「—」是「不知道」，而这里服务端确实知道（它统计了每一档）。
 */
const counts = ref<ContainerListCounts>({
  all: 0,
  running: 0,
  stopped: 0,
  failed: 0,
  byProject: {}
})

/**
 * 视图模式（列表 / 按 Compose 项目分组）。
 *
 * ⚠️ **初值取自用户偏好**（持久化）：视图模式是「我习惯怎么看这张表」，
 * 每天都要重新切一遍是纯负担。
 */
const viewMode = ref<ContainerViewMode>(prefs.containerViewMode)
const virtualRowsEnabled = computed(() => viewMode.value === 'list' && pageSize.value === PAGE_SIZE_ALL)

/**
 * 桌面**分组视图**的页长上限。
 *
 * ⚠️ 为什么桌面分组不能用「全部」：
 * EP 的树形表**不做窗口化**（`windowed = props.virtual && !props.grouped`），
 * 展开的分组会把组里的容器**全部**渲染成行：
 * 一千个容器 = 一千行 × 十二列 ≈ 5.9 万个 DOM 节点，
 * 实测主线程冻结 13 秒（真实浏览器）/ 35 秒（jsdom），页面整段无响应。
 *
 * ⚠️ 上限取 100：它正是后端 `MaxPageSize` 的夹紧线，
 * 于是「全部（上限 100 条）」与服务端的真实行为一致，不骗人。
 *
 * ⚠️ **手机侧不受影响**：卡片列表是固定行高窗口（96px），
 * 「全部」+ 分组在手机上只渲染附近卡片。
 */
const GROUPED_DESKTOP_MAX_PAGE_SIZE = 100

/**
 * **实际发请求用的**页长。
 *
 * ⚠️ 与「用户设置的页长」（`pageSize`）分开：
 * 用户在手机上把页长设成「全部」是合理的（那边有窗口），
 * 但同一份偏好在桌面分组视图下必须被夹住。
 * 夹的是**请求与渲染**，用户的设置本身不改写——
 * 否则从桌面切到手机时，手机的「全部」模式会被连带降级。
 */
const effectivePageSize = computed(() =>
  !isMobile.value && viewMode.value === 'group' && pageSize.value === PAGE_SIZE_ALL
    ? GROUPED_DESKTOP_MAX_PAGE_SIZE
    : pageSize.value
)

/**
 * 「全部」在桌面分组视图下**不可用**。
 *
 * ⚠️ 不是「不提供这个选项」而是「如实标注上限」：
 * `ListPagination` 的「全部」选项是通用组件里的固定一项，
 * 但 `supportsUnpaged=false` 时它的文案会变成
 * 「全部（上限 100 条）」——与服务端的真实行为一致。
 */
const supportsUnpaged = computed(() => viewMode.value !== 'group')

const loading = ref(false)
/** 错误信息；非 null 时显示错误态 + 重试，而不是保留一份可能是陈旧的数据 */
const error = ref<string | null>(null)
/** 正在执行操作的容器 id 集合：让行内按钮各自转圈，而不是整页转圈 */
const busyIds = ref<Set<string>>(new Set())
const createDialogVisible = ref(false)

/**
 * 0.3.0 的四个对话框与 0.7.0 新增的三个共用一组「当前操作对象」状态。
 *
 * ⚠️ 不用八个独立的 visible + id，而是共用一个 `target`：
 * 八个对话框分属八组状态时，会出现「A 对话框开着，B 的 id 却指到了另一个容器」的组合——
 * 而那种状态下用户点确认，操作会作用在**错的容器**上。
 * 一个 `target` 从构造上排除了这种组合。
 */
const operationTarget = ref<ContainerSummary | null>(null)

/** 对话框宿主（七个操作对话框的唯一挂载点）。 */
const operationDialogs = ref<InstanceType<typeof ContainerOperationDialogs> | null>(null)

/** 当前排序列；`null` = 不排序，后端保持守护进程返回顺序（创建时间降序） */
const sortField = ref<ContainerSortField | null>(null)
const sortOrder = ref<'asc' | 'desc'>('desc')

/** 批量操作选中的容器；`el-table` 的 selection 是受控的，得自己留一份才能算数量 */
const selected = ref<ContainerSummary[]>([])

/**
 * 手机端的**批量结果面板**（设计稿 10-operations 第 9 张图）。
 *
 * ⚠️ 手机上不能只给一条 toast：toast 会消失，而「哪几个失败了、为什么」
 * 是用户接下来唯一要用的信息——它必须留在面板里，直到用户自己关掉它。
 */
const batchResultVisible = ref(false)
const batchResultItems = ref<MobileBatchResultItem[]>([])
/** 标题随批量动作变化（「批量停止结果」/「批量删除结果」…）。 */
const batchResultTitle = ref('')
const batchResultSucceeded = ref(0)
const batchResultFailed = ref(0)

/**
 * 选中容器的状态列表（供动作可用性判定）。
 *
 * ⚠️ **不要在这里过滤**：判定逻辑自己知道哪些状态满足前置条件
 * （批量时「一个都不满足」才禁用），而过滤过的列表会让它误以为全部满足。
 */
const selectedStates = computed(() => selected.value.map((container) => container.state))
const batchBusy = ref(false)

/**
 * 表格组件实例：只有 `clearSelection()` 用得到。
 *
 * ⚠️ 它是**组件实例**而不是 `el-table` 实例——表格本体在
 * `ContainerListTable` 内部，因此清空选择要通过组件暴露的方法转发。
 */
const tableRef = ref<InstanceType<typeof ContainerListTable> | null>(null)
const mobileList = ref<InstanceType<typeof MobileContainerList> | null>(null)
const selecting = ref(false)
const mobileFilterOpen = ref(false)
const collapsedGroups = ref(new Set<string>())

useHideMobileBottomBar(() => isMobile.value && (selecting.value || mobileFilterOpen.value || createDialogVisible.value))

function toggleGroup(key: string, expanded: boolean): void {
  if (expanded) collapsedGroups.value.delete(key)
  else collapsedGroups.value.add(key)
}

let selectionAnchor: string | undefined
function setMobileSelection(active: boolean): void {
  if (active) selectionAnchor = mobileList.value?.firstVisibleId()
  selecting.value = active
  if (!active) {
    clearSelection(tableRef.value)
    const anchor = selectionAnchor
    selectionAnchor = undefined
    if (anchor) void nextTick(() => mobileList.value?.scrollTo(anchor))
  }
}

function mobileBatchReason(action: ContainerAction): string | undefined {
  if (batchBusy.value) return t('common.loading')

  const allowed = selected.value.filter(({ effectivePermissions }) =>
    effectivePermissions.includes('container.write')
  )
  if (selected.value.length && !allowed.length) return t('container.action.disabled.permission')

  const reason = batchDisabledReason(action, allowed.map(({ state }) => state))
  return reason ? t(reason) : undefined
}

/**
 * 组件是否已卸载。
 *
 * ⚠️ 切换布局是**异步**的（中间有 `await nextTick()`），
 * 页面在这期间被关掉的话，异步尾巴里不能再去重启轮询——
 * 否则会留下一个没人管的定时器。
 */
let disposed = false

watch(isMobile, async (mobile) => {
  // ⚠️ **切换布局期间停掉轮询**：
  // 切换会卸载一侧的列表、挂载另一侧（桌面分组模式下上千行要重建整张表），
  // 这段时间里回来的轮询数据没有意义——
  // 而且它会让「切换布局时列表请求数增加」。
  // 停掉而不是「加个标志跳过」：标志在切换**结束**时就被清掉了，
  // 而到期的定时器是在切换结束后的第一个空档才执行的（标志那时已经没了）。
  stopPolling()

  const anchor = mobile ? tableRef.value?.firstVisibleId() : mobileList.value?.firstVisibleId()
  const selection = selected.value
  if (mobile) selecting.value = selection.length > 0
  else mobileFilterOpen.value = false
  await nextTick()

  if (mobile) {
    if (anchor) mobileList.value?.scrollTo(anchor)
  } else {
    tableRef.value?.restoreSelection(selection)
    if (anchor) tableRef.value?.scrollToId(anchor)
  }

  // 切换完成，重新开始轮询（间隔从此刻起算）。
  if (!disposed) startPolling()
})


// 命令面板 / 快捷键的「创建容器」经动作总线转到这里（对话框开关仍归本页所有）
onActionRequest('createContainer', () => {
  createDialogVisible.value = true
})

let pollTimer: ReturnType<typeof setInterval> | null = null

/** URL 上的 hostId。**以它为准**而不是 store.currentId：深链进入时 store 可能还没被守卫写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

/**
 * 总页数。
 *
 * 「全部」固定只有一页。
 */
const pageCount = computed(() =>
  effectivePageSize.value === PAGE_SIZE_ALL
    ? 1
    : Math.max(1, Math.ceil(total.value / effectivePageSize.value))
)

/**
 * 镜像更新结论（容器 ID → 整条结论）。
 *
 * 0.15.0：原来这里只存 `state` 一个字符串，于是界面只能显示
 * 「可更新 / 已是最新 / 检查失败」三句话——而「检查失败」其实混了三件
 * 完全不同的事（摘要固定的镜像、没登录的私有仓库、真的检查出错），
 * 列表上因此出现一片红色，用户从此不再相信这一列。
 * 现在存**整条结论**，标记才能说出「为什么查不到」。
 */
const imageUpdateResults = ref<Record<string, ContainerImageUpdateResult>>({})

/**
 * 容器 ID → 容器名。
 *
 * ⚠️ **与结果分开存**：结论的键是容器 ID，而更新中心要显示名字；
 * 但表格那一侧的 prop 只吃结论。把名字塞进同一个对象会让 prop 类型
 * 与「一份结论」的语义不符——而这份 prop 早晚会被别处复用。
 */
const imageUpdateNames = ref<Record<string, string>>({})

/** 正在检查（按钮的 loading 态）。 */
const checkingImages = ref(false)

/** 更新中心抽屉的开关。 */
const updateDrawerVisible = ref(false)

/** 各档计数（页头汇总与抽屉概览共用同一份计算）。 */
const imageUpdateSummary = computed(() => summarizeImageUpdates(Object.values(imageUpdateResults.value)))

/**
 * 页头汇总 chip 的配色。
 *
 * ⚠️ **只有「有更新」才变黄**：绝大多数主机永远是「已是最新」，
 * 一枚常黄的按钮会让整页一直像在报警。
 * 类名写在 `.vue` 里（UnoCSS 默认不扫 `.ts`），写在工具文件里会静默失效。
 */
const updateChipClass = computed(() =>
  imageUpdateSummary.value.available > 0
    ? 'bg-status-warn-soft/60 text-status-warn ring-status-warn/25 hover:bg-status-warn-soft'
    : 'bg-surface-sunken text-content-muted ring-line-subtle hover:bg-surface-hover hover:text-content-strong'
)

/**
 * 更新中心的行。
 *
 * ⚠️ **来源是结论而不是当前列表**：结论是按**这台主机的全部容器**查的
 * （页头的「有更新 N」要回答的是全机的问题），
 * 而当前列表受搜索 / 状态筛选 / 分页限制——
 * 用列表去组装行，用户在筛选态下打开更新中心会发现少了一大截。
 */
const imageUpdateRows = computed<ImageUpdateRow[]>(() =>
  Object.values(imageUpdateResults.value).map((result) => ({
    id: result.containerId,
    name: imageUpdateNames.value[result.containerId] ?? result.containerId.slice(0, 12),
    image: result.imageReference ?? '',
    result
  }))
)

/**
 * 检查镜像更新。
 *
 * @param row 只查这一个容器；不传则查**这台主机的全部容器**。
 * @param silent 失败时不弹提示——自动检查失败不该打扰用户
 *   （多半是没权限或守护进程暂时不可达，页面上已经有别的地方在报错）。
 */
async function checkImageUpdates(row?: ContainerSummary, silent = false): Promise<void> {
  if (checkingImages.value || !hostId.value) return
  const host = hostId.value
  checkingImages.value = true
  try {
    // ⚠️ **不套用当前的搜索 / 状态筛选**：页头那个「有更新 N」要回答的是
    // 「这台主机上有几个容器有更新」，而不是「当前这一屏有几个」。
    // 筛选一变数字就跳，读的人会以为容器自己变了。
    // 全机检查交给服务端：它按权限收窄后列容器，前端不必为了凑 ID
    // 再拉一次完整列表（多一次往返，还可能与权限口径对不上）。
    const ids = row ? [row.id] : undefined
    const merged: Record<string, ContainerImageUpdateResult> = { ...imageUpdateResults.value }
    const names: Record<string, string> = { ...imageUpdateNames.value }
    const results = await probeContainerImageUpdates(host, ids)
    if (hostId.value !== host) return
    for (const result of results) {
      merged[result.containerId] = result
      if (result.containerName) names[result.containerId] = result.containerName
    }
    imageUpdateResults.value = merged
    imageUpdateNames.value = names
  } catch {
    if (!silent) ElMessage.error(t('container.imageUpdate.checkFailed'))
  } finally {
    checkingImages.value = false
  }
}

/**
 * 拉取最新版镜像并重建容器。
 *
 * ⚠️ **重建会换掉容器 ID**（旧容器改名成 `whalefleet-replaced-…` 保留）。
 * 因此重建完成后必须整页刷新，否则列表里还留着已经死掉的旧 ID。
 */
const updatingImages = ref(false)

async function updateContainers(containerIds: string[]): Promise<void> {
  if (updatingImages.value || !hostId.value || containerIds.length === 0) return
  const host = hostId.value
  updatingImages.value = true
  try {
    const results = await updateContainerImages(host, containerIds)
    if (hostId.value !== host) return
    const failed = results.filter((result) => result.status === 'failed')
    const updated = results.filter((result) => result.status === 'updated')
    if (updated.length > 0) {
      ElMessage.success(t('container.imageUpdate.updateDone', { count: updated.length }))
    }
    if (failed.length > 0) {
      ElMessage.error(t('container.imageUpdate.updatePartial', { failed: failed.length }))
    }
    await load()
    await checkImageUpdates(undefined, true)
  } catch {
    ElMessage.error(t('container.imageUpdate.updateFailed'))
  } finally {
    updatingImages.value = false
  }
}

/**
 * 更新并重建（抽屉发起）。
 *
 * ⚠️ **先确认**：重建会换掉容器 ID 并短暂中断服务，
 * 而「全部更新」一次动的可能是十几个容器——
 * 不可逆的操作不该一点提示都没有。
 */
async function applyImageUpdates(containerIds: string[]): Promise<void> {
  if (containerIds.length === 0) return
  try {
    await ElMessageBox.confirm(
      t('container.imageUpdate.confirmUpdate', { count: containerIds.length }),
      t('container.imageUpdate.confirmTitle'),
      {
        type: 'warning',
        confirmButtonText: t('container.imageUpdate.updateAll'),
        cancelButtonText: t('common.cancel')
      }
    )
  } catch {
    // 用户取消：不是错误，什么都不做。
    return
  }
  await updateContainers(containerIds)
}

/**
 * 列表查询参数（`load` 与 `poll` 共用）。
 *
 * 抽出来是因为这两处一旦各写一遍，排序参数就会只在其中一处漏掉——
 * 而症状是「刚点完排序是对的，5 秒后自己跳回原顺序」，极难自查。
 */
function listParams() {
  return {
    // ⚠️ **搜索与筛选都在服务端**：分页也在服务端内存里做，
    // 前端过滤只能筛到当前页——页脚说 100 个、翻过去只剩 3 个。
    search: queryString(route.query.q),
    label: queryString(route.query.tag),
    state: stateFilter.value,
    pageIndex: pageIndex.value,
    ...(effectivePageSize.value === PAGE_SIZE_ALL
      ? { unpaged: true }
      : { pageSize: effectivePageSize.value }),
    ...(sortField.value ? { sortBy: sortField.value, sortDir: sortOrder.value } : {})
  }
}

/**
 * 搜索 / 筛选变了之后的重新加载。
 *
 * ⚠️ **必须回到第 0 页**：筛完还停在第 3 页，结果一定是空的——
 * 而用户看到的是一个空列表，会以为「这台机器上没有容器了」。
 *
 * ⚠️ **必须清空选择**：选中的行可能已经被筛掉了，
 * 留着它们会让「批量删除」作用在**看不见的容器**上。
 */
async function reloadAfterFilterChange(): Promise<void> {
  pageIndex.value = 0
  clearSelection(tableRef.value)
  tableRef.value?.scrollToTop()
  mobileList.value?.scrollTo()
  await load()
}

/**
 * 关键字搜索（输入去抖 + 回车即时）。
 *
 * ⚠️ **必须解构成顶层绑定**：`<script setup>` 只对**顶层**的 ref 做模板解包。
 * 写成 `const search = useListSearch(...)` 时，模板里的 `search.keyword` 拿到的是
 * **Ref 对象本身**——`v-model` 会把输入框的值写成 "[object Object]"，
 * 而脚本里的 `search.keyword.trim()` 直接抛 `undefined (reading 'trim')`。
 */
const { keyword: search, schedule: scheduleSearch, searchNow } = useListSearch(
  applyFilters
)
search.value = queryString(route.query.q)

async function applyFilters(): Promise<void> {
  await router.push({
    query: {
      ...route.query,
      q: search.value.trim() || undefined,
      status: stateFilter.value,
      tag: labelFilter.value.trim() || undefined
    }
  })
}

watch(
  () => [route.query.q, route.query.status, route.query.tag],
  () => {
    search.value = queryString(route.query.q)
    stateFilter.value = queryState(route.query.status)
    labelFilter.value = queryString(route.query.tag)
    void reloadAfterFilterChange()
  }
)

async function applyMobileFilter(filter: {
  search: string
  label: string
  state: ContainerStateFilter
  sortField: ContainerSortField | null
  sortOrder: 'asc' | 'desc'
  pageSize: number
}): Promise<void> {
  const searchTerm = filter.search.trim()
  const label = filter.label.trim()
  const queryChanged = searchTerm !== queryString(route.query.q) ||
    label !== queryString(route.query.tag) ||
    filter.state !== queryState(route.query.status)
  const optionsChanged = sortField.value !== filter.sortField || sortOrder.value !== filter.sortOrder ||
    pageSize.value !== filter.pageSize

  if (!queryChanged && !optionsChanged) return

  search.value = searchTerm
  labelFilter.value = label
  stateFilter.value = filter.state
  sortField.value = filter.sortField
  sortOrder.value = filter.sortOrder
  if (pageSize.value !== filter.pageSize) onPageSizeChange(filter.pageSize)
  prefs.setContainerStateFilter(filter.state)

  if (queryChanged) await applyFilters()
  else await reloadAfterFilterChange()
}

/**
 * 桌面分组视图回落页长时的**提示**。
 *
 * ⚠️ 只在「真的回落」时提示：判定源是视图模式与布局，
 * 不会每轮轮询都弹一次。
 */
watch(
  () => (isMobile.value ? 'mobile' : viewMode.value === 'group' ? 'grouped' : 'list'),
  (mode) => {
    if (mode !== 'grouped' || pageSize.value !== PAGE_SIZE_ALL) return

    ElMessage.warning(
      `${t('container.view.group')} · ${t('common.pageSizeAllCapped', { max: GROUPED_DESKTOP_MAX_PAGE_SIZE })}`
    )
  }
)

/**
 * 切换状态筛选。
 *
 * 筛选值**记住**（写进用户偏好）：见 `stateFilter` 的说明。
 */
async function onStateFilterChange(next: ContainerStateFilter): Promise<void> {
  stateFilter.value = next
  await applyFilters()
  prefs.setContainerStateFilter(next)
}

/**
 * 四个合法档位。
 *
 * ⚠️ chips 组件的 model 是 `string`（它不知道「失败」是什么意思，
 * 也不该知道——它只负责「点哪个把哪个写回」）。
 * 这里做**收窄**：非法值一律忽略，而不是塞进 `stateFilter`。
 */
const STATE_FILTER_KEYS: readonly string[] = ['all', 'running', 'stopped', 'failed']

/** 把 chips 回传的字符串收窄成合法档位。 */
function isStateFilter(value: string): value is ContainerStateFilter {
  return STATE_FILTER_KEYS.includes(value)
}

/**
 * 状态 chips 的数据源。
 *
 * ⚠️ **`active` 与 `v-model` 必须同源**：两者若由不同来源派生，
 * 就会出现「高亮的那一档和实际筛选的那一档不是同一个」——
 * 而那种错看起来完全正常（药丸高亮是对的、列表也是对的，只有两者对不上），
 * 几乎不可能靠点几下发现。
 */
const stateFilterItems = computed<{ key: ContainerStateFilter; label: string; count: number; active: boolean }[]>(() => [
  {
    key: 'all',
    label: t('container.filter.all'),
    count: counts.value.all,
    active: stateFilter.value === 'all'
  },
  {
    key: 'running',
    label: t('container.filter.running'),
    count: counts.value.running,
    active: stateFilter.value === 'running'
  },
  {
    key: 'stopped',
    label: t('container.filter.stopped'),
    count: counts.value.stopped,
    active: stateFilter.value === 'stopped'
  },
  {
    key: 'failed',
    label: t('container.filter.failed'),
    count: counts.value.failed,
    active: stateFilter.value === 'failed'
  }
])

/** chips 回传档位（值是 `string`，先收窄再走正常流程）。 */
function onStateFilterChipChange(next: string): void {
  if (!isStateFilter(next)) return

  void onStateFilterChange(next)
}

/**
 * 分组结果。
 *
 * ⚠️ **列表模式下 `standalone` 是全部容器、`groups` 为空**——
 * 表格只认这两个来源，页面不必到处写 `if (grouped)`。
 */
/**
 * 桌面分组视图**实际渲染**的容器集合。
 *
 * ⚠️ 只取前 `effectivePageSize` 个：请求本身已经是有界的，
 * 但手机侧「全部」模式会把上千个容器留在内存里——
 * 切回桌面分组视图时若全量渲染，就会复现那 13 秒冻结。
 * 取前 N 个**不是截断**：服务端第 0 页就是这 N 个（顺序一致）。
 */
const tableContainers = computed(() =>
  !isMobile.value && viewMode.value === 'group'
    ? containers.value.slice(0, effectivePageSize.value)
    : containers.value
)

const grouping = computed(() =>
  groupContainers(tableContainers.value, viewMode.value, counts.value.byProject)
)

/**
 * 切换视图模式（列表 ↔ 按项目分组）。
 *
 * ⚠️ **必须清空选择**：两种视图的行集合不同——组行的身份是「项目」，
 * 容器行的身份是容器 id。留下的选择会指向**看不见的行**，
 * 而批量动作是对着那些行发请求的。
 *
 * ⚠️ **不重新拉数据**：两种视图看的是同一批容器，重分组是纯前端的事。
 */
function onViewModeChange(next: ContainerViewMode): void {
  const before = effectivePageSize.value
  viewMode.value = next
  prefs.setContainerViewMode(next)
  clearSelection(tableRef.value)
  tableRef.value?.scrollToTop()
  // ⚠️ 手机端没有表格可滚：视图一换，行序全变了，滚动位置必须回到顶部——
  // 否则用户会停在原来那一屏，而那一屏已经是另一批容器了。
  mobileList.value?.scrollTo()
  void syncBoard()
  void refreshHealth()

  // ⚠️ 桌面分组视图的页长有界：切到分组可能把「全部」变成有界档位，
  // 数据集随之改变，必须重新查询。
  // 手机侧页长不变，因此这里**不会**多发请求（断点切换同理）。
  if (effectivePageSize.value !== before) {
    pageIndex.value = 0
    void load()
  }
}

/**
 * 容器是否处于「活动」一侧（可被停止 / 重启）。
 *
 * ⚠️ 判据不能只是 `state === 'running'`：**已暂停的容器在 Docker 语义里仍是运行中**，
 * 对它显示「启动」既不符合事实（它没停），点下去也只会得到一次「目标状态已达成」的
 * 空操作——用户会以为按钮失灵。过渡态（paused / restarting / removing）全部归到「活动」一侧，
 * 因此这里复用色调映射，而不是再列一次状态名（列两次早晚会漏一个）。
 *
 * ✅ 判定本身放在 `utils/container-actions.ts`（与「哪些动作可做」共用一份），
 * 列表页 / 详情页 / 批量条三处都必须给出**同一个答案**。
 */
function isActiveContainer(container: ContainerSummary): boolean {
  return isActive(container.state)
}

/**
 * 容器是否处于「已暂停」状态。
 *
 * ⚠️ 单独一个判断而不是用色调：色调把 paused 与 restarting 归为同一类「过渡态」，
 * 而这两个状态要的动作完全不同（暂停的能「继续」，重启中的不能）。
 */
function isPaused(container: ContainerSummary): boolean {
  return container.state === 'paused'
}

let listRevision = 0

async function load(): Promise<void> {
  if (!hostId.value) return

  const revision = ++listRevision
  loading.value = true
  try {
    const result = await listContainers(hostId.value, listParams())
    if (revision !== listRevision) return

    containers.value = result.items
    total.value = result.total
    // ⚠️ **计数也要跟着换**：它们是「同一批命中集合」的分面，
    // 换了一批容器还留着旧数字，chips 上就会写着不存在的数量。
    counts.value = result.counts
    // ⚠️ 以**服务端回显**的页码 / 页数为准：请求写 pageSize=5000 时后端会夹到 100，
    // 拿请求里的值去算「还有没有下一页」会得出错误结论。
    pageIndex.value = result.pageIndex
    // 「全部」不回写：回显的是换算后的真实条数（如 57），写回去就把「全部」降级成了「57 条/页」，
    // 之后新增到 60 个容器就再也看不到全部了——而用户当初要的就是"全都列出来"。
    if (pageSize.value !== PAGE_SIZE_ALL) pageSize.value = result.pageSize
    error.value = null

    // 0.6.0：列表变了就要重拉健康信息，并重新对齐指标订阅集合
    void refreshHealth()
    void syncBoard()
  } catch (e) {
    if (revision === listRevision) error.value = e instanceof ApiRequestError ? e.message : String(e)
  } finally {
    if (revision === listRevision) loading.value = false
  }
}

/** 轮询一轮；失败时保留已有数据（单次抖动不该把整页换成错误态）。 */
async function poll(): Promise<void> {
  if (loading.value || error.value !== null || !hostId.value) return
  const revision = ++listRevision

  try {
    const result = await listContainers(hostId.value, listParams())
    if (revision !== listRevision) return

    containers.value = result.items
    total.value = result.total
    // 轮询也换计数：容器的状态变了（起了一个 / 挂了一个），
    // chips 上的数字不跟着变就成了假数字。
    counts.value = result.counts

    void syncBoard()
  } catch {
    // 静默：下一轮还会试。这里不写 error，否则一次网络抖动就变成整页错误态。
  }
}

function startPolling(): void {
  stopPolling()
  const seconds = prefs.containerRefreshSeconds
  if (!hostId.value || !REFRESH_INTERVALS.includes(seconds) || seconds === 0) return

  pollTimer = setInterval(() => {
    if (!document.hidden) void poll()
  }, seconds * 1000)
}

function stopPolling(): void {
  if (pollTimer !== null) {
    clearInterval(pollTimer)
    pollTimer = null
  }
}

function markBusy(containerId: string, busy: boolean): void {
  const next = new Set(busyIds.value)
  if (busy) next.add(containerId)
  else next.delete(containerId)
  busyIds.value = next
}

/* ==================================================================
 * 0.6.0：健康（并入状态列） + 指标列
 * ==================================================================
 *
 * 两者成本模型完全不同，因此分开管理：
 * - 健康是**一次批量 inspect**（10 秒一轮）——容器列表接口不返回结构化健康字段；
 * - 指标列是**持续订阅**（每个容器一条到守护进程的流），默认全关，开一列就多一份成本。
 */

/** 健康信息（容器 ID → 健康与退出原因）；查不到的容器不出现（状态退回「运行中」）。 */
const healthMap = ref<Record<string, ContainerHealthSummary>>({})

/** 健康刷新间隔（毫秒）。不与 5 秒列表轮询同频：那是 N 次 inspect，太密无意义。 */
const HEALTH_REFRESH_INTERVAL = 10_000

let healthTimer: ReturnType<typeof setInterval> | null = null
let visibleHealthTimer: ReturnType<typeof setTimeout> | undefined

const columns = computed(() => prefs.containerColumns)
const trackVisibleContainers = computed(() => virtualRowsEnabled.value ||
  (isMobile.value && pageSize.value === PAGE_SIZE_ALL))

const metricsEnabled = computed(
  () => columns.value.cpu || columns.value.memory || columns.value.network
)

/**
 * 列键 → 词条键。
 *
 * ⚠️ **穷举式 `Record`，不在模板里拼 `t(`container.col.${col}`)`**（见 AGENTS.md）：
 * 拼字符串时少一条词条也不会报错，界面直接显示 `container.col.created` 这种原始路径。
 * 写成 `Record<ContainerColumn, string>` 后，新增列时 TypeScript 会逼着补齐这一行。
 */
const COLUMN_LABELS: Record<ContainerColumn, string> = {
  image: 'container.col.image',
  composeProject: 'container.col.composeProject',
  state: 'container.col.state',
  ports: 'container.col.ports',
  created: 'container.col.created',
  cpu: 'container.col.cpu',
  memory: 'container.col.memory',
  network: 'container.col.network'
}

/** 列选择面板的两个分组（顺序即渲染顺序）。 */
const columnGroups = [
  { key: 'basic', label: 'container.columns.basic', columns: CONTAINER_BASIC_COLUMNS },
  { key: 'metrics', label: 'container.columns.metrics', columns: CONTAINER_METRIC_COLUMNS }
] as const

/** 分批补充当前结果的健康信息，每批遵守端点上限。 */
async function refreshHealth(): Promise<void> {
  if (!hostId.value) return

  const host = hostId.value
  const rows = trackVisibleContainers.value ? visibleContainers.value : containers.value
  const ids = rows.map((container) => container.id)
  if (ids.length === 0) return

  try {
    const next: Record<string, ContainerHealthSummary> = {}
    for (let offset = 0; offset < ids.length; offset += 100) {
      const result = await getContainerHealth(host, ids.slice(offset, offset + 100))
      if (hostId.value !== host || (trackVisibleContainers.value ? visibleContainers.value : containers.value) !== rows) return
      for (const item of result.items) next[item.containerId] = item
    }

    healthMap.value = next
  } catch {
    // 单次失败不打扰用户：健康信息的语义就是「有就给、没有就退回运行中」
  }
}

function startHealthPolling(): void {
  stopHealthPolling()
  void refreshHealth()

  healthTimer = setInterval(() => {
    if (!document.hidden) void refreshHealth()
  }, HEALTH_REFRESH_INTERVAL)
}

function stopHealthPolling(): void {
  clearTimeout(visibleHealthTimer)
  if (healthTimer !== null) {
    clearInterval(healthTimer)
    healthTimer = null
  }
}

/**
 * 指标订阅板：**一条连接**订阅当前页的全部运行中容器。
 *
 * 只订「运行中」的容器：已停止的容器 stats 流会立刻结束，反复订阅只会刷日志。
 */
const board = useContainerStatsBoard({
  hostId: () => hostId.value,
  enabled: () => metricsEnabled.value
})

const series = board.series

function onVisibleRows(rows: ContainerSummary[]): void {
  const changed = rows.length !== visibleContainers.value.length ||
    rows.some((row, index) => row.id !== visibleContainers.value[index]?.id)
  visibleContainers.value = rows
  if (changed && trackVisibleContainers.value) {
    void syncBoard()
    clearTimeout(visibleHealthTimer)
    visibleHealthTimer = setTimeout(() => void refreshHealth(), 200)
  }
}

async function syncBoard(): Promise<void> {
  const ids = metricsEnabled.value
    ? (trackVisibleContainers.value ? visibleContainers.value : containers.value)
        .filter((container) => container.state === 'running').map((c) => c.id)
    : []

  await board.sync(ids)
}

/**
 * 空态的图标 / 标题 / 描述。
 *
 * ⚠️ **分三种情况**：「没搜过且没筛选」= 本来就没有；
 * 「搜了或筛了」= 条件太窄。用户搜了半天看到「该主机上还没有任何容器」，
 * 会以为机器上真的没有容器——而实际只是关键字没对上。
 */
const emptyIcon = computed(() =>
  hasFilter.value ? 'i-carbon-search' : 'i-carbon-cube'
)

const emptyTitle = computed(() =>
  hasFilter.value ? t('container.empty.filtered') : t('container.empty.title')
)

const emptyDescription = computed(() =>
  hasFilter.value ? t('container.empty.filteredHint') : t('container.empty.hint')
)

/** 当前是否带着「搜索关键字」或「状态筛选」。 */
const hasFilter = computed(
  () => search.value.trim().length > 0 || labelFilter.value.trim().length > 0 || stateFilter.value !== 'all'
)

/**
 * 执行一次容器变更，然后立刻刷新列表。
 *
 * 刻意**不等轮询周期**：用户点完「启动」就该看到状态变了，等最多 5 秒会像没生效。
 * 失败时也要 `load()`——否则行内按钮会停在「已启动」的样子，而实际根本没启动。
 */
async function runAction(container: ContainerSummary, action: () => Promise<void>): Promise<void> {
  markBusy(container.id, true)
  try {
    await action()
    ElMessage({ type: 'success', message: t('container.action.done', { name: container.name }) })
  } finally {
    await load()
    markBusy(container.id, false)
  }
}

async function onStart(container: ContainerSummary): Promise<void> {
  await runAction(container, () => startContainer(hostId.value, container.id))
}

async function onStop(container: ContainerSummary): Promise<void> {
  await runAction(container, () => stopContainer(hostId.value, container.id))
}

async function onRestart(container: ContainerSummary): Promise<void> {
  await runAction(container, () => restartContainer(hostId.value, container.id))
}

/** 暂停容器（冻结进程，不释放 CPU 以外的资源）。 */
async function onPause(container: ContainerSummary): Promise<void> {
  await runAction(container, () => pauseContainer(hostId.value, container.id))
}

/** 恢复容器（解除暂停，容器随即继续跑）。 */
async function onResume(container: ContainerSummary): Promise<void> {
  await runAction(container, () => resumeContainer(hostId.value, container.id))
}

/**
 * 终止容器（等价于 `docker kill`：不等待优雅退出）。
 *
 * ⚠️ **单条走信号对话框**：默认 SIGKILL，但也允许指定别的信号，
 * 而非终止信号只是「发个信号」、容器可能继续跑——那句话必须让用户先看到。
 */
function onKill(container: ContainerSummary): void {
  operationTarget.value = container
  operationDialogs.value?.openKill([{ id: container.id, name: container.name }])
}

/**
 * 手机端的**资源名称确认**目标（设计稿 10-operations 第 7 张图）。
 *
 * ⚠️ `null` = 当前没有待确认的删除。
 */
const dangerTarget = ref<ContainerSummary | null>(null)

/** 名称确认对话框是否打开。 */
const dangerConfirmVisible = ref(false)

/** 待确认的容器是否正在运行（决定要不要提示「需要强制删除」）。 */
const dangerRunning = computed(
  () => dangerTarget.value !== null && isActiveContainer(dangerTarget.value)
)

watch(dangerConfirmVisible, (open) => {
  // 关掉对话框就把目标清掉：留着会让下一行的删除按钮继承上一次的确认状态。
  if (!open) dangerTarget.value = null
})

watch(isMobile, (narrow) => {
  // ⚠️ 旋转离开手机布局时必须**主动关掉**确认框：
  // 组件带 `v-if="isMobile"`，离开时它被卸载但 `dangerConfirmVisible` 仍是 `true`，
  // 转回手机就会**重新弹出一个还开着的确认框**——用户刚-rotated 回来就看到一个陌生对话框。
  if (!narrow) dangerConfirmVisible.value = false
})

/**
 * 删除容器。
 *
 * 运行中的容器需要 `force`，而 force 会跳过优雅停止——容器内未落盘的数据会丢，
 * 这是不可逆的。因此默认**不**勾选强制，提示必须出现在确认框里而不是藏进按钮 tooltip。
 *
 * ⚠️ **手机端走「资源名称确认」**（`MobileDangerConfirm`）：
 * 触屏上「误触就删掉一个容器」的概率远高于鼠标，而容器有名字 ⇒
 * 让用户**输入名字**来确认「我知道删的是哪一个」。
 * 桌面上保留 `ElMessageBox.confirm`——本次改动的范围是移动端，不动桌面交互。
 */
async function onRemove(container: ContainerSummary): Promise<void> {
  const running = isActiveContainer(container)

  if (isMobile.value) {
    dangerTarget.value = container
    dangerConfirmVisible.value = true
    return
  }

  try {
    // 用 VNode 而不是带 `\n` 的字符串：EP 的 message 走 `innerText` 渲染，
    // `\n` 不会变成换行——两段提示会挤成一行，而「正在运行、需强制」这句恰恰最不能被忽略。
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('container.confirm.remove.message', { name: container.name })),
        running
          ? h('span', { class: 'text-status-warn text-xs' }, t('container.confirm.remove.running'))
          : null
      ]),
      t('container.confirm.remove.title'),
      {
        confirmButtonText: running ? t('container.confirm.remove.force') : t('common.confirm'),
        cancelButtonText: t('common.cancel'),
        type: running ? 'warning' : 'info'
      }
    )
  } catch {
    // 用户取消：不是错误，安静退出。
    return
  }

  await runAction(container, () => removeContainer(hostId.value, container.id, running))
}

/**
 * 名称匹配后真正删除。
 *
 * ⚠️ 目标与「是否运行中」都要**在清空状态之前**取出来：
 * `dangerTarget` 一被清空，`dangerRunning` 就跟着变成 `false`。
 */
async function confirmDangerRemove(): Promise<void> {
  const target = dangerTarget.value
  if (target === null) return

  const running = isActiveContainer(target)
  dangerConfirmVisible.value = false
  dangerTarget.value = null

  await runAction(target, () => removeContainer(hostId.value, target.id, running))
}

async function goToPage(next: number): Promise<void> {
  if (next < 0 || next >= pageCount.value) return

  pageIndex.value = next
  await load()
}

/**
 * 换每页条数。
 *
 * ⚠️ 这里**只更新本地状态、不发请求**：ListPagination 在改页大小时会同时抛
 * `update:pageSize` 与 `update:pageIndex`(0)，两个事件各接一个处理器。
 * 若这里也 load()，一次改页大小就会打两遍请求——而轮询期间的两份响应会互相覆盖，
 * 表现为列表闪一下才停。真正的查询统一由 `goToPage(0)` 触发。
 * 理由见 ListPagination 的 onSizeChange。
 */
function onPageSizeChange(size: number): void {
  usePreferencesStore().setPageSize(size)
  pageSize.value = size
}

/**
 * 表头排序。
 *
 * ⚠️ 必须回到第 0 页：按「大小」排序后，原来第 1 页的内容整体挪到了第 5 页，
 * 停在原页码只会看到一片无关的行，而用户会以为排序没生效。
 *
 * `prop` 传的是**列的 prop**，这里靠一张表映射回后端的 `sortBy`。
 * 直接把 prop 写成 `sortBy` 的值会引入"展示字段名"与"接口字段名"两套词汇，
 * 改接口字段名时就得同步改模板字符串——不如显式列出来。
 */
const SORT_PROPS: Record<string, ContainerSortField> = {
  name: 'name',
  image: 'image',
  state: 'state',
  created: 'created'
}

async function onSortChange({ prop, order }: { prop: string | null; order: string | null }): Promise<void> {
  // `order` 为 null 表示用户点了第三次表头、取消了排序
  const field = prop ? SORT_PROPS[prop] : undefined

  sortField.value = order && field ? field : null
  tableRef.value?.scrollToTop()
  sortOrder.value = order === 'ascending' ? 'asc' : 'desc'
  pageIndex.value = 0
  await load()
}

function onSelectionChange(rows: ContainerSummary[]): void {
  selected.value = rows
}

function clearSelection(table: { clearSelection: () => void } | null): void {
  table?.clearSelection()
  selected.value = []
}

/**
 * 批量动作：逐个执行并**汇总**结果，而不是"第一个失败就中断"。
 *
 * 中断的坏处很实际：选 10 个容器删 8 个失败 2 个，用户看到的是"删了 0 个"，
 * 却不知道那 8 个其实已经删掉了——重试会再删一遍（已删的报 1401）。
 * 逐个 `catch` 后汇总，报错时明确列出失败项。
 *
 * ⚠️ **全部动作都逐条调用**（0.7.0）：服务端不再有容器批量端点。
 * 逐条调用的代价只是几个来回，而它换来了「哪一条失败、为什么」——
 * 那是批量操作里唯一真正重要的信息。
 *
 * ⚠️ **失败项必须带上原因**（0.7.0）：只列名字的话，用户看到
 * 「web-api 失败」却不知道是「容器不在了」还是「端口被占」——
 * 两条原因对应的下一步完全不同，而界面上无法区分。
 */
async function batchRun(
  label: string,
  action: (container: ContainerSummary) => Promise<void>
): Promise<void> {
  const targets = [...selected.value]
  if (targets.length === 0) return

  batchBusy.value = true
  const failed: { name: string; reason: string }[] = []

  try {
    // 并发执行：容器数受页大小限制（≤100），且这些操作互不依赖，
    // 串行会让"删 100 个"变成 100 次往返。Promise.allSettled 而不是 all——
    // 一个 reject 会让整个 all 提前抛，剩下的请求还在飞，结果就说不清了。
    await Promise.allSettled(
      targets.map(async (container) => {
        try {
          await action(container)
        } catch (e) {
          failed.push({
            name: container.name,
            reason: e instanceof Error ? e.message : String(e)
          })
        }
      })
    )

    const done = targets.length - failed.length
    if (failed.length === 0) {
      ElMessage({ type: 'success', message: t('container.batch.done', { action: label, count: done }) })
    } else if (isMobile.value) {
      // ⚠️ 手机端开**逐项结果面板**（设计稿第 9 张图）：
      // 名字 + 原因一起列出来，原因才是用户下一步的依据。
      batchResultTitle.value = t('mobile.containers.batchResultTitle', { action: label })
      batchResultItems.value = targets.map((container) => {
        const failure = failed.find((item) => item.name === container.name)
        return {
          name: container.name,
          reason: failure?.reason,
          detail: failure ? undefined : t('mobile.batch.successDetail')
        }
      })
      batchResultSucceeded.value = done
      batchResultFailed.value = failed.length
      batchResultVisible.value = true
    } else {
      // 桌面上保留原来的 toast（本次改动的范围是移动端）
      const details = failed.map((item) => `${item.name}（${item.reason}）`).join('、')

      ElMessage({
        type: 'warning',
        message: t('container.batch.partial', {
          action: label,
          done,
          failed: failed.length,
          names: details
        }),
        showClose: true
      })
    }
  } finally {
    await load()
    batchBusy.value = false

    // ⚠️ **只保留失败的那几条**：成功的已经不在列表里了，
    // 失败的要留着，用户才能直接再点一次批量动作重试（不用重新勾一遍）。
    //
    // ⚠️ **只在手机端做**：桌面的勾选由 `ContainerListTable` 自己维护，
    // 直接改 `selected` 会被表格自己的 `selection-change` 覆盖回去。
    if (isMobile.value && failed.length > 0) {
      const failedNames = new Set(failed.map((item) => item.name))
      selected.value = targets.filter((container) => failedNames.has(container.name))
    }
  }
}

async function batchStart(): Promise<void> {
  await batchRun(t('container.action.start'), (c) => startContainer(hostId.value, c.id))
}

async function batchStop(): Promise<void> {
  await batchRun(t('container.action.stop'), (c) => stopContainer(hostId.value, c.id))
}

async function batchRestart(): Promise<void> {
  await batchRun(t('container.action.restart'), (c) => restartContainer(hostId.value, c.id))
}

async function batchPause(): Promise<void> {
  await batchRun(t('container.action.pause'), (c) => pauseContainer(hostId.value, c.id))
}

async function batchResume(): Promise<void> {
  await batchRun(t('container.action.resume'), (c) => resumeContainer(hostId.value, c.id))
}

/**
 * 批量删除（逐条调 `remove`）。
 *
 * ⚠️ **不走服务端批量端点**：容器侧已不再提供 `batch-remove`，
 * 逐条调用才能给出「哪一条失败、为什么」。
 *
 * 与单个删除同一条原则——不可逆，必须确认；但确认框里要说明两件单条版没说的事：
 *  1. **有多少个正在运行**（force 会跳过优雅停止，数据会丢）
 *  2. **一次性删 N 个**，让人有机会发现勾选范围不对（批量操作最常见的事故）
 * 不给「取消勾选强制」——N 个容器逐个确认强删，交互成本高到会让人闭眼点确认。
 *
 * 失败是**逐条汇报**的：`batchRun` 会把每一条失败连原因一起列出来。
 */
async function batchRemove(): Promise<void> {
  const targets = [...selected.value]
  if (targets.length === 0) return

  const running = targets.filter((c) => isActive(c.state))

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('container.batch.confirm.message', { count: targets.length })),
        running.length > 0
          ? h('span', { class: 'text-status-warn text-xs' }, t('container.batch.confirm.running', { count: running.length }))
          : null
      ]),
      t('container.batch.confirm.title'),
      {
        confirmButtonText: t('container.batch.confirm.submit'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  await batchRun(t('container.action.remove'), (c) =>
    removeContainer(hostId.value, c.id, isActive(c.state))
  )
}

/**
 * 批量动作的统一入口（工具条按动作类型分发）。
 *
 * ⚠️ **一处分发而不是每个按钮各绑各的**：动作表（`ContainerBatchActions`）与执行逻辑
 * 分处两个文件，靠一张 `ContainerAction` 联合类型对齐；
 * 若各按钮各绑各的，加一个动作要改两处，而漏改的那处症状是
 * 「按钮出现了但点了没反应」。
 */
async function onBatchAction(action: ContainerAction): Promise<void> {
  switch (action) {
    case 'start':
      await batchStart()
      break
    case 'stop':
      await batchStop()
      break
    case 'restart':
      await batchRestart()
      break
    case 'pause':
      await batchPause()
      break
    case 'resume':
      await batchResume()
      break
    case 'kill':
      await batchKill()
      break
    case 'remove':
      await batchRemove()
      break
  }
}

/**
 * 批量终止（SIGKILL）。
 *
 * ⚠️ 走的是**逐条**删除接口而不是批量端点——服务端已不再提供容器批量端点，
 * 而逐条调用能给出「哪一条失败、为什么」。
 */
async function batchKill(): Promise<void> {
  const targets = [...selected.value]
  if (targets.length === 0) return

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('container.batch.killConfirm.message', { count: targets.length }))
      ]),
      t('container.batch.killConfirm.title'),
      {
        confirmButtonText: t('container.batch.killConfirm.submit'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  await batchRun(t('container.action.kill'), (c) => killContainer(hostId.value, c.id, 'SIGKILL'))
}

async function onCreated(): Promise<void> {
  createDialogVisible.value = false
  pageIndex.value = 0
  await load()
}

/* ==================================================================
 * 控制台改版：按 Compose 项目分组的**组级动作**
 * ================================================================== */

/**
 * 编排任务的进度跟踪。
 *
 * ⚠️ 停止项目是**异步任务**（后端返回 202 + 任务标识），
 * 必须轮询到终态才知道成没成功——发完请求就提示「已停止」是撒谎。
 */
const composeTask = useComposeTask()

/** 正在停止的项目名集合：让组行的按钮各自转圈，而不是整页转圈。 */
const busyProjects = ref<Set<string>>(new Set())

/**
 * 停止整个 Compose 项目。
 *
 * ⚠️ **确认框文案必须独立于单容器版**：两者后果不同——
 * 单容器停的是「这一个」，停项目停的是「这一整个项目的全部容器」。
 * 复用同一句文案，用户会以为只停了一个。
 *
 * ⚠️ **容器会保留**（`docker compose stop` 的语义，可以再次启动）——
 * 这句必须写进确认框，否则用户会以为项目被删了。
 *
 * ⚠️ **停的是整个项目，不止当前页**：后端按项目名操作，与分页无关。
 */
async function stopComposeGroup(project: string): Promise<void> {
  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('container.group.stop.message', { name: project })),
        h('span', { class: 'text-status-warn text-xs' }, t('container.group.stop.keep'))
      ]),
      t('container.group.stop.title'),
      {
        confirmButtonText: t('container.group.stop.submit'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    // 用户取消：不是错误，安静退出。
    return
  }

  busyProjects.value = new Set([...busyProjects.value, project])

  const snapshot = await composeTask.run(
    hostId.value,
    (taskId) => stopComposeProject(hostId.value, { name: project, taskId }),
    load
  )

  busyProjects.value = new Set(
    [...busyProjects.value].filter((name) => name !== project)
  )

  if (snapshot?.status === 'failed') {
    ElMessage.error(snapshot.errorMessage || t('compose.task.failed'))
    return
  }

  if (snapshot) {
    ElMessage.success(t('compose.task.succeeded'))
  }
}

/**
 * 进入编排详情。
 *
 * ⚠️ **传原始项目名**（不自己 encodeURIComponent）：vue-router 会再编码一次，
 * 详情页拿到的名字永远对不上（AGENTS.md 陷阱 12）。
 */
function openComposeDetail(project: string): void {
  void router.push({
    name: 'host-compose-detail',
    params: { hostId: hostId.value, name: project }
  })
}

function openLogs(container: ContainerSummary): void {
  void router.push({
    name: 'host-container-logs',
    params: { hostId: hostId.value, id: container.id }
  })
}

function openInspect(container: ContainerSummary): void {
  void router.push({
    name: 'host-container-inspect',
    params: { hostId: hostId.value, id: container.id }
  })
}

/**
 * 导出（0.14.0）。
 *
 * 容器导出（`docker export`）导出的是**文件系统快照**，不含镜像历史、不含卷内容，
 * 也不含容器的运行配置——要「完整复制一个容器」请走「生成 docker run 命令」。
 * 界面必须在对话框里说清这一点，否则用户会拿它当备份。
 */
function openExport(container: ContainerSummary): void {
  exportTarget.value = container
  exportDialogVisible.value = true
}

/** 导出对话框状态。 */
const exportDialogVisible = ref(false)
const exportTarget = ref<ContainerSummary | null>(null)

/**
 * 行内动作的**分发**（0.16.0）。
 *
 * ## 为什么要拆成「组件画 / 页面执行」
 * 行动作列的内容搬进了 `ContainerRowActions`（组件）：它只管**画**
 * ——有哪些按钮、什么图标、什么时候禁用、文案是什么。
 * 「点了之后做什么」留在这里：组件不认识路由、对话框与请求，
 * 页面也不认识按钮的图标，两边只通过动作标识（`ContainerRowActionKey`）对齐。
 *
 * ## 为什么不能把这段逻辑搬进组件
 * 组件是被虚拟列表**复用**的：窗口滑动时同一个组件实例会拿到不同的行。
 * 若把执行逻辑放进去，就得把页面的处理函数当 prop 传下去——
 * 而那些函数每次渲染都是新引用 ⇒ props 比较永远不相等 ⇒
 * **复用行也会整格重渲染**（0.16.0 之前的慢帧就是这么来的）。
 * 现在组件的 props 只有 `row` 与 `busy` 两个稳定值 ⇒ 复用行整格跳过。
 */
function onRowAction(key: ContainerRowActionKey, container: ContainerSummary): void {
  switch (key) {
    case 'detail':
      openInspect(container)
      return
    case 'power':
      // ⚠️ **已暂停时是「继续」而不是「停止」**（暂停中的进程收不到 SIGTERM）。
      if (isPaused(container)) onResume(container)
      else if (isActiveContainer(container)) onStop(container)
      else onStart(container)
      return
    case 'restart':
      onRestart(container)
      return
    case 'logs':
      openLogs(container)
      return
    case 'terminal':
      if (canPerform('terminal', container.state)) {
        void router.push({
          name: 'host-container-terminal',
          params: { hostId: hostId.value, id: container.id }
        })
      }
      return
    case 'export':
      openExport(container)
      return
    case 'remove':
      onRemove(container)
      return
    case 'pause':
      onPause(container)
      return
    case 'resume':
      onResume(container)
      return
    case 'kill':
      onKill(container)
      return
    case 'rename':
      openOperation(container, () => operationDialogs.value?.openRename())
      return
    case 'update':
      openOperation(container, () => operationDialogs.value?.openUpdate())
      return
    case 'duplicate':
      openOperation(container, () => operationDialogs.value?.openDuplicate())
      return
    case 'recreate':
      openOperation(container, () => operationDialogs.value?.openRecreate())
      return
    case 'edit':
      openOperation(container, () => operationDialogs.value?.openEdit())
      return
    case 'add-volumes':
      openOperation(container, () => operationDialogs.value?.openAddVolumes())
      return
  }
}

/**
 * 打开某个操作对话框，并把它绑定到 `container`。
 *
 * ⚠️ **先设 `target` 再开对话框**：对话框读的是 `target`，
 * 顺序反了就会拿到上一个容器——那是最难被发现的一类 bug。
 */
function openOperation(container: ContainerSummary, open: () => void): void {
  operationTarget.value = container
  open()
}

/** 对话框里操作成功后刷新列表（各操作的影响面不同，统一走整页刷新最省心）。 */
async function onOperationDone(): Promise<void> {
  await load()
}

watch(
  hostId,
  (id) => {
    if (!id) return

    startPolling()
    pageIndex.value = (isMobile.value ? sourcePage() : undefined) ?? 0
    collapsedGroups.value.clear()
    selecting.value = false
    visibleContainers.value = []
    error.value = null
    // 换主机等于换了一批完全不同的行：不清选择的话，批量删除会作用到上一台主机的容器上
    selected.value = []
    // 健康信息与指标缓存同样属于「上一台主机」，一并清掉
    healthMap.value = {}
    imageUpdateResults.value = {}
    void board.stop()
    void load().then(() => {
      if (!error.value && isMobile.value) {
        const virtualScroll = pageSize.value === PAGE_SIZE_ALL
          ? (id: string) => mobileList.value?.scrollTo(id)
          : undefined
        void restoreScroll(virtualScroll)
      }
      startHealthPolling()
      // ⚠️ **自动检查一次**：镜像更新的标记是这一页最有价值的信号之一，
      // 却要用户先点一次「全部检查」才出现——那等于让功能自己隐身
      // （竞品 Portainer / Komodo 都是在页面加载时自动查的）。
      // 失败静默：多半是没权限或守护进程暂时不可达，别用弹窗打扰。
      void checkImageUpdates(undefined, true)
    })
  },
  { immediate: true }
)

// 指标列开关变化时重解订阅：关掉最后一列就该把所有流退掉
watch(metricsEnabled, () => {
  void syncBoard()
})

onMounted(() => {
  // 从后台切回来时立刻补一轮：否则用户会盯着暂停前那一份数据，而空白可能长达几分钟。
  const onVisible = () => {
    if (!document.hidden && prefs.containerRefreshSeconds > 0) void poll()
  }
  document.addEventListener('visibilitychange', onVisible)
  onBeforeUnmount(() => document.removeEventListener('visibilitychange', onVisible))
})

watch(() => prefs.containerRefreshSeconds, startPolling)
onBeforeUnmount(() => {
  disposed = true
  stopPolling()
})
onBeforeUnmount(stopHealthPolling)

/**
 * 事件驱动的刷新（0.5.0）。
 *
 * ## 为什么还需要轮询
 * 服务端推送的是**容器异常退出**（`die` / `oom`）——「容器停了」这种**正常**
 * 的退出不在事件流里（那属于业务动作，页面自己知道）。
 * 所以轮询不能取消，它仍是「状态变化」的唯一可靠来源；
 * 事件只是把「出事」的那一类**提前**告诉用户。
 *
 * ## 为什么去抖 500ms
 * 守护进程可能在几秒内报出一批容器退出（一次批量重启就会）。
 * 每次事件都刷一次列表等于把页面抽成闪烁的——去抖后只刷最后那一次。
 */
const REFRESH_DEBOUNCE = 500

/** 去抖定时器。 */
let refreshTimer: ReturnType<typeof setTimeout> | null = null

/** 退订函数。 */
let unsubscribeDied: (() => void) | null = null

/**
 * 去抖刷新。
 */
function scheduleRefresh(): void {
  if (refreshTimer !== null) clearTimeout(refreshTimer)

  refreshTimer = setTimeout(() => {
    refreshTimer = null
    void poll()
  }, REFRESH_DEBOUNCE)
}

/**
 * 处理容器退出事件。
 *
 * @param event 事件。
 */
function onContainerDied(event: { hostId: string }): void {
  // 只关心当前主机的事件：全局通知流里包含其它主机的容器。
  if (event.hostId !== hostId.value) return

  scheduleRefresh()
}

/** 订阅（或退订）容器退出事件。 */
function syncEventSubscription(): void {
  unsubscribeDied?.()
  unsubscribeDied = null

  if (prefs.realtimeContainers) {
    unsubscribeDied = subscribeContainerDied(onContainerDied)
  }
}

watch(() => prefs.realtimeContainers, syncEventSubscription)

onMounted(syncEventSubscription)

onBeforeUnmount(() => {
  unsubscribeDied?.()
  unsubscribeDied = null

  if (refreshTimer !== null) {
    clearTimeout(refreshTimer)
    refreshTimer = null
  }
})
</script>

<template>
  <div>
    <MobileContainerList
      v-if="isMobile"
      ref="mobileList"
      :host-id="hostId"
      :filter="{ search, label: labelFilter, state: stateFilter, sortField, sortOrder, pageSize }"
      :state-items="stateFilterItems"
      :loading="loading"
      :error="error"
      :empty-description="emptyDescription"
      :total="total"
      :page-index="pageIndex"
      :page-count="pageCount"
      :grouping="grouping"
      :grouped="viewMode === 'group'"
      :collapsed="collapsedGroups"
      :selecting="selecting"
      :selected="selected"
      :busy-ids="busyIds"
      :busy-projects="busyProjects"
      :batch-busy="batchBusy"
      :health="healthMap"
      :image-updates="imageUpdateResults"
      :batch-reason="mobileBatchReason"
      @apply="applyMobileFilter"
      @refresh="load"
      @create="createDialogVisible = true"
      @image-updates="updateDrawerVisible = true"
      @change-view="onViewModeChange(viewMode === 'list' ? 'group' : 'list')"
      @select-mode="setMobileSelection"
      @selection="onSelectionChange"
      @page="goToPage"
      @open="openInspect"
      @action="onRowAction"
      @batch="onBatchAction"
      @visible-rows="onVisibleRows"
      @toggle-group="toggleGroup"
      @open-group="openComposeDetail"
      @stop-group="stopComposeGroup"
      @filter-open="mobileFilterOpen = $event"
    />

    <PageHeader
      v-if="!isMobile"
      icon="i-carbon-cube"
      :title="t('nav.containers')"
      :title-tip="t('page.containers.subtitle')"
      narrow
    >
      <template #actions>
        <!--
          **视图切换 + 状态 chips**（控制台改版）。

          ⚠️ **两者都放页头，不放工具条**：它们回答的是「我在看什么」，
          而不是「这一页有哪些控件」。工具条是**行的**操作区
          （搜索、批量、刷新、列设置），把状态档位塞进去会让筛选离表格更远。

          ⚠️ **状态筛选从工具条移到了这里**：早先是工具条上的一个下拉，
          而下拉把「有哪几档、各有多少个」藏在一层折叠里——
          想看「失败有几个」得先点开才知道那个选项存在。
          而这一页最重要的判断恰恰是「有多少个不正常的」。
        -->
        <ViewModeSwitch :model-value="viewMode" @update:model-value="onViewModeChange" />

        <StatusFilterChips
          :model-value="stateFilter"
          :items="stateFilterItems"
          @update:model-value="onStateFilterChipChange"
        />

        <!--
          **镜像更新汇总**（0.15.0）。

          ⚠️ **放页头而不是工具条**：它回答的是「这台主机上有没有东西该处理」，
          是与状态筛选同级的**概览**，不是「这一页有哪些控件」。
          工具条是行的操作区（搜索 / 批量 / 刷新 / 列设置）。

          ⚠️ **有更新时才变黄**：绝大多数主机永远是「已是最新」，
          一枚常黄的按钮会让整页一直像在报警。
        -->
        <button
          type="button"
          class="app-chip cursor-pointer select-none"
          :class="updateChipClass"
          :aria-label="t('container.imageUpdate.center')"
          @click="updateDrawerVisible = true"
        >
          <span class="i-carbon-renew !w-[1em] !h-[1em]" />
          <span>{{ t('container.imageUpdate.center') }}</span>
          <span
            v-if="imageUpdateSummary.available > 0"
            class="app-tabular font-medium"
          >{{ imageUpdateSummary.available }}</span>
        </button>

        <!--
          页头只留「新建容器」：
          刷新、搜索、批量动作都收进下方卡片头部的工具条——
          它们都是**列表的**控件，与表格挨在一起才用得顺手；
          放在页头会让它们离表格太远（中间隔着一整块卡片标题区）。
        -->
        <el-button type="primary" @click="createDialogVisible = true">
          {{ t('container.action.create') }}
        </el-button>
      </template>
    </PageHeader>

    <SectionCard v-if="!isMobile" density="flush">
      <template #actions>
        <!--
          列表工具条（搜索 + 批量动作 + 刷新 + 显示列）。

          ⚠️ **状态筛选不在这里**：它搬到了页头（状态 chips）。
          工具条是**行的**操作区，状态档位是「我在看哪一类」——
          两者混在一排里时，工具条会被读成「筛选栏 + 操作栏」的一锅端。

          ⚠️ 批量按钮**常驻**：早先是「选中才出现」，
          那种模型的入口不可发现——页面上没有任何东西提示「勾选行之后能批量操作」。
          现在按钮一直在那儿，没勾选时禁用（禁用原因写在 tooltip 里）。
        -->
        <ListToolbar :selected-count="selected.length" :busy="batchBusy">
          <template #filters>
            <!--
              搜索框：输入去抖（300ms）+ 回车即时 + 可清空。
              ⚠️ `!w-40` 的 `!` 不能省：Element Plus 把 `el-input` 的宽度写死成
              `var(--el-input-width)`（默认 100%），同特异度下 EP 赢，工具类会被吃掉。
            -->
            <el-input
              v-model="search"
              class="!w-40 sm:!w-56"
              clearable
              :placeholder="t('container.search.placeholder')"
              @input="scheduleSearch"
              @keyup.enter="searchNow"
              @clear="searchNow"
            >
              <template #prefix><span class="i-carbon-search" /></template>
            </el-input>
            <el-input
              v-model="labelFilter"
              class="!w-full mobile:!flex-none sm:!w-40"
              clearable
              :aria-label="t('container.filter.label')"
              :placeholder="t('container.filter.label')"
              @change="applyFilters"
            />
          </template>

          <template #batch="{ count, busy }">
            <!--
              七个批量动作（启动 / 停止 / 重启 / 删除 / 终止 / 暂停 / 继续）。

              ⚠️ **常驻**：早先是「选中才出现」，
              那种模型的入口不可发现——页面上没有任何东西提示「勾选行之后能批量操作」。
              现在按钮一直在那儿，没勾选时禁用（禁用原因写在 tooltip 里）。

              ⚠️ **自适应**：宽度不够时低频的三个（终止 / 暂停 / 继续）收进「更多」下拉，
              避免工具条折行后被读成「筛选栏的第二行」。详见 `ContainerBatchActions`。
            -->
            <ContainerBatchActions
              :states="selectedStates"
              :busy="busy || count === 0"
              @run="onBatchAction"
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

            <el-popover placement="bottom-end" :width="180" trigger="click">
              <template #reference>
                <el-button text :aria-label="t('container.refresh.settings')">
                  <template #icon><span class="i-carbon-settings-adjust" /></template>
                </el-button>
              </template>

              <div class="text-sm font-medium">{{ t('container.refresh.settings') }}</div>
              <el-radio-group
                v-model="prefs.containerRefreshSeconds"
                :aria-label="t('container.refresh.settings')"
                class="!flex flex-col !items-start"
              >
                <el-radio v-for="seconds in REFRESH_INTERVALS" :key="seconds" :value="seconds">
                  {{ seconds === 0
                    ? t('container.refresh.off')
                    : t('container.refresh.seconds', { seconds }) }}
                </el-radio>
              </el-radio-group>
            </el-popover>

            <!--
              显示列（0.6.0 起；0.12.0 扩到基础信息列）。
              ⚠️ 指标列默认全关：每开一列，每个可见容器就多占一条到守护进程的流。
              ⚠️ 健康**不在这里**：它已并入「状态」列（见 ContainerStatusBadge），
              再给一个独立开关等于让人以为「关掉就不看健康了」——实际上关不掉。
              ⚠️ 名称列**不在开关里**：它可是行身份 + 进详情的唯一入口。

              压成图标放在工具条最右：它是个「偶尔用一次」的低频开关，
              文字按钮会让它看起来跟刷新 / 新建是同一量级的东西。

              ⚠️ **tooltip 必须挂在按钮内部的图标上，不能套在按钮外面**：
              `el-popover` 的 reference 插槽只认**一个元素**（EP 的 `OnlyChild` 把插槽里的
              第一个节点 `cloneVNode` 出来，再把触发器的事件处理器合并上去）。往里塞一个
              `el-tooltip` **组件**时，合并上去的 `onClick` 落到了组件上而不是 DOM 节点上，
              组件又不会把它转发下去——popover 的点击触发器因此**永远绑不上**，
              症状就是「点按钮毫无反应」（tooltip 正常，菜单不弹）。
              所以：外层 reference 是**按钮本身**，tooltip 挂在按钮**里面的图标**上。

              ⚠️ tooltip 放**上方**（`placement="top"`）：菜单面板从下方展开，
              tooltip 若也在下方，浮层会盖在面板的角上并**吃掉落在那儿的点击**。
            -->
            <el-popover placement="bottom-end" :width="240" trigger="click">
              <template #reference>
                <el-button text class="!px-1.5" :aria-label="t('container.columns.title')">
                  <el-tooltip
                    :content="t('container.columns.title')"
                    placement="top"
                    :show-after="TIP_DELAY_MS"
                  >
                    <span class="i-carbon-column text-base" />
                  </el-tooltip>
                </el-button>
              </template>

              <!--
                两组分开：基础信息列**只影响渲染**（关掉不省任何请求），
                而指标列每开一个就多一条到守护进程的流。
                成本模型不同的东西混成一列复选框，用户会以为它们在等价地「多占一点资源」。

                `gap-3` 放在**外层**而不是每个分组自己身上：分组之间的间隔要比
                组标题与它自己的复选框之间更大，否则第二个组标题看起来像是第一个组的最后一项。
              -->
              <div class="flex flex-col gap-3">
                <div v-for="group in columnGroups" :key="group.key" class="flex flex-col gap-1.5">
                  <p class="text-xs font-medium text-content-muted">
                    {{ t(group.label) }}
                  </p>
                  <el-checkbox
                    v-for="column in group.columns.filter(key => key !== 'composeProject' || viewMode === 'list')"
                    :key="column"
                    :model-value="columns[column]"
                    @change="prefs.setContainerColumn(column, $event as boolean)"
                  >
                    {{ t(COLUMN_LABELS[column]) }}
                  </el-checkbox>
                </div>
              </div>

              <!--
                名称列不可关：它是行身份 + 进详情的唯一入口。
                不说清楚的话，用户在面板里找不到「名称」会以为漏了一项。
              -->
              <p class="mt-2 text-xs text-content-faint">
                {{ t('container.columns.nameFixed') }}
              </p>

              <!-- 代价说明放在面板里：图标按钮的 tooltip 只有一行，说不下「为什么默认关闭」 -->
              <p class="mt-2 border-t border-line-subtle pt-2 text-xs text-content-faint">
                {{ t('container.columns.hint') }}
              </p>
            </el-popover>
          </template>
        </ListToolbar>
      </template>

      <!-- 错误态给整块内容位，而不是只弹一个 toast：
           容器页是「要看清单」的场景，弹完就没了的提示等于没说。 -->
      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <template v-else>
        <!--
          表格本体抽到了 `ContainerListTable`（0.10.0）：
          编排详情页要展示「按 compose 项目过滤出来的容器」，
          两处必须**渲染得一模一样**——抄第二遍的话，
          容器列表页改了端口展示规则，编排详情页不会跟着改，
          用户会在两个页面看到同一批容器的不同信息量。

          行动作列由本页提供（插槽）：两个页面的动作不一样
          （本页有「删除」与「更多」下拉，编排页给的是「终端」）。
        -->
        <ContainerListTable
          ref="tableRef"
          :containers="grouping.standalone"
          :groups="grouping.groups"
          :grouped="viewMode === 'group'"
          :expanded-group-keys="grouping.groups.filter(({ key }) => !collapsedGroups.has(key)).map(({ key }) => key)"
          @toggle-group="toggleGroup"
          :virtual="virtualRowsEnabled"
          :image-updates="imageUpdateResults"
          :selected-rows="selected"
          @visible-rows="onVisibleRows"
          :health-map="healthMap"
          :series="series"
          :columns="columns"
          :show-compose-project="viewMode === 'list'"
          :loading="loading"
          @open-detail="openInspect"
          @selection-change="onSelectionChange"
          @sort-change="onSortChange"
        >
          <!--
            **组级动作**（控制台改版）：停止整个项目 + 进入编排详情。

            ⚠️ **与子行动作分开插槽**：两者作用对象不同（项目 vs 容器），
            混在一排图标里会让人点错——而点错的后果是停掉一整个项目。

            ⚠️ **不用下拉**：组级只有两个动作，且「停止项目」是高频且需要看得见的——
            藏进「更多」等于把它藏起来。
          -->
          <template #group-actions="{ group }">
            <!--
              ⚠️ 与容器行用**同一套外观**（`appearance="outlined"`）：
              组行与容器行在**同一列**里，两者长得不一样会被读成两套控件。
            -->
            <!--
              ⚠️ **图标是 `i-carbon-stop`（■）而不是 `i-carbon-pause`（⏸）**：
              「暂停」与「停止」是两个不同的语义——暂停挂起进程、停止才终止运行，
              用 ⏸ 表示「停止项目」会被读成「挂起项目」。
              容器行的「停止」用的也是 ■，组行用同一个图标才读得出
              「这是同一件事，作用对象从容器换成了项目」。

              ⚠️ **`tone="danger"`**：它会打断整个项目（容器行「停止」也是红色），
              危险色只染**图标**、框体保持中性——满屏红框会把整张表变成警报器。
            -->
            <IconActionButton
              icon="i-carbon-stop"
              :label="t('container.group.action.stop')"
              placement="bottom"
              :loading="busyProjects.has(group.project)"
              :disabled="group.running === 0"
              tone="danger"
              appearance="outlined"
              @click="stopComposeGroup(group.project)"
            />
            <IconActionButton
              icon="i-carbon-launch"
              :label="t('container.group.action.detail')"
              placement="bottom"
              appearance="outlined"
              @click="openComposeDetail(group.project)"
            />
          </template>

          <!--
            ⚠️ **整格交给一个独立组件**（0.16.0），而不是在这里铺一串按钮。
            原因见 `ContainerRowActions` 的注释：插槽是带作用域的
            （FORWARDED）⇒ Vue 给它包一个 `patchFlag = BAIL` 的 Fragment ⇒
            该子树的 `optimized` 变成 `false` ⇒ **带插槽子节点的组件一律重渲染**，
            而「更多」下拉正好带插槽子节点 ⇒ 虚拟列表窗口每动一次，
            复用的行里那个下拉（连同 floating-ui 的重新定位）也要整个重画一遍。
            放进组件后它的 props 只有 `row` 与 `busy` 两个稳定值 ⇒ 复用行整格跳过。
          -->
          <template #row-actions="{ row }">
            <ContainerRowActions
              :row="row"
              :busy="busyIds.has(row.id)"
              @action="(key) => onRowAction(key, row)"
            />
          </template>
        </ContainerListTable>

        <!--
          空态分三种：**没搜 / 搜不到 / 本来就没有**。
          混成一个「没有容器」的话，用户搜了半天看到这句话会以为机器上真没有容器——
          而实际只是关键字没对上。
        -->
        <EmptyState
          v-if="!loading && containers.length === 0"
          :icon="emptyIcon"
          :title="emptyTitle"
          :description="emptyDescription"
        />

        <!-- 分页条始终显示：`el-pagination` 自带页码按钮，「现在在第几页 / 一共几页」
             是可见可点的，不再需要先猜「总数是否超过每页条数」。
             `disabled` 绑 loading：轮询与刷新期间禁掉，防止连点翻出重复页。 -->
        <ListPagination
          :supports-unpaged="supportsUnpaged"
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

    <CreateContainerDialog
      v-model="createDialogVisible"
      :host-id="hostId"
      @created="onCreated"
    />

    <!--
      七个操作对话框的**统一宿主**（0.7.0）。

      ⚠️ 详情页也挂同一个组件——两处各挂一次七个对话框会让「加一个操作」变成
      「改两个页面」，而漏改的那个症状是「列表页有、详情页没有」。
    -->
    <ContainerOperationDialogs
      ref="operationDialogs"
      :host-id="hostId"
      :target="operationTarget"
      @done="onOperationDone"
      @recreated="onOperationDone"
    />

    <TransferExportDialog
      v-model="exportDialogVisible"
      :host-id="hostId"
      kind="container"
      :resource-id="exportTarget?.id ?? ''"
      :resource-name="exportTarget?.name"
    />

    <!--
      **镜像更新中心**（0.15.0）。

      ⚠️ **「更新并重建」会换掉容器 ID**（旧容器改名成 `whalefleet-replaced-…` 保留）。
      因此处置完成后必须整页刷新——否则列表里还留着已经死掉的旧 ID，
      用户点进去会看到「容器不存在」。
    -->
    <ImageUpdateDrawer
      v-model="updateDrawerVisible"
      :rows="imageUpdateRows"
      :checking="checkingImages"
      :updating="updatingImages"
      @check="checkImageUpdates()"
      @check-one="(id) => checkImageUpdates(containers.find((item) => item.id === id))"
      @apply="applyImageUpdates"
    />

    <!--
      手机端的**批量结果**（设计稿 10-operations 第 9 张图）。

      ⚠️ 失败项**留在列表的选区里**（见 `batchRun` 的 finally），
      所以面板关掉后可以直接再点一次批量动作重试。
    -->
    <MobileBatchResult
      v-if="isMobile"
      v-model="batchResultVisible"
      :title="batchResultTitle"
      :subtitle="t('mobile.containers.batchSubtitle', { host: hostId, count: batchResultItems.length })"
      :items="batchResultItems"
      :succeeded="batchResultSucceeded"
      :failed="batchResultFailed"
      @refresh="load"
    />

    <!--
      手机端的**资源名称确认**（设计稿 10-operations 第 7 张图）。

      ⚠️ 只在手机呈现时挂载：桌面走 `ElMessageBox.confirm`。
      ⚠️ 副标题里带主机名与资源名，**运行中的容器还要额外提示强制删除的后果**——
      「正在运行」这条信息在桌面是确认框里的一行，在手机上也必须同样显眼。
    -->
    <MobileDangerConfirm
      v-if="isMobile"
      v-model="dangerConfirmVisible"
      mode="name"
      :host="hostId"
      :action="t('common.delete')"
      :object-name="dangerTarget?.name ?? ''"
      @confirm="confirmDangerRemove"
    >
      <p v-if="dangerRunning" class="text-xs text-status-warn">
        {{ t('container.confirm.remove.running') }}
      </p>
    </MobileDangerConfirm>
  </div>
</template>
