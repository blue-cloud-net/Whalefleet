import { onBeforeUnmount, ref, watch, type Ref } from 'vue'

/**
 * 数字的**滚动过渡**（概览读数用）。
 *
 * ## 为什么需要它
 * 概览数字每 15 秒变一次。如果直接跳变，用户的眼睛会错过「变了」这件事；
 * 数字从旧值滚到新值时，变化的方向与幅度都是可读的——
 * 这是「值变了 ⇒ 卡片高亮」之外的第二层反馈。
 *
 * ## 为什么尊重 `prefers-reduced-motion`
 * 前庭功能障碍者对大幅运动敏感。系统明确要求减少动效时，
 * 数字应当**直接跳变**，而不是滚动过去。
 */

/** 数字滚动的默认时长（毫秒）。 */
export const ANIMATED_NUMBER_DURATION = 400

/**
 * 系统是否要求减少动效（**响应式**：随系统设置变化）。
 *
 * ⚠️ **不能只用一次性读取**：那样算出来的结果会被 `computed` 缓存住，
 * 用户在系统里改了「减弱动效」之后，页面上的动画**永远不会跟着变**——
 * 而这个开关恰恰是给需要它的人用的。
 * <br/>
 * ⇒ 这里监听 `matchMedia` 的 `change` 事件，把变化同步进响应式状态。
 *
 * @returns 是否处于「减弱动效」模式。
 */
export function useReducedMotion(): Ref<boolean> {
  const reduced = ref(false)

  if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return reduced

  let query: MediaQueryList
  try {
    query = window.matchMedia('(prefers-reduced-motion: reduce)')
  } catch {
    return reduced
  }

  reduced.value = query.matches

  if (typeof query.addEventListener === 'function') {
    const onChange = (event: MediaQueryListEvent): void => {
      reduced.value = event.matches
    }

    query.addEventListener('change', onChange)
    onBeforeUnmount(() => query.removeEventListener('change', onChange))
  }

  return reduced
}

/**
 * 让一个数字在变化时**滚动过渡**。
 *
 * @param source 目标值（返回 `null` 表示「没有值」）。
 * @param duration 过渡时长（毫秒）。
 * @returns 当前显示的数值（与目标同类型）。
 *
 * ## 「没有值」怎么处理
 * 目标是 `null` 时**立刻置空**，不做插值：
 * 从数字淡出成「—」没有意义——那不是一个数值的变化，
 * 而是「这个量没有了」，二者要分得清清楚楚。
 */
export function useAnimatedNumber(
  source: () => number | null,
  duration: number = ANIMATED_NUMBER_DURATION
): Ref<number | null> {
  const current = ref<number | null>(source())
  const reducedMotion = useReducedMotion()

  let frame = 0
  let from = current.value
  let to = current.value
  let startedAt = 0

  /** 停掉在途的插值。 */
  function cancel(): void {
    if (frame !== 0) {
      cancelAnimationFrame(frame)
      frame = 0
    }
  }

  /** 插值的一帧。 */
  function step(now: number): void {
    const elapsed = now - startedAt
    const ratio = Math.min(1, elapsed / duration)

    // 与 ECharts 的 `cubicOut` 同一套缓动：起步快、收尾稳。
    const eased = 1 - Math.pow(1 - ratio, 3)
    const start = from ?? to ?? 0
    const end = to ?? start

    current.value = start + (end - start) * eased

    if (ratio < 1) {
      frame = requestAnimationFrame(step)

      return
    }

    frame = 0
    current.value = to
  }

  watch(source, (next) => {
    if (next === current.value) return

    // 没有值 ⇒ 直接置空（「这个量没有了」不是数值变化）。
    if (next === null) {
      cancel()
      current.value = null

      return
    }

    // 第一次拿到值时没有「旧值」可滚 ⇒ 直接落位。
    if (
      current.value === null ||
      reducedMotion.value ||
      typeof requestAnimationFrame !== 'function'
    ) {
      cancel()
      current.value = next

      return
    }

    cancel()

    from = current.value
    to = next
    startedAt = performance.now()
    frame = requestAnimationFrame(step)
  })

  onBeforeUnmount(cancel)

  return current
}
