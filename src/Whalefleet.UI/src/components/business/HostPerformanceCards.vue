<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import MetricSparkline from '@/components/business/MetricSparkline.vue'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { peakOf } from '@/utils/metric-chart'
import { MISSING, formatPercent, formatRate } from '@/utils/host-metrics'

/**
 * 宿主机性能的**摘要卡**（CPU / 内存 / 负载 / 磁盘 / 网络），各带一条短趋势。
 *
 * ## 为什么概览页只给摘要，趋势放到状态页
 * 概览页回答「这台机器现在怎么样」，因此给的是**当前值 + 最近走势**；
 * 完整的时间轴、可读点、暂停滚动属于「研究这段曲线」的活儿，放在状态页。
 * 两页读的是同一份数据（`useHostMetricsStore`），所以两处看到的最新值必然一致。
 *
 * ## 短趋势为什么用 `MetricSparkline`
 * 它是**纯 SVG**，一屏只有几张，canvas 的初始化成本完全不成比例。
 * 且它的纵轴上限由调用方给定（CPU / 内存 / 磁盘恒为 100，网速取峰值），
 * 于是「线在框里的哪个高度」有绝对含义——不是「这一段自己的最大值」。
 *
 * ## 五张卡怎么排（0.19.0）
 * `sm:grid-cols-2 xl:grid-cols-3`，网络卡 `sm:col-span-2`：
 * 两列时是「CPU 内存 / 负载 磁盘 / 网络（整行）」，
 * 三列时是「CPU 内存 负载 / 磁盘 网络（跨两列）」——
 * **两种断点下最后一行都是满的**，不会留下一个空格子。
 *
 * ## 配色的语义（不要随手换）
 * 蓝 = 算力（CPU 深蓝、负载浅蓝）、琥珀 = 占用率（内存与磁盘）、
 * 绿 = 吞吐（网络）。同一语义用同一个颜色，是为了让用户不看标题也知道
 * 「这条线说的是压力还是流量」。
 */
const metrics = useHostMetricsStore()
const { t } = useI18n()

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
 * 负载没有天然上限（核数多时可以是几十），因此取序列峰值——
 * 与 `MetricSparkline` 里网络曲线同一口径。
 */
const loadMax = computed(() => Math.max(peakOf(loadValues.value), 1))

/**
 * 网速曲线的纵轴上限。
 *
 * ⚠️ **收发共用一个上限**：两条线若各用各的峰值，
 * 就会出现「下行 1 MiB/s 与上行 1 KiB/s 画得一样高」——
 * 那张图就彻底骗人了。
 */
const networkMax = computed(() =>
  Math.max(peakOf(networkRxValues.value), peakOf(networkTxValues.value), 1)
)

/** 内存的「已用 / 总量」；字段缺失时留空。 */
const memoryText = computed(() => {
  const usage = metrics.memory
  if (!usage) return MISSING

  return `${formatBytes(usage.usedBytes, byteUnits.value)} / ${formatBytes(usage.totalBytes, byteUnits.value)}`
})

/** 磁盘的「已用 / 总量」；没有磁盘数据时留空。 */
const diskText = computed(() => {
  const usage = metrics.disk
  if (!usage) return MISSING

  return `${formatBytes(usage.usedBytes, byteUnits.value)} / ${formatBytes(usage.totalBytes, byteUnits.value)}`
})

/** 负载的 5 / 15 分钟值；没有采样时留空。 */
const loadExtraText = computed(() => {
  const load = metrics.load
  if (!load) return MISSING

  return `${t('hostMetrics.load5')} ${load.load5.toFixed(2)} · ${t('hostMetrics.load15')} ${load.load15.toFixed(2)}`
})
</script>

<template>
  <div class="grid grid-cols-1 sm:grid-cols-2 xl:grid-cols-3 gap-3">
    <!-- CPU -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs text-content-muted">{{ t('hostMetrics.cpu') }}</span>
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.window') }}</span>
      </div>

      <div class="mt-1 text-2xl font-semibold leading-none app-tabular text-content-strong">
        {{ formatPercent(metrics.cpuPercent) }}
      </div>

      <div class="mt-2.5">
        <MetricSparkline
          :values="cpuValues"
          :max="100"
          tone="cpu"
          :label="t('hostMetrics.cpuTrend')"
        />
      </div>
    </div>

    <!-- 内存 -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs text-content-muted">{{ t('hostMetrics.memory') }}</span>
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.window') }}</span>
      </div>

      <div class="mt-1 text-2xl font-semibold leading-none app-tabular text-content-strong">
        {{ formatPercent(metrics.memory?.percent ?? null) }}
      </div>

      <div class="mt-1 text-[11px] app-tabular text-content-muted">{{ memoryText }}</div>

      <div class="mt-2">
        <MetricSparkline
          :values="memoryValues"
          :max="100"
          tone="memory"
          :label="t('hostMetrics.memoryTrend')"
        />
      </div>
    </div>

    <!-- 负载 -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs text-content-muted">{{ t('hostMetrics.load1') }}</span>
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.window') }}</span>
      </div>

      <div class="mt-1 text-2xl font-semibold leading-none app-tabular text-content-strong">
        {{ metrics.load === null ? MISSING : metrics.load.load1.toFixed(2) }}
      </div>

      <div class="mt-1 text-[11px] app-tabular text-content-muted">{{ loadExtraText }}</div>

      <div class="mt-2">
        <MetricSparkline
          :values="loadValues"
          :max="loadMax"
          tone="load"
          :label="t('hostMetrics.loadTrend')"
        />
      </div>
    </div>

    <!-- 磁盘（0.19.0） -->
    <div class="rounded-lg border border-line-subtle px-3 py-3">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs text-content-muted">{{ t('hostMetrics.disk') }}</span>
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.window') }}</span>
      </div>

      <div class="mt-1 text-2xl font-semibold leading-none app-tabular text-content-strong">
        {{ formatPercent(metrics.disk?.percent ?? null) }}
      </div>

      <div class="mt-1 text-[11px] app-tabular text-content-muted">{{ diskText }}</div>

      <div class="mt-2">
        <MetricSparkline
          :values="diskValues"
          :max="100"
          tone="disk"
          :label="t('hostMetrics.diskTrend')"
        />
      </div>
    </div>

    <!-- 网络（0.19.0）：收发两个方向各一条线，共用同一根纵轴 -->
    <div class="rounded-lg border border-line-subtle px-3 py-3 sm:col-span-2">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs text-content-muted">{{ t('hostMetrics.network') }}</span>
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.window') }}</span>
      </div>

      <div class="mt-2 grid grid-cols-[auto_auto_1fr] items-center gap-x-3 gap-y-1.5">
        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.networkRx') }}</span>
        <span class="text-sm app-tabular text-content-strong">
          {{ formatRate(metrics.networkRxRate) }}
        </span>
        <MetricSparkline
          :values="networkRxValues"
          :max="networkMax"
          tone="network"
          :label="t('hostMetrics.networkRxTrend')"
        />

        <span class="text-[11px] text-content-faint">{{ t('hostMetrics.networkTx') }}</span>
        <span class="text-sm app-tabular text-content-strong">
          {{ formatRate(metrics.networkTxRate) }}
        </span>
        <MetricSparkline
          :values="networkTxValues"
          :max="networkMax"
          tone="network"
          :label="t('hostMetrics.networkTxTrend')"
        />
      </div>
    </div>
  </div>
</template>
