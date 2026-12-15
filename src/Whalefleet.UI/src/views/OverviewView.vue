<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { useAuthStore } from '@/stores/auth'
import { listHostTags } from '@/api/host-tag'
import { formatDateTime } from '@/utils/datetime'
import { useMobileLayout } from '@/composables/useMobileLayout'
import EmptyState from '@/components/common/EmptyState.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import StatCard from '@/components/common/StatCard.vue'
import HostCard from '@/components/business/HostCard.vue'
import HostGroupSection from '@/components/business/HostGroupSection.vue'
import type { HostOverview, HostTag } from '@/types/api'

const { t } = useI18n()
const host = useHostStore()
const auth = useAuthStore()
const mobile = useMobileLayout()

const hosts = computed(() => host.hosts)
/** 按分组聚合（分组顺序由 store 保证，未分组置末） */
const groups = computed(() => host.groupedHosts)

/**
 * 首次加载：出骨架而不是空页面。
 *
 * 主机列表改由 API 加载后，首屏必然有一段空窗；直接渲染「0 台主机」会让人
 * 误以为真的没主机。骨架的形状与真实行一致，避免加载完成时布局跳一下。
 */
const showSkeleton = computed(() => host.loading && hosts.value.length === 0)
/** 加载失败：出错误态 + 重试，而不是「没数据」 */
const showError = computed(() => host.error !== null && hosts.value.length === 0)
/** 已加载且确实为空：才走空状态 */
const showEmpty = computed(
  () => !showSkeleton.value && !showError.value && hosts.value.length === 0
)

/** 过滤后无匹配：文案不是「没有主机」，而是「没有符合条件的主机」。 */
const showFilteredEmpty = computed(() => showEmpty.value && filtering.value)
const showNoHostsEmpty = computed(() => showEmpty.value && !filtering.value)

const onlineCount = computed(() => hosts.value.filter((h) => h.status === 'online').length)
const offlineCount = computed(() => hosts.value.filter((h) => h.status === 'offline').length)

/**
 * 过滤条件（0.6.0，**服务端过滤**）。
 *
 * ⚠️ 「未分组」用**空串**表达：不传与传 `null` 都是「不过滤」（JSON 分不清），
 * 只有空串表示「只看未分组」。
 */
const filter = reactive({
  groupId: '__all__' as string,
  tagIds: [] as string[],
  status: '' as string,
  search: ''
})

/** 全量标签（过滤下拉用）。 */
const tags = ref<HostTag[]>([])

/** 是否处于过滤状态（用于显示「无匹配」而不是「没有主机」）。 */
const filtering = computed(
  () =>
    filter.groupId !== '__all__' ||
    filter.tagIds.length > 0 ||
    filter.status !== '' ||
    filter.search.trim() !== ''
)

/** 把界面状态翻译成服务端参数并重拉。 */
async function applyFilter(): Promise<void> {
  host.setFilter({
    // 空串 = 未分组；下拉的「全部分组」用特殊值 `__all__`，在这里变回 undefined
    groupId: filter.groupId === '__all__' ? undefined : filter.groupId,
    tagIds: filter.tagIds.length > 0 ? filter.tagIds : undefined,
    status: filter.status === '' ? undefined : (filter.status as 'online' | 'offline' | 'unknown'),
    search: filter.search.trim() === '' ? undefined : filter.search.trim()
  })

  await host.loadHosts()
}

/** 清除全部条件。 */
async function clearFilter(): Promise<void> {
  filter.groupId = '__all__'
  filter.tagIds = []
  filter.status = ''
  filter.search = ''
  await applyFilter()
}

onMounted(async () => {
  try {
    tags.value = await listHostTags()
  } catch {
    // 标签列表拿不到时过滤栏退化成「无标签可选」，不该让整页报错
    tags.value = []
  }
})

/**
 * 顶部统计磁贴：总量 / 在线 / 离线；未加载出主机时整体隐藏（否则会闪烁出「0」）
 */
const stats = computed(() => [
  {
    key: 'total',
    label: t('overview.stat.total'),
    value: hosts.value.length,
    // 早先写的是 `i-carbon-data-center-alt`——Carbon 图标集里没有 `-alt` 变体，
    // 图标不渲染只留一个空底色方块（表现为「主机总数没图标」）。统一用 `data-center`。
    icon: 'i-carbon-data-center',
    tone: 'brand' as const
  },
  {
    key: 'online',
    label: t('overview.stat.online'),
    value: onlineCount.value,
    icon: 'i-carbon-checkmark-filled',
    tone: 'success' as const
  },
  {
    key: 'offline',
    label: t('overview.stat.offline'),
    value: offlineCount.value,
    icon: 'i-carbon-warning',
    tone: offlineCount.value > 0 ? ('danger' as const) : ('neutral' as const)
  }
])

/**
 * 磁贴图标的色调：与桌面 `StatCard` 同一套语义色。
 *
 * ⚠️ 暗色变体由令牌自身翻转（`--status-ok` 暗色下是更亮的绿），
 * 因此这里不再写 `dark:` 变体——两处各写一套色值必然漂移。
 */
const statIconTone: Record<string, string> = {
  brand: 'text-brand-500 bg-brand-500/10',
  success: 'text-status-ok bg-status-ok-soft/60',
  danger: 'text-status-down bg-status-down-soft/60',
  neutral: 'text-content-muted bg-surface-sunken'
}

/**
 * 期望的离线快照结构（**后端尚未交付**，见本次交付报告的「跨代理请求」）。
 *
 * 0.19.0 规划过的「主机离线快照」（最后已知资源列表 + 观测时间）在本仓库里
 * **没有任何结构**——后端没有字段、前端没有类型。因此这里只能**按约定读**：
 * 字段不存在时一律走「无快照」分支（显示「状态未知」、不写 0、不留空白），
 * **绝不在 mock 里编一个时间戳当快照**。
 */
interface HostOfflineSnapshot {
  /** 最后已知状态的观测时刻（ISO 8601） */
  observedAt?: string | null
}

/** 按约定读取主机上的离线快照；没有就是没有（返回 null，不返回空对象冒充）。 */
function snapshotOf(target: HostOverview): HostOfflineSnapshot | null {
  const raw = (target as HostOverview & { snapshot?: HostOfflineSnapshot | null }).snapshot

  return raw ?? null
}

/**
 * 观测时刻只显示到分钟（设计稿是「14:36」）。
 *
 * ⚠️ 仓库里 `utils/datetime.ts` 只有到秒的 `formatTime()`，而这里要的是到分钟；
 * 本函数**刻意就地实现**而不去改那个工具文件——并行改动不该由本线顺手带过。
 */
function clockOf(iso: string): string {
  const date = new Date(iso)
  if (Number.isNaN(date.getTime())) return ''

  const hours = String(date.getHours()).padStart(2, '0')
  const minutes = String(date.getMinutes()).padStart(2, '0')

  return `${hours}:${minutes}`
}

/**
 * 离线主机的提示条（0.20.0 A7 的「离线两态」）。
 *
 * - **有快照**：说清「这是什么时候的最后已知状态」，并给「刷新」；
 * - **无快照**：说清「连不上，而且连最后已知状态都没有」，
 *   容器数与运行状态**未知**（不写 0——0 会被读成「确实没有容器」），
 *   并给「重试连接」。
 */
function offlineNotice(target: HostOverview): { text: string; action: string } {
  const snapshot = snapshotOf(target)
  const observedAt = snapshot?.observedAt

  // 无快照：说清「连不上，而且连最后已知状态都没有」。
  // ⚠️ 文案与通用反馈组件（`MobileStateBlock`）**同源**——同一句话不登记两遍。
  if (!observedAt) {
    return {
      text: t('mobile.common.state.offlineNoSnapshot'),
      action: t('mobile.common.retryConnection')
    }
  }

  // 有快照：写清「这是什么时候的最后已知状态」，并给「刷新」。
  return {
    text: t('mobile.common.state.offlineSnapshot', { time: clockOf(observedAt) }),
    action: t('common.refresh')
  }
}

/**
 * 移动端总览页的数据形状：分组 + 主机 + 每台离线主机的提示条。
 *
 * 提示条在脚本里算好，模板里不再重复调用（同一个主机算两次会写出两处分支）。
 */
const mobileGroups = computed(() =>
  groups.value.map((entry) => ({
    group: entry.group,
    count: entry.hosts.length,
    hosts: entry.hosts.map((item) => ({
      host: item,
      notice: item.status === 'offline' ? offlineNotice(item) : null
    }))
  }))
)
</script>

<template>
  <!--
    移动端（0.20.0 A6-1，设计稿 04-hosts 第 1 / 2 张）：
    一级入口页的页头**只有标题**；主机按分组列出，卡片给
    名称 / 连接状态 / 连接方式 / 所属分组 / 观测时间；
    点卡片进入**该主机的资源入口**（`host-resources`）。
  -->
  <section v-if="mobile" class="grid gap-3">
    <h1 class="text-xl font-semibold">{{ t('mobile.overview') }}</h1>

    <!--
      总览磁贴：**与桌面端同源**（`overview.stat.*` 三个词条）。
      手机上用三列紧凑磁贴而不是一列三行——概览页的第一判断是
      「有没有主机掉线」，三个数并排才看得出「离线」那个不是零。
      词条是「主机总数 / 在线 / 离线」，因此比 PC 端更短，窄屏放得下。
    -->
    <div v-if="hosts.length > 0" class="grid grid-cols-3 gap-2">
      <div
        v-for="s in stats"
        :key="s.key"
        class="app-card px-3 py-2.5"
      >
        <!--
          图标块：必须给一个**有尺寸的块**（`grid place-items-center`），
          图标类本身只是背景图——直接放在行内元素里宽高都是 0，图标不会画出来。
        -->
        <span
          class="grid h-6 w-6 place-items-center rounded-md text-base"
          :class="statIconTone[s.tone] ?? 'text-content-muted bg-surface-sunken'"
          aria-hidden="true"
        >
          <span :class="s.icon" />
        </span>
        <div class="mt-1.5 text-xl font-semibold leading-none app-tabular text-content-strong">
          {{ s.value }}
        </div>
        <div class="mt-1 text-xs leading-none text-content-muted">{{ s.label }}</div>
      </div>
    </div>

    <!--
      管理员入口放在**页面内容**里而不是页头：一级入口页的页头只有标题。
      可见范围走后端的可见主机列表（普通用户只有被授权的主机），
      入口本身按 `auth.isAdmin` 判定——不另写权限名单。
    -->
    <RouterLink
      v-if="auth.isAdmin"
      :to="{ name: 'hosts' }"
      class="app-card min-h-11 flex items-center gap-3 px-3 text-content-body"
    >
      <span aria-hidden="true" class="i-carbon-data-center shrink-0" />
      <span class="min-w-0 flex-1 truncate">{{ t('mobile.hosts.manage') }}</span>
      <span class="app-tabular shrink-0 text-content-muted">{{ hosts.length }}</span>
      <span aria-hidden="true" class="i-carbon-chevron-right shrink-0 text-content-faint" />
    </RouterLink>

    <!-- 加载中：骨架形状与真实主机卡一一对应，不出任何文案 -->
    <div v-if="showSkeleton" class="grid gap-2.5" aria-busy="true" :aria-label="t('common.loading')">
      <div v-for="i in 3" :key="i" class="app-card p-4">
        <el-skeleton animated>
          <template #template>
            <div class="flex items-center justify-between gap-3">
              <el-skeleton-item variant="text" class="!w-32" />
              <el-skeleton-item variant="text" class="!w-12 !h-5" />
            </div>
            <div class="mt-3 space-y-2">
              <el-skeleton-item variant="text" class="!w-48 !h-3" />
              <el-skeleton-item variant="text" class="!w-40 !h-3" />
              <el-skeleton-item variant="text" class="!w-24 !h-3" />
            </div>
          </template>
        </el-skeleton>
      </div>
    </div>

    <!-- 加载失败：原因 + 重试，绝不退化成「没数据」 -->
    <div v-else-if="showError" class="app-card p-4" role="alert">
      <p class="break-words text-sm text-content-muted">{{ host.error }}</p>
      <button type="button" class="mobile-inline-button mt-3" @click="host.loadHosts()">
        <span class="i-carbon-renew" aria-hidden="true" />
        {{ t('common.retry') }}
      </button>
    </div>

    <!-- 过滤后无匹配：给「清除筛选」，而不是「去添加主机」 -->
    <div v-else-if="showFilteredEmpty" class="app-card p-4" role="status">
      <p class="text-sm text-content-muted">{{ t('overview.filter.empty') }}</p>
      <button type="button" class="mobile-inline-button mt-3" @click="clearFilter">
        <span class="i-carbon-close" aria-hidden="true" />
        {{ t('overview.filter.clear') }}
      </button>
    </div>

    <!-- 真的没有主机：给「去添加主机」 -->
    <div v-else-if="showNoHostsEmpty" class="app-card p-4" role="status">
      <p class="text-sm text-content-muted">{{ t('overview.noHosts') }}</p>
      <RouterLink v-if="auth.isAdmin" :to="{ name: 'hosts' }" class="mobile-inline-button mt-3">
        <span class="i-carbon-add" aria-hidden="true" />
        {{ t('overview.manageHosts') }}
      </RouterLink>
    </div>

    <template v-else>
      <HostGroupSection
        v-for="(entry, i) in mobileGroups"
        :key="entry.group?.id ?? `__ungrouped_${i}`"
        :group="entry.group"
        :count="entry.count"
      >
        <div class="grid gap-2.5">
          <template v-for="item in entry.hosts" :key="item.host.id">
            <HostCard :host="item.host" />

            <!--
              离线主机：说明**发生了什么**与**下一步是什么**。
              有快照 → 最后已知状态 + 观测时刻 + 刷新；
              无快照 → 状态未知 + 重试连接（不写 0、不留空白）。
            -->
            <div v-if="item.notice" class="app-card flex items-start gap-2 p-3">
              <span aria-hidden="true" class="i-carbon-cloud-offline shrink-0 text-status-warn" />
              <p class="min-w-0 flex-1 text-xs text-content-muted">{{ item.notice.text }}</p>
              <button type="button" class="mobile-inline-button shrink-0" @click="host.loadHosts()">
                <span class="i-carbon-renew" aria-hidden="true" />
                {{ item.notice.action }}
              </button>
            </div>
          </template>
        </div>
      </HostGroupSection>
    </template>
  </section>

  <!-- 桌面端：原有布局（筛选栏 + 统计磁贴 + 分组主机列表） -->
  <div v-else>
    <PageHeader
      icon="i-carbon-dashboard"
      :title="t('overview.title')"
      :subtitle="t('overview.subtitle')"
      narrow
    >
      <template #actions>
        <span v-if="host.lastSyncedAt && !showSkeleton" class="text-xs text-content-faint">
          {{ t('state.updatedAt', { time: formatDateTime(host.lastSyncedAt) }) }}
        </span>
      </template>
    </PageHeader>

    <!--
      过滤栏（0.6.0）：分组 / 标签 / 状态 / 关键字。
      ⚠️ 「未分组」用空串（`:value="''"`），不要给 `null`——`el-option` 不接受 null 作为 value，
      而且 JSON 也分不清「没给」与「给了 null」。

      每个条件都配一个**常驻短标签**：选项一旦选中，placeholder 就被替换掉了，
      剩下的只有「prod」这样的值——没有标签就分不清它筛的是分组还是标签。

      ⚠️ el-select / el-input 的宽度必须写 `!w-*`：Element Plus 把这两者的宽度写死成
      `var(--el-select-width)` / `var(--el-input-width)`（默认都是 100%），而它的样式表
      排在 UnoCSS **之后**，同特异度下它赢——`w-40` 之类的工具类会被**静默吃掉**，
      控件因此撑满整行（一行一个），筛选栏看起来像被拉坏了。
    -->
    <div class="app-card mb-4 flex flex-wrap items-center gap-x-5 gap-y-2.5 px-4 py-3">
      <div class="flex items-center gap-2">
        <span class="text-xs text-content-muted">{{ t('overview.filter.field.group') }}</span>
        <el-select
          v-model="filter.groupId"
          size="small"
          class="!w-36"
          :aria-label="t('overview.filter.field.group')"
          @change="applyFilter"
        >
          <el-option :label="t('overview.filter.all')" value="__all__" />
          <el-option :label="t('overview.filter.ungrouped')" value="" />
          <el-option v-for="group in host.groups" :key="group.id" :label="group.name" :value="group.id" />
        </el-select>
      </div>

      <div class="flex items-center gap-2">
        <span class="text-xs text-content-muted">{{ t('overview.filter.field.tags') }}</span>
        <el-select
          v-model="filter.tagIds"
          size="small"
          multiple
          collapse-tags
          class="!w-40"
          :placeholder="t('overview.filter.allTags')"
          :aria-label="t('overview.filter.field.tags')"
          @change="applyFilter"
        >
          <el-option v-for="tag in tags" :key="tag.id" :label="tag.name" :value="tag.id" />
        </el-select>
      </div>

      <div class="flex items-center gap-2">
        <span class="text-xs text-content-muted">{{ t('overview.filter.field.status') }}</span>
        <el-select
          v-model="filter.status"
          size="small"
          class="!w-32"
          :aria-label="t('overview.filter.field.status')"
          @change="applyFilter"
        >
          <el-option :label="t('overview.filter.status')" value="" />
          <el-option :label="t('host.status.online')" value="online" />
          <el-option :label="t('host.status.offline')" value="offline" />
          <el-option :label="t('host.status.unknown')" value="unknown" />
        </el-select>
      </div>

      <div class="flex min-w-[12rem] flex-1 items-center gap-2">
        <span class="text-xs text-content-muted">{{ t('overview.filter.field.keyword') }}</span>
        <el-input
          v-model="filter.search"
          size="small"
          clearable
          class="!w-full"
          :placeholder="t('overview.filter.search')"
          :aria-label="t('overview.filter.field.keyword')"
          @keyup.enter="applyFilter"
          @clear="applyFilter"
        />
      </div>

      <!--
        「清除过滤」常驻而不是按需出现：按需出现会让筛选栏在选中条件时**整个跳一下**，
        视线要重新定位。没条件时置灰即可。
      -->
      <el-button size="small" text class="!ml-auto" :disabled="!filtering" @click="clearFilter">
        <span class="i-carbon-close text-sm" />
        {{ t('overview.filter.clear') }}
      </el-button>
    </div>
    <!-- 统计条 -->
    <div v-if="hosts.length > 0" class="grid grid-cols-1 sm:grid-cols-3 gap-3">
      <StatCard
        v-for="s in stats"
        :key="s.key"
        :icon="s.icon"
        :label="s.label"
        :value="s.value"
        :tone="s.tone"
      />
    </div>

    <!-- 分组主机列表 -->
    <!--
      用 `app-section`（mt-6 sm:mt-8）而不是 `app-stack`：这里需要的是「统计条」与
      「分组列表」两个**区块**之间的间距，而 `app-stack` 的 gap-4 只在同一 flex 容器
      的多个子元素之间生效——下面的骨架/错误/分组/空状态是 v-if 互斥分支，同时只会
      渲染一个，gap 永远不生效，统计条与首个分组标题因此贴在一起。
    -->
    <div class="app-section">
      <!-- 加载中：形状与真实主机行一致的骨架 -->
      <div v-if="showSkeleton" class="space-y-2.5" aria-busy="true" :aria-label="t('common.loading')">
        <el-skeleton v-for="i in 3" :key="i" animated class="app-card">
          <template #template>
            <div class="flex items-center gap-4 p-4">
              <el-skeleton-item variant="circle" class="!w-2 !h-2" />
              <div class="flex-1 space-y-2">
                <el-skeleton-item variant="text" class="!w-32" />
                <el-skeleton-item variant="text" class="!w-48 !h-3" />
              </div>
              <el-skeleton-item variant="text" class="!w-40" />
            </div>
          </template>
        </el-skeleton>
      </div>

      <!-- 加载失败：错误态 + 重试。绝不退化成「没数据」 -->
      <div v-else-if="showError" class="app-card">
        <EmptyState tone="error" icon="i-carbon-warning-alt" :description="t('state.loadFailed')">
          <el-button :loading="host.loading" @click="host.loadHosts()">
            <span class="i-carbon-renew text-base" />
            {{ t('common.retry') }}
          </el-button>
        </EmptyState>
      </div>

      <div v-else-if="groups.length > 0" class="space-y-7">
        <HostGroupSection
          v-for="(g, i) in groups"
          :key="g.group?.id ?? `__ungrouped_${i}`"
          :group="g.group"
          :count="g.hosts.length"
        >
          <div class="space-y-2.5">
            <HostCard v-for="h in g.hosts" :key="h.id" :host="h" />
          </div>
        </HostGroupSection>
      </div>

      <div v-else-if="showFilteredEmpty" class="app-card">
        <EmptyState icon="i-carbon-filter" :description="t('overview.filter.empty')">
          <el-button @click="clearFilter">
            <span class="i-carbon-close text-base" />
            {{ t('overview.filter.clear') }}
          </el-button>
        </EmptyState>
      </div>

      <div v-else-if="showNoHostsEmpty" class="app-card">
        <EmptyState icon="i-carbon-cloud-offline" :description="t('overview.noHosts')">
          <el-button v-if="auth.isAdmin" type="primary" @click="$router.push({ name: 'hosts' })">
            <span class="i-carbon-add text-base" />
            {{ t('overview.manageHosts') }}
          </el-button>
        </EmptyState>
      </div>
    </div>
  </div>
</template>

<style scoped>
/**
 * 移动端行内按钮（提示条里的「重试 / 刷新」）。
 *
 * ⚠️ **触控目标 ≥ 44×44 CSS px**：`min-height` 钉死；
 * ⚠️ **文字按钮而非裸图标**：裸图标按钮在一排带框控件旁边读起来像另一种控件。
 */
.mobile-inline-button {
  display: inline-flex;
  align-items: center;
  gap: .375rem;
  min-height: 44px;
  padding-inline: .75rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
  font-size: .8125rem;
}

.mobile-inline-button:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
}
</style>
