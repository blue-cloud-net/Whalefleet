import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { mount } from '@vue/test-utils'
import { createSSRApp, h } from 'vue'
import { renderToString } from '@vue/server-renderer'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import ImageUpdateIndicator from '../src/components/business/ImageUpdateIndicator.vue'
import ImageUpdateDrawer from '../src/components/business/ImageUpdateDrawer.vue'
import {
  describeImageUpdateState,
  imageUpdateReasonKey,
  shortDigest,
  summarizeImageUpdates
} from '../src/utils/image-update'
import type { ContainerImageUpdateResult, ContainerImageUpdateState } from '../src/types/api'
import { formatDate, formatDateTime, formatTime } from '../src/utils/datetime'

/**
 * 镜像更新标记（0.15.0）。
 *
 * ## 为什么单独守它
 * 这一列（现在是镜像名前的那个小图标）是**唯一**告诉用户「该更新了」的地方，
 * 而它曾经把三件毫不相干的事塞进同一个词里（见 `ImageUpdateService` 的注释）：
 * 摘要固定的镜像、私有仓库没登录、仓库临时不可达——
 * 全都显示成「检查失败」。于是列表上出现一片红色，用户从此不再相信它。
 *
 * 所以这里守的是**五档各有各的样子，且「查不到」必须与「失败」分开**。
 */

/** 造一条检查结论。 */
function result(
  state: ContainerImageUpdateState,
  overrides: Partial<ContainerImageUpdateResult> = {}
): ContainerImageUpdateResult {
  return {
    containerId: 'a1b2c3d4e5f6',
    state,
    imageReference: 'nginx:1.27-alpine',
    localDigest: 'sha256:1111111111111111111111111111111111111111111111111111111111111111',
    remoteDigest: 'sha256:2222222222222222222222222222222222222222222222222222222222222222',
    reason: null,
    checkedAt: '2026-10-12T08:12:33Z',
    containerName: 'shop-api-1',
    publishedAt: null,
    ...overrides
  }
}

/**
 * 把提示内容渲染成文本。
 *
 * 提示在 ElTooltip 的 `content` 插槽里，不悬浮时不会渲染到 DOM，
 * 所以只能把插槽函数返回的虚拟节点单独渲染一遍。
 */
async function tooltipText(wrapper: ReturnType<typeof mount>): Promise<string> {
  const tooltip = wrapper.findComponent({ name: 'ElTooltip' })
  const nodes = tooltip.vm.$slots.content?.({} as never) ?? []
  const app = createSSRApp({ render: () => h('div', nodes) })

  return await renderToString(app)
}

describe('镜像更新标记', () => {
  let warnings: string[] = []
  let warnSpy: ReturnType<typeof vi.spyOn>

  beforeEach(() => {
    warnings = []
    warnSpy = vi.spyOn(console, 'warn').mockImplementation((...args) => {
      warnings.push(args.map(String).join(' '))
    })
  })

  afterEach(() => {
    warnSpy.mockRestore()
  })

  it('五档各有各的图标与色调', () => {
    expect(describeImageUpdateState('current').icon).toBe('i-carbon-checkmark-outline')
    expect(describeImageUpdateState('current').tone).toBe('ok')
    expect(describeImageUpdateState('available').icon).toBe('i-carbon-warning-alt')
    expect(describeImageUpdateState('available').tone).toBe('warn')
    expect(describeImageUpdateState('undeterminable').tone).toBe('idle')
    expect(describeImageUpdateState('failed').tone).toBe('down')
    expect(describeImageUpdateState('unchecked').tone).toBe('idle')
  })

  it('「查不到」与「失败」是两档，且只有「有更新」是可处置的', () => {
    expect(describeImageUpdateState('undeterminable').actionable).toBe(false)
    expect(describeImageUpdateState('failed').actionable).toBe(false)
    expect(describeImageUpdateState('available').actionable).toBe(true)
    // 查不到与失败都必须带原因——它们的处置方式完全不同。
    expect(describeImageUpdateState('undeterminable').withReason).toBe(true)
    expect(describeImageUpdateState('failed').withReason).toBe(true)
    expect(describeImageUpdateState('current').withReason).toBe(false)
  })

  it('未知状态兜底成「未检查」，不能崩', () => {
    const descriptor = describeImageUpdateState('nope' as ContainerImageUpdateState)
    expect(descriptor.tone).toBe('idle')
    expect(descriptor.actionable).toBe(false)
  })

  it('每个原因都有一条 i18n 词条', () => {
    const reasons = [
      'none',
      'digest-pinned',
      'no-repo-digest',
      'no-image-reference',
      'registry-not-found',
      'registry-unauthorized',
      'registry-rate-limited',
      'registry-unreachable',
      'probe-failed'
    ] as const

    for (const reason of reasons) {
      const key = imageUpdateReasonKey(reason)
      expect(key.startsWith('container.imageUpdate.reason.')).toBe(true)
      // 词条必须真的存在：拼出来的 key 不存在时 vue-i18n 只告警不报错。
      expect(i18n.global.t(key)).not.toBe(key)
    }
  })

  it('摘要短形态保留 sha256 前缀', () => {
    expect(shortDigest('sha256:0123456789abcdef0123456789abcdef')).toBe('sha256:0123456789ab')
    expect(shortDigest(null)).toBe('')
  })

  it('计数按五档分开', () => {
    const summary = summarizeImageUpdates([
      result('available'),
      result('available'),
      result('current'),
      result('undeterminable'),
      result('failed')
    ])

    expect(summary.total).toBe(5)
    expect(summary.available).toBe(2)
    expect(summary.current).toBe(1)
    expect(summary.undeterminable).toBe(1)
    expect(summary.failed).toBe(1)
    expect(summary.unchecked).toBe(0)
  })

  it('组件渲染出对应图标', () => {
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'available' },
      global: { plugins: [ElementPlus, i18n] }
    })

    // 图标是 UnoCSS 的图标类（mask 渲染），不是 <svg>。
    expect(wrapper.find('.i-carbon-warning-alt').exists()).toBe(true)
    expect(wrapper.find('.text-status-warn').exists()).toBe(true)

    wrapper.unmount()
  })

  it('悬浮说明写清了「这是什么」', async () => {
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'available' },
      global: { plugins: [ElementPlus, i18n] }
    })

    // 提示内容在 ElTooltip 的 content 插槽里（不悬浮时不渲染），
    // 所以直接调用插槽函数把它渲染出来看。
    expect(wrapper.findComponent({ name: 'ElTooltip' }).exists()).toBe(true)
    const text = await tooltipText(wrapper)

    expect(text).toContain(i18n.global.t('container.imageUpdate.available'))
    expect(text).toContain(i18n.global.t('container.imageUpdate.hint.available'))

    wrapper.unmount()
  })

  it('「查不到」时说明里带原因', async () => {
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'undeterminable', reason: 'registry-unauthorized' },
      global: { plugins: [ElementPlus, i18n] }
    })

    const text = await tooltipText(wrapper)

    expect(text).toContain(i18n.global.t('container.imageUpdate.hint.undeterminable', {
      reason: i18n.global.t('container.imageUpdate.reason.registryUnauthorized')
    }))
    expect(warnings).toEqual([])

    wrapper.unmount()
  })

  it('show-label 时额外渲染一个文字徽标', () => {
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'current', showLabel: true },
      global: { plugins: [ElementPlus, i18n] }
    })

    expect(wrapper.text()).toContain(i18n.global.t('container.imageUpdate.current'))

    wrapper.unmount()
  })

  it('悬浮说明里带发布时间', async () => {
    const publishedAt = '2026-10-12T08:12:33Z'
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'available', publishedAt },
      global: { plugins: [ElementPlus, i18n] }
    })

    const text = await tooltipText(wrapper)

    expect(text).toContain(i18n.global.t('container.imageUpdate.publishedAt', {
      time: formatDateTime(publishedAt)
    }))
    expect(warnings).toEqual([])

    wrapper.unmount()
  })

  it('没有发布时间时就不显示那一行', async () => {
    const wrapper = mount(ImageUpdateIndicator, {
      props: { state: 'available', publishedAt: null },
      global: { plugins: [ElementPlus, i18n] }
    })

    const text = await tooltipText(wrapper)

    // ⚠️ 不能显示成「发布时间：—」：那像是在说这个版本没有发布时间。
    expect(text).not.toContain(i18n.global.t('container.imageUpdate.publishedAt', {
      time: '—'
    }))

    wrapper.unmount()
  })
})

/**
 * 镜像更新中心（0.16.0）：发布时间这一列。
 *
 * ## 为什么守它
 * 「可更新」只回答「有没有新版」，不回答「这个新版是什么时候的」。
 * 用户点进去多半是为了这句「多新」——没有发布时间，
 * 他只能去仓库网页上自己查，那这个抽屉就只是把表格搬了个地方。
 */
describe('镜像更新中心的发布时间', () => {
  const publishedAt = '2026-10-12T08:12:33Z'

  /**
   * 挂载更新中心并读出表格文本。
   *
   * ⚠️ **要等两次 `nextTick`**：`el-drawer` 先渲染遮罩与骨架，
   * 下一轮才把内容挂上去。
   */
  async function readTable(published: string | null): Promise<string> {
    const wrapper = mount(ImageUpdateDrawer, {
      props: {
        modelValue: true,
        rows: [
          {
            id: 'a1b2c3d4e5f6',
            name: 'shop-api-1',
            image: 'nginx:1.27-alpine',
            result: result('available', { publishedAt: published })
          }
        ]
      },
      global: { plugins: [ElementPlus, i18n] }
    })

    await wrapper.vm.$nextTick()
    await wrapper.vm.$nextTick()

    const text = wrapper.text()

    wrapper.unmount()

    return text
  }

  it('有一列「发布时间」，且写的是那个时刻', async () => {
    const text = await readTable(publishedAt)

    expect(text).toContain(i18n.global.t('container.imageUpdate.colPublishedAt'))
    expect(text).toContain(formatDate(publishedAt))
    expect(text).toContain(formatTime(publishedAt))
  })

  it('查不到发布时间时不写「未知」', async () => {
    const text = await readTable(null)

    expect(text).toContain(i18n.global.t('container.imageUpdate.colPublishedAt'))
    // 只有占位符，没有「未知」这种说法。
    expect(text).not.toContain('未知')
  })
})
