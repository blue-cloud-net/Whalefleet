<script setup lang="ts">
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { useHostMetricsStatus } from '@/composables/useHostMetricsStatus'
import { shouldUseMock } from '@/mocks/switch'
import {
  CONNECTION_ICON,
  CONNECTION_LABEL_KEY,
  MISSING,
  formatPercent,
  formatRate,
  metricHelpAnchor,
  metricReasonKey,
  metricStateKey
} from '@/utils/host-metrics'
import type { HostMetricItemStatus } from '@/types/api'

/**
 * 底部常驻**性能页脚**（主机性能展示改造 · 第一阶段；0.19.0 起接入磁盘与网速）。
 *
 * ## 它承担什么
 * 进入主机后，用户在容器 / 镜像 / 终端等页面操作时，仍然要能一眼看到
 * 「这台机器现在忙不忙」。原先这些信息在**侧栏左下角的主机卡**上，
 * 而侧栏可以折叠、可以收起成图标条，主机卡随之消失——
 * 于是「切到容器列表看一眼 CPU」这件事做不到了。
 *
 * 现在固定页脚承担这个任务：它恒在视口底部，与页面无关。
 * 侧栏左下角的主机卡随之移除（「概览」「状态」两个入口仍留在侧栏里）。
 *
 * ## 中间那组字段为什么以**视口**为基准居中
 * 用 `grid-cols-[1fr_auto_1fr]`（与顶栏同一手法），而不是「左块 flex-1 + 中块 justify-center」：
 * 后者的中块在**左右两块宽度不等**时并不落在视口中线上——
 * 而左边是 mock 标记、右边是更新时间与「查看趋势」，两边宽度天然不同，
 * 页脚因此会在「有 mock 标记 / 无 mock 标记」之间左右漂移。
 * 两侧各占 1fr，中列的宽度由它自己决定 ⇒ 中列永远落在视觉中线。
 *
 * ## 字段顺序（设计稿口径）
 * 连接方式图标 → 主机名 → Docker 版本 → CPU → 内存 → 1 分钟负载 → 磁盘使用率 → 网络下行 / 上行。
 *
 * ⚠️ **原页脚里的「运行数」与「核数」被移走了**：容器数归概览页的资源磁贴，
 * 核数与容量归主机信息卡。页脚只留**性能**，否则它会变成一锅端。
 *
 * ## 缺失值一律显示 `—`
 * 「—」在这里是「还没采到」，不是「确实是 0」——
 * 把不知道说成 0 是运维界面最常见也最有害的一种撒谎。
 *
 * ## 每一项都能问「为什么没有」（0.19.0）
 * 「—」本身不说任何话。用户在页脚看到「磁盘 —」时，真正要问的是
 * 「**为什么没有**」与「**我该改哪里**」——
 * 前者一句话就能说完（浮层里的**原因**），后者要三行命令（配置帮助页的**章节**）。
 * 所以每一项指标都挂一个浮层：里面有状态、原因，以及一个
 * 「打开配置帮助 ↗」——**带着本项对应的章节**在新标签页打开。
 *
 * ### 浮层的触发方式为什么是 `['hover', 'focus']`
 * 需求是「悬停、聚焦、触屏点按**都能**看到原因」，而 Element Plus 的
 * `trigger` **一次只能给一种**（字符串或数组，数组里是「或」的关系）。
 * 加上 `focus` 之后：
 * - 桌面悬停 ⇒ 打开；
 * - 键盘 Tab 聚焦 ⇒ 打开（`focus` 在数组里）；
 * - 触屏点按 ⇒ 打开（移动端点按会先派发 mouseenter，再点别处才派发 mouseleave，
 *   于是它「开着」直到用户自己关掉）；
 * - Enter / Space ⇒ 切换（EP 的键盘触发**不受** `trigger` 限制）。
 *
 * ⚠️ **不把 `click` 放进数组**：桌面端 hover 已经把浮层打开了，
 *    此时再点一下会把它**关掉**——用户会以为「点不动」。
 *
 * ⚠️ 浮层里的帮助链接带 `@mousedown.prevent`：点了它不该把焦点从
 *    触发元素上带走（带走会触发 `blur` ⇒ 浮层关闭 ⇒ 链接还没点着就没了）。
 */
const host = useHostStore()
const metrics = useHostMetricsStore()
const router = useRouter()
const { t } = useI18n()

/**
 * 浮层触发方式（供 `:trigger` 绑定）。
 *
 * 必须是**数组**而不是字符串：EP 的 `isTriggerType` 对字符串只做“正好相等于此项”的判定，
 * 而静态属性不会被 Vue 解析成数组（见模板处的注释）。
 */
const popoverTriggers: string[] = ['hover', 'focus']

/** mock 标记：口径与顶栏 `MockBadge` 完全一致（同一个判定函数 + 同样的 DEV 门控）。 */
const mockEnabled = import.meta.env.DEV && shouldUseMock()

/** 当前主机；全局作用域下为 null（页脚整段不渲染）。 */
const current = computed(() => host.currentHost)

/** 连接方式图标与文案（文案走 i18n key，utils 只给 key 不给成品）。 */
const connectionIcon = computed(() => CONNECTION_ICON[metrics.connection])
const connectionLabel = computed(() => t(CONNECTION_LABEL_KEY[metrics.connection]))

/**
 * 中间那组的字段。
 *
 * `item` 是**指标项名**（与后端 `items[].item` 同名）：
 * 有它 ⇒ 这一项有「为什么没有」要说 ⇒ 挂浮层；
 * 没有它（Docker 版本）⇒ 只有值，浮层无从谈起。
 */
interface StatusField {
  key: string
  label: string
  value: string
  item: string | null
}

const fields = computed<StatusField[]>(() => {
  const dockerVersion = current.value?.version?.version ?? null

  return [
    {
      key: 'docker',
      label: t('statusbar.docker'),
      value: dockerVersion ?? MISSING,
      item: null
    },
    {
      key: 'cpu',
      label: t('hostMetrics.cpu'),
      value: formatPercent(metrics.cpuPercent),
      item: 'cpu'
    },
    {
      key: 'memory',
      label: t('hostMetrics.memory'),
      value: formatPercent(metrics.memory?.percent ?? null),
      item: 'memory'
    },
    {
      key: 'load',
      label: t('hostMetrics.load1'),
      value: metrics.load === null ? MISSING : metrics.load.load1.toFixed(2),
      item: 'load'
    },
    {
      key: 'disk',
      label: t('hostMetrics.disk'),
      value: formatPercent(metrics.disk?.percent ?? null),
      item: 'disk'
    },
    {
      key: 'network',
      label: t('hostMetrics.network'),
      // ⚠️ 两个方向各自独立取值：**任一方向算不出来就显示各自的「—」**，
      //    不能因为「下行为 0」就把上行也写成 0（那是撒谎）。
      value: `↓ ${formatRate(metrics.networkRxRate)} ↑ ${formatRate(metrics.networkTxRate)}`,
      item: 'network'
    }
  ]
})

/**
 * 逐项状态（后端给的 `items`）：指标项名 → 状态条目。
 *
 * ⚠️ **旧采样没有这一项**（`items` 为 null）——那时浮层里就只显示值，
 *    不编造状态与原因。
 */
const itemStatus = computed(() => {
  const map = new Map<string, HostMetricItemStatus>()

  for (const entry of metrics.items ?? []) {
    map.set(entry.item, entry)
  }

  return map
})

/** 某一项的状态条目。 */
function statusOf(field: StatusField): HostMetricItemStatus | null {
  if (!field.item) return null

  return itemStatus.value.get(field.item) ?? null
}

/** 状态文案（i18n）；没有状态时返回空串。 */
function stateTextOf(field: StatusField): string {
  const key = metricStateKey(statusOf(field)?.state)

  return key ? t(key) : ''
}

/** 缺值原因文案（i18n）；没有原因时返回空串。 */
function reasonTextOf(field: StatusField): string {
  const key = metricReasonKey(statusOf(field)?.reason)

  return key ? t(key) : ''
}

/**
 * 这一项是否需要「打开配置帮助」。
 *
 * ⚠️ **一切正常时不显示**：帮助页是「出问题时的出口」，
 *    一直挂着一个链接会让人以为「每次都要配置点什么」。
 *    状态未知（还没收到采样）时**也显示**——那正是用户最需要指引的时候。
 */
function needsHelp(field: StatusField): boolean {
  const status = statusOf(field)

  if (!status) return true

  return status.state !== 'ok'
}

/** 配置帮助页的地址（带本项对应的章节锚点）；没有对应章节时返回 `null`。 */
function helpHrefOf(field: StatusField): string | null {
  const anchor = metricHelpAnchor(field.item)
  if (!anchor) return null

  return router.resolve({ name: 'host-metrics-help', hash: anchor }).href
}

/**
 * 右侧的状态文本与语义色。
 *
 * ⚠️ 状态文案收口在 `useHostMetricsStatus` 里：页脚、概览区、状态页
 * 说的是同一件事，三处各写一遍 switch 迟早会漂移。
 *
 * ⚠️ **必须解构成顶层 ref**：模板只对 setup 返回的**顶层** ref 自动解包，
 * `status.text` 里的 `text` 是对象里的属性，模板会把它当普通对象渲染成
 * `[object Object]`（而且 vue-tsc 对插值不报错，只有 `:description` 这类
 * 属性绑定才会报出来——这类坑只能靠解构根治）。
 */
const {
  text: statusText,
  tone: statusTone,
  absoluteTime: statusAbsoluteTime,
  title: statusTitle
} = useHostMetricsStatus()

/** 状态文本的语义色：异常态比正常态更显眼，正常态保持弱化。 */
const statusToneClass = computed(() => {
  switch (statusTone.value) {
    case 'down':
      return 'text-status-down'
    case 'warn':
      return 'text-status-warn'
    default:
      return 'text-content-faint'
  }
})

/** 进入该主机的趋势页。 */
function goTrends(): void {
  const id = current.value?.id
  if (!id) return

  router.push({ name: 'host-status', params: { hostId: id } })
}
</script>

<template>
  <!--
    ⚠️ **用 fixed 定位，不用 flex 兄弟节点**：根布局是 `min-h-screen flex flex-col`
    ——「至少一屏」而不是「恰好一屏」。内容比一屏长时，整条高度链变成内容高度，
    滚的是**文档**而不是内容区，底栏作为 flex 最后一个子元素会被推到屏幕之外
    （症状是「底栏根本没渲染」，而它其实在页面最下面 thousands 像素处）。
    改成 fixed 后它恒定贴在视口底部，与滚动无关。
    内容区因此需要 `lg:pb-[var(--statusbar-h)]` 让出这 32px，否则最后一行永远被压在底下。

    ⚠️ **全局页整段不渲染**：页脚随当前主机显示，返回全局页面时收起。
    高度令牌由 `AppLayout` 的 `.statusbar-hidden` 一并归零（见 main.css），
    否则主内容与侧栏会一直给一个不存在的页脚留白。
  -->
  <div
    v-if="current"
    class="fixed inset-x-0 bottom-0 z-30 hidden lg:grid h-[var(--statusbar-h)] grid-cols-[1fr_auto_1fr] items-center gap-3 px-4 border-t border-line-subtle bg-surface-card/95 backdrop-blur-sm text-[11px] text-content-faint select-none"
  >
    <!-- 左：mock 标记（占位但保留网格列，中列才落在视口中线上） -->
    <div class="flex min-w-0 items-center gap-1.5">
      <span
        v-if="mockEnabled"
        class="app-chip bg-amber-500/15 text-amber-600 dark:text-amber-400 ring-amber-500/40 font-semibold"
        role="status"
      >
        <span class="i-carbon-debug text-xs" aria-hidden="true" />
        {{ t('statusbar.mock') }}
      </span>
    </div>

    <!-- 中：性能读数整组（视口居中） -->
    <div class="flex min-w-0 items-center justify-center gap-2 overflow-hidden">
      <!-- 连接方式：图标 + 可读名称（悬停与读屏都能拿到具体方式） -->
      <span
        class="flex shrink-0 items-center gap-1"
        :title="connectionLabel"
        :aria-label="connectionLabel"
      >
        <span class="leading-none" :class="connectionIcon" aria-hidden="true" />
      </span>

      <!-- 主机名 -->
      <span class="shrink-0 font-medium text-content-muted app-truncate">
        {{ current.name }}
      </span>

      <!-- 其余字段 -->
      <template v-for="field in fields" :key="field.key">
        <span class="shrink-0 text-content-faint" aria-hidden="true">·</span>

        <!--
          ⚠️ **指标项挂浮层**：reference 插槽必须是**单一元素**——
          EP 的 `ElOnlyChild` 取插槽里的第一个节点并把触发器的事件处理器挂上去，
          塞多个节点（或塞一个多根 fragment 的组件）会让指令挂不上去，
          症状是「点了没反应 / 永远弹不出来」。
        -->
        <!--
          ⚠️ `trigger` 必须写成 **`:trigger`（动态绑定）**。
          写成静态属性 `trigger="['hover', 'focus']"` 时，Vue **不会**解析它——
          模板表达式只在 `:prop` 形式下才求值，静态属性拿到的是字面字符串
          `"['hover', 'focus']"`。
          而 EP 的 `isTriggerType` 只认「数组里有这一项」或「字符串正好等于这一项」，
          拿到那串字面量时**两者都不成立** ⇒ 触发器判定为「什么都不是」⇒
          **浮层永远不打开**。
          症状极具误导性：DOM 里浮层内容齐全（读 `.el-popover` 的 text 能读到
          「缺值 / 找不到目标网卡 / 打开配置帮助」），但它 `display:none`，
          鼠标悬停、键盘聚焦、点按都毫无反应——
          看着像「浮层渲染了但触发器没生效」。
        -->
        <el-popover
          v-if="field.item"
          placement="top"
          :width="280"
          :trigger="popoverTriggers"
        >
          <template #reference>
            <button
              type="button"
              class="flex shrink-0 cursor-help items-center gap-1 border-0 bg-transparent p-0 text-[11px] focus:outline-none focus-visible:ring-2 focus-visible:ring-brand-400"
              :aria-label="`${field.label} ${field.value}`"
            >
              <span class="text-content-faint">{{ field.label }}</span>
              <span
                class="app-tabular"
                :class="field.value === MISSING ? 'text-content-faint' : 'text-content-muted'"
              >
                {{ field.value }}
              </span>
            </button>
          </template>

          <div class="space-y-1.5 text-xs">
            <div class="flex items-baseline justify-between gap-2">
              <span class="font-medium text-content-strong">{{ field.label }}</span>
              <span class="app-tabular text-content-muted">{{ field.value }}</span>
            </div>

            <p v-if="stateTextOf(field)" class="text-content-faint">
              {{ stateTextOf(field) }}
            </p>

            <p v-if="reasonTextOf(field)" class="text-content-faint">
              {{ reasonTextOf(field) }}
            </p>

            <!--
              ⚠️ `@mousedown.prevent`：不让这次按下把焦点带走。
              焦点一走，`focus` 触发就会关闭浮层，链接还没点着就没了。
            -->
            <a
              v-if="needsHelp(field) && helpHrefOf(field)"
              :href="helpHrefOf(field) ?? undefined"
              target="_blank"
              rel="noopener"
              class="inline-flex items-center gap-0.5 text-brand-600 dark:text-brand-400 hover:underline"
              @mousedown.prevent
            >
              {{ t('hostMetrics.help.open') }}
              <span class="i-carbon-launch text-xs" aria-hidden="true" />
            </a>
          </div>
        </el-popover>

        <!-- 非指标项（Docker 版本）：只有值，没有「为什么」可言 -->
        <span v-else class="flex shrink-0 items-center gap-1">
          <span class="text-content-faint">{{ field.label }}</span>
          <span
            class="app-tabular"
            :class="field.value === MISSING ? 'text-content-faint' : 'text-content-muted'"
          >
            {{ field.value }}
          </span>
        </span>
      </template>
    </div>

    <!-- 右：更新时间与趋势入口 -->
    <div class="flex min-w-0 items-center justify-end gap-2">
      <span class="truncate" :class="statusToneClass" :title="statusTitle">
        {{ statusText }}
      </span>

      <!--
        首次请求失败时给一个重试入口。
        ⚠️ 只在「失败」时出现：「更新中断」不该催着重试（重试也拿不到新数据，
        该做的是去查 Agent），而「正在读取」时更不该有。
      -->
      <button
        v-if="metrics.state === 'failed'"
        type="button"
        class="flex shrink-0 items-center gap-0.5 text-brand-600 dark:text-brand-400 hover:underline"
        @click="metrics.retry()"
      >
        <span class="i-carbon-renew" aria-hidden="true" />
        {{ t('hostMetrics.retry') }}
      </button>

      <!-- 窄桌面收起独立更新时间，详情在悬停提示里 -->
      <span class="hidden shrink-0 app-tabular text-content-faint xl:inline">
        {{ statusAbsoluteTime }}
      </span>

      <button
        type="button"
        class="flex shrink-0 items-center gap-0.5 text-brand-600 dark:text-brand-400 hover:underline"
        @click="goTrends"
      >
        {{ t('hostMetrics.trend') }}
        <span class="i-carbon-arrow-right text-xs" aria-hidden="true" />
      </button>
    </div>
  </div>
</template>
