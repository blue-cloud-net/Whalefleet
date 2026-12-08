<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostMetricsStore } from '@/stores/host-metrics'
import MetricSparkline from '@/components/business/MetricSparkline.vue'
import { formatBytes, type ByteUnits } from '@/utils/container-status'
import { peakOf } from '@/utils/metric-chart'
import { MISSING, formatPercent } from '@/utils/host-metrics'

/**
 * 宿主机性能的**摘要卡**（CPU / 内存 / 负载），各带一条短趋势。
 *
 * ## 为什么概览页只给摘要，趋势放到状态页
 * 概览页回答「这台机器现在怎么样」，因此给的是**当前值 + 最近走势**；
 * 完整的时间轴、可读点、暂停滚动属于「研究这段曲线」的活儿，放在状态页。
 * 两页读的是同一份数据（`useHostMetricsStore`），所以两处看到的最新值必然一致。
 *
 * ## 短趋势为什么用 `MetricSparkline`
 * 它是**纯 SVG**，一屏只有三张，canvas 的初始化成本完全不成比例。
 * 且它的纵轴上限由调用方给定（CPU / 内存恒为 100），
 * 于是「线在框里的哪个高度」有绝对含义——不是「这一段自己的最大值」。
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

/**
 * 负载曲线的纵轴上限。
 *
 * 负载没有天然上限（核数多时可以是几十），因此取序列峰值——
 * 与 `MetricSparkline` 里网络曲线同一口径。
 */
const loadMax = computed(() => Math.max(peakOf(loadValues.value), 1))

/** 内存的「已用 / 总量」；字段缺失时留空。 */
const memoryText = computed(() => {
  const usage = metrics.memory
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
  <div class="grid grid-cols-1 sm:grid-cols-3 gap-3">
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
  </div>
</template>
