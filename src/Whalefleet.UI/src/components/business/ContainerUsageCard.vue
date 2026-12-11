<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAnimatedNumber } from '@/composables/useAnimatedNumber'
import type { ByteUnits } from '@/utils/container-status'
import {
  MISSING_VALUE,
  usageMetricText,
  type UsageMetric
} from '@/utils/container-usage'

/**
 * 容器占用的**单张图表卡**（外壳）。
 *
 * ## 它只管「壳」
 * 标题、单位感、峰值读数、逐卡说明都在这里；
 * 画图本身仍然是 `ContainerUsageChart` 的事（纯画布，只出 option）。
 * 把两者拆开，是为了不让画布组件去操心排版——
 * 否则同一个画布在别的场景里用（比如嵌进对话框）就得先剥一层壳。
 *
 * ## 峰值为什么是「最大值」而不是「总和」
 * 容器的 CPU% 以**单核 100%** 计，多核容器可以超过 100% ⇒ 求和没有意义
 * （加起来是个什么数？没人能解释）。
 * 内存同理：求和等于「这台机器上这些容器一共占了多少」，
 * 那正是「不能加总」这条纪律要防的事。
 * <br/>
 * ⇒ 卡头右上角给的是**这批容器里最大的那一个**，它回答的是
 * 「最占资源的是谁、有多占」。
 *
 * ## 峰值数字为什么会「滚」
 * 每 15 秒刷新一次。数字直接跳变时，眼睛很容易错过「它变了」；
 * 滚动过渡让变化的方向与幅度都变得可读（见 `useAnimatedNumber`）。
 */
const props = defineProps<{
  /** 指标（决定峰值怎么格式化）。 */
  metric: UsageMetric
  /** 指标名（卡头左侧）。 */
  label: string
  /** 峰值；`null` 表示没有可比较的对象。 */
  peak: number | null
  /** 逐卡说明（如「前 10／共 37」）；没有则不显示。 */
  note?: string | null
  /**
   * 内容指纹：变了就说明这张卡上的数变了。
   *
   * ⚠️ **不能用「刷新了几次」代替它**：刷新但数值没变时，
   * 高亮脉冲就是一次假警报——用户会学会忽略它，之后真的变了也不看。
   */
  signature?: string
}>()

const { t } = useI18n()

const byteUnits = computed<ByteUnits>(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/** 滚动的峰值。 */
const animatedPeak = useAnimatedNumber(() => props.peak)

/** 峰值文本。 */
const peakText = computed(() => {
  if (props.peak === null) return MISSING_VALUE

  const value = animatedPeak.value
  if (value === null) return MISSING_VALUE

  return usageMetricText(value, props.metric, byteUnits.value)
})

/** 这张卡刚刚变了（用于高亮脉冲）。 */
const changed = ref(false)

/** 脉冲的定时器。 */
let pulseTimer: ReturnType<typeof setTimeout> | null = null

/**
 * 上一次的内容指纹。
 *
 * ⚠️ **初值必须现在就取**：watcher 不带 `immediate` ⇒ 挂载时不会回调
 * ⇒ 若把初值留成 `null`，**第一次**真实变化会被当成「第一次拿到指纹」而吞掉
 * （脉冲永远不亮）。
 */
let previousSignature = props.signature ?? ''

watch(
  () => props.signature,
  (next) => {
    if (next === previousSignature) return

    previousSignature = next ?? ''
    changed.value = true

    if (pulseTimer !== null) clearTimeout(pulseTimer)

    pulseTimer = setTimeout(() => {
      changed.value = false
      pulseTimer = null
    }, 1200)
  }
)

onBeforeUnmount(() => {
  if (pulseTimer !== null) {
    clearTimeout(pulseTimer)
    pulseTimer = null
  }
})
</script>

<template>
  <section
    class="app-card flex min-w-0 flex-col overflow-hidden"
    :class="{ 'wf-usage-card--changed': changed }"
  >
    <!--
      卡头：指标名在左，峰值在右。
      ⚠️ 峰值用**等宽数字**（`app-tabular`）：滚动过程中数字宽度不变，
      否则每滚一帧卡头就抖一下。
    -->
    <header class="flex items-baseline justify-between gap-3 px-4 pt-3 pb-2.5">
      <h3 class="min-w-0 truncate text-sm font-medium text-content-strong">{{ label }}</h3>
      <div class="flex shrink-0 items-baseline gap-1.5">
        <span class="text-[11px] text-content-muted">{{ t('status.usage.peak') }}</span>
        <span class="app-tabular text-sm font-semibold text-content-strong">{{ peakText }}</span>
      </div>
    </header>

    <div class="min-w-0 border-t border-line-subtle px-2 py-2">
      <slot />
    </div>

    <!-- 逐卡说明：不同指标的可比较容器数不同，必须逐卡说，不能合起来一句 -->
    <p v-if="note" class="px-4 pb-3 text-xs text-content-muted">{{ note }}</p>
  </section>
</template>

<style scoped>
/**
 * 「值变了」的卡片脉冲。
 *
 * ⚠️ **为什么用 box-shadow 而不是 border-color**：
 * 改边框颜色会把整张卡的轮廓宽度顶高一帧（描边变粗 ⇒ 卡片尺寸变化 ⇒
 * 整个网格跟着动一下），而 box-shadow 是**画在边框外侧**的，不占布局。
 *
 * ⚠️ **系统要求减少动效时不播**：脉冲是一次明显的视觉运动。
 */
@keyframes wf-usage-card-pulse {
  0% {
    box-shadow: 0 0 0 0 rgb(var(--brand-500) / 0);
  }
  35% {
    box-shadow: 0 0 0 3px rgb(var(--brand-500) / 0.35);
  }
  100% {
    box-shadow: 0 0 0 0 rgb(var(--brand-500) / 0);
  }
}

.wf-usage-card--changed {
  animation: wf-usage-card-pulse 1.2s cubic-bezier(0.22, 1, 0.36, 1) 1;
}

@media (prefers-reduced-motion: reduce) {
  .wf-usage-card--changed {
    animation: none;
  }
}
</style>
