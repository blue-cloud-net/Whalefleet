<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useRouter } from 'vue-router'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { useAuthStore } from '@/stores/auth'
import { useHostStore } from '@/stores/host'
import { formatDateTime } from '@/utils/datetime'
import { listUsers } from '@/api/user'
import { ApiRequestError } from '@/api'
import { listRoles } from '@/api/role'
import {
  addTeamMembers,
  assignTeamRole,
  createTeam,
  getTeamDetail,
  listTeams,
  removeTeam,
  removeTeamMembers,
  revokeTeamRole,
  syncTeam,
  updateTeam
} from '@/api/team'
import type {
  AdminUserSummary,
  RoleSummary,
  TeamDetail,
  TeamRoleAssignmentSummary,
  TeamSummary
} from '@/types/api'

/**
 * 团队管理页（0.13.0）。
 *
 * ## 最重要的产品语义：团队只收窄、不授予
 * 团队角色是**权限上限**，不是授权来源。加成员**不会**让他获得任何权限；
 * 只有「同步到成员」才会把团队角色写成成员的个人授权基线。
 * 页头那句提示不是装饰——不写清这一点，用户会以为「加进团队就有权限了」。
 */
const { t } = useI18n()
const auth = useAuthStore()
const hostStore = useHostStore()

/**
 * 手机布局。
 *
 * 手机端走**卡片列表**：桌面表格的操作列要横向滚动才看得见，
 * 而行内纯图标按钮在手机上既不可发现也不够 44px。
 */
const isMobile = useMobileLayout()
const router = useRouter()

const canWrite = computed(() => auth.hasPermission('team.write'))

const teams = ref<TeamSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
const pageSize = ref(20)
const loading = ref(false)
const error = ref<string | null>(null)
/** 失败时的错误码：用于区分「没权限」与「一般失败」两种手机反馈态。 */
const errorCode = ref<number | null>(null)

const roles = ref<RoleSummary[]>([])
const allUsers = ref<AdminUserSummary[]>([])

const pageCount = computed(() => Math.max(1, Math.ceil(total.value / pageSize.value)))
const isEmpty = computed(() => !loading.value && error.value === null && teams.value.length === 0)

// ===== 创建 / 编辑 =====
const formVisible = ref(false)
const formSaving = ref(false)
/** null = 新建；非 null = 编辑（只允许改可读名称与备注） */
const editing = ref<TeamSummary | null>(null)
const form = ref({ name: '', displayName: '', description: '' })

// ===== 成员 =====
const membersVisible = ref(false)
const membersLoading = ref(false)
const membersTarget = ref<TeamSummary | null>(null)
const detail = ref<TeamDetail | null>(null)
const selectedUserIds = ref<string[]>([])

// ===== 角色 =====
const rolesVisible = ref(false)
const rolesTarget = ref<TeamSummary | null>(null)
const roleForm = ref({ role: '', host: '', containerId: '' })

// ===== 手机端删除确认 =====
/** 待删除的团队（`null` = 没有待确认的删除）。 */
const removeTarget = ref<TeamSummary | null>(null)
const removeVisible = ref(false)
const removeBusy = ref(false)

/**
 * 手机上的**全屏单栏**表单壳。
 *
 * ⚠️ 只给「新建 / 编辑团队」用：它是一个真正的表单（有草稿要保护）。
 * 「成员」与「团队角色」两个对话框是清单（没有草稿），
 * 它们只借用 `mobile-form-dialog` 的样式（全屏 + 底部粘性操作区）。
 */
const teamFormMobile = useMobileFormDialog(formVisible, formSaving)
const {
  mobile: teamFormIsMobile,
  dirty: teamFormDirty,
  style: teamFormStyle,
  close: closeTeamForm,
  beforeClose: beforeTeamFormClose
} = teamFormMobile

/**
 * 手机端打开对话框时收起底部导航条。
 *
 * ⚠️ 底部条压在对话框之上会挡住「取消 / 保存」，
 * 而这两个按钮在手机上正是最需要够得着的。
 * ⚠️ 这条注册必须在三个对话框的 ref **之后**：
 * `useHideMobileBottomBar` 的 watcher 是 immediate 的，
 * 它的 getter 会在 setup 里同步跑一次。
 */
useHideMobileBottomBar(
  () => isMobile.value && (formVisible.value || membersVisible.value || rolesVisible.value)
)

/**
 * 表单**打开那一刻**的内容（草稿基线）。
 *
 * ⚠️ 草稿判定必须与基线**比对**，不能只看「有没有发生过修改」：
 * 打开对话框时表单本身会被重置成新的一份，
 * 那次重置若被算成改动，用户一点「取消」就会被问「放弃修改？」。
 */
const formBaseline = ref('')

/** 打开对话框时记录基线。 */
function resetFormBaseline(): void {
  formBaseline.value = JSON.stringify(form.value)
}

watch(
  form,
  () => {
    if (!formVisible.value) return
    teamFormDirty.value = JSON.stringify(form.value) !== formBaseline.value
  },
  { deep: true }
)

async function load(): Promise<void> {
  loading.value = true
  try {
    const result = await listTeams({ pageIndex: pageIndex.value, pageSize: pageSize.value })
    teams.value = result.items
    total.value = result.total
    pageIndex.value = result.pageIndex
    pageSize.value = result.pageSize
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

async function ensureLookups(): Promise<void> {
  // 主机下拉要的是**全部可见主机**（团队角色可以做主机级作用域），
  // 这里复用全局 store；它自带并发去重，重复调用不会多打请求。
  await hostStore.ensureLoaded()

  if (roles.value.length === 0) {
    roles.value = await listRoles()
  }

  if (allUsers.value.length === 0) {
    allUsers.value = (await listUsers({ pageIndex: 0, pageSize: 100 })).items
  }
}

function openCreate(): void {
  editing.value = null
  form.value = { name: '', displayName: '', description: '' }
  resetFormBaseline()
  formVisible.value = true
}

function openEdit(team: TeamSummary): void {
  editing.value = team
  form.value = {
    name: team.name,
    displayName: team.displayName ?? '',
    description: team.description ?? ''
  }
  resetFormBaseline()
  formVisible.value = true
}

async function submitForm(): Promise<void> {
  formSaving.value = true
  try {
    if (editing.value === null) {
      await createTeam({
        name: form.value.name.trim(),
        displayName: form.value.displayName.trim() || undefined,
        description: form.value.description.trim() || undefined
      })
      ElMessage.success(t('team.create.done', { name: form.value.name.trim() }))
    } else {
      await updateTeam({
        teamId: editing.value.id,
        displayName: form.value.displayName.trim() || undefined,
        description: form.value.description.trim() || undefined
      })
      ElMessage.success(t('common.saved'))
    }

    formVisible.value = false
    await load()
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    formSaving.value = false
  }
}

/**
 * 删除一个团队。
 *
 * ⚠️ 桌面与手机走**两条不同的确认路径**：
 * - 桌面：`ElMessageBox.confirm`；
 * - 手机：`MobileDangerConfirm`（全屏单栏 + 输入团队名才让提交）。
 *
 * 团队删除会**撤掉已发放的团队角色授权**，因此手机端要求用户
 * 打出团队名——它比「确定 / 取消」两个按钮更能证明用户知道自己在删什么。
 */
async function onRemove(team: TeamSummary): Promise<void> {
  if (isMobile.value) {
    removeTarget.value = team
    removeVisible.value = true
    return
  }

  try {
    await ElMessageBox.confirm(
      t('team.deleteConfirm', { name: team.displayName ?? team.name }),
      t('team.action.remove'),
      { confirmButtonText: t('common.delete'), cancelButtonText: t('common.cancel'), type: 'warning' }
    )
  } catch {
    return
  }

  await performRemove(team)
}

/** 真正执行删除（两条确认路径共用）。 */
async function performRemove(team: TeamSummary): Promise<void> {
  try {
    await removeTeam(team.id)
    ElMessage.success(t('common.saved'))
    removeVisible.value = false
    await load()
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  }
}

/** 手机端危险确认通过。 */
async function confirmRemove(): Promise<void> {
  const target = removeTarget.value
  if (!target) return

  await performRemove(target)
}

async function openMembers(team: TeamSummary): Promise<void> {
  membersTarget.value = team
  membersVisible.value = true
  selectedUserIds.value = []
  await Promise.all([loadDetail(team.id), ensureLookups()])
}

async function loadDetail(teamId: string): Promise<void> {
  membersLoading.value = true
  try {
    detail.value = await getTeamDetail(teamId)
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
    detail.value = null
  } finally {
    membersLoading.value = false
  }
}

async function addMembers(): Promise<void> {
  if (!membersTarget.value || selectedUserIds.value.length === 0) return

  membersLoading.value = true
  try {
    await addTeamMembers(membersTarget.value.id, selectedUserIds.value)
    selectedUserIds.value = []
    await Promise.all([loadDetail(membersTarget.value.id), load()])
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    membersLoading.value = false
  }
}

async function removeMember(userId: string): Promise<void> {
  if (!membersTarget.value) return

  membersLoading.value = true
  try {
    await removeTeamMembers(membersTarget.value.id, [userId])
    await Promise.all([loadDetail(membersTarget.value.id), load()])
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    membersLoading.value = false
  }
}

async function openRoles(team: TeamSummary): Promise<void> {
  rolesTarget.value = team
  rolesVisible.value = true
  roleForm.value = { role: '', host: '', containerId: '' }
  await Promise.all([loadDetail(team.id), ensureLookups()])
}

async function assignRole(): Promise<void> {
  if (!rolesTarget.value || roleForm.value.role.length === 0) return

  membersLoading.value = true
  try {
    await assignTeamRole(rolesTarget.value.id, {
      role: roleForm.value.role,
      host: roleForm.value.host.trim() || undefined,
      containerId: roleForm.value.containerId.trim() || undefined
    })
    roleForm.value = { role: '', host: '', containerId: '' }
    await Promise.all([loadDetail(rolesTarget.value.id), load()])
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    membersLoading.value = false
  }
}

async function revokeRole(assignment: TeamRoleAssignmentSummary): Promise<void> {
  if (!rolesTarget.value) return

  membersLoading.value = true
  try {
    await revokeTeamRole(rolesTarget.value.id, {
      role: assignment.role,
      host: assignment.hostName ?? undefined,
      containerId: assignment.containerId ?? undefined
    })
    await Promise.all([loadDetail(rolesTarget.value.id), load()])
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    membersLoading.value = false
  }
}

/**
 * 「同步到成员」：把团队角色写成成员的个人授权基线。
 *
 * ⚠️ 手机端**不再问一次**：桌面用的是 `ElMessageBox`，
 * 那个小弹窗在 390px 宽的屏幕上按不到 44px 的按钮；
 * 而同步的结果（新增 / 跳过 / 成员数）会完整回显在成功提示里，
 * 它本身幂等、可重复执行，事后看得见。
 * ⚠️ 团队页头与手机卡片列表里一直挂着 `team.hint`
 * （「团队只收窄、不授予」），这句语义提示没有因为少了确认框而消失。
 */
async function onSync(team: TeamSummary): Promise<void> {
  if (!isMobile.value) {
    try {
      await ElMessageBox.confirm(
        t('team.hint'),
        t('team.action.sync'),
        { confirmButtonText: t('team.action.sync'), cancelButtonText: t('common.cancel'), type: 'info' }
      )
    } catch {
      return
    }
  }

  try {
    const result = await syncTeam(team.id)
    ElMessage.success(
      t('team.sync.done', {
        assigned: result.assigned,
        skipped: result.skipped,
        members: result.members
      })
    )
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  }
}

/**
 * 翻页。
 *
 * ⚠️ 翻页后必须回到服务端重新取数——分页是**服务端切片**，
 * 前端切片只能切到当前页，命中数会变成假数字。
 */
async function goToPage(next: number): Promise<void> {
  if (next < 0 || next >= pageCount.value) return

  pageIndex.value = next
  await load()
}

function candidateUsers(): AdminUserSummary[] {
  const existing = new Set((detail.value?.members ?? []).map((member) => member.userId))
  return allUsers.value.filter((user) => !existing.has(user.id))
}

/**
 * 手机端的反馈态。
 *
 * | 情况 | 状态 | 为什么这么分 |
 * |------|------|-------------|
 * | 加载中 | `loading` | 只出骨架，不出文案 |
 * | 没权限（1500 / 1501 / 1502） | `forbidden` | 说清是权限问题，而不是一句「加载失败」 |
 * | 其它失败 | `error` | 显示服务端给的原因 |
 * | 一个团队都没有 | `empty` | 给「新建团队」的出口 |
 *
 * ⚠️ 团队列表**没有服务端搜索**，因此不会出现「筛选无结果」：
 * 手机端也不做前端过滤（只能筛到当前页，命中数会变成假数字）。
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    if (errorCode.value === 1500 || errorCode.value === 1501 || errorCode.value === 1502) {
      return 'forbidden'
    }
    return 'error'
  }
  if (teams.value.length === 0) return 'empty'
  return null
})

/**
 * 反馈态的下一步。
 *
 * - **空清单** → 「新建团队」（没写权限时不给出口）；
 * - **没权限** → 「返回总览」（权限不足时待在这一页没有出路）；
 * - 失败由 `MobileResourceList` 自己给「重试」。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty' && canWrite.value) {
    return { label: t('team.action.create'), icon: 'i-carbon-add', run: openCreate }
  }
  if (mobileState.value === 'forbidden') {
    return {
      label: t('mobile.common.backToOverview'),
      icon: 'i-carbon-arrow-left',
      run: () => {
        void router.push('/overview')
      }
    }
  }
  return undefined
})

/**
 * 页面级动作（进页头的 `⋯`）。
 *
 * ⚠️ 「新建团队」**常驻**而不是「没权限时才隐藏」：
 * 隐藏入口会让用户以为这个功能不存在，而它只是需要一个权限。
 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  {
    label: t('team.action.create'),
    icon: 'i-carbon-add',
    disabled: !canWrite.value,
    run: openCreate
  },
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: load }
])

/**
 * 行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * 每一项都**带文字**：手机上的纯图标要靠猜，
 * 而「同步到成员」与「删除团队」的差别正是最不该靠猜的地方。
 */
function mobileRowActions(team: TeamSummary): MobileResourceAction[] {
  return [
    {
      label: t('team.action.addMembers'),
      icon: 'i-carbon-user-multiple',
      run: () => openMembers(team)
    },
    {
      label: t('team.action.assignRole'),
      icon: 'i-carbon-user-role',
      run: () => openRoles(team)
    },
    {
      label: t('team.action.sync'),
      icon: 'i-carbon-renew',
      disabled: !canWrite.value,
      run: () => onSync(team)
    },
    ...(canWrite.value
      ? [
          {
            label: t('common.edit'),
            icon: 'i-carbon-edit',
            run: () => openEdit(team)
          },
          {
            label: t('common.delete'),
            icon: 'i-carbon-trash-can',
            danger: true,
            run: () => onRemove(team)
          }
        ]
      : [])
  ]
}

watch(() => auth.user?.username, load, { immediate: true })
</script>

<template>
  <div>
    <!--
      ⚠️ 桌面页头在手机分支**不挂载**：手机形态的标题与页头 `⋯`
      由 `MobileResourceList` 自己渲染，两个标题同时出现会让用户
      以为页面上有两份东西。
    -->
    <PageHeader
      v-if="!isMobile"
      icon="i-carbon-group"
      :title="t('nav.teams')"
      :subtitle="t('team.hint')"
      narrow
    >
      <template #actions>
        <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
        <el-button v-if="canWrite" type="primary" @click="openCreate">
          {{ t('team.action.create') }}
        </el-button>
      </template>
    </PageHeader>

    <!--
      手机形态：**卡片列表**。
      ⚠️ 与桌面表格**互斥挂载**（`v-if` / `v-else`）。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('nav.teams')"
      :total-label="t('common.totalItems', { total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :empty="isEmpty ? t('team.empty') : undefined"
      :page-index="pageIndex"
      :page-count="pageCount"
      @change-page="goToPage"
      @retry="load"
    >
      <!--
        ⚠️ 团队页头那句「团队只收窄、不授予」在桌面是**副标题**，
        手机上没有副标题位——但它恰恰是这一页最容易被误解的一句，
        因此在列表里以提示行的形式保留。
      -->
      <p class="text-xs text-content-warn">{{ t('team.hint') }}</p>

      <MobileResourceCard
        v-for="row in teams"
        :key="row.id"
        :title="row.displayName || row.name"
        :actions="mobileRowActions(row)"
        passive
      >
        <!-- 团队标识：与可读名称分开显示（两者不同时才看得出差在哪） -->
        <span v-if="row.displayName" class="text-xs text-content-faint">{{ row.name }}</span>

        <span class="mobile-team-field">
          <span class="mobile-team-key">{{ t('team.col.members') }}</span>
          <span class="mobile-team-value">{{ row.memberCount }}</span>
        </span>
        <span class="mobile-team-field">
          <span class="mobile-team-key">{{ t('team.col.roles') }}</span>
          <span class="mobile-team-value">{{ row.roleAssignmentCount }}</span>
        </span>
        <span class="text-xs text-content-muted">
          {{ t('user.col.created') }} · {{ formatDateTime(row.creationTime) }}
        </span>
      </MobileResourceCard>
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <!--
          加载中不显示裸的「0」：
          裸数字既没有单位（几个团队？），在数据到达前还会被读成「一个都没有」。
        -->
        <span class="text-xs text-content-muted">
          {{ loading && total === 0 ? t('common.loading') : t('common.totalItems', { total }) }}
        </span>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <el-table v-else v-loading="loading" :data="teams" :row-key="(row: TeamSummary) => row.id" empty-text="">
        <el-table-column :label="t('team.col.name')" min-width="220">
          <template #default="{ row }">
            <div class="min-w-0">
              <div class="font-medium text-content-strong app-truncate">
                {{ row.displayName || row.name }}
              </div>
              <div class="text-xs text-content-muted">{{ row.name }}</div>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="t('team.col.members')" width="100">
          <template #default="{ row }">
            <span class="text-sm">{{ row.memberCount }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('team.col.roles')" width="100">
          <template #default="{ row }">
            <span class="text-sm">{{ row.roleAssignmentCount }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('user.col.created')" width="170">
          <template #default="{ row }">
            <span class="text-xs text-content-muted">{{ formatDateTime(row.creationTime) }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('container.col.actions')" width="180">
          <template #default="{ row }">
            <!--
              ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：
              方形描边按钮（28px 见方）。
              列宽 180px：五个 28px 按钮 + 四个 4px 间隙 = 156px，
              再加 EP `.cell` 的左右各 12px 内边距 → 180px 刚好。
            -->
            <div class="flex items-center gap-1">
              <IconActionButton
                icon="i-carbon-user-multiple"
                :label="t('team.action.addMembers')"
                appearance="outlined"
                @click="openMembers(row)"
              />
              <IconActionButton
                icon="i-carbon-user-role"
                :label="t('team.action.assignRole')"
                appearance="outlined"
                @click="openRoles(row)"
              />
              <IconActionButton
                icon="i-carbon-renew"
                :label="t('team.action.sync')"
                :disabled="!canWrite"
                appearance="outlined"
                @click="onSync(row)"
              />
              <template v-if="canWrite">
                <IconActionButton icon="i-carbon-edit" :label="t('common.edit')" appearance="outlined" @click="openEdit(row)" />
                <IconActionButton
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  appearance="outlined"
                  @click="onRemove(row)"
                />
              </template>
            </div>
          </template>
        </el-table-column>
      </el-table>

      <EmptyState v-if="isEmpty" icon="i-carbon-group" :description="t('team.empty')">
        <el-button v-if="canWrite" type="primary" @click="openCreate">
          {{ t('team.action.create') }}
        </el-button>
      </EmptyState>

      <div v-if="!error && pageCount > 1" class="flex items-center justify-end gap-2 px-4 py-3">
        <el-button size="small" :disabled="pageIndex === 0" @click="pageIndex -= 1; load()">
          {{ t('common.prev') }}
        </el-button>
        <span class="text-xs text-content-muted">{{ pageIndex + 1 }} / {{ pageCount }}</span>
        <el-button size="small" :disabled="pageIndex + 1 >= pageCount" @click="pageIndex += 1; load()">
          {{ t('common.next') }}
        </el-button>
      </div>
    </SectionCard>

    <!--
      创建 / 编辑。
      ⚠️ 手机上扩成**全屏单栏**（`useMobileFormDialog`）：内容区自己滚，
      取消 / 保存固定在底部；改过没提交就离开会问「放弃修改？」。
    -->
    <el-dialog
      v-model="formVisible"
      :title="editing ? t('common.edit') : t('team.create.title')"
      width="min(520px, 92vw)"
      :fullscreen="teamFormIsMobile"
      :class="{ 'mobile-form-dialog': teamFormIsMobile }"
      :style="teamFormStyle"
      :before-close="beforeTeamFormClose"
      :close-on-click-modal="!formSaving"
      :close-on-press-escape="!formSaving"
      :footer-class="teamFormIsMobile
        ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
        : ''"
    >
      <el-form label-position="top" class="space-y-3">
        <el-form-item :label="t('team.form.name')">
          <el-input v-model="form.name" :disabled="editing !== null" />
        </el-form-item>
        <el-form-item :label="t('team.form.displayName')">
          <el-input v-model="form.displayName" />
        </el-form-item>
        <el-form-item :label="t('team.form.description')">
          <el-input v-model="form.description" type="textarea" :rows="3" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :class="teamFormIsMobile ? 'flex-1' : ''" @click="closeTeamForm">
          {{ t('common.cancel') }}
        </el-button>
        <el-button
          :class="teamFormIsMobile ? 'flex-1' : ''"
          type="primary"
          :loading="formSaving"
          @click="submitForm"
        >
          {{ editing ? t('common.save') : t('team.create.submit') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 成员 -->
    <!--
      成员清单。
      ⚠️ 手机上扩成**全屏单栏**：桌面那张表有五列，
      在 390px 宽的屏幕上只能横向滚动，而滚动表里的操作列
      是最难被发现的地方。
    -->
    <el-dialog
      v-model="membersVisible"
      :title="t('team.action.addMembers')"
      width="min(760px, 94vw)"
      :fullscreen="isMobile"
      :class="{ 'mobile-form-dialog': isMobile }"
      :footer-class="isMobile
        ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
        : ''"
    >
      <p class="mb-3 text-xs text-content-warn">{{ t('team.hint') }}</p>

      <!--
        ⚠️ 手机端：**单栏**（下拉占满一行，按钮另起一行）。
        桌面那一排是「320px 下拉 + 按钮」并排，
        在 390px 宽的屏幕上会把按钮挤到只剩半个。
        ⚠️ 按钮用原生 `button` 而不是 `el-button`：
        Element Plus 的按钮默认 32px 高，够不到手机上的 44px 触控门槛。
      -->
      <div v-if="isMobile && canWrite" class="mb-3 grid gap-2">
        <el-select
          v-model="selectedUserIds"
          multiple
          filterable
          class="w-full"
          :placeholder="t('team.member.addHint')"
        >
          <el-option v-for="user in candidateUsers()" :key="user.id" :value="user.id" :label="user.username" />
        </el-select>
        <button
          type="button"
          class="mobile-team-primary-action"
          :disabled="selectedUserIds.length === 0 || membersLoading"
          @click="addMembers"
        >
          {{ t('team.member.join') }}
        </button>
      </div>

      <div v-else-if="canWrite" class="flex items-end gap-2 mb-3 flex-wrap">
        <el-select v-model="selectedUserIds" multiple filterable class="!w-80" :placeholder="t('team.member.addHint')">
          <el-option v-for="user in candidateUsers()" :key="user.id" :value="user.id" :label="user.username" />
        </el-select>
        <el-button type="primary" :disabled="selectedUserIds.length === 0" :loading="membersLoading" @click="addMembers">
          {{ t('team.member.join') }}
        </el-button>
      </div>

      <!--
        手机端：成员用**单栏清单**（不是表格）。
        ⚠️ 每一行一个 44px 高的「移除成员」文字按钮——
        桌面表格里那个 28px 的图标按钮在手机上既不可发现也不够高。
      -->
      <div v-if="isMobile" v-loading="membersLoading" class="grid gap-2">
        <p v-if="!membersLoading && (detail?.members ?? []).length === 0" class="text-sm text-content-muted">
          {{ t('team.member.empty') }}
        </p>
        <div
          v-for="member in detail?.members ?? []"
          :key="member.userId"
          class="mobile-team-row"
        >
          <div class="min-w-0">
            <div class="font-medium text-content-strong app-truncate">{{ member.username }}</div>
            <el-tag v-if="member.isDisabled" size="small" type="danger">
              {{ t('user.status.disabled') }}
            </el-tag>
            <el-tag v-else-if="member.mustChangePassword" size="small" type="warning">
              {{ t('user.status.mustChange') }}
            </el-tag>
            <el-tag v-else size="small" type="success">
              {{ t('user.status.enabled') }}
            </el-tag>
          </div>
          <button
            v-if="canWrite"
            type="button"
            class="mobile-team-row-action"
            :disabled="membersLoading"
            @click="removeMember(member.userId)"
          >
            {{ t('team.action.removeMembers') }}
          </button>
        </div>
      </div>

      <el-table v-else v-loading="membersLoading" :data="detail?.members ?? []" size="small" empty-text="">
        <el-table-column label="User" prop="username" min-width="180" />
        <el-table-column :label="t('team.col.members')" width="110">
          <template #default="{ row }">
            <el-tag v-if="row.isDisabled" size="small" type="danger">{{ t('user.status.disabled') }}</el-tag>
            <el-tag v-else-if="row.mustChangePassword" size="small" type="warning">{{ t('user.status.mustChange') }}</el-tag>
            <el-tag v-else size="small" type="success">{{ t('user.status.enabled') }}</el-tag>
          </template>
        </el-table-column>
        <!--
          行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
          方形描边图标按钮（28px 见方）。
          列宽 60px：一个 28px 按钮 + EP `.cell` 的左右各 12px 内边距 = 52px，取 60。
          ⚠️ 「移出成员」用 `i-carbon-user-minus`（人 + 减号），不是 `i-carbon-trash-can`：
          移出团队**不删除用户**，垃圾桶会被读成「把这个账号删了」。
        -->
        <el-table-column :label="t('container.col.actions')" width="60" align="right">
          <template #default="{ row }">
            <div v-if="canWrite" class="flex items-center justify-end">
              <IconActionButton
                icon="i-carbon-user-minus"
                :label="t('team.action.removeMembers')"
                tone="danger"
                appearance="outlined"
                @click="removeMember(row.userId)"
              />
            </div>
          </template>
        </el-table-column>
        <template #empty>
          <span class="text-sm text-content-muted">{{ t('team.member.empty') }}</span>
        </template>
      </el-table>

      <template #footer>
        <el-button @click="membersVisible = false">{{ t('common.close') }}</el-button>
      </template>
    </el-dialog>

    <!-- 团队角色（权限上限） -->
    <!--
      团队角色（权限上限）。
      ⚠️ 手机上扩成**全屏单栏**，授权清单由表格换成单栏清单。
    -->
    <el-dialog
      v-model="rolesVisible"
      :title="t('team.action.assignRole')"
      width="min(820px, 94vw)"
      :fullscreen="isMobile"
      :class="{ 'mobile-form-dialog': isMobile }"
      :footer-class="isMobile
        ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
        : ''"
    >
      <p class="mb-3 text-xs text-content-muted">{{ t('team.role.assignHint') }}</p>

      <!--
        ⚠️ 手机端：**单栏**（角色 / 主机 / 容器各占一行，创建按钮另起一行）。
        桌面那一排是四个并排控件，在 390px 宽的屏幕上会挤成两行且互相错位。
      -->
      <div v-if="isMobile && canWrite" class="mb-3 grid gap-2">
        <el-select v-model="roleForm.role" class="w-full" :placeholder="t('user.form.role')">
          <el-option v-for="role in roles" :key="role.id" :value="role.name" :label="role.displayName || role.name" />
        </el-select>
        <el-select v-model="roleForm.host" class="w-full" clearable :placeholder="t('team.role.global')">
          <el-option :value="''" :label="t('team.role.global')" />
          <el-option v-for="host in hostStore.hosts" :key="host.id" :value="host.name" :label="host.name" />
        </el-select>
        <el-input v-model="roleForm.containerId" class="w-full" :placeholder="t('team.role.container')" />
        <button
          type="button"
          class="mobile-team-primary-action"
          :disabled="roleForm.role.length === 0 || membersLoading"
          @click="assignRole"
        >
          {{ t('common.create') }}
        </button>
      </div>

      <div v-else-if="canWrite" class="flex items-end gap-2 mb-3 flex-wrap">
        <el-select v-model="roleForm.role" class="!w-44" :placeholder="t('user.form.role')">
          <el-option v-for="role in roles" :key="role.id" :value="role.name" :label="role.displayName || role.name" />
        </el-select>
        <el-select v-model="roleForm.host" class="!w-44" clearable :placeholder="t('team.role.global')">
          <el-option :value="''" :label="t('team.role.global')" />
          <el-option v-for="host in hostStore.hosts" :key="host.id" :value="host.name" :label="host.name" />
        </el-select>
        <el-input v-model="roleForm.containerId" class="!w-56" :placeholder="t('team.role.container')" />
        <el-button type="primary" :disabled="roleForm.role.length === 0" :loading="membersLoading" @click="assignRole">
          {{ t('common.create') }}
        </el-button>
      </div>

      <!-- 手机端：授权清单用**单栏清单**（不是表格）。 -->
      <div v-if="isMobile" v-loading="membersLoading" class="grid gap-2">
        <p
          v-if="!membersLoading && (detail?.roleAssignments ?? []).length === 0"
          class="text-sm text-content-muted"
        >
          {{ t('team.role.empty') }}
        </p>
        <div
          v-for="assignment in detail?.roleAssignments ?? []"
          :key="`${assignment.role}-${assignment.hostName ?? ''}-${assignment.containerId ?? ''}`"
          class="mobile-team-row"
        >
          <div class="min-w-0">
            <div class="font-medium text-content-strong app-truncate">
              {{ assignment.roleDisplayName || assignment.role }}
            </div>
            <div class="text-xs text-content-muted">
              {{ assignment.hostName || t('team.role.global') }}
              <span v-if="assignment.containerId"> · {{ assignment.containerId }}</span>
            </div>
          </div>
          <button
            v-if="canWrite"
            type="button"
            class="mobile-team-row-action is-danger"
            :disabled="membersLoading"
            @click="revokeRole(assignment)"
          >
            {{ t('common.delete') }}
          </button>
        </div>
      </div>

      <el-table v-else v-loading="membersLoading" :data="detail?.roleAssignments ?? []" size="small" empty-text="">
        <el-table-column :label="t('user.form.role')" min-width="150">
          <template #default="{ row }">{{ row.roleDisplayName || row.role }}</template>
        </el-table-column>
        <el-table-column :label="t('host.col.name')" min-width="140">
          <template #default="{ row }">{{ row.hostName || t('team.role.global') }}</template>
        </el-table-column>
        <el-table-column :label="t('team.role.container')" min-width="160">
          <template #default="{ row }">
            <code class="text-xs">{{ row.containerId || '—' }}</code>
          </template>
        </el-table-column>
        <!-- 行动作：同成员表（`appearance="outlined"`）；这是**撤销一条角色分配**，不是删角色本身 -->
        <el-table-column :label="t('container.col.actions')" width="60" align="right">
          <template #default="{ row }">
            <div v-if="canWrite" class="flex items-center justify-end">
              <IconActionButton
                icon="i-carbon-trash-can"
                :label="t('common.delete')"
                tone="danger"
                appearance="outlined"
                @click="revokeRole(row)"
              />
            </div>
          </template>
        </el-table-column>
        <template #empty>
          <span class="text-sm text-content-muted">{{ t('team.role.empty') }}</span>
        </template>
      </el-table>

      <template #footer>
        <el-button @click="rolesVisible = false">{{ t('common.close') }}</el-button>
      </template>
    </el-dialog>

    <!--
      手机端的删除确认：输入**团队名**才让提交。
      ⚠️ 主机名这一栏写「全局作用域」：团队不是某台机器上的对象，
      它影响的是成员在**所有**主机上的权限上限。
    -->
    <MobileDangerConfirm
      v-model="removeVisible"
      mode="name"
      :host="t('permission.scope.global')"
      :action="t('common.delete')"
      :object-name="removeTarget ? (removeTarget.displayName || removeTarget.name) : ''"
      :submitting="removeBusy"
      @confirm="confirmRemove"
    >
      <p class="text-xs text-content-muted">
        {{ t('team.deleteConfirm', { name: removeTarget?.displayName || removeTarget?.name || '' }) }}
      </p>
    </MobileDangerConfirm>
  </div>
</template>

<style scoped>
/*
  手机端团队清单的行。
  ⚠️ 触控目标 ≥ 44px：桌面表格里那个 28px 的图标按钮
  在手机上既不可发现也不够高。
*/
.mobile-team-row {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .75rem;
  min-width: 0;
  padding: .5rem .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
}
.mobile-team-row-action {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 .75rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--text-body));
  font: inherit;
  font-size: .875rem;
  white-space: nowrap;
}
.mobile-team-row-action:disabled {
  opacity: .5;
  cursor: not-allowed;
}
/* 危险动作：文字转红（框体保持中性，满屏红框会把整页变成警报器） */
.mobile-team-row-action.is-danger {
  color: rgb(var(--status-down));
}
/* 手机端的主操作按钮：触控目标 ≥ 44px */
.mobile-team-primary-action {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 .875rem;
  border: 1px solid transparent;
  border-radius: var(--radius-md);
  background: rgb(var(--brand-500));
  color: #fff;
  font: inherit;
  font-size: .875rem;
  font-weight: 600;
}
.mobile-team-primary-action:disabled {
  opacity: .5;
  cursor: not-allowed;
}
/* 摘要项由调用方经插槽传入 ⇒ 只能在这里约束 */
.mobile-team-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.mobile-team-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.mobile-team-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
