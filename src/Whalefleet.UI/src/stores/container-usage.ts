import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { getContainerUsage } from '@/api/container'
import { usePreferencesStore } from '@/stores/preferences'
import {
  mergeUsageHistory,
  normalizeRefreshSetting,
  type UsageRefreshSetting
} from '@/utils/container-usage'
import type {
  ContainerUsageHistory,
  ContainerUsageRequest,
  ContainerUsageResult
} from '@/types/api'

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
 * - **可见期间** → 按当前档位（默认 15 秒）刷新；
 * - **标签隐藏** → 暂停轮询（浏览器会节流后台定时器，但请求本身也该停）；
 * - **离开页签** → 取消在途请求并清空状态。
 *
 * ## ⚠️ 请求代次（`requestSeq`）
 * 与宿主指标 store 同理：切换主机时，上一台主机的请求可能仍在途中。
 * 不加代次校验，那份迟到响应会覆盖新主机已经取到的数据。
 */
export const useContainerUsageStore = defineStore('container-usage', () => {
  const preferences = usePreferencesStore()

  /** 当前正在观察的主机（主机名）；空串表示未观察任何主机。 */
  const hostId = ref('')
  /** 最近一次成功响应（服务端的原始快照）。 */
  const snapshot = ref<ContainerUsageResult | null>(null)

  /**
   * 客户端累积的短历史（按容器分组）。
   *
   * ⚠️ **用 `shallowRef` 而不是 `ref`**：里面的采样点成千上万个，
   * 深响应式会把它们逐个包成代理——纯属浪费。
   * 累积是**整体替换**的（每次合并出一个新 Map），浅层引用足够触发更新。
   */
  const historyCache = shallowRef<ContainerUsageHistory[]>([])

  /**
   * 对外的占用快照：**服务端的值 + 客户端累积的历史**。
   *
   * ⚠️ **为什么要自己攒历史**：服务端的环形缓冲只保留最近 60 个采样点，
   * 而默认刷新档位是 15 秒 ⇒ 每次刷新窗口的四分之一就换了，
   * 直接画那张图，曲线每 15 秒整体滑一截——用户看到的就是「图在抖」。
   */
  const usage = computed<ContainerUsageResult | null>(() => {
    const current = snapshot.value
    if (!current) return null

    // 只保留**当前结果里**的容器的历史：
    // 筛选变了、容器不可见了，它的曲线就不该还挂在图上。
    const visible = new Set(current.containers.map((entry) => entry.containerId))
    const history = historyCache.value.filter((group) => visible.has(group.containerId))

    return { ...current, history }
  })
  /** 是否正在请求。 */
  const loading = ref(false)
  /** 最近一次请求的错误信息。 */
  const error = ref<string | null>(null)
  /** 最近一次成功更新的时刻（ISO 8601）。 */
  const lastUpdatedAt = ref<string | null>(null)
  /** 请求代次；每次换主机或重试递增。 */
  const requestSeq = ref(0)

  /** 关键字筛选。 */
  const search = ref('')
  /** Docker 标签筛选。 */
  const label = ref('')
  /** 勾选的容器标识（表格与图表共享同一份选区）。 */
  const selectedIds = ref<string[]>([])
  /** 图表模式：当前对比 / 短时趋势。 */
  const chartMode = ref<'current' | 'trend'>('current')

  /**
   * 刷新档位。
   *
   * ⚠️ **`null` 是「暂停」**，不是「未设置」——两者必须能区分开，
   * 否则用户的暂停会在刷新页面后悄悄变回 15 秒轮询。
   */
  const refreshSetting = ref<UsageRefreshSetting>(
    normalizeRefreshSetting(preferences.containerUsageRefreshSeconds)
  )

  /** 在途请求的中断器。 */
  let controller: AbortController | null = null
  /** 轮询定时器句柄。 */
  let timer: ReturnType<typeof setInterval> | null = null
  /** 是否已绑定可见性事件。 */
  let visibilityBound = false

  /** 已勾选的容器数。 */
  const selectedCount = computed(() => selectedIds.value.length)

  /** 页面是否可见。 */
  function isVisible(): boolean {
    if (typeof document === 'undefined') return true

    return document.visibilityState === 'visible'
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
   * 按当前档位重建轮询定时器。
   *
   * ⚠️ **每次都先停后建**：档位变了、标签切回来了，都走这里——
   * 旧定时器必须先清掉，否则会出现「两个定时器同时在跑」，
   * 请求频率直接翻倍，而界面上看不出任何异常。
   */
  function startTimer(): void {
    stopTimer()

    const seconds = refreshSetting.value
    if (seconds === null) return

    timer = setInterval(() => {
      // 标签隐藏时不再发请求：后台轮询既没用又费电。
      if (!isVisible()) return
      if (hostId.value) void fetchOnce(hostId.value)
    }, seconds * 1000)
  }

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
      const result = await getContainerUsage(target, buildRequest(), controller.signal)

      // 迟到响应：代次不匹配说明期间已经换过主机（或重试过），这份数据属于旧上下文。
      if (seq !== requestSeq.value) return

      snapshot.value = result
      error.value = null
      lastUpdatedAt.value = new Date().toISOString()

      // 历史并进客户端累积的窗口（服务端只给最近一段）。
      historyCache.value = mergeUsageHistory(historyCache.value, result.history)

      pruneSelection(result)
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
   * 组装请求体。
   *
   * @returns 请求体；没有条件时返回 `undefined`（⇒ **不带请求体**）。
   *
   * ⚠️ **没有条件时不发请求体**：这个端点历史上就是「无 Body 的 POST」，
   * 空请求体是最常见也最省事的那条路径。
   */
  function buildRequest(): ContainerUsageRequest | undefined {
    const body: ContainerUsageRequest = {}
    let hasBody = false

    const trimmedSearch = search.value.trim()
    if (trimmedSearch) {
      body.search = trimmedSearch
      hasBody = true
    }

    const trimmedLabel = label.value.trim()
    if (trimmedLabel) {
      body.label = trimmedLabel
      hasBody = true
    }

    // ⚠️ **只有趋势视图才请求历史**：当前对比用的是快照里已有的值，
    // 没必要把一分钟的缓冲也捎回来。
    if (chartMode.value === 'trend') {
      if (selectedIds.value.length > 0) {
        // 点名：选区就是「比较范围」。
        body.historyContainerIds = [...selectedIds.value]
      } else {
        // 未勾选 ⇒ **默认画全部容器**（用户明确的口径）。
        // 用一个显式开关而不是「空列表」——空列表的含义是「不请求历史」。
        body.historyAllContainers = true
      }

      hasBody = true
    }

    return hasBody ? body : undefined
  }

  /**
   * 剔除已经不该再被选中的容器。
   *
   * @param result 最新快照。
   *
   * ⚠️ **只在请求成功时做**：短暂失败时要保留选区并提示数据可能过期，
   * 否则一次网络抖动就把用户的勾选全清了。
   */
  function pruneSelection(result: ContainerUsageResult): void {
    if (selectedIds.value.length === 0) return

    const valid = new Set(result.containers.map((entry) => entry.containerId))
    const next = selectedIds.value.filter((id) => valid.has(id))

    if (next.length !== selectedIds.value.length) {
      selectedIds.value = next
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
    snapshot.value = null
    // 累积的历史也一并作废：那是上一台机器的曲线。
    historyCache.value = []
    error.value = null
    loading.value = false
    lastUpdatedAt.value = null

    // 选区按「主机 + 容器 ID」记录 ⇒ 换主机时必须清空。
    selectedIds.value = []

    // 代次递增 ⇒ 在途的旧请求即使回来也会被丢弃。
    requestSeq.value += 1

    void fetchOnce(target)
  }

  /** 停止轮询并清空状态（离开页签）。 */
  function stop(): void {
    stopTimer()

    controller?.abort()
    controller = null

    // 再递增一次：让在途请求的响应被丢弃。
    requestSeq.value += 1

    hostId.value = ''
    snapshot.value = null
    historyCache.value = []
    error.value = null
    loading.value = false
    lastUpdatedAt.value = null
    selectedIds.value = []
  }

  /** 手动重试（失败态下界面给的入口）。 */
  async function retry(): Promise<void> {
    if (!hostId.value) return

    await fetchOnce(hostId.value)
  }

  /**
   * 手动刷新（不等轮询档位）。
   */
  async function refreshNow(): Promise<void> {
    if (!hostId.value) return

    await fetchOnce(hostId.value)
  }

  /**
   * 设置刷新档位。
   *
   * @param seconds 档位（秒）；`null` 表示暂停。
   */
  function setRefreshSetting(seconds: UsageRefreshSetting): void {
    const next = normalizeRefreshSetting(seconds)

    refreshSetting.value = next
    preferences.setContainerUsageRefreshSeconds(next)

    if (!hostId.value) return

    if (next === null) {
      // 暂停：停掉自动取数，但**保留手动刷新**。
      stopTimer()

      return
    }

    startTimer()

    // 切到自动档位时立即取数一次：用户刚改完档位就在等下一次自动刷新，
    // 等一个完整周期（最长 60 秒）才看到变化，体感就是「没反应」。
    if (isVisible()) void fetchOnce(hostId.value)
  }

  /**
   * 设置筛选条件。
   *
   * @param nextSearch 关键字。
   * @param nextLabel Docker 标签。
   */
  function setFilters(nextSearch: string, nextLabel: string): void {
    if (search.value === nextSearch && label.value === nextLabel) return

    search.value = nextSearch
    label.value = nextLabel

    // ⚠️ **换筛选 ⇒ 选区清空**：选区是「比较范围」，
    // 而筛选一变，上一批勾选的对象多半已经不在结果里了。
    selectedIds.value = []

    // 累积的历史也清掉：筛选换了之后，旧曲线的采样范围已经不对了。
    historyCache.value = []

    if (hostId.value) void fetchOnce(hostId.value)
  }

  /**
   * 切换图表模式。
   *
   * @param mode 当前对比 / 短时趋势。
   */
  function setChartMode(mode: 'current' | 'trend'): void {
    if (chartMode.value === mode) return

    chartMode.value = mode

    // 趋势视图要多一份历史 ⇒ 重新取数。
    if (hostId.value) void fetchOnce(hostId.value)
  }

  /**
   * 用一份完整的选区替换当前选区。
   *
   * @param containerIds 新的选区。
   *
   * ⚠️ **替换而不是增删**：表格的「全选」复选框与图表的多选框，
   * 都会一次性给出**完整的**选区。用增删语义的话，
   * 「取消全选」会被当成「取消勾选了 N 个」，多选框里会剩下别的容器。
   */
  function setSelection(containerIds: readonly string[]): void {
    const next = [...new Set(containerIds)]

    if (
      next.length === selectedIds.value.length &&
      next.every((id, index) => id === selectedIds.value[index])
    ) {
      return
    }

    selectedIds.value = next

    // 趋势视图的历史是**按勾选**取的 ⇒ 选区变了要重新取数。
    if (chartMode.value === 'trend' && hostId.value) void fetchOnce(hostId.value)
  }

  /**
   * 勾选 / 取消勾选一个容器。
   *
   * @param containerId 容器标识。
   * @param checked 是否勾选。
   */
  function setSelected(containerId: string, checked: boolean): void {
    const current = selectedIds.value
    const exists = current.includes(containerId)

    if (checked === exists) return

    setSelection(checked ? [...current, containerId] : current.filter((id) => id !== containerId))
  }

  /**
   * 全选 / 全不选当前结果。
   *
   * @param containerIds 当前结果的容器标识。
   * @param checked 是否全选。
   */
  function setAllSelected(containerIds: readonly string[], checked: boolean): void {
    setSelection(checked ? containerIds : [])
  }

  /** 清空选区。 */
  function clearSelection(): void {
    if (selectedIds.value.length === 0) return

    selectedIds.value = []

    if (chartMode.value === 'trend' && hostId.value) void fetchOnce(hostId.value)
  }

  /**
   * 标签可见性变化：恢复可见时立即刷新并**恢复轮询**。
   *
   * ⚠️ **这里必须重建定时器**（M19）：
   * 隐藏时我们把定时器清掉了，而**只补一次请求**的话，
   * 切回前台之后轮询就永远不会恢复了——页面停在那一帧的数字上，
   * 直到用户手动刷新。症状是「切回标签页后数据不动了」，
   * 而看上去一切正常（没有报错、没有空数据）。
   */
  function onVisibilityChange(): void {
    if (typeof document === 'undefined') return

    if (document.visibilityState === 'visible') {
      if (!hostId.value) return

      // 重建定时器（暂停档位下它什么也不做）⇒ 回到前台后按当前档位继续轮询。
      startTimer()

      void fetchOnce(hostId.value)

      return
    }

    // 隐藏 ⇒ 停掉轮询；回来时重建。
    stopTimer()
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

    startTimer()
  }

  return {
    hostId,
    usage,
    loading,
    error,
    lastUpdatedAt,
    search,
    label,
    selectedIds,
    selectedCount,
    chartMode,
    refreshSetting,
    start,
    stop,
    retry,
    refreshNow,
    setRefreshSetting,
    setFilters,
    setChartMode,
    setSelection,
    setSelected,
    setAllSelected,
    clearSelection
  }
})
