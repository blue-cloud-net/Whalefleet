import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import { getContainerUsage } from '../src/api/container'
import { useContainerUsageStore } from '../src/stores/container-usage'
import type { ContainerUsageResult } from '../src/types/api'

/**
 * 容器占用面板的**交互**测试（0.19.0 容器使用状态页增强）。
 *
 * ## 为什么要有这组用例
 * 纯函数测试只能证明「算得对」，证明不了「点下去有反应」。
 * 而这一页的三个核心交互——按列排序、切表格／图表视图、筛选与勾选——
 * 失败形态都是**静默的**：点表头没反应、切了视图还是表格、勾了选区不生效，
 * 页面不报错、测试也可能全绿（因为没有任何断言覆盖「点了之后」）。
 *
 * 这里断言的是**用户能看见的结果**：箭头变了、行序变了、视图换了、请求带了筛选条件。
 */

vi.mock('../src/api/container', () => ({
  getContainerUsage: vi.fn()
}))

/**
 * ⚠️ **必须桩掉 ECharts**：jsdom 没有 canvas，
 * 真实渲染会在 zrender 的 `Layer.initContext` 里抛
 * `Cannot set properties of null (setting 'dpr')`，而且是**未处理的 Promise 拒绝**
 * ——它不会让被测断言失败，却会让整个测试文件被判为「有错误」。
 * <br/>
 * 这里要验的是**接线**（视图切了没有、工具条出没出），不是 canvas 画得对不对。
 */
vi.mock('echarts/core', () => ({
  use: vi.fn(),
  init: vi.fn(() => ({
    setOption: vi.fn(),
    resize: vi.fn(),
    dispose: vi.fn(),
    on: vi.fn(),
    off: vi.fn()
  }))
}))

const mockedUsage = vi.mocked(getContainerUsage)

/**
 * 造一份占用快照：CPU 30 / 10 / 未采到。
 */
function snapshot(): ContainerUsageResult {
  const base = {
    containerId: 'alpha',
    containerName: 'alpha',
    image: 'nginx:latest',
    state: 'running',
    memoryUsage: 100,
    memoryLimit: 1000,
    networkRxBytesPerSecond: 1,
    networkTxBytesPerSecond: 1,
    diskReadBytesPerSecond: 1,
    diskWriteBytesPerSecond: 1,
    sampleTimestamp: '2026-12-10T00:00:00Z'
  }

  return {
    containers: [
      { ...base, cpuPercent: 30 },
      { ...base, containerId: 'beta', containerName: 'beta', cpuPercent: 10 },
      {
        ...base,
        containerId: 'gamma',
        containerName: 'gamma',
        cpuPercent: null,
        memoryUsage: null,
        memoryLimit: null,
        networkRxBytesPerSecond: null,
        networkTxBytesPerSecond: null,
        diskReadBytesPerSecond: null,
        diskWriteBytesPerSecond: null,
        sampleTimestamp: null
      }
    ],
    sampledCount: 3,
    runningCount: 3,
    matchedRunningCount: 3,
    truncated: false,
    historyTruncated: false,
    history: []
  }
}

/**
 * 挂载面板并等首屏数据到位。
 */
async function mountPanel(): Promise<VueWrapper> {
  const pinia = createPinia()
  setActivePinia(pinia)

  const Panel = (await import('../src/components/business/ContainerUsagePanel.vue')).default

  const wrapper = mount(Panel as never, {
    global: { plugins: [pinia, i18n, ElementPlus] },
    props: { hostId: 'prod-01' }
  })

  await flushPromises()
  await wrapper.vm.$nextTick()

  return wrapper
}

/**
 * 表里的容器名顺序。
 */
function rowNames(wrapper: VueWrapper): string[] {
  return wrapper.findAll('.el-table__body-wrapper tbody tr').map((row) => {
    const text = row.text()

    for (const name of ['alpha', 'beta', 'gamma']) {
      if (text.includes(name)) return name
    }

    return text.slice(0, 12)
  })
}

/**
 * 找到某个表头的按钮。
 */
function headerButton(wrapper: VueWrapper, label: string): ReturnType<VueWrapper['findAll']> {
  return wrapper.findAll('button').find((button) => button.text().trim().startsWith(label))!
}

beforeEach(() => {
  vi.clearAllMocks()
  mockedUsage.mockResolvedValue(snapshot())
})

afterEach(() => {
  useContainerUsageStore().stop()
})

describe('容器占用面板 — 表头排序（M21）', () => {
  it('默认按 CPU 降序，缺值的排在最后', async () => {
    const wrapper = await mountPanel()

    expect(rowNames(wrapper)).toEqual(['alpha', 'beta', 'gamma'])
    wrapper.unmount()
  })

  it('点击表头在升序 → 降序 → 默认之间循环，箭头与实际顺序一致', async () => {
    const wrapper = await mountPanel()

    const button = headerButton(wrapper, 'CPU %')
    expect(button.text()).toContain('⇅', '默认态的箭头要与「CPU 降序」这个默认排序对得上')

    await button.trigger('click')
    await wrapper.vm.$nextTick()
    expect(button.text()).toContain('↑')
    expect(rowNames(wrapper)).toEqual(['beta', 'alpha', 'gamma'], '升序时缺值的仍在最后')

    await button.trigger('click')
    await wrapper.vm.$nextTick()
    expect(button.text()).toContain('↓')
    expect(rowNames(wrapper)).toEqual(['alpha', 'beta', 'gamma'])

    await button.trigger('click')
    await wrapper.vm.$nextTick()
    expect(button.text()).toContain('⇅', '第三态回到默认')
    expect(rowNames(wrapper)).toEqual(['alpha', 'beta', 'gamma'])

    wrapper.unmount()
  })

  it('换一列排序时从升序开始', async () => {
    const wrapper = await mountPanel()

    const memory = headerButton(wrapper, '内存')
    await memory.trigger('click')
    await wrapper.vm.$nextTick()

    expect(memory.text()).toContain('↑')
    expect(rowNames(wrapper)).toEqual(['alpha', 'beta', 'gamma'], '内存值相同时按容器名稳定排序')

    wrapper.unmount()
  })
})

describe('容器占用面板 — 表格与图表视图（M22）', () => {
  it('默认是表格视图，图表视图可切换', async () => {
    const wrapper = await mountPanel()

    expect(wrapper.find('.el-table').exists()).toBe(true)
    expect(wrapper.text()).not.toContain('短时趋势')

    await wrapper.find('button[aria-label="图表视图"]').trigger('click')
    await flushPromises()
    await wrapper.vm.$nextTick()

    expect(wrapper.find('.el-table').exists()).toBe(false, '切到图表视图后表格不再渲染')
    expect(wrapper.text()).toContain('趋势', '图表视图内可切「当前／趋势」')
    expect(wrapper.text()).toContain('当前', '图表视图内可切「当前／趋势」')
    expect(wrapper.text()).toContain('选择要比较的容器', '图表视图内提供容器多选入口')

    await wrapper.find('button[aria-label="表格视图"]').trigger('click')
    await flushPromises()
    await wrapper.vm.$nextTick()
    expect(wrapper.find('.el-table').exists()).toBe(true)

    wrapper.unmount()
  })
})

describe('容器占用面板 — 图表视图的间距（M24）', () => {
  it('图表视图自带内边距：切换按钮与子卡片都不贴着外层卡片边框', async () => {
    const wrapper = await mountPanel()

    await wrapper.find('button[aria-label="图表视图"]').trigger('click')
    await flushPromises()
    await wrapper.vm.$nextTick()

    const root = wrapper.find('.wf-usage-chart-view')
    expect(root.exists(), '图表视图的根容器应当可定位').toBe(true)

    const classes = root.classes()

    // 左右：与卡片头同档（px-4 sm:px-5）。
    // ⚠️ 少了它，里面的 6 张**带边框的子卡片**会直接贴住外层卡片的边框，
    // 两道边框挨在一起看着像「边框画粗了」；切换按钮也会顶到外框。
    expect(classes).toContain('px-4')
    expect(classes).toContain('sm:px-5')

    // 上下：与卡片头分隔线、末行图表各留 16px。
    // ⚠️ 少了上边距，「当前／趋势」会贴在分隔线上（实测只差 2px）。
    expect(classes).toContain('pt-4')
    expect(classes).toContain('pb-4')

    wrapper.unmount()
  })

  it('提示文字与卡片头同档内边距；没有提示时不渲染提示容器', async () => {
    const wrapper = await mountPanel()

    expect(
      wrapper.find('.wf-usage-notes').exists(),
      '采样率 100%、未暂停时没有提示，不该留一个空容器（否则上面凭空多一段空白）'
    ).toBe(false)

    useContainerUsageStore().setRefreshSetting(null)
    await flushPromises()
    await wrapper.vm.$nextTick()

    const notes = wrapper.find('.wf-usage-notes')
    expect(notes.exists(), '暂停时要补一句说明').toBe(true)
    expect(notes.classes()).toContain('px-4')
    expect(notes.classes()).toContain('sm:px-5')

    wrapper.unmount()
  })
})

describe('容器占用面板 — 筛选与勾选（M23）', () => {
  it('关键字输入后按回车立即带上筛选条件发请求', async () => {
    const wrapper = await mountPanel()

    const input = wrapper.find('input[placeholder="容器名 / 镜像 / ID"]')
    await input.setValue('alpha')
    await input.trigger('keyup.enter')
    await flushPromises()

    expect(mockedUsage).toHaveBeenLastCalledWith(
      'prod-01',
      { search: 'alpha' },
      expect.anything()
    )

    wrapper.unmount()
  })

  it('勾选行后选区更新，表格与图表共用同一份', async () => {
    const wrapper = await mountPanel()
    const store = useContainerUsageStore()

    const row = wrapper.findAll('.el-table__body-wrapper tbody tr')[0]
    const input = row.find('input.el-checkbox__original')
    ;(input.element as HTMLInputElement).checked = true
    await input.trigger('change')
    await flushPromises()

    expect(store.selectedIds).toContain('alpha')
    expect(wrapper.text()).toContain('已选 1 项')

    // 切到图表视图后，选区还在（共享同一份）
    await wrapper.find('button[aria-label="图表视图"]').trigger('click')
    await flushPromises()
    await wrapper.vm.$nextTick()

    expect(useContainerUsageStore().selectedIds).toContain('alpha')

    wrapper.unmount()
  })
})
