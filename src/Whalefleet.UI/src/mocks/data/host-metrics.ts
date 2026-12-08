import type { HostCpuSample, HostMemorySample, HostMetricsSnapshot, HostMetricsView } from '@/types/api'

/**
 * mock 用宿主机指标夹具（主机性能展示改造 · 第一阶段）。
 *
 * ## 为什么要有这份数据
 * 后端的 `POST /api/v1/hosts/{hostId}/metrics` 依赖 **Agent 上报**，
 * 而 mock 模式下的三台默认主机都是 Socket / TCP 连接——**那条路上永远不会有样本**。
 * 于是 mock 模式下页脚永远显示「宿主机性能指标需要 Agent」，
 * 趋势图、暂停、键盘读点这些真正要做的东西一条都验不到。
 *
 * 因此这里提供一份**合成的采样序列**：它不是随手编的随机数，而是按
 * 后端 Agent 的口径造的（累计 CPU 时间、guest 那一族、`MemTotal`/`MemAvailable`），
 * 前端算出来的使用率与真实数据同构。
 *
 * ## 造出来的数据要能触发哪些分支
 * - `agent-01`：60 点完整序列 → 曲线、差分使用率、最新鲜度；
 * - `edge-01`：**只有 1 点** → 「单点采样」：CPU 使用率全部为空（没有上一份可减），
 *   但内存仍有值——这正是设计文档要求的「单独缺失的指标显示 `—`」；
 * - `agent-stale`：序列停在 90 秒前 → 「更新中断 · 最后收到 1 分钟前」；
 * - Socket / TCP 主机：完全没有样本 → 「宿主机性能指标需要 Agent」。
 */

/** 采样间隔（秒）。与后端 Agent 的上报周期一致。 */
export const MOCK_METRICS_INTERVAL_SECONDS = 15

/** 合成时假设的核心数。 */
const CORE_COUNT = 4

/** 内存总量：64 GiB。 */
const MEMORY_TOTAL_BYTES = 68_719_476_736

/** 参与累计的 mode（不含 guest 那一族——那两族单独造）。 */
const BUSY_MODES = ['user', 'nice', 'system', 'iowait', 'irq', 'softirq', 'steal'] as const

/**
 * guest 那一族：虚拟机时间。
 *
 * ⚠️ **mode 名与普通 mode 重叠**（都是 `user` / `nice`），
 * 区分它们的是 `guest` 标志位——这与 Agent 的口径完全一致
 * （见 `ProcMetricsParser.ParseCpuTimes`：扣减后的 user/nice 之外，
 * 另出一族 `node_cpu_guest_seconds_total`，mode 沿用 user / nice）。
 *
 * 因此这两族的累计量必须**分开记**：共用一个累加器会让普通 user 的计数
 * 混进虚拟机时间，前端差分出来的使用率就偏高了。
 */
const GUEST_MODES = ['user', 'nice'] as const

/**
 * 由主机名与下标派生一个**稳定**的伪随机值（0–1）。
 *
 * 用哈希而不是 `Math.random()`：夹具必须是可复现的——
 * 否则每次刷新页面曲线都不一样，截图对不上，而且没法写断言。
 *
 * @param seed 种子（主机名）。
 * @param index 下标。
 * @returns 0–1 之间的稳定值。
 */
function pseudoRandom(seed: string, index: number): number {
  let hash = 2166136261

  const key = `${seed}:${index}`

  for (let i = 0; i < key.length; i += 1) {
    hash ^= key.charCodeAt(i)
    hash = Math.imul(hash, 16777619)
  }

  return (hash >>> 0) / 4294967296
}

/** 一台主机的指标「剧本」：造多少点、最后一次接收距今多久。 */
export interface MockHostMetricsProfile {
  /** 采样点数。 */
  points: number
  /** 最后一次接收距今的秒数；`null` = 刚刚收到（新鲜）。 */
  staleSeconds: number | null
}

/**
 * 各台主机的剧本。
 *
 * 键是**主机 id**（与 `MOCK_HOSTS_WITH_AGENT` 里的 id 一致）。
 */
export const MOCK_HOST_METRICS_PROFILES: Record<string, MockHostMetricsProfile> = {
  // 正常采样：60 点（后端环形缓冲的上限）
  'agent-01': { points: 60, staleSeconds: null },
  // 单点采样：只有 1 点 ⇒ CPU 使用率无从相减，全部留空
  'edge-01': { points: 1, staleSeconds: null },
  // 断采：序列停在 90 秒前 ⇒ 超过 45 秒阈值 ⇒ 「更新中断」
  'agent-stale': { points: 30, staleSeconds: 90 }
}

/**
 * 造一段采样序列。
 *
 * @param seed 种子（主机名）。
 * @param points 采样点数。
 * @param endTimeSeconds 最后一个采样的时刻（Unix 秒）。
 * @returns 采样序列（旧 → 新）。
 */
function buildHistory(
  seed: string,
  points: number,
  endTimeSeconds: number
): HostMetricsSnapshot[] {
  const history: HostMetricsSnapshot[] = []

  // 各 (核, mode) 的累计秒数。跨采样累加，保证单调递增（真实计数就是这样的）。
  const cumulative = new Map<string, number>()

  // guest 那一族**单独记**：mode 名与普通 mode 重叠，共用累加器会把虚拟机时间
  // 混进普通 user / nice 的计数里。
  const guestCumulative = new Map<string, number>()

  const key = (cpu: string, mode: string): string => `${cpu}|${mode}`

  for (let index = 0; index < points; index += 1) {
    const timeSeconds = endTimeSeconds - (points - 1 - index) * MOCK_METRICS_INTERVAL_SECONDS

    const cpu: HostCpuSample[] = []

    // 整机的忙碌比例（这一段里的机器有多忙）：0.12 – 0.46 之间起伏。
    // 各核围绕它小幅波动，负载再由它派生——这样「负载」与「CPU 使用率」讲的是同一件事。
    const machineBusy = 0.12 + 0.34 * pseudoRandom(seed, index * 16)

    for (let core = 0; core < CORE_COUNT; core += 1) {
      const coreName = String(core)

      // 这一段里该核的忙碌比例（围绕整机值小幅波动）。
      const busy = Math.min(0.95, Math.max(0.02, machineBusy + 0.06 * (pseudoRandom(seed, index * 16 + core) - 0.5)))
      const busySeconds = MOCK_METRICS_INTERVAL_SECONDS * busy
      const idleSeconds = MOCK_METRICS_INTERVAL_SECONDS - busySeconds

      // 忙碌时间按固定权重分摊到各 mode：user 占大头，其余少量。
      const weights = BUSY_MODES.map((_, modeIndex) =>
        modeIndex === 0 ? 0.72 : 0.28 / (BUSY_MODES.length - 1)
      )

      for (const [modeIndex, mode] of BUSY_MODES.entries()) {
        const k = key(coreName, mode)
        const next = (cumulative.get(k) ?? 0) + busySeconds * (weights[modeIndex] ?? 0)
        cumulative.set(k, next)

        cpu.push({ cpu: coreName, mode, seconds: next, guest: false })
      }

      const idleKey = key(coreName, 'idle')
      const nextIdle = (cumulative.get(idleKey) ?? 0) + idleSeconds
      cumulative.set(idleKey, nextIdle)

      cpu.push({ cpu: coreName, mode: 'idle', seconds: nextIdle, guest: false })

      // guest 那一族：也在增长，但**不计入**宿主机使用率。
      for (const mode of GUEST_MODES) {
        const k = key(coreName, mode)
        const next = (guestCumulative.get(k) ?? 0) + pseudoRandom(seed, index * 64 + core) * 0.4
        guestCumulative.set(k, next)

        cpu.push({ cpu: coreName, mode, seconds: next, guest: true })
      }
    }

    // 内存：已用比例在 0.38 – 0.52 之间缓慢起伏。
    const usedRatio = 0.38 + 0.14 * pseudoRandom(seed, index * 8 + 3)

    const memory: HostMemorySample[] = [
      { key: 'MemTotal_bytes', value: MEMORY_TOTAL_BYTES },
      { key: 'MemAvailable_bytes', value: MEMORY_TOTAL_BYTES * (1 - usedRatio) },
      { key: 'MemFree_bytes', value: MEMORY_TOTAL_BYTES * (1 - usedRatio) * 0.35 }
    ]

    // 负载：与忙碌比例同向，但带一点滞后（1 分钟值高于 15 分钟值）。
    const loadBase = machineBusy * CORE_COUNT
    const load1 = Number((loadBase * (0.95 + 0.1 * pseudoRandom(seed, index * 4 + 1))).toFixed(3))
    const load5 = Number((loadBase * 0.92).toFixed(3))
    const load15 = Number((loadBase * 0.84).toFixed(3))

    history.push({
      load1,
      load5,
      load15,
      // 启动时间：固定在三天前 ⇒ 不触发「重启 ⇒ 使用率留空」的分支
      bootTimeSeconds: 1_700_000_000,
      timeSeconds,
      cpu,
      memory
    })
  }

  return history
}

/**
 * 造一台主机的指标视图。
 *
 * @param hostId 主机 id（同时是伪随机种子）。
 * @param now 当前时刻（Unix 秒）。
 * @returns 指标视图。
 */
export function buildMockMetricsView(hostId: string, now: number): HostMetricsView {
  const profile = MOCK_HOST_METRICS_PROFILES[hostId] ?? {
    points: 60,
    staleSeconds: null
  }

  // 断采时，整段序列都停在「最后一次接收」的那一刻之前。
  const offset = profile.staleSeconds ?? 0
  const endTimeSeconds = now - offset

  const history = buildHistory(hostId, profile.points, endTimeSeconds)
  const current = history[history.length - 1] ?? null

  return {
    available: current !== null,
    lastSeenAt: new Date(now * 1000 - offset * 1000).toISOString(),
    current,
    history
  }
}

/**
 * 一台**没有 Agent** 的主机的指标视图。
 *
 * Socket / TCP 连接的主机不会有宿主机采样——这条路上永远不会有数据，
 * 因此返回「不可用」，而不是返回一套全 0 的读数。
 *
 * @returns 指标视图（不可用）。
 */
export function buildEmptyMetricsView(): HostMetricsView {
  return {
    available: false,
    lastSeenAt: null,
    current: null,
    history: []
  }
}
