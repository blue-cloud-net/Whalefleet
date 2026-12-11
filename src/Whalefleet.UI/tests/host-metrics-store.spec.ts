import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { getHostMetrics } from '@/api/host'
import { useHostMetricsStore } from '../src/stores/host-metrics'
import type { HostMetricsSnapshot, HostMetricsView } from '../src/types/api'

/**
 * 宿主机指标 store 的**接线**测试。
 *
 * ## 为什么必须守这里
 * 这组用例守的是「切回浏览器标签后，轮询还能不能恢复」。
 *
 * 缺陷的失败形态是**完全静默**的：页面照样显示数据、���报错、不空白，
 * 只是数字再也不动了。唯一会说话的是页脚那句
 * 「更新中断 · 最后收到 N 秒前」——而那个 N 由一个自己走动的时钟算出，
 * **没有上限**，于是用户看到的是「明明刚切回来，却说 150 秒前收到的数据」。
 *
 * ⚠️ **这类缺陷靠人工走查是抓不住的**：切回标签、盯着数字看几秒，
 * 一切「看起来正常」——因为数字还在，只是再也不更新了。
 * 必须用假定时器把「后台 → 切回 → 随后两个周期」三步钉死。
 *
 * ## 与容器占用 store 的 M19 用例同源
 * 同一类缺陷在 `stores/container-usage.ts` 上已经犯过一次（M19）。
 * 两个 store 的可见性处理必须保持同一口径，因此这里用同样的三步结构。
 */

vi.mock('@/api/host', () => ({
  getHostMetrics: vi.fn()
}))

const mockedMetrics = vi.mocked(getHostMetrics)

/** 造一份采样。 */
function snapshot(overrides: Partial<HostMetricsSnapshot> = {}): HostMetricsSnapshot {
  return {
    load1: 0.5,
    load5: 0.4,
    load15: 0.3,
    bootTimeSeconds: 1_000,
    timeSeconds: 100,
    cpu: [
      { cpu: '0', mode: 'user', seconds: 10, guest: false },
      { cpu: '0', mode: 'idle', seconds: 85, guest: false }
    ],
    memory: [
      { key: 'MemTotal_bytes', value: 1_000 },
      { key: 'MemAvailable_bytes', value: 400 }
    ],
    disk: null,
    network: null,
    items: null,
    source: 'platform-local',
    networkRxPerSecond: null,
    networkTxPerSecond: null,
    ...overrides
  }
}

/** 造一份指标视图。 */
function view(overrides: Partial<HostMetricsView> = {}): HostMetricsView {
  return {
    available: true,
    lastSeenAt: '2026-12-11T00:00:00Z',
    current: snapshot(),
    history: [snapshot()],
    source: 'platform-local',
    scope: null,
    items: null,
    ...overrides
  }
}

/**
 * 切换标签页可见性并派发事件。
 */
function setVisibility(state: 'visible' | 'hidden'): void {
  Object.defineProperty(document, 'visibilityState', {
    configurable: true,
    get: () => state
  })

  document.dispatchEvent(new Event('visibilitychange'))
}

beforeEach(() => {
  vi.clearAllMocks()
  setActivePinia(createPinia())
  mockedMetrics.mockResolvedValue(view())
  setVisibility('visible')
  vi.useFakeTimers()
})

afterEach(() => {
  // ⚠️ **必须停掉轮询**：store 是单例，测试之间共用同一个被 mock 的 API。
  // 上一条用例留下的定时器会在下一条用例里继续发请求，
  // 于是「调用次数」的断言全部偏移。
  useHostMetricsStore().stop()
  vi.useRealTimers()
})

describe('宿主机指标 store — 轮询与后台恢复', () => {
  it('进入主机作用域时立即取数一次', async () => {
    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)

    expect(mockedMetrics).toHaveBeenCalledTimes(1)
  })

  it('默认每 15 秒轮询一次', async () => {
    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedMetrics).toHaveBeenCalledTimes(1)

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(2)

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(3)
  })

  it('标签隐藏时停止轮询，切回时立即刷新并恢复轮询', async () => {
    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedMetrics).toHaveBeenCalledTimes(1)

    setVisibility('hidden')
    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(1, '后台不该发请求')

    setVisibility('visible')
    await vi.advanceTimersByTimeAsync(0)
    expect(mockedMetrics).toHaveBeenCalledTimes(2, '切回前台必须立即刷新一次')

    // ⚠️ **随后至少两个周期继续更新**：这正是缺陷所在的那一条
    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(3, '轮询必须恢复')

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(4, '轮询必须持续')
  })

  it('切回前台不会把轮询变成两条链（请求频率不翻倍）', async () => {
    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedMetrics).toHaveBeenCalledTimes(1)

    setVisibility('hidden')
    await vi.advanceTimersByTimeAsync(1_000)

    // 连续多次「切回前台」：第二条**周期链**一旦被建起来，
    // 同一个周期里就会发两次请求。
    setVisibility('visible')
    setVisibility('hidden')
    setVisibility('visible')

    await vi.advanceTimersByTimeAsync(0)
    const before = mockedMetrics.mock.calls.length

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedMetrics.mock.calls.length - before).toBe(1, '一个周期只该有一次请求')
  })

  it('离开主机作用域后停止轮询', async () => {
    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.stop()

    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockedMetrics).toHaveBeenCalledTimes(1)
  })
})

describe('宿主机指标 store — 停更判定', () => {
  it('切回前台后长时间不更新会被判为「更新中断」', async () => {
    // ⚠️ `lastSeenAt` 必须相对**当前时刻**构造：它是「多久之前」的基准，
    // 写成固定字符串的话，fake timer 的当前时间与之相差数小时 ⇒
    // 一开始就已经是 stale，断言测的就不再是「停更」而是「一开始就旧」。
    mockedMetrics.mockResolvedValue(
      view({ lastSeenAt: new Date(Date.now()).toISOString() })
    )

    const store = useHostMetricsStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(store.state).toBe('ok')

    // 切回前台后不再收到新样本 ⇒ 采样时刻停在原地，
    // 而那个自己走动的时钟继续走 ⇒ age 持续增长。
    setVisibility('hidden')
    await vi.advanceTimersByTimeAsync(1_000)
    setVisibility('visible')

    await vi.advanceTimersByTimeAsync(0)
    await vi.advanceTimersByTimeAsync(60_000)

    expect(store.state).toBe('stale')
    expect(store.freshness.ageSeconds).toBeGreaterThan(45)
  })
})
