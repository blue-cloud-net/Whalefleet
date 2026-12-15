import { describe, expect, it, vi, beforeEach, afterEach } from 'vitest'
import { mount, flushPromises, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import ImagesView from '../src/views/ImagesView.vue'
import ImageInspectView from '../src/views/ImageInspectView.vue'

/**
 * 镜像列表页的**手机形态**守卫（0.20.0 移动端适配，任务 A6-2 / B6-1）。
 *
 * ## 为什么单独守这一份
 * 桌面形态有 `tests/render-smoke.spec.ts` 兜着，手机形态**没有**：
 * 而手机分支是 `v-if="mobile"` 单独挂载的——桌面那一套全绿，
 * 手机分支整块坏掉（模板引用未导出、卡片不渲染、选区丢失）也没人拦。
 *
 * 三条用例各盯一件事：
 * 1. **卡片摘要与互斥挂载**：仓库与标签（标题）、大小、可更新徽标；
 *    桌面表格与手机卡片不能同时在页面上。
 * 2. **切换呈现保留批量选区**：手机勾了目标，旋转屏幕回到桌面后那一行仍被勾着。
 * 3. **从详情返回还原查询**：进详情前记下关键字，返回后请求仍带着它。
 */

const { IMAGES, listImagesMock } = vi.hoisted(() => {
  const items = [
    {
      id: 'sha256:aaaa',
      repoTags: ['ghcr.io/acme/web-api:1.8.2'],
      repoDigests: [],
      created: '2026-01-01T00:00:00Z',
      size: 134217728,
      sharedSize: 0,
      containerCount: 2
    }
  ]

  return {
    IMAGES: items,
    listImagesMock: vi.fn(async () => ({
      items,
      total: items.length,
      pageIndex: 0,
      pageSize: 20
    }))
  }
})

vi.mock('../src/api/image', () => ({
  listImages: listImagesMock,
  batchRemoveImages: vi.fn(async () => ({ requested: 0, succeeded: 0, failures: [] })),
  removeImage: vi.fn(async () => ({ untagged: [], deleted: [] })),
  pullImage: vi.fn(),
  buildImage: vi.fn(),
  pushImage: vi.fn(),
  inspectImage: vi.fn(async () => ({
    id: 'sha256:aaaa',
    repoTags: ['ghcr.io/acme/web-api:1.8.2'],
    repoDigests: [],
    created: '2026-01-01T00:00:00Z',
    size: 134217728,
    architecture: 'amd64',
    os: 'linux',
    osVersion: '',
    author: '',
    comment: '',
    env: [],
    cmd: [],
    entrypoint: [],
    exposedPorts: [],
    volumes: [],
    labels: {},
    workingDir: '',
    layerCount: 3
  }))
}))

vi.mock('../src/api/image-update', () => ({
  listImageUpdatePolicies: vi.fn(async () => []),
  checkImageUpdatePolicy: vi.fn(),
  createImageUpdatePolicy: vi.fn(),
  removeImageUpdatePolicy: vi.fn(),
  updateImageUpdatePolicy: vi.fn(),
  probeContainerImageUpdates: vi.fn(async () => [
    {
      containerId: 'c1',
      state: 'available',
      imageReference: 'ghcr.io/acme/web-api:1.8.2',
      localDigest: 'sha256:aaa',
      remoteDigest: 'sha256:bbb',
      reason: 'none',
      checkedAt: '2026-01-01T00:00:00Z',
      containerName: 'web'
    }
  ])
}))

const Root = { template: '<router-view />' }

describe('手机形态的镜像列表页', () => {
  let setMobile: (matches: boolean) => void
  let restore: (() => void) | null = null

  beforeEach(() => {
    const listeners = new Set<(event: { matches: boolean }) => void>()
    let matches = true
    setMobile = (value: boolean) => {
      matches = value
      listeners.forEach((listener) => listener({ matches }))
    }
    const original = window.matchMedia
    window.matchMedia = ((query: string) => ({
      matches: query.includes('pointer: coarse') && matches,
      media: query,
      onchange: null,
      addEventListener: (_event: string, listener: (event: { matches: boolean }) => void) =>
        listeners.add(listener),
      removeEventListener: (_event: string, listener: (event: { matches: boolean }) => void) =>
        listeners.delete(listener)
    })) as unknown as typeof window.matchMedia
    restore = () => {
      window.matchMedia = original
    }
  })

  afterEach(() => {
    restore?.()
    sessionStorage.clear()
  })

  /** 挂载整条路由（镜像列表页必须挂在 router-view 下，路由守卫才生效）。 */
  async function mountApp(): Promise<{
    wrapper: VueWrapper
    router: ReturnType<typeof createRouter>
  }> {
    const pinia = createPinia()
    setActivePinia(pinia)

    const routes: RouteRecordRaw[] = [
      { path: '/hosts/:hostId/images', name: 'host-images', component: ImagesView },
      { path: '/hosts/:hostId/images/:id', name: 'host-image-inspect', component: { template: '<div />' } }
    ]
    const router = createRouter({ history: createWebHistory(), routes })
    await router.push('/hosts/prod-01/images')
    await router.isReady()

    const wrapper = mount(Root, {
      global: { plugins: [pinia, router, i18n, ElementPlus] }
    })

    await flushPromises()

    return { wrapper, router }
  }

  it('渲染卡片摘要（仓库与标签 / 大小 / 可更新）与页面菜单，且无模板期告警', async () => {
    const warnings: string[] = []
    const spy = vi.spyOn(console, 'warn').mockImplementation((...args: unknown[]) => {
      warnings.push(args.map(String).join(' '))
    })

    const { wrapper } = await mountApp()
    await flushPromises()

    const text = wrapper.text()
    // 卡片标题 = 仓库与标签
    expect(text).toContain('ghcr.io/acme/web-api:1.8.2')
    // 摘要里的「可更新」徽标（词条已登记 ⇒ 显示真实文案，不再是 key 路径）
    expect(text).toContain('可更新')
    expect(text).not.toContain('mobile.images.')
    // 命中数摘要
    expect(text).toContain('命中 1 项')
    // 页面上有筛选入口与页面菜单
    expect(wrapper.find('.mobile-resource-list').exists()).toBe(true)
    expect(wrapper.find('.resource-menu-button').exists()).toBe(true)
    // 徽标是药丸形态
    expect(wrapper.find('.app-chip').exists()).toBe(true)
    // 桌面表格与手机卡片**互斥挂载**
    expect(wrapper.find('.el-table').exists()).toBe(false)
    expect(wrapper.findAll('.mobile-resource-card').length).toBe(1)

    expect(warnings.filter((line) => line.includes('not defined')), '模板期告警').toEqual([])

    spy.mockRestore()
    wrapper.unmount()
  })

  it('切换呈现时保留批量选区', async () => {
    const { wrapper } = await mountApp()
    await flushPromises()

    const vm = wrapper.findComponent(ImagesView).vm as unknown as { selected: unknown[] }
    vm.selected = [IMAGES[0]]
    await flushPromises()

    setMobile(false)
    await flushPromises()
    await flushPromises()

    const desktop = wrapper.findComponent(ImagesView).vm as unknown as { selected: unknown[] }
    expect(desktop.selected.length).toBe(1)
    // 表格里那一行是勾上的
    expect(wrapper.find('.el-table__body-wrapper .el-checkbox__input.is-checked').exists()).toBe(true)

    wrapper.unmount()
  })

  it('从详情返回时还原查询条件', async () => {
    const { wrapper, router } = await mountApp()
    await flushPromises()

    const vm = wrapper.findComponent(ImagesView).vm as unknown as { search: string }
    vm.search = 'web'
    await flushPromises()

    await router.push({ name: 'host-image-inspect', params: { hostId: 'prod-01', id: 'sha256:aaaa' } })
    await flushPromises()

    const raw = sessionStorage.getItem('whalefleet:image-list-source')
    expect(raw).toBeTruthy()
    expect((JSON.parse(raw as string) as { search: string }).search).toBe('web')

    wrapper.unmount()

    // 重新挂载 = 从详情返回
    const again = await mountApp()
    await flushPromises()

    const restored = again.wrapper.findComponent(ImagesView).vm as unknown as { search: string }
    expect(restored.search).toBe('web')
    expect(listImagesMock).toHaveBeenLastCalledWith('prod-01', expect.objectContaining({ search: 'web' }))

    again.wrapper.unmount()
  })

  it('详情页在手机上给出「返回镜像列表 + 镜像名」的紧凑页头', async () => {
    const warnings: string[] = []
    const spy = vi.spyOn(console, 'warn').mockImplementation((...args: unknown[]) => {
      warnings.push(args.map(String).join(' '))
    })

    const pinia = createPinia()
    setActivePinia(pinia)

    const routes: RouteRecordRaw[] = [
      { path: '/hosts/:hostId/images', name: 'host-images', component: { template: '<div />' } },
      { path: '/hosts/:hostId/images/:id', name: 'host-image-inspect', component: ImageInspectView }
    ]
    const router = createRouter({ history: createWebHistory(), routes })
    await router.push('/hosts/prod-01/images/sha256:aaaa')
    await router.isReady()

    const wrapper = mount(Root, {
      global: { plugins: [pinia, router, i18n, ElementPlus] }
    })
    await flushPromises()

    const back = wrapper.find('.mobile-image-back')
    expect(back.exists()).toBe(true)
    expect(back.text()).toContain('返回镜像列表')
    // 镜像名在页头上
    expect(wrapper.find('h1').text()).toContain('ghcr.io/acme/web-api:1.8.2')
    // 桌面页头不出现
    expect(wrapper.find('.app-page-header').exists()).toBe(false)

    expect(warnings.filter((line) => line.includes('not defined')), '模板期告警').toEqual([])

    spy.mockRestore()
    wrapper.unmount()
  })
})
