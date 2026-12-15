<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import type { TableInstance } from 'element-plus'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import MetricSparkline from '@/components/business/MetricSparkline.vue'
import ImageUpdateIndicator from '@/components/business/ImageUpdateIndicator.vue'
import { describePorts, type PortDisplay } from '@/utils/container-status'
import { formatDateTime } from '@/utils/datetime'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { formatBytes, formatPercent } from '@/utils/log-format'
import { peakOf } from '@/utils/metric-chart'
import { CONTAINER_COLUMN_DEFAULTS, type ContainerColumn } from '@/stores/preferences'
import type { ComposeGroup } from '@/utils/container-grouping'
import type {
  ContainerHealthSummary,
  ContainerImageUpdateResult,
  ContainerStatsSample,
  ContainerSummary
} from '@/types/api'

/**
 * 容器列表表格（0.10.0 抽出，供容器列表页与编排详情页共用）。
 *
 * ## 为什么抽出来
 * 编排详情页的主体是「这个 Compose 项目下的容器」——它要**和服务端返回的容器
 * 长得一模一样**：同样的状态徽标、同样的端口链接、同样的指标列。
 * 复制一份表格过去等于把这份渲染抄第二遍，而抄第二遍的代价是：
 * 容器列表页改了端口展示规则，编排详情页不会跟着改，
 * 用户在两个页面看到同一批容器的不同信息量——
 * **症状是「这里显示的端口怎么和那边不一样」，几乎不可能靠读代码定位**。
 *
 * ## 行动作列用插槽，不写死
 * 两个页面的动作**不一样**：
 * - 容器列表页：详情 / 启停 / 重启 / 日志 / 删除 + 「更多」下拉（九个操作）；
 * - 编排详情页：详情 / 启停 / 重启 / 日志 / 终端（**不给删除**——
 *   compose 会把被删的容器重新建出来，那个按钮点下去只是让用户白等一次重建）。
 *
 * 因此动作列的内容由 `row-actions` 插槽提供。
 * 组件只负责**列的骨架**（宽度、顺序、渲染），「有哪些动作、点了做什么」归调用方。
 *
 * ## 端口、状态、色调一律复用现成实现
 * `describePorts` / `containerDisplayState` / `ContainerStatusBadge` 都是既有资产，
 * 这里**不重新实现**——逻辑只有一处，改一处就够。
 */
const props = withDefaults(
  defineProps<{
    /**
     * 表格数据。
     *
     * ⚠️ **分组模式下它是「独立容器」那一组**：不属于任何 Compose 项目的容器
     * 平铺在组之前（它们不是「未分组」的一个组——独立容器不是一个项目）。
     * 项目容器在 `groups` 里。
     */
    containers: ContainerSummary[]
    /**
     * 按 Compose 项目分出的组（仅分组模式）。
     *
     * ⚠️ 组摘要的 `total` / `running` 来自服务端的 `counts.byProject`（跨页真实），
     * 而 `children` 只是**当前页**的容器——两者不是一回事，界面要分开表述。
     */
    groups?: ComposeGroup<ContainerSummary>[]
    /**
     * 是否按组渲染（控制台改版）。
     *
     * ⚠️ **默认关闭**：本组件与编排详情页共用，
     * 编排详情页不需要分组，行为必须一字不变。
     */
    grouped?: boolean
    expandedGroupKeys?: string[]
    virtual?: boolean
    /**
     * 容器 ID → 镜像更新结论。
     *
     * 标记画在**镜像名前面**（0.15.0）：判定对象是「这个容器用的镜像」，
     * 让答案挨着被问的对象，比单独一列少一次左右对照。
     */
    imageUpdates?: Record<string, ContainerImageUpdateResult>
    selectedRows?: ContainerSummary[]
    /** 容器 ID → 健康与退出原因；查不到的容器不出现。 */
    healthMap?: Record<string, ContainerHealthSummary>
    /** 容器 ID → 采样序列（指标列用）。 */
    series?: Record<string, ContainerStatsSample[]>
    /**
     * 各列可见性。
     *
     * ⚠️ **名称列不在这里**：它既是行身份、又是进详情的唯一入口，
     * 关掉就得到一张「点不进任何地方」的表。
     *
     * 默认值取自已定义在 store 里的 `CONTAINER_COLUMN_DEFAULTS`（不重新写一份）——
     * 两份默认值分家时，编排详情页与容器列表页会就「默认显示哪几列」给出不同答案。
     */
    columns?: Record<ContainerColumn, boolean>
    /** 是否显示选择列（批量操作）。 */
    selectable?: boolean
    /** 加载中。 */
    loading?: boolean
    /** 是否显示「服务」列（compose 服务名）。 */
    showServiceColumn?: boolean
    showComposeProject?: boolean
    /** 是否显示行动作列。 */
    showActions?: boolean
  }>(),
  {
    groups: undefined,
    grouped: false,
    healthMap: () => ({}),
    series: () => ({}),
    columns: () => ({ ...CONTAINER_COLUMN_DEFAULTS }),
    selectable: true,
    loading: false,
    showServiceColumn: false,
    showActions: true
  }
)

const emit = defineEmits<{
  /** 名称被点击（进容器详情）。 */
  openDetail: [container: ContainerSummary]
  /** 选择变化。 */
  selectionChange: [rows: ContainerSummary[]]
  visibleRows: [rows: ContainerSummary[]]
  toggleGroup: [key: string, expanded: boolean]
  /** 表头排序（`prop` / `order` 与 EP 一致）。 */
  sortChange: [payload: { prop: string | null; order: string | null }]
}>()

const { t } = useI18n()

/**
 * **组行**（一个 Compose 项目）。
 *
 * ⚠️ **它不是容器**：没有 `id`，只有 `kind: 'group'`。
 * 用 `kind` 区分而不是「有没有 children」——判据要明确，不能靠形状猜。
 */
interface GroupRow {
  kind: 'group'
  /** 组键（项目名）；同时是这行在表格里的身份的一部分。 */
  key: string
  /** 项目名（组行的标题）。 */
  project: string
  /** 该项目的容器总数（**跨页真实**，来自服务端 `counts.byProject`）。 */
  total: number
  /** 其中属于「运行类」的数量（同样跨页真实）。 */
  running: number
  /** 组内的容器——**只有当前页的那些**。 */
  children: ContainerSummary[]
}

/** 表格行：容器行或组行。 */
type TableRow = ContainerSummary | GroupRow

/** 判断一行是不是组行。 */
function isGroupRow(row: TableRow): row is GroupRow {
  return (row as GroupRow).kind === 'group'
}

/**
 * 列的**唯一顺序来源**。
 *
 * ⚠️ 模板里的 `v-if` 与组行的合并列数**都由这份清单派生**——
 * 两处各数一遍时，少算一列就会让「放行最后一列」放行成别的列
 * （症状是组行的动作按钮凭空消失，而表头看起来完全正常）。
 */
const COLUMN_ORDER = [
  'selection',
  'name',
  'service',
  'image',
  'composeProject',
  'state',
  'cpu',
  'memory',
  'network',
  'ports',
  'created',
  'actions'
] as const

type ColumnKey = (typeof COLUMN_ORDER)[number]

/**
 * 某一列当前是否可见。
 *
 * @param key 列标识
 */
function isColumnVisible(key: ColumnKey): boolean {
  switch (key) {
    case 'selection':
      return props.selectable
    case 'name':
      return true
    case 'service':
      return props.showServiceColumn
    case 'composeProject':
      return props.showComposeProject && (props.columns.composeProject ?? CONTAINER_COLUMN_DEFAULTS.composeProject)
    case 'actions':
      return props.showActions
    default:
      return props.columns[key]
  }
}

/** 当前可见的列（顺序即表格里的顺序）。 */
const visibleColumns = computed<ColumnKey[]>(() => COLUMN_ORDER.filter(isColumnVisible))

/**
 * 镜像更新结论表（缺省空表）。
 *
 * ⚠️ 模板里直接 `imageUpdates[row.id]` 在调用方**没传**这个 prop 时会抛
 * 「Cannot read properties of undefined」——调用方不止容器列表页一个，
 * 编排详情页就不传。统一在这里兜成空表。
 */
const imageUpdateResults = computed<Record<string, ContainerImageUpdateResult>>(
  () => props.imageUpdates ?? {}
)

/**
 * 第一个「普通」列（`type="default"`）的下标。
 *
 * ⚠️ **EP 的树形箭头与缩进落在这一列**：树的展开箭头、层级缩进都是渲染在
 * 第一个普通列的单元格里的——列顺序变了，箭头就会跑到别的列上。
 */
const firstDefaultIndex = computed(() => visibleColumns.value.indexOf('name'))

/** 行动作列的下标；没有这一列时为 -1。 */
const actionsIndex = computed(() => visibleColumns.value.indexOf('actions'))

/**
 * 表格的行。
 *
 * ⚠️ **分组模式下组行排在独立容器之后**（独立容器平铺置顶）。
 */
const rows = computed<TableRow[]>(() => {
  if (!props.grouped) return displayed.value

  const groups: GroupRow[] = (props.groups ?? []).map((group) => ({
    kind: 'group',
    key: group.key,
    project: group.project,
    total: group.total,
    running: group.running,
    children: group.children
  }))

  return [...props.containers, ...groups]
})

/**
 * 行的稳定标识。
 *
 * ⚠️ **组行必须有 key**：EP 的树形数据按 `row-key` 建索引，缺 key 会直接抛错。
 * 组行加 `group:` 前缀，避免与容器 ID 撞上（项目名理论上可以长得像容器 ID）。
 */
function rowKeyOf(row: TableRow): string {
  return isGroupRow(row) ? `group:${row.key}` : row.id
}

/**
 * `span-method` 的入口。
 *
 * ⚠️ **单独写一个函数**而不是在模板里写内联箭头：模板里的箭头函数
 * 参数是隐式 `any`，`vue-tsc` 会报 TS7031（而 `pnpm typecheck` 是空跑，
 * 这类错误要到运行时才暴露）。
 */
function spanMethod(params: {
  row: TableRow
  column: { columnKey?: string }
  columnIndex: number
}): { rowspan: number; colspan: number } | undefined {
  return groupRowSpan(params.row, params.column.columnKey, params.columnIndex)
}

/**
 * 组行的**合并单元格**规则。
 *
 * ## 为什么要合并
 * 组行是一条「标题带」：项目名 + 摘要横跨整行，右侧只留一格给组级动作。
 * 不合并的话，组行会在每个列下都画一个空格子，看起来像一行空数据。
 *
 * ## 规则
 * - **选择列**：占 1 格——组级的三态复选框由 EP 原生渲染
 *   （树形选择：勾上父行会级联到子行，半选状态由 EP 维护）。
 * - **名称列**（第一个普通列）：横跨到行动作列之前。
 * - **行动作列**：占 1 格——组级动作（停止项目 / 更多）放这里。
 * - **其余列**：`colspan: 0` = 不渲染（EP 见到 0 就不画这个格子）。
 *
 * ⚠️ **行动作列必须显式放行**：它不在合并范围内，
 * 否则组行右侧空着——而「组行右侧有独立动作区」正是这一版的核心之一。
 *
 * @param row 当前行
 * @param columnKey 当前列的 `column-key`
 * @param columnIndex 当前列的下标
 */
function groupRowSpan(
  row: TableRow,
  columnKey: string | undefined,
  columnIndex: number
): { rowspan: number; colspan: number } | undefined {
  if (!props.grouped || !isGroupRow(row)) return undefined

  if (columnKey === 'selection' || columnKey === 'actions') {
    return { rowspan: 1, colspan: 1 }
  }

  if (columnIndex === firstDefaultIndex.value) {
    const end = actionsIndex.value >= 0 ? actionsIndex.value : visibleColumns.value.length

    return { rowspan: 1, colspan: end - firstDefaultIndex.value }
  }

  return { rowspan: 1, colspan: 0 }
}

/**
 * 选择变化：**只把容器行交给调用方**。
 *
 * ⚠️ 组行也会出现在 EP 的选择数组里（子行全选时父行被记为选中），
 * 而组行不是可操作对象——混进去会让「批量删除」对着一个组行发请求。
 *
 * ⚠️ 过滤要用**类型守卫**：只写 `!isGroupRow(row)` 时 TS 收窄不出
 * `ContainerSummary`，`emit` 的载荷类型对不上（`TableRow[]` 不能
 * 赋给 `ContainerSummary[]`）。
 */
let restoringSelection = false

function onSelectionChange(changed: unknown[]): void {
  if (windowed.value || restoringSelection) return
  const containers = (changed as TableRow[]).filter(
    (row): row is ContainerSummary => !isGroupRow(row)
  )

  emit('selectionChange', containers)
}

/** 组行的类名：给标题带一点底色，与子行区分开。 */
function rowClassName({ row }: { row: TableRow }): string {
  return isGroupRow(row) ? 'app-table-group-row' : ''
}

/** 组摘要文案：「N / M 在运行」。 */
function groupSummary(group: GroupRow): string {
  return t('container.group.runningOf', { running: group.running, total: group.total })
}

/**
 * 表格实例。
 *
 * ⚠️ **通过 `defineExpose` 交出去**而不是让调用方传 ref 进来：
 * prop 是只读的，父组件传进来的 ref 对象在子组件里改它属于「改 props」，
 * Vue 会告警，而告警在开发时一闪而过、很容易被忽略。
 */
const tableRef = ref<TableInstance | null>(null)

const ROW_HEIGHT = 80
const BODY_HEIGHT = 560
const OVERSCAN = 3
const WINDOW_STEP = 4
const selection = computed(() => new Set(props.selectedRows?.map((row) => row.id)))

/**
 * 视口里第一行的下标。
 *
 * ⚠️ **按 `WINDOW_STEP`（4 行）取整**：窗口只在 4 行的整数倍上移动，
 * 于是「滚过 320px」与「滚过 319px」渲染的是同一批行——
 * 一次快速滚动里窗口变化的次数比按像素算少一个数量级。
 *
 * ⚠️ 末尾那行 `Math.min` 是**贴底**的钳制：列表只剩几行时窗口不能越过末尾，
 * 否则会渲染出空行、底部出现一段空白。
 */
function viewportStartFor(top: number): number {
  return Math.min(
    Math.floor(top / (ROW_HEIGHT * WINDOW_STEP)) * WINDOW_STEP,
    Math.max(0, props.containers.length - BODY_HEIGHT / ROW_HEIGHT)
  )
}

const windowed = computed(() => props.virtual && !props.grouped)
const scrollTop = ref(0)
const viewportStart = computed(() => viewportStartFor(scrollTop.value))
const start = computed(() => Math.max(0, viewportStart.value - OVERSCAN))
const end = computed(() => Math.min(
  props.containers.length, viewportStart.value + BODY_HEIGHT / ROW_HEIGHT + OVERSCAN + WINDOW_STEP
))
const displayed = computed(() => windowed.value ? props.containers.slice(start.value, end.value) : props.containers)
const windowStyle = computed(() => windowed.value ? {
  '--container-row-height': `${ROW_HEIGHT}px`,
  '--container-window-before': `${start.value * ROW_HEIGHT}px`,
  '--container-window-after': `${(props.containers.length - end.value) * ROW_HEIGHT}px`
} : undefined)

const renderedContainers = computed(() => props.grouped
  ? [...props.containers, ...(props.groups ?? []).flatMap((group) => group.children)]
  : displayed.value)

watch(displayed, (rows) => emit('visibleRows', rows), { immediate: true })

/**
 * 滚动处理：**只在窗口真的变了的时候**才动响应式状态（0.16.0）。
 *
 * ## 为什么不能每像素都重算
 * `scrollTop` → `viewportStart` → `start`/`end` → `displayed` 是一条响应式链，
 * 而 `displayed` 每次求值都 `slice` 出一个**新数组**：
 * `:data` 的身份跟着变 → el-table 认为「数据换了」→ 重渲染整张表体
 * （EP 内部是 `setData`：重排行、重算列宽、重新布局）。
 * 于是「滚了 1px、窗口没变」也要把整张表重画一遍——
 * 1000 行的表就是这么滚出慢帧的。
 *
 * ## 为什么不用 `requestAnimationFrame` 合并滚动事件
 * ⚠️ 滚动事件是**异步**派发的（Chromium 的异步滚动：滚动发生在合成器线程，
 * 事件在后续才送到主线程），放进 rAF 里就等于**晚一帧**处理：
 * 快速滚动时新进入视口的行还没渲染，底部会闪出一段空白。
 * 而这里的代价只是「每像素算一次下标」（一次除法，可忽略），
 * 因此选择**同步算、但只在结果变了时才写状态**——
 * Vue 的调度器本身会把一帧内的多次写入合并成一次渲染。
 */
function onScroll({ scrollTop: top }: { scrollTop: number }): void {
  if (!windowed.value || viewportStartFor(top) === viewportStart.value) return
  scrollTop.value = top
}

function selectRow(row: ContainerSummary, checked: boolean): void {
  const rest = props.selectedRows?.filter((item) => item.id !== row.id) ?? []
  emit('selectionChange', checked ? [...rest, row] : rest)
}


function reportGroupChange(row: TableRow, expanded: boolean | TableRow[]): void {
  if (isGroupRow(row) && typeof expanded === 'boolean') emit('toggleGroup', row.key, expanded)
}

function firstVisibleId(): string | undefined {
  const table = tableRef.value?.$el as HTMLElement | undefined
  const scrollArea = table?.querySelector<HTMLElement>('.el-scrollbar__wrap')
  const outer = table?.closest('main')
  const top = Math.max(scrollArea?.getBoundingClientRect().top ?? 0, outer?.getBoundingClientRect().top ?? 0)
  return Array.from(table?.querySelectorAll<HTMLElement>('.el-table__body [data-table-container-id]') ?? [])
    .find((node) => node.offsetParent !== null && (node.closest('tr') ?? node).getBoundingClientRect().bottom > top)
    ?.dataset.tableContainerId
}

function scrollToId(id: string): void {
  const table = tableRef.value?.$el as HTMLElement | undefined
  if (windowed.value) {
    const index = props.containers.findIndex((row) => row.id === id)
    const top = Math.max(0, index) * ROW_HEIGHT
    scrollTop.value = top
    tableRef.value?.setScrollTop(top)
    return
  }

  Array.from(table?.querySelectorAll<HTMLElement>('.el-table__body [data-table-container-id]') ?? [])
    .find((node) => node.dataset.tableContainerId === id)
    ?.scrollIntoView({ block: 'start' })
}

function restoreSelection(selected: ContainerSummary[]): void {
  if (!tableRef.value || windowed.value) return

  restoringSelection = true
  try {
    tableRef.value.clearSelection()
    const ids = new Set(selected.map(({ id }) => id))
    for (const row of renderedContainers.value) {
      if (ids.has(row.id)) tableRef.value.toggleRowSelection(row, true)
    }
  } finally {
    restoringSelection = false
  }
}

/**
 * EP 当前选中的**容器**与给定选区是否一致。
 *
 * ⚠️ 组行不算：它不是可操作对象，而 EP 的树形选择会把它一并放进选择数组
 * （子行全选时父行被记为选中）。
 */
function selectionMatches(rows: ContainerSummary[]): boolean {
  const table = tableRef.value
  if (!table) return false

  const current = table
    .getSelectionRows()
    .filter((row): row is ContainerSummary => !isGroupRow(row as TableRow))
    .map((row) => row.id)
  const ids = new Set(rows.map((row) => row.id))

  if (current.length !== ids.size) return false

  return current.every((id) => ids.has(id))
}

/**
 * 把**路由页**持有的选区同步回 EP。
 *
 * ## 为什么需要这一步
 * 「选区归路由页」意味着路由页是**唯一的事实来源**——
 * 手机卡片列表与桌面表格都只是它的一面。
 * 而 EP 的选择列自己维护一份内部状态：路由页改了选区
 * （切换布局后恢复、批量动作后清空）而 EP 不知道，
 * 就会出现「路由页说有 3 个被选中，表格上一个勾都没有」。
 *
 * ## 为什么只在**不一致**时才重放
 * 用户在表格里勾选时，EP 先改自己的状态、再通知路由页，
 * 路由页再把同一份选区写回来——每次都重放就是
 * 「勾一个 → 全清 → 再逐个勾回来」，既慢又会让复选框闪。
 *
 * ⚠️ **窗口化模式不走这里**：那套是自绘复选框，
 * 状态直接由 `props.selectedRows` 渲染，不需要回放。
 */
watch(
  () => (props.selectedRows ?? []).map((row) => row.id).sort().join(','),
  () => {
    if (windowed.value || !tableRef.value) return
    if (selectionMatches(props.selectedRows ?? [])) return

    restoreSelection(props.selectedRows ?? [])
  }
)

defineExpose({
  firstVisibleId,
  scrollToId,
  restoreSelection,
  /** 清空选择（筛选变化、批量动作执行后由调用方调用）。 */
  clearSelection: () => tableRef.value?.clearSelection(),
  scrollToTop: () => {
    scrollTop.value = 0
    tableRef.value?.setScrollTop(0)
  }
})

/**
 * 每个容器的端口展示结果（容器 ID → 分好组的端口）。
 *
 * ⚠️ **在 `computed` 里算一次**而不是在模板里调函数：
 * 模板里的 `portGroups(row)` 每渲染一次就算一次，而它内部要分组 + 排序——
 * 一页 20 行 × 每次刷新都在重复做同一件事。
 */
const portGroups = computed<Record<string, PortDisplay[]>>(() => {
  const map: Record<string, PortDisplay[]> = {}

  for (const container of renderedContainers.value) {
    map[container.id] = describePorts(container.ports)
  }

  return map
})

/**
 * 一个指标单元格要渲染的全部东西。
 *
 * ## 为什么把「文案 + 采样 + 上限 + 提示」一起算好
 * 模板里分开算的话，同一个单元格要连续调四五次函数（取采样、取峰值、格式化、
 * 拼 tooltip），而每次都是同一批数据；更重要的是**上限必须和文案成对出现**——
 * 文案是「0.5%」而上限是另一处算出来的 100，一旦两处口径不一致，
 * 用户看到的就是一条「按不同纵轴画的线」。
 */
interface MetricCell {
  /** 主文案。 */
  text: string
  /** 采样序列（旧 → 新）。 */
  values: (number | null)[]
  /** 纵轴上限。 */
  max: number
  /** 图表与数值共用的悬浮提示（含轴范围）。 */
  label: string
}

interface MetricCells {
  cpu: MetricCell
  memory: MetricCell
  network: MetricCell
}

/**
 * 把采样序列换算成三个指标单元格（容器 ID → 单元格）。
 *
 * 在 `computed` 里一次算完，而不是在模板里按需算：模板里那种写法会在
 * 每次回流（每秒一批）时把同一页的 100 行重算 3 遍，而结果完全一样。
 *
 * ## 三个纵轴上限的取法各不相同（但它们都有**绝对含义**）
 * | 指标 | 上限 | 理由 |
 * |------|------|------|
 * | CPU | 100（峰值超 100 时取峰值） | 百分比；多核并行会让它超 100 |
 * | 内存 | 100（= 占上限的百分比） | 「离打满还有多远」才是要看的 |
 * | 网络 | 峰值 | 速率没有天然上限，只能自比 |
 *
 * 内存上限未设（`memoryLimit === 0`）时退回「按用量峰值画」：
 * 没有分母就没有百分比，画一条占比恒为 0 的直线等于声称「它一直没占内存」。
 */
const metricViews = computed<Record<string, MetricCells | undefined>>(() => {
  const map: Record<string, MetricCells | undefined> = {}

  for (const container of renderedContainers.value) {
    const samples = props.series[container.id]

    if (!samples || samples.length === 0) continue

    const sample = samples[samples.length - 1]
    if (!sample) continue

    const count = samples.length

    // ---- CPU ----
    const cpuValues = samples.map((item) => item.cpuPercent)
    const cpuMax = Math.max(100, peakOf(cpuValues))

    // ---- 内存 ----
    // 只要有一条采样带上限，就统一按「占上限的百分比」画；
    // 中途改变上限（热更新）会让曲线跳一下，但那是事实。
    const hasMemoryLimit = samples.some((item) => item.memoryLimit > 0)
    const memoryValues = hasMemoryLimit
      ? samples.map((item) =>
          item.memoryLimit > 0 ? (item.memoryUsage / item.memoryLimit) * 100 : null
        )
      : samples.map((item) => item.memoryUsage)
    const memoryMax = hasMemoryLimit ? 100 : peakOf(memoryValues)

    // ---- 网络 ----
    const networkValues = samples.map((item) => item.networkRxBytesPerSecond)
    const networkMax = peakOf(networkValues)

    // 内存的**可见文案只给已用量**：`160.0 MB / 62.5 GB` 在 110px 的列里会被折行，
    // 而折行后一行指标就变成了两行文字，整张表的行高跟着被撑开。
    // 上限没有丢——它在 tooltip 里（用户真正想知道「离满还有多远」时会悬停）。
    const memoryLabel =
      sample.memoryLimit > 0
        ? t('container.col.memoryTitle', {
            used: formatBytes(sample.memoryUsage),
            limit: formatBytes(sample.memoryLimit)
          })
        : t('container.col.memoryTitleNoLimit', { used: formatBytes(sample.memoryUsage) })

    map[container.id] = {
      cpu: {
        text: formatPercent(sample.cpuPercent),
        values: cpuValues,
        max: cpuMax,
        label: t('container.col.cpuTitle', { count, max: Math.round(cpuMax) })
      },
      memory: {
        text: formatBytes(sample.memoryUsage),
        values: memoryValues,
        max: memoryMax,
        label: memoryLabel
      },
      network: {
        text: formatRate(sample.networkRxBytesPerSecond),
        values: networkValues,
        max: networkMax,
        label: t('container.col.networkTitle', {
          count,
          peak: formatRate(networkMax)
        })
      }
    }
  }

  return map
})

/** 取某行的指标单元格（模板里要用它两三次，避免重复写索引）。 */
function metricView(row: ContainerSummary): MetricCells | undefined {
  return metricViews.value[row.id]
}

/**
 * 网络速率的展示。
 *
 * ⚠️ 不能用 `formatPercent`：速率的单位是字节/秒，百分比格式化会把它错写成 `x%`。
 */
function formatRate(bytesPerSecond: number | null): string {
  if (bytesPerSecond === null) return '—'

  if (bytesPerSecond >= 1024 * 1024) return `${(bytesPerSecond / 1024 / 1024).toFixed(1)} MB/s`
  if (bytesPerSecond >= 1024) return `${(bytesPerSecond / 1024).toFixed(0)} KB/s`

  return `${Math.round(bytesPerSecond)} B/s`
}
</script>

<template>
  <!--
    列宽分工：`min-width` 的列吃掉容器富余出来的宽度，`width` 的列纹丝不动。
       状态（徽标 + 一行状态文案）、创建时间（一段定长日期）、操作（一排定宽图标）、
       三个指标列都是内容长度可预期的列，给固定宽才不会随窗口缩放抖动；
       名称 / 镜像 / 端口三列内容长度不定，让它们按比例瓜分多余空间。

     ⚠️ **名称列没有 `v-if`**：它是行身份 + 进详情的唯一入口，
     不在 `columns` 开关里（理由见 props 的 `columns` 注释）。

       `sortable="custom"` 表示**本地不算、交给后端排**：Docker 侧要一次取全量才能定序，
       前端排当前页会得出一个看着对、全局错的顺序。 -->
  <el-table
    ref="tableRef"
    v-loading="loading"
    :data="rows"
    :row-key="rowKeyOf"
    :default-expand-all="grouped && !expandedGroupKeys"
    :expand-row-keys="expandedGroupKeys?.map((key) => `group:${key}`)"
    @expand-change="reportGroupChange"
    :span-method="spanMethod"
    :row-class-name="rowClassName"
    :height="windowed ? BODY_HEIGHT + 40 : undefined"
    :class="{ 'container-table-windowed': windowed }"
    :style="windowStyle"
    @scroll="onScroll"
    empty-text=""
    @selection-change="onSelectionChange"
    @sort-change="emit('sortChange', $event)"
  >
    <el-table-column v-if="selectable && windowed" width="44">
      <template #header>
        <el-checkbox
          :model-value="containers.length > 0 && selection.size === containers.length"
          :indeterminate="selection.size > 0 && selection.size < containers.length"
          :aria-label="t('container.selectAll')"
          @change="emit('selectionChange', $event ? containers : [])"
        />
      </template>
      <template #default="{ row }">
        <el-checkbox
          :model-value="selection.has(row.id)"
          :aria-label="row.name"
          @change="selectRow(row, $event === true)"
        />
      </template>
    </el-table-column>

    <!--
      选择列：`column-key="selection"` 供合并单元格规则认列
      （组行要在这格里画三态复选框，不能被合并掉）。

      ⚠️ **不设 `selectable`**：组行必须可勾选——EP 的树形选择默认
      `checkStrictly=false`，勾上父行会级联到子行，半选状态也由 EP 维护。
      一旦把组行设成不可选，组级的三态复选框就变成灰的、点不动。
    -->
    <el-table-column
      v-else-if="isColumnVisible('selection')"
      column-key="selection"
      type="selection"
      width="44"
      reserve-selection
    />

    <!--
      名称列：既是行身份，又是进详情的唯一入口。

      ⚠️ `column-key="name"`：组行的合并单元格按**列**认人，
      没有 column-key 时 EP 给的是 `undefined`，规则表里就得靠下标猜列。

      ⚠️ `:class-name`：分组模式下这一格要改成 flex（见 `main.css` 的
      `.app-name-col`）——EP 的树形前缀是**行内元素**，而单元格内容是块级容器时，
      箭头会独占一行。**只在分组模式挂这个类**：非分组模式（编排详情页）
      的 DOM 必须一字不变。
    -->
    <el-table-column
      prop="name"
      column-key="name"
      :class-name="grouped ? 'app-name-col' : ''"
      :label="t('container.col.name')"
      min-width="240"
      sortable="custom"
    >
      <template #default="{ row }">
        <!--
          ⚠️ **插槽必须只有一个根元素**（下面那个 `div`）。

          EP 的列组件会把插槽内容**用假行再渲染一份**到隐藏的测量容器
          `.hidden-columns` 里（假行是 `row: {}`），用来量列宽。
          插槽返回**多个根**时（`v-if`/`v-else` 会编译成 Fragment），
          那份副本会把整块内容也带进去——于是页面上多出一个**空按钮**
          （假行没有 name/id），它排在真实行前面。

          症状极其隐蔽：点「容器名」发出的却是**空对象**，
          而表格看上去完全正常（那个副本在 `.hidden-columns` 里，不可见）。
        -->
        <div class="app-name-body">
          <!--
            **组行**：项目名 + Compose 标记 + 摘要。
            这一格横跨到行动作列之前（见 `groupRowSpan`）。
          -->
          <span v-if="isGroupRow(row)" class="flex items-center gap-2">
            <span class="shrink-0 font-medium text-content-strong">{{ row.project }}</span>
            <el-tag size="small" type="info" class="shrink-0">{{ t('container.group.composeTag') }}</el-tag>
            <span class="app-truncate text-xs text-content-faint">{{ groupSummary(row) }}</span>
          </span>

          <!--
            容器行：名称即详情入口。用 `<button>` 而不是 `<div @click>`。
            div 版本键盘 Tab 不到、读屏念不出「这是个可点的东西」，
            也无法响应 Enter / Space——而「点名称看详情」是最顺手的路径，
            不该只对鼠标用户成立。
            `text-left` + `w-fit`：默认 button 是居中的且撑满，直接套样式会把
            两行内容（名称 + 短 ID）居中排掉，左对齐的表格列会被撑歪。

            ⚠️ 悬浮提示**始终**给，不按「是否被截断」来判断：
            容器名往往带前缀与随机后缀，同一列里有的长有的短，
            用户没法从「这行没提示」推断出「这行没被截断」——
            提示在不在与内容长短无关，才能被当作可靠的入口。
          -->
          <template v-else>
            <el-tooltip :content="row.name" placement="top-start" :show-after="TIP_DELAY_MS">
              <button
                type="button"
                class="app-truncate block w-fit max-w-full text-left font-medium text-content-strong hover:text-brand-500 hover:underline"
                :data-table-container-id="row.id"
                @click="emit('openDetail', row)"
              >
                {{ row.name }}
              </button>
            </el-tooltip>
            <el-tooltip :content="row.id" placement="top-start" :show-after="TIP_DELAY_MS">
              <div class="app-truncate font-mono text-xs text-content-faint">
                {{ row.id.slice(0, 12) }}
              </div>
            </el-tooltip>
          </template>
        </div>
      </template>
    </el-table-column>

    <!--
      服务列（编排详情页专用）：容器名（`shop-api-1`）与 compose 服务名（`api`）
      不是一回事——用户在 Compose 文件里写的是服务名，
      而「哪个服务没起来」这个问题要靠服务名才能问出口。
    -->
    <el-table-column
      v-if="isColumnVisible('service')"
      :label="t('container.col.service')"
      min-width="120"
    >
      <template #default="{ row }">
        <span class="text-sm text-content">{{ row.composeService ?? '—' }}</span>
      </template>
    </el-table-column>

    <el-table-column
      v-if="isColumnVisible('image')"
      prop="image"
      :label="t('container.col.image')"
      min-width="200"
      sortable="custom"
    >
      <template #default="{ row }">
        <!--
          ⚠️ **插槽只能有一个根元素**：EP 会用「假行」再渲染一份插槽内容，
          多根会编译成 Fragment，于是页面上多出一个空按钮（假行没有镜像名），
          而表格看上去完全正常。所以标记与镜像名包在同一个 `<span>` 里。
        -->
        <span class="flex items-center gap-1.5 min-w-0">
          <!--
            镜像更新标记：**只对容器行**画。
            组行代表的是一组容器，「它们有没有更新」不是一个能给出单一答案的问题。
          -->
          <ImageUpdateIndicator
            v-if="row.id && !isGroupRow(row)"
            :state="imageUpdateResults[row.id]?.state ?? 'unchecked'"
            :reason="imageUpdateResults[row.id]?.reason ?? null"
            :local-digest="imageUpdateResults[row.id]?.localDigest ?? null"
            :remote-digest="imageUpdateResults[row.id]?.remoteDigest ?? null"
            :published-at="imageUpdateResults[row.id]?.publishedAt ?? null"
          />
          <!-- 镜像名同样始终给提示：长镜像名（带仓库地址 + 标签 + 摘要）会被截断 -->
          <el-tooltip :content="row.image" placement="top-start" :show-after="TIP_DELAY_MS">
            <span class="app-truncate block text-sm">{{ row.image }}</span>
          </el-tooltip>
        </span>
      </template>
    </el-table-column>

    <!--
      状态列：**状态与健康合成一列**。
      「运行中」和「健康」回答的是同一个问题——「这个服务还好吗」，
      分成两列时一行里会出现「运行中 / 不健康」两个词，读者得自己判断哪个才是结论。
      合成后只有四种结论：健康 / 不健康（黄）/ 运行中 / 已停止。
    -->
    <el-table-column
      v-if="isColumnVisible('composeProject')"
      :label="t('container.col.composeProject')"
      min-width="140"
      show-overflow-tooltip
    >
      <template #default="{ row }">
        {{ row.composeProject ?? '—' }}
      </template>
    </el-table-column>

    <el-table-column
      v-if="isColumnVisible('state')"
      prop="state"
      :label="t('container.col.state')"
      width="170"
      sortable="custom"
    >
      <template #default="{ row }">
        <div class="flex items-center gap-2">
          <ContainerStatusBadge
            :status="row.state"
            :health="healthMap[row.id]?.healthStatus ?? null"
          />
          <!-- 重启次数：健康信息自带的副产品，丢了可惜；跟着状态一起显示 -->
          <span
            v-if="(healthMap[row.id]?.restartCount ?? 0) > 0"
            class="text-xs text-status-warn app-tabular"
            :title="t('container.detail.restartCount')"
          >
            ↻ {{ healthMap[row.id]?.restartCount }}
          </span>
        </div>
        <div v-if="row.status" class="app-truncate mt-0.5 text-xs text-content-faint">
          {{ row.status }}
        </div>
      </template>
    </el-table-column>

    <!--
      三个指标列：**数值在上、迷你图在下**的纵向布局。

      ⚠️ 早先是横排（数值 + 80px 裸图），一列 130–150px 装不下
      「160.0 MB / 62.5 GB」这种文案，于是单元格内折行——一行指标变成两行文字，
      整张表的行高被撑开，看上去就是「挤在一堆」。
      纵向布局只占一列宽（112px），两行都是单行文本，不会折行。

      ⚠️ **宽度必须写死**：`min-width` 会让这三列随窗口缩放，
      而迷你图是拉满整宽的——列一宽，同一个百分比的变化幅度看起来就变缓了。

      ⚠️ 内存**只显示已用量**：上限放 tooltip。用户要判断「离满还有多远」时
      看图的高度比例就够了，而把「62.5 GB」一直摆在列里只会吃掉宽度。
    -->
    <el-table-column v-if="isColumnVisible('cpu')" :label="t('container.col.cpu')" width="112">
      <template #default="{ row }">
        <div v-if="metricView(row)" class="flex flex-col gap-1">
          <span class="font-mono text-xs app-tabular">{{ metricView(row)!.cpu.text }}</span>
          <MetricSparkline
            :values="metricView(row)!.cpu.values"
            :max="metricView(row)!.cpu.max"
            tone="cpu"
            :label="metricView(row)!.cpu.label"
          />
        </div>
        <span v-else class="text-xs text-content-faint">—</span>
      </template>
    </el-table-column>

    <el-table-column v-if="isColumnVisible('memory')" :label="t('container.col.memory')" width="112">
      <template #default="{ row }">
        <div v-if="metricView(row)" class="flex flex-col gap-1">
          <span
            class="font-mono text-xs app-tabular"
            :title="metricView(row)!.memory.label"
          >
            {{ metricView(row)!.memory.text }}
          </span>
          <MetricSparkline
            :values="metricView(row)!.memory.values"
            :max="metricView(row)!.memory.max"
            tone="memory"
            :label="metricView(row)!.memory.label"
          />
        </div>
        <span v-else class="text-xs text-content-faint">—</span>
      </template>
    </el-table-column>

    <el-table-column v-if="isColumnVisible('network')" :label="t('container.col.network')" width="112">
      <template #default="{ row }">
        <div v-if="metricView(row)" class="flex flex-col gap-1">
          <span class="font-mono text-xs app-tabular">{{ metricView(row)!.network.text }}</span>
          <MetricSparkline
            :values="metricView(row)!.network.values"
            :max="metricView(row)!.network.max"
            tone="network"
            :label="metricView(row)!.network.label"
          />
        </div>
        <span v-else class="text-xs text-content-faint">—</span>
      </template>
    </el-table-column>

    <!--
      端口列。

      ⚠️ **一行一个映射**：`-p 8080:80` 在 Docker 里是两条记录
      （`0.0.0.0` 与 `::`），逐条渲染会让同一个端口占两行、
      而两行长得几乎一样——用户会以为是两个端口。合并规则见 `describePorts`。

      ⚠️ **只有 TCP 才是链接**：UDP 没有浏览器能直接打开的语义，
      做成链接只会让人点开发现打不开。
    -->
    <el-table-column v-if="isColumnVisible('ports')" :label="t('container.col.ports')" min-width="220">
      <template #default="{ row }">
        <div
          v-if="(portGroups[row.id] ?? []).length > 0"
          class="flex flex-col gap-0.5 font-mono text-xs leading-relaxed"
        >
          <div
            v-for="(group, index) in portGroups[row.id] ?? []"
            :key="index"
            class="flex items-baseline gap-1"
          >
            <!--
              链接新窗口打开：`target="_blank"` + `rel="noopener noreferrer"`。
              ⚠️ `noopener` 不能省：新窗口里的页面能通过 `window.opener`
              反向操控本页（改地址、发起请求），而目标地址是用户自己填的端口。
            -->
            <el-tooltip
              v-if="group.url"
              :content="group.url"
              placement="top-start"
              :show-after="TIP_DELAY_MS"
            >
              <a
                :href="group.url"
                target="_blank"
                rel="noopener noreferrer"
                class="text-brand-500 hover:underline"
              >
                {{ group.text }}
              </a>
            </el-tooltip>
            <span v-else>{{ group.text }}</span>

            <!--
              同一端口绑了多个**具体**地址：只显示首个，其余收成「+N」。
              通配地址（0.0.0.0 / ::）不算——它们只表达「所有网卡」，列出来是噪声。
            -->
            <span
              v-if="group.extraIps.length > 0"
              class="text-content-faint"
              :title="group.extraIps.join('\n')"
            >
              +{{ group.extraIps.length }}
            </span>
          </div>
        </div>
        <span v-else class="text-xs text-content-faint">—</span>
      </template>
    </el-table-column>

    <el-table-column
      v-if="isColumnVisible('created')"
      prop="created"
      :label="t('container.col.created')"
      width="170"
      sortable="custom"
    >
      <template #default="{ row }">
        <span class="text-xs text-content-muted">{{ formatDateTime(row.created) }}</span>
      </template>
    </el-table-column>

    <!--
      行动作列：内容由调用方给（`row-actions` 插槽；组行用 `group-actions`）。
      宽度固定 190px：**四个 28px 方形描边按钮 + 一个「更多」触发器**
      （5×28 = 140px）+ 4 个 4px 间隙 = 156px，
      再减去 EP `.cell` 的左右各 12px 内边距 → 190px 刚好放得下。

      ⚠️ 0.16.0 之前这里是 180px 却塞了**六个** 28px 圆形按钮（168px），
      加上内边距需要 192px —— **最后一个（删除）按钮被裁掉约 12px**，
      看着像渲染坏了。现在操作列为五个行内动作与「更多」预留宽度。

      ⚠️ **`column-key="actions"`**：组行的合并单元格靠它认列——
      行动作列不在合并范围内，组级动作（停止项目 / 更多）要落在这一格。
    -->
    <el-table-column
      v-if="isColumnVisible('actions')"
      column-key="actions"
      :label="t('container.col.actions')"
      width="214"
    >
      <template #default="{ row }">
        <!-- ⚠️ `gap-1`：行内按钮读成一个按钮组，靠的是「彼此挨着但不贴住」。 -->
        <div class="flex items-center gap-1">
          <!--
            组行：组级动作（停止整个项目 / 进入编排详情）。
            与子行的动作**分开**：两者的作用对象不同（项目 vs 容器），
            混在一排图标里会让人点错——而点错的后果是停掉一整个项目。
          -->
          <slot v-if="isGroupRow(row)" name="group-actions" :group="row" />

          <!-- 容器行：行内动作 -->
          <slot v-else name="row-actions" :row="row" />
        </div>
      </template>
    </el-table-column>
  </el-table>
</template>


<style scoped>
.container-table-windowed :deep(.el-table__body-wrapper .el-scrollbar__view) {
  padding-block: var(--container-window-before) var(--container-window-after);
}

.container-table-windowed :deep(.el-table__body td.el-table__cell) {
  height: var(--container-row-height);
  padding-block: 0;
}

.container-table-windowed :deep(.el-table__body td.el-table__cell > .cell) {
  max-height: calc(var(--container-row-height) - 8px);
  overflow: auto;
}
</style>
