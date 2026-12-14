import { describe, expect, it, vi, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import type { UsageComparisonRow, UsageTrendSeries } from '../src/utils/container-usage'

/**
 * 容器占用图表的**接线**测试（0.19.0 重设计）。
 *
 * ## 为什么要有这组用例
 * 「刷新时没有动画」这个缺陷的根因**不在画面上**，而在 `setOption` 的参数上：
 * - 两处 option 都写着 `animation: false`；
 * - 刷新走 `replaceMerge: ['series', ...]` ⇒ series 被销毁重建
 *   ⇒ ECharts 没有「旧值 → 新值」可插值。
 * <br/>
 * 这两件事**不会让页面报错**，画面上也只是「闪了一下」——
 * 自动化测试不盯着 `setOption` 的参数，就永远发现不了它。
 *
 * ## 为什么 mock 掉 ECharts
 * jsdom 没有 canvas，真实渲染会在 zrender 里抛未处理的 Promise 拒绝。
 * 这里要验的是**传参**（动画开关、合并还是重建、series 有没有稳定 id），
 * 不是 canvas 画得对不对。
 */

const { setOption } = vi.hoisted(() => ({ setOption: vi.fn() }))

vi.mock('echarts/core', () => ({
  use: vi.fn(),
  init: vi.fn(() => ({
    setOption,
    resize: vi.fn(),
    dispose: vi.fn(),
    on: vi.fn(),
    off: vi.fn()
  }))
}))

/**
 * 造一行比较对象。
 */
function row(containerId: string, value: number | null): UsageComparisonRow {
  return { containerId, containerName: `name-${containerId}`, value }
}

/**
 * 造一条趋势曲线。
 */
function series(containerId: string, points: [string, number | null][]): UsageTrendSeries {
  return {
    containerId,
    containerName: `name-${containerId}`,
    points: points.map(([timestamp, value]) => ({ timestamp, value }))
  }
}

/**
 * 挂载图表。
 */
async function mountChart(props: Record<string, unknown>) {
  const Chart = (await import('../src/components/business/ContainerUsageChart.vue')).default

  // 图表要读主题 store（暗色模式用另一套分类色）⇒ 必须有活跃的 pinia。
  const pinia = createPinia()
  setActivePinia(pinia)

  const wrapper = mount(Chart as never, {
    global: { plugins: [pinia, i18n, ElementPlus] },
    props: {
      mode: 'current',
      metric: 'cpu',
      rows: [],
      series: [],
      contextKey: 'local',
      ...props
    }
  })

  await flushPromises()

  return wrapper
}

beforeEach(() => {
  setOption.mockClear()
})

describe('容器占用图表 — 动画参数', () => {
  it('动画是开着的（改造前是 animation: false）', async () => {
    await mountChart({ rows: [row('a', 1), row('b', 2)] })

    const option = setOption.mock.calls[0][0]

    expect(option.animation).toBe(true)
    expect(option.animationDurationUpdate).toBe(600)
    expect(option.animationEasingUpdate).toBe('cubicOut')
  })

  it('系统要求减少动效时，动画关掉（数字也直接跳变）', async () => {
    const original = window.matchMedia
    window.matchMedia = ((query: string) => ({
      matches: query.includes('prefers-reduced-motion'),
      media: query,
      onchange: null,
      addListener: vi.fn(),
      removeListener: vi.fn(),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
      dispatchEvent: vi.fn()
    })) as unknown as typeof window.matchMedia

    try {
      await mountChart({ rows: [row('a', 1)] })

      expect(setOption.mock.calls[0][0].animation).toBe(false)
    } finally {
      window.matchMedia = original
    }
  })
})

describe('容器占用图表 — 刷新时合并还是重建', () => {
  it('首次渲染是重建（没有旧图可合并）', async () => {
    await mountChart({ rows: [row('a', 1)] })

    expect(setOption.mock.calls[0][1].notMerge).toBe(true)
  })

  it('容器集合不变、只是值变了 ⇒ 合并更新（这样才有插值）', async () => {
    const wrapper = await mountChart({ rows: [row('a', 1), row('b', 2)] })

    await wrapper.setProps({ rows: [row('a', 5), row('b', 2)] })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1][1]

    expect(last.notMerge).toBe(false)
  })

  it('容器集合变了 ⇒ 整体重建（否则旧 series 会留在图上）', async () => {
    const wrapper = await mountChart({ rows: [row('a', 1), row('b', 2)] })

    await wrapper.setProps({ rows: [row('a', 1)] })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1][1]

    expect(last.notMerge).toBe(true)
  })

  it('换模式 ⇒ 整体重建（两张图的轴类型不一样）', async () => {
    const wrapper = await mountChart({
      mode: 'current',
      rows: [row('a', 1)],
      series: [series('a', [['2026-12-10T00:00:00Z', 1]])]
    })

    await wrapper.setProps({ mode: 'trend' })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1][1]

    expect(last.notMerge).toBe(true)
  })
})

describe('容器占用图表 — series 的稳定 id', () => {
  it('条形图有固定 id（否则每次都是新模型 ⇒ 没有动画）', async () => {
    await mountChart({ rows: [row('a', 1)] })

    expect(setOption.mock.calls[0][0].series[0].id).toBe('usage-bars')
  })

  it('趋势图每条曲线的 id 是容器 ID', async () => {
    await mountChart({
      mode: 'trend',
      metric: 'cpu',
      series: [series('abc', [['2026-12-10T00:00:00Z', 1]]), series('def', [['2026-12-10T00:00:00Z', 2]])]
    })

    const ids = setOption.mock.calls[0][0].series.map((item: { id: string }) => item.id)

    expect(ids).toEqual(['usage-abc', 'usage-def'])
  })
})

describe('容器占用图表 — 坐标轴按单位格式化', () => {
  it('内存轴给的是 MiB，不是原始字节数', async () => {
    await mountChart({
      metric: 'memory',
      rows: [row('a', 268435456)]
    })

    const formatter = setOption.mock.calls[0][0].xAxis.axisLabel.formatter

    expect(formatter(50000000)).toBe('47.7 MiB')
    expect(formatter(268435456)).toBe('256.0 MiB')
  })

  it('网络轴给的是速率', async () => {
    await mountChart({
      metric: 'networkRx',
      rows: [row('a', 1024)]
    })

    const formatter = setOption.mock.calls[0][0].xAxis.axisLabel.formatter

    expect(formatter(2048)).toBe('2.0 KiB/s')
  })

  it('CPU 轴取整（刻度是尺子，不是一位小数）', async () => {
    await mountChart({ metric: 'cpu', rows: [row('a', 37.5)] })

    const formatter = setOption.mock.calls[0][0].xAxis.axisLabel.formatter

    expect(formatter(23.4)).toBe('23%')
  })
})

/**
 * 容器占用图表的 **tooltip 配色**（0.19.0 修）。
 *
 * ## 缺陷是什么
 * ECharts 内置的 tooltip 样式是**硬编码的白底深字**
 * （`backgroundColor: '#fff'` / `textStyle.color: '#333'`），
 * 它**不读 CSS 变量** ⇒ 暗色模式下鼠标一移到图上就弹出一块纯白气泡，
 * 深色界面里格外刺眼。
 * <br/>
 * ⚠️ 这是**静默**的：图照样画、tooltip 照样出，只是颜色不对——
 * 不盯着 tooltip 的样式断言就永远发现不了。
 */
describe('容器占用图表 — tooltip 的主题化', () => {
  it('条形图的 tooltip 带主题化样式（不是 ECharts 的白底默认值）', async () => {
    await mountChart({ rows: [row('a', 1)] })

    const tooltip = setOption.mock.calls[0][0].tooltip

    expect(tooltip.backgroundColor).toBeTruthy()
    expect(tooltip.backgroundColor).not.toBe('#fff')
    expect(tooltip.textStyle.color).toBeTruthy()
    expect(tooltip.textStyle.color).not.toBe('#333')
  })

  it('趋势图的 tooltip 同样主题化', async () => {
    await mountChart({
      mode: 'trend',
      series: [series('a', [['2026-12-10T00:00:00Z', 1]])]
    })

    const tooltip = setOption.mock.calls[0][0].tooltip

    expect(tooltip.backgroundColor).toBeTruthy()
    expect(tooltip.backgroundColor).not.toBe('#fff')
    expect(tooltip.textStyle.color).toBeTruthy()
  })

  it('tooltip 的底色与 el-tooltip 用同一套令牌（两套浮层不能是两种颜色）', async () => {
    await mountChart({ rows: [row('a', 1)] })

    const tooltip = setOption.mock.calls[0][0].tooltip

    // ⚠️ jsdom 里没有主题令牌（`:root` 上的 `--surface-elevated` 不存在），
    // 因此这里拿到的是**回退值**。能验的是「颜色是显式给的、且是合法颜色」；
    // 「回退值是否随主题变化」由 `chart-theme.spec.ts` 直接单测 `cssColor`。
    expect(tooltip.backgroundColor).toMatch(/^(#|rgb\()/)
    expect(tooltip.borderColor).toMatch(/^(#|rgb\()/)
    expect(tooltip.textStyle.color).toMatch(/^(#|rgb\()/)
  })
})

/**
 * 趋势图**必须连成线**（0.19.0 修）。
 *
 * ## 缺陷是什么
 * 改造前每条曲线被对齐到「**所有曲线的时刻并集**」，并集里没有的位置补 `null`。
 * 而每个容器是**各自独立采样**的（时刻带毫秒、互相错开几十毫秒），
 * 13 个容器 × 60 个点 ⇒ 并集 780 个时刻，每条曲线只在**自己的 60 个**时刻上有值
 * ⇒ 相邻两个真实点之间夹着 **12 个 null**。
 * `connectNulls: false` ⇒ 每一段都被打断 ⇒ **整张图只剩一堆孤立的点**
 * （症状：「趋势图不是折线图吗？怎么只有点？」）。
 *
 * ## 为什么这条守卫盯的是「点数」而不是「画出来有没有线」
 * jsdom 没有 canvas，断言不了像素。但「线连不连得上」完全由**喂进去的数据**
 * 决定：只要一条曲线的 data 里**相邻两点之间没有 null**，线就必然连上。
 */
describe('容器占用图表 — 趋势图必须连成线', () => {
  /**
   * 两条时刻**互不相同**的曲线（真实情况：各容器独立采样，时刻错开几十毫秒）。
   */
  function staggeredSeries() {
    return [
      series('a', [
        ['2026-12-10T00:00:00.100Z', 1],
        ['2026-12-10T00:00:01.100Z', 2],
        ['2026-12-10T00:00:02.100Z', 3]
      ]),
      series('b', [
        ['2026-12-10T00:00:00.900Z', 4],
        ['2026-12-10T00:00:01.900Z', 5],
        ['2026-12-10T00:00:02.900Z', 6]
      ])
    ]
  }

  it('时刻先对齐到秒：两条错开 800ms 的曲线落在同一批时刻上，线才连得上', async () => {
    await mountChart({ mode: 'trend', series: staggeredSeries() })

    const option = setOption.mock.calls[0][0]

    expect(option.series).toHaveLength(2)

    // ⚠️ **并集大小是关键**：改造前并集是「所有精确时刻」，两条曲线错开 800ms
    // ⇒ 并集 6 个时刻、每条只在 3 个上有值 ⇒ 相邻真实点之间夹着 null ⇒ 线全断。
    // 对齐到秒后并集回到 3 个 ⇒ 每条曲线每个时刻都有值 ⇒ 线连得上。
    const first = option.series[0].data as unknown[][]
    const second = option.series[1].data as unknown[][]

    expect(first).toHaveLength(3)
    expect(second).toHaveLength(3)

    for (const item of option.series) {
      // 任何 null 都会把线打断 ⇒ 真实数据下整条曲线不该有 null。
      expect(item.data.every((point: unknown[]) => point[1] !== null)).toBe(true)
    }

    // 两条曲线共用同一批时刻（否则 axis tooltip 没法在同一时刻列出全部曲线）。
    expect(first.map((p) => p[0])).toEqual(second.map((p) => p[0]))
    // 时刻都是整秒。
    expect(first.every((p) => (p[0] as number) % 1000 === 0)).toBe(true)
  })

  it('真正缺样的那一秒补 null（该断的地方仍然断）', async () => {
    await mountChart({
      mode: 'trend',
      series: [
        series('a', [
          ['2026-12-10T00:00:00.100Z', 1],
          ['2026-12-10T00:00:02.100Z', 3]
        ]),
        series('b', [
          ['2026-12-10T00:00:00.900Z', 4],
          ['2026-12-10T00:00:01.900Z', 5],
          ['2026-12-10T00:00:02.900Z', 6]
        ])
      ]
    })

    const option = setOption.mock.calls[0][0]
    const a = option.series[0].data as unknown[][]

    // a 缺第 1 秒（00:00:01）⇒ 那一格必须是 null，而不是被连过去。
    expect(a).toHaveLength(3)
    expect(a[1][1]).toBeNull()
  })

  it('完全没有采样点的容器：整条曲线都是 null（不画线），而不是被补成 0', async () => {
    await mountChart({
      mode: 'trend',
      series: [
        series('a', [['2026-12-10T00:00:00Z', 1]]),
        { containerId: 'b', containerName: 'name-b', points: [] }
      ]
    })

    const option = setOption.mock.calls[0][0]
    const empty = option.series.find((item: { id: string }) => item.id === 'usage-b')

    expect(empty).toBeDefined()
    // ⚠️ 「没采到」不是「采到 0」：补 0 会画出一条贴着 0 的假曲线。
    expect(empty.data.length).toBeGreaterThan(0)
    expect(empty.data.every((point: unknown[]) => point[1] === null)).toBe(true)
  })
})

/**
 * 条形图的纵向滚动（0.19.0）。
 *
 * 当前模式现在画**全部**容器，而卡片高度固定 ⇒ 必须能滚，
 * 否则第 11 个之后就永远看不见。
 */
describe('容器占用图表 — 条形图可纵向滚动', () => {
  it('配了 dataZoom（滚轮 + 滑块），作用在类目轴上', async () => {
    await mountChart({ rows: [row('a', 1), row('b', 2)] })

    const option = setOption.mock.calls[0][0]

    expect(Array.isArray(option.dataZoom)).toBe(true)
    expect(option.dataZoom.length).toBeGreaterThan(0)

    const types = option.dataZoom.map((item: { type: string }) => item.type)
    expect(types).toContain('inside')
    expect(types).toContain('slider')

    for (const item of option.dataZoom) {
      // ⚠️ 必须作用在 **y 轴**（纵向）：条形图是横向条、容器名在 y 轴上。
      expect(item.yAxisIndex).toBe(0)
    }
  })
})

/**
 * 图表种类变化必须整体重建（0.19.0 修）。
 *
 * ## 缺陷是什么
 * 条形的 series id 是 `usage-bars`，折线是 `usage-<容器ID>` ⇒ **互不相干**。
 * 合并更新时 ECharts 按 id 映射旧模型，而 `replaceMerge` 里**刻意没有 `series`**
 * （带上它就没有插值动画了）⇒ 旧模型里那个 id 的 series **不会消失**
 * ⇒ 切到趋势后条形图还留在图上（症状：「选了趋势，CPU 和内存还是当前模式」）。
 */
describe('容器占用图表 — 种类变化必须重建', () => {
  it('条形 → 折线：整体重建（notMerge）', async () => {
    const wrapper = await mountChart({ rows: [row('a', 1), row('b', 2)] })

    await wrapper.setProps({
      mode: 'trend',
      rows: [],
      series: [series('a', [['2026-12-10T00:00:00Z', 1]])]
    })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1]

    expect(last[0].series[0].type).toBe('line')
    expect(last[1].notMerge).toBe(true)
  })

  it('折线 → 条形：同样整体重建', async () => {
    const wrapper = await mountChart({
      mode: 'trend',
      series: [series('a', [['2026-12-10T00:00:00Z', 1]])]
    })

    await wrapper.setProps({ mode: 'current', series: [], rows: [row('a', 1)] })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1]

    expect(last[0].series[0].type).toBe('bar')
    expect(last[1].notMerge).toBe(true)
  })

  it('同一种类下只是值变了 ⇒ 仍然合并（否则就没有插值动画）', async () => {
    const wrapper = await mountChart({ rows: [row('a', 1), row('b', 2)] })

    await wrapper.setProps({ rows: [row('a', 5), row('b', 2)] })
    await wrapper.vm.$nextTick()

    const last = setOption.mock.calls[setOption.mock.calls.length - 1]

    expect(last[1].notMerge).toBe(false)
  })
})

/**
 * tooltip 必须挂到 `<body>`（0.19.0 修）。
 *
 * ## 缺陷是什么
 * ECharts 的 tooltip 默认挂在**图表容器里**，而图表卡是
 * `app-card … overflow-hidden` ⇒ 趋势图 `trigger: 'axis'` 会把**全部曲线**
 * 逐条列出，高度远超卡片 ⇒ **上半截被直接裁掉**（症状：「悬浮框被限制在里面了」）。
 */
describe('容器占用图表 — tooltip 不被卡片裁剪', () => {
  it('条形图与趋势图的 tooltip 都挂到 body', async () => {
    await mountChart({ rows: [row('a', 1)] })
    expect(setOption.mock.calls[0][0].tooltip.appendTo).toBe('body')

    setOption.mockClear()
    await mountChart({ mode: 'trend', series: [series('a', [['2026-12-10T00:00:00Z', 1]])] })
    expect(setOption.mock.calls[0][0].tooltip.appendTo).toBe('body')
  })
})
