/**
 * 容器列表的**按 Compose 项目分组**。
 *
 * 与 `utils/container-status.ts` 同构：纯函数、不引 vue-i18n、可脱离组件单测。
 *
 * ## 为什么分组在前端做
 *
 * Docker 的容器列表接口**没有「按项目聚合」这回事**——它只给一个扁平的容器数组，
 * 项目归属是写在容器上的 `com.docker.compose.project` 标签。
 * 要「一个项目一行、底下挂它的容器」，只能在前端把这批行重新组织一次。
 *
 * ## 但**计数**必须由后端给
 *
 * 分页在服务端、分组在前端 → **一个项目的容器可能跨页断开**。
 * 若组摘要只按当前页的子行统计，用户在第 1 页看到的是「1 of 1 running」，
 * 而这个项目其实有 5 个容器——那是个**看着正常、实则误导**的数字
 * （用户会以为这个项目只有 1 个容器）。
 * 因此组摘要的总数 / 运行数来自服务端的 `counts.byProject`（口径与分面计数一致：
 * 状态筛选之前统计，零额外守护进程调用），本页统计只作为**兜底**。
 */

import { isRunningClass } from '@/utils/container-status'

/**
 * 容器列表的**视图模式**。
 *
 * - `list`：平铺列表（默认，保持改版前的行为）；
 * - `group`：按 Compose 项目分组，独立容器平铺在组之前。
 */
export type ContainerViewMode = 'list' | 'group'

/** 视图模式的全部合法取值（持久化时用来防御非法值）。 */
export const CONTAINER_VIEW_MODES = ['list', 'group'] as const

/**
 * 参与分组的容器**最小结构**。
 *
 * ⚠️ **不直接用 `types/api.ts` 的 `ContainerSummary`**：util 不该依赖 API 层
 * （与 `container-status.ts` 的 `PortLike` 同一处理）。
 * 泛型参数 `T` 保证返回的 `children` 仍是调用方的原始行类型，表格渲染不受影响。
 */
export interface GroupableContainer {
  /** 所属的 Compose 项目名；不属于任何项目时为 `null` / 空白。 */
  composeProject?: string | null
  /** Docker 原始状态文本。 */
  state?: string | null
}

/**
 * 一个 Compose 项目（组行）的摘要与子行。
 *
 * @typeParam T 行类型
 */
export interface ComposeGroup<T> {
  /**
   * 组的**稳定标识**（用作树形表格的行 key）。
   *
   * ⚠️ 与 `project` 目前取值相同，但职责不同：`key` 给表格用（必须稳定、唯一），
   * `project` 给界面显示（将来可能要加前缀或做本地化）。
   */
  key: string
  /** 项目名（组行的标题）。 */
  project: string
  /** 该项目的容器总数。 */
  total: number
  /** 其中属于「运行类」的容器数。 */
  running: number
  /** 组内的容器（保持传入的顺序，即后端的排序结果）。 */
  children: T[]
}

/**
 * 分组结果。
 *
 * @typeParam T 行类型
 */
export interface ContainerGrouping<T> {
  /**
   * **不属于任何 Compose 项目**的容器（手工 `docker run` 起的那些）。
   *
   * ⚠️ 它们**平铺置顶**，不进任何组——不是被吞掉：
   * 用户手工起的容器同样要能点进详情、能被批量操作。
   */
  standalone: T[]
  /** 按项目分出的组。 */
  groups: ComposeGroup<T>[]
}

/**
 * 服务端给的**按项目计数**（`counts.byProject`）。
 *
 * 空串键 = 不属于任何 Compose 项目。
 */
export type ProjectCounts = Record<string, { total: number; running: number }>

/**
 * 把容器行按 Compose 项目分组。
 *
 * @param rows 当前页的容器行
 * @param viewMode 视图模式；`list` 时**不做任何分组**（全部平铺）
 * @param projectCounts 服务端的按项目计数；缺项时回落到本页统计
 * @returns 分组结果
 *
 * ## 组序为什么按**项目名字典序**
 *
 * 排序靠「运行数多的排前面」听起来更聪明，但它会随容器启停而跳动——
 * 用户刚扫过一眼的组可能跑到了别处，找起来要重新扫一遍。
 * 按名字排则稳定、可预期：同一个项目永远在同一个位置。
 *
 * ## 为什么 `list` 模式下 `groups` 是空的
 *
 * 「按项目分组」在这个视图里**不存在**，因此没有组可言。
 * 把所有行塞进 `standalone` 是为了让调用方有一处统一的取数位置
 * （表格只认 `standalone` + `groups` 两个来源），而不是让每个调用方各写一遍分支。
 */
export function groupContainers<T extends GroupableContainer>(
  rows: T[],
  viewMode: ContainerViewMode,
  projectCounts?: ProjectCounts
): ContainerGrouping<T> {
  if (viewMode !== 'group') {
    return { standalone: [...rows], groups: [] }
  }

  const standalone: T[] = []
  const buckets = new Map<string, T[]>()

  for (const row of rows) {
    // ⚠️ **空白项目名等同「没有项目」**：标签值是空白时后端会退化成 null，
    // 这里再兜一次，否则会凭空多出一个名字是空串的组。
    const project = (row.composeProject ?? '').trim()

    if (project.length === 0) {
      standalone.push(row)
      continue
    }

    const bucket = buckets.get(project)

    if (bucket) bucket.push(row)
    else buckets.set(project, [row])
  }

  const groups: ComposeGroup<T>[] = []

  for (const [project, children] of buckets) {
    // ⚠️ **优先用服务端的计数**：只有它跨页真实。
    // 本页统计只是兜底（服务端没给这个键时），
    // 否则组摘要会随翻页而变——第 1 页显示「1 of 1」、第 2 页显示「2 of 2」。
    const counted = projectCounts?.[project]
    const fallback = {
      total: children.length,
      running: children.filter((child) => isRunningClass(child.state)).length
    }

    groups.push({
      key: project,
      project,
      total: counted?.total ?? fallback.total,
      running: counted?.running ?? fallback.running,
      children
    })
  }

  groups.sort((a, b) => (a.project < b.project ? -1 : a.project > b.project ? 1 : 0))

  return { standalone, groups }
}
