import { describe, expect, it } from 'vitest'
import {
  MISSING,
  STALE_AFTER_MS,
  buildCpuSeries,
  buildDiskSeries,
  buildLoadSeries,
  buildMemorySeries,
  buildNetworkSeries,
  connectionKindOf,
  cpuUsagePercent,
  diskUsageOf,
  evaluateHostMetrics,
  formatByteRate,
  formatPercent,
  formatRate,
  formatRateShort,
  formatSampleTime,
  memoryUsageOf,
  metricHelpAnchor,
  metricItemKey,
  metricItemStatusOf,
  metricReasonActionKey,
  metricReasonKey,
  metricStateKey,
  networkRxRateOf,
  networkTxRateOf,
  segmentSeries,
  timeRangeOf,
  type HostDiskUsage
} from '../src/utils/host-metrics'
import type { HostMetricsSnapshot, HostMetricsView } from '../src/types/api'

/**
 * 宿主机性能读数的纯计算（主机性能展示改造 · 第一阶段）。
 *
 * ## 为什么要守这些分支
 * 这些函数决定了「界面上那个数字是什么意思」，而**算错的数字不会报错**——
 * 它只会静静地显示成一个看起来合理的值：
 * - CPU 使用率把「计数回退」当成 0% ⇒ 读成「这台机器很闲」，实际是采集器刚重启；
 * - 内存把「字段缺失」当成 0 ⇒ 读成「内存一点没占」；
 * - 缺样处用 0 连线 ⇒ 曲线凭空插一段假的「掉到零」。
 *
 * 更糟的是**状态判定**：把「Socket 主机（永远不会有样本）」说成「暂未收到采样」，
 * 用户就会一直等一个永远不会来的数据。
 */

/** 造一份采样：默认两核、user/system/idle 三个 mode。 */
function makeSnapshot(overrides: Partial<HostMetricsSnapshot> = {}): HostMetricsSnapshot {
  return {
    load1: 0.5,
    load5: 0.4,
    load15: 0.3,
    bootTimeSeconds: 1_000,
    timeSeconds: 100,
    cpu: [
      { cpu: '0', mode: 'user', seconds: 10, guest: false },
      { cpu: '0', mode: 'system', seconds: 5, guest: false },
      { cpu: '0', mode: 'idle', seconds: 85, guest: false }
    ],
    memory: [
      { key: 'MemTotal_bytes', value: 1000 },
      { key: 'MemAvailable_bytes', value: 400 }
    ],
    ...overrides
  }
}

/** 造一份视图。 */
function makeView(overrides: Partial<HostMetricsView> = {}): HostMetricsView {
  return {
    available: true,
    lastSeenAt: '2026-12-08T02:00:00.000Z',
    current: makeSnapshot(),
    history: [],
    ...overrides
  }
}

describe('connectionKindOf', () => {
  it('Socket / TCP 主机是 Docker 直连', () => {
    expect(connectionKindOf({ type: 'socket' } as never)).toBe('docker')
    expect(connectionKindOf({ type: 'tcp' } as never)).toBe('docker')
  })

  it('Agent 主机按 agentMode 区分直连与 Edge', () => {
    expect(connectionKindOf({ type: 'agent', agentMode: 'edge' } as never)).toBe('agent-edge')
    expect(connectionKindOf({ type: 'agent', agentMode: 'direct' } as never)).toBe('agent-direct')
  })

  it('Agent 主机但 agentMode 缺失时按直连处理（资料未同步的保守默认）', () => {
    expect(connectionKindOf({ type: 'agent' } as never)).toBe('agent-direct')
  })

  it('没有主机资料时按 Docker 直连处理', () => {
    expect(connectionKindOf(null)).toBe('docker')
    expect(connectionKindOf(undefined)).toBe('docker')
  })
})

describe('cpuUsagePercent', () => {
  it('缺少任一份采样时返回 null（不是 0）', () => {
    expect(cpuUsagePercent(null, makeSnapshot())).toBeNull()
    expect(cpuUsagePercent(makeSnapshot(), null)).toBeNull()
    expect(cpuUsagePercent(undefined, undefined)).toBeNull()
  })

  it('按空闲时间差算出使用率', () => {
    const prev = makeSnapshot()
    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [
        { cpu: '0', mode: 'user', seconds: 20, guest: false },
        { cpu: '0', mode: 'system', seconds: 5, guest: false },
        { cpu: '0', mode: 'idle', seconds: 90, guest: false }
      ]
    })

    // 总增量 15（user +10），空闲增量 5 ⇒ (15-5)/15 = 66.67%
    expect(cpuUsagePercent(prev, cur)).toBeCloseTo((10 / 15) * 100, 5)
  })

  it('重启后累计量归零 ⇒ 返回 null（相减会得到负数或巨大假值）', () => {
    const prev = makeSnapshot()
    const cur = makeSnapshot({ timeSeconds: 115, bootTimeSeconds: 2_000 })

    expect(cpuUsagePercent(prev, cur)).toBeNull()
  })

  it('计数回退 ⇒ 返回 null', () => {
    const prev = makeSnapshot()
    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [
        { cpu: '0', mode: 'user', seconds: 1, guest: false },
        { cpu: '0', mode: 'system', seconds: 5, guest: false },
        { cpu: '0', mode: 'idle', seconds: 85, guest: false }
      ]
    })

    expect(cpuUsagePercent(prev, cur)).toBeNull()
  })

  it('时间间隔无效（相同或倒流）⇒ 返回 null', () => {
    const prev = makeSnapshot({ timeSeconds: 100 })
    const cur = makeSnapshot({ timeSeconds: 100 })

    expect(cpuUsagePercent(prev, cur)).toBeNull()
    expect(cpuUsagePercent(prev, makeSnapshot({ timeSeconds: 50 }))).toBeNull()
  })

  it('guest 那一族不计入使用率', () => {
    const prev = makeSnapshot({
      cpu: [
        { cpu: '0', mode: 'user', seconds: 10, guest: false },
        { cpu: '0', mode: 'idle', seconds: 90, guest: false }
      ]
    })

    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [
        { cpu: '0', mode: 'user', seconds: 10, guest: false },
        { cpu: '0', mode: 'idle', seconds: 90, guest: false },
        { cpu: '0', mode: 'guest', seconds: 500, guest: true },
        { cpu: '0', mode: 'guest_nice', seconds: 300, guest: true }
      ]
    })

    // 若把 guest 计进去，总增量会是 700，使用率会被算成「几乎全忙」
    expect(cpuUsagePercent(prev, cur)).toBeNull()
  })

  it('上一份采样里没有的 (核, mode) 被跳过（不猜）', () => {
    const prev = makeSnapshot({
      cpu: [{ cpu: '0', mode: 'idle', seconds: 100, guest: false }]
    })

    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [
        { cpu: '0', mode: 'idle', seconds: 110, guest: false },
        { cpu: '1', mode: 'user', seconds: 10, guest: false }
      ]
    })

    // 只按 idle 算：使用率 0
    expect(cpuUsagePercent(prev, cur)).toBeCloseTo(0, 5)
  })

  it('一条都匹配不上时返回 null', () => {
    const prev = makeSnapshot({ cpu: [{ cpu: '0', mode: 'idle', seconds: 100, guest: false }] })
    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [{ cpu: '1', mode: 'idle', seconds: 110, guest: false }]
    })

    expect(cpuUsagePercent(prev, cur)).toBeNull()
  })

  it('结果落在 0–100 之间', () => {
    const prev = makeSnapshot({
      cpu: [{ cpu: '0', mode: 'idle', seconds: 100, guest: false }]
    })

    const cur = makeSnapshot({
      timeSeconds: 115,
      cpu: [{ cpu: '0', mode: 'idle', seconds: 110, guest: false }]
    })

    // 全部增量都是空闲 ⇒ 使用率 0（不是 null：这一段确实测到了）
    expect(cpuUsagePercent(prev, cur)).toBe(0)
  })
})

describe('memoryUsageOf', () => {
  it('已用 = MemTotal − MemAvailable', () => {
    expect(memoryUsageOf(makeSnapshot())).toEqual({
      usedBytes: 600,
      totalBytes: 1000,
      percent: 60
    })
  })

  it('缺少 MemTotal 或 MemAvailable 时返回 null', () => {
    expect(
      memoryUsageOf(
        makeSnapshot({ memory: [{ key: 'MemTotal_bytes', value: 1000 }] })
      )
    ).toBeNull()

    expect(
      memoryUsageOf(
        makeSnapshot({ memory: [{ key: 'MemAvailable_bytes', value: 400 }] })
      )
    ).toBeNull()

    expect(memoryUsageOf(makeSnapshot({ memory: [] }))).toBeNull()
  })

  it('没有采样时返回 null', () => {
    expect(memoryUsageOf(null)).toBeNull()
  })

  it('总量为 0 或 available 大于 total 时返回 null（脏数据不显示负占用）', () => {
    expect(
      memoryUsageOf(
        makeSnapshot({
          memory: [
            { key: 'MemTotal_bytes', value: 0 },
            { key: 'MemAvailable_bytes', value: 0 }
          ]
        })
      )
    ).toBeNull()

    expect(
      memoryUsageOf(
        makeSnapshot({
          memory: [
            { key: 'MemTotal_bytes', value: 100 },
            { key: 'MemAvailable_bytes', value: 200 }
          ]
        })
      )
    ).toBeNull()
  })
})

describe('buildCpuSeries', () => {
  it('与采样序列等长，首点为 null（没有上一份无从相减）', () => {
    const history = [
      makeSnapshot({ timeSeconds: 100 }),
      makeSnapshot({
        timeSeconds: 115,
        cpu: [
          { cpu: '0', mode: 'user', seconds: 20, guest: false },
          { cpu: '0', mode: 'idle', seconds: 90, guest: false }
        ]
      })
    ]

    const series = buildCpuSeries(history)

    expect(series).toHaveLength(2)
    expect(series[0]?.value).toBeNull()
    expect(series[0]?.timeSeconds).toBe(100)
    expect(series[1]?.timeSeconds).toBe(115)
    // cur 里没有 system 这一项 ⇒ 跳过；总增量 = user 10 + idle 5 = 15，空闲增量 5
    // ⇒ (15 - 5) / 15 = 66.67%
    expect(series[1]?.value).toBeCloseTo((10 / 15) * 100, 5)
  })

  it('空序列返回空数组', () => {
    expect(buildCpuSeries([])).toEqual([])
  })
})

describe('buildMemorySeries', () => {
  it('逐点给出内存使用率，缺字段的点为 null', () => {
    const history = [
      makeSnapshot(),
      makeSnapshot({ memory: [{ key: 'MemTotal_bytes', value: 1000 }] })
    ]

    const series = buildMemorySeries(history)

    expect(series[0]?.value).toBe(60)
    expect(series[1]?.value).toBeNull()
  })
})

describe('buildLoadSeries', () => {
  it('取指定的那一条负载曲线', () => {
    const history = [makeSnapshot({ load1: 1, load5: 2, load15: 3 })]

    expect(buildLoadSeries(history, 'load1')[0]?.value).toBe(1)
    expect(buildLoadSeries(history, 'load5')[0]?.value).toBe(2)
    expect(buildLoadSeries(history, 'load15')[0]?.value).toBe(3)
  })

  it('非有限值视为缺失', () => {
    const history = [makeSnapshot({ load1: Number.NaN })]

    expect(buildLoadSeries(history, 'load1')[0]?.value).toBeNull()
  })
})

describe('evaluateHostMetrics', () => {
  const now = Date.parse('2026-12-08T02:00:00.000Z')

  it('主机离线优先于一切', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: 'boom',
      view: makeView(),
      connection: 'agent-direct',
      offline: true,
      now
    })

    expect(result.state).toBe('offline')
    // 离线时旧读数仍然保留（标明最后接收时间即可）
    expect(result.hasReadings).toBe(true)
  })

  it('有新鲜读数时是 ok', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView(),
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('ok')
    expect(result.hasReadings).toBe(true)
    expect(result.ageSeconds).toBe(0)
  })

  it('有读数但超过 45 秒没收到新样本 ⇒ stale（旧读数保留）', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView({ lastSeenAt: '2026-12-08T01:58:00.000Z' }),
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('stale')
    expect(result.hasReadings).toBe(true)
    expect(result.ageSeconds).toBe(120)
  })

  it('刚过 45 秒不算 stale（阈值是 45 秒）', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView({
        lastSeenAt: new Date(now - (STALE_AFTER_MS - 1000)).toISOString()
      }),
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('ok')
  })

  it('请求失败且没有任何读数 ⇒ failed', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: 'network',
      view: null,
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('failed')
    expect(result.hasReadings).toBe(false)
  })

  it('正在读取且没有任何读数 ⇒ loading', () => {
    const result = evaluateHostMetrics({
      loading: true,
      error: null,
      view: null,
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('loading')
  })

  it('Socket / TCP 主机 ⇒ needs-agent（这条路上永远不会有样本，不该让人等）', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView({ available: false, current: null, history: [] }),
      connection: 'docker',
      offline: false,
      now
    })

    expect(result.state).toBe('needs-agent')
  })

  it('Agent 主机但从未收到采样 ⇒ no-sample', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView({ available: false, current: null, history: [], lastSeenAt: null }),
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.state).toBe('no-sample')
    expect(result.lastSeenAt).toBeNull()
    expect(result.ageSeconds).toBeNull()
  })

  it('available=true 但 current 为 null 时不算有读数', () => {
    const result = evaluateHostMetrics({
      loading: false,
      error: null,
      view: makeView({ current: null }),
      connection: 'agent-direct',
      offline: false,
      now
    })

    expect(result.hasReadings).toBe(false)
    expect(result.state).toBe('no-sample')
  })
})

describe('formatSampleTime', () => {
  it('转成 HH:MM:SS 本地时间', () => {
    const seconds = 1_700_000_000
    const expected = new Date(seconds * 1000)

    const pad = (value: number): string => String(value).padStart(2, '0')
    const text = formatSampleTime(seconds)

    expect(text).toBe(
      `${pad(expected.getHours())}:${pad(expected.getMinutes())}:${pad(expected.getSeconds())}`
    )
  })

  it('非法输入返回空串', () => {
    expect(formatSampleTime(Number.NaN)).toBe('')
    expect(formatSampleTime(Number.POSITIVE_INFINITY)).toBe('')
  })
})

describe('formatByteRate', () => {
  it('按 1024 进制逐级升档', () => {
    expect(formatByteRate(512)).toBe('512 B/s')
    expect(formatByteRate(1024)).toBe('1.0 KiB/s')
    expect(formatByteRate(1024 * 1024)).toBe('1.0 MiB/s')
    expect(formatByteRate(1024 * 1024 * 1024)).toBe('1.0 GiB/s')
  })

  it('非法输入返回空串', () => {
    expect(formatByteRate(Number.NaN)).toBe('')
  })
})

describe('MISSING', () => {
  it('缺失值统一用破折号', () => {
    expect(MISSING).toBe('—')
  })
})

describe('formatPercent', () => {
  it('一位小数 + 百分号', () => {
    expect(formatPercent(23.456)).toBe('23.5%')
    expect(formatPercent(0)).toBe('0.0%')
    expect(formatPercent(100)).toBe('100.0%')
  })

  it('不可知时返回破折号（不是 0%）', () => {
    expect(formatPercent(null)).toBe('—')
    expect(formatPercent(undefined)).toBe('—')
    expect(formatPercent(Number.NaN)).toBe('—')
  })
})

describe('segmentSeries', () => {
  const point = (timeSeconds: number, value: number | null) => ({ timeSeconds, value })

  it('连续的点连成一段', () => {
    const segments = segmentSeries([
      point(100, 1),
      point(115, 2),
      point(130, 3)
    ])

    expect(segments).toHaveLength(1)
    expect(segments[0]).toHaveLength(3)
  })

  it('缺值处断开（null 点不入任何段）', () => {
    const segments = segmentSeries([
      point(100, 1),
      point(115, null),
      point(130, 3)
    ])

    expect(segments).toHaveLength(2)
    expect(segments[0]).toHaveLength(1)
    expect(segments[1]).toHaveLength(1)
  })

  it('时间跳变（漏采）处断开', () => {
    const segments = segmentSeries([
      point(100, 1),
      point(115, 2),
      point(115 + 600, 3),
      point(115 + 615, 4)
    ])

    expect(segments).toHaveLength(2)
    expect(segments[0]).toHaveLength(2)
    expect(segments[1]).toHaveLength(2)
  })

  it('间隔在阈值内不断开', () => {
    const segments = segmentSeries([point(100, 1), point(130, 2)], 40)

    expect(segments).toHaveLength(1)
  })

  it('空序列返回空数组', () => {
    expect(segmentSeries([])).toEqual([])
  })
})

describe('timeRangeOf', () => {
  it('取最早与最晚的时刻', () => {
    const range = timeRangeOf([
      { timeSeconds: 100, value: 1 },
      { timeSeconds: 300, value: 2 },
      { timeSeconds: 200, value: 3 }
    ])

    expect(range.start).toBe(100)
    expect(range.end).toBe(300)
  })

  it('空序列返回 null', () => {
    expect(timeRangeOf([])).toEqual({ start: null, end: null })
  })
})

/**
 * 磁盘使用率与网速（0.19.0）。
 *
 * 守的是同一条老规矩：**「不知道」必须是 `null`，不能是 0**。
 * 网速尤其危险——把「算不出速率」写成 0，用户会以为这台机器**没有流量**，
 * 而真相可能是「网卡计数器刚被重置」。
 */
describe('diskUsageOf', () => {
  it('取出容量口径与使用率', () => {
    const usage = diskUsageOf(
      makeSnapshot({
        disk: {
          path: '/var/lib/docker',
          totalBytes: 1000,
          usedBytes: 400,
          availableBytes: 600,
          usedPercent: 40
        }
      })
    )

    expect(usage?.path).toBe('/var/lib/docker')
    expect(usage?.percent).toBe(40)
  })

  it('没有磁盘数据时返回 null（不是 0%）', () => {
    expect(diskUsageOf(makeSnapshot())).toBeNull()
    expect(diskUsageOf(null)).toBeNull()
  })

  it('总量非法或使用率非有限值时返回 null（脏数据不显示）', () => {
    const bad = (disk: HostMetricsSnapshot['disk']): HostDiskUsage | null =>
      diskUsageOf(makeSnapshot({ disk }))

    expect(
      bad({ path: '/x', totalBytes: 0, usedBytes: 0, availableBytes: 0, usedPercent: 0 })
    ).toBeNull()
    expect(
      bad({
        path: '/x',
        totalBytes: 100,
        usedBytes: 10,
        availableBytes: 90,
        usedPercent: Number.NaN
      })
    ).toBeNull()
  })
})

describe('networkRxRateOf / networkTxRateOf', () => {
  it('取平台算好的速率', () => {
    const snapshot = makeSnapshot({
      networkRxBytesPerSecond: 1024,
      networkTxBytesPerSecond: 512
    })

    expect(networkRxRateOf(snapshot)).toBe(1024)
    expect(networkTxRateOf(snapshot)).toBe(512)
  })

  it('算不出速率时返回 null（**不是 0**）', () => {
    expect(networkRxRateOf(makeSnapshot())).toBeNull()
    expect(networkTxRateOf(makeSnapshot())).toBeNull()
    expect(networkRxRateOf(makeSnapshot({ networkRxBytesPerSecond: null }))).toBeNull()
  })
})

describe('buildDiskSeries / buildNetworkSeries', () => {
  it('与采样序列等长，缺项的点为 null（图表据此断线）', () => {
    const history = [
      makeSnapshot({
        timeSeconds: 100,
        disk: { path: '/x', totalBytes: 100, usedBytes: 10, availableBytes: 90, usedPercent: 10 }
      }),
      makeSnapshot({ timeSeconds: 115 }),
      makeSnapshot({
        timeSeconds: 130,
        disk: { path: '/x', totalBytes: 100, usedBytes: 30, availableBytes: 70, usedPercent: 30 },
        networkRxBytesPerSecond: 2048
      })
    ]

    expect(buildDiskSeries(history).map((point) => point.value)).toEqual([10, null, 30])
    expect(buildNetworkSeries(history, 'rx').map((point) => point.value)).toEqual([null, null, 2048])
    expect(buildNetworkSeries(history, 'tx').map((point) => point.value)).toEqual([null, null, null])
  })
})

describe('逐项状态、原因与帮助定位', () => {
  it('原因码翻成显式映射的 i18n key，不认识的返回 null（不猜）', () => {
    expect(metricReasonKey('not-mounted')).toBe('hostMetrics.reason.notMounted')
    expect(metricReasonKey('nope')).toBeNull()
    expect(metricReasonKey(null)).toBeNull()
  })

  it('处理办法与原因分开映射', () => {
    expect(metricReasonActionKey('agent-too-old')).toBe(
      'hostMetricsHelp.reasons.agentTooOld.action'
    )
    expect(metricReasonActionKey('nope')).toBeNull()
  })

  it('指标项与状态各自翻成 i18n key', () => {
    expect(metricItemKey('disk')).toBe('hostMetrics.item.disk')
    expect(metricItemKey('nope')).toBeNull()
    expect(metricStateKey('awaiting-sample')).toBe('hostMetrics.state.awaitingSample')
    expect(metricStateKey('nope')).toBeNull()
  })

  it('每一项都有对应的帮助章节锚点', () => {
    expect(metricHelpAnchor('disk')).toBe('#disk')
    expect(metricHelpAnchor('network')).toBe('#network')
    expect(metricHelpAnchor('cpu')).toBe('#collection')
    expect(metricHelpAnchor('nope')).toBeNull()
  })

  it('按项名取出该项的状态', () => {
    const items = [
      { item: 'cpu', state: 'ok', reason: null },
      { item: 'disk', state: 'missing', reason: 'not-mounted' }
    ]

    expect(metricItemStatusOf(items, 'disk')?.reason).toBe('not-mounted')
    expect(metricItemStatusOf(items, 'memory')).toBeNull()
    expect(metricItemStatusOf(null, 'disk')).toBeNull()
  })
})

describe('formatRate / formatRateShort', () => {
  it('速率按 1024 进制格式化', () => {
    expect(formatRate(1024)).toBe('1.0 KiB/s')
  })

  it('算不出来时返回破折号（不是 0 B/s）', () => {
    expect(formatRate(null)).toBe(MISSING)
    expect(formatRate(undefined)).toBe(MISSING)
    expect(formatRate(Number.NaN)).toBe(MISSING)
  })

  it('短格式用于纵轴刻度', () => {
    expect(formatRateShort(1024)).toBe('1.0K')
    expect(formatRateShort(512)).toBe('512B')
  })
})
