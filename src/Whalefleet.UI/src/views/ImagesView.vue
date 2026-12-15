<script setup lang="ts">
import { computed, h, nextTick, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type TableInstance } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import MobileBatchResult from '@/components/common/MobileBatchResult.vue'
import type { MobileBatchResultItem } from '@/components/common/MobileBatchResult.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import ListPagination from '@/components/common/ListPagination.vue'
import ListToolbar from '@/components/common/ListToolbar.vue'
import PullImageDialog from '@/components/business/PullImageDialog.vue'
import ImageTagDialog from '@/components/business/ImageTagDialog.vue'
import BuildImageDialog from '@/components/business/BuildImageDialog.vue'
import PushImageDialog from '@/components/business/PushImageDialog.vue'
import PruneDialog from '@/components/business/PruneDialog.vue'
import TransferExportDialog from '@/components/business/TransferExportDialog.vue'
import TransferImportDialog from '@/components/business/TransferImportDialog.vue'
import ImageSize from '@/components/business/ImageSize.vue'
import { onActionRequest } from '@/composables/useActionBus'
import { useListSearch } from '@/composables/useListSearch'
import { batchRemoveImages, listImages, removeImage, type ImageSortField } from '@/api/image'
import { probeContainerImageUpdates } from '@/api/image-update'
import { ApiRequestError } from '@/api'
import {
  DANGLING_IMAGE_LABEL,
  isDangling,
  primaryImageName,
  shortImageId,
  stackedTagCount
} from '@/utils/image-display'
import { formatDateTime } from '@/utils/datetime'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { PAGE_SIZE_ALL, usePreferencesStore } from '@/stores/preferences'
import { useAuthStore } from '@/stores/auth'
import { ErrorCode } from '@/types/api'
import type { BatchOperationFailure, ImageSummary } from '@/types/api'

/**
 * 镜像列表页（0.0.12）。
 *
 * ## 与容器列表页的三处刻意不同
 * 1. **不轮询**：镜像变化只由本页发起的操作或别处构建引起，没有秒级漂移；
 *    每 5 秒重建表格只会打断用户正看到一半的列表。
 * 2. **搜索走服务端**：后端按仓库名 / 标签做内存过滤。前端再过滤一遍会让
 *    「我搜了没结果」与「后端说没结果」两种真相并存，规则漂移时无法判断谁对。
 * 3. **删除后必须说明被解绑的标签**：一个镜像 ID 常挂多个标签，删掉其中一个时
 *    镜像本体仍在。不说明就会出现「我明明删了，列表里另一个标签还在」的困惑。
 *
 * ## 手机呈现（0.20.0，任务 A6-2 / B6-1）
 *
 * - **卡片摘要固定三样**：仓库与标签（卡片标题）、大小、可更新提示。
 *   其余信息（其余标签数）只在**同一个家族**内补充，不另起第四类摘要。
 * - **页头只有两个入口**：一个「筛选」（搜索 + 排序在同一个面板里）、
 *   一个页面级 `⋯`（拉取 / 构建 / 导入 / 刷新 / 清理 + 批量选择）。
 * - **六态反馈**：加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败 / 主机离线。
 *   离线且没有快照时显示「状态未知」，**不写 0**——「连不上」与「什么都没有」
 *   是两回事，混淆会让人白排查半天。
 * - **切换呈现保留批量选区**：手机卡片上的勾选与桌面表格的勾选是同一份 `selected`，
 *   断点切换时必须互相还原，否则用户刚选好的目标会在切换后消失。
 * - **从详情返回还原查询与锚点**：见本文件的「列表来源记录」。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const mobile = useMobileLayout()

const images = ref<ImageSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
/**
 * 每页条数来自用户偏好（设置页可改），`PAGE_SIZE_ALL`（0）表示「全部」。
 *
 * 类型是 `number` 而不是 store 的 `PageSize` 联合：后端回显的 `result.pageSize`
 * 是任意 number，写回时需要接住它。「全部」靠与 `PAGE_SIZE_ALL` 相等来判断，不靠类型。
 */
const pageSize = ref<number>(usePreferencesStore().pageSize)
const loading = ref(false)
const error = ref<string | null>(null)
/**
 * 失败时的**错误码**。
 *
 * ⚠️ 错误文案只说「失败了」，说不出「为什么失败」——而手机上的三种失败
 * 要走完全不同的出口：主机离线（连不上）、权限不足（该找管理员）、一般失败（重试）。
 * 光看文案分不出来，所以这里额外留住错误码。
 */
const errorCode = ref<number | null>(null)
/** 正在删除的镜像 id：让对应按钮转圈，而不是整页转圈 */
const busyIds = ref<Set<string>>(new Set())
const pullDialogVisible = ref(false)
const buildDialogVisible = ref(false)

/**
 * 推送目标。
 *
 * 用**行对象**而不是 id：推送对话框要展示复制后的标签列表与「只推第一个」的提示，
 * 而那正是列表行里已有的数据。拿 id 再回查一次只会多一个能和列表不同步的副本。
 */
const pushTarget = ref<ImageSummary | null>(null)
const pushDialogVisible = ref(false)

/** 导出（0.14.0）：后台任务 + 一次性票据下载，详情见 TransferExportDialog。 */
const exportTarget = ref<ImageSummary | null>(null)
const exportDialogVisible = ref(false)

/** 导入（0.14.0）：上传 tar 包走 `docker load`。 */
const importVisible = ref(false)

/** 0.3.0：打标签的目标镜像与对话框开关。 */
const tagDialogVisible = ref(false)

/**
 * 清理对话框（0.7.0）。
 *
 * ⚠️ **两种清理范围的措辞必须不同**：
 * - `dangling`（只清悬空）= 一个标签都不剩的镜像；
 * - `all` = **不止悬空**（等价 `docker image prune -a`），任何未被容器使用的镜像都算。
 *
 * 写成「清理非悬空镜像」会让用户以为只会删掉没标签的那一批——
 * 而实际删掉的是**所有**没被容器用上的镜像（包括带标签的）。
 */
const pruneDialogVisible = ref(false)
/** 当前打开的清理范围；决定对话框的标题、副标题与实际请求的 `danglingOnly`。 */
const pruneScope = ref<'dangling' | 'all'>('dangling')

function openPrune(scope: 'dangling' | 'all'): void {
  pruneScope.value = scope
  pruneDialogVisible.value = true
}
const tagTarget = ref<ImageSummary | null>(null)

/** 当前排序列；`null` = 不排序，后端保持守护进程返回顺序（创建时间降序） */
const sortField = ref<ImageSortField | null>(null)
const sortOrder = ref<'asc' | 'desc'>('desc')

/** 批量删除选中的镜像 */
const selected = ref<ImageSummary[]>([])
const batchBusy = ref(false)
/** 桌面表格实例：切换呈现时用它还原勾选。 */
const tableRef = ref<TableInstance | null>(null)
/**
 * 正在**还原**表格勾选。
 *
 * ⚠️ 必须有这个闸门：`toggleRowSelection` 会触发 `selection-change`，
 * 而那一刻表格刚刚挂载、它自己也会抛一次「选区为空」——
 * 不挡住的话，手机侧刚选好的目标会在切回桌面时凭空消失。
 */
const restoringSelection = ref(false)
/** 批量删除的逐项失败：手机上逐条显示「目标 + 原因」 */
const batchFailures = ref<BatchOperationFailure[]>([])
/** 批量删除成功了几项（结果面板的汇总行） */
const batchSucceeded = ref(0)
const batchResultVisible = ref(false)
/**
 * 批量结果的**逐项清单**（成功与失败都在里面）。
 *
 * ⚠️ 只留失败项是不够的：用户要确认的是「**哪几个**没删掉」，
 * 而这份清单同时也是「哪几个删掉了」的凭据。
 */
const batchResultItems = ref<MobileBatchResultItem[]>([])

/**
 * 待删除的镜像（危险确认对话框用）。
 *
 * ⚠️ 用「打开对话框」而不是「在对话框里等结果」：
 * 确认框要显示的是**这一条**镜像的引用与在用容器数，
 * 弹出来之前就得把对象定下来。
 */
const removeTarget = ref<ImageSummary | null>(null)
const removeVisible = ref(false)
/** 删除请求进行中（确认按钮转圈且禁用）。 */
const removeBusy = ref(false)

// 命令面板 / 快捷键的「拉取镜像」经动作总线转到这里（对话框开关仍归本页所有）
onActionRequest('pullImage', () => {
  pullDialogVisible.value = true
})

/** URL 上的 hostId。**以它为准**而不是 store.currentId：深链进入时 store 可能还没被守卫写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

/**
 * 总页数。
 *
 * 「全部」固定只有一页。
 */
const pageCount = computed(() =>
  pageSize.value === PAGE_SIZE_ALL ? 1 : Math.max(1, Math.ceil(total.value / pageSize.value))
)
const isEmpty = computed(() => !loading.value && error.value === null && images.value.length === 0)

/** 查询参数（`load` 与搜索共用）：排序字段省略时后端不重排。 */
function listParams() {
  return {
    search: search.value.trim(),
    pageIndex: pageIndex.value,
    ...(pageSize.value === PAGE_SIZE_ALL ? { unpaged: true } : { pageSize: pageSize.value }),
    ...(sortField.value ? { sortBy: sortField.value, sortDir: sortOrder.value } : {})
  }
}

async function load(): Promise<void> {
  if (!hostId.value) return

  loading.value = true
  // ⚠️ 重试时先把上一次的错误清掉：否则点下「重试」的一瞬间仍然是错误块，
  // 用户看到的是「重试了还是报错」，而请求其实已经发出去了。
  error.value = null
  errorCode.value = null
  try {
    const result = await listImages(hostId.value, listParams())

    images.value = result.items
    total.value = result.total
    // ⚠️ 以**服务端回显**的页码 / 页数为准：请求写 pageSize=5000 时后端会夹到 100
    pageIndex.value = result.pageIndex
    // 「全部」不回写：回显的是换算后的真实条数（如 57），写回去就把「全部」降级成「57 条/页」，
    // 之后新增到 60 个镜像就再也看不到全部了——而用户当初要的就是"全都列出来"。
    if (pageSize.value !== PAGE_SIZE_ALL) pageSize.value = result.pageSize
    error.value = null
    errorCode.value = null

    // 手机侧才探测更新：桌面表格没有「可更新」这一列，
    // 多发一次请求就是纯粹的行为变化（桌面零回归的要求）。
    if (mobile.value) void probeImageUpdates()
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

/**
 * 搜索 / 清空搜索：筛条件变了还留在第 3 页，结果一定是空的——回到第一页。
 *
 * ⚠️ **输入时去抖、回车即时**：连打十个字不该打十次请求。
 */
const { keyword: search, schedule: scheduleSearch, searchNow } = useListSearch(async () => {
  pageIndex.value = 0
  await load()
})

/**
 * 有没有启用**筛选**条件。
 *
 * ⚠️ 排序**不算**筛选：排序不改变结果集，只有关键字会。
 * 把它算进去的话，用户只是换了个排序顺序就会被告知「筛选无结果」——
 * 然后「清除筛选」清不掉任何东西（因为关键字本来就是空的）。
 */
const hasFilter = computed(() => search.value.trim().length > 0)

function markBusy(id: string, busy: boolean): void {
  const next = new Set(busyIds.value)
  if (busy) next.add(id)
  else next.delete(id)
  busyIds.value = next
}

/* ==================================================================
 * 手机端：可更新提示
 * ================================================================== */

/**
 * 有更新的**镜像引用**集合（`仓库:标签` 形态）。
 *
 * ⚠️ **口径说明（与设计稿的差异，务必照实说）**：
 * 后端目前只有「**按容器**探测镜像更新」的端点（`probe-containers`），
 * 没有「按任意镜像标签查有没有新版」的端点。因此这里的结论是
 * **容器口径的聚合**：某个镜像被某个容器使用、且那个容器的探测结论是
 * 「有更新」时，卡片上才挂「可更新」徽标。
 *
 * 没被任何容器使用的镜像拿不到结论 ⇒ **不挂徽标**，而不是挂「已是最新」——
 * 后者是在编造一次根本没做过的检查。
 */
const updatableRefs = ref<Set<string>>(new Set())

/**
 * 探测镜像更新。
 *
 * 失败静默：徽标只是提示，探测不到不该让整个列表变成错误块。
 */
async function probeImageUpdates(): Promise<void> {
  if (!hostId.value) return

  const host = hostId.value
  try {
    const results = await probeContainerImageUpdates(host)
    // 换主机后回来的旧响应必须丢弃：它属于上一台主机。
    if (hostId.value !== host) return

    const next = new Set<string>()
    for (const result of results) {
      if (result.state === 'available' && result.imageReference) next.add(result.imageReference)
    }
    updatableRefs.value = next
  } catch {
    // 静默：见上。
  }
}

/** 去掉 `latest` 后缀（容器用 `nginx` 起的，与镜像的 `nginx:latest` 是同一个）。 */
function withoutLatest(reference: string): string {
  return reference.endsWith(':latest') ? reference.slice(0, -':latest'.length) : reference
}

/** 这个镜像有没有可更新提示。 */
function isUpdatable(row: ImageSummary): boolean {
  if (isDangling(row.repoTags)) return false

  const name = primaryImageName(row.repoTags)
  for (const reference of updatableRefs.value) {
    if (reference === name) return true
    if (withoutLatest(name) === withoutLatest(reference)) return true
  }

  return false
}

/* ==================================================================
 * 手机端：反馈态
 * ================================================================== */

/**
 * 手机端的**反馈态**（加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败 / 主机离线）。
 *
 * ⚠️ **主机离线且没有快照时显示「状态未知」**：不是 0，也不是空白——
 * 「这台机器上什么都没有」与「连不上这台机器」是两回事，混淆会让人白排查半天。
 * 镜像列表的数据全部来自实时查询，**没有本地快照**可退，因此离线时**不给**观测时间。
 */
const mobileState = computed<MobileStateKind | undefined>(() => {
  if (error.value !== null) {
    if (errorCode.value === ErrorCode.HostUnreachable || errorCode.value === ErrorCode.HostDisabled) {
      return 'offline'
    }
    if (
      errorCode.value === ErrorCode.HostForbidden ||
      errorCode.value === ErrorCode.ResourceForbidden ||
      errorCode.value === ErrorCode.OperationForbidden
    ) {
      return 'forbidden'
    }
    return 'error'
  }

  if (loading.value || images.value.length > 0) return undefined

  return hasFilter.value ? 'no-match' : 'empty'
})

/** 空态的说明文案（手机端反馈块里的那一段）。 */
const mobileEmptyText = computed(() => {
  if (loading.value || error.value !== null || images.value.length > 0) return undefined

  return hasFilter.value ? t('mobile.images.noMatchHint') : t('image.empty.title')
})

/**
 * 反馈态的出口：
 * - **筛选无结果** → 清掉条件，重新列出全部；
 * - **空清单** → 给这个资源**自己的**下一步（拉取镜像），
 *   而不是「清除筛选」——主机上真的没有镜像时，「清除筛选」是句废话。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'no-match') {
    return { label: t('mobile.common.clearFilters'), icon: 'i-carbon-filter-remove', run: clearMobileFilters }
  }

  if (mobileState.value === 'empty') {
    return { label: t('image.action.pull'), icon: 'i-carbon-download', run: () => { pullDialogVisible.value = true } }
  }

  return undefined
})

/** 清空全部筛选条件（手机端筛选面板的「清除筛选」出口）。 */
function clearMobileFilters(): void {
  search.value = ''
  sortField.value = null
  sortOrder.value = 'desc'
  pageIndex.value = 0
  void load()
}

/* ==================================================================
 * 危险操作与批量结果
 * ================================================================== */

/**
 * 删除镜像：**打开危险确认框**（0.20.0 起不再用 `ElMessageBox`）。
 *
 * ⚠️ 旧的 `ElMessageBox.confirm` 只有一句「确定删除 xxx 吗」，
 * **没有主机名**——用户在主机 A 的列表上看到弹窗，却分不清自己是不是
 * 站在主机 B 上删了同名镜像。共享的 `MobileDangerConfirm` 把
 * 「主机 + 动作 + 对象」写进副标题，并要求**输入镜像引用**才让提交。
 */
function onRemove(image: ImageSummary): void {
  removeTarget.value = image
  removeVisible.value = true
}

/**
 * 真的删除。
 *
 * 被容器引用的镜像需要 `force`，而 force 会连带影响正在使用它的容器。
 * 因此默认不勾选强制，并把「有几个容器在用」写进确认框——
 * 看不到这个数字时，用户很难判断自己是不是在删一个正在被用的镜像。
 */
async function confirmRemove(): Promise<void> {
  const image = removeTarget.value
  if (!image) return

  const reference = primaryImageName(image.repoTags)
  const inUse = image.containerCount > 0

  removeBusy.value = true
  markBusy(image.id, true)
  try {
    const result = await removeImage(
      hostId.value,
      isDangling(image.repoTags) ? image.id : reference,
      inUse
    )

    removeVisible.value = false

    // ⚠️ 必须区分「只解绑了标签」与「真的删掉了」：
    // 只说「删除成功」，用户回到列表发现镜像还在（只是标签换了）会以为操作失败。
    if (result.deleted.length === 0 && result.untagged.length > 0) {
      ElMessage({
        type: 'info',
        message: t('image.remove.untaggedOnly', { tags: result.untagged.join('、') }),
        showClose: true
      })
    } else {
      ElMessage({ type: 'success', message: t('image.remove.done', { name: reference }) })
    }
  } finally {
    await load()
    markBusy(image.id, false)
    removeBusy.value = false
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
 * ⚠️ 这里**只更新本地状态、不发请求**：ListPagination 在改页大小时会同时抛
 * `update:pageSize` 与 `update:pageIndex`(0)，两个事件各接一个处理器。
 * 若这里也 load()，一次改页大小就会打两遍请求。真正的查询统一由 `goToPage(0)` 触发。
 * 理由见 ListPagination 的 onSizeChange。
 */
function onPageSizeChange(size: number): void {
  usePreferencesStore().setPageSize(size)
  pageSize.value = size
}

/**
 * 表头排序 → 后端 `sortBy` 的映射。
 *
 * 与容器页同构：`prop` 是展示用的列名，不能直接当接口字段传，
 * 否则改接口字段名就要连带改模板字符串。
 */
const SORT_PROPS: Record<string, ImageSortField> = {
  repository: 'repository',
  tags: 'repository',
  size: 'size',
  created: 'created',
  usedBy: 'usedBy'
}

async function onSortChange({ prop, order }: { prop: string | null; order: string | null }): Promise<void> {
  // `order` 为 null 表示用户点了第三次表头、取消了排序
  const field = prop ? SORT_PROPS[prop] : undefined

  sortField.value = order && field ? field : null
  sortOrder.value = order === 'ascending' ? 'asc' : 'desc'
  pageIndex.value = 0
  await load()
}

function onSelectionChange(rows: ImageSummary[]): void {
  // ⚠️ 还原勾选期间的事件不算数：那不是用户的选择，是我们在把手机侧的选区搬过来。
  if (restoringSelection.value) return

  selected.value = rows
}

/**
 * 把选区同步到桌面表格。
 *
 * @param rows 要勾选的行。
 */
function applyTableSelection(rows: ImageSummary[]): void {
  restoringSelection.value = true
  tableRef.value?.clearSelection()
  for (const row of rows) {
    const live = images.value.find((item) => item.id === row.id)
    if (live) tableRef.value?.toggleRowSelection(live, true)
  }
  restoringSelection.value = false
}

/**
 * 批量删除（走服务端 `images/batch-remove`，0.1.0）。
 *
 * 与单条删除的差别在于**汇总而非中断**：服务端逐条删、逐条汇报，
 * 界面把 `failures` 列出来——中途报错会让用户既不知道删了几个，也不敢重试
 * （已删的那些重试会再报一次「不存在」）。
 *
 * force 仍是**逐镜像判定**：被容器引用的要 force，其余不用。
 * 对全部传 force 的话，没被引用的镜像也会走「跳过优雅处理」的路径——
 * 后果是本来能干净停止的镜像被硬删。而服务端只有**一个** force 开关，
 * 所以这里分两批发：先删不需要强制的，再用 force 删剩下的。
 *
 * 批量响应**不含**每条镜像解绑了哪些标签（那是单条端点的职责），
 * 因此这里的口径就是「删没删掉」，解绑提示由刷新后的列表体现。
 */
async function batchRemove(): Promise<void> {
  const targets = [...selected.value]
  if (targets.length === 0) return

  const inUse = targets.filter((image) => image.containerCount > 0)

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('image.batch.confirm.message', { count: targets.length })),
        inUse.length > 0
          ? h('span', { class: 'text-status-warn text-xs' }, t('image.batch.confirm.inUse', { count: inUse.length }))
          : null
      ]),
      t('image.batch.confirm.title'),
      {
        confirmButtonText: t('image.batch.confirm.submit'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  batchBusy.value = true

  // 后端接受 ID / 短 ID / 仓库名 / 仓库:标签 四种形态；悬空镜像没有标签，
  // 只能按 ID 删——这与单条删除用的是同一套判据。
  const referenceOf = (image: ImageSummary): string =>
    isDangling(image.repoTags) ? image.id : primaryImageName(image.repoTags)

  const failures: BatchOperationFailure[] = []
  const failedRefs = new Set<string>()
  let done = 0

  try {
    for (const force of [false, true]) {
      const batch = targets.filter((image) => (image.containerCount > 0) === force)
      if (batch.length === 0) continue

      const result = await batchRemoveImages(
        hostId.value,
        batch.map(referenceOf),
        force
      )

      done += result.succeeded
      failures.push(...result.failures)
      for (const failure of result.failures) failedRefs.add(failure.resourceId)
    }

    if (failures.length > 0) {
      ElMessage({
        type: 'warning',
        message: t('image.batch.partial', { done, failed: failures.length, names: failures.map((failure) => failure.resourceId).join('、') }),
        showClose: true
      })
    } else {
      ElMessage({ type: 'success', message: t('image.batch.done', { count: done }) })
    }

    // ⚠️ 逐项失败要**逐项**给出来：只给一个「失败了 2 个」的话，
    // 用户既不知道是哪两个、也不知道为什么，只能再来一轮试错。
    batchSucceeded.value = done
    batchFailures.value = failures
    // 逐项清单：成功与失败都列出来，失败项带**原文原因**。
    batchResultItems.value = targets.map((image) => {
      const reference = referenceOf(image)
      const failure = failures.find((item) => item.resourceId === reference)
      return {
        name: reference,
        reason: failure?.message,
        detail: failure ? undefined : t('mobile.batch.successDetail')
      }
    })
    if (failures.length > 0) batchResultVisible.value = true
  } catch (e) {
    // 只有入参非法（1000）与主机不可达（1301/1302）会走到这里，
    // 它们都是**整批**失败，因此报通用错误即可：没有任何一个条目被删。
    ElMessage({ type: 'error', message: e instanceof Error ? e.message : String(e), showClose: true })
    // ⚠️ 整批失败 = **一个都没删**：选区必须原样留着，
    // 否则用户修好网络后还得把目标一个个重新勾一遍。
    for (const image of targets) failedRefs.add(referenceOf(image))
  } finally {
    await load()
    batchBusy.value = false

    // ⚠️ **只保留失败的那几项**：成功的已经不在列表里了，
    // 失败的那些要留着，用户才能直接重试（而不是重新选一遍）。
    const remaining = targets.filter((image) => failedRefs.has(referenceOf(image)))
    selected.value = remaining
    applyTableSelection(remaining)
  }
}

async function onPulled(): Promise<void> {
  pullDialogVisible.value = false
  pageIndex.value = 0
  await load()
}

/** 构建完成后重新拉列表：新镜像可能在**当前页之外**，所以回到第一页。 */
async function onBuilt(): Promise<void> {
  pageIndex.value = 0
  await load()
}

function openPush(image: ImageSummary): void {
  pushTarget.value = image
  pushDialogVisible.value = true
}

/**
 * 打开导出对话框。
 *
 * ⚠️ 传**镜像引用**（如 `nginx:1.27`）而不是镜像 ID：用引用导出会保留全部
 * `RepoTags`，而用 ID 导出的包再导入时没有标签，得手工重新打——
 * 用户拿到一个 `<none>:<none>` 会以为是导入坏了。
 */
function openExport(image: ImageSummary): void {
  exportTarget.value = image
  exportDialogVisible.value = true
}

/** 导出用的资源标识：优先镜像引用，悬空镜像退回 ID（只有它能用）。 */
const exportResourceId = computed(() => {
  const image = exportTarget.value

  if (!image) {
    return ''
  }

  return image.repoTags?.[0] ?? image.id
})

/** 导入完成后刷新：新镜像可能不在当前页，回到第一页。 */
async function onImported(): Promise<void> {
  pageIndex.value = 0
  await load()
}

/** 推送不改变本地镜像，列表理论上不变；仍刷新一次以拉齐「推送后 digest 变化」这类情况。 */
async function onPushed(): Promise<void> {
  await load()
}

function openInspect(image: ImageSummary): void {
  // 传**原始** id：路由负责段内编码，`route.params.id` 读回来时已解码。
  // 自己再 `encodeURIComponent` 一次会被路由二次编码（`sha256:` → `sha256%253A`），
  // 于是详情页拿到的 id 永远对不上。
  void router.push({
    name: 'host-image-inspect',
    params: { hostId: hostId.value, id: image.id }
  })
}

/**
 * 打开打标签对话框（0.3.0）。
 *
 * ⚠️ 悬空镜像（`repoTags` 为空）不能打标签：它连一个可引用的名字都没有，
 * 而 `docker tag` 需要一个源标识。对它开放这个入口只会得到一句看不懂的报错，
 * 因此这里直接不打开并给出原因。
 */
function openTag(image: ImageSummary): void {
  const reference = image.repoTags[0]

  if (reference === undefined) {
    ElMessage({ type: 'warning', message: t('image.tag.dangling'), showClose: true })
    return
  }

  tagTarget.value = image
  tagDialogVisible.value = true
}

/**
 * 打标签成功后刷新。
 *
 * ⚠️ 必须整页重新拉而不是只改本地那一行：后端返回的 `repoTags` 是该镜像 ID 上的
 * **全部**标签，而列表按「镜像」分行——只改一行会让别的镜像行的标签数对不上。
 * 何况 tag 一个镜像会同时影响列表与详情两处。
 */
async function onTagged(): Promise<void> {
  await load()
}

/* ==================================================================
 * 列表来源记录（手机端「从详情返回还原查询与锚点」）
 * ================================================================== */

/**
 * 来源记录的键。
 *
 * ⚠️ 用 `sessionStorage` 而不是模块内变量：来源记录要跨**页面实例**存活
 * （列表页 → 详情页 → 列表页是两次挂载），而模块内变量在同一个模块实例里
 * 倒是能活……但列表页被销毁重建时，模块变量仍在——问题是它**分不清**
 * 「这次回来的是刚才那个列表」还是「用户重新点进菜单进来的」。
 * 用 `url`（含主机与路径）比对才能判断记录是不是给这一次的。
 */
const LIST_SOURCE_KEY = 'whalefleet:image-list-source'

/** 一次列表浏览会话的状态（查询 + 页码 + 滚动锚点）。 */
interface ImageListSource {
  /** 记录归属的用户（换人登录不该看到上一个人的浏览位置） */
  userId: string
  hostId: string
  /** 来源列表的完整路径（用来判断「这次回来是不是同一个列表」） */
  url: string
  search: string
  pageIndex: number
  sortField: ImageSortField | null
  sortOrder: 'asc' | 'desc'
  /** 当时第一个可见的镜像 id（锚点） */
  anchor?: string
  /** 锚点相对滚动区顶部的偏移 */
  offset: number
  scrollTop: number
}

/**
 * 读取来源记录（不属于当前用户时视为没有）。
 *
 * ⚠️ 未登录时两边都是空串：此时**仍然认领**这份记录——
 * 写的时候也是空串，两边对不上就会变成「永远还原不了」。
 */
function readImageListSource(userId: string | undefined): ImageListSource | null {
  try {
    const raw = sessionStorage.getItem(LIST_SOURCE_KEY)
    if (!raw) return null

    const parsed = JSON.parse(raw) as ImageListSource
    return parsed.userId === (userId ?? '') ? parsed : null
  } catch {
    // 存储不可用（隐私模式等）时只是不还原锚点，不该因此报错
    return null
  }
}

/** 写下来源记录。 */
function rememberImageListSource(source: ImageListSource): void {
  try {
    sessionStorage.setItem(LIST_SOURCE_KEY, JSON.stringify(source))
  } catch {
    // 同上
  }
}

/** 清掉来源记录（还原过一次就不再留着，免得下次误用）。 */
function clearImageListSource(): void {
  try {
    sessionStorage.removeItem(LIST_SOURCE_KEY)
  } catch {
    // 同上
  }
}

/** 滚动容器（与 `useContainerListReturn` 同一处：内容区自己滚）。 */
function scrollArea(): HTMLElement | null {
  return document.querySelector<HTMLElement>('main.app-scroll-area')
}

/** 手机端渲染出来的镜像卡片（靠 `data-mobile-image-id` 认出来）。 */
function imageCards(): HTMLElement[] {
  return Array.from(document.querySelectorAll<HTMLElement>('[data-mobile-image-id]'))
}

/**
 * 离开列表去详情时，记下「当时在看什么」。
 *
 * ⚠️ **只记去详情这一种去向**：去别的页面时也记的话，
 * 用户下次随便点进镜像菜单就会看到一份莫名其妙的旧查询。
 */
onBeforeRouteLeave((to, from) => {
  if (to.name !== 'host-image-inspect') return
  if (typeof to.params.hostId !== 'string' || to.params.hostId !== hostId.value) return

  const area = scrollArea()
  const bounds = area?.getBoundingClientRect()
  const first = bounds
    ? imageCards().find((card) => card.getBoundingClientRect().bottom > bounds.top)
    : undefined

  rememberImageListSource({
    userId: auth.user?.id ?? '',
    hostId: hostId.value,
    url: from.fullPath,
    search: search.value,
    pageIndex: pageIndex.value,
    sortField: sortField.value,
    sortOrder: sortOrder.value,
    anchor: first?.dataset.mobileImageId,
    offset: first && bounds ? first.getBoundingClientRect().top - bounds.top : 0,
    scrollTop: area?.scrollTop ?? 0
  })
})

/**
 * 还原滚动位置（手机端）。
 *
 * 先按记录的 `scrollTop` 粗定位，再用锚点精调——
 * 列表高度可能变了（镜像被删了、被拉了），只靠 scrollTop 会偏。
 */
async function restoreListPosition(source: ImageListSource): Promise<void> {
  await nextTick()

  const area = scrollArea()
  if (!area) return

  area.scrollTop = source.scrollTop
  if (!source.anchor) return

  await nextTick()
  const anchor = imageCards().find((card) => card.dataset.mobileImageId === source.anchor)
  if (!anchor) return

  area.scrollTop += anchor.getBoundingClientRect().top - area.getBoundingClientRect().top - source.offset
}

watch(
  hostId,
  async (id) => {
    if (!id) return

    // ⚠️ **先认领来源记录，再发请求**：查询条件必须在请求之前就位，
    // 否则第一次请求会带着空条件出去，回来时用户看到的是「条件被清空了」。
    const source = readImageListSource(auth.user?.id)
    const restorable = !!source && source.hostId === id && source.url === route.fullPath

    search.value = restorable ? source.search : ''
    sortField.value = restorable ? source.sortField : null
    sortOrder.value = restorable ? source.sortOrder : 'desc'
    pageIndex.value = restorable ? source.pageIndex : 0
    error.value = null
    errorCode.value = null
    // 换主机等于换了一批完全不同的行：不清选择的话，批量删除会作用到上一台主机的镜像上
    selected.value = []

    await load()

    if (restorable) {
      // 锚点与滚动位置只有手机端有（桌面表格自己滚），
      // 但**记录只还原一次**：留着它，下次随便点进镜像菜单就会看到一份旧查询。
      if (mobile.value) await restoreListPosition(source)
      clearImageListSource()
    }
  },
  { immediate: true }
)

useHideMobileBottomBar(() => mobile.value && (pullDialogVisible.value || buildDialogVisible.value || pushDialogVisible.value || exportDialogVisible.value || importVisible.value || tagDialogVisible.value || pruneDialogVisible.value || batchResultVisible.value || removeVisible.value))

/**
 * 页面级动作（进手机页头的 `⋯` 菜单）。
 *
 * 顺序：新增 → 刷新 → 不可逆的清理。
 * 危险动作放在最后——它与「拉取镜像」这类常规动作不是一个量级。
 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('image.action.pull'), icon: 'i-carbon-download', run: () => { pullDialogVisible.value = true } },
  { label: t('image.action.build'), icon: 'i-carbon-cube', run: () => { buildDialogVisible.value = true } },
  { label: t('image.action.import'), icon: 'i-carbon-upload', run: () => { importVisible.value = true } },
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: () => { void load() } },
  { label: t('prune.action.dangling'), icon: 'i-carbon-clean', danger: true, run: () => openPrune('dangling') },
  { label: t('prune.action.all'), icon: 'i-carbon-clean', danger: true, run: () => openPrune('all') }
])

/**
 * 行级动作（进卡片右侧唯一的 `⋯`）。
 *
 * ⚠️ **每一项都带文字**：手机上的纯图标得点开菜单也认不出。
 */
function mobileRowActions(row: ImageSummary): MobileResourceAction[] {
  return [
    ...(!isDangling(row.repoTags) ? [
    { label: t('image.action.tag'), icon: 'i-carbon-tag', disabled: busyIds.value.has(row.id), run: () => openTag(row) },
    { label: t('image.action.push'), icon: 'i-carbon-container-image-push', run: () => openPush(row) }
  ] : []),
  { label: t('image.action.export'), icon: 'i-carbon-export', run: () => openExport(row) },
  { label: t('common.delete'), icon: 'i-carbon-trash-can', danger: true, disabled: busyIds.value.has(row.id), run: () => onRemove(row) }
  ]
}

const mobileSelecting = ref(false)
function exitMobileSelection() {
  mobileSelecting.value = false
  selected.value = []
}

function selectMobileRow(row: ImageSummary) {
  if (!mobileSelecting.value) {
    void openInspect(row)
    return
  }

  selected.value = selected.value.some((item) => item.id === row.id)
    ? selected.value.filter((item) => item.id !== row.id)
    : [...selected.value, row]
}

/**
 * 切换呈现（手机 ↔ 桌面）时**保留批量选区**。
 *
 * ⚠️ 两边的勾选是同一份 `selected`，但呈现方式完全不同：
 * 手机是卡片上的勾选框，桌面是表格行的复选框。不互相还原的话，
 * 用户刚选好的目标会在旋转屏幕后凭空消失。
 */
watch(mobile, async (active) => {
  const selection = [...selected.value]

  if (active) {
    // 切到手机：有选区就直接进选择模式，否则那些勾选框根本不显示，
    // 用户会以为「刚才选的全没了」。
    mobileSelecting.value = selection.length > 0
    await nextTick()
    return
  }

  // 切回桌面：把选区还原成表格的勾选。
  mobileSelecting.value = false
  await nextTick()
  applyTableSelection(selection)
})

/** 手机筛选面板里的排序选项（与服务端排序同一套口径）。 */
const mobileSortChoices = computed(() => [
  { value: 'default', label: t('mobile.images.sortDefault') },
  ...[['repository', 'image.col.repository'], ['size', 'image.col.size'], ['created', 'image.col.created'], ['usedBy', 'image.col.usedBy']].flatMap(([field, label]) => [
    { value: field + ':asc', label: t('mobile.images.sortAsc', { field: t(label ?? '') }) },
    { value: field + ':desc', label: t('mobile.images.sortDesc', { field: t(label ?? '') }) }
  ])
])

/** 手机端当前的筛选值（排序）：`default` = 不排序。 */
const mobileFilterValue = computed(() => (sortField.value ? sortField.value + ':' + sortOrder.value : 'default'))

/** 应用筛选面板的草稿（只有「应用」才写回查询条件）。 */
function applyMobileFilters(keyword: string, choice: string) {
  search.value = keyword

  if (!choice || choice === 'default') {
    sortField.value = null
    sortOrder.value = 'desc'
  } else {
    const [field, direction] = choice.split(':')
    sortField.value = SORT_PROPS[field ?? ''] ?? null
    sortOrder.value = direction === 'asc' ? 'asc' : 'desc'
  }

  searchNow()
}

</script>

<template>
  <div>
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-archive"
      :title="t('nav.images')"
      :title-tip="t('page.images.subtitle')"
      narrow
    >
      <template #actions>
        <!-- 构建与拉取并列：两者都是「往这台主机上加一个镜像」，
             只是来源不同（本地 tar / 远程仓库）。 -->
        <el-button @click="buildDialogVisible = true">{{ t('image.action.build') }}</el-button>
        <el-button type="primary" @click="pullDialogVisible = true">
          {{ t('image.action.pull') }}
        </el-button>
        <!--
          清理放在「更多」下拉里而不是独立按钮：
          它是不可逆操作，不该和「拉取镜像」这类常规动作并列在同一个视觉层级上。
        -->
        <el-dropdown>
          <el-button>{{ t('common.actions') }}</el-button>
          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item @click="openPrune('dangling')">
                {{ t('prune.action.dangling') }}
              </el-dropdown-item>
              <el-dropdown-item @click="openPrune('all')">
                {{ t('prune.action.all') }}
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </template>
    </PageHeader>

    <!--
      手机形态：桌面表格与手机卡片**互斥挂载**（`v-if` / `v-else`）——
      两套呈现同时挂载会让同一批数据有两个滚动容器。
    -->
    <MobileResourceList
      v-if="mobile"
      :title="t('nav.images')"
      :total-label="t('mobile.images.hits', { count: total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :empty="mobileEmptyText"
      :state="mobileState"
      :state-action="mobileStateAction"
      :search="search"
      :search-placeholder="t('image.search.placeholder')"
      :filter-value="mobileFilterValue"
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
      <MobileResourceCard
        v-for="row in images"
        :key="row.id"
        :data-mobile-image-id="row.id"
        :title="primaryImageName(row.repoTags)"
        :actions="mobileRowActions(row)"
        :selecting="mobileSelecting"
        :selected="selected.some((item) => item.id === row.id)"
        @activate="selectMobileRow(row)"
      >
        <!--
          摘要固定三样：**仓库与标签**（卡片标题）、**大小**、**可更新提示**。
          ⚠️ 「可更新」放在摘要行而不是标题行：通用卡组件目前没有标题行的徽标位
          （见交付报告里的对齐请求），徽标塞进摘要行是当前能做到的最接近的形态。
        -->
        <StatusBadge v-if="isUpdatable(row)" tone="warn">
          {{ t('mobile.images.updateAvailable') }}
        </StatusBadge>

        <span class="mobile-image-field">
          <span class="mobile-image-key">{{ t('image.col.size') }}</span>
          <ImageSize :size="row.size - row.sharedSize" :virtual-size="row.size" />
        </span>

        <!-- 其余标签属于「仓库与标签」这一族，不另起一类摘要。 -->
        <span v-if="stackedTagCount(row.repoTags)" class="mobile-image-field">
          <span class="mobile-image-key">{{ t('image.tags.more', { count: stackedTagCount(row.repoTags) }) }}</span>
        </span>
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
              :placeholder="t('image.search.placeholder')"
              @input="scheduleSearch"
              @keyup.enter="searchNow"
              @clear="searchNow"
            >
              <template #prefix><span class="i-carbon-search" /></template>
            </el-input>
            <span class="text-xs text-content-muted">{{ loading && total === 0 ? t('common.loading') : t('image.total', { total }) }}</span>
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
            <el-button size="small" @click="importVisible = true">
              {{ t('image.action.import') }}
            </el-button>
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

      <!-- 错误态给整块内容位：镜像页是「要看清单」的场景，弹完就没的提示等于没说 -->
      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <template v-else>
        <el-table
          ref="tableRef"
          v-loading="loading"
          :data="images"
          :row-key="(row: ImageSummary) => row.id"
          empty-text=""
          @selection-change="onSelectionChange"
          @sort-change="onSortChange"
        >
          <el-table-column type="selection" width="44" reserve-selection />

          <el-table-column prop="repository" :label="t('image.col.repository')" min-width="240" sortable="custom">
          <template #default="{ row }">
            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <!--
                  同容器页：名称即详情入口，必须用 `<button>` 才可 Tab / 可读屏。
                  ⚠️ 悬浮提示**始终**给：镜像名普遍带仓库地址 + 标签 + 摘要，
                  截断是常态；提示只在「长」时出现的话，读者无法区分
                  「这个没提示」与「这个没被截断」。
                -->
                <el-tooltip
                  :content="primaryImageName(row.repoTags)"
                  placement="top-start"
                  :show-after="TIP_DELAY_MS"
                >
                  <button
                    type="button"
                    class="app-truncate text-left font-medium hover:text-brand-500 hover:underline"
                    :class="isDangling(row.repoTags) ? 'text-content-muted italic' : 'text-content-strong'"
                    @click="openInspect(row)"
                  >
                    {{ primaryImageName(row.repoTags) }}
                  </button>
                </el-tooltip>
                <span
                  v-if="stackedTagCount(row.repoTags) > 0"
                  class="shrink-0 text-xs text-content-muted"
                >
                  {{ t('image.tags.more', { count: stackedTagCount(row.repoTags) }) }}
                </span>
              </div>
              <el-tooltip :content="row.id" placement="top-start" :show-after="TIP_DELAY_MS">
                <div class="app-truncate font-mono text-xs text-content-faint">
                  {{ shortImageId(row.id) }}
                </div>
              </el-tooltip>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="t('image.col.tags')" min-width="200">
          <template #default="{ row }">
            <span v-if="isDangling(row.repoTags)" class="text-xs text-content-faint">
              {{ t('image.dangling.hint') }}
            </span>
            <el-tooltip
              v-else
              :content="row.repoTags.join(' · ')"
              placement="top-start"
              :show-after="TIP_DELAY_MS"
            >
              <span class="app-truncate block text-xs text-content-muted">
                {{ row.repoTags.join(' · ') }}
              </span>
            </el-tooltip>
          </template>
        </el-table-column>

          <el-table-column prop="size" :label="t('image.col.size')" width="150" sortable="custom">
            <template #default="{ row }">
              <!-- 独占层体积 / 逻辑总体积：两者不等时组件会自动加提示，避免高估可释放空间。 -->
              <ImageSize :size="row.size - row.sharedSize" :virtual-size="row.size" />
            </template>
          </el-table-column>

          <el-table-column prop="created" :label="t('image.col.created')" width="170" sortable="custom">
            <template #default="{ row }">
              <span class="text-xs text-content-muted">{{ formatDateTime(row.created) }}</span>
            </template>
          </el-table-column>

          <el-table-column prop="usedBy" :label="t('image.col.usedBy')" width="110" sortable="custom">
            <template #default="{ row }">
              <span
                v-if="row.containerCount > 0"
                class="text-xs text-status-ok"
              >
                {{ t('image.usedBy', { count: row.containerCount }) }}
              </span>
              <span v-else class="text-xs text-content-faint">—</span>
            </template>
          </el-table-column>

          <!--
            行动作列：与容器列表**同一套外观**（`appearance="outlined"`）——
            方形描边按钮（28px 见方），一排等大的方框读成一个「按钮组」。

            ⚠️ **列宽 180px**：五个 28px 按钮 + 四个 4px 间隙 = 156px，
            再加 EP `.cell` 的左右各 12px 内边距 → 180px 刚好。
            ⚠️ **0.16.0 之前这里是 124px 却塞了五个 28px 按钮**（140px）——
            **实测溢出 24px**（最后一个「删除」按钮被单元格裁掉一截，
            看着像渲染坏了）。悬空镜像只有三个按钮（详情 / 导出 / 删除），
            但列宽按**最多的那一档**算。
          -->
          <el-table-column :label="t('container.col.actions')" width="180">
            <template #default="{ row }">
              <div class="flex items-center gap-1">
                <IconActionButton
                  icon="i-carbon-document-view"
                  :label="t('container.action.detail')"
                  appearance="outlined"
                  @click="openInspect(row)"
                />
                <IconActionButton
                  v-if="!isDangling(row.repoTags)"
                  icon="i-carbon-tag"
                  :label="t('image.action.tag')"
                  :disabled="busyIds.has(row.id)"
                  appearance="outlined"
                  @click="openTag(row)"
                />
                <IconActionButton
                  v-if="!isDangling(row.repoTags)"
                  icon="i-carbon-container-image-push"
                  :label="t('image.action.push')"
                  appearance="outlined"
                  @click="openPush(row)"
                />
                <IconActionButton
                  icon="i-carbon-download"
                  :label="t('image.action.export')"
                  appearance="outlined"
                  @click="openExport(row)"
                />
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  :loading="busyIds.has(row.id)"
                  appearance="outlined"
                  @click="onRemove(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>

        <EmptyState
          v-if="isEmpty"
          icon="i-carbon-archive"
          :description="search ? t('image.empty.filtered') : t('image.empty.title')"
        >
          <el-button v-if="!search" type="primary" @click="pullDialogVisible = true">
            {{ t('image.action.pull') }}
          </el-button>
        </EmptyState>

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

    <!--
      批量删除的逐项结果：共享组件（0.20.0 任务 S12）。
      ⚠️ 手机上不能只给一条 toast：toast 会消失，而「哪两个失败了、为什么」
      是用户接下来唯一要用的信息。
    -->
    <MobileBatchResult
      v-model="batchResultVisible"
      :title="t('mobile.images.batchResultTitle')"
      :subtitle="t('mobile.batch.subtitle', { host: hostId, count: batchResultItems.length })"
      :items="batchResultItems"
      :succeeded="batchSucceeded"
      :failed="batchFailures.length"
      @refresh="load"
    />

    <!--
      删除单个镜像的危险确认（0.20.0 任务 S12）。
      ⚠️ 副标题写清「主机 + 动作 + 对象」，并要求**输入镜像引用**才让提交。
    -->
    <MobileDangerConfirm
      v-model="removeVisible"
      mode="name"
      :host="hostId"
      :action="t('common.delete')"
      :object-name="removeTarget ? primaryImageName(removeTarget.repoTags) : ''"
      :submitting="removeBusy"
      @confirm="confirmRemove"
    >
      <p
        v-if="removeTarget && removeTarget.containerCount > 0"
        class="text-xs text-status-warn"
      >
        {{ t('image.confirm.remove.inUse', { count: removeTarget.containerCount }) }}
      </p>
      <p class="text-xs text-content-muted">{{ t('image.confirm.remove.tags') }}</p>
    </MobileDangerConfirm>

    <PullImageDialog v-model="pullDialogVisible" :host-id="hostId" @pulled="onPulled" />

    <ImageTagDialog
      v-model="tagDialogVisible"
      :host-id="hostId"
      :image-id="tagTarget?.id ?? null"
      :current-reference="tagTarget?.repoTags[0] ?? ''"
      @tagged="onTagged"
      @update:model-value="(open) => {
        if (!open) tagTarget = null
      }"
    />

    <BuildImageDialog v-model="buildDialogVisible" :host-id="hostId" @built="onBuilt" />

    <PushImageDialog
      v-model="pushDialogVisible"
      :host-id="hostId"
      :image="pushTarget"
      @pushed="onPushed"
    />

    <PruneDialog
      v-model="pruneDialogVisible"
      :host-id="hostId"
      :scope="pruneScope"
      @done="load"
    />

    <TransferExportDialog
      v-model="exportDialogVisible"
      :host-id="hostId"
      kind="image"
      :resource-id="exportResourceId"
      :resource-name="exportTarget?.repoTags?.[0] ?? exportTarget?.id"
    />

    <TransferImportDialog
      v-model="importVisible"
      :host-id="hostId"
      kind="image"
      @done="onImported"
    />

    <p class="mt-3 text-xs text-content-faint">
      {{ t('image.dangling.note', { label: DANGLING_IMAGE_LABEL }) }}
    </p>
  </div>
</template>

<style scoped>
/*
  摘要项由调用方经插槽传入 ⇒ 带着**本组件**的作用域标记，
  `MobileResourceCard` 的 scoped 样式够不着，只能在这里约束。
*/
.mobile-image-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
/* 键固定不压缩，值才允许省略——键被压缩会让「大小 128 MB」读成「大 128 MB」 */
.mobile-image-key {
  flex: none;
  color: rgb(var(--text-faint));
}
</style>
