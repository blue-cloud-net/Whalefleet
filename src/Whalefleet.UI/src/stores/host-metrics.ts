import { defineStore } from 'pinia'
import { computed, ref } from 'vue'
import { getHostMetrics } from '@/api/host'
import { useHostStore } from '@/stores/host'
import {
  REFRESH_INTERVAL_MS,
  buildCpuSeries,
  buildDiskSeries,
  buildLoadSeries,
  buildMemorySeries,
  buildNetworkSeries,
  connectionKindOf,
  cpuUsagePercent,
  diskUsageOf,
  evaluateHostMetrics,
  memoryUsageOf,
  networkRxRateOf,
  networkTxRateOf,
  type HostDiskUsage,
  type HostMemoryUsage,
  type HostMetricsFreshness,
  type HostMetricsState
} from '@/utils/host-metrics'
import type { HostMetricsView } from '@/types/api'

/**
 * 时钟推进的间隔（毫秒）。
 *
 * 只为让「12 秒前更新」与「更新中断」这两个**随时间变化**的判断自己走动。
 * 5 秒足够细——「多久之前」本来就是个大致的说法。
 */
const CLOCK_INTERVAL_MS = 5_000

/**
 * 当前主机的宿主机指标状态（主机性能展示改造 · 第一阶段）。
 *
 * ## 为什么是 store 而不是组件内的 composable
 * 页脚、主机概览、主机状态页**三个地方**要读同一份数据，而它们的生命周期完全不同：
 * 页脚挂在应用外壳上（跨页面常驻），概览页与状态页是路由组件（进出即销毁）。
 * 若各自发请求，同一主机上会同时存在三条查询链——三个响应、三个可能不一致的时刻、
 * 三倍的带宽，而且「切主机时迟到响应覆盖新主机」这类竞态要修三遍。
 *
 * 因此这里做**按主机维护的单一查询链**：谁需要读就 `useHostMetricsStore()`，
 * 数据只有一份。
 *
 * ## 生命周期
 * - **进入主机 / 切换主机 / 标签恢复可见** → 立即查询一次；
 * - **可见期间** → 每 15 秒刷新一次；
 * - **标签隐藏** → 暂停轮询（浏览器会节流后台定时器，但请求本身也该停）；
 * - **离开主机** → 取消在途请求并清空状态。
 *
 * ## ⚠️ 请求代次（`requestSeq`）
 * 切换主机时，上一台主机的请求可能**仍在途中**。若不加代次校验，
 * 那份迟到响应会覆盖新主机已经取到的数据——症状是「刚切过去就看到上一台机器的读数」，
 * 而且它只在网络慢时出现，极难复现。代次递增 + 比对，是这类竞态的标准解法。
 *
 * ## ⚠️ 「停止更新」必须由**时间**判定，不能由请求成败判定
 * Agent 挂掉时，`POST /metrics` 仍然会成功返回——只是返回的是**旧样本**
 * （后端的环形缓冲还在，直到被 `Prune` 静默清理）。
 * 若新鲜度只看「请求有没有成功」，界面会一直显示一份停在几分钟前的数字，
 * 看上去一切正常。因此这里用一个**自己走动的时钟**（`now`）来算 age，
 * 让「更新中断」在没有任何请求失败的情况下也能浮现。
 */
export const useHostMetricsStore = defineStore('host-metrics', () => {
  /** 当前正在观察的主机（主机名）；空串表示未进入任何主机。 */
  const hostId = ref('')
  /** 指标视图（最近一次成功响应）。 */
  const view = ref<HostMetricsView | null>(null)
  /** 是否正在请求。 */
  const loading = ref(false)
  /** 最近一次请求的错误信息。 */
  const error = ref<string | null>(null)
  /** 请求代次；每次换主机或重试递增。 */
  const requestSeq = ref(0)
  /** 当前时刻（毫秒时间戳）；由时钟定时器推进。 */
  const now = ref(Date.now())
  /** 在途请求的中断器（用于取消）。 */
  let controller: AbortController | null = null
  /** 轮询定时器句柄。 */
  let timer: ReturnType<typeof setInterval> | null = null
  /** 时钟定时器句柄（推进 `now`，让「多久之前」与「是否停更」随时间变化）。 */
  let clockTimer: ReturnType<typeof setInterval> | null = null
  /** 可见性监听是否已挂上。 */
  let visibilityBound = false

  const host = useHostStore()

  /** 当前主机的连接方式（供图标与文案使用）。 */
  const connection = computed(() => connectionKindOf(host.currentHost))

  /** 主机是否离线。 */
  const offline = computed(() => host.currentHost?.status === 'offline')

  /** 新鲜度与状态判定。 */
  const freshness = computed<HostMetricsFreshness>(() =>
    evaluateHostMetrics({
      loading: loading.value,
      error: error.value,
      view: view.value,
      connection: connection.value,
      offline: offline.value,
      now: now.value
    })
  )

  /** 状态（新鲜度判定结果的状态位）。 */
  const state = computed<HostMetricsState>(() => freshness.value.state)

  /** 最近一次采样（`current`）。 */
  const current = computed(() => view.value?.current ?? null)

  /** 采样序列（旧 → 新）。 */
  const history = computed(() => view.value?.history ?? [])

  /** 是否有可展示的读数。 */
  const hasReadings = computed(() => freshness.value.hasReadings)

  /** CPU 使用率（相邻两份采样之差）；算不出时为 `null`。 */
  const cpuPercent = computed(() => {
    const series = view.value?.history ?? []

    return cpuUsagePercent(series[series.length - 2], series[series.length - 1])
  })

  /** 内存占用；字段缺失时为 `null`。 */
  const memory = computed<HostMemoryUsage | null>(() => memoryUsageOf(current.value))

  /** 三个平均负载；没有采样时为 `null`。 */
  const load = computed(() => {
    const snapshot = current.value
    if (!snapshot) return null

    return { load1: snapshot.load1, load5: snapshot.load5, load15: snapshot.load15 }
  })

  /** CPU 使用率序列（画曲线用）。 */
  const cpuSeries = computed(() => buildCpuSeries(history.value))

  /** 内存使用率序列。 */
  const memorySeries = computed(() => buildMemorySeries(history.value))

  /** 负载序列（1 分钟）。 */
  const loadSeries = computed(() => buildLoadSeries(history.value, 'load1'))

  /** 磁盘容量口径；没有磁盘数据时为 `null`。 */
  const disk = computed<HostDiskUsage | null>(() => diskUsageOf(current.value))

  /** 接收速率（字节/秒）；算不出来时为 `null`（**不是 0**）。 */
  const networkRxRate = computed(() => networkRxRateOf(current.value))

  /** 发送速率（字节/秒）；算不出来时为 `null`（**不是 0**）。 */
  const networkTxRate = computed(() => networkTxRateOf(current.value))

  /** 磁盘使用率序列。 */
  const diskSeries = computed(() => buildDiskSeries(history.value))

  /** 接收速率序列。 */
  const networkRxSeries = computed(() => buildNetworkSeries(history.value, 'rx'))

  /** 发送速率序列。 */
  const networkTxSeries = computed(() => buildNetworkSeries(history.value, 'tx'))

  /** 逐项状态与原因码（来自后端；旧采样没有时为 `null`）。 */
  const items = computed(() => view.value?.items ?? null)

  /** 采集来源（`platform-local` / `agent-direct` / `agent-edge`）。 */
  const source = computed(() => view.value?.source ?? null)

  /** 采集范围（被测磁盘路径与参与聚合的网卡名）。 */
  const scope = computed(() => view.value?.scope ?? null)

  /**
   * 发起一次查询。
   *
   * @param target 目标主机名。
   */
  async function fetchOnce(target: string): Promise<void> {
    const seq = ++requestSeq.value

    controller?.abort()
    controller = new AbortController()

    loading.value = true

    try {
      const result = await getHostMetrics(target, controller.signal)

      // ⚠️ 迟到响应：代次不匹配说明期间已经换过主机（或重试过），
      // 这份数据属于旧上下文，直接丢弃——**不要写进 store**。
      if (seq !== requestSeq.value) return

      view.value = result
      error.value = null
    } catch (err) {
      if (seq !== requestSeq.value) return

      // 取消不是错误：它是「我们主动不要这份响应了」。
      if (err instanceof Error && err.name === 'AbortError') return

      error.value = err instanceof Error ? err.message : String(err)

      // ⚠️ **保留旧读数**：请求失败时把已有数据显示出来（降级），
      // 而不是清空成一片「—」。丢数据的代价远大于显示旧值的代价。
    } finally {
      if (seq === requestSeq.value) loading.value = false
    }
  }

  /**
   * 切换到某台主机：清空旧主机的数据并立即查询一次。
   *
   * @param target 目标主机名。
   */
  function switchTo(target: string): void {
    if (hostId.value === target) return

    hostId.value = target

    // 换主机 ⇒ 旧读数立即作废。留着上一台机器的数字比空白更危险。
    view.value = null
    error.value = null
    loading.value = false

    // 代次递增 ⇒ 在途的旧请求即使回来也会被丢弃。
    requestSeq.value += 1

    void fetchOnce(target)
  }

  /** 停止轮询并清空状态（离开主机作用域）。 */
  function stop(): void {
    stopTimer()

    if (clockTimer !== null) {
      clearInterval(clockTimer)
      clockTimer = null
    }

    controller?.abort()
    controller = null

    // 再递增一次：让在途请求的响应被丢弃。
    requestSeq.value += 1

    hostId.value = ''
    view.value = null
    error.value = null
    loading.value = false
  }

  /** 手动重试（失败态下界面给的入口）。 */
  async function retry(): Promise<void> {
    if (!hostId.value) return

    await fetchOnce(hostId.value)
  }

  /**
   * 标签可见性变化：恢复可见时立即刷新一次**并重建轮询定时器**。
   *
   * ⚠️ **切回前台必须重建定时器**（与容器占用 store 的 M19 修复同一口径）：
   * 隐藏时我们把定时器清掉了，而**只补一次请求**的话，切回前台之后轮询就
   * 永远不会恢复——页面停在那一帧的数字上，直到用户手动刷新。
   * <br/>
   * 症状极具迷惑性：**页面看上去一切正常**（有数据、不报错、不空白），
   * 只是数字再也不动了。而页脚的「更新中断 · 最后收到 N 秒前」会随着
   * 那个自己走动的时钟一路往上涨（N 无上限）——用户看到的就是
   * 「明明刚切回来，却说 150 秒前收到的数据」。
   */
  function onVisibilityChange(): void {
    if (typeof document === 'undefined') return

    if (document.visibilityState === 'visible') {
      // 恢复可见 ⇒ 重建定时器（**先重建，再取数**：否则这一次取数就是
      // 「最后一次」，后面的周期一个都不会来）。
      startTimer()

      // 再补一次（离开期间的数据可能已经过期）。
      if (hostId.value) void fetchOnce(hostId.value)

      return
    }

    // 隐藏 ⇒ 停掉轮询；回来时再补。
    stopTimer()
  }

  /**
   * 停掉轮询定时器。
   */
  function stopTimer(): void {
    if (timer !== null) {
      clearInterval(timer)
      timer = null
    }
  }

  /**
   * 按当前间隔重建轮询定时器。
   *
   * ⚠️ **幂等**：已有定时器时直接返回——切回前台可能被触发多次
   * （`visibilitychange` 与路由进入各一次），重建两次会变成两条轮询链，
   * 请求频率翻倍。
   */
  function startTimer(): void {
    if (timer !== null) return

    timer = setInterval(() => {
      // 标签隐藏时不再发请求：后台轮询既没用又费电。
      if (typeof document !== 'undefined' && document.visibilityState !== 'visible') return

      if (hostId.value) void fetchOnce(hostId.value)
    }, REFRESH_INTERVAL_MS)
  }

  /**
   * 开始观察某台主机（进入主机作用域）。
   *
   * @param target 目标主机名。
   */
  function start(target: string): void {
    if (!target) {
      stop()
      return
    }

    switchTo(target)

    if (!visibilityBound && typeof document !== 'undefined') {
      document.addEventListener('visibilitychange', onVisibilityChange)
      visibilityBound = true
    }

    startTimer()

    // 时钟：让「12 秒前更新」与「更新中断」随时间自己走，
    // 而不是只在请求返回的那一刻才算一次。
    if (clockTimer === null) {
      clockTimer = setInterval(() => {
        now.value = Date.now()
      }, CLOCK_INTERVAL_MS)
    }
  }

  return {
    hostId,
    view,
    loading,
    error,
    connection,
    offline,
    freshness,
    state,
    current,
    history,
    hasReadings,
    cpuPercent,
    memory,
    load,
    cpuSeries,
    memorySeries,
    loadSeries,
    disk,
    networkRxRate,
    networkTxRate,
    diskSeries,
    networkRxSeries,
    networkTxSeries,
    items,
    source,
    scope,
    start,
    stop,
    retry
  }
})
