import { describe, expect, it, beforeEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import {
  CHART_CATEGORY_DARK,
  CHART_CATEGORY_LIGHT,
  chartCategoryColor,
  chartCategorySlot,
  chartLineStyle,
  resetChartPalette
} from '../src/utils/chart-palette'
import { usageMetricText, usagePeakValue } from '../src/utils/container-usage'

/**
 * 容器占用页**重设计**的纯计算与组件渲染测试（0.19.0）。
 *
 * ## 为什么要有这组用例
 * 这一轮改的是「呈现层」，而呈现层的失败形态全是**静默的**：
 * - 配色重复 ⇒ 两条容器同色，用户对不上人（不报错、测试也可能全绿）；
 * - 峰值写成求和 ⇒ 界面上出现一个没人能解释的数字（不报错）；
 * - 「刷新频率」标签又变回竖排 ⇒ 只有一个肉眼能发现的问题。
 * <br/>
 * ⇒ 这里把「颜色不重复」「峰值是最大值」「标签不作为正文出现」
 * 这三件事写成断言，让它们以后不会悄悄退化。
 */

const units = { b: 'B', kib: 'KiB', mib: 'MiB', gib: 'GiB' }

/**
 * 造一行比较对象。
 */
function row(containerId: string, value: number | null) {
  return { containerId, containerName: `name-${containerId}`, value }
}

beforeEach(() => {
  resetChartPalette()
})

describe('峰值是最大值，不是总和', () => {
  it('取最大的那一个', () => {
    expect(usagePeakValue([row('a', 10), row('b', 37.5), row('c', 2)])).toBe(37.5)
  })

  it('缺值不参与比较', () => {
    expect(usagePeakValue([row('a', null), row('b', 5)])).toBe(5)
  })

  it('一个可比较的值都没有时是 null（不是 0）', () => {
    expect(usagePeakValue([row('a', null), row('b', null)])).toBeNull()
    expect(usagePeakValue([])).toBeNull()
  })

  it('CPU% 可以超过 100，取最大值时不会被「归一」', () => {
    expect(usagePeakValue([row('a', 100), row('b', 250)])).toBe(250)
  })
})

describe('指标文本按单位换算', () => {
  it('CPU 是百分比', () => {
    expect(usageMetricText(37.5, 'cpu', units)).toBe('37.5%')
  })

  it('内存是字节量', () => {
    expect(usageMetricText(268435456, 'memory', units)).toBe('256.0 MiB')
  })

  it('网络与磁盘是速率', () => {
    expect(usageMetricText(1024, 'networkRx', units)).toBe('1.0 KiB/s')
    expect(usageMetricText(2048, 'diskWrite', units)).toBe('2.0 KiB/s')
  })

  it('缺值是「—」，不是 0', () => {
    expect(usageMetricText(null, 'cpu', units)).toBe('—')
    expect(usageMetricText(null, 'memory', units)).toBe('—')
  })
})

describe('分类色板', () => {
  it('明暗两套各 14 色', () => {
    expect(CHART_CATEGORY_LIGHT).toHaveLength(14)
    expect(CHART_CATEGORY_DARK).toHaveLength(14)
  })

  it('同一套里没有重复的颜色', () => {
    expect(new Set(CHART_CATEGORY_LIGHT).size).toBe(CHART_CATEGORY_LIGHT.length)
    expect(new Set(CHART_CATEGORY_DARK).size).toBe(CHART_CATEGORY_DARK.length)
  })

  it('13 个容器拿到 13 种不同的颜色（真实主机上就是 13 个）', () => {
    const colors = Array.from({ length: 13 }, (_, index) => chartCategoryColor(`c${index}`))

    expect(new Set(colors).size).toBe(13)
  })

  it('同一个容器永远拿到同一个颜色（换批次也不变）', () => {
    const first = chartCategoryColor('alpha')

    chartCategoryColor('beta')
    chartCategoryColor('gamma')

    expect(chartCategoryColor('alpha')).toBe(first)
    expect(chartCategorySlot('alpha')).toBe(chartCategorySlot('alpha'))
  })

  it('明暗两套是同一批色相但不同的色值', () => {
    expect(chartCategoryColor('alpha', false)).not.toBe(chartCategoryColor('alpha', true))
  })

  it('线型是第二通道：六个容器里至少有实线之外的类型', () => {
    const styles = new Set(
      Array.from({ length: 6 }, (_, index) => chartLineStyle(`c${index}`))
    )

    expect(styles.size).toBeGreaterThan(1)
  })

  it('重置后重新分配槽位', () => {
    chartCategoryColor('alpha')
    resetChartPalette()

    expect(chartCategorySlot('alpha')).toBe(0)
  })
})

describe('容器占用卡片', () => {
  /**
   * 挂载卡片。
   */
  async function mountCard(props: Record<string, unknown>) {
    const Card = (await import('../src/components/business/ContainerUsageCard.vue')).default

    const wrapper = mount(Card as never, {
      global: { plugins: [i18n, ElementPlus] },
      props
    })

    await flushPromises()

    return wrapper
  }

  it('峰值按指标格式化，缺值显示「—」', async () => {
    const wrapper = await mountCard({
      metric: 'cpu',
      label: 'CPU %',
      peak: 37.5,
      note: null,
      signature: 'a:1'
    })

    expect(wrapper.text()).toContain('37.5%')

    const memory = await mountCard({
      metric: 'memory',
      label: '内存',
      peak: 268435456,
      note: null,
      signature: 'a:1'
    })

    expect(memory.text()).toContain('256.0 MiB')

    const empty = await mountCard({
      metric: 'cpu',
      label: 'CPU %',
      peak: null,
      note: null,
      signature: 'a:1'
    })

    expect(empty.text()).toContain('—')
  })

  it('逐卡说明会显示', async () => {
    const wrapper = await mountCard({
      metric: 'cpu',
      label: 'CPU %',
      peak: 1,
      note: '前 10／共 37',
      signature: 'a:1'
    })

    expect(wrapper.text()).toContain('前 10／共 37')
  })

  it('内容指纹变了 ⇒ 卡片高亮脉冲', async () => {
    const wrapper = await mountCard({
      metric: 'cpu',
      label: 'CPU %',
      peak: 1,
      note: null,
      signature: 'a:1'
    })

    expect(wrapper.find('.wf-usage-card--changed').exists()).toBe(false)

    await wrapper.setProps({ signature: 'a:2' })
    await wrapper.vm.$nextTick()

    expect(wrapper.find('.wf-usage-card--changed').exists()).toBe(true)
  })

  it('内容没变 ⇒ 不脉冲（否则脉冲就是噪音）', async () => {
    const wrapper = await mountCard({
      metric: 'cpu',
      label: 'CPU %',
      peak: 1,
      note: null,
      signature: 'a:1'
    })

    await wrapper.setProps({ signature: 'a:1' })
    await wrapper.vm.$nextTick()

    expect(wrapper.find('.wf-usage-card--changed').exists()).toBe(false)
  })
})

describe('容器占用头部', () => {
  /**
   * 挂载头部。
   */
  async function mountHeader(props: Record<string, unknown> = {}) {
    const Header = (await import('../src/components/business/ContainerUsageHeader.vue')).default

    const wrapper = mount(Header as never, {
      global: { plugins: [i18n, ElementPlus] },
      props: {
        title: '容器占用',
        description: '只统计当前用户可见、正在运行的容器。',
        runningCount: 37,
        matchedCount: 37,
        sampledCount: 13,
        coverage: 35,
        lastUpdatedAt: '2026-12-11T02:01:44Z',
        paused: false,
        loading: false,
        selectedCount: 0,
        viewMode: 'table',
        keyword: '',
        labelKeyword: '',
        refreshSetting: 15,
        ...props
      }
    })

    await flushPromises()

    return wrapper
  }

  it('三个读数芯片都在，数字是真实口径', async () => {
    const wrapper = await mountHeader()

    expect(wrapper.text()).toContain('运行中')
    expect(wrapper.text()).toContain('已采样')
    expect(wrapper.text()).toContain('覆盖率')
    expect(wrapper.text()).toContain('37')
    expect(wrapper.text()).toContain('13')
    expect(wrapper.text()).toContain('35%')
  })

  it('覆盖率不足 100% 时是告警态', async () => {
    const wrapper = await mountHeader({ coverage: 35 })

    const chip = wrapper.findAll('.app-chip').find((item) => item.text().includes('覆盖率'))!

    expect(chip.classes().join(' ')).toContain('status-warn')
  })

  it('覆盖率 100% 时是正常态', async () => {
    const wrapper = await mountHeader({ coverage: 100, sampledCount: 37 })

    const chip = wrapper.findAll('.app-chip').find((item) => item.text().includes('覆盖率'))!

    expect(chip.classes().join(' ')).toContain('status-ok')
  })

  it('没有可比较对象时覆盖率显示「—」，不是 0%', async () => {
    const wrapper = await mountHeader({ coverage: null, matchedCount: 0, sampledCount: 0 })

    expect(wrapper.text()).toContain('—')
    expect(wrapper.text()).not.toContain('0%')
  })

  it('「刷新频率」不再作为正文出现（它原来被压成竖排单字）', async () => {
    const wrapper = await mountHeader()

    expect(wrapper.text()).not.toContain('刷新频率')
  })

  it('暂停时圆点不呼吸、文案变「已暂停」', async () => {
    const wrapper = await mountHeader({ paused: true })

    expect(wrapper.text()).toContain('已暂停')
    expect(wrapper.find('.wf-usage-dot--live').exists()).toBe(false)
  })

  it('自动刷新时有呼吸圆点', async () => {
    const wrapper = await mountHeader()

    expect(wrapper.find('.wf-usage-dot--live').exists()).toBe(true)
  })

  it('视图切换仍在头部（表格 / 图表）', async () => {
    const wrapper = await mountHeader()

    expect(wrapper.find('button[aria-label="表格视图"]').exists()).toBe(true)
    expect(wrapper.find('button[aria-label="图表视图"]').exists()).toBe(true)
  })
})
