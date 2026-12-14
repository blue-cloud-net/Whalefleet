import { describe, expect, it } from 'vitest'
import {
  DEFAULT_USAGE_SORT,
  effectiveUsageSort,
  isSampling,
  memoryRatioPercent,
  nextUsageSort,
  normalizeRefreshSetting,
  sortUsage,
  usageComparison,
  usageHints,
  usageMetricValue,
  usageTrendSeries,
  mergeUsageHistory,
  type UsageSortState
} from '../src/utils/container-usage'
import type {
  ContainerUsageEntry,
  ContainerUsageResult,
  ContainerUsageSample
} from '../src/types/api'

/**
 * 容器占用视图的纯计算（0.19.0 容器使用状态页）。
 *
 * ## 为什么要守这些分支
 * 这些函数决定「界面上那个数字是什么意思」，而**算错的数字不会报错**——
 * 它只会静静地显示成一个看起来合理的值：
 * - 把「首帧还没到」显示成 0% ⇒ 读成「这个容器很闲」；
 * - 把「内存没设上限」显示成 0% ⇒ 读成「上限是 0」；
 * - 把「只采样了 3 个」显示成「全机 3 个」⇒ 覆盖率不足被静默吞掉；
 * - 把「没采到」排到「占用 0」前面 ⇒ 占用排名指错方向。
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
      diskReadBytesPerSecond: 1,
      diskWriteBytesPerSecond: 1,
      sampleTimestamp: '2026-12-10T00:00:00Z',
      ...overrides
    }
  }

  /**
   * 造一个采样点。
   */
  function sample(timestamp: string, cpuPercent: number | null): ContainerUsageSample {
    return {
      timestamp,
      cpuPercent,
      memoryUsage: 1,
      memoryLimit: 1,
      networkRxBytesPerSecond: 1,
      networkTxBytesPerSecond: 1,
      diskReadBytesPerSecond: 1,
      diskWriteBytesPerSecond: 1
    }
  }

  /**
   * 造一份占用快照。
   */
  function snapshot(overrides: Partial<ContainerUsageResult> = {}): ContainerUsageResult {
    return {
      containers: [],
      sampledCount: 0,
      runningCount: 0,
      matchedRunningCount: 0,
      truncated: false,
      historyTruncated: false,
      history: [],
      ...overrides
    }
  }

  describe('排序', () => {
    it('默认按 CPU 降序', () => {
      const rows = sortUsage(
        [
          entry('a', { cpuPercent: 5 }),
          entry('b', { cpuPercent: null, sampleTimestamp: null }),
          entry('c', { cpuPercent: 30 })
        ],
        DEFAULT_USAGE_SORT
      )

      expect(rows.map((row) => row.containerId)).toEqual(['c', 'a', 'b'])
    })

    it('升序时缺值也排在有效值之后', () => {
      const rows = sortUsage(
        [
          entry('a', { cpuPercent: 5 }),
          entry('b', { cpuPercent: null, sampleTimestamp: null }),
          entry('c', { cpuPercent: 30 })
        ],
        { column: 'cpu', direction: 'asc' }
      )

      expect(rows.map((row) => row.containerId)).toEqual(['a', 'c', 'b'])
    })

    it('CPU 相同时按容器名排序，保证顺序稳定', () => {
      const rows = sortUsage(
        [
          entry('b', { cpuPercent: 10, containerName: 'beta' }),
          entry('a', { cpuPercent: 10, containerName: 'alpha' })
        ],
        { column: 'cpu', direction: 'desc' }
      )

      expect(rows.map((row) => row.containerName)).toEqual(['alpha', 'beta'])
    })

    it('容器名相同时用容器 ID 兜底排序', () => {
      const rows = sortUsage(
        [
          entry('z', { cpuPercent: 10, containerName: 'same' }),
          entry('a', { cpuPercent: 10, containerName: 'same' })
        ],
        { column: 'cpu', direction: 'desc' }
      )

      expect(rows.map((row) => row.containerId)).toEqual(['a', 'z'])
    })

    it('按内存降序时缺值排在最后', () => {
      const rows = sortUsage(
        [
          entry('a', { memoryUsage: 10 }),
          entry('b', { memoryUsage: null, sampleTimestamp: null }),
          entry('c', { memoryUsage: 900 })
        ],
        { column: 'memory', direction: 'desc' }
      )

      expect(rows.map((row) => row.containerId)).toEqual(['c', 'a', 'b'])
    })

    it('排序不改动入参', () => {
      const source = [entry('a', { cpuPercent: 1 }), entry('b', { cpuPercent: 9 })]
      const snapshotIds = source.map((row) => row.containerId)

      sortUsage(source, { column: 'cpu', direction: 'desc' })

      expect(source.map((row) => row.containerId)).toEqual(snapshotIds)
    })

    it('文本列按字典序排，采样时刻按时间排', () => {
      const byImage = sortUsage(
        [entry('a', { image: 'zzz' }), entry('b', { image: 'aaa' })],
        { column: 'image', direction: 'asc' }
      )
      expect(byImage.map((row) => row.containerId)).toEqual(['b', 'a'])

      const byTime = sortUsage(
        [
          entry('a', { sampleTimestamp: '2026-12-10T00:00:02Z' }),
          entry('b', { sampleTimestamp: '2026-12-10T00:00:01Z' }),
          entry('c', { sampleTimestamp: null })
        ],
        { column: 'sampledAt', direction: 'asc' }
      )
      expect(byTime.map((row) => row.containerId)).toEqual(['b', 'a', 'c'])
    })
  })

  describe('三态排序循环', () => {
    it('点新列从升序开始，同列依次升序→降序→默认', () => {
      let state: UsageSortState = DEFAULT_USAGE_SORT

      state = nextUsageSort(state, 'memory')
      expect(state).toEqual({ column: 'memory', direction: 'asc' })

      state = nextUsageSort(state, 'memory')
      expect(state).toEqual({ column: 'memory', direction: 'desc' })

      state = nextUsageSort(state, 'memory')
      expect(state).toEqual({ column: 'memory', direction: 'default' })
    })

    it('默认态实际生效的是 CPU 降序', () => {
      expect(effectiveUsageSort({ column: 'memory', direction: 'default' })).toEqual({
        column: 'cpu',
        direction: 'desc'
      })
      expect(effectiveUsageSort({ column: 'memory', direction: 'asc' })).toEqual({
        column: 'memory',
        direction: 'asc'
      })
    })
  })

  describe('刷新档位', () => {
    it('暂停是合法值，不能回落成默认', () => {
      expect(normalizeRefreshSetting(null)).toBeNull()
    })

    it('合法档位原样保留', () => {
      expect(normalizeRefreshSetting(5)).toBe(5)
      expect(normalizeRefreshSetting(60)).toBe(60)
    })

    it('非法值回落到默认 15 秒', () => {
      expect(normalizeRefreshSetting(undefined)).toBe(15)
      expect(normalizeRefreshSetting(7)).toBe(15)
      expect(normalizeRefreshSetting('30')).toBe(15)
    })
  })

  describe('覆盖率提示', () => {
    it('无匹配时提示「无匹配」而不是「覆盖不足」', () => {
      const hints = usageHints(snapshot({ matchedRunningCount: 0, runningCount: 5 }))

      expect(hints).toHaveLength(1)
      expect(hints[0].key).toBe('status.usage.noMatch')
    })

    it('匹配数大于采样数时提示覆盖不足', () => {
      const hints = usageHints(
        snapshot({
          containers: [entry('a')],
          matchedRunningCount: 5,
          runningCount: 5,
          sampledCount: 1
        })
      )

      const coverage = hints.find((hint) => hint.key === 'status.usage.coverage')
      expect(coverage?.params).toEqual({ sampled: 1, matched: 5 })
    })

    it('筛选收窄时说明匹配数与总数', () => {
      const hints = usageHints(snapshot({ matchedRunningCount: 2, runningCount: 8 }))

      const scope = hints.find((hint) => hint.key === 'status.usage.scope')
      expect(scope?.params).toEqual({ matched: 2, running: 8 })
    })

    it('覆盖完整且没有筛选时不给提示', () => {
      expect(
        usageHints(
          snapshot({
            containers: [entry('a'), entry('b'), entry('c')],
            matchedRunningCount: 3,
            runningCount: 3,
            sampledCount: 3
          })
        )
      ).toEqual([])
    })

    it('没有运行中容器时不给提示', () => {
      expect(usageHints(snapshot({ matchedRunningCount: 0, runningCount: 0 }))).toEqual([])
    })
  })

  describe('当前占用对比', () => {
    it('未勾选时按值降序给出**全部**有值的容器（不再截断到前 10）', () => {
      const entries = Array.from({ length: 14 }, (_, index) =>
        entry(`c${index}`, { cpuPercent: index })
      )

      const comparison = usageComparison(entries, 'cpu', [])

      // ⚠️ 改造前是「取前 10」，于是 14 个里有 4 个**永远看不到**，
      // 而卡片底部那句「前 10／共 14」只是说明了这件事、没有解决它。
      expect(comparison.rows).toHaveLength(14)
      expect(comparison.total).toBe(14)
      expect(comparison.limited).toBe(false)
      // 仍是降序：最大的在最前（条形图再反转一次画，最大的在最上面）。
      expect(comparison.rows[0].value).toBe(13)
      expect(comparison.rows[13].value).toBe(0)
    })

    it('未勾选时缺值的容器不进榜', () => {
      const comparison = usageComparison(
        [entry('a', { cpuPercent: null }), entry('b', { cpuPercent: 3 })],
        'cpu',
        []
      )

      expect(comparison.rows.map((row) => row.containerId)).toEqual(['b'])
    })

    it('已勾选时只比勾选的容器，且保留缺值的容器', () => {
      const comparison = usageComparison(
        [entry('a', { cpuPercent: null }), entry('b', { cpuPercent: 3 }), entry('c', { cpuPercent: 9 })],
        'cpu',
        ['a', 'c']
      )

      expect(comparison.rows.map((row) => row.containerId)).toEqual(['a', 'c'])
      expect(comparison.rows[0].value).toBeNull()
      expect(comparison.limited).toBe(false)
    })
  })

  describe('短时趋势', () => {
    it('缺样保持 null，交给图表断线', () => {
      const result = snapshot({
        containers: [entry('a')],
        history: [
          {
            containerId: 'a',
            samples: [
              {
                timestamp: '2026-12-10T00:00:00Z',
                cpuPercent: 1,
                memoryUsage: 1,
                memoryLimit: 1,
                networkRxBytesPerSecond: 1,
                networkTxBytesPerSecond: 1,
                diskReadBytesPerSecond: 1,
                diskWriteBytesPerSecond: 1
              },
              {
                timestamp: '2026-12-10T00:00:10Z',
                cpuPercent: null,
                memoryUsage: null,
                memoryLimit: null,
                networkRxBytesPerSecond: null,
                networkTxBytesPerSecond: null,
                diskReadBytesPerSecond: null,
                diskWriteBytesPerSecond: null
              }
            ]
          }
        ]
      })

      const series = usageTrendSeries(result, 'cpu', ['a'])

      expect(series).toHaveLength(1)
      expect(series[0].points.map((point) => point.value)).toEqual([1, null])
      expect(series[0].containerName).toBe('name-a')
    })

    it('没有历史的容器不产生曲线', () => {
      expect(usageTrendSeries(snapshot(), 'cpu', ['a'])).toEqual([])
    })

    it('未勾选时画出全部容器的曲线（默认口径）', () => {
      const result = snapshot({
        containers: [entry('a'), entry('b')],
        history: [
          { containerId: 'a', samples: [sample('2026-12-10T00:00:00Z', 1)] },
          { containerId: 'b', samples: [sample('2026-12-10T00:00:00Z', 2)] }
        ]
      })

      const series = usageTrendSeries(result, 'cpu', [])

      expect(series.map((item) => item.containerId)).toEqual(['a', 'b'])
    })

    it('勾选后只画勾选的容器', () => {
      const result = snapshot({
        containers: [entry('a'), entry('b')],
        history: [
          { containerId: 'a', samples: [sample('2026-12-10T00:00:00Z', 1)] },
          { containerId: 'b', samples: [sample('2026-12-10T00:00:00Z', 2)] }
        ]
      })

      const series = usageTrendSeries(result, 'cpu', ['b'])

      expect(series.map((item) => item.containerId)).toEqual(['b'])
    })
  })

  describe('指标取值', () => {
    it('内存指标取字节数（不是占上限的百分比）', () => {
      expect(usageMetricValue(entry('a', { memoryUsage: 2048 }), 'memory')).toBe(2048)
    })

    it('网络指标取速率', () => {
      expect(usageMetricValue(entry('a', { networkRxBytesPerSecond: 12 }), 'networkRx')).toBe(12)
      expect(usageMetricValue(entry('a', { networkTxBytesPerSecond: 34 }), 'networkTx')).toBe(34)
    })

    it('磁盘指标取速率', () => {
      expect(usageMetricValue(entry('a', { diskReadBytesPerSecond: 12 }), 'diskRead')).toBe(12)
      expect(usageMetricValue(entry('a', { diskWriteBytesPerSecond: 34 }), 'diskWrite')).toBe(34)
    })
  })

  describe('客户端历史累积', () => {
    it('同一时刻只保留一份（去重）', () => {
      const merged = mergeUsageHistory(
        [{ containerId: 'a', samples: [sample('2026-12-10T00:00:00Z', 1)] }],
        [{ containerId: 'a', samples: [sample('2026-12-10T00:00:00Z', 2)] }]
      )

      expect(merged[0].samples).toHaveLength(1)
      expect(merged[0].samples[0].cpuPercent).toBe(2, '同���刻取后到的那个')
    })

    it('两次返回拼在一起后按时刻升序', () => {
      const merged = mergeUsageHistory(
        [{ containerId: 'a', samples: [sample('2026-12-10T00:00:10Z', 1)] }],
        [{ containerId: 'a', samples: [sample('2026-12-10T00:00:00Z', 1)] }]
      )

      expect(merged[0].samples.map((item) => item.timestamp)).toEqual([
        '2026-12-10T00:00:00Z',
        '2026-12-10T00:00:10Z'
      ])
    })

    it('超出上限时保留最新的那些点', () => {
      const merged = mergeUsageHistory(
        [],
        [
          {
            containerId: 'a',
            samples: [
              sample('2026-12-10T00:00:00Z', 1),
              sample('2026-12-10T00:00:10Z', 2),
              sample('2026-12-10T00:00:20Z', 3)
            ]
          }
        ],
        2
      )

      expect(merged[0].samples.map((item) => item.timestamp)).toEqual([
        '2026-12-10T00:00:10Z',
        '2026-12-10T00:00:20Z'
      ])
    })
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
})
