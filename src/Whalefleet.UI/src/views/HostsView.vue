<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { ElMessage, ElMessageBox } from 'element-plus'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import HostCard from '@/components/business/HostCard.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import AgentHostDialog from '@/components/business/AgentHostDialog.vue'
import { AGENT_STATE_LABELS } from '@/utils/agent-status'
import HostFormDialog from '@/components/business/HostFormDialog.vue'
import GroupFormDialog from '@/components/business/GroupFormDialog.vue'
import TagManagerDialog from '@/components/business/TagManagerDialog.vue'
import HostTagAssignDialog from '@/components/business/HostTagAssignDialog.vue'
import HostTagBatchDialog from '@/components/business/HostTagBatchDialog.vue'
import ListToolbar from '@/components/common/ListToolbar.vue'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import { deleteHost, listAdminHosts, listHosts, updateHost } from '@/api/host'
import { deleteHostGroup, listAdminHostGroups } from '@/api/host-group'
import { listHostTags } from '@/api/host-tag'
import { ApiRequestError } from '@/api'
import { groupDescription, groupLabel } from '@/utils/group-display'
import type { AdminHostSummary, HostGroup, HostOverview, HostTag } from '@/types/api'

/**
 * 主机管理页（0.0.13，admin 专用）。
 *
 * ## 三个刻意的设计决定
 * 1. **连通状态显示三态**：`reachable` 是可空布尔——`null` = **未探测**（创建 / 更新不探活）。
 *    把它当 `false` 会把「没测」显示成「离线」，让人去查网络而病因根本不在这儿。
 * 2. **「测试连通性」按钮在表单里，不在列表行上**：后端 test 端点收的是**一份配置**
 *    （type + endpoint + 凭据），不是 hostId——它测的正是「还没保存的那份配置」。
 *    列表里没有凭据内容（只有 `authKind`），拿不到凭据就没法忠实复现连接条件。
 * 3. **分组在这里管而不是另开一页**：分组的唯一用途就是给主机归类，
 *    把它放在别处会让「新建主机时选分组」需要先跳走一趟。
 */
const { t } = useI18n()
const router = useRouter()

const hosts = ref<AdminHostSummary[]>([])
const groups = ref<HostGroup[]>([])

/**
 * 最近一次成功拉取列表的时刻（ISO 8601）。
 *
 * 移动端卡片的「观测」时间用它：管理端列表**每次都会探测连通性**，
 * 探测完成的时刻就是那次观测的时刻——它是真实的，不是编出来的快照。
 */
const loadedAt = ref<string | null>(null)
const loading = ref(false)
const error = ref<string | null>(null)
/** 正在执行行内操作的 hostId（启用开关等） */
const busyNames = ref<Set<string>>(new Set())

const hostDialogVisible = ref(false)
/** 编辑目标；null = 新建 */
const editingHost = ref<AdminHostSummary | null>(null)

const groupDialogVisible = ref(false)
const editingGroup = ref<HostGroup | null>(null)

/** 标签（0.6.0）：管理弹窗 + 单主机打标弹窗。 */
const tagManagerVisible = ref(false)
const tagAssignVisible = ref(false)
const tagTarget = ref<AdminHostSummary | null>(null)

/**
 * 批量打标（0.7.0）。
 *
 * ⚠️ **批量范围是「主机」，不是「容器」**：分组是**主机**的分组，
 * 而容器列表是单主机视图（路由 `/hosts/{hostId}/containers`），
 * 因此「按分组批量启停容器」在本项目里没有承载界面——
 * 批量打标是对这个分组能力**唯一说得通**的用法。
 */
const selectedHosts = ref<AdminHostSummary[]>([])
const tagBatchVisible = ref(false)
const tagBatchBusy = ref(false)

/** 打开批量打标弹窗（选中了才允许）。 */
function openTagBatch(): void {
  if (selectedHosts.value.length === 0) return

  tagBatchVisible.value = true
}

/** 表格选区变化。 */
function onSelectionChange(rows: AdminHostSummary[]): void {
  selectedHosts.value = rows
}

/** 全量标签（下拉用）。 */
const tags = ref<HostTag[]>([])

/**
 * 主机名 → 标签主键。
 *
 * 管理端的主机列表（`AdminHostSummary`）**不带标签**（它是对外标识为 Guid 的另一种形状），
 * 而打标接口收的是主机名。因此这里额外拉一份展示用列表，按主机名对齐。
 */
const hostTagIds = ref<Record<string, string[]>>({})

const isEmpty = computed(() => !loading.value && error.value === null && hosts.value.length === 0)

/** 分组下拉的选项（后端已排好序）。 */
const groupOptions = computed(() => groups.value.map((group) => ({ id: group.id, name: group.name })))

/** 分组主键 → 展示名（内置分组取 i18n，自定义分组用管理员输入的名字）。 */
const groupNameById = computed(() => {
  const map = new Map<string, string>()

  for (const group of groups.value) {
    map.set(group.id, groupLabel(group, t))
  }

  return map
})

async function load(): Promise<void> {
  loading.value = true
  try {
    // 并行取三份：主机 / 分组 / 标签互不依赖，串行只会白等两个 RTT
    const [hostList, groupList, tagList, overview] = await Promise.all([
      listAdminHosts(),
      listAdminHostGroups(),
      listHostTagsLoose(),
      listHosts()
    ])

    hosts.value = hostList
    groups.value = groupList
    tags.value = tagList

    const map: Record<string, string[]> = {}

    for (const item of overview) {
      map[item.id] = (item.tags ?? []).map((tag) => tag.id)
    }

    hostTagIds.value = map
    loadedAt.value = new Date().toISOString()
    error.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
  } finally {
    loading.value = false
  }
}

/** 标签列表拿不到时退化成空（不让整个管理页报错）。 */
async function listHostTagsLoose(): Promise<HostTag[]> {
  try {
    return await listHostTags()
  } catch {
    return []
  }
}

/** 打开打标弹窗。 */
function openTagAssign(host: AdminHostSummary): void {
  tagTarget.value = host
  tagAssignVisible.value = true
}

/** 打标完成后重拉（标签集合与计数都会变）。 */
async function onTagsChanged(): Promise<void> {
  await load()
}

function markBusy(name: string, busy: boolean): void {
  const next = new Set(busyNames.value)
  if (busy) next.add(name)
  else next.delete(name)
  busyNames.value = next
}

/** 连通状态的三态文案与色调。 */
function agentStateLabel(host: AdminHostSummary): string {
  return host.agentState ? t(AGENT_STATE_LABELS[host.agentState]) : ''
}

function reachableLabel(host: AdminHostSummary): string {
  if (host.reachable === null) return t('host.reachable.unknown')
  return host.reachable ? t('host.reachable.online') : t('host.reachable.offline')
}

function reachableClass(host: AdminHostSummary): string {
  if (host.reachable === null) return 'text-content-faint'
  return host.reachable ? 'text-status-ok' : 'text-status-down'
}

/**
 * 认证方式的文案。
 *
 * 必须显式映射，**不能**在模板里拼 `t(\`host.auth.${kind}\`)`：后端哪天加了新的
 * 认证方式，拼出来的 key 不存在，界面上会直接显示 `host.auth.xxx` 这种原始 key 路径，
 * 而 vue-i18n 找不到 key 时只告警不报错——只有真看到界面才会发现。
 */
const AUTH_LABEL_KEYS: Record<string, string> = {
  none: 'host.auth.none',
  tls: 'host.auth.tls',
  basic: 'host.auth.basic'
}

function authLabel(host: AdminHostSummary): string {
  const key = AUTH_LABEL_KEYS[host.authKind]

  return key ? t(key) : String(host.authKind ?? '—')
}

const agentDialogVisible = ref(false)
const agentTarget = ref<AdminHostSummary | null>(null)

function openAgent(host: AdminHostSummary | null): void {
  agentTarget.value = host
  agentDialogVisible.value = true
}

function openCreate(): void {
  editingHost.value = null
  hostDialogVisible.value = true
}

function openEdit(host: AdminHostSummary): void {
  if (host.type === 'agent') {
    openAgent(host)
    return
  }
  editingHost.value = host
  hostDialogVisible.value = true
}

async function onHostSaved(): Promise<void> {
  hostDialogVisible.value = false
  await load()
}

/**
 * 启用 / 停用。
 *
 * 停用是个有后果的动作（指向该主机的资源请求会被拒），因此**停用时二次确认**，
 * 启用时直接生效——启用只是恢复到正常状态，没有可撤销的损失。
 */
async function toggleEnabled(host: AdminHostSummary): Promise<void> {
  if (!host.enabled) {
    markBusy(host.name, true)
    try {
      await updateHost(host.name, { enabled: true })
      ElMessage({ type: 'success', message: t('host.enable.done', { name: host.name }) })
    } finally {
      await load()
      markBusy(host.name, false)
    }

    return
  }

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('host.disable.message', { name: host.name })),
        h('span', { class: 'text-status-warn text-xs' }, t('host.disable.impact'))
      ]),
      t('host.disable.title'),
      {
        confirmButtonText: t('host.action.disable'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    // 用户取消：开关维持原样（它是 :model-value 绑定的，不是双向绑定）
    return
  }

  markBusy(host.name, true)
  try {
    await updateHost(host.name, { enabled: false })
    ElMessage({ type: 'success', message: t('host.disable.done', { name: host.name }) })
  } finally {
    await load()
    markBusy(host.name, false)
  }
}

async function onDelete(host: AdminHostSummary): Promise<void> {
  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('host.confirm.delete.message', { name: host.name })),
        h('span', { class: 'text-content-muted text-xs' }, t('host.confirm.delete.soft'))
      ]),
      t('host.confirm.delete.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  markBusy(host.name, true)
  try {
    await deleteHost(host.name)
    ElMessage({ type: 'success', message: t('host.delete.done', { name: host.name }) })
  } finally {
    await load()
    markBusy(host.name, false)
  }
}

function openCreateGroup(): void {
  editingGroup.value = null
  groupDialogVisible.value = true
}

function openEditGroup(group: HostGroup): void {
  editingGroup.value = group
  groupDialogVisible.value = true
}

async function onGroupSaved(): Promise<void> {
  groupDialogVisible.value = false
  await load()
}

/**
 * 删除分组。
 *
 * 确认框里必须写清**主机不会被删**——「删除」这个词在管理界面里默认让人想到级联删除，
 * 不说明的话，管理员会以为主机也跟着没了（而它们其实只是回到了未分组）。
 */
async function onDeleteGroup(group: HostGroup): Promise<void> {
  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('host.group.confirm.delete.message', { name: groupLabel(group, t) })),
        h('span', { class: 'text-content-muted text-xs' }, t('host.group.confirm.delete.keepHosts'))
      ]),
      t('host.group.confirm.delete.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    return
  }

  const moved = await deleteHostGroup(group.id)

  ElMessage({
    type: 'success',
    message: moved > 0 ? t('host.group.delete.moved', { count: moved }) : t('host.group.delete.done'),
    showClose: moved > 0
  })
  await load()
}

watch(() => t, load, { immediate: true })
const mobile = useMobileLayout()
useHideMobileBottomBar(() => mobile.value && (hostDialogVisible.value || groupDialogVisible.value || tagManagerVisible.value || tagAssignVisible.value || tagBatchVisible.value || agentDialogVisible.value))

/**
 * 管理端摘要 → 展示用主机视图（移动端卡片与总览页卡片共用同一个组件）。
 *
 * ⚠️ `AdminHostSummary.id` 是**主键**（Guid），而展示用的 `HostOverview.id` 是**主机名**
 * （等于路径里的 hostId）——两者不能互换，否则卡片会带着一个进不去的 hostId。
 */
function toOverview(row: AdminHostSummary): HostOverview {
  return {
    id: row.name,
    name: row.name,
    type: row.type,
    endpoint: row.endpoint,
    enabled: row.enabled,
    status: row.reachable === null ? 'unknown' : row.reachable ? 'online' : 'offline',
    groupId: row.groupId ?? undefined,
    agentState: row.agentState,
    agentVersion: row.agentVersion,
    agentLastSeenAt: row.agentLastSeenAt
  }
}

/**
 * 移动端卡片上的「观测」时间。
 *
 * - **在线**：列表这次请求探测过它，探测完成的时刻就是观测时刻；
 * - **离线**：只有 Agent 主机有真实的「最后被看到」时间（`agentLastSeenAt`）；
 *   其余情况是**没有快照** ⇒ 显示「状态未知」，不写 0、不留空白。
 */
function observedAtOf(row: AdminHostSummary): string | null {
  if (row.agentLastSeenAt) return row.agentLastSeenAt
  if (row.reachable === true) return loadedAt.value

  return null
}

/** 卡片上的分组名：取管理端自己的分组列表（与该页的数据同源）。 */
function groupNameOf(row: AdminHostSummary): string {
  if (!row.groupId) return t('host.group.ungrouped')

  return groupNameById.value.get(row.groupId) ?? t('host.group.ungrouped')
}

/** 移动端页头摘要：「3 台主机 · 1 台离线」。 */
const mobileSummary = computed(() =>
  t('mobile.hosts.summary', {
    total: hosts.value.length,
    offline: hosts.value.filter((row) => row.reachable === false).length
  })
)

const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('host.action.create'), run: openCreate },
  { label: t('host.agent.add'), run: () => openAgent(null) },
  { label: t('host.group.action.create'), run: openCreateGroup },
  { label: t('host.tag.manage'), run: () => { tagManagerVisible.value = true } },
  { label: t('common.refresh'), run: load }
])

function mobileRowActions(row: AdminHostSummary): MobileResourceAction[] {
  return [
  { label: t('common.edit'), run: () => openEdit(row) },
  { label: t('host.actions.status'), run: () => router.push({ name: 'host-status', params: { hostId: row.name } }) },
  { label: t('host.tag.title'), run: () => openTagAssign(row) },
  { label: t(row.enabled ? 'host.action.disable' : 'host.action.enable'), disabled: busyNames.value.has(row.name), run: () => toggleEnabled(row) },
  ...(row.type === 'agent' ? [] : [{ label: t('host.agent.migrate'), run: () => openAgent(row) }]),
  { label: t('common.delete'), danger: true, disabled: busyNames.value.has(row.name), run: () => onDelete(row) }
  ]
}

const mobileSelecting = ref(false)
function exitMobileSelection() {
  mobileSelecting.value = false
  selectedHosts.value = []
}

function selectMobileRow(row: AdminHostSummary) {
  if (!mobileSelecting.value) {
    void openEdit(row)
    return
  }

  selectedHosts.value = selectedHosts.value.some((item) => item.id === row.id)
    ? selectedHosts.value.filter((item) => item.id !== row.id)
    : [...selectedHosts.value, row]
}

watch(mobile, (active) => {
  if (!active) mobileSelecting.value = false
})

</script>

<template>
  <div>
    <PageHeader
      v-if="!mobile"
      icon="i-carbon-data-center"
      :title="t('nav.hosts')"
      :subtitle="t('page.hosts.subtitle')"
      narrow
    >
      <template #actions>
        <el-button @click="tagManagerVisible = true">
          <span class="i-carbon-tag text-base" />
          {{ t('host.tag.manage') }}
        </el-button>
        <el-button @click="openAgent(null)">{{ t('host.agent.add') }}</el-button>
        <el-button type="primary" @click="openCreate">{{ t('host.action.create') }}</el-button>
      </template>
    </PageHeader>

    <MobileResourceList
      v-if="mobile"
      :title="t('nav.hosts')"
      :total-label="mobileSummary"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :empty="isEmpty ? t('host.empty') : undefined"
      :selecting="mobileSelecting"
      :selected-count="selectedHosts.length"
      :batch-action="{ label: t('host.tag.batch.action'), run: openTagBatch, disabled: !selectedHosts.length || tagBatchBusy, danger: false }"
      @enter-selection="mobileSelecting = true"
      @exit-selection="exitMobileSelection"
      @retry="load"
    >
      <!--
        主机卡：与总览页共用 `HostCard`（名称 / 连接状态 / 连接方式 / 分组 / 观测时间）。
        ⚠️ 卡片主体在移动端**不导航**（`enter-on-activate="false"`）：
        管理页里点卡片是「打开这台主机的编辑」，选中态则是「切换选区」。
      -->
      <HostCard
        v-for="row in hosts"
        :key="row.id"
        :host="toOverview(row)"
        :actions="mobileRowActions(row)"
        :observed-at="observedAtOf(row)"
        :group-name="groupNameOf(row)"
        :enter-on-activate="false"
        :selecting="mobileSelecting"
        :selected="selectedHosts.some((item) => item.id === row.id)"
        @activate="selectMobileRow(row)"
      />
    </MobileResourceList>

    <SectionCard v-else :title="t('host.list.title')" density="flush">
      <template #actions>
        <ListToolbar :selected-count="selectedHosts.length" :busy="tagBatchBusy">
          <template #filters>
            <span class="text-xs text-content-muted">{{ loading && hosts.length === 0 ? t('common.loading') : t('host.total', { total: hosts.length }) }}</span>
          </template>

          <template #batch="{ count, busy }">
            <IconActionButton
              icon="i-carbon-tag"
              :label="t('host.tag.batch.action')"
              show-label
              placement="bottom"
              :disabled="count === 0 || busy"
              :hint="count === 0 ? t('container.batch.selectFirst') : undefined"
              @click="openTagBatch"
            />
          </template>

          <template #extra>
            <!--
              刷新按钮**用图标**：它是一个「随时可点」的高频动作，
              而「刷新」两个字占了整个按钮的宽度却不增加任何信息量。
              ⚠️ 图标放在 `icon` 插槽里（不是默认插槽）：EP 的 Button 在 `loading` 时
              会用转圈图标**替换** `icon` 插槽的内容，两个都渲染就成了「转圈 + 图标」。
            -->
            <el-tooltip
              :content="t('common.refresh')"
              placement="bottom"
              :show-after="TIP_DELAY_MS"
            >
              <span class="inline-flex">
                <el-button
                  text
                  circle
                  :loading="loading"
                  :aria-label="t('common.refresh')"
                  @click="load"
                >
                  <template #icon><span class="i-carbon-renew" /></template>
                </el-button>
              </span>
            </el-tooltip>
          </template>
        </ListToolbar>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <template v-else>
        <el-table
          v-loading="loading"
          :data="hosts"
          :row-key="(row: AdminHostSummary) => row.id"
          empty-text=""
          @selection-change="onSelectionChange"
        >
          <el-table-column type="selection" width="44" reserve-selection />
          <el-table-column :label="t('host.col.name')" min-width="180">
            <template #default="{ row }">
              <div class="min-w-0">
                <div class="font-medium text-content-strong app-truncate">{{ row.name }}</div>
                <div class="text-xs text-content-faint">
                  {{ row.type === 'agent' ? 'Agent' : row.type === 'socket' ? t('host.type.socket') : t('host.type.tcp') }}
                </div>
              </div>
            </template>
          </el-table-column>

          <el-table-column :label="t('host.col.endpoint')" min-width="220">
            <template #default="{ row }">
              <span class="font-mono text-xs break-all">{{ row.endpoint }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('host.col.auth')" width="110">
            <template #default="{ row }">
              <span class="text-xs">{{ authLabel(row) }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('host.col.group')" width="140">
            <template #default="{ row }">
              <span v-if="row.groupId" class="text-xs">
                {{ groupNameById.get(row.groupId) ?? '—' }}
              </span>
              <span v-else class="text-xs text-content-faint">{{ t('host.group.ungrouped') }}</span>
            </template>
          </el-table-column>

          <!--
            标签（0.6.0）：点「打标」打开多选弹窗。
            ⚠️ 标签与分组是两种组织方式：分组是单一归属，标签是多对多自由打标；两者都不参与授权。
          -->
          <el-table-column :label="t('host.tag.title')" min-width="200">
            <template #default="{ row }">
              <div class="flex flex-wrap items-center gap-1">
                <span
                  v-for="tag in tags.filter((item) => (hostTagIds[row.name] ?? []).includes(item.id))"
                  :key="tag.id"
                  class="app-chip bg-surface-sunken text-content-muted ring-line-subtle"
                >
                  <span
                    class="h-1.5 w-1.5 rounded-full shrink-0"
                    :style="{ backgroundColor: tag.color ?? 'var(--brand-500)' }"
                    aria-hidden="true"
                  />
                  {{ tag.name }}
                </span>

                <el-button text size="small" class="!px-1.5" @click="openTagAssign(row)">
                  <span class="i-carbon-add-alt text-sm" />
                </el-button>
              </div>
            </template>
          </el-table-column>

          <!-- 三态：未探测（null）与离线（false）必须能区分，否则会让人去查网络而病因在别处 -->
          <el-table-column :label="t('host.col.reachable')" width="110">
            <template #default="{ row }">
              <span v-if="row.agentState" class="mr-2 text-xs">{{ agentStateLabel(row) }}</span>
              <span class="text-xs" :class="reachableClass(row)">{{ reachableLabel(row) }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('host.col.enabled')" width="90">
            <template #default="{ row }">
              <el-switch
                :model-value="row.enabled"
                :loading="busyNames.has(row.name)"
                @change="toggleEnabled(row)"
              />
            </template>
          </el-table-column>

          <!--
            与容器 / 镜像 / 用户页共用 IconActionButton：图标 + tooltip 文字标签。
            列宽 64 = 两个 24px 圆形按钮；省略 `align` 即左对齐，表头与图标同侧才不看着错位。
          -->
          <el-table-column :label="t('container.col.actions')" width="124">
            <template #default="{ row }">
              <!--
                ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：
                方形描边按钮（28px 见方）。
                列宽 124px：三个 28px 按钮 + 两个 4px 间隙 = 92px，
                加 EP `.cell` 的左右各 12px 内边距 → 124px 刚好。
              -->
              <div class="flex items-center gap-1">
                <IconActionButton icon="i-carbon-edit" :label="t('common.edit')" appearance="outlined" @click="openEdit(row)" />
                <IconActionButton
                  v-if="row.type !== 'agent'"
                  icon="i-carbon-connection-signal"
                  :label="t('host.agent.migrate')"
                  appearance="outlined"
                  @click="openAgent(row)"
                />
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  :loading="busyNames.has(row.name)"
                  appearance="outlined"
                  @click="onDelete(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>
      </template>

      <EmptyState v-if="isEmpty" icon="i-carbon-data-center" :description="t('host.empty')">
        <el-button type="primary" @click="openCreate">{{ t('host.action.create') }}</el-button>
      </EmptyState>
    </SectionCard>

    <!--
      分组列表在窄屏上是一张宽表（必然横向溢出），因此移动端不渲染它；
      「新建分组」放在页面菜单里。分组的编辑 / 删除在移动端暂无承载界面
      （见本次交付报告的「跨代理请求」）。
    -->
    <SectionCard v-if="!mobile" class="app-section" :title="t('host.group.listTitle')" :description="t('host.group.listHint')" density="flush">
      <template #actions>
        <el-button @click="openCreateGroup">{{ t('host.group.action.create') }}</el-button>
      </template>

      <div v-if="groups.length === 0" class="p-6">
        <EmptyState compact icon="i-carbon-folder" :description="t('host.group.empty')" />
      </div>

      <div v-else class="app-table-wrap">
        <table class="app-table">
          <thead>
            <tr>
              <th class="px-4">{{ t('host.group.name') }}</th>
              <th>{{ t('host.group.description') }}</th>
              <th class="text-right">{{ t('host.group.hostCount') }}</th>
              <th class="pr-4">{{ t('container.col.actions') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="group in groups" :key="group.id">
              <td class="px-4">
                <div class="text-sm text-content-strong">{{ groupLabel(group, t) }}</div>
                <!-- 内置分组的名字是英文标识，副行给出原始值，方便与 API / 日志对上 -->
                <div v-if="group.name !== groupLabel(group, t)" class="font-mono text-xs text-content-faint">
                  {{ group.name }}
                </div>
              </td>
              <td class="text-xs text-content-muted">
                {{ groupDescription(group, t) ?? '—' }}
              </td>
              <td class="text-right text-sm tabular-nums">{{ group.hostCount }}</td>
              <td class="pr-4">
                <!-- ⚠️ 与主机行**同一套外观**（`appearance="outlined"`）：同一张表里两种框会被读成两套控件 -->
                <div class="flex items-center gap-1">
                  <IconActionButton icon="i-carbon-edit" :label="t('common.edit')" appearance="outlined" @click="openEditGroup(group)" />
                  <IconActionButton
                    icon="i-carbon-trash-can"
                    :label="t('common.delete')"
                    tone="danger"
                    appearance="outlined"
                    @click="onDeleteGroup(group)"
                  />
                </div>
              </td>
            </tr>
          </tbody>
        </table>
      </div>
    </SectionCard>

    <AgentHostDialog v-model="agentDialogVisible" :host="agentTarget" @changed="load" />
    <HostFormDialog
      v-model="hostDialogVisible"
      :host="editingHost"
      :groups="groupOptions"
      @saved="onHostSaved"
    />
    <GroupFormDialog v-model="groupDialogVisible" :group="editingGroup" @saved="onGroupSaved" />

    <TagManagerDialog v-model="tagManagerVisible" @changed="onTagsChanged" />

    <HostTagAssignDialog
      v-model="tagAssignVisible"
      :host="tagTarget"
      :tag-ids="tagTarget ? (hostTagIds[tagTarget.name] ?? []) : []"
      @saved="onTagsChanged"
    />

    <HostTagBatchDialog
      v-model="tagBatchVisible"
      :host-names="selectedHosts.map((host) => host.name)"
      @saved="onTagsChanged"
    />
  </div>
</template>
