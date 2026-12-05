<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type FormInstance, type FormRules } from 'element-plus'
import type { TableInstance } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileBatchResult from '@/components/common/MobileBatchResult.vue'
import type { MobileBatchResultItem } from '@/components/common/MobileBatchResult.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { useMobileLayout } from '@/composables/useMobileLayout'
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
import { ErrorCode } from '@/types/api'
import type { BatchOperationFailure, VolumeDetail, VolumeSummary } from '@/types/api'

/**
 * 数据卷列表页（0.2.0，分页于 0.14.x 补齐；0.20.0 补手机形态）。
 *
 * ## 三处与镜像页刻意不同
 * 1. **分页与容器 / 镜像同一套口径**：服务端内存切片，`pageIndex` 从 0 开始，
 *    每页条数来自用户偏好、上限 100（超出由后端夹紧并回显）。
 * 2. **按名字操作，没有 ID**：数据卷用名字标识。别照搬镜像那套 ID 解析。
 * 3. **`size` / `refCount` 为 `null` 显示「—」，为 `0` 如实显示**：这两个字段可能
 *    因守护进程不报用量而缺失（`null`），但 `0` 是一个确切的答案（见 `hasVolumeUsage`）。
 *
 * ## 手机形态（0.20.0）
 * - 桌面表格与手机卡片**互斥挂载**：两份 DOM 同时在页面上会双份请求、双份滚动条。
 * - 页头只有两个入口：**一个「筛选」**（搜索 + 排序在同一个面板里）与**一个页面级 `⋯`**。
 * - 卡片摘要固定为**驱动**与**已知使用量**；用量未知写「—」，不写 0。
 * - 详情在手机上**全屏**呈现，抽屉与全屏**共用同一份取数**（`inspectVolume`）。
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
/**
 * 失败时的**错误码**。
 *
 * ⚠️ 错误文案只说「失败了」，说不出「为什么失败」——而手机上的三种失败
 * 要走完全不同的出口：主机离线（连不上）、权限不足（该找管理员）、一般失败（重试）。
 * 光看文案分不出来，所以这里额外留住错误码。
 */
const errorCode = ref<number | null>(null)
/** 正在删除的卷名：让对应按钮转圈，而不是整页转圈 */
const busyNames = ref<Set<string>>(new Set())

/** 批量删除选中的卷 */
const selected = ref<VolumeSummary[]>([])
const batchBusy = ref(false)
const tableRef = ref<TableInstance | null>(null)
/** 批量删除的逐项失败：手机上逐条显示「目标 + 原因」 */
const batchFailures = ref<BatchOperationFailure[]>([])
/**
 * 批量结果的**逐项清单**（成功与失败都在里面）。
 *
 * ⚠️ 只留失败项不够：用户要确认的是「**哪几个**没删掉」，
 * 而这份清单同时也是「哪几个删掉了」的凭据。
 */
const batchResultItems = ref<MobileBatchResultItem[]>([])
const batchResultVisible = ref(false)

/** 创建对话框 */
const createVisible = ref(false)

/** 清理对话框（0.7.0）：清理未被引用的数据卷，不可逆。 */
const pruneDialogVisible = ref(false)
const createBusy = ref(false)
const createFormRef = ref<FormInstance>()
const createForm = ref({ name: '', driver: '', labels: '' })
/** 创建失败时的行内错误（手机上没有 toast 的立足之地，错误必须留在面板里） */
const createError = ref<string | null>(null)

/** 详情抽屉 */
const detailVisible = ref(false)
const detail = ref<VolumeDetail | null>(null)
const detailBusy = ref(false)
/**
 * 打开详情的那个**列表行**。
 *
 * ⚠️ 卷的 inspect 响应里**没有**用量与引用数（后端刻意不塞两个恒为 0 的字段进来），
 * 所以详情里的「用量 / 引用数」只能取自列表行——这是复用同一份数据，不是另取一次。
 */
const detailRow = ref<VolumeSummary | null>(null)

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

/** 有没有启用筛选条件（手机端的「条件摘要」与「筛选无结果」都看它）。 */
const hasFilter = computed(
  () => search.value.trim().length > 0 || (!!sortBy.value && !!sortDir.value)
)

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
  // ⚠️ 重试时先把上一次的错误清掉：否则点下「重试」的一瞬间仍然是错误块，
  // 用户看到的是「重试了还是报错」，而请求其实已经发出去了。
  error.value = null
  errorCode.value = null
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
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : t('volume.loadFailed')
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

/**
 * 手机端的**反馈态**（加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败 / 主机离线）。
 *
 * ⚠️ **主机离线且没有快照时显示「状态未知」**：不是 0，也不是空白——
 * 「这台机器上什么都没有」与「连不上这台机器」是两回事，混淆会让人白排查半天。
 * 卷列表的数据全部来自实时查询，**没有本地快照**可退，因此离线时**不给**观测时间。
 */
const mobileState = computed<MobileStateKind | undefined>(() => {
  if (error.value !== null) {
    if (errorCode.value === ErrorCode.HostUnreachable || errorCode.value === ErrorCode.HostDisabled) {
      return 'offline'
    }
    if (errorCode.value === ErrorCode.HostForbidden || errorCode.value === ErrorCode.ResourceForbidden) {
      return 'forbidden'
    }
    return 'error'
  }

  if (loading.value || volumes.value.length > 0) return undefined

  return hasFilter.value ? 'no-match' : 'empty'
})

/** 空态的说明文案（手机端反馈块里的那一段）。 */
const mobileEmptyText = computed(() => {
  if (loading.value || error.value !== null || volumes.value.length > 0) return undefined

  return hasFilter.value ? t('mobile.volumes.noMatchHint') : t('volume.emptyHint')
})

/** 空态标题：空清单用「还没有数据卷」；筛选无结果用默认的「没有匹配项」。 */
const mobileStateTitle = computed(() =>
  mobileState.value === 'empty' ? t('volume.empty') : undefined
)

/**
 * 反馈态的出口：
 * - **筛选无结果** → 清掉条件，重新列出全部；
 * - **空清单** → 给这个资源**自己的**下一步（创建卷），
 *   而不是「清除筛选」——主机上真的没有卷时，「清除筛选」是句废话。
 */
const mobileStateAction = computed(() => {
  if (mobileState.value === 'no-match') {
    return { label: t('mobile.volumes.clearFilters'), icon: 'i-carbon-filter-remove', run: clearFilters }
  }

  if (mobileState.value === 'empty') {
    return { label: t('volume.action.create'), icon: 'i-carbon-add', run: openCreate }
  }

  return undefined
})

/** 清空全部筛选条件。 */
function clearFilters(): void {
  search.value = ''
  sortBy.value = undefined
  sortDir.value = undefined
  pageIndex.value = 0
  void load()
}

function openCreate(): void {
  createForm.value = { name: '', driver: '', labels: '' }
  createError.value = null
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

/**
 * **同名卷是否已经存在**。
 *
 * ⚠️ Docker 的同名创建**不报错**，而是直接返回已存在的那一个（实测）——
 * 于是「创建」看上去成功了，实际什么都没建，用户还以为自己凭空造出了一个卷。
 * 这里先问一次服务端（搜索 + 精确比对名字），把这件事变成一句人话。
 */
async function volumeExists(name: string): Promise<boolean> {
  const result = await listVolumes(hostId.value, { search: name, pageSize: 100 })

  return result.items.some((item) => item.name === name)
}

async function submitCreate(): Promise<void> {
  const valid = await createFormRef.value?.validate().catch(() => false)
  if (valid === false) return

  createBusy.value = true
  createError.value = null

  try {
    const name = createForm.value.name.trim()

    if (await volumeExists(name)) {
      createError.value = t('mobile.volumes.nameTaken')
      return
    }

    const driver = createForm.value.driver.trim()
    const labels = parseLabels(createForm.value.labels)

    const created = await createVolume(hostId.value, {
      name,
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
      createError.value = e.message
      ElMessage({ type: 'error', message: e.message })
    } else {
      // ⚠️ 非业务错误（网络断了之类）也要有话说：否则面板只是停在那里，
      // 用户既不知道失败过，也不知道该重试。
      createError.value = t('common.operationFailed')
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
 *
 * @returns 是否真的删掉了（手机上据此决定详情面板要不要关）。
 */
async function removeOne(volume: VolumeSummary): Promise<boolean> {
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
    return false
  }

  busyNames.value = new Set(busyNames.value).add(volume.name)

  try {
    await removeVolume(hostId.value, volume.name)
    await load()
    ElMessage({ type: 'success', message: t('volume.removed', { name: volume.name }) })
    return true
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
    return false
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
  /**
   * 没能删掉的卷名。
   *
   * ⚠️ 结果面板与「失败项留在选区里」都以它为准——
   * 两者必须同源，否则会出现「面板说失败、选区里却没勾」的对不上。
   */
  const failedNames = new Set<string>()

  try {
    const result = await batchRemoveVolumes(
      hostId.value,
      targets.map((volume) => volume.name),
      true
    )

    failures.push(...result.failures)
    for (const failure of result.failures) failedNames.add(failure.resourceId)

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

    // ⚠️ 逐项失败要**逐项**给出来：只给一个「失败了 2 个」的话，
    // 用户既不知道是哪两个、也不知道为什么，只能再来一轮试错。
    batchFailures.value = failures
    batchResultItems.value = targets.map((volume) => {
      const failure = failures.find((item) => item.resourceId === volume.name)
      return {
        name: volume.name,
        reason: failure?.message,
        detail: failure ? undefined : t('mobile.batch.successDetail')
      }
    })
    if (failures.length > 0) batchResultVisible.value = true

    await load()
  } catch (e) {
    // 只有入参非法（1000）与主机不可达（1301/1302）会走到这里
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
    // ⚠️ 整批失败 = **一个都没删**：目标全部留在选区里，
    // 用户修好网络后直接重试，不用重新勾一遍。
    for (const volume of targets) failedNames.add(volume.name)
  } finally {
    batchBusy.value = false
    // ⚠️ **只保留失败的那几项**：成功的已经不在列表里了，
    // 失败的那些要留着，用户才能直接重试（而不是重新选一遍）。
    const remaining = targets.filter((volume) => failedNames.has(volume.name))
    selected.value = remaining
    applyTableSelection(remaining)
  }
}

/**
 * 打开详情。
 *
 * ⚠️ **抽屉与手机全屏共用这一处取数**：另写一套会让两边的字段悄悄分叉。
 */
/**
 * 从详情面板删除：删掉之后面板要跟着关掉——
 * 留在一个已经不存在的卷上，下一步点什么都会让人犹豫。
 */
async function removeDetail(): Promise<void> {
  const row = detailRow.value
  if (!row) return

  const removed = await removeOne(row)
  if (removed) detailVisible.value = false
}
async function openDetail(volume: VolumeSummary): Promise<void> {
  detailVisible.value = true
  detailBusy.value = true
  detail.value = null
  detailRow.value = volume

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

/**
 * 详情面板关闭后把焦点还给刚才那一行。
 *
 * Element Plus 的抽屉自带焦点陷阱，关闭时会把焦点还给打开它的元素；
 * 但**触屏上点按钮不一定给焦点**（iOS Safari 尤其如此），
 * 于是这里再兜一层：按卷名找回那张卡片的主体按钮并聚焦。
 */
function restoreCardFocus(name: string): void {
  const cards = Array.from(document.querySelectorAll<HTMLElement>('[data-volume-name]'))
  const card = cards.find((element) => element.dataset.volumeName === name)
  const button = card?.querySelector<HTMLElement>('button')

  button?.focus()
}

/**
 * 正在**还原**表格勾选。
 *
 * ⚠️ 必须有这个闸门：`toggleRowSelection` 会触发 `selection-change`，
 * 而那一刻表格刚挂载、它自己也会抛一次「选区为空」——
 * 不挡住的话，手机侧刚选好的目标会在切回桌面时凭空消失。
 */
const restoringSelection = ref(false)

function onSelectionChange(rows: VolumeSummary[]): void {
  // ⚠️ 还原勾选期间的事件不算数：那不是用户的选择，是我们在搬选区。
  if (restoringSelection.value) return

  selected.value = rows
}

/**
 * 把选区同步到桌面表格。
 *
 * @param rows 要勾选的行。
 */
function applyTableSelection(rows: VolumeSummary[]): void {
  restoringSelection.value = true
  tableRef.value?.clearSelection()
  for (const row of rows) {
    const live = volumes.value.find((item) => item.name === row.name)
    if (live) tableRef.value?.toggleRowSelection(live, true)
  }
  restoringSelection.value = false
}

watch(
  () => route.params.hostId,
  () => {
    warnings.value = []
    error.value = null
    errorCode.value = null
    // 换主机等于换了一批完全不同的行：不清选择的话，批量删除会作用到上一台主机的卷上
    selected.value = []
    // 页码也必须归零：停在上一台主机的第 3 页，换过去很可能是一片空白
    pageIndex.value = 0
    void load()
  },
  { immediate: true }
)

const mobile = useMobileLayout()
/**
 * 手机上的创建面板：全屏单栏、底部取消 / 提交、内容区滚动，
 * 并在软键盘弹出时按**可视视口**收缩（`--mobile-form-height`）。
 */
const { dirty, style: formStyle, close: closeCreate, beforeClose: beforeCreateClose } =
  useMobileFormDialog(createVisible, createBusy)

useHideMobileBottomBar(
  () =>
    mobile.value &&
    (detailVisible.value || createVisible.value || pruneDialogVisible.value || batchResultVisible.value)
)

/** 表单被改动过（用于「放弃修改？」的草稿保护）。 */
function markDirty(): void {
  dirty.value = true
}

/** 页面级动作：新建 / 刷新 / 清理（不可逆，放最后）。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('volume.action.create'), icon: 'i-carbon-add', run: openCreate },
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: load },
  {
    label: t('prune.action.volumes'),
    icon: 'i-carbon-trash-can',
    danger: true,
    run: () => { pruneDialogVisible.value = true }
  }
])

function openVolumeFiles(name: string) {
  detailVisible.value = false
  void router.push({ name: 'host-volume-files', params: { hostId: hostId.value, name } })
}

/** 行级动作：详情 / 浏览文件 / 删除。 */
function mobileRowActions(row: VolumeSummary): MobileResourceAction[] {
  return [
    { label: t('volume.action.detail'), icon: 'i-carbon-information', run: () => openDetail(row) },
    { label: t('mobile.volumes.browseFiles'), icon: 'i-carbon-folder', run: () => openVolumeFiles(row.name) },
    { label: t('volume.action.remove'), icon: 'i-carbon-trash-can', danger: true, disabled: busyNames.value.has(row.name), run: () => { void removeOne(row) } }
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

/** 手机筛选面板里的排序选项（与服务端排序同一套口径）。 */
const mobileSortChoices = computed(() => [
  { value: '', label: t('mobile.volumes.sortDefault') },
  ...[['name', 'volume.col.name'], ['driver', 'volume.col.driver']].flatMap(([field, label]) => [
    { value: field + ':asc', label: t(label ?? '') + ' ↑' },
    { value: field + ':desc', label: t(label ?? '') + ' ↓' }
  ])
])

/** 应用筛选面板的草稿（只有「应用」才写回查询条件）。 */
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

    <!--
      手机形态：桌面表格与手机卡片**互斥挂载**。
      ⚠️ 告警放在列表**外面**：它是「列表少了几个卷」的唯一解释，
      而空态 / 失败态会把插槽整块换成反馈块，告警跟着一起消失就没意义了。
    -->
    <template v-if="mobile">
      <div v-if="warnings.length > 0" class="mb-2">
        <el-alert type="warning" :closable="false" show-icon>
          <template #title>{{ t('volume.warnings.title') }}</template>
          <ul class="mt-1 list-disc pl-4 text-xs">
            <li v-for="(warning, index) in warnings" :key="index">{{ warning }}</li>
          </ul>
        </el-alert>
      </div>

      <MobileResourceList
        :title="t('nav.volumes')"
        :total-label="t('mobile.volumes.hits', { count: total })"
        :actions="mobilePageActions"
        :loading="loading"
        :error="error"
        :empty="mobileEmptyText"
        :state="mobileState"
        :state-title="mobileStateTitle"
        :state-action="mobileStateAction"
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
        <!--
          卡片摘要：**驱动 + 已知使用量**。
          ⚠️ 用量未知写「—」：守护进程不报用量时后端给 `null`，
          那是「不知道」，不是「0 B」——把不知道说成 0 是在撒谎。
        -->
        <div
          v-for="row in volumes"
          :key="row.name"
          class="min-w-0"
          :data-volume-name="row.name"
        >
          <MobileResourceCard
            :title="row.name"
            :actions="mobileRowActions(row)"
            :selecting="mobileSelecting"
            :selected="selected.some((item) => item.name === row.name)"
            @activate="selectMobileRow(row)"
          >
            <span>{{ t('volume.col.driver') }} {{ row.driver }}</span>
            <span>
              {{ t('mobile.volumes.usage') }}
              <ImageSize v-if="hasVolumeUsage(row)" :size="row.size" />
              <template v-else>—</template>
            </span>
          </MobileResourceCard>
        </div>
      </MobileResourceList>
    </template>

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

    <!--
      创建对话框。
      ⚠️ 手机上是**全屏面板**：字段名收到值上方（单栏），内容区自己滚动，
      取消 / 提交固定在底部——软键盘弹出时提交键必须还在够得着的地方。
    -->
    <el-dialog
      v-model="createVisible"
      :fullscreen="mobile"
      :class="{ 'mobile-form-dialog': mobile }"
      :style="formStyle"
      :before-close="beforeCreateClose"
      :title="t('volume.form.title')"
      width="480px"
    >
      <div class="volume-create-body" :class="{ 'volume-create-body--mobile': mobile }">
        <el-form
          ref="createFormRef"
          :model="createForm"
          :rules="createRules"
          :label-width="mobile ? 'auto' : '96px'"
          :label-position="mobile ? 'top' : 'right'"
          @submit.prevent="submitCreate"
        >
          <el-form-item :label="t('volume.form.name')" prop="name">
            <el-input
              v-model="createForm.name"
              :placeholder="t('volume.form.namePlaceholder')"
              @input="markDirty"
            />
          </el-form-item>
          <el-form-item :label="t('volume.form.driver')">
            <el-input
              v-model="createForm.driver"
              :placeholder="t('volume.form.driverPlaceholder')"
              @input="markDirty"
            />
          </el-form-item>
          <el-form-item :label="t('volume.form.labels')">
            <el-input
              v-model="createForm.labels"
              type="textarea"
              :rows="3"
              :placeholder="t('volume.form.labelsPlaceholder')"
              @input="markDirty"
            />
          </el-form-item>
        </el-form>

        <!-- 错误留在面板里：手机上没有 toast 的立足之地 -->
        <el-alert
          v-if="createError"
          type="error"
          :closable="false"
          show-icon
          :title="createError"
          class="mt-3"
        />
      </div>

      <template #footer>
        <el-button class="!min-h-11" @click="closeCreate">{{ t('common.cancel') }}</el-button>
        <el-button type="primary" class="!min-h-11" :loading="createBusy" @click="submitCreate">
          {{ t('common.create') }}
        </el-button>
      </template>
    </el-dialog>

    <!--
      详情抽屉（手机上是全屏面板）。
      ⚠️ **内容与取数都与桌面共用同一份**：另写一套会让两边的字段悄悄分叉。
    -->
    <el-drawer
      v-model="detailVisible"
      :title="detail?.name ?? t('volume.detail.title')"
      :size="mobile ? '100%' : '480px'"
      @closed="detailRow && restoreCardFocus(detailRow.name)"
    >
      <div v-loading="detailBusy">
        <p v-if="mobile" class="mb-3 break-all text-sm text-content-muted">{{ hostId }}</p>

        <el-descriptions v-if="detail" :column="1" border>
          <el-descriptions-item :label="t('volume.col.driver')">
            {{ detail.driver }}
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.detail.mountpoint')">
            <span class="break-all font-mono text-xs">{{ detail.mountpoint || '—' }}</span>
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.detail.scope')">
            {{ detail.scope }}
          </el-descriptions-item>
          <!--
            用量与引用数来自**列表行**：inspect 响应里刻意没有这两个字段
            （后端不塞两个恒为 0 的字段进来伪造精度）。
            ⚠️ `null` 写「—」：那是「守护进程没报」，不是「0」。
          -->
          <el-descriptions-item :label="t('mobile.volumes.usage')">
            <ImageSize v-if="detailRow && hasVolumeUsage(detailRow)" :size="detailRow.size" />
            <span v-else class="text-content-faint">—</span>
          </el-descriptions-item>
          <el-descriptions-item :label="t('volume.col.refCount')">
            <span v-if="detailRow && hasVolumeRefCount(detailRow)" class="app-tabular">
              {{ detailRow.refCount }}
            </span>
            <span v-else class="text-content-faint">—</span>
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

      <!-- 手机上把两个主操作放到面板底部：内容可能很长，顶部按钮会够不着。 -->
      <template v-if="mobile" #footer>
        <div class="flex gap-2">
          <el-button
            class="flex-1 !min-h-11"
            :disabled="!detail"
            @click="detail && openVolumeFiles(detail.name)"
          >
            <span class="i-carbon-folder" aria-hidden="true" />{{ t('mobile.volumes.browseFiles') }}
          </el-button>
          <el-button
            class="flex-1 !min-h-11"
            type="danger"
            plain
            :loading="!!detailRow && busyNames.has(detailRow.name)"
            :disabled="!detailRow"
            @click="removeDetail"
          >
            <span class="i-carbon-trash-can" aria-hidden="true" />{{ t('volume.action.remove') }}
          </el-button>
        </div>
      </template>
    </el-drawer>

    <!--
      批量删除的逐项结果：共享组件（0.20.0 任务 S12）。
      ⚠️ 手机上不能只给一条 toast：toast 会消失，而「哪两个失败了、为什么」
      是用户接下来唯一要用的信息。
    -->
    <MobileBatchResult
      v-model="batchResultVisible"
      :title="t('mobile.volumes.batchResultTitle')"
      :subtitle="t('mobile.batch.subtitle', { host: hostId, count: batchResultItems.length })"
      :items="batchResultItems"
      :succeeded="batchResultItems.length - batchFailures.length"
      :failed="batchFailures.length"
      @refresh="load"
    />

    <PruneDialog
      v-model="pruneDialogVisible"
      :host-id="hostId"
      scope="volumes"
      @done="load"
    />
  </div>
</template>

<style scoped>
/*
  手机上的创建面板：内容区自己滚动，头尾固定。
  ⚠️ 高度按**可视视口**算（`--mobile-form-height` 由 `useMobileFormDialog` 给出），
  软键盘弹出时内容区跟着缩，提交键不会被顶出去。
*/
.volume-create-body--mobile {
  max-height: calc(var(--mobile-form-height, 100dvh) - 13rem);
  overflow-y: auto;
}
</style>
