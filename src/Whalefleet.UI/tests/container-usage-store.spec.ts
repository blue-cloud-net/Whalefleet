import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPinia, setActivePinia } from 'pinia'
import { getContainerUsage } from '@/api/container'
import { useContainerUsageStore } from '../src/stores/container-usage'
import type {
  ContainerUsageEntry,
  ContainerUsageHistory,
  ContainerUsageResult
} from '../src/types/api'

/**
 * 容器占用 store 的**接线**测试（0.19.0 容器使用状态页增强）。
 *
 * ## 为什么必须守这里
 * M19 的缺陷（切回前台后轮询不再恢复）**不会报错**：
 * 页面照样显示数据、只是停在那一帧，直到用户手动刷新。
 * 它的失败形态是「静默的」——没有任何异常、没有任何日志。
 * <br/>
 * 这组用例把「后台暂停 → 切回立即刷新 → 随后继续轮询」三步钉死，
 * 否则这个缺陷会再回来一次。
 */

vi.mock('@/api/container', () => ({
  getContainerUsage: vi.fn()
}))

const mockedUsage = vi.mocked(getContainerUsage)

/**
 * 造一条占用记录。
 */
function entry(id: string, overrides: Partial<ContainerUsageEntry> = {}): ContainerUsageEntry {
  return {
    containerId: id,
    containerName: `name-${id}`,
    image: 'nginx:latest',
    state: 'running',
    cpuPercent: 1,
    memoryUsage: 100,
    memoryLimit: 1000,
    networkRxBytesPerSecond: 1,
    networkTxBytesPerSecond: 1,
    diskReadBytesPerSecond: 1,
    diskWriteBytesPerSecond: 1,
    sampleTimestamp: '2026-12-10T00:00:00Z',
    ...overrides
  }
}

/**
 * 造一份占用快照。
 */
function snapshot(overrides: Partial<ContainerUsageResult> = {}): ContainerUsageResult {
  return {
    containers: [entry('a'), entry('b')],
    sampledCount: 2,
    runningCount: 2,
    matchedRunningCount: 2,
    truncated: false,
    historyTruncated: false,
    history: [],
    ...overrides
  }
}

/**
 * 造一段容器的短历史。
 */
function historyGroup(containerId: string, timestamp: string): ContainerUsageHistory {
  return {
    containerId,
    samples: [
      {
        timestamp,
        cpuPercent: 1,
        memoryUsage: 1,
        memoryLimit: 1,
        networkRxBytesPerSecond: 1,
        networkTxBytesPerSecond: 1,
        diskReadBytesPerSecond: 1,
        diskWriteBytesPerSecond: 1
      }
    ]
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
  mockedUsage.mockResolvedValue(snapshot())
  setVisibility('visible')
  vi.useFakeTimers()
})

afterEach(() => {
  // ⚠️ **必须停掉轮询**：store 是单例，测试之间共用同一个被 mock 的 API。
  // 上一条用例留下的定时器会在下一条用例里继续发请求，
  // 于是「调用次数」的断言全部偏移——症状是「计数莫名其妙多了一次」。
  useContainerUsageStore().stop()
  vi.useRealTimers()
})

describe('容器占用 store — 轮询与后台恢复', () => {
  it('进入页签时立即取数一次', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)

    expect(mockedUsage).toHaveBeenCalledTimes(1)
  })

  it('默认每 15 秒轮询一次', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedUsage).toHaveBeenCalledTimes(2)

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedUsage).toHaveBeenCalledTimes(3)
  })

  it('标签隐藏时停止轮询，切回时立即刷新并恢复轮询（M19）', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedUsage).toHaveBeenCalledTimes(1)

    setVisibility('hidden')
    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockedUsage).toHaveBeenCalledTimes(1, '后台不该发请求')

    setVisibility('visible')
    await vi.advanceTimersByTimeAsync(0)
    expect(mockedUsage).toHaveBeenCalledTimes(2, '切回前台必须立即刷新一次')

    // ⚠️ **随后至少两个周期继续更新**：这正是 M19 修的那一条
    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedUsage).toHaveBeenCalledTimes(3, '轮询必须恢复')

    await vi.advanceTimersByTimeAsync(15_000)
    expect(mockedUsage).toHaveBeenCalledTimes(4, '轮询必须持续')
  })

  it('暂停档位下不自动请求，但可以手动刷新', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedUsage).toHaveBeenCalledTimes(1)

    store.setRefreshSetting(null)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockedUsage).toHaveBeenCalledTimes(1, '暂停了就不该有自动请求')

    await store.refreshNow()
    expect(mockedUsage).toHaveBeenCalledTimes(2, '手动刷新仍然可用')
  })

  it('切换到自动档位时立即取数一次并按新间隔轮询', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    expect(mockedUsage).toHaveBeenCalledTimes(1)

    store.setRefreshSetting(5)
    await vi.advanceTimersByTimeAsync(0)
    expect(mockedUsage).toHaveBeenCalledTimes(2, '改档位后立即取数一次')

    await vi.advanceTimersByTimeAsync(5_000)
    expect(mockedUsage).toHaveBeenCalledTimes(3, '按新间隔轮询')
  })

  it('离开页签后停止轮询', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.stop()

    await vi.advanceTimersByTimeAsync(60_000)
    expect(mockedUsage).toHaveBeenCalledTimes(1)
  })
})

describe('容器占用 store — 筛选与选区', () => {
  it('筛选条件随请求发出，并清空选区', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.setSelected('a', true)
    expect(store.selectedIds).toEqual(['a'])

    store.setFilters('nginx', 'env=prod')
    await vi.advanceTimersByTimeAsync(0)

    expect(mockedUsage).toHaveBeenLastCalledWith(
      'local',
      { search: 'nginx', label: 'env=prod' },
      expect.anything()
    )
    expect(store.selectedIds).toEqual([])
  })

  it('没有筛选条件时不发请求体', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)

    expect(mockedUsage).toHaveBeenLastCalledWith('local', undefined, expect.anything())
  })

  it('换主机时清空选区', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.setSelected('a', true)

    store.start('other')
    await vi.advanceTimersByTimeAsync(0)

    expect(store.selectedIds).toEqual([])
    expect(store.hostId).toBe('other')
    // 旧主机的快照必须作废：新主机的数据回来之前不能还显示着旧机器的数字
    expect(mockedUsage).toHaveBeenLastCalledWith('other', undefined, expect.anything())
  })

  it('成功取数后剔除已经不在结果里的勾选', async () => {
    mockedUsage.mockResolvedValue(snapshot({ containers: [entry('a')] }))

    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.setSelected('b', true)
    expect(store.selectedIds).toEqual(['b'])

    mockedUsage.mockResolvedValue(snapshot({ containers: [entry('a')] }))
    await store.refreshNow()

    expect(store.selectedIds).toEqual([])
  })

  it('请求失败时保留旧快照与选区', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.setSelected('a', true)

    mockedUsage.mockRejectedValueOnce(new Error('boom'))
    await store.refreshNow()

    expect(store.error).toBe('boom')
    expect(store.usage).not.toBeNull()
    expect(store.selectedIds).toEqual(['a'])
  })

  it('趋势视图才请求历史，点名时带上全部选区', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    for (const id of ['a', 'b', 'c', 'd', 'e', 'f', 'g']) {
      store.setSelected(id, true)
    }

    store.setChartMode('trend')
    await vi.advanceTimersByTimeAsync(0)

    const body = mockedUsage.mock.calls.at(-1)?.[1]
    expect(body?.historyContainerIds).toHaveLength(7)
    expect(body?.historyAllContainers).toBeUndefined()
  })

  it('趋势视图未勾选时按「全部容器」请求历史', async () => {
    const store = useContainerUsageStore()
    store.start('local')

    await vi.advanceTimersByTimeAsync(0)
    store.setChartMode('trend')
    await vi.advanceTimersByTimeAsync(0)

    const body = mockedUsage.mock.calls.at(-1)?.[1]
    expect(body?.historyAllContainers).toBe(true)
    expect(body?.historyContainerIds).toBeUndefined()
  })

  it('客户端累积历史：两次刷新后同一容器的历史不被服务端窗口截断', async () => {
    const store = useContainerUsageStore()

    mockedUsage.mockResolvedValueOnce(
      snapshot({ history: [historyGroup('a', '2026-12-10T00:00:00Z')] })
    )
    store.start('local')
    await vi.advanceTimersByTimeAsync(0)

    mockedUsage.mockResolvedValueOnce(
      snapshot({ history: [historyGroup('a', '2026-12-10T00:00:10Z')] })
    )
    await store.refreshNow()

    const history = store.usage?.history ?? []
    expect(history).toHaveLength(1)
    expect(history[0].samples.map((item) => item.timestamp)).toEqual([
      '2026-12-10T00:00:00Z',
      '2026-12-10T00:00:10Z'
    ])
  })
})
