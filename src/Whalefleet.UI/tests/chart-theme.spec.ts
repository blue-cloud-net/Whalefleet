import { describe, expect, it, vi, afterEach } from 'vitest'
import { chartTooltipStyle, cssColor, cssVar } from '../src/utils/chart-theme'

/**
 * 图表主题色读取的**纯函数**测试（0.19.0 修）。
 *
 * ## 为什么要单测它
 * ECharts 的 canvas **不继承 CSS 变量** ⇒ 所有颜色必须在运行时从
 * `document.documentElement` 上读出来。而本项目的令牌有**两种形态**：
 *
 * | 令牌 | 形态 | 能否直接当颜色用 |
 * |---|---|---|
 * | `--surface-elevated` / `--border-subtle` | 十六进制（`#1a222b`） | ✅ |
 * | `--text-body` / `--text-muted` | **RGB 通道三元组**（`203 213 225`） | ❌ |
 *
 * ⚠️ 三元组单独出现时**不是合法 CSS 颜色**——直接丢给 ECharts 会解析失败，
 * 于是该项回退到 ECharts 的默认值：**白底黑字的 tooltip**（正是要修的那个缺陷）。
 * ⇒ 这一层必须包成 `rgb(...)`，且要测到。
 */
describe('cssVar —— 取原始值', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('取得到时返回变量的原始文本（不做颜色格式化）', () => {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: () => '  203 213 225  '
    } as unknown as CSSStyleDeclaration)

    expect(cssVar('--text-body', '#000')).toBe('203 213 225')
  })

  it('取不到时返回回退值', () => {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: () => ''
    } as unknown as CSSStyleDeclaration)

    expect(cssVar('--text-body', '#334155')).toBe('#334155')
  })
})

describe('cssColor —— 变成可以直接当颜色用的值', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  /**
   * 造一个只返回指定变量的 getComputedStyle 桩。
   *
   * @param value 变量值。
   * @returns 桩函数。
   */
  function mockVar(value: string): void {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: () => value
    } as unknown as CSSStyleDeclaration)
  }

  it('RGB 通道三元组被包成 rgb(...)', () => {
    mockVar('203 213 225')

    expect(cssColor('--text-body', '#334155')).toBe('rgb(203 213 225)')
  })

  it('逗号分隔的三元组也能包成 rgb(...)', () => {
    mockVar('203,213,225')

    expect(cssColor('--text-body', '#334155')).toBe('rgb(203 213 225)')
  })

  it('十六进制原样返回（已经是合法颜色）', () => {
    mockVar('#1a222b')

    expect(cssColor('--surface-elevated', '#ffffff')).toBe('#1a222b')
  })

  it('取不到时返回回退值', () => {
    mockVar('')

    expect(cssColor('--text-body', '#334155')).toBe('#334155')
  })
})

describe('chartTooltipStyle —— tooltip 的主题化样式', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('三项都取自主题令牌，且都是合法颜色', () => {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: (name: string) => {
        if (name === '--surface-elevated') return '#1a222b'
        if (name === '--border-subtle') return '#2a3441'
        if (name === '--text-body') return '203 213 225'

        return ''
      }
    } as unknown as CSSStyleDeclaration)

    const style = chartTooltipStyle()

    expect(style.backgroundColor).toBe('#1a222b')
    expect(style.borderColor).toBe('#2a3441')
    expect(style.textStyle.color).toBe('rgb(203 213 225)')
  })

  it('⚠️ 绝不能是 ECharts 的内置默认值（那是白底深字）', () => {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: () => ''
    } as unknown as CSSStyleDeclaration)

    const style = chartTooltipStyle()

    // ECharts 内置：`backgroundColor: '#fff'`、`textStyle.color: '#333'`。
    expect(style.backgroundColor).not.toBe('#fff')
    expect(style.textStyle.color).not.toBe('#333')
  })
})

/**
 * tooltip 必须挂到 `<body>`（0.19.0 修）。
 *
 * ECharts 的 tooltip 默认挂在**图表容器里**，而图表卡是
 * `app-card … overflow-hidden` ⇒ 趋势图 `trigger: 'axis'` 会把**全部曲线**
 * 逐条列出，高度远超卡片 ⇒ **上半截被直接裁掉**（症状：「悬浮框被限制在里面了」）。
 */
describe('chartTooltipStyle —— 不被卡片裁剪', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('挂到 body（而不是图表容器里）', () => {
    vi.spyOn(window, 'getComputedStyle').mockReturnValue({
      getPropertyValue: () => ''
    } as unknown as CSSStyleDeclaration)

    expect(chartTooltipStyle().appendTo).toBe('body')
  })
})
