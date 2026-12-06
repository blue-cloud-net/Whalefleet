<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileActivityTabs from '@/components/common/MobileActivityTabs.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { ApiRequestError } from '@/api'
import { exportAuditLogs, listAuditLogs, type AuditCategory } from '@/api/audit'
import {
  AUDIT_OUTCOMES,
  AUDIT_TARGET_TYPES,
  auditActionLabel,
  auditOutcomeKey,
  auditOutcomeTone
} from '@/utils/audit-display'
import { formatDateTime } from '@/utils/datetime'
import type { AuditLogEntry, AuditLogQuery, AuditOutcome } from '@/types/api'

/**
 * 操作审计（0.9.0）：认证日志 + 活动日志两页。
 *
 * ## 为什么两页共用一个组件
 * 两者的差别只有「有没有目标 / 主机」与「筛选维度少两个」——表格、分页、导出全都一样。
 * 拆成两个组件意味着两套分页逻辑，而分页夹紧（pageSize 上限 100、页码回显）一旦分叉，
 * 就会出现「这边翻到 5 页、那边只给 3 页」这种只能靠对比才发现的偏差。
 *
 * ## 为什么不复用 ListToolbar
 * 那个组件是给「资源列表」用的（搜索 + 状态筛选 + 批量动作 + 列设置）。
 * 审计是**只读**的，套进去会带出一排永远禁用的批量按钮。
 *
 * ## 为什么时间默认不填
 * 服务端在时间省略时取**最近 7 天**——审计表只增不减，不设窗口的查询会随运行时间变慢。
 * 界面把这个口径写在提示里，而不是偷偷替用户填一个日期。
 *
 * ## 手机端形态（0.20.0 移动端适配，任务 S16）
 *
 * 手机上是一列**卡片**：每条审计记录一张卡（操作者 / 动作 / 目标 / 时间），
 * 点开是**全屏单栏**的详情。
 *
 * ⚠️ 审计表在桌面上有 8 列（时间 / 操作者 / 动作 / 目标 / 主机 / 结果 / IP / 说明），
 * 在 390px 宽里只能横向滚动才看得全——而横向滚动在审计页尤其危险：
 * 用户会漏看「结果」这一列，把「被拒绝」当成「成功」。
 * 所以手机端把「结果」提到**徽标位**（标题行右侧），一眼可见。
 *
 * ## 手机端为什么多给了「时间范围」
 * 桌面表格没有时间维度，但审计表只增不减：手机上想查「上周三下午发生了什么」，
 * 没有时间窗就只能一页页翻。服务端本来就支持 `from` / `to`（省略时取最近 7 天），
 * 手机端把它做成**两个日期输入**（原生 `<input type="date">`），筛选仍走服务端。
 */
const { t } = useI18n()
const isMobile = useMobileLayout()

type Category = AuditCategory

const category = ref<Category>('authentication')
const items = ref<AuditLogEntry[]>([])
const total = ref(0)
const pageIndex = ref(0)
const pageSize = ref(20)
const loading = ref(false)
const exporting = ref(false)

const search = ref('')
const outcome = ref<AuditOutcome | ''>('')
const targetType = ref('')
const actor = ref('')

/** 时间范围（`YYYY-MM-DD`）。**空 = 不筛选**（服务端此时取最近 7 天）。 */
const dateFrom = ref('')
const dateTo = ref('')

/** 手机端的错误信息与错误码（失败态要区分「没权限」与「一般失败」）。 */
const mobileError = ref<string | null>(null)
const mobileErrorCode = ref<number | null>(null)

/** 当前页签是否为活动日志（只有它才有目标 / 主机列与这两项筛选）。 */
const isActivity = computed(() => category.value === 'activity')

/** 页脚文案。 */
const rangeText = computed(() => {
  if (total.value === 0) return t('audit.empty')

  const from = pageIndex.value * pageSize.value + 1
  const to = Math.min(total.value, from + items.value.length - 1)

  return t('audit.range', { from, to, total: total.value })
})

/**
 * 组装查询条件。
 *
 * 空串一律不发：后端把「空串」与「不筛选」当同一件事，但发送空串会让
 * 浏览器地址栏的复制分享变得更嘈杂，也让日志里的请求体更难读。
 */
function buildQuery(): AuditLogQuery {
  const query: AuditLogQuery = {
    pageIndex: pageIndex.value,
    pageSize: pageSize.value
  }

  if (search.value.trim().length > 0) query.search = search.value.trim()
  if (actor.value.trim().length > 0) query.actor = actor.value.trim()
  if (outcome.value !== '') query.outcome = outcome.value
  if (isActivity.value && targetType.value !== '') query.targetType = targetType.value
  if (dateFrom.value) query.from = `${dateFrom.value}T00:00:00.000Z`
  if (dateTo.value) query.to = `${dateTo.value}T23:59:59.999Z`

  return query
}

/** 加载当前页。 */
async function load(): Promise<void> {
  loading.value = true
  mobileError.value = null
  mobileErrorCode.value = null

  try {
    const result = await listAuditLogs(category.value, buildQuery())

    items.value = result.items
    total.value = result.total
    pageIndex.value = result.pageIndex
    pageSize.value = result.pageSize
  } catch (error) {
    items.value = []
    total.value = 0
    mobileErrorCode.value = error instanceof ApiRequestError ? error.code : null
    mobileError.value = error instanceof ApiRequestError ? error.message : t('audit.loadFailed')
    ElMessage.error(mobileError.value)
  } finally {
    loading.value = false
  }
}

/** 切换页签：页码归零并重新加载（否则会停在上一个页签的第 N 页）。 */
function onCategoryChange(name: string | number): void {
  category.value = name === 'activity' ? 'activity' : 'authentication'
  pageIndex.value = 0
  void load()
}

/** 筛选变化：回到第一页。 */
function onFilterChange(): void {
  pageIndex.value = 0
  void load()
}

/** 翻页。 */
function onPageChange(next: number): void {
  pageIndex.value = next
  void load()
}

/**
 * 导出当前筛选结果。
 *
 * ⚠️ 导出走**独立请求**（不复用当前页数据）：它要的是「全部符合条件」的记录，
 * 而不是当前 20 条。服务端会在超过 5 万行时拒绝并给出提示。
 */
async function onExport(): Promise<void> {
  exporting.value = true

  try {
    const blob = await exportAuditLogs(category.value, buildQuery())

    // 失败时后端返回的是 JSON（ApiResult），而 responseType=blob 会把它也当二进制收下。
    if (blob.type.includes('json')) {
      const body = JSON.parse(await blob.text()) as { message?: string }

      ElMessage.error(body.message ?? t('audit.exportFailed'))

      return
    }

    const url = URL.createObjectURL(blob)
    const link = document.createElement('a')
    link.href = url
    link.download = `audit-${category.value}-${new Date().toISOString().slice(0, 16).replace(/[:T]/g, '')}.csv`
    link.click()
    URL.revokeObjectURL(url)

    ElMessage.success(t('audit.exported'))
  } catch (error) {
    ElMessage.error(error instanceof ApiRequestError ? error.message : t('audit.exportFailed'))
  } finally {
    exporting.value = false
  }
}

/** 结果药丸的样式类。 */
function toneClass(entry: AuditLogEntry): string {
  switch (auditOutcomeTone(entry.outcome)) {
    case 'ok':
      return 'text-status-ok'
    case 'warn':
      return 'text-status-warn'
    default:
      return 'text-status-down'
  }
}

/* ==================================================================
 * 手机端
 * ================================================================== */

/** 筛选面板（底部抽屉）。 */
const filterOpen = ref(false)

/** 抽屉打开时把手机底栏藏起来——否则底栏会浮在抽屉之上，盖住「应用」按钮。 */
useHideMobileBottomBar(() => filterOpen.value)

/** 筛选草稿：草稿与「已应用的条件」是两份，只有点「应用」才写回。 */
const draftSearch = ref('')
const draftActor = ref('')
const draftOutcome = ref<AuditOutcome | ''>('')
const draftTargetType = ref('')
const draftFrom = ref('')
const draftTo = ref('')

/** 详情（全屏单栏）。 */
const detailVisible = ref(false)
const detailEntry = ref<AuditLogEntry | null>(null)
const detailBusy = ref(false)

/**
 * 复用「手机全屏面板」的机制：整屏单栏、内容自己滚、面板打开时底栏隐藏。
 *
 * ⚠️ 详情是**只读**的，`dirty` 永远是 false ⇒ 关闭时不会弹「放弃修改？」。
 */
const { mobile, style, beforeClose } = useMobileFormDialog(detailVisible, detailBusy)

/** 已启用的条件摘要（单行省略）。 */
const filterSummary = computed(() =>
  [
    search.value.trim(),
    actor.value.trim(),
    outcome.value ? t(auditOutcomeKey(outcome.value)) : '',
    isActivity.value && targetType.value ? targetType.value : '',
    dateFrom.value || dateTo.value ? t('audit.filter.timeRange') : ''
  ]
    .filter(Boolean)
    .join(' · ')
)

/** 有没有启用筛选。 */
const hasFilter = computed(
  () =>
    search.value.trim() !== '' ||
    actor.value.trim() !== '' ||
    outcome.value !== '' ||
    (isActivity.value && targetType.value !== '') ||
    dateFrom.value !== '' ||
    dateTo.value !== ''
)

/** 总页数（服务端分页）。 */
const pageCount = computed(() =>
  pageSize.value > 0 ? Math.ceil(total.value / pageSize.value) : 0
)

/** 反馈态：加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败。 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (mobileError.value !== null) {
    if (mobileErrorCode.value === 1500 || mobileErrorCode.value === 1501) return 'forbidden'
    return 'error'
  }
  if (items.value.length === 0) return hasFilter.value ? 'no-match' : 'empty'
  return null
})

/** 反馈态的下一步：筛选无结果 → 清除筛选。 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'no-match') {
    return {
      label: t('mobile.common.clearFilters'),
      icon: 'i-carbon-filter-remove',
      run: clearFilters
    }
  }
  return undefined
})

/**
 * 反馈态的次下一步：**打开筛选面板**。
 *
 * ⚠️ 「筛选无结果」时列表壳的默认插槽不渲染（内容被反馈块顶掉），
 * 筛选入口跟着一起消失 ⇒ 用户只能「清除筛选」，不能改成别的条件。
 */
const mobileSecondaryAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'no-match') {
    return {
      label: t('mobile.common.filter'),
      icon: 'i-carbon-filter',
      run: openFilters
    }
  }
  return undefined
})

/**
 * 反馈态的说明文案。
 *
 * ⚠️ 走 `state-description` 而不是 `MobileResourceList` 的 `empty` prop：
 * `empty` 一旦非空，列表壳**自己**就判定成「清单为空」，
 * 于是有数据时也会被空态顶掉。
 */
const mobileDescription = computed(() =>
  mobileState.value === 'empty' ? t('audit.empty') : undefined
)

/** 打开筛选面板：草稿回到「当前已应用的条件」。 */
function openFilters(): void {
  draftSearch.value = search.value
  draftActor.value = actor.value
  draftOutcome.value = outcome.value
  draftTargetType.value = targetType.value
  draftFrom.value = dateFrom.value
  draftTo.value = dateTo.value
  filterOpen.value = true
}

/** 应用筛选：写回共用查询并回到第一页。 */
function applyFilters(): void {
  search.value = draftSearch.value.trim()
  actor.value = draftActor.value.trim()
  outcome.value = draftOutcome.value
  targetType.value = draftTargetType.value
  dateFrom.value = draftFrom.value
  dateTo.value = draftTo.value
  filterOpen.value = false
  pageIndex.value = 0
  void load()
}

/** 清除全部筛选。 */
function clearFilters(): void {
  search.value = ''
  actor.value = ''
  outcome.value = ''
  targetType.value = ''
  dateFrom.value = ''
  dateTo.value = ''
  pageIndex.value = 0
  void load()
}

/** 页面级动作（页头 `⋯`）：刷新 / 导出。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('audit.refresh'), icon: 'i-carbon-renew', run: load },
  {
    label: t('audit.export'),
    icon: 'i-carbon-download',
    disabled: exporting.value || total.value === 0,
    run: onExport
  }
])

/**
 * 行级动作（卡片右侧**唯一**的 `⋯`）：查看详情。
 *
 * ⚠️ 审计是**只读**的：这一页没有任何会改数据的动作，
 * 所以行菜单里只有「查看详情」一项。
 */
function mobileRowActions(entry: AuditLogEntry): MobileResourceAction[] {
  return [
    {
      label: t('mobile.activityDetail'),
      icon: 'i-carbon-information',
      run: () => openDetail(entry)
    }
  ]
}

/** 点卡片 → 详情（全屏单栏）。 */
function openDetail(entry: AuditLogEntry): void {
  detailEntry.value = entry
  detailVisible.value = true
}

onMounted(() => {
  void load()
})
</script>

<template>
  <div>
    <!--
      手机端：**只挂载这一份**。
      ⚠️ 桌面端的 `<el-table>` 在下面（`v-else`），手机视口下不会被渲染。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('audit.title')"
      :total-label="t('mobile.activityHits', { count: total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="mobileError"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :state-secondary-action="mobileSecondaryAction"
      :state-description="mobileDescription"
      :page-index="pageIndex"
      :page-count="pageCount"
      @change-page="onPageChange"
      @retry="load"
    >
      <!-- 「动态」区的三个子页标签：标题正下方，与其它手机页同一种顶部语言。 -->
      <template #below-heading>
        <MobileActivityTabs />
      </template>

      <!--
        页签（认证日志 / 活动日志）在手机上是一排**文字分段按钮**，
        不是 `el-tabs`：EP 的标签页在窄屏里会横向滚动，且可点区域只有文字那一小条。
      -->
      <div class="audit-mobile-tabs" role="tablist">
        <button
          type="button"
          role="tab"
          class="audit-mobile-tab"
          :class="{ 'is-active': category === 'authentication' }"
          :aria-selected="category === 'authentication'"
          @click="onCategoryChange('authentication')"
        >
          {{ t('audit.tab.authentication') }}
        </button>
        <button
          type="button"
          role="tab"
          class="audit-mobile-tab"
          :class="{ 'is-active': category === 'activity' }"
          :aria-selected="category === 'activity'"
          @click="onCategoryChange('activity')"
        >
          {{ t('audit.tab.activity') }}
        </button>
      </div>

      <div class="audit-mobile-filters">
        <button type="button" class="audit-mobile-filter-button" @click="openFilters">
          <span class="i-carbon-filter" aria-hidden="true" />{{ t('mobile.common.filter') }}
        </button>
        <span class="audit-mobile-filter-summary" :title="filterSummary">
          {{ filterSummary }}
        </span>
      </div>

      <!--
        审计卡片：标题 = 动作，徽标 = 结果，摘要 = 操作者 / 目标 / 主机 / 时间。
        ⚠️ **结果必须在标题行**（徽标位）：它在桌面上是被横向滚动藏起来的那一列，
        而「被拒绝」被当成「成功」是这一页最危险的误读。
      -->
      <MobileResourceCard
        v-for="entry in items"
        :key="entry.id"
        :title="auditActionLabel(entry.action, (key) => t(key))"
        :actions="mobileRowActions(entry)"
        @activate="openDetail(entry)"
      >
        <template #badge>
          <StatusBadge :tone="auditOutcomeTone(entry.outcome)">
            {{ t(auditOutcomeKey(entry.outcome)) }}
          </StatusBadge>
        </template>
        <span>{{ entry.actorName }}</span>
        <span v-if="entry.targetName">{{ entry.targetName }}</span>
        <span v-if="entry.hostName">{{ entry.hostName }}</span>
        <span>{{ formatDateTime(entry.occurredAt) }}</span>
      </MobileResourceCard>
    </MobileResourceList>

    <template v-else>
      <PageHeader
        icon="i-carbon-catalog"
        :title="t('audit.title')"
        :subtitle="t('audit.subtitle')"
        narrow
      >
        <template #actions>
          <el-button :loading="loading" @click="load">{{ t('audit.refresh') }}</el-button>
          <el-button type="primary" :loading="exporting" @click="onExport">
            {{ t('audit.export') }}
          </el-button>
        </template>
      </PageHeader>

      <div class="app-section flex flex-col gap-3">
        <el-tabs :model-value="category" @tab-change="onCategoryChange">
          <el-tab-pane :label="t('audit.tab.authentication')" name="authentication" />
          <el-tab-pane :label="t('audit.tab.activity')" name="activity" />
        </el-tabs>

        <!--
          筛选区：用 el-tabs 的 v-model 需要额外处理类型，这里改用 tab-change 事件，
          model-value 只做单向展示，避免 Category 与 string 的类型来回转换。
        -->
        <div class="flex flex-wrap items-center gap-2">
          <el-input
            v-model="search"
            class="!w-56"
            clearable
            :placeholder="t('audit.filter.search')"
            @change="onFilterChange"
          />
          <el-input
            v-model="actor"
            class="!w-40"
            clearable
            :placeholder="t('audit.filter.actor')"
            @change="onFilterChange"
          />
          <el-select
            v-model="outcome"
            class="!w-36"
            :placeholder="t('audit.filter.outcome')"
            @change="onFilterChange"
          >
            <el-option :label="t('audit.filter.anyOutcome')" value="" />
            <el-option
              v-for="item in AUDIT_OUTCOMES"
              :key="item"
              :label="t(auditOutcomeKey(item))"
              :value="item"
            />
          </el-select>
          <el-select
            v-if="isActivity"
            v-model="targetType"
            class="!w-40"
            :placeholder="t('audit.filter.targetType')"
            @change="onFilterChange"
          >
            <el-option :label="t('audit.filter.anyTarget')" value="" />
            <el-option v-for="item in AUDIT_TARGET_TYPES" :key="item" :label="item" :value="item" />
          </el-select>
          <span class="text-xs text-content-faint">{{ t('audit.windowHint') }}</span>
        </div>

        <div class="app-card overflow-hidden">
          <el-table v-loading="loading" :data="items" size="small" row-key="id">
            <el-table-column :label="t('audit.col.time')" width="170">
              <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
            </el-table-column>
            <el-table-column :label="t('audit.col.actor')" width="140" prop="actorName" />
            <el-table-column :label="t('audit.col.action')" min-width="180">
              <template #default="{ row }">
                <span :title="row.action">{{ auditActionLabel(row.action, (key) => t(key)) }}</span>
              </template>
            </el-table-column>
            <el-table-column v-if="isActivity" :label="t('audit.col.target')" min-width="180">
              <template #default="{ row }">
                <span class="font-mono text-xs">{{ row.targetName ?? '—' }}</span>
              </template>
            </el-table-column>
            <el-table-column v-if="isActivity" :label="t('audit.col.host')" width="120">
              <template #default="{ row }">{{ row.hostName ?? '—' }}</template>
            </el-table-column>
            <el-table-column :label="t('audit.col.outcome')" width="110">
              <template #default="{ row }">
                <span :class="toneClass(row)">{{ t(auditOutcomeKey(row.outcome)) }}</span>
                <span v-if="row.errorCode !== null" class="ml-1 text-xs text-content-faint">
                  {{ row.errorCode }}
                </span>
              </template>
            </el-table-column>
            <el-table-column :label="t('audit.col.clientIp')" width="140">
              <template #default="{ row }">
                <span class="font-mono text-xs">{{ row.clientIp ?? '—' }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('audit.col.detail')" min-width="200">
              <template #default="{ row }">
                <span class="text-xs text-content-muted app-truncate">{{ row.detail ?? '—' }}</span>
              </template>
            </el-table-column>
          </el-table>

          <div class="flex items-center justify-between px-4 py-3">
            <span class="text-xs text-content-faint">{{ rangeText }}</span>
            <el-pagination
              layout="prev, pager, next"
              :current-page="pageIndex + 1"
              :page-size="pageSize"
              :total="total"
              @current-change="onPageChange"
            />
          </div>
        </div>
      </div>
    </template>

    <!--
      筛选抽屉：所有维度都在这里，且**全部走服务端**。
      ⚠️ 「取消」不查询：草稿改到一半时列表仍是原条件。
    -->
    <el-drawer v-model="filterOpen" :title="t('mobile.common.filter')" direction="btt" size="auto">
      <form class="audit-mobile-filter-form" @submit.prevent="applyFilters">
        <label class="audit-mobile-field">
          <span>{{ t('audit.filter.search') }}</span>
          <input v-model="draftSearch" type="search" class="audit-mobile-input" />
        </label>
        <label class="audit-mobile-field">
          <span>{{ t('audit.filter.actor') }}</span>
          <input v-model="draftActor" type="search" class="audit-mobile-input" />
        </label>
        <label class="audit-mobile-field">
          <span>{{ t('audit.filter.outcome') }}</span>
          <select v-model="draftOutcome" class="audit-mobile-input">
            <option value="">{{ t('audit.filter.anyOutcome') }}</option>
            <option v-for="item in AUDIT_OUTCOMES" :key="item" :value="item">
              {{ t(auditOutcomeKey(item)) }}
            </option>
          </select>
        </label>
        <label v-if="isActivity" class="audit-mobile-field">
          <span>{{ t('audit.filter.targetType') }}</span>
          <select v-model="draftTargetType" class="audit-mobile-input">
            <option value="">{{ t('audit.filter.anyTarget') }}</option>
            <option v-for="item in AUDIT_TARGET_TYPES" :key="item" :value="item">
              {{ item }}
            </option>
          </select>
        </label>
        <!--
          时间范围：两个**原生日期输入**。
          ⚠️ 用原生控件而不是 `el-date-picker`：EP 的日期面板在窄屏里
          要横跨屏幕拖动，而原生控件在手机上就是系统级的日期选择器。
        -->
        <div class="audit-mobile-field">
          <span>{{ t('audit.filter.timeRange') }}</span>
          <div class="audit-mobile-dates">
            <input
              v-model="draftFrom"
              type="date"
              class="audit-mobile-input"
              :aria-label="t('audit.filter.from')"
            />
            <input
              v-model="draftTo"
              type="date"
              class="audit-mobile-input"
              :aria-label="t('audit.filter.to')"
            />
          </div>
        </div>
        <div class="audit-mobile-filter-actions">
          <button type="button" class="audit-mobile-button" @click="filterOpen = false">
            {{ t('common.cancel') }}
          </button>
          <button type="submit" class="audit-mobile-button audit-mobile-button--primary">
            {{ t('mobile.common.apply') }}
          </button>
        </div>
      </form>
    </el-drawer>

    <!--
      详情：手机上是**全屏单栏**（不是抽屉）。
      ⚠️ 桌面表格里「说明」是一列被截断的摘要；详情里必须给全文——
      审计的「说明」往往就是判断「为什么被拒绝」的唯一依据。
    -->
    <el-dialog
      v-if="isMobile"
      v-model="detailVisible"
      :title="t('audit.title')"
      :fullscreen="mobile"
      :class="{ 'mobile-form-dialog': mobile }"
      :style="style"
      :before-close="beforeClose"
    >
      <div v-if="detailEntry" class="audit-mobile-detail">
        <StatusBadge :tone="auditOutcomeTone(detailEntry.outcome)">
          {{ t(auditOutcomeKey(detailEntry.outcome)) }}
        </StatusBadge>
        <p class="audit-mobile-detail-action">
          {{ auditActionLabel(detailEntry.action, (key) => t(key)) }}
        </p>
        <dl class="audit-mobile-detail-fields">
          <div>
            <dt>{{ t('audit.col.time') }}</dt>
            <dd>{{ formatDateTime(detailEntry.occurredAt) }}</dd>
          </div>
          <div>
            <dt>{{ t('audit.col.actor') }}</dt>
            <dd>{{ detailEntry.actorName }}</dd>
          </div>
          <div>
            <dt>{{ t('audit.col.target') }}</dt>
            <dd>{{ detailEntry.targetName ?? '—' }}</dd>
          </div>
          <div>
            <dt>{{ t('audit.col.host') }}</dt>
            <dd>{{ detailEntry.hostName ?? '—' }}</dd>
          </div>
          <div>
            <dt>{{ t('audit.col.clientIp') }}</dt>
            <dd>{{ detailEntry.clientIp ?? '—' }}</dd>
          </div>
          <div v-if="detailEntry.errorCode !== null">
            <dt>{{ t('audit.col.outcome') }}</dt>
            <dd>{{ detailEntry.errorCode }}</dd>
          </div>
          <div>
            <dt>{{ t('audit.col.detail') }}</dt>
            <dd>{{ detailEntry.detail ?? '—' }}</dd>
          </div>
        </dl>
      </div>
      <template #footer>
        <el-button @click="detailVisible = false">{{ t('common.close') }}</el-button>
      </template>
    </el-dialog>
  </div>
</template>

<style scoped>
/*
  分段按钮（认证日志 / 活动日志）。
  ⚠️ 触控目标 ≥44px：手机上「点标签」的实际可点区域只有文字那一小条，
  低于 44px 时误触相邻标签的代价是「看错了日志类别」。
*/
.audit-mobile-tabs {
  display: flex;
  gap: .25rem;
  min-width: 0;
}
.audit-mobile-tab {
  flex: 1 1 0;
  min-width: 0;
  min-height: 44px;
  padding: 0 .625rem;
  overflow: hidden;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: rgb(var(--text-muted));
  font: inherit;
  font-size: .875rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.audit-mobile-tab.is-active {
  border-color: rgb(var(--brand-500));
  background: rgb(var(--brand-500) / .1);
  color: rgb(var(--text-strong));
  font-weight: 600;
}

/* 筛选行：入口 + 条件摘要。 */
.audit-mobile-filters {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
}
.audit-mobile-filter-button {
  display: inline-flex;
  flex: none;
  align-items: center;
  gap: .375rem;
  min-height: 44px;
  padding: 0 .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
}
.audit-mobile-filter-summary {
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* 筛选抽屉：字段纵向排列，每个控件 ≥44px。 */
.audit-mobile-filter-form {
  display: grid;
  gap: .75rem;
  padding-bottom: var(--space-4);
}
.audit-mobile-field {
  display: grid;
  gap: .25rem;
  min-width: 0;
}
.audit-mobile-field > span {
  color: rgb(var(--text-muted));
  font-size: .8125rem;
}
.audit-mobile-input {
  min-height: 44px;
  padding-inline: .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
  /* 日期输入在窄屏上默认不缩放 ⇒ 撑破抽屉；锁成 100% 并允许内部收缩。 */
  max-width: 100%;
}
.audit-mobile-dates {
  display: flex;
  gap: .5rem;
  min-width: 0;
}
.audit-mobile-dates > * {
  flex: 1 1 0;
  min-width: 0;
}
.audit-mobile-filter-actions {
  display: flex;
  justify-content: flex-end;
  gap: .5rem;
}
.audit-mobile-button {
  display: inline-flex;
  min-height: 44px;
  align-items: center;
  justify-content: center;
  padding: 0 .875rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: rgb(var(--text-body));
  font: inherit;
  font-size: .875rem;
}
.audit-mobile-button--primary {
  border-color: transparent;
  background: rgb(var(--brand-500));
  color: #fff;
  font-weight: 600;
}

/* 详情：字段逐行成对，说明给全文，不出现横向滚动。 */
.audit-mobile-detail {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .75rem;
}
.audit-mobile-detail-action {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  font-weight: 600;
  line-height: 1.5;
  overflow-wrap: anywhere;
}
.audit-mobile-detail-fields {
  display: grid;
  gap: .5rem;
  margin: 0;
}
.audit-mobile-detail-fields > div {
  display: grid;
  grid-template-columns: minmax(0, 5rem) minmax(0, 1fr);
  gap: .5rem;
}
.audit-mobile-detail-fields dt {
  color: rgb(var(--text-faint));
  font-size: .8125rem;
}
.audit-mobile-detail-fields dd {
  min-width: 0;
  margin: 0;
  color: rgb(var(--text-body));
  font-size: .875rem;
  overflow-wrap: anywhere;
}
</style>
