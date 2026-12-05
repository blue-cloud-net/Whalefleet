<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { ElMessage } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { ApiRequestError } from '@/api'
import { listHostEvents } from '@/api/audit'
import {
  AUDIT_OUTCOMES,
  auditActionLabel,
  auditOutcomeKey,
  auditOutcomeTone
} from '@/utils/audit-display'
import { formatDateTime } from '@/utils/datetime'
import type { AuditLogEntry, AuditLogQuery, AuditOutcome } from '@/types/api'

/**
 * 主机侧「事件」页 = 按当前主机过滤的**活动日志**（0.9.0 转正）。
 *
 * ## 为什么这页不是 Docker Events 流
 * 它回答的是「谁在这台主机上做了什么」，而不是守护进程自己发出的容器事件。
 * 两者都会出现「容器 foo 停止」这种字样，但前者带操作人、后者带退出码——
 * 混在一起会让人以为「没人动过它却停了」这件事能在这里查到原因。
 *
 * ## 为什么只有活动日志，没有认证日志
 * 登录 / 登出不绑定主机，硬塞进这里只会让「这台主机上发生过什么」变得不可信。
 * 认证日志在管理端的「审计日志」页。
 *
 * ## 为什么筛选维度比管理端少
 * 目标类型与主机都已被路径固定，再给一组筛选框等于让人重复选同一个值。
 * 保留的只有真正能区分记录的三个：关键字、操作人、结果。
 *
 * ## 手机端形态（0.20.0 移动端适配，任务 S16）
 *
 * 手机上是一列**卡片**：事件类型（动作）+ 主体（目标）+ 时间 + 说明。
 * 点开是**全屏单栏**的详情。
 *
 * ⚠️ 这页是**主机作用域**的：主机离线时后端会回 1301（`HostUnreachable`），
 * 而这里**没有快照**可展示 ⇒ 反馈态必须是 `offline`（状态未知），
 * 绝不能显示「这台主机上没有事件」——那会被读成「主机是干净的」。
 */
const { t } = useI18n()
const route = useRoute()
const isMobile = useMobileLayout()

/** URL 上的 hostId（主机名）。以它为准而不是 store——深链进入时 store 可能还没写入。 */
const hostId = computed(() => String(route.params.hostId ?? ''))

const items = ref<AuditLogEntry[]>([])
const total = ref(0)
const pageIndex = ref(0)
const pageSize = ref(20)
const loading = ref(false)

const search = ref('')
const actor = ref('')
const outcome = ref<AuditOutcome | ''>('')

/** 时间范围（`YYYY-MM-DD`）。**空 = 不筛选**（服务端此时取最近 7 天）。 */
const dateFrom = ref('')
const dateTo = ref('')

/** 手机端的错误信息与错误码（失败态要区分「主机离线」与「一般失败」）。 */
const mobileError = ref<string | null>(null)
const mobileErrorCode = ref<number | null>(null)

/** 页脚文案。 */
const rangeText = computed(() => {
  if (total.value === 0) return t('audit.empty')

  const from = pageIndex.value * pageSize.value + 1
  const to = Math.min(total.value, from + items.value.length - 1)

  return t('audit.range', { from, to, total: total.value })
})

/** 组装查询条件（空串一律不发）。 */
function buildQuery(): AuditLogQuery {
  const query: AuditLogQuery = {
    pageIndex: pageIndex.value,
    pageSize: pageSize.value
  }

  if (search.value.trim().length > 0) query.search = search.value.trim()
  if (actor.value.trim().length > 0) query.actor = actor.value.trim()
  if (outcome.value !== '') query.outcome = outcome.value
  if (dateFrom.value) query.from = `${dateFrom.value}T00:00:00.000Z`
  if (dateTo.value) query.to = `${dateTo.value}T23:59:59.999Z`

  return query
}

/** 加载当前页。 */
async function load(): Promise<void> {
  if (!hostId.value) return

  loading.value = true
  mobileError.value = null
  mobileErrorCode.value = null

  try {
    const result = await listHostEvents(hostId.value, buildQuery())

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
    dateFrom.value !== '' ||
    dateTo.value !== ''
)

/** 总页数（服务端分页）。 */
const pageCount = computed(() =>
  pageSize.value > 0 ? Math.ceil(total.value / pageSize.value) : 0
)

/**
 * 反馈态：加载 / 空清单 / 筛选无结果 / 权限不足 / 主机离线 / 请求失败。
 *
 * ⚠️ 主机离线（1301）且**没有快照** ⇒ 显示「状态未知」，不是「没有事件」。
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (mobileError.value !== null) {
    if (mobileErrorCode.value === 1500 || mobileErrorCode.value === 1501) return 'forbidden'
    if (mobileErrorCode.value === 1301) return 'offline'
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
  draftFrom.value = dateFrom.value
  draftTo.value = dateTo.value
  filterOpen.value = true
}

/** 应用筛选：写回共用查询并回到第一页。 */
function applyFilters(): void {
  search.value = draftSearch.value.trim()
  actor.value = draftActor.value.trim()
  outcome.value = draftOutcome.value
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
  dateFrom.value = ''
  dateTo.value = ''
  pageIndex.value = 0
  void load()
}

/** 页面级动作（页头 `⋯`）：刷新。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('audit.refresh'), icon: 'i-carbon-renew', run: load }
])

/**
 * 行级动作（卡片右侧**唯一**的 `⋯`）：查看详情。
 *
 * ⚠️ 事件页是**只读**的：没有会改数据的动作，行菜单里只有「查看详情」。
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

/**
 * 切换主机：清空筛选并回到第一页。
 *
 * 不清筛的话，上一台主机上敲的操作人会一直生效，界面表现为「这台主机没有任何操作」——
 * 而记录其实一直有，只是被一个看不见的条件挡住了。
 */
watch(hostId, () => {
  items.value = []
  total.value = 0
  pageIndex.value = 0
  search.value = ''
  actor.value = ''
  outcome.value = ''
  dateFrom.value = ''
  dateTo.value = ''
  void load()
})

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
      :title="t('nav.events')"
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
      <div class="events-mobile-filters">
        <button type="button" class="events-mobile-filter-button" @click="openFilters">
          <span class="i-carbon-filter" aria-hidden="true" />{{ t('mobile.common.filter') }}
        </button>
        <span class="events-mobile-filter-summary" :title="filterSummary">
          {{ filterSummary }}
        </span>
      </div>

      <!--
        事件卡片：标题 = 事件类型（动作），徽标 = 结果，摘要 = 主体 / 操作人 / 时间。
        ⚠️ **说明（detail）放在卡片的末位**并让它可省略：
        说明常常是一整段 JSON 片段，完整内容在详情里。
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
        <span v-if="entry.targetName">{{ entry.targetName }}</span>
        <span>{{ entry.actorName }}</span>
        <span>{{ formatDateTime(entry.occurredAt) }}</span>
      </MobileResourceCard>
    </MobileResourceList>

    <template v-else>
      <PageHeader
        icon="i-carbon-events"
        :title="t('nav.events')"
        :subtitle="t('page.events.title')"
        narrow
      >
        <template #actions>
          <el-button :loading="loading" @click="load">{{ t('audit.refresh') }}</el-button>
        </template>
      </PageHeader>

      <div class="app-section flex flex-col gap-3">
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
            <el-table-column :label="t('audit.col.target')" min-width="180">
              <template #default="{ row }">
                <span class="font-mono text-xs">{{ row.targetName ?? '—' }}</span>
              </template>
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
      <form class="events-mobile-filter-form" @submit.prevent="applyFilters">
        <label class="events-mobile-field">
          <span>{{ t('audit.filter.search') }}</span>
          <input v-model="draftSearch" type="search" class="events-mobile-input" />
        </label>
        <label class="events-mobile-field">
          <span>{{ t('audit.filter.actor') }}</span>
          <input v-model="draftActor" type="search" class="events-mobile-input" />
        </label>
        <label class="events-mobile-field">
          <span>{{ t('audit.filter.outcome') }}</span>
          <select v-model="draftOutcome" class="events-mobile-input">
            <option value="">{{ t('audit.filter.anyOutcome') }}</option>
            <option v-for="item in AUDIT_OUTCOMES" :key="item" :value="item">
              {{ t(auditOutcomeKey(item)) }}
            </option>
          </select>
        </label>
        <!--
          时间范围：两个**原生日期输入**。
          ⚠️ 用原生控件而不是 `el-date-picker`：EP 的日期面板在窄屏里
          要横跨屏幕拖动，而原生控件在手机上就是系统级的日期选择器。
        -->
        <div class="events-mobile-field">
          <span>{{ t('audit.filter.timeRange') }}</span>
          <div class="events-mobile-dates">
            <input
              v-model="draftFrom"
              type="date"
              class="events-mobile-input"
              :aria-label="t('audit.filter.from')"
            />
            <input
              v-model="draftTo"
              type="date"
              class="events-mobile-input"
              :aria-label="t('audit.filter.to')"
            />
          </div>
        </div>
        <div class="events-mobile-filter-actions">
          <button type="button" class="events-mobile-button" @click="filterOpen = false">
            {{ t('common.cancel') }}
          </button>
          <button type="submit" class="events-mobile-button events-mobile-button--primary">
            {{ t('mobile.common.apply') }}
          </button>
        </div>
      </form>
    </el-drawer>

    <!--
      详情：手机上是**全屏单栏**（不是抽屉）。
      ⚠️ 桌面表格里「说明」是一列被截断的摘要；详情里必须给全文——
      事件的说明往往就是「具体做了什么」的唯一依据。
    -->
    <el-dialog
      v-if="isMobile"
      v-model="detailVisible"
      :title="t('nav.events')"
      :fullscreen="mobile"
      :class="{ 'mobile-form-dialog': mobile }"
      :style="style"
      :before-close="beforeClose"
    >
      <div v-if="detailEntry" class="events-mobile-detail">
        <StatusBadge :tone="auditOutcomeTone(detailEntry.outcome)">
          {{ t(auditOutcomeKey(detailEntry.outcome)) }}
        </StatusBadge>
        <p class="events-mobile-detail-action">
          {{ auditActionLabel(detailEntry.action, (key) => t(key)) }}
        </p>
        <dl class="events-mobile-detail-fields">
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
/* 筛选行：入口 + 条件摘要。 */
.events-mobile-filters {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
}
.events-mobile-filter-button {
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
.events-mobile-filter-summary {
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* 筛选抽屉：字段纵向排列，每个控件 ≥44px。 */
.events-mobile-filter-form {
  display: grid;
  gap: .75rem;
  padding-bottom: var(--space-4);
}
.events-mobile-field {
  display: grid;
  gap: .25rem;
  min-width: 0;
}
.events-mobile-field > span {
  color: rgb(var(--text-muted));
  font-size: .8125rem;
}
.events-mobile-input {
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
.events-mobile-dates {
  display: flex;
  gap: .5rem;
  min-width: 0;
}
.events-mobile-dates > * {
  flex: 1 1 0;
  min-width: 0;
}
.events-mobile-filter-actions {
  display: flex;
  justify-content: flex-end;
  gap: .5rem;
}
.events-mobile-button {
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
.events-mobile-button--primary {
  border-color: transparent;
  background: rgb(var(--brand-500));
  color: #fff;
  font-weight: 600;
}

/* 详情：字段逐行成对，说明给全文，不出现横向滚动。 */
.events-mobile-detail {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .75rem;
}
.events-mobile-detail-action {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  font-weight: 600;
  line-height: 1.5;
  overflow-wrap: anywhere;
}
.events-mobile-detail-fields {
  display: grid;
  gap: .5rem;
  margin: 0;
}
.events-mobile-detail-fields > div {
  display: grid;
  grid-template-columns: minmax(0, 5rem) minmax(0, 1fr);
  gap: .5rem;
}
.events-mobile-detail-fields dt {
  color: rgb(var(--text-faint));
  font-size: .8125rem;
}
.events-mobile-detail-fields dd {
  min-width: 0;
  margin: 0;
  color: rgb(var(--text-body));
  font-size: .875rem;
  overflow-wrap: anywhere;
}
</style>
