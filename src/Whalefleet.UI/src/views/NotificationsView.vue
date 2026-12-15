<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileActivityTabs from '@/components/common/MobileActivityTabs.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { describeNotification, useNotificationStore } from '@/stores/notifications'
import { ApiRequestError } from '@/api'
import { listNotifications, markNotificationsRead, removeNotifications } from '@/api/notification'
import { formatDateTime } from '@/utils/datetime'
import type { AlertSeverity, NotificationDto, NotificationSourceKind } from '@/types/api'

/**
 * 通知中心（0.11.0）。
 *
 * ## 手机端形态（0.20.0 移动端适配，任务 S16）
 *
 * 手机上不渲染桌面表格：通知这三页（通知 / 审计 / 事件）都是
 * 「看一眼有什么、点进去看详情」的场景，表格的「操作」列在 390px 宽里
 * 要横向滚动才看得到，而横向滚动在这个场景里只会让人漏掉操作。
 *
 * ## 为什么详情是**全屏单栏**而不是抽屉
 *
 * 通知正文只有一句话，但它带参数（主机名 / 退出码 / 阈值）。
 * 抽屉在竖屏上只剩半屏高度，正文要来回滚两三次才读完；
 * 全屏单栏把「读完一条通知」变成一次滚动。
 *
 * ## 「通知只出现一次」
 *
 * 本页**不建立任何实时订阅**：实时通道由顶栏铃铛挂载时订阅
 * （`src/realtime/**`，不在本页），本页只做「拉一次历史 + 呈现」。
 * ⚠️ 手机上再挂一份订阅 ⇒ 同一个事件被推两次、用户看到两条一样的通知。
 */
const { t } = useI18n()
const isMobile = useMobileLayout()
const notificationStore = useNotificationStore()

const items = ref<NotificationDto[]>([])
const total = ref(0)
const unread = ref(0)
const pageIndex = ref(0)
const pageSize = ref(20)
const loading = ref(false)

const unreadOnly = ref(false)
const severity = ref<AlertSeverity | ''>('')
const sourceKind = ref<NotificationSourceKind | ''>('')
const search = ref('')

/** 手机端的错误信息（失败态要显示服务端给的原因，而不是只弹一次 toast）。 */
const mobileError = ref<string | null>(null)

/**
 * 手机端的错误码。
 *
 * ⚠️ 光有错误文案分不清「没权限」与「一般失败」——
 * 手机上这两种要给出完全不同的反馈（权限不足要说明找谁开）。
 */
const mobileErrorCode = ref<number | null>(null)

const isEmpty = computed(() => !loading.value && items.value.length === 0)

const severityOptions: AlertSeverity[] = ['info', 'warning', 'critical']
const sourceOptions: NotificationSourceKind[] = [
  'alert-fired',
  'container-died',
  'compose-task-failed',
  'image-update-available',
  'image-update-failed'
]

/** 严重度 → el-tag 类型。 */
function severityType(value: AlertSeverity): 'info' | 'warning' | 'danger' {
  if (value === 'critical') return 'danger'
  if (value === 'warning') return 'warning'
  return 'info'
}

/**
 * 严重度 → 文案 key / 药丸色调。
 *
 * ⚠️ 必须是**显式 Record**：在模板里拼 `` t(`notification.severityValue.${v}`) ``
 * 一旦某个级别漏了词条，vue-i18n 只告警不报错，界面上就显示成原始 key 路径
 * （见 AGENTS.md「禁止在模板里拼 i18n key」）。
 */
const SEVERITY_LABEL: Record<AlertSeverity, string> = {
  info: 'notification.severityValue.info',
  warning: 'notification.severityValue.warning',
  critical: 'notification.severityValue.critical'
}

/** 严重度 → 药丸色调：提示是中性、警告与严重分别对应 warn / down。 */
const SEVERITY_TONE: Record<AlertSeverity, 'idle' | 'warn' | 'down'> = {
  info: 'idle',
  warning: 'warn',
  critical: 'down'
}

/** 来源 → 文案 key（显式映射，理由同上）。 */
const SOURCE_LABEL: Record<NotificationSourceKind, string> = {
  'alert-fired': 'notification.sourceValue.alert-fired',
  'container-died': 'notification.sourceValue.container-died',
  'compose-task-failed': 'notification.sourceValue.compose-task-failed',
  'image-update-available': 'notification.sourceValue.image-update-available',
  'image-update-failed': 'notification.sourceValue.image-update-failed'
}

/** 渲染一条通知的文案。 */
function textOf(item: NotificationDto): string {
  const description = describeNotification(item)
  return t(description.key, description.params)
}

async function load(): Promise<void> {
  loading.value = true
  mobileError.value = null
  mobileErrorCode.value = null
  try {
    const result = await listNotifications({
      unreadOnly: unreadOnly.value || null,
      severity: severity.value || null,
      sourceKind: sourceKind.value || null,
      search: search.value.trim() || null,
      pageIndex: pageIndex.value,
      pageSize: pageSize.value
    })

    items.value = result.items
    total.value = result.total
    unread.value = result.unread
    pageSize.value = result.pageSize
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e)
    mobileErrorCode.value = e instanceof ApiRequestError ? e.code : null
    mobileError.value = message
    ElMessage.error(message)
  } finally {
    loading.value = false
  }
}

async function onMarkAllRead(): Promise<void> {
  await markNotificationsRead(undefined, true)
  ElMessage.success(t('notification.markedAllRead'))
  await load()
}

/** 把单条标成已读（手机端）。 */
async function onMarkRead(item: NotificationDto): Promise<void> {
  await markNotificationsRead([item.id])
  await load()
  syncBell()
}

async function onRemove(item: NotificationDto): Promise<void> {
  await removeNotifications([item.id])
  await load()
}

/**
 * 把铃铛 / 手机底栏的未读态拉回服务端。
 *
 * ⚠️ 通知中心改的是**服务端**，而底栏那个红点读的是 **store**：
 * 不同步就会出现「底栏还亮着红点、列表里却全是已读」——
 * 两个入口各说各话，用户会以为有个通知删不掉。
 *
 * ⚠️ 这里**只拉一次历史**（`fetchRecent`），不建立任何实时订阅：
 * 实时通道由顶栏铃铛挂载时订阅（`src/realtime/**`），
 * 通知中心再挂一份 ⇒ 同一个事件被推两次、用户看到两条一样的通知。
 */
function syncBell(): void {
  void notificationStore.fetchRecent()
}

function onSearch(): void {
  pageIndex.value = 0
  void load()
}

function onReset(): void {
  unreadOnly.value = false
  severity.value = ''
  sourceKind.value = ''
  search.value = ''
  pageIndex.value = 0
  void load()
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
const draftSeverity = ref<AlertSeverity | ''>('')
const draftSource = ref<NotificationSourceKind | ''>('')
const draftUnreadOnly = ref(false)

/** 详情（全屏单栏）。 */
const detailVisible = ref(false)
const detailItem = ref<NotificationDto | null>(null)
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
    severity.value ? t(SEVERITY_LABEL[severity.value]) : '',
    sourceKind.value ? t(SOURCE_LABEL[sourceKind.value]) : '',
    unreadOnly.value ? t('notification.unreadOnly') : ''
  ]
    .filter(Boolean)
    .join(' · ')
)

/** 有没有启用筛选（决定空态是「没有通知」还是「筛选无结果」）。 */
const hasFilter = computed(
  () =>
    unreadOnly.value ||
    severity.value !== '' ||
    sourceKind.value !== '' ||
    search.value.trim() !== ''
)

/** 总页数（服务端分页）。 */
const pageCount = computed(() =>
  pageSize.value > 0 ? Math.ceil(total.value / pageSize.value) : 0
)

/** 反馈态：加载 / 空清单 / 筛选无结果 / 请求失败。 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (mobileError.value !== null) {
    if (mobileErrorCode.value === 1500 || mobileErrorCode.value === 1501) return 'forbidden'
    return 'error'
  }
  if (items.value.length === 0) return hasFilter.value ? 'no-match' : 'empty'
  return null
})

/** 筛选无结果时的出口：清除筛选。 */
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
 *
 * ⚠️ 空态（本来就没有任何通知）不给这个出口：
 * 没有结果的时候，「换个条件」多半也没有结果，
 * 而「清除筛选」在无筛选时是空动作。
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
  mobileState.value === 'empty' ? t('notification.empty') : undefined
)

/** 打开筛选面板：草稿回到「当前已应用的条件」。 */
function openFilters(): void {
  draftSearch.value = search.value
  draftSeverity.value = severity.value
  draftSource.value = sourceKind.value
  draftUnreadOnly.value = unreadOnly.value
  filterOpen.value = true
}

/** 应用筛选：写回共用查询并回到第一页。 */
function applyFilters(): void {
  search.value = draftSearch.value.trim()
  severity.value = draftSeverity.value
  sourceKind.value = draftSource.value
  unreadOnly.value = draftUnreadOnly.value
  filterOpen.value = false
  pageIndex.value = 0
  void load()
}

/** 清除全部筛选。 */
function clearFilters(): void {
  unreadOnly.value = false
  severity.value = ''
  sourceKind.value = ''
  search.value = ''
  pageIndex.value = 0
  void load()
}

/** 页面级动作（页头 `⋯`）：刷新 / 全部标为已读。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: load },
  {
    label: t('notification.markAllRead'),
    icon: 'i-carbon-checkmark',
    disabled: unread.value === 0,
    run: onMobileMarkAllRead
  }
])

/**
 * 手机端「全部标为已读」。
 *
 * ⚠️ 走 store 的动作而不是裸 API：它**同时**把 store 里的未读数清零，
 * 底栏的红点随之消失——这正是 §C2「手机底栏与通知历史的未读状态一致」要的那件事。
 */
async function onMobileMarkAllRead(): Promise<void> {
  await notificationStore.markAllReadPersisted()
  ElMessage.success(t('notification.markedAllRead'))
  await load()
}

/**
 * 行级动作（卡片右侧**唯一**的 `⋯`）：标记已读 / 删除。
 *
 * ⚠️ 「标记已读」是**有文字**的入口：手机上纯图标按钮没人敢点，
 * 而「标成已读」是有后果的动作（会清掉未读态）。
 */
function mobileRowActions(item: NotificationDto): MobileResourceAction[] {
  const actions: MobileResourceAction[] = []

  if (!item.read) {
    actions.push({
      label: t('notification.markRead'),
      icon: 'i-carbon-checkmark',
      run: () => onMarkRead(item)
    })
  }

  actions.push({
    label: t('common.delete'),
    icon: 'i-carbon-trash-can',
    danger: true,
    run: async () => {
      await onRemove(item)
      syncBell()
    }
  })

  return actions
}

/** 点卡片 → 详情（全屏单栏）。 */
function openDetail(item: NotificationDto): void {
  detailItem.value = item
  detailVisible.value = true
}

/** 翻页。 */
function onPageChange(next: number): void {
  pageIndex.value = next
  void load()
}

onMounted(() => {
  void load()

  /**
   * 手机端把通知历史灌进 store。
   *
   * ⚠️ 桌面顶栏是 `v-if="!isMobile"`（见 `layouts/AppLayout.vue`），
   * 所以**手机上没有铃铛组件** ⇒ 没人调 `fetchRecent()` ⇒ store 里的
   * `historyUnread` 永远是 0 ⇒ 手机底栏那个红点永远不亮。
   *
   * 而 §C2 的验收口径是「手机底栏和桌面铃铛**各自**与通知历史的未读状态一致」——
   * 底栏读的是 store，所以这里必须让 store 拿到真实的服务端未读数。
   *
   * ⚠️ 只在手机端做：桌面上铃铛自己会 `fetchRecent()`，
   * 这里再来一次就是重复请求。
   */
  if (isMobile.value) syncBell()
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
      :title="t('notification.center.title')"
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
        筛选入口：放在列表壳**内部**、卡片之前。
        ⚠️ 列表壳自带的那个下拉框只容得下一个维度，而通知有四个
        （关键字 / 级别 / 来源 / 只看未读），所以这里给一个自己的入口 + 自己的抽屉。
      -->
      <div class="notification-mobile-filters">
        <button
          type="button"
          class="notification-mobile-filter-button"
          @click="openFilters"
        >
          <span class="i-carbon-filter" aria-hidden="true" />{{ t('mobile.common.filter') }}
        </button>
        <span class="notification-mobile-filter-summary" :title="filterSummary">
          {{ filterSummary }}
        </span>
      </div>

      <!--
        通知卡片：标题 = 事件描述，徽标 = 级别，摘要 = 时间 / 来源 / 主机。
        ⚠️ 未读不靠「加粗」表示：正文本身已是粗体，
        未读靠**有没有「标记已读」这个入口**体现——已读的卡片行菜单里没有它。
      -->
      <MobileResourceCard
        v-for="item in items"
        :key="item.id"
        :title="textOf(item)"
        :actions="mobileRowActions(item)"
        @activate="openDetail(item)"
      >
        <template #badge>
          <StatusBadge :tone="SEVERITY_TONE[item.severity]">
            {{ t(SEVERITY_LABEL[item.severity]) }}
          </StatusBadge>
        </template>
        <span>{{ formatDateTime(item.occurredAt) }}</span>
        <span>{{ t(SOURCE_LABEL[item.sourceKind]) }}</span>
        <span v-if="item.hostName">{{ item.hostName }}</span>
      </MobileResourceCard>
    </MobileResourceList>

    <template v-else>
      <PageHeader
        icon="i-carbon-notification"
        :title="t('notification.center.title')"
        :subtitle="t('notification.center.subtitle')"
      >
        <template #actions>
          <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
          <el-button type="primary" :disabled="unread === 0" @click="onMarkAllRead">
            {{ t('notification.markAllRead') }}
          </el-button>
        </template>
      </PageHeader>

      <SectionCard>
        <div class="flex flex-wrap items-center gap-3 mb-4">
          <el-input
            v-model="search"
            class="!w-56"
            clearable
            :placeholder="t('common.search')"
            @keyup.enter="onSearch"
          />
          <el-select v-model="severity" class="!w-36" clearable :placeholder="t('notification.severity')">
            <el-option v-for="value in severityOptions" :key="value" :label="t(`notification.severityValue.${value}`)" :value="value" />
          </el-select>
          <el-select v-model="sourceKind" class="!w-44" clearable :placeholder="t('notification.source')">
            <el-option v-for="value in sourceOptions" :key="value" :label="t(`notification.sourceValue.${value}`)" :value="value" />
          </el-select>
          <el-checkbox v-model="unreadOnly">{{ t('notification.unreadOnly') }}</el-checkbox>
          <el-button @click="onSearch">{{ t('common.search') }}</el-button>
          <el-button text @click="onReset">{{ t('common.reset') }}</el-button>
          <span class="text-xs text-content-muted ml-auto">
            {{ t('notification.unreadSummary', { count: unread }) }}
          </span>
        </div>

        <EmptyState v-if="isEmpty" icon="i-carbon-notification" :title="t('notification.empty')" />

        <el-table v-else v-loading="loading" :data="items" row-key="id">
          <el-table-column :label="t('notification.occurredAt')" width="180">
            <template #default="{ row }">{{ formatDateTime(row.occurredAt) }}</template>
          </el-table-column>
          <el-table-column :label="t('notification.severity')" width="120">
            <template #default="{ row }">
              <el-tag :type="severityType(row.severity)" size="small">
                {{ t(`notification.severityValue.${row.severity}`) }}
              </el-tag>
            </template>
          </el-table-column>
          <el-table-column :label="t('notification.message')" min-width="320">
            <template #default="{ row }">
              <span :class="row.read ? 'text-content-muted' : 'text-content font-medium'">
                {{ textOf(row) }}
              </span>
            </template>
          </el-table-column>
          <el-table-column :label="t('notification.host')" width="180">
            <template #default="{ row }">{{ row.hostName || '—' }}</template>
          </el-table-column>
          <el-table-column :label="t('notification.source')" width="160">
            <template #default="{ row }">{{ t(`notification.sourceValue.${row.sourceKind}`) }}</template>
          </el-table-column>
          <!--
            行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
            方形描边图标按钮（28px 见方）。
            列宽 60px：只占一个按钮（28px）+ EP `.cell` 的左右各 12px 内边距 = 52px，取 60 留余量。
            ⚠️ 原先是一个 `el-button text` 的「删除」文字按钮（列宽 140），
            全站唯一还会「一行字」的行动作——同一类控件在不同页长得不一样。
          -->
          <el-table-column :label="t('common.actions')" width="60" align="right">
            <template #default="{ row }">
              <div class="flex items-center justify-end gap-1">
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  appearance="outlined"
                  @click="onRemove(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>

        <el-pagination
          v-if="total > pageSize"
          class="mt-4 justify-end"
          layout="prev, pager, next, total"
          :total="total"
          :page-size="pageSize"
          :current-page="pageIndex + 1"
          @current-change="(page: number) => { pageIndex = page - 1; void load() }"
        >
          <!-- 加载中不说「共 0 条」：数据还没到，不是没有数据。 -->
          <template #total>
            <span class="text-xs text-content-muted">
              {{ loading ? t('common.loading') : t('common.totalItems', { total }) }}
            </span>
          </template>
        </el-pagination>
      </SectionCard>
    </template>

    <!--
      筛选抽屉：所有维度都在这里，且**全部走服务端**。
      ⚠️ 「取消」不查询：草稿改到一半时列表仍是原条件。
    -->
    <el-drawer v-model="filterOpen" :title="t('mobile.common.filter')" direction="btt" size="auto">
      <form class="notification-mobile-filter-form" @submit.prevent="applyFilters">
        <label class="notification-mobile-field">
          <span>{{ t('common.search') }}</span>
          <input v-model="draftSearch" type="search" class="notification-mobile-input" />
        </label>
        <label class="notification-mobile-field">
          <span>{{ t('notification.severity') }}</span>
          <select v-model="draftSeverity" class="notification-mobile-input">
            <option value="">{{ t('notification.severityAll') }}</option>
            <option v-for="value in severityOptions" :key="value" :value="value">
              {{ t(SEVERITY_LABEL[value]) }}
            </option>
          </select>
        </label>
        <label class="notification-mobile-field">
          <span>{{ t('notification.source') }}</span>
          <select v-model="draftSource" class="notification-mobile-input">
            <option value="">{{ t('notification.sourceAll') }}</option>
            <option v-for="value in sourceOptions" :key="value" :value="value">
              {{ t(SOURCE_LABEL[value]) }}
            </option>
          </select>
        </label>
        <label class="notification-mobile-field notification-mobile-field--inline">
          <input v-model="draftUnreadOnly" type="checkbox" />
          <span>{{ t('notification.unreadOnly') }}</span>
        </label>
        <div class="notification-mobile-filter-actions">
          <button type="button" class="notification-mobile-button" @click="filterOpen = false">
            {{ t('common.cancel') }}
          </button>
          <button type="submit" class="notification-mobile-button notification-mobile-button--primary">
            {{ t('mobile.common.apply') }}
          </button>
        </div>
      </form>
    </el-drawer>

    <!--
      详情：手机上是**全屏单栏**（不是抽屉）。
      ⚠️ 抽屉在竖屏上只剩半屏高度，通知正文要来回滚两三次才读完。
    -->
    <el-dialog
      v-if="isMobile"
      v-model="detailVisible"
      :title="t('notification.center.title')"
      :fullscreen="mobile"
      :class="{ 'mobile-form-dialog': mobile }"
      :style="style"
      :before-close="beforeClose"
    >
      <div v-if="detailItem" class="notification-mobile-detail">
        <StatusBadge :tone="SEVERITY_TONE[detailItem.severity]">
          {{ t(SEVERITY_LABEL[detailItem.severity]) }}
        </StatusBadge>
        <p class="notification-mobile-detail-message">{{ textOf(detailItem) }}</p>
        <dl class="notification-mobile-detail-fields">
          <div>
            <dt>{{ t('notification.occurredAt') }}</dt>
            <dd>{{ formatDateTime(detailItem.occurredAt) }}</dd>
          </div>
          <div>
            <dt>{{ t('notification.source') }}</dt>
            <dd>{{ t(SOURCE_LABEL[detailItem.sourceKind]) }}</dd>
          </div>
          <div>
            <dt>{{ t('notification.host') }}</dt>
            <dd>{{ detailItem.hostName ?? '—' }}</dd>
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
  筛选行：入口 + 条件摘要。
  ⚠️ 摘要必须能收缩（`min-width: 0` + 省略），否则一个长关键字就把整页撑宽。
*/
.notification-mobile-filters {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-width: 0;
}
.notification-mobile-filter-button {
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
.notification-mobile-filter-summary {
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* 筛选抽屉：字段纵向排列，每个控件 ≥44px。 */
.notification-mobile-filter-form {
  display: grid;
  gap: .75rem;
  padding-bottom: var(--space-4);
}
.notification-mobile-field {
  display: grid;
  gap: .25rem;
  min-width: 0;
}
.notification-mobile-field > span {
  color: rgb(var(--text-muted));
  font-size: .8125rem;
}
.notification-mobile-field--inline {
  display: flex;
  align-items: center;
  gap: .5rem;
  min-height: 44px;
}
.notification-mobile-field--inline input {
  width: 20px;
  height: 20px;
  flex: none;
}
.notification-mobile-input {
  min-height: 44px;
  padding-inline: .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
  max-width: 100%;
}
.notification-mobile-filter-actions {
  display: flex;
  justify-content: flex-end;
  gap: .5rem;
}
.notification-mobile-button {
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
.notification-mobile-button--primary {
  border-color: transparent;
  background: rgb(var(--brand-500));
  color: #fff;
  font-weight: 600;
}

/* 详情：正文可读，字段逐行成对，不出现横向滚动。 */
.notification-mobile-detail {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .75rem;
}
.notification-mobile-detail-message {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  line-height: 1.6;
  overflow-wrap: anywhere;
}
.notification-mobile-detail-fields {
  display: grid;
  gap: .5rem;
  margin: 0;
}
.notification-mobile-detail-fields > div {
  display: grid;
  grid-template-columns: minmax(0, 5rem) minmax(0, 1fr);
  gap: .5rem;
}
.notification-mobile-detail-fields dt {
  color: rgb(var(--text-faint));
  font-size: .8125rem;
}
.notification-mobile-detail-fields dd {
  min-width: 0;
  margin: 0;
  color: rgb(var(--text-body));
  font-size: .875rem;
  overflow-wrap: anywhere;
}
</style>
