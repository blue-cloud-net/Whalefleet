import { describe, expect, it } from 'vitest'
import {
  isSampling,
  memoryRatioPercent,
  sortUsage,
  sortUsageByCpu,
  sortUsageByMemory,
  usageCoverageHint
} from '../src/utils/container-usage'
import type { ContainerUsageEntry } from '../src/types/api'

/**
 * 容器占用视图的纯计算（0.19.0 容器使用状态页）。
 *
 * ## 为什么要守这些分支
 * 这些函数决定「界面上那个数字是什么意思」，而**算错的数字不会报错**——
 * 它只会静静地显示成一个看起来合理的值：
 * - 把「首帧还没到」显示成 0% ⇒ 读成「这个容器很闲」；
 * - 把「内存没设上限」显示成 0% ⇒ 读成「上限是 0」；
 * - 把「只采样了 3 个」显示成「全机 3 个」⇒ 覆盖率不足被静默吞掉。
 */
describe('容器占用纯计算', () => {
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
      sampleTimestamp: '2026-12-10T00:00:00Z',
      ...overrides
    }
  }

  it('按 CPU 降序，没采到帧的排在最后', () => {
    const rows = sortUsageByCpu([
      entry('a', { cpuPercent: 5 }),
      entry('b', { cpuPercent: null, sampleTimestamp: null }),
      entry('c', { cpuPercent: 30 })
    ])

    expect(rows.map((row) => row.containerId)).toEqual(['c', 'a', 'b'])
  })

  it('CPU 相同时按容器名排序，保证顺序稳定', () => {
    const rows = sortUsageByCpu([
      entry('b', { cpuPercent: 10, containerName: 'beta' }),
      entry('a', { cpuPercent: 10, containerName: 'alpha' })
    ])

    expect(rows.map((row) => row.containerName)).toEqual(['alpha', 'beta'])
  })

  it('按内存降序，没采到帧的排在最后', () => {
    const rows = sortUsageByMemory([
      entry('a', { memoryUsage: 10 }),
      entry('b', { memoryUsage: null, sampleTimestamp: null }),
      entry('c', { memoryUsage: 900 })
    ])

    expect(rows.map((row) => row.containerId)).toEqual(['c', 'a', 'b'])
  })

  it('排序不改动入参', () => {
    const source = [entry('a', { cpuPercent: 1 }), entry('b', { cpuPercent: 9 })]
    const snapshot = source.map((row) => row.containerId)

    sortUsage(source, 'cpu')

    expect(source.map((row) => row.containerId)).toEqual(snapshot)
  })

  it('内存上限为 0（未设限）时占比不可算，不是 0%', () => {
    expect(memoryRatioPercent(entry('a', { memoryUsage: 100, memoryLimit: 0 }))).toBeNull()
    expect(memoryRatioPercent(entry('a', { memoryUsage: null }))).toBeNull()
    expect(memoryRatioPercent(entry('a', { memoryUsage: 250, memoryLimit: 1000 }))).toBe(25)
  })

  it('首帧未到时处于「采集中」', () => {
    expect(isSampling(entry('a', { sampleTimestamp: null }))).toBe(true)
    expect(isSampling(entry('a'))).toBe(false)
  })

  it('采样覆盖率完整时不给提示', () => {
    expect(usageCoverageHint(3, 3, false)).toBeNull()
  })

  it('采样数少于运行中容器数时如实提示', () => {
    const hint = usageCoverageHint(2, 5, false)

    expect(hint).not.toBeNull()
    expect(hint?.key).toBe('status.usage.coverage')
    expect(hint?.params).toEqual({ sampled: 2, running: 5 })
  })

  it('被上限截断时同样给提示', () => {
    expect(usageCoverageHint(100, 120, true)).not.toBeNull()
  })

  it('没有运行中容器时不给提示', () => {
    expect(usageCoverageHint(0, 0, false)).toBeNull()
  })
})
