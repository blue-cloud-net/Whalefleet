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
 * 所以这里守四件事：
 * ① **行为没变**（动作、文案、禁用规则、事件）；
 * ② **性能关键的那行属性没被改掉**——
 *    `el-dropdown` 的 `persistent` 默认是 `true`（与 `el-tooltip` 相反），
 *    菜单会**永远渲染**、关闭时只是被藏起来，于是每一行都常驻 11 个菜单项，
 *    每个活着的 popper 又会给滚动容器注册 floating-ui 的 autoUpdate：
 *    **每次滚动都重新定位一次** ⇒ 每帧几百次强制布局。
 *    这行属性被谁「顺手清理」掉，性能就退回去了，而且没有任何报错。
 * ③ **「正在执行」与「不能改」是两种不同的反馈**（0.16.0 修的 bug）；
 * ④ **行内按钮的外观**（方形描边、危险色语义）。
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
    props: Record<string, unknown> = {},
    options: Record<string, unknown> = {}
  ): Promise<ReturnType<typeof mount>> {
    const wrapper = mount(ContainerRowActions, {
      props: { row: container(), ...props },
      global: { plugins: [ElementPlus, i18n] },
      ...options
    })
    await wrapper.vm.$nextTick()
    return wrapper
  }

  /** 平铺区的按钮（不含「更多」触发器）。 */
  function flatButtons(wrapper: ReturnType<typeof mount>) {
    return wrapper.findAll('button').filter((b) => b.attributes('aria-label') !== '更多操作')
  }

  it('平铺区只留五个高频动作，其余收进「更多」下拉', async () => {
    const wrapper = await mountActions()

    // 5 个平铺按钮 + 1 个下拉触发器
    expect(wrapper.findAll('button')).toHaveLength(6)
    // ⚠️ 「详情」收进菜单了：容器**名本身就是详情入口**，
    // 行内再放一个「详情」图标是同一个入口的第二个按钮。
    const labels = flatButtons(wrapper).map((b) => b.attributes('aria-label') ?? '')
    expect(labels).not.toContain('详情')
    expect(labels.slice(2, 4)).toEqual(['日志', '终端'])
    wrapper.unmount()
  })

  it('下拉菜单不是 persistent（菜单常驻会让每次滚动都强制布局）', async () => {
    const wrapper = await mountActions()

    const dropdown = wrapper.findComponent({ name: 'ElDropdown' })
    expect(dropdown.exists()).toBe(true)
    // ⚠️ 这条断言是**性能护栏**：`persistent` 默认是 `true`，
    // 去掉它等于让每一行常驻 11 个菜单项 + 一个会跟着滚动重定位的 popper。
    expect(dropdown.props('persistent')).toBe(false)
    wrapper.unmount()
  })

  it('点平铺按钮发出对应的动作标识', async () => {
    const wrapper = await mountActions()

    // 第一个平铺按钮是「启停」
    await flatButtons(wrapper)[0].trigger('click')

    expect(wrapper.emitted('action')?.[0]?.[0]).toBe('power')
    wrapper.unmount()
  })

  it('已暂停时主按钮是「继续」而不是「停止」', async () => {
    const wrapper = await mountActions({ row: container({ state: 'paused' }) })

    // 暂停中的进程收不到 SIGTERM，「停止」会先等满超时——界面看起来就像卡住了
    const labels = flatButtons(wrapper).map((b) => b.attributes('aria-label') ?? '')
    expect(labels.some((l) => l.includes('继续'))).toBe(true)
    expect(labels.some((l) => l.includes('停止'))).toBe(false)
    wrapper.unmount()
  })

  it('运行中的「停止」是危险色，删除也是', async () => {
    const wrapper = await mountActions()

    const labels = flatButtons(wrapper).map((b) => b.attributes('aria-label') ?? '')
    const stop = flatButtons(wrapper)[labels.indexOf('停止')]
    const remove = flatButtons(wrapper)[labels.indexOf('删除')]

    // ⚠️ 红色 = 「这个动作会打断当前运行 / 会销毁东西」。
    // 框体保持中性——满屏红框会变成警报器。
    expect(stop.classes().join(' ')).toContain('text-status-down')
    expect(remove.classes().join(' ')).toContain('text-status-down')
    wrapper.unmount()
  })

  it('没有写权限时：按钮置灰但**不转圈**', async () => {
    const wrapper = await mountActions({
      row: container({ effectivePermissions: ['container.read'] })
    })

    const buttons = flatButtons(wrapper)
    const disabled = buttons.filter((b) => b.attributes('disabled') !== undefined)
    expect(disabled.length).toBeGreaterThan(0)

    // ⚠️ **转圈的语义是「正在执行」**。把它当成「不可用」用，
    // 只读用户看到的就永远是四个转圈——那个容器根本没有可以被执行的操作。
    expect(buttons.filter((b) => b.classes().includes('is-loading'))).toHaveLength(0)
    wrapper.unmount()
  })

  it('正在执行时主按钮转圈（且置灰）', async () => {
    const wrapper = await mountActions({ busy: true })

    const power = flatButtons(wrapper)[0]
    expect(power.classes().includes('is-loading')).toBe(true)
    expect(power.attributes('disabled')).toBeDefined()
    wrapper.unmount()
  })

  it('平铺按钮是方形描边，不是无边框圆形', async () => {
    const wrapper = await mountActions()

    for (const button of flatButtons(wrapper)) {
      const cls = button.classes().join(' ')
      expect(cls).toContain('border-line-subtle')
      // EP 的 `circle` 会把圆角改成 50%，与「方框读成按钮组」的设计相反
      expect(cls).not.toContain('is-circle')
    }
    wrapper.unmount()
  })

  it('「更多」菜单里包含详情、导出与重建', async () => {
    const wrapper = await mountActions({}, { attachTo: document.body })

    await wrapper.find('button[aria-label="更多操作"]').trigger('click')
    await wrapper.vm.$nextTick()
    await new Promise((resolve) => setTimeout(resolve, 0))

    // 菜单被传送到 body 上，所以要从 document 里找
    const items = Array.from(
      document.body.querySelectorAll('.el-dropdown-menu__item')
    ).map((el) => el.textContent ?? '')

    expect(items.some((text) => text.includes('详情'))).toBe(true)
    expect(items.some((text) => text.includes('导出'))).toBe(true)
    expect(items.some((text) => text.includes('重建'))).toBe(true)

    wrapper.unmount()
  })

  it('渲染期没有 Vue 告警（多根 fragment 会让下拉拿不到触发元素）', async () => {
    const wrapper = await mountActions()

    expect(warnings).toEqual([])
    wrapper.unmount()
  })

  it('图标盒是 1em 见方（不被 1em 外壳压扁）', async () => {
    const wrapper = await mountActions()

    for (const button of flatButtons(wrapper)) {
      const icon = button.find('span[class*="i-carbon"]')
      expect(icon.exists()).toBe(true)
      const cls = icon.classes().join(' ')
      // ⚠️ Carbon 图标本身是 **1.2em**，而 `.el-icon` 外壳只有 **1em**
      // ⇒ 不钉住的话 flex 会把它的宽度压到外壳宽、高度仍是 1.2em
      // ⇒ 图标盒变成 16×19.2，而 `mask-size:100% 100%` 会把方形 SVG 拉成竖条
      // ⇒ **图形本身变形**（看着就是「图标歪了」）。
      expect(cls).toContain('w-[1em]')
      expect(cls).toContain('h-[1em]')
    }
    wrapper.unmount()
  })

  it('「更多」触发器的图标与平铺按钮一样大', async () => {
    const wrapper = await mountActions()

    const more = wrapper.find('button[aria-label="更多操作"]')
    const moreIcon = more.find('span[class*="i-carbon"]')
    expect(moreIcon.exists()).toBe(true)

    // ⚠️ 这个图标**不在 `#icon` 插槽里**（外面包着 `el-tooltip`），
    // 因此没有 `.el-icon` 外壳——那个 1em 的约束得自己给，
    // 否则它就是 19.2px，比旁边四个（16px）明显大一圈。
    const cls = moreIcon.classes().join(' ')
    expect(cls).toContain('w-[1em]')
    expect(cls).toContain('h-[1em]')
    wrapper.unmount()
  })

  it('纯图标按钮不渲染空的默认插槽标签（否则图标被左推 2px）', async () => {
    const wrapper = await mountActions()

    for (const button of flatButtons(wrapper)) {
      // ⚠️ EP 的按钮模板在**默认插槽存在**时就会渲染一个
      // `<span class="el-button__text">`；而它紧跟在 `.el-icon` 之后，
      // 会吃到 `.el-button [class*=el-icon]+span{margin-left:6px}`
      // （small 尺寸 4px）⇒ **图标相对按钮框偏左 2px**。
      // 空标签（没有文字）就是「默认插槽始终存在」的产物。
      const emptyText = button.find('span.el-button__text')
      expect(emptyText.exists()).toBe(false)
    }
    wrapper.unmount()
  })
})
