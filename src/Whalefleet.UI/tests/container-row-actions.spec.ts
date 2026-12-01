import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import ContainerRowActions from '../src/components/business/ContainerRowActions.vue'
import type { ContainerSummary } from '../src/types/api'

/**
 * 容器列表的行内动作（0.16.0）。
 *
 * ## 为什么单独守它
 * 它是从 `ContainersView` 的 `row-actions` 插槽里**搬出来**的独立组件，
 * 而搬出来本身就是性能修复（见组件头部的注释）：
 * 插槽是带作用域的 → Vue 给它包一个 `patchFlag = BAIL` 的 Fragment →
 * 该子树的 `optimized` 变成 `false` → **带插槽子节点的组件一律重渲染**，
 * 于是虚拟列表窗口每动一次，那个下拉菜单都被整个重渲染一遍。
 *
 * 搬成独立组件后它没有插槽子节点，props 相同就能整格跳过。
 *
 * 所以这里守两件事：
 * ① **行为没变**（动作、文案、禁用规则、事件）；
 * ② **性能关键的那行属性没被改掉**——
 *    `el-dropdown` 的 `persistent` 默认是 `true`（与 `el-tooltip` 相反），
 *    菜单会**永远渲染**、关闭时只是被藏起来，于是每一行都常驻 9 个菜单项，
 *    每个活着的 popper 又会给滚动容器注册 floating-ui 的 autoUpdate：
 *    **每次滚动都重新定位一次** ⇒ 每帧几百次强制布局。
 *    这行属性被谁「顺手清理」掉，性能就退回去了，而且没有任何报错。
 */

/** 一个最小可用的容器列表项。 */
function container(overrides: Partial<ContainerSummary> = {}): ContainerSummary {
  return {
    id: 'a1b2c3d4e5f6',
    name: 'shop-api-1',
    image: 'nginx:1.27-alpine',
    imageId: 'sha256:aa',
    command: 'nginx',
    created: '2026-10-01T08:12:33Z',
    state: 'running',
    status: 'Up 3 hours',
    effectivePermissions: ['container.read', 'container.write'],
    ports: [{ privatePort: 80, publicPort: 8080, type: 'tcp', ip: '0.0.0.0' }],
    composeService: 'api',
    ...overrides
  }
}

describe('容器列表的行内动作', () => {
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

  async function mountActions(
    props: Record<string, unknown> = {}
  ): Promise<ReturnType<typeof mount>> {
    const wrapper = mount(ContainerRowActions, {
      props: { row: container(), ...props },
      global: { plugins: [ElementPlus, i18n] }
    })
    await wrapper.vm.$nextTick()
    return wrapper
  }

  it('平铺六个高频动作并留一个「更多」下拉', async () => {
    const wrapper = await mountActions()

    // 6 个平铺按钮 + 1 个下拉触发器
    expect(wrapper.findAll('button')).toHaveLength(7)
    wrapper.unmount()
  })

  it('下拉菜单不是 persistent（菜单常驻会让每次滚动都强制布局）', async () => {
    const wrapper = await mountActions()

    const dropdown = wrapper.findComponent({ name: 'ElDropdown' })
    expect(dropdown.exists()).toBe(true)
    // ⚠️ 这条断言是**性能护栏**：`persistent` 默认是 `true`，
    // 去掉它等于让每一行常驻 9 个菜单项 + 一个会跟着滚动重定位的 popper。
    expect(dropdown.props('persistent')).toBe(false)
    wrapper.unmount()
  })

  it('点平铺按钮发出对应的动作标识', async () => {
    const wrapper = await mountActions()

    await wrapper.findAll('button')[0].trigger('click')

    expect(wrapper.emitted('action')?.[0]?.[0]).toBe('detail')
    wrapper.unmount()
  })

  it('已暂停时主按钮是「继续」而不是「停止」', async () => {
    const wrapper = await mountActions({ row: container({ state: 'paused' }) })

    // 暂停中的进程收不到 SIGTERM，「停止」会先等满超时——界面看起来就像卡住了
    const labels = wrapper.findAll('button').map((b) => b.attributes('aria-label') ?? '')
    expect(labels.some((l) => l.includes('继续'))).toBe(true)
    expect(labels.some((l) => l.includes('停止'))).toBe(false)
    wrapper.unmount()
  })

  it('没有写权限时动作不可用', async () => {
    const wrapper = await mountActions({
      row: container({ effectivePermissions: ['container.read'] })
    })

    const disabled = wrapper.findAll('button').filter((b) => b.attributes('disabled') !== undefined)
    expect(disabled.length).toBeGreaterThan(0)
    wrapper.unmount()
  })

  it('渲染期没有 Vue 告警（多根 fragment 会让下拉拿不到触发元素）', async () => {
    const wrapper = await mountActions()

    expect(warnings).toEqual([])
    wrapper.unmount()
  })
})
