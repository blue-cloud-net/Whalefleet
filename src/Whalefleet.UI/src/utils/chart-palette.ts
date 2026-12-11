/**
 * 图表的**分类色板**（容器占用页的趋势图）。
 *
 * ## 为什么要有它
 * 现状是 6 组「品牌色 / 状态色」轮着上色，两个问题叠在一起：
 *
 * 1. **色值本身是坏的**：那些色取自 CSS 变量，而 CSS 变量里存的是
 *    **RGB 通道三元组**（`64 158 255`）——它**不是合法的 CSS 颜色**。
 *    zrender 解析失败 ⇒ 所有曲线被画成同一个浅灰
 *    （改造前的趋势图截图里三条线颜色完全一样，就是这个原因）。
 * 2. **数量不够**：6 组色在 13 个容器上循环 ⇒ 两条不同的容器同色，
 *    用户对不上人。
 *
 * ⇒ 本模块给出**真正的十六进制色值**，并保证**同一容器在任何一张图、
 * 任何一次刷新里都是同一个颜色**。
 *
 * ## 槽位是怎么分配的
 * 按**容器 ID 首次出现的顺序**占槽位，槽位不再回收：
 * - 「首次出现顺序」与容器名的字典序无关 ⇒ 换一批容器不会让老容器变色；
 * - 「不再回收」保证不会出现「A 走了、B 顶上 A 的颜色」这种颜色漂移。
 * <br/>
 * 槽位用尽（超过 14 个容器）后才开始回绕，此时颜色会重复——
 * 但**线型**（实线 / 虚线 / 点线）是第二通道，仍能区分。
 */

/** 亮色模式下的分类色（14 色）。 */
export const CHART_CATEGORY_LIGHT: readonly string[] = [
  '#2563eb', // 蓝
  '#ea580c', // 橙
  '#16a34a', // 绿
  '#7c3aed', // 紫
  '#0891b2', // 青
  '#db2777', // 粉
  '#ca8a04', // 琥珀
  '#0d9488', // 蓝绿
  '#e11d48', // 玫红
  '#4d7c0f', // 橄榄
  '#0284c7', // 天蓝
  '#9333ea', // 紫罗兰
  '#64748b', // 石板
  '#c2410c' // 砖红
]

/** 暗色模式下的分类色（14 色）：同一批色相，抬到暗底上可读的亮度。 */
export const CHART_CATEGORY_DARK: readonly string[] = [
  '#60a5fa', // 蓝
  '#fb923c', // 橙
  '#4ade80', // 绿
  '#a78bfa', // 紫
  '#22d3ee', // 青
  '#f472b6', // 粉
  '#facc15', // 琥珀
  '#2dd4bf', // 蓝绿
  '#fb7185', // 玫红
  '#a3e635', // 橄榄
  '#38bdf8', // 天蓝
  '#c084fc', // 紫罗兰
  '#94a3b8', // 石板
  '#f87171' // 砖红
]

/** 色板容量（两种模式一致）。 */
export const CHART_CATEGORY_SIZE = CHART_CATEGORY_LIGHT.length

/** 线型：颜色之外的第二通道，色觉障碍下也能分辨。 */
export const CHART_LINE_STYLES = ['solid', 'dashed', 'dotted'] as const

/** 线型。 */
export type ChartLineStyle = (typeof CHART_LINE_STYLES)[number]

/** 容器 ID → 槽位下标。 */
const slots = new Map<string, number>()

/**
 * 清空槽位登记表。
 *
 * ⚠️ **换主机时必须调用**：容器 ID 不会跨主机重复，
 * 而槽位是全局的——不重置的话，第二台主机的容器会接着第一台的槽位往后排，
 * 颜色看着像是「和刚才那台重名」。
 */
export function resetChartPalette(): void {
  slots.clear()
}

/**
 * 取容器占用的槽位（首次出现时分配，之后不变）。
 *
 * @param containerId 容器标识。
 * @returns 槽位下标。
 */
export function chartCategorySlot(containerId: string): number {
  const existing = slots.get(containerId)
  if (existing !== undefined) return existing

  const slot = slots.size
  slots.set(containerId, slot)

  return slot
}

/**
 * 取容器的分类色。
 *
 * @param containerId 容器标识。
 * @param dark 是否暗色模式。
 * @returns 十六进制色值。
 */
export function chartCategoryColor(containerId: string, dark = false): string {
  const palette = dark ? CHART_CATEGORY_DARK : CHART_CATEGORY_LIGHT
  const index = chartCategorySlot(containerId) % palette.length

  return palette[index] ?? palette[0] ?? '#2563eb'
}

/**
 * 取容器的线型。
 *
 * @param containerId 容器标识。
 * @returns 线型。
 */
export function chartLineStyle(containerId: string): ChartLineStyle {
  const index = chartCategorySlot(containerId) % CHART_LINE_STYLES.length

  return CHART_LINE_STYLES[index] ?? 'solid'
}
