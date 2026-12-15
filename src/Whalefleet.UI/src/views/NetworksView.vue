<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ElMessage, ElMessageBox, type FormInstance, type FormRules } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileNetworkCard from '@/components/business/MobileNetworkCard.vue'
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
import type { SortDirection } from '@/api/container'
import { useListSearch } from '@/composables/useListSearch'
import { connectNetwork, createNetwork, disconnectNetwork, inspectNetwork, listNetworks, removeNetwork } from '@/api/network'
import { listContainers } from '@/api/container'
import { ApiRequestError } from '@/api'
import {
  isBuiltInNetwork,
  isNetworkRemovable,
  isValidGateway,
  isValidResourceName,
  isValidSubnet,
  networkSubnetLabel
} from '@/utils/resource-display'
import { PAGE_SIZE_ALL, usePreferencesStore } from '@/stores/preferences'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import type { ContainerSummary, NetworkDetail, NetworkSummary } from '@/types/api'

/**
 * 网络列表页（0.2.0，分页于 0.14.x 补齐）。
 *
 * ## 三处与镜像页刻意不同
 * 1. **分页与容器 / 镜像同一套口径**：服务端内存切片，`pageIndex` 从 0 开始，
 *    每页条数来自用户偏好、上限 100（超出由后端夹紧并回显）。
 * 2. **没有「容器数」列**：Docker 的列表接口不返回 `Containers`，只有详情接口返回。
 *    补一个恒为 0 的列会把正在用的网络显示成「0 个容器」——
 *    真实接入情况在详情抽屉里，那才是权威数据。
 * 3. **删除没有 `force`**：Docker 的删除网络接口不提供该参数，
 *    有容器接入就必然失败。界面据实说明「先断开」，不给一个按了也没用的开关。
 * 4. **内置网络禁删**：`bridge` / `host` / `none`（老版本还有 `null`）。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()

const networks = ref<NetworkSummary[]>([])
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
 * 是任意 number，写回时需要接住它。「全部」靠与 `PAGE_SIZE_ALL` 相等来判断。
 */
const pageSize = ref<number>(usePreferencesStore().pageSize)
const loading = ref(false)
const error = ref<string | null>(null)
/**
 * 失败时的**错误码**。
 *
 * ⚠️ 光有错误文案分不清「没权限」「主机离线」与「一般失败」——
 * 手机端这三种要给出完全不同的反馈（权限不足要说明找谁开、离线要说明状态未知）。
 */
const errorCode = ref<number | null>(null)
const busyNames = ref<Set<string>>(new Set())

/** 创建对话框 */
const createVisible = ref(false)
const createBusy = ref(false)
const createFormRef = ref<FormInstance>()
const createForm = ref({ name: '', driver: '', subnet: '', gateway: '', attachable: false })

/** 详情抽屉 */
const detailVisible = ref(false)
const detail = ref<NetworkDetail | null>(null)
const detailBusy = ref(false)

/**
 * 接入 / 断开容器的交互（0.7.0）。
 *
 * ## 候选容器从哪来
 * 用 `containers/list { all: true, pageSize: 100 }` 拉一次，然后滤掉已在网中的。
 * ⚠️ **必须显式要 `pageSize: 100`**：默认每页 20 条，容器多的机器上
 * 候选列表会悄悄缺一大截，而用户完全看不出少了几台。
 * ⚠️ **上限 100 是后端的硬上限**（`Math.Clamp(pageSize, 1, 100)`），
 * 因此候选超过 100 台时必须**明说**，否则用户会以为「只有这些」。
 */
const attachCandidates = ref<ContainerSummary[]>([])
const attachTarget = ref('')
const attachBusy = ref(false)

/** 正在断开中的容器 ID（用于禁用该行的按钮）。 */
const detachingContainerId = ref<string | null>(null)

/** 候选容器总数（用来判断有没有被 100 的上限截断）。 */
const attachTotal = ref(0)

/** URL 上的 hostId。**以它为准**而不是 store.currentId：深链进入时 store 可能还没被守卫写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

const isEmpty = computed(() => !loading.value && error.value === null && networks.value.length === 0)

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
 * ⚠️ **前端校验只为即时反馈**，后端那道永远在，且规则逐条对齐
 * （名字同一条正则、网段必须是带前缀长度的 CIDR）。
 */
const createRules = computed<FormRules>(() => ({
  name: [
    { required: true, message: t('network.form.nameRequired'), trigger: 'blur' },
    {
      validator: (_rule, value: string, callback) => {
        callback(
          isValidResourceName(String(value ?? '').trim())
            ? undefined
            : new Error(t('network.form.nameInvalid'))
        )
      },
      trigger: 'blur'
    }
  ],
  subnet: [
    {
      validator: (_rule, value: string, callback) => {
        callback(
          isValidSubnet(String(value ?? '').trim())
            ? undefined
            : new Error(t('network.form.subnetInvalid'))
        )
      },
      trigger: 'blur'
    }
  ],
  gateway: [
    {
      validator: (_rule, value: string, callback) => {
        callback(
          isValidGateway(String(value ?? '').trim())
            ? undefined
            : new Error(t('network.form.gatewayInvalid'))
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
    const result = await listNetworks(hostId.value, listParams())

    // 删光当前页（如把最后一页的最后一个网络删了）时自动回退一页：
    // 否则用户会停在一片空白上，且「共 N 个」与空表同时显示。
    if (result.items.length === 0 && result.pageIndex > 0 && result.total > 0) {
      pageIndex.value = result.pageIndex - 1
      await load()
      return
    }

    networks.value = result.items
    total.value = result.total
    // ⚠️ 以**服务端回显**的页码 / 页数为准：请求写 pageSize=5000 时后端会夹到 100。
    pageIndex.value = result.pageIndex
    // 「全部」不回写：回显的是换算后的真实条数，写回去就把「全部」降级成了具体页大小。
    if (pageSize.value !== PAGE_SIZE_ALL) pageSize.value = result.pageSize
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : t('network.loadFailed')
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

function openCreate(): void {
  createForm.value = {
    name: '',
    driver: '',
    subnet: '',
    gateway: '',
    attachable: false
  }
  createVisible.value = true
}

async function submitCreate(): Promise<void> {
  const valid = await createFormRef.value?.validate().catch(() => false)
  if (valid === false) return

  createBusy.value = true
  try {
    const driver = createForm.value.driver.trim()
    const subnet = createForm.value.subnet.trim()
    const gateway = createForm.value.gateway.trim()

    const created = await createNetwork(hostId.value, {
      name: createForm.value.name.trim(),
      ...(driver.length > 0 ? { driver } : {}),
      ...(subnet.length > 0 ? { subnet } : {}),
      ...(gateway.length > 0 ? { gateway } : {}),
      attachable: createForm.value.attachable
    })

    createVisible.value = false
    await load()

    ElMessage({ type: 'success', message: t('network.created', { name: created.name }) })
  } catch (e) {
    // 1404 有两条路径（同名 / 子网重叠），后端保留了守护进程给的原因文本，
    // 直接把 message 展示出来比另写一套文案有用。
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    createBusy.value = false
  }
}

/**
 * 删除网络。
 *
 * 内置网络不给删除入口；仍有容器接入时后端报 1404 并在消息里点明「还有几个容器」——
 * 直接展示那句话，用户就知道该先去断开谁。
 */
async function removeOne(network: NetworkSummary): Promise<void> {
  if (!isNetworkRemovable(network)) return

  try {
    await ElMessageBox.confirm(
      // 手机端补一句「先断开」：删除接口**没有 force**，
      // 仍有容器接入时必然失败。界面据实说明，不给一个按了也没用的开关。
      mobile.value
        ? h('div', [
            h('p', t('network.remove.confirm.message', { name: network.name })),
            h(
              'p',
              { style: 'margin-top:8px;font-size:12px;line-height:1.5;opacity:.8' },
              t('mobile.networks.remove.hint')
            )
          ])
        : h('span', t('network.remove.confirm.message', { name: network.name })),
      t('network.remove.confirm.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  busyNames.value = new Set(busyNames.value).add(network.name)

  try {
    await removeNetwork(hostId.value, network.id)
    await load()
    ElMessage({ type: 'success', message: t('network.removed', { name: network.name }) })
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    const next = new Set(busyNames.value)
    next.delete(network.name)
    busyNames.value = next
  }
}

async function openDetail(network: NetworkSummary): Promise<void> {
  detailVisible.value = true
  detailBusy.value = true
  detail.value = null
  attachTarget.value = ''
  attachCandidates.value = []

  try {
    detail.value = await inspectNetwork(hostId.value, network.id)
    await loadAttachCandidates()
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
 * 拉取可接入的容器（已在本网络上的滤掉）。
 *
 * ⚠️ **拉的是 `all: true`**：停止的容器也要列出来——
 * 守护进程只允许接入**运行中**的容器，但列出来至少让人知道有这么一台，
 * 而不是「这台机器上没这个容器」。
 */
async function loadAttachCandidates(): Promise<void> {
  try {
    const result = await listContainers(hostId.value, { all: true, pageSize: 100 })
    attachTotal.value = result.total

    const attached = new Set((detail.value?.containers ?? []).map((item) => item.id))

    attachCandidates.value = result.items.filter((item) => !attached.has(item.id))
  } catch {
    attachCandidates.value = []
  }
}

/** 把选中的容器接入当前网络。 */
async function attachContainer(): Promise<void> {
  const network = detail.value
  const containerId = attachTarget.value

  if (network === null || containerId === '') return

  attachBusy.value = true

  try {
    await connectNetwork(hostId.value, containerId, network.id)
    ElMessage({ type: 'success', message: t('network.connected') })
    attachTarget.value = ''
    detail.value = await inspectNetwork(hostId.value, network.id)
    await loadAttachCandidates()
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    attachBusy.value = false
  }
}

/**
 * 把容器从当前网络断开。
 *
 * ⚠️ **必须二次确认**：断开后容器**立刻**失去该网络的连通性，
 * 而如果容器靠这个网络对外提供服务，表现就是「服务突然挂了」。
 */
async function detachContainer(containerId: string, containerName: string): Promise<void> {
  const network = detail.value

  if (network === null) return

  try {
    await ElMessageBox.confirm(t('network.disconnect.confirm', { name: containerName }), t('network.disconnect.title'), {
      confirmButtonText: t('common.confirm'),
      cancelButtonText: t('common.cancel'),
      type: 'warning'
    })
  } catch {
    return
  }

  detachingContainerId.value = containerId

  try {
    await disconnectNetwork(hostId.value, containerId, network.id)
    ElMessage({ type: 'success', message: t('network.disconnected') })
    detail.value = await inspectNetwork(hostId.value, network.id)
    await loadAttachCandidates()
  } catch (e) {
    if (e instanceof ApiRequestError) {
      ElMessage({ type: 'error', message: e.message })
    }
  } finally {
    detachingContainerId.value = null
  }
}

watch(
  () => route.params.hostId,
  () => {
    error.value = null
    // 换主机必须回到第 0 页：停在上一台主机的第 3 页，换过去很可能是一片空白
    pageIndex.value = 0
    void load()
  },
  { immediate: true }
)
const mobile = useMobileLayout()
useHideMobileBottomBar(() => mobile.value && (detailVisible.value || createVisible.value))

/**
 * 手机端的**搜索是否生效**。
 *
 * 只有搜索会让结果变少（排序不会），因此「筛选无结果」只看搜索。
 */
const hasSearchFilter = computed(() => search.value.trim().length > 0)

/**
 * 手机端的反馈态。
 *
 * | 情况 | 状态 | 为什么这么分 |
 * |------|------|-------------|
 * | 加载中 | `loading` | **只出骨架，不出文案** |
 * | 权限不足（1500 / 1501） | `forbidden` | 说清缺什么权限、找谁开，而不是一句「加载失败」 |
 * | 主机不可达（1301） | `offline` | 这里**没有快照** ⇒ 显示「状态未知」，绝不是 0 |
 * | 其它失败 | `error` | 显示服务端给的原因 |
 * | 有搜索但没结果 | `no-match` | 与「这台机器真的没有网络」区分开 |
 * | 什么都没有 | `empty` | 给「创建第一个」的出口 |
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    if (errorCode.value === 1500 || errorCode.value === 1501) return 'forbidden'
    if (errorCode.value === 1301) return 'offline'
    return 'error'
  }
  if (networks.value.length === 0) return hasSearchFilter.value ? 'no-match' : 'empty'
  return null
})

/**
 * 反馈态的**下一步**。
 *
 * 设计稿 09 组给每种反馈态都留了一个「能走通」的出口：
 *
 * - **空清单** → 「创建网络」（不是「清除筛选」——后者会把用户引到一条走不通的路上）；
 * - **筛选无结果** → 「清除筛选」；
 * - **权限不足** → 「返回概览」（权限不足时待在这页没有出路）。
 *
 * 失败与离线不给这里：它们由 `MobileResourceList` 自己给「重试」。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty') {
    return { label: t('network.action.create'), icon: 'i-carbon-add', run: openCreate }
  }
  if (mobileState.value === 'no-match') {
    return { label: t('mobile.common.clearFilters'), icon: 'i-carbon-filter-remove', run: clearMobileFilters }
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

/** 清除全部筛选条件（搜索 + 排序）并重新查询。 */
function clearMobileFilters(): void {
  search.value = ''
  sortBy.value = undefined
  sortDir.value = undefined
  searchNow()
}

/**
 * 页面级动作（进页头的 `⋯`）：创建网络 / 刷新。
 *
 * ⚠️ 手机上页头只留这一个入口：搜索与排序在**筛选面板**里，
 * 页头再挂一个常驻搜索框会把「条件摘要 + 命中数」挤掉。
 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('network.action.create'), run: openCreate },
  { label: t('common.refresh'), run: load }
])

/**
 * 行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * ⚠️ 内置网络**不给删除入口**：按了也必然 1404，
 * 而「内置」徽标已经在卡片上说明了原因。
 */
function mobileRowActions(row: NetworkSummary): MobileResourceAction[] {
  return [
    { label: t('network.action.detail'), run: () => openDetail(row) },
    ...(isNetworkRemovable(row)
      ? [
          {
            label: t('network.action.remove'),
            danger: true,
            disabled: busyNames.value.has(row.name),
            run: () => removeOne(row)
          }
        ]
      : [])
  ]
}

/**
 * 排序选项（筛选面板里的下拉框）。
 *
 * ⚠️ 排序在**服务端**做：分页也是服务端内存切片，
 * 前端排序只能排当前页——翻页后顺序就乱了。
 */
const mobileSortChoices = computed(() => [
  { value: '', label: t('mobile.networks.sort.default') },
  ...(
    [
      ['name', 'network.col.name'],
      ['driver', 'network.col.driver']
    ] as const
  ).flatMap(([field, label]) => [
    { value: `${field}:asc`, label: t('mobile.networks.sort.asc', { field: t(label) }) },
    { value: `${field}:desc`, label: t('mobile.networks.sort.desc', { field: t(label) }) }
  ])
])

/**
 * 应用筛选面板的草稿：搜索与排序写回**共用查询**，然后回到第 0 页。
 *
 * ⚠️ `searchNow()` 触发的回调里会把 `pageIndex` 归零——
 * 筛完还停在第 3 页的话，用户多半停在一片空白上。
 */
function applyMobileFilters(keyword: string, choice: string) {
  search.value = keyword
  const [field, direction] = choice.split(':')
  sortBy.value = choice ? field : undefined
  sortDir.value = choice ? (direction === 'asc' ? 'asc' : 'desc') : undefined
  searchNow()
}

</script>

<template>
  <div>
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-network-3"
      :title="t('nav.networks')"
      :title-tip="t('page.networks.subtitle')"
      narrow
    >
      <template #actions>
        <el-button type="primary" @click="openCreate">{{ t('network.action.create') }}</el-button>
      </template>
    </PageHeader>

    <!--
      手机端：**只挂载这一份**。
      ⚠️ 桌面端的 `<el-table>` 在下面（`v-else`），手机视口下**不会**被渲染——
      一千行表格挂到手机上会直接把页面拖垮。
    -->
    <MobileResourceList
      v-if="mobile"
      :title="t('nav.networks')"
      :total-label="t('network.total', { total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :empty="isEmpty && !hasSearchFilter ? t('network.emptyHint') : undefined"
      :search="search"
      :search-placeholder="t('network.search.placeholder')"
      :filter-label="t('mobile.common.sort')"
      :filter-value="sortBy && sortDir ? sortBy + ':' + sortDir : ''"
      :filter-choices="mobileSortChoices"
      :page-index="pageIndex"
      :page-count="pageCount"
      @apply="applyMobileFilters"
      @change-page="goToPage"
      @retry="load"
    >
      <!--
        网络卡片：名称 + 「内置」徽标 + 驱动 / 范围。
        ⚠️ **没有「容器数」**：列表接口不返回 `Containers`（只有详情接口返回），
        写一个恒为 0 的「容器数」会被读成「这个网络没在用」。
      -->
      <MobileNetworkCard
        v-for="row in networks"
        :key="row.id"
        :row="row"
        :actions="mobileRowActions(row)"
        @activate="openDetail(row)"
      />
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <ListToolbar>
          <template #filters>
            <!-- ⚠️ `!w-40` 的 `!` 不能省：Element Plus 把 `el-input` 的宽度写死成
                 `var(--el-input-width)`（默认 100%），同特异度下 EP 赢，工具类会被吃掉。 -->
            <el-input
              v-model="search"
              class="!w-40 sm:!w-64"
              clearable
              :placeholder="t('network.search.placeholder')"
              @input="scheduleSearch"
              @keyup.enter="searchNow"
              @clear="searchNow"
            >
              <template #prefix><span class="i-carbon-search" /></template>
            </el-input>
            <span class="text-xs text-content-muted">
              {{ loading && total === 0 ? t('common.loading') : t('network.total', { total }) }}
            </span>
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

      <EmptyState
        v-else-if="isEmpty"
        icon="i-carbon-network-3"
        :title="t('network.empty')"
        :description="t('network.emptyHint')"
      />

      <template v-else>
        <el-table
          v-loading="loading"
          :data="networks"
          @sort-change="onSortChange"
          :row-key="(row: NetworkSummary) => row.id"
        >
        <el-table-column prop="name" sortable="custom" :label="t('network.col.name')" min-width="220">
          <template #default="{ row }">
            <!--
              名称即详情入口，用 `<button>` 才可 Tab / 可读屏。
              ⚠️ 悬浮提示**始终**给：提示在不在与内容长短无关，
              读者才能把它当成可靠的入口。
            -->
            <el-tooltip :content="row.name" placement="top-start" :show-after="TIP_DELAY_MS">
              <button
                type="button"
                class="app-truncate block text-left font-medium hover:text-brand-500 hover:underline"
                :class="isBuiltInNetwork(row) ? 'text-content-strong' : 'text-brand-600'"
                @click="openDetail(row)"
              >
                {{ row.name }}
              </button>
            </el-tooltip>
            <el-tooltip :content="row.id" placement="top-start" :show-after="TIP_DELAY_MS">
              <div class="app-truncate font-mono text-xs text-content-faint">
                {{ row.id }}
              </div>
            </el-tooltip>
          </template>
        </el-table-column>

        <el-table-column prop="driver" sortable="custom" :label="t('network.col.driver')" width="120">
          <template #default="{ row }">
            <span class="text-xs">{{ row.driver }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('network.col.subnet')" min-width="180">
          <template #default="{ row }">
            <span class="font-mono text-xs text-content-muted">
              {{ networkSubnetLabel(row) }}
            </span>
          </template>
        </el-table-column>

        <el-table-column :label="t('network.col.flags')" width="150">
          <template #default="{ row }">
            <div class="flex flex-wrap gap-1">
              <el-tag v-if="isBuiltInNetwork(row)" size="small" type="info">
                {{ t('network.tag.builtIn') }}
              </el-tag>
              <el-tag v-if="row.internal" size="small" type="warning">
                {{ t('network.tag.internal') }}
              </el-tag>
              <el-tag v-if="row.attachable" size="small" type="success">
                {{ t('network.tag.attachable') }}
              </el-tag>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="t('common.actions')" width="120" align="right">
          <template #default="{ row }">
            <!--
              ⚠️ **prop 名是 `label` / `tone`，不是 `title` / `danger`**：
              写错时它们落成普通 attribute ⇒ **既没有 tooltip 也没有 `aria-label`**，
              且危险色不生效（详见 `VolumesView` 同行注释）。
            -->
            <div class="flex items-center justify-end gap-1">
              <IconActionButton
                icon="i-carbon-information"
                :label="t('network.action.detail')"
                appearance="outlined"
                @click="openDetail(row)"
              />
              <!-- 内置网络不给删除入口：按了也必然 1404 -->
              <IconActionButton
                v-if="isNetworkRemovable(row)"
                icon="i-carbon-trash-can"
                :label="t('network.action.remove')"
                tone="danger"
                appearance="outlined"
                :loading="busyNames.has(row.name)"
                @click="removeOne(row)"
              />
            </div>
          </template>
        </el-table-column>
        </el-table>

        <!-- 分页条始终显示：翻到后面的页删光条目后仍能回到上一页，而不是对着一片空白猜。 -->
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
    <el-dialog v-model="createVisible" :title="t('network.form.title')" width="480px" :fullscreen="mobile">
      <el-form ref="createFormRef" :model="createForm" :rules="createRules" label-width="96px">
        <el-form-item :label="t('network.form.name')" prop="name">
          <el-input v-model="createForm.name" :placeholder="t('network.form.namePlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('network.form.driver')">
          <el-input v-model="createForm.driver" :placeholder="t('network.form.driverPlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('network.form.subnet')" prop="subnet">
          <el-input v-model="createForm.subnet" :placeholder="t('network.form.subnetPlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('network.form.gateway')" prop="gateway">
          <el-input v-model="createForm.gateway" :placeholder="t('network.form.gatewayPlaceholder')" />
        </el-form-item>
        <el-form-item :label="t('network.form.attachable')">
          <el-switch v-model="createForm.attachable" />
        </el-form-item>
      </el-form>

      <template #footer>
        <el-button @click="createVisible = false">{{ t('common.cancel') }}</el-button>
        <el-button type="primary" :loading="createBusy" @click="submitCreate">
          {{ t('common.create') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 详情抽屉：容器接入情况只在这里能看到 -->
    <el-drawer v-model="detailVisible" :title="detail?.name ?? t('network.detail.title')" :size="mobile ? '100%' : '520px'">
      <div v-loading="detailBusy">
        <template v-if="detail">
          <el-descriptions :column="1" border>
            <el-descriptions-item :label="t('network.col.driver')">
              {{ detail.driver }}
            </el-descriptions-item>
            <el-descriptions-item :label="t('network.detail.scope')">
              {{ detail.scope }}
            </el-descriptions-item>
            <el-descriptions-item :label="t('network.detail.ipVersion')">
              <span class="font-mono text-xs">
                IPv4 {{ detail.enableIPv4 ? t('network.detail.on') : t('network.detail.off') }} ·
                IPv6 {{ detail.enableIPv6 ? t('network.detail.on') : t('network.detail.off') }}
              </span>
            </el-descriptions-item>
            <el-descriptions-item :label="t('network.detail.id')">
              <span class="font-mono text-xs">{{ detail.id }}</span>
            </el-descriptions-item>
          </el-descriptions>

          <div class="mt-4">
            <p class="mb-2 text-sm font-medium">{{ t('network.detail.ipam') }}</p>
            <p v-if="detail.ipam.length === 0" class="text-xs text-content-muted">
              {{ t('network.detail.noIpam') }}
            </p>
            <el-descriptions v-else :column="1" border>
              <el-descriptions-item
                v-for="(entry, index) in detail.ipam"
                :key="index"
                :label="t('network.detail.pool', { index: index + 1 })"
              >
                <div class="font-mono text-xs">
                  <div>{{ t('network.detail.subnetLabel') }}: {{ entry.subnet ?? '—' }}</div>
                  <div>{{ t('network.detail.gatewayLabel') }}: {{ entry.gateway ?? '—' }}</div>
                  <div>{{ t('network.detail.ipRangeLabel') }}: {{ entry.ipRange ?? '—' }}</div>
                </div>
              </el-descriptions-item>
            </el-descriptions>
          </div>

          <div class="mt-4">
            <p class="mb-2 text-sm font-medium">{{ t('network.detail.containers') }}</p>

            <!--
              接入容器的入口放在「容器」这一节的**上方**：
              用户来这里就是想知道「谁在这个网络上」以及「怎么把谁接进来」。
            -->
            <div class="mb-3 flex flex-wrap items-center gap-2">
              <el-select
                v-model="attachTarget"
                class="w-full sm:!w-64"
                size="small"
                filterable
                :placeholder="t('network.connect.placeholder')"
                :disabled="attachBusy || attachCandidates.length === 0"
              >
                <el-option
                  v-for="item in attachCandidates"
                  :key="item.id"
                  :label="item.name"
                  :value="item.id"
                />
              </el-select>
              <el-button
                size="small"
                :loading="attachBusy"
                :disabled="attachTarget === ''"
                @click="attachContainer"
              >
                {{ t('network.connect.action') }}
              </el-button>
            </div>

            <!--
              ⚠️ 必须明说「只列出前 100 个」：后端对 `pageSize` 的上限是 100，
              而容器更多的机器上候选会被截断。不说的话，用户会以为「就这些」。
            -->
            <p v-if="attachTotal > attachCandidates.length" class="mb-2 text-xs text-status-warn">
              {{ t('network.connect.truncated', { count: attachTotal }) }}
            </p>

            <p v-if="detail.containers.length === 0" class="text-xs text-content-muted">
              {{ t('network.detail.noContainers') }}
            </p>
            <div v-else-if="mobile" class="grid gap-2">
              <MobileResourceCard
                v-for="row in detail.containers"
                :key="row.id"
                :title="row.name"
                :actions="[{ label: t('network.disconnect.action'), danger: true, disabled: detachingContainerId === row.id, run: () => detachContainer(row.id, row.name) }]"
                passive
              >
                <span>{{ row.ipv4Address ?? '—' }}</span>
                <span v-if="row.macAddress">{{ row.macAddress }}</span>
              </MobileResourceCard>
            </div>
            <el-table v-else :data="detail.containers" size="small">
              <el-table-column :label="t('network.detail.containerName')" min-width="160">
                <template #default="{ row }">
                  <span class="text-xs">{{ row.name }}</span>
                </template>
              </el-table-column>
              <el-table-column :label="t('network.detail.ipv4')" min-width="160">
                <template #default="{ row }">
                  <span class="font-mono text-xs">{{ row.ipv4Address ?? '—' }}</span>
                </template>
              </el-table-column>
              <el-table-column :label="t('network.detail.mac')" min-width="150">
                <template #default="{ row }">
                  <span class="font-mono text-xs text-content-muted">
                    {{ row.macAddress ?? '—' }}
                  </span>
                </template>
              </el-table-column>
              <!--
                行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
                方形描边图标按钮（28px 见方）。
                列宽 60px：一个 28px 按钮 + EP `.cell` 的左右各 12px 内边距 = 52px，取 60。
                ⚠️ 用 `i-carbon-unplug`（拔插头）而不是 `i-carbon-close`：
                叉号在别处表示「关闭对话框」，这里要的是「切断这个容器的网络接入」。
              -->
              <el-table-column :label="t('network.detail.actions')" width="60" align="right">
                <template #default="{ row }">
                  <div class="flex items-center justify-end">
                    <IconActionButton
                      icon="i-carbon-unplug"
                      :label="t('network.disconnect.action')"
                      appearance="outlined"
                      :loading="detachingContainerId === row.id"
                      @click="detachContainer(row.id, row.name)"
                    />
                  </div>
                </template>
              </el-table-column>
            </el-table>
          </div>

          <div v-if="Object.keys(detail.options).length > 0" class="mt-4">
            <p class="mb-2 text-sm font-medium">{{ t('network.detail.options') }}</p>
            <el-descriptions :column="1" border>
              <el-descriptions-item v-for="(value, key) in detail.options" :key="key" :label="key">
                <span class="font-mono text-xs">{{ value }}</span>
              </el-descriptions-item>
            </el-descriptions>
          </div>
        </template>
      </div>
    </el-drawer>
  </div>
</template>
