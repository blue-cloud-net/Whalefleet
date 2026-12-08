import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { formatTime } from '@/utils/datetime'

/**
 * 宿主机指标的**状态文案**（主机性能展示改造 · 第一阶段）。
 *
 * ## 为什么单独抽成 composable
 * 同一份状态要在三个地方说同一句话：底部页脚、主机概览的「实时性能」区、
 * 主机状态页的「实时性能」区。三处各写一遍 switch，迟早会漂移——
 * 而漂移出来的还不是「文案不好看」，而是**同一状态在两个页面说法不同**，
 * 用户会以为它们说的是两件事。
 *
 * ## 七种状态为什么不能合并
 * 「正在读取 / 暂未收到采样 / 需要 Agent / 请求失败 / 更新中断 / 主机离线」
 * 对应的是七种**不同的用户处境**：等、查 Agent、找运维、重试、查机器。
 * 笼统说成「暂无数据」，用户既不知道该等还是该动手，也不知道该找谁。
 *
 * @returns 状态文本、语义色与绝对时间。
 */
export function useHostMetricsStatus() {
  const metrics = useHostMetricsStore()
  const { t } = useI18n()

  /** 状态文本。 */
  const text = computed(() => {
    const age = metrics.freshness.ageSeconds ?? 0

    switch (metrics.state) {
      case 'ok':
        return t('hostMetrics.updatedAgo', { seconds: age })
      case 'stale':
        return t('hostMetrics.staleAgo', { seconds: age })
      case 'failed':
        return t('hostMetrics.failed')
      case 'no-sample':
        return t('hostMetrics.noSample')
      case 'needs-agent':
        return t('hostMetrics.needsAgent')
      case 'offline':
        return t('hostMetrics.offline')
      case 'loading':
        return t('hostMetrics.loading')
      default:
        return ''
    }
  })

  /**
   * 语义色。
   *
   * 正常态保持弱化（页脚是背景信息，不该抢注意力）；
   * 「更新中断」用警示色（数据还在但已经不新了）；
   * 「请求失败」「主机离线」用错误色。
   */
  const tone = computed<'muted' | 'warn' | 'down'>(() => {
    switch (metrics.state) {
      case 'failed':
      case 'offline':
        return 'down'
      case 'stale':
        return 'warn'
      default:
        return 'muted'
    }
  })

  /** 绝对更新时间（最后一次**收到**采样的时刻，HH:MM:SS）。 */
  const absoluteTime = computed(() => formatTime(metrics.freshness.lastSeenAt))

  /** 悬停提示：把「多久之前」与「什么时候」两件事都说清楚。 */
  const title = computed(() => {
    if (metrics.freshness.lastSeenAt === null) return text.value

    return `${text.value} · ${absoluteTime.value}`
  })

  return { text, tone, absoluteTime, title }
}
