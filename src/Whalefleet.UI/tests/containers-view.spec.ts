import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import { useAuthStore, type CurrentUser } from '../src/stores/auth'
import type { ContainerSummary } from '../src/types/api'
import { PAGE_SIZE_ALL, usePreferencesStore } from '../src/stores/preferences'

/**
 * 容器列表页的 **控制台改版接线**（状态 chips / 视图切换 / 分组渲染）。
 *
 * ## 为什么单独守这一层
 *
 * 三样东西各自都有单测（`container-grouping` 纯函数、两个共用组件、
 * `ContainerListTable` 的分组模式），但**接线**是它们之间的接缝，
 * 而接缝坏掉时症状极其隐蔽：
 * - `counts` 没接上 → chips 上的数字恒为 0（没有报错，只是「数字不对」）；
 * - 视图模式没接上 → 切了视图但表格不变（用户会以为按钮坏了）；
 * - 切视图时没清选择 → 批量动作作用在**看不见的行**上。
 *
 * 这些都不是「组件坏了」，而是「组件之间的约定没对上」——
 * 只有把整页挂起来跑一遍才看得见。
 */

// ===== API 层桩 =====
// ⚠️ 用 `vi.hoisted` 拿可变的 mock：模块级的 `vi.mock` 工厂会被提前求值，
// 普通变量在工厂里拿不到（那时还是 undefined）。
const { listContainersMock } = vi.hoisted(() => ({ listContainersMock: vi.fn() }))

vi.mock('../src/api/container', () => ({
  listContainers: listContainersMock,
  getContainerHealth: vi.fn(async () => ({ items: [] })),
  startContainer: vi.fn(),
  stopContainer: vi.fn(),
  restartContainer: vi.fn(),
  removeContainer: vi.fn(),
  killContainer: vi.fn(),
  pauseContainer: vi.fn(),
  resumeContainer: vi.fn(),
  recreateContainer: vi.fn()
}))

vi.mock('../src/api/compose', () => ({
  stopComposeProject: vi.fn(),
  getComposeTask: vi.fn(async () => null)
}))

// ⚠️ **必须 mock**：不 mock 时，`ContainersView` 挂载会调
// `probeContainerImageUpdates`，jsdom 于是真的往 `http://127.0.0.1:3000`
// 发一次 XHR（用例输出里那段 ECONNREFUSED 就是它）。
// 本机 3000 端口上恰好有东西在跑时，用例拿到的数据就不可控。
vi.mock('../src/api/image-update', () => ({
  listImageUpdatePolicies: vi.fn(async () => []),
  createImageUpdatePolicy: vi.fn(async () => ({})),
  updateImageUpdatePolicy: vi.fn(async () => ({})),
  removeImageUpdatePolicy: vi.fn(async () => undefined),
  checkImageUpdatePolicy: vi.fn(async () => ({ state: 'unknown' })),
  probeContainerImageUpdates: vi.fn(async () => []),
  updateContainerImages: vi.fn(async () => [])
}))

vi.mock('../src/realtime/notification', () => ({
  subscribeContainerDied: vi.fn(() => () => {}),
  subscribeProgress: vi.fn(() => () => {})
}))

vi.mock('../src/realtime/connection', () => ({
  createHubConnection: vi.fn(() => ({
    on: vi.fn(),
    onreconnected: vi.fn(),
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    invoke: vi.fn(async () => ({ success: true, code: null, message: null }))
  })),
  hubUrl: vi.fn((path: string) => `/hubs/${path}`),
  hostHubPath: vi.fn((hostId: string, kind: string) => `hosts/${hostId}/${kind}`)
}))

/** 一个容器行。 */
function container(overrides: Partial<ContainerSummary> = {}): ContainerSummary {
  return {
    // ⚠️ **权限也要给**：行内动作按 `effectivePermissions` 判定可用性，
    // 缺了这个字段 → `rowActions` 读 `container.effectivePermissions.includes` 抛错。
    effectivePermissions: ['container.read', 'container.write'],
    id: 'c1',
    name: 'shop-api-1',
    image: 'nginx:1.27-alpine',
    imageId: 'sha256:aa',
    command: 'nginx',
    created: '2026-10-01T08:12:33Z',
    state: 'running',
    status: 'Up 3 hours',
    ports: [],
    composeService: 'api',
    composeProject: 'shop',
    exitCode: null,
    ...overrides
  }
}

/** 三个容器：两个属于 `shop`，一个不属于任何项目。 */
const CONTAINERS: ContainerSummary[] = [
  container({ id: 'c1', name: 'shop-api-1' }),
  container({ id: 'c2', name: 'shop-web-1', state: 'exited', status: 'Exited (0) 1 hour ago' }),
  container({ id: 's1', name: 'standalone-1', composeProject: null, composeService: null })
]

/** 服务端给的分面计数（**跨页真实**，与本页那一行无关）。 */
const COUNTS = {
  all: 21,
  running: 10,
  stopped: 8,
  failed: 3,
  byProject: { shop: { total: 5, running: 3 } }
}

const routes: RouteRecordRaw[] = [
  { path: '/', name: 'overview', component: { template: '<div />' } },
  {
    path: '/hosts/:hostId/containers',
    name: 'host-containers',
    component: { template: '<div />' }
  },
  {
    path: '/hosts/:hostId/composes/:name',
    name: 'host-compose-detail',
    component: { template: '<div />' }
  }
]

/** 造一个「什么都能写」的鉴权 store。 */
function seedAuth(): void {
  const user: CurrentUser = {
    id: '00000000-0000-0000-0000-000000000001',
    username: 'tester',
    displayName: null,
    isDefault: false,
    permissions: ['container.read', 'container.write', 'host.read'],
    lastLoginAt: null
  }

  useAuthStore().setSession({
    accessToken: 'access-token',
    refreshToken: 'refresh-token',
    user
  } as never)
}

/** 挂载容器列表页并等首屏数据落定。 */
async function mountView(query = '', showAll = false, grouped = false): Promise<VueWrapper> {
  const pinia = createPinia()

  setActivePinia(pinia)
  seedAuth()
  if (showAll) usePreferencesStore().setPageSize(PAGE_SIZE_ALL)
  if (grouped) usePreferencesStore().setContainerViewMode('group')

  const router = createRouter({ history: createWebHistory(), routes })

  await router.push('/hosts/prod-01/containers' + query)
  await router.isReady()

  const wrapper = mount((await import('../src/views/ContainersView.vue')).default, {
    global: { plugins: [pinia, router, i18n, ElementPlus] }
  })

  await wrapper.vm.$nextTick()
  // 等 listContainers 的 promise 落定（watch 里 immediate 调了一次 load）
  await Promise.resolve()
  await Promise.resolve()
  await wrapper.vm.$nextTick()

  return wrapper
}

/** 状态 chips（`aria-pressed` 的按钮，顺序 = 全部 / 运行中 / 已停止 / 失败）。 */
function chips(wrapper: VueWrapper) {
  return wrapper.findAll('button[aria-pressed]')
}

/** 视图切换里的「分组」那一段。 */
function groupSwitch(wrapper: VueWrapper) {
  return wrapper.findAll('[role="radio"]').find((button) => button.text().includes('分组'))
}

describe('容器列表页 · 控制台改版接线', () => {
  beforeEach(() => {
    // ⚠️ **偏好是持久化的**（localStorage）：上一个用例留下的视图模式
    // 会让下一个用例从「分组视图」起步——症状是「用例之间互相影响」，
    // 随机顺序下某条用例莫名失败。
    localStorage.clear()
    i18n.global.locale.value = 'zh-CN'
    listContainersMock.mockReset()
    listContainersMock.mockResolvedValue({
      items: CONTAINERS,
      total: CONTAINERS.length,
      pageIndex: 0,
      pageSize: 20,
      counts: COUNTS
    })
  })

  afterEach(() => {
    vi.clearAllMocks()
  })

  it('状态 chips 显示服务端的四个计数', async () => {
    const wrapper = await mountView()

    const items = chips(wrapper)

    expect(items).toHaveLength(4)
    // 数字必须来自**服务端**（21 / 10 / 8 / 3），不是本页那三行算出来的。
    expect(items[0]!.text()).toContain('21')
    expect(items[1]!.text()).toContain('10')
    expect(items[2]!.text()).toContain('8')
    expect(items[3]!.text()).toContain('3')

    wrapper.unmount()
  })

  it('点某个 chip 会按那一档重新请求', async () => {
    const wrapper = await mountView()

    await chips(wrapper)[3]!.trigger('click')
    await flushPromises()

    expect(wrapper.vm.$route.query.status).toBe('failed')
    const last = listContainersMock.mock.calls.at(-1)?.[1] as { state?: string }
    expect(last?.state).toBe('failed')

    wrapper.unmount()
  })

  it('从 URL 恢复失败状态、关键字和标签过滤', async () => {
    const wrapper = await mountView('?status=failed&q=shop&tag=env%3Dprod')

    expect(listContainersMock.mock.calls.at(-1)?.[1]).toMatchObject({
      state: 'failed',
      search: 'shop',
      label: 'env=prod'
    })
    expect(chips(wrapper)[3]!.attributes('aria-pressed')).toBe('true')

    wrapper.unmount()
  })

  it('全部模式在普通列表虚拟滚动，切换分组后显示组行与子行', async () => {
    const items = Array.from({ length: 60 }, (_, index) => container({
      id: `c${index}`,
      name: `shop-api-${index}`
    }))
    listContainersMock.mockResolvedValue({
      items,
      total: items.length,
      pageIndex: 0,
      pageSize: items.length,
      counts: COUNTS
    })
    const wrapper = await mountView('', true)

    expect(wrapper.find('.container-table-windowed').exists()).toBe(true)
    expect(wrapper.findAll('.el-table__body-wrapper tbody tr').length).toBeLessThan(items.length)

    await groupSwitch(wrapper)!.trigger('click')
    await flushPromises()

    expect(wrapper.find('.container-table-windowed').exists()).toBe(false)
    expect(wrapper.find('.app-table-group-row').text()).toContain('shop')
    expect(wrapper.text()).toContain('shop-api-59')

    wrapper.unmount()
  })

  it('列表模式下没有组行，切到分组视图才有', async () => {
    const wrapper = await mountView()

    expect(wrapper.find('.app-table-group-row').exists()).toBe(false)

    await groupSwitch(wrapper)!.trigger('click')
    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    const groupRow = wrapper.find('.app-table-group-row')
    expect(groupRow.exists()).toBe(true)
    // 组行显示项目名与**跨页真实的摘要**（服务端说 3 / 5，本页只有两个子行）。
    expect(groupRow.text()).toContain('shop')
    expect(groupRow.text()).toContain('3 / 5 在运行')
    // 独立容器不被吞掉：它平铺在组之前。
    expect(wrapper.text()).toContain('standalone-1')

    wrapper.unmount()
  })

  it('切换视图模式会清空选择（否则批量动作会作用在看不见的行上）', async () => {
    const wrapper = await mountView()

    // 勾一个容器行 → 工具条出现「已选 N 项」
    const boxes = wrapper.findAll('.el-table__body-wrapper .el-checkbox')
    await boxes[0]!.find('input').setValue(true)
    await wrapper.vm.$nextTick()

    expect(wrapper.text()).toContain('已选')

    await groupSwitch(wrapper)!.trigger('click')
    await wrapper.vm.$nextTick()

    expect(wrapper.text()).not.toContain('已选')

    wrapper.unmount()
  })
})

describe('手机容器列表', () => {
  let setMobile: (matches: boolean) => void

  beforeEach(() => {
    localStorage.clear()
    i18n.global.locale.value = 'zh-CN'
    listContainersMock.mockReset()
    listContainersMock.mockResolvedValue({ items: CONTAINERS, total: 3, pageIndex: 0, pageSize: 20, counts: COUNTS })

    const listeners = new Set<(event: { matches: boolean }) => void>()
    let matches = true
    setMobile = (value) => {
      matches = value
      listeners.forEach((listener) => listener({ matches }))
    }
    vi.stubGlobal('matchMedia', (query: string) => ({
      matches: query.includes('pointer: coarse') && matches,
      addEventListener: (_event: string, listener: (event: { matches: boolean }) => void) => listeners.add(listener),
      removeEventListener: (_event: string, listener: (event: { matches: boolean }) => void) => listeners.delete(listener)
    }))
  })

  afterEach(() => vi.unstubAllGlobals())

  it('合并搜索、排序和页长后只重新查询一次', async () => {
    const wrapper = await mountView()
    expect(wrapper.find('.el-table').exists()).toBe(false)
    expect(wrapper.findAll('[data-mobile-container-id]')).toHaveLength(3)
    expect(wrapper.text()).toContain('命中 3 项')
    await wrapper.findAll('button').find((button) => button.text().trim() === '筛选')!.trigger('click')
    await flushPromises()

    const form = document.querySelector<HTMLFormElement>('.el-dialog form')!
    expect(form).toBeTruthy()
    const [search] = form.querySelectorAll<HTMLInputElement>('input[type=search]')
    search!.value = 'shop'
    search!.dispatchEvent(new Event('input', { bubbles: true }))
    const [sort, size] = form.querySelectorAll('select')
    sort!.value = 'name:asc'
    sort!.dispatchEvent(new Event('change', { bubbles: true }))
    size!.value = '50'
    size!.dispatchEvent(new Event('change', { bubbles: true }))
    const before = listContainersMock.mock.calls.length
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    await flushPromises()

    expect(listContainersMock).toHaveBeenCalledTimes(before + 1)
    expect(listContainersMock.mock.lastCall?.[1]).toMatchObject({
      search: 'shop', pageSize: 50, pageIndex: 0, sortBy: 'name', sortDir: 'asc'
    })
    wrapper.unmount()
  })

  it('全部分组窗口只渲染附近卡片，并能到达末行', async () => {
    const items = Array.from({ length: 1000 }, (_, index) => container({ id: `c${index}` }))
    listContainersMock.mockResolvedValue({ items, total: items.length, pageIndex: 0, pageSize: items.length, counts: COUNTS })
    const wrapper = await mountView('', true, true)
    expect(usePreferencesStore().pageSize).toBe(PAGE_SIZE_ALL)

    expect(wrapper.get('.mobile-container-window').exists()).toBe(true)
    expect(wrapper.get('button[aria-expanded=true]').text()).toContain('shop')
    expect(wrapper.findAll('[data-mobile-container-id]').length).toBeLessThan(30)
    const scroller = wrapper.get<HTMLElement>('.mobile-container-window')
    scroller.element.scrollTop = 95_520
    await scroller.trigger('scroll')
    expect(wrapper.find('[data-mobile-container-id="c999"]').exists()).toBe(true)

    const before = listContainersMock.mock.calls.length
    setMobile(false)
    await flushPromises()
    expect(wrapper.find('.el-table').exists()).toBe(true)
    expect(listContainersMock).toHaveBeenCalledTimes(before)
    wrapper.unmount()
  })
})
