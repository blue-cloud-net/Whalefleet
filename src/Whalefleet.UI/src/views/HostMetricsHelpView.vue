<script setup lang="ts">
import { computed, nextTick, onMounted, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import {
  METRIC_REASON_ACTION_KEYS,
  METRIC_REASON_KEYS
} from '@/utils/host-metrics'

/**
 * 宿主机指标的**配置帮助页**（0.19.0）。
 *
 * ## 它为什么在站内，而不是一篇 README
 * 页脚与概览页的每一项读数都可能显示「—」。「—」本身不说任何话，
 * 用户真正想知道的是「**为什么没有**」与「**我该改哪里**」——
 * 而这两个答案的长度差异极大：原因一句话就能说完，改法却要三行命令。
 * 所以页脚只放**原因**（一句话，浮层里），把**改法**放在本页，
 * 由浮层里的「打开配置帮助 ↗」带着**具体的章节**跳过来。
 *
 * ## 为什么用 URL hash 定位章节
 * 「打开配置帮助 ↗」开的是**新标签页**（用户要留着原来的页脚继续看）。
 * 新标签页里要落到具体章节，就只能靠 URL 里的锚点——
 * 站内路由没有 `?section=` 这类参数（那会让「这一页是哪个章节」变成两份状态：
 * 路由参数与 hash 打架时，浏览器前进后退的行为会变得不可预测）。
 * hash 是浏览器原生支持、且与 vue-router 的 hash 路由约定一致的做法。
 *
 * ## ⚠️ 章节 id 与 URL 锚点必须逐字对应
 * 锚点写错的后果不是「跳不过去」，而是**跳到页面顶部**——
 * 用户以为「这节里没有我的问题」，于是去别处找。
 * 因此下面每一节的 `id` 与 `METRIC_HELP_ANCHORS` 里的锚点是一一对应的，
 * 改动时两处必须同步。
 */
const route = useRoute()
const { t } = useI18n()

/**
 * 章节清单。
 *
 * `id` 同时是**页面内的锚点 id**与**URL 里的 hash**。
 */
const SECTIONS = [
  { id: 'collection', titleKey: 'hostMetricsHelp.collection.title' },
  { id: 'disk', titleKey: 'hostMetricsHelp.disk.title' },
  { id: 'network', titleKey: 'hostMetricsHelp.network.title' },
  { id: 'compose', titleKey: 'hostMetricsHelp.compose.title' },
  { id: 'compat', titleKey: 'hostMetricsHelp.compat.title' },
  { id: 'reasons', titleKey: 'hostMetricsHelp.reasons.title' }
] as const

/**
 * 缺值原因码（表格的行）。
 *
 * ⚠️ **不拼 i18n key**：原因码到词条的映射写在
 * `utils/host-metrics.ts` 的 `METRIC_REASON_KEYS` / `METRIC_REASON_ACTION_KEYS` 两张显式表里。
 * 拼出来的好处是少写两张表，代价是 key 写错时 vue-i18n **只告警不报错**，
 * 界面上会直接显示 `hostMetricsHelp.reasons.notMounted.action` 这种原始路径。
 */
const REASON_CODES = [
  'collection-disabled',
  'not-mounted',
  'permission-denied',
  'path-mismatch',
  'interface-missing',
  'agent-too-old',
  'unsupported-platform',
  'awaiting-sample',
  'parse-failed'
] as const

/** 目录条目。 */
const sections = computed(() =>
  SECTIONS.map((section) => ({ id: section.id, title: t(section.titleKey) }))
)

/** 原因对照表的行。 */
const reasons = computed(() =>
  REASON_CODES.map((code) => ({
    code,
    meaningKey: METRIC_REASON_KEYS[code] ?? null,
    actionKey: METRIC_REASON_ACTION_KEYS[code] ?? null
  }))
)

/** compose 示例片段（代码不是文案，不进 i18n）。 */
const composeSnippet = `services:
  direct:
    environment:
      # 采集器去目录里的哪个文件读网卡计数（与下面的挂载点配套）
      LocalHostMetrics__NetworkDevicePath: /run/host-metrics/net/dev
    volumes:
      # 网卡计数器：必须挂「目录」——挂单个文件 /proc/1/net/dev 会直接失败
      - type: bind
        source: /proc/1/net
        target: /run/host-metrics/net
        read_only: true
        bind:
          create_host_path: false
      # 磁盘探针目录：须与 Docker 数据根目录同一文件系统
      - type: bind
        source: /var/lib/docker
        target: /run/host-metrics/disk-probe
        read_only: true
        bind:
          create_host_path: false`

/** 当前 URL hash 指向的章节 id（去掉 `#`）。 */
const activeSection = computed(() => String(route.hash ?? '').replace(/^#/, ''))

/**
 * 滚动到 hash 指向的章节。
 *
 * ⚠️ **要等一帧**：路由切换后内容组件才被挂载，
 * 直接 `getElementById` 会拿到 `null`（此时看起来像是「锚点写错了」）。
 */
function scrollToHash(): void {
  const id = activeSection.value
  if (!id) return

  nextTick(() => {
    const element = document.getElementById(id)
    element?.scrollIntoView({ behavior: 'smooth', block: 'start' })
  })
}

onMounted(scrollToHash)

watch(() => route.hash, scrollToHash)
</script>

<template>
  <div>
    <PageHeader
      icon="i-carbon-help"
      :title="t('hostMetricsHelp.title')"
      :subtitle="t('hostMetricsHelp.subtitle')"
    />

    <div class="app-section grid grid-cols-1 lg:grid-cols-[220px_1fr] gap-4">
      <!-- 目录 -->
      <nav class="lg:sticky lg:top-4 lg:self-start" :aria-label="t('hostMetricsHelp.toc')">
        <p class="mb-2 text-xs font-medium text-content-faint">
          {{ t('hostMetricsHelp.toc') }}
        </p>

        <ul class="space-y-1">
          <li v-for="section in sections" :key="section.id">
            <!--
              ⚠️ 触控目标不小于 44px（`min-h-11`）。
              这里原先是 `py-1` ⇒ 实测高度只有 28px——在手机上是个难点。
              `items-center` 让文字在加高后的行里仍然居中。
            -->
            <RouterLink
              :to="{ name: 'host-metrics-help', hash: `#${section.id}` }"
              class="flex min-h-11 items-center rounded px-2 py-1 text-sm hover:bg-surface-card-hover"
              :class="
                activeSection === section.id
                  ? 'bg-surface-card-hover font-medium text-content-strong'
                  : 'text-content-muted'
              "
            >
              {{ section.title }}
            </RouterLink>
          </li>
        </ul>
      </nav>

      <div class="space-y-4">
        <!-- 采集方式与开关 -->
        <SectionCard :title="t('hostMetricsHelp.collection.title')">
          <p class="whitespace-pre-line text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.collection.body') }}
          </p>
        </SectionCard>

        <!-- 磁盘使用率 -->
        <SectionCard :title="t('hostMetricsHelp.disk.title')">
          <p class="whitespace-pre-line text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.disk.body') }}
          </p>
        </SectionCard>

        <!-- 双向网速 -->
        <SectionCard :title="t('hostMetricsHelp.network.title')">
          <p class="whitespace-pre-line text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.network.body') }}
          </p>
        </SectionCard>

        <!-- compose 示例 -->
        <SectionCard :title="t('hostMetricsHelp.compose.title')">
          <p class="text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.compose.body') }}
          </p>

          <pre
            class="mt-3 overflow-x-auto rounded-lg border border-line-subtle bg-surface-card-hover px-3 py-2 text-[11px] leading-relaxed text-content-muted"
          >{{ composeSnippet }}</pre>
        </SectionCard>

        <!-- 兼容范围 -->
        <SectionCard :title="t('hostMetricsHelp.compat.title')">
          <p class="whitespace-pre-line text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.compat.body') }}
          </p>
        </SectionCard>

        <!-- 缺值原因对照 -->
        <SectionCard :title="t('hostMetricsHelp.reasons.title')">
          <p class="text-sm leading-relaxed text-content-muted">
            {{ t('hostMetricsHelp.reasons.intro') }}
          </p>

          <div class="mt-3 overflow-x-auto">
            <table class="w-full text-left text-sm">
              <thead>
                <tr class="border-b border-line-subtle text-xs text-content-faint">
                  <th class="py-1.5 pr-3 font-medium">
                    {{ t('hostMetricsHelp.reasons.columns.code') }}
                  </th>
                  <th class="py-1.5 pr-3 font-medium">
                    {{ t('hostMetricsHelp.reasons.columns.meaning') }}
                  </th>
                  <th class="py-1.5 font-medium">
                    {{ t('hostMetricsHelp.reasons.columns.action') }}
                  </th>
                </tr>
              </thead>

              <tbody>
                <tr
                  v-for="row in reasons"
                  :key="row.code"
                  class="border-b border-line-subtle/60 align-top"
                >
                  <td class="py-1.5 pr-3">
                    <code class="app-tabular text-[11px] text-content-faint">{{ row.code }}</code>
                  </td>
                  <td class="py-1.5 pr-3 text-content-muted">
                    {{ row.meaningKey ? t(row.meaningKey) : '—' }}
                  </td>
                  <td class="py-1.5 text-content-muted">
                    {{ row.actionKey ? t(row.actionKey) : '—' }}
                  </td>
                </tr>
              </tbody>
            </table>
          </div>
        </SectionCard>
      </div>
    </div>
  </div>
</template>
