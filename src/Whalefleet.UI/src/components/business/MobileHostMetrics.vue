<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import MetricSparkline from '@/components/business/MetricSparkline.vue'
import MetricsHelpLink from '@/components/business/MetricsHelpLink.vue'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { peakOf } from '@/utils/metric-chart'
import { MISSING, formatPercent, formatRate } from '@/utils/host-metrics'

/**
 * 手机版的宿主机指标列表（0.20.0 移动端适配 · 批次 A1）。
 *
 * ## 它回答什么
 * 「这台机器现在怎么样」——与桌面状态页读**同一份** `useHostMetricsStore`，
 * 两处看到的最新值必然一致。
 *
 * ## 为什么是「列表」而不是卡片网格
 * 概览页用的是 `HostPerformanceCards`（**卡片网格**，5 张卡各占一块）。
 * 状态页若也用同一套卡片网格，手机上两个页面就成了复制品——
 * 用户会以为翻到了同一页。列表形态（**一行一个指标**）把两者区分开：
 * 概览＝扫一眼的状态摘要，状态＝逐项看细节。
 *
 * ## 为什么不用 `HostMetricsTrends`（桌面趋势图）
 * 那个组件的读点交互只由 `@mousemove` / `@keydown` 驱动
 * （`HostMetricsTrends.vue:537-543`）。触屏没有 hover、通常也没有硬件键盘 ⇒
 * 挂上去是五张**读不出数值**的图。这里只给「当前值 + 迷你走势」，
 * 读数由文字直接给出，不依赖任何指针交互。
 *
 * ## 「没有值」怎么显示
 * 统一走 `MISSING`（破折号）——**不是 0**。
 * 0 是一个具体的数（「确实没有」），破折号才是「没取到」；
 * 把不知道说成 0 是运维界面最常见也最有害的一种撒谎。
 */
const metrics = useHostMetricsStore()
const { t } = useI18n()

/** 状态文案（与页脚、概览页同源）。 */
const { text: statusText, tone: statusTone } = useHostMetricsStatus()

/** 字节单位走 i18n：与镜像 / 卷体积的展示口径一致。 */
const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

const cpuValues = computed(() => metrics.cpuSeries.map((point) => point.value))
const memoryValues = computed(() => metrics.memorySeries.map((point) => point.value))
const loadValues = computed(() => metrics.loadSeries.map((point) => point.value))
const diskValues = computed(() => metrics.diskSeries.map((point) => point.value))
const networkRxValues = computed(() => metrics.networkRxSeries.map((point) => point.value))
const networkTxValues = computed(() => metrics.networkTxSeries.map((point) => point.value))

/**
 * 负载曲线的纵轴上限。
 *
 * 负载没有天然上限（核数多时可以是几十），因此取序列峰值。
 */
const loadMax = computed(() => Math.max(peakOf(loadValues.value), 1))

/**
 * 网速曲线的纵轴上限。
 *
 * ⚠️ **收发共用一个上限**：两条线若各用各的峰值，
 * 就会出现「下行 1 MiB/s 与上行 1 KiB/s 画得一样高」——那张图就彻底骗人了。
 */
const networkMax = computed(() =>
  Math.max(peakOf(networkRxValues.value), peakOf(networkTxValues.value), 1)
)

/** 内存的「已用 / 总量」；字段缺失时留空。 */
const memoryText = computed(() => {
  const usage = metrics.memory
  if (!usage) return null

  return `${formatBytes(usage.usedBytes, byteUnits.value)} / ${formatBytes(usage.totalBytes, byteUnits.value)}`
})

/** 磁盘的「已用 / 总量」；没有磁盘数据时留空。 */
const diskText = computed(() => {
  const usage = metrics.disk
  if (!usage) return null

  return `${formatBytes(usage.usedBytes, byteUnits.value)} / ${formatBytes(usage.totalBytes, byteUnits.value)}`
})

/** 负载的 5 / 15 分钟值；没有采样时留空。 */
const loadExtraText = computed(() => {
  const load = metrics.load
  if (!load) return null

  return `${t('hostMetrics.load5')} ${load.load5.toFixed(2)} · ${t('hostMetrics.load15')} ${load.load15.toFixed(2)}`
})

/** 状态文案的语义色：正常弱化、停更警示、失败与离线用错误色。 */
const statusClass = computed(() => {
  switch (statusTone.value) {
    case 'warn':
      return 'text-status-warn'
    case 'down':
      return 'text-status-down'
    default:
      return 'text-content-muted'
  }
})
</script>

<template>
  <div>
    <!--
      状态行：说清「这些数字是什么时候的」以及**为什么是破折号**。
      与桌面页脚同一份文案（`useHostMetricsStatus`），不另写一套。
    -->
    <p class="text-xs" :class="statusClass">{{ statusText }}</p>

    <!--
      「配置帮助」出口（批次 C2）。
      ⚠️ 只在状态不正常时出现——与桌面页脚浮层的 `needsHelp()` 同一口径。
    -->
    <MetricsHelpLink class="mt-1" />

    <!--
      一行一个指标：标签与当前值同一行（值右对齐、可用等宽数字比大小），
      迷你走势在下一行通栏。
      ⚠️ 走势线**只表达形状**，读数由上面的文字给出——
      触屏上没有 hover，也读不出刻度，指望用户从线的高度猜数值是不成立的。
    -->
    <ul class="mt-3 grid gap-3">
      <!-- CPU -->
      <li class="rounded-lg border border-line-subtle px-3 py-2.5">
        <div class="flex items-baseline justify-between gap-3">
          <span class="text-xs text-content-muted">{{ t('hostMetrics.cpu') }}</span>
          <span class="text-sm font-semibold app-tabular text-content-strong">
            {{ formatPercent(metrics.cpuPercent) }}
          </span>
        </div>
        <div class="mt-2">
          <MetricSparkline
            :values="cpuValues"
            :max="100"
            tone="cpu"
            :label="t('hostMetrics.cpuTrend')"
          />
        </div>
      </li>

      <!-- 内存 -->
      <li class="rounded-lg border border-line-subtle px-3 py-2.5">
        <div class="flex items-baseline justify-between gap-3">
          <span class="text-xs text-content-muted">{{ t('hostMetrics.memory') }}</span>
          <span class="text-sm font-semibold app-tabular text-content-strong">
            {{ formatPercent(metrics.memory?.percent ?? null) }}
          </span>
        </div>
        <p v-if="memoryText" class="mt-0.5 text-[11px] app-tabular text-content-muted">
          {{ memoryText }}
        </p>
        <div class="mt-2">
          <MetricSparkline
            :values="memoryValues"
            :max="100"
            tone="memory"
            :label="t('hostMetrics.memoryTrend')"
          />
        </div>
      </li>

      <!-- 负载 -->
      <li class="rounded-lg border border-line-subtle px-3 py-2.5">
        <div class="flex items-baseline justify-between gap-3">
          <span class="text-xs text-content-muted">{{ t('hostMetrics.load1') }}</span>
          <span class="text-sm font-semibold app-tabular text-content-strong">
            {{ metrics.load === null ? MISSING : metrics.load.load1.toFixed(2) }}
          </span>
        </div>
        <p v-if="loadExtraText" class="mt-0.5 text-[11px] app-tabular text-content-muted">
          {{ loadExtraText }}
        </p>
        <div class="mt-2">
          <MetricSparkline
            :values="loadValues"
            :max="loadMax"
            tone="load"
            :label="t('hostMetrics.loadTrend')"
          />
        </div>
      </li>

      <!-- 磁盘 -->
      <li class="rounded-lg border border-line-subtle px-3 py-2.5">
        <div class="flex items-baseline justify-between gap-3">
          <span class="text-xs text-content-muted">{{ t('hostMetrics.disk') }}</span>
          <span class="text-sm font-semibold app-tabular text-content-strong">
            {{ formatPercent(metrics.disk?.percent ?? null) }}
          </span>
        </div>
        <p v-if="diskText" class="mt-0.5 text-[11px] app-tabular text-content-muted">
          {{ diskText }}
        </p>
        <div class="mt-2">
          <MetricSparkline
            :values="diskValues"
            :max="100"
            tone="disk"
            :label="t('hostMetrics.diskTrend')"
          />
        </div>
      </li>

      <!-- 网络：收发两个方向，各一条线，共用同一根纵轴 -->
      <li class="rounded-lg border border-line-subtle px-3 py-2.5">
        <div class="flex items-baseline justify-between gap-3">
          <span class="text-xs text-content-muted">{{ t('hostMetrics.network') }}</span>
        </div>
        <div class="mt-1.5 grid gap-2">
          <div class="flex items-center gap-3">
            <span class="w-8 shrink-0 text-[11px] text-content-faint">
              {{ t('hostMetrics.networkRx') }}
            </span>
            <span class="w-24 shrink-0 text-right text-sm app-tabular text-content-strong">
              {{ formatRate(metrics.networkRxRate) }}
            </span>
            <MetricSparkline
              class="min-w-0 flex-1"
              :values="networkRxValues"
              :max="networkMax"
              tone="network"
              :label="t('hostMetrics.networkRxTrend')"
            />
          </div>
          <div class="flex items-center gap-3">
            <span class="w-8 shrink-0 text-[11px] text-content-faint">
              {{ t('hostMetrics.networkTx') }}
            </span>
            <span class="w-24 shrink-0 text-right text-sm app-tabular text-content-strong">
              {{ formatRate(metrics.networkTxRate) }}
            </span>
            <MetricSparkline
              class="min-w-0 flex-1"
              :values="networkTxValues"
              :max="networkMax"
              tone="network"
              :label="t('hostMetrics.networkTxTrend')"
            />
          </div>
        </div>
      </li>
    </ul>
  </div>
</template>
