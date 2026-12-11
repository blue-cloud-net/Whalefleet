/**
 * 图表的**主题色读取**（0.19.0 修）。
 *
 * ## 为什么要有它
 * ECharts 的 canvas **不继承 CSS 变量**——它把颜色当字符串解析，
 * 因此所有颜色必须在**运行时**从 `document.documentElement` 上读出来。
 * 两张图（`MetricsChart` / `ContainerUsageChart`）都需要这套读取，
 * 抄两遍就会漂——一处改了另一处没改，颜色对不上。
 *
 * ## ⚠️ ECharts 的 tooltip 默认是**白底深字**
 * ECharts 内置的 tooltip 样式是硬编码的：
 * `backgroundColor: '#fff'` / `borderColor: '#ccc'` / `textStyle.color: '#333'`。
 * 它**不读**主题变量 ⇒ 暗色模式下，鼠标一移到图上就弹出一块纯白气泡，
 * 深色界面里格外刺眼（而且它和同一页面的 `el-tooltip` 修好前是同一个毛病）。
 * ⇒ 这里统一给出 tooltip 的主题化样式，两张图共用。
 *
 * ## ⚠️ CSS 变量有两种形态，不能直接丢给 ECharts
 * 本项目的令牌里：
 * - `--surface-elevated` / `--border-subtle` 是**十六进制**（`#1a222b`）——
 *   可以直接当颜色用；
 * - `--text-body` 是**RGB 通道三元组**（`203 213 225`）——
 *   它**不是合法的 CSS 颜色**，必须包成 `rgb(...)` 才能用。
 * <br/>
 * 直接把三元组丢给 ECharts ⇒ 解析失败 ⇒ 该项颜色回退到 ECharts 的默认值
 * （对 tooltip 来说就是白底黑字，等于没改）。
 */

/**
 * 从 CSS 变量里取原始值。
 *
 * @param name 变量名（带 `--`）。
 * @param fallback 取不到时的回退值。
 * @returns 变量的原始文本（未做颜色格式化）。
 */
export function cssVar(name: string, fallback: string): string {
  if (typeof window === 'undefined') return fallback

  const value = getComputedStyle(document.documentElement).getPropertyValue(name).trim()

  return value === '' ? fallback : value
}

/**
 * 从 CSS 变量里取一个**可以直接当颜色用**的值。
 *
 * @param name 变量名（带 `--`）。
 * @param fallback 取不到时的回退值（必须是合法颜色）。
 * @returns 合法颜色字符串。
 *
 * ⚠️ **RGB 三元组会被包成 `rgb(...)`**：本项目的文本色令牌存的是
 * `203 213 225` 这种「RGB 通道三元组」（为了支持 `/ 0.5` 这类透明度写法），
 * 它单独出现时**不是合法颜色**。
 */
export function cssColor(name: string, fallback: string): string {
  const raw = cssVar(name, '')

  if (raw === '') return fallback

  // 纯数字三元组（可含空格或逗号）⇒ 包成 rgb()。
  if (/^\d+(\s+|,\s*)\d+(\s+|,\s*)\d+$/.test(raw)) {
    return `rgb(${raw.split(/[\s,]+/).join(' ')})`
  }

  return raw
}

/**
 * ECharts tooltip 的主题化样式。
 *
 * ⚠️ **必须与 `el-tooltip` 用同一套色**：两者在同一个界面上会同时出现
 * （比如图表上悬停出 ECharts 气泡，旁边的行内动作悬停出 EP 气泡），
 * 颜色不一样就像两套浮层。
 *
 * ## ⚠️ `appendTo: 'body'` 是必需的（0.19.0 修）
 * ECharts 的 tooltip 默认**挂在图表容器里**（`appendToBody: false`）。
 * 而图表卡 `ContainerUsageCard` 是 `app-card … overflow-hidden`
 * ⇒ 趋势图 `trigger: 'axis'` 的 tooltip 会把**全部 13 条曲线**逐条列出，
 * 高度远超卡片 ⇒ **上半截被卡片的 `overflow: hidden` 直接裁掉**
 * （症状：「悬浮框被限制在里面了」——列表顶部被切、且滚不上去）。
 * <br/>
 * 挂到 `<body>` 后它不再受任何祖先的裁剪影响。
 * 用 `appendTo: 'body'` 而不是 `appendToBody: true`——后者在 echarts 6 已标记废弃。
 *
 * @returns tooltip 的 `appendTo` / `backgroundColor` / `borderColor` / `textStyle`。
 */
export function chartTooltipStyle(): {
  appendTo: string
  backgroundColor: string
  borderColor: string
  textStyle: { color: string }
} {
  return {
    appendTo: 'body',
    backgroundColor: cssColor('--surface-elevated', '#ffffff'),
    borderColor: cssColor('--border-subtle', '#e2e8f0'),
    textStyle: { color: cssColor('--text-body', '#334155') }
  }
}
