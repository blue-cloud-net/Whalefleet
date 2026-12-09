import { defineStore } from 'pinia'
import { ref } from 'vue'
import { getContainerUsage } from '@/api/container'
import { REFRESH_INTERVAL_MS } from '@/utils/host-metrics'
import type { ContainerUsageResult } from '@/types/api'

/**
 * 当前主机的**容器占用**状态（0.19.0 容器使用状态页）。
 *
 * ## 为什么自己轮询而不用 Hub
 * 实时通道每连接最多订阅 20 个容器（`Realtime:MaxStatsSubscriptionsPerConnection`），
 * 而占用页要的是**整台机器**的容器排名 ⇒ 前端逐个订阅撑不起一张表。
 * 服务端已经把聚合做好了（`POST /api/v1/hosts/{hostId}/containers/usage`），
 * 前端只轮询这一个聚合结果。
 *
 * ## 生命周期
 * - **进入「容器占用」页签** → 立即查询一次；
 * - **可见期间** → 每 15 秒刷新一次；
 * - **标签隐藏** → 暂停轮询（浏览器会节流后台定时器，但请求本身也该停）；
 * - **离开页签** → 取消在途请求并清空状态。
 *
 * ## ⚠️ 请求代次（`requestSeq`）
 * 与宿主指标 store 同理：切换主机时，上一台主机的请求可能仍在途中。
 * 不加代次校验，那份迟到响应会覆盖新主机已经取到的数据。
 */
export const useContainerUsageStore = defineStore('container-usage', () => {
  /** 当前正在观察的主机（主机名）；空串表示未观察任何主机。 */
  const hostId = ref('')
  /** 最近一次成功响应。 */
  const usage = ref<ContainerUsageResult | null>(null)
  /** 是否正在请求。 */
  const loading = ref(false)
  /** 最近一次请求的错误信息。 */
  const error = ref<string | null>(null)
  /** 请求代次；每次换主机或重试递增。 */
  const requestSeq = ref(0)
  /** 在途请求的中断器。 */
  let controller: AbortController | null = null
  /** 轮询定时器句柄。 */
  let timer: ReturnType<typeof setInterval> | null = null
  /** 是否已绑定可见性事件。 */
  let visibilityBound = false

  /**
   * 拉一次占用快照。
   *
   * @param target 目标主机名。
   */
  async function fetchOnce(target: string): Promise<void> {
    const seq = ++requestSeq.value

    controller?.abort()
    controller = new AbortController()

    loading.value = true

    try {
      const result = await getContainerUsage(target, controller.signal)

      // 迟到响应：代次不匹配说明期间已经换过主机（或重试过），这份数据属于旧上下文。
      if (seq !== requestSeq.value) return

      usage.value = result
      error.value = null
    } catch (err) {
      if (seq !== requestSeq.value) return

      // 取消不是错误：它是「我们主动不要这份响应了」。
      if (err instanceof Error && err.name === 'AbortError') return

      error.value = err instanceof Error ? err.message : String(err)

      // ⚠️ **保留旧快照**：请求失败时把已有数据继续显示（降级），而不是清空。
    } finally {
      if (seq === requestSeq.value) loading.value = false
    }
  }

  /**
   * 切换到另一台主机。
   *
   * @param target 目标主机名。
   */
  function switchTo(target: string): void {
    if (hostId.value === target) return

    hostId.value = target

    // 换主机 ⇒ 旧快照立即作废。留着上一台机器的数字比空白更危险。
    usage.value = null
    error.value = null
    loading.value = false

    // 代次递增 ⇒ 在途的旧请求即使回来也会被丢弃。
    requestSeq.value += 1

    void fetchOnce(target)
  }

  /** 停止轮询并清空状态（离开页签）。 */
  function stop(): void {
    if (timer !== null) {
      clearInterval(timer)
      timer = null
    }

    controller?.abort()
    controller = null

    // 再递增一次：让在途请求的响应被丢弃。
    requestSeq.value += 1

    hostId.value = ''
    usage.value = null
    error.value = null
    loading.value = false
  }

  /** 手动重试（失败态下界面给的入口）。 */
  async function retry(): Promise<void> {
    if (!hostId.value) return

    await fetchOnce(hostId.value)
  }

  /** 标签可见性变化：恢复可见时立即刷新一次。 */
  function onVisibilityChange(): void {
    if (typeof document === 'undefined') return

    if (document.visibilityState === 'visible') {
      if (hostId.value) void fetchOnce(hostId.value)

      return
    }

    // 隐藏 ⇒ 停掉轮询；回来时再补。
    if (timer !== null) {
      clearInterval(timer)
      timer = null
    }
  }

  /**
   * 开始观察某台主机。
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

    if (timer === null) {
      timer = setInterval(() => {
        // 标签隐藏时不再发请求：后台轮询既没用又费电。
        if (typeof document !== 'undefined' && document.visibilityState !== 'visible') return

        if (hostId.value) void fetchOnce(hostId.value)
      }, REFRESH_INTERVAL_MS)
    }
  }

  return {
    hostId,
    usage,
    loading,
    error,
    start,
    stop,
    retry
  }
})
