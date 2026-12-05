<script setup lang="ts">
import { computed, h, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import UserFormDialog from '@/components/business/UserFormDialog.vue'
import ResetPasswordDialog from '@/components/business/ResetPasswordDialog.vue'
import HostAccessDialog from '@/components/business/HostAccessDialog.vue'
import UserSessionsDialog from '@/components/business/UserSessionsDialog.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useRouter } from 'vue-router'
import { deleteUser, listUsers, setUserEnabled } from '@/api/user'
import { ApiRequestError } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { roleLabelKey } from '@/utils/roles'
import { formatDateTime } from '@/utils/datetime'
import type { AdminUserSummary } from '@/types/api'

/**
 * 用户管理页（0.0.13，admin 专用）。
 *
 * ## 三处刻意的产品决定
 * 1. **自己那一行的删除按钮直接禁用**：后端有「不能删除当前登录账号」的护栏，
 *    但让用户点下去才报错是糟糕的交互——那个按钮对他永远是错的。
 * 2. **重置密码要明确说「会把对方踢下线」**：改密会撤销该用户全部刷新令牌。
 *    不说清楚，管理员会以为重置没生效，而对方会以为系统坏了。
 * 3. **角色按名字展示，不做白名单**：后端支持自定义角色（`roles` 是表不是枚举），
 *    前端拿内置名单当白名单会把「支持自定义角色」当场废掉。
 *    内置角色走 i18n，自定义角色原样显示——与「角色分配」对话框里的下拉一致。
 * 4. **角色是数组**：0.1.0 起用户与角色多对多，列表里必须把多个角色都列出来，
 *    只显示第一个会让「他为什么能点那个」在界面上找不到依据。
 */
const { t } = useI18n()
const auth = useAuthStore()

/**
 * 手机布局。
 *
 * 手机端走**卡片列表**：桌面表格的操作列要横向滚动才看得见，
 * 而行内纯图标按钮在手机上既不可发现也不够 44px。
 */
const isMobile = useMobileLayout()
const router = useRouter()

const users = ref<AdminUserSummary[]>([])
const total = ref(0)
const pageIndex = ref(0)
const pageSize = ref(20)
const loading = ref(false)
const error = ref<string | null>(null)
/** 失败时的错误码：用于区分「没权限」与「一般失败」两种手机反馈态。 */
const errorCode = ref<number | null>(null)
const busyIds = ref<Set<string>>(new Set())
const createDialogVisible = ref(false)
const resetDialogVisible = ref(false)
/** 待重置密码的目标用户 */
const resetTarget = ref<AdminUserSummary | null>(null)
/** 待分配角色的目标用户 */
const accessTarget = ref<AdminUserSummary | null>(null)
const accessDialogVisible = ref(false)
/** 待查看会话的目标用户 */
const sessionsTarget = ref<AdminUserSummary | null>(null)
const sessionsDialogVisible = ref(false)
/** 手机端删除确认：待删除的目标（`null` = 没有待确认的删除）。 */
const removeTarget = ref<AdminUserSummary | null>(null)
const removeVisible = ref(false)
const removeBusy = ref(false)

const pageCount = computed(() => Math.max(1, Math.ceil(total.value / pageSize.value)))
const isEmpty = computed(() => !loading.value && error.value === null && users.value.length === 0)

async function load(): Promise<void> {
  loading.value = true
  try {
    const result = await listUsers({ pageIndex: pageIndex.value, pageSize: pageSize.value })

    users.value = result.items
    total.value = result.total
    // ⚠️ 以服务端回显的页码 / 页数为准（pageSize 会被夹紧到 100）
    pageIndex.value = result.pageIndex
    pageSize.value = result.pageSize
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

/**
 * 角色展示名：内置角色走 i18n，自定义角色直接显示原值。
 *
 * 这里拿到的只是**角色名**（`AdminUserSummary.roles` 是字符串数组），
 * 没有可读名称——那属于角色自身的属性，要到「角色与权限」页才看得到。
 */
function roleLabel(role: string): string {
  const key = roleLabelKey(role)

  // 自定义角色直接显示原值——它没有对应文案，硬凑一个只会更难懂
  return key ? t(key) : role
}

/** 是否是当前登录用户自己（按用户名比对：会话里带的是用户名与角色，不带主键）。 */
function isSelf(user: AdminUserSummary): boolean {
  return auth.user?.username === user.username
}

function markBusy(id: string, busy: boolean): void {
  const next = new Set(busyIds.value)
  if (busy) next.add(id)
  else next.delete(id)
  busyIds.value = next
}

/**
 * 删除一个用户。
 *
 * ⚠️ 桌面与手机走**两条不同的确认路径**：
 * - 桌面：`ElMessageBox.confirm`（弹窗里能完整放三段提示）；
 * - 手机：`MobileDangerConfirm`（全屏单栏 + 输入用户名才让提交）。
 *
 * 手机上不用 `ElMessageBox` 的原因是它只有一个小弹窗：
 * 软键盘弹起后，「删的是谁」与「会发生什么」几乎读不到，
 * 而删除用户会**撤销对方的全部会话**——这一步值得让用户多看一眼。
 */
async function onDelete(user: AdminUserSummary): Promise<void> {
  if (isMobile.value) {
    removeTarget.value = user
    removeVisible.value = true
    return
  }

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('user.confirm.delete.message', { name: user.username })),
        h('span', { class: 'text-status-warn text-xs' }, t('user.confirm.delete.sessions')),
        h('span', { class: 'text-content-muted text-xs' }, t('user.confirm.delete.soft'))
      ]),
      t('user.confirm.delete.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    // 用户取消：不是错误
    return
  }

  await performDelete(user)
}

/** 真正执行删除（两条确认路径共用）。 */
async function performDelete(user: AdminUserSummary): Promise<void> {
  markBusy(user.id, true)
  removeBusy.value = true
  try {
    await deleteUser(user.id)
    ElMessage({ type: 'success', message: t('user.delete.done', { name: user.username }) })
    removeVisible.value = false
  } finally {
    await load()
    markBusy(user.id, false)
    removeBusy.value = false
  }
}

/** 手机端危险确认通过。 */
async function confirmRemove(): Promise<void> {
  const target = removeTarget.value
  if (!target) return

  await performDelete(target)
}

function openReset(user: AdminUserSummary): void {
  resetTarget.value = user
  resetDialogVisible.value = true
}

function openSessions(user: AdminUserSummary): void {
  sessionsTarget.value = user
  sessionsDialogVisible.value = true
}

/**
 * 启用 / 停用账号（0.13.0）。
 *
 * 停用前必须二次确认：它会**立即**把对方全部会话踢下线，
 * 一次误点就会让正在干活的人突然掉线。启用则无需确认（它是恢复动作）。
 */
async function toggleEnabled(user: AdminUserSummary): Promise<void> {
  const enabling = user.isDisabled

  if (!enabling) {
    try {
      await ElMessageBox.confirm(
        t('user.action.disableHint'),
        t('user.action.disable'),
        { confirmButtonText: t('user.action.disable'), cancelButtonText: t('common.cancel'), type: 'warning' }
      )
    } catch {
      return
    }
  }

  markBusy(user.id, true)
  try {
    await setUserEnabled(user.id, enabling)
    ElMessage.success(t('common.saved'))
  } finally {
    await load()
    markBusy(user.id, false)
  }
}

/**
 * 打开角色分配。
 *
 * 按钮对管理员**不禁用**：角色分配对任何人都是「给他一组带作用域的角色」，
 * 管理员也不例外（他自己那条分配也能在这里看到）。禁用了就变成
 * 「界面不给入口」，而实际能改的东西反而没人知道。
 */
function openAccess(user: AdminUserSummary): void {
  accessTarget.value = user
  accessDialogVisible.value = true
}

async function onCreate(): Promise<void> {
  createDialogVisible.value = false
  pageIndex.value = 0
  await load()
}

async function goToPage(next: number): Promise<void> {
  if (next < 0 || next >= pageCount.value) return

  pageIndex.value = next
  await load()
}

/**
 * 分配改动后刷新列表。
 *
 * 刷的是**用户列表**：角色分配会改变这份列表里的角色列，
 * 而不刷新就会出现「分配完了但列表显示还是旧角色」。
 */
async function emitSaved(): Promise<void> {
  await load()
}

/**
 * 手机端的反馈态。
 *
 * | 情况 | 状态 | 为什么这么分 |
 * |------|------|-------------|
 * | 加载中 | `loading` | 只出骨架，不出文案 |
 * | 没权限（1500 / 1501） | `forbidden` | 说清是权限问题，而不是一句「加载失败」 |
 * | 其它失败 | `error` | 显示服务端给的原因 |
 * | 一个用户都没有 | `empty` | 给「新建用户」的出口 |
 *
 * ⚠️ 用户列表**没有服务端搜索**，因此不会出现「筛选无结果」：
 * 手机端也不做前端过滤（只能筛到当前页，命中数会变成假数字）。
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    if (errorCode.value === 1500 || errorCode.value === 1501) return 'forbidden'
    return 'error'
  }
  if (users.value.length === 0) return 'empty'
  return null
})

/**
 * 反馈态的下一步。
 *
 * - **空清单** → 「新建用户」（不是「清除筛选」——后者会把用户引到一条走不通的路上）；
 * - **没权限** → 「返回总览」（权限不足时待在这一页没有出路）；
 * - 失败由 `MobileResourceList` 自己给「重试」。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty') {
    return {
      label: t('user.action.create'),
      icon: 'i-carbon-add',
      run: () => {
        createDialogVisible.value = true
      }
    }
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
 * 手机上页头只留这一个入口：搜索框会把页头塞满，
 * 而真正要读的东西（命中数）反而被挤掉。
 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  {
    label: t('user.action.create'),
    icon: 'i-carbon-add',
    run: () => {
      createDialogVisible.value = true
    }
  },
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: load }
])

/**
 * 行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * 每一项都**带文字**：手机上的纯图标要靠猜，
 * 而「停用」与「删除」的差别正是最不该靠猜的地方。
 */
function mobileRowActions(user: AdminUserSummary): MobileResourceAction[] {
  return [
    {
      label: t('user.action.roles'),
      icon: 'i-carbon-user-role',
      run: () => openAccess(user)
    },
    {
      label: t('user.action.sessions'),
      icon: 'i-carbon-screen',
      run: () => openSessions(user)
    },
    {
      label: user.isDisabled ? t('user.action.enable') : t('user.action.disable'),
      icon: user.isDisabled ? 'i-carbon-toggle-on' : 'i-carbon-toggle-off',
      // 自己那一行不能停用：停用等于把自己踢下线
      disabled: isSelf(user) && !user.isDisabled,
      run: () => toggleEnabled(user)
    },
    {
      label: t('user.action.resetPassword'),
      icon: 'i-carbon-password',
      run: () => openReset(user)
    },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      // 自己那一行删不掉：后端有同样的护栏，界面上直接挡住比报错好
      disabled: isSelf(user),
      run: () => onDelete(user)
    }
  ]
}

watch(() => auth.user?.username, load, { immediate: true })
</script>

<template>
  <div>
    <!--
      ⚠️ 桌面页头在手机分支**不挂载**：手机形态的标题与页头 `⋯`
      由 `MobileResourceList` 自己渲染（标题 + 命中数 + `⋯`），
      两个标题同时出现会让用户以为页面上有两份东西。
    -->
    <PageHeader
      v-if="!isMobile"
      icon="i-carbon-user-multiple"
      :title="t('nav.users')"
      :subtitle="t('page.users.subtitle')"
      narrow
    >
      <template #actions>
        <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
        <el-button type="primary" @click="createDialogVisible = true">
          {{ t('user.action.create') }}
        </el-button>
      </template>
    </PageHeader>

    <!--
      手机形态：**卡片列表**。
      ⚠️ 与桌面表格**互斥挂载**（`v-if` / `v-else`）——
      桌面表格的操作列在手机上要横向滚动才看得见。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('nav.users')"
      :total-label="t('user.total', { total })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :empty="isEmpty ? t('user.empty') : undefined"
      :page-index="pageIndex"
      :page-count="pageCount"
      @change-page="goToPage"
      @retry="load"
    >
      <MobileResourceCard
        v-for="row in users"
        :key="row.id"
        :title="row.username"
        :actions="mobileRowActions(row)"
        passive
      >
        <!--
          标题行右侧：账号状态 + 「当前账号」。
          ⚠️ 状态放**标题行**而不是摘要行——摘要行是「事实位」，
          状态是「这条记录现在怎么样」，两者混在一起会把摘要读成三样。
        -->
        <template #badge>
          <el-tag v-if="isSelf(row)" size="small" type="info">
            {{ t('user.badge.self') }}
          </el-tag>
          <el-tag v-if="row.isDisabled" size="small" type="danger">
            {{ t('user.status.disabled') }}
          </el-tag>
          <el-tag v-else-if="row.mustChangePassword" size="small" type="warning">
            {{ t('user.status.mustChange') }}
          </el-tag>
          <el-tag v-else size="small" type="success">
            {{ t('user.status.enabled') }}
          </el-tag>
        </template>

        <!--
          摘要：**角色**（多个角色都列出来）与**创建时间**。
          ⚠️ 只显示第一个角色会让「他为什么能点那个」在界面上找不到依据。
        -->
        <el-tag
          v-for="role in row.roles"
          :key="role"
          size="small"
          type="info"
          :title="role"
        >
          {{ roleLabel(role) }}
        </el-tag>
        <!-- 空数组是**正常状态**（新建用户到被分配角色之间），不是缺数据 -->
        <span v-if="row.roles.length === 0" class="text-xs text-content-muted">
          {{ t('user.role.none') }}
        </span>
        <span class="text-xs text-content-muted">
          {{ t('user.col.created') }} · {{ formatDateTime(row.creationTime) }}
        </span>
      </MobileResourceCard>
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <span class="text-xs text-content-muted">{{ loading && total === 0 ? t('common.loading') : t('user.total', { total }) }}</span>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <el-table
        v-else
        v-loading="loading"
        :data="users"
        :row-key="(row: AdminUserSummary) => row.id"
        empty-text=""
      >
        <el-table-column :label="t('user.col.username')" min-width="240">
          <template #default="{ row }">
            <div class="flex items-center gap-2">
              <span class="font-medium text-content-strong">{{ row.username }}</span>
              <span v-if="isSelf(row)" class="text-xs text-brand-500">
                {{ t('user.badge.self') }}
              </span>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="t('user.col.roles')" width="200">
          <template #default="{ row }">
            <div v-if="row.roles.length > 0" class="flex flex-wrap items-center gap-1">
              <el-tag
                v-for="role in row.roles"
                :key="role"
                size="small"
                type="info"
                :title="role"
              >
                {{ roleLabel(role) }}
              </el-tag>
            </div>
            <!-- 空数组是**正常状态**（新建用户到被分配角色之间），不是缺数据 -->
            <span v-else class="text-xs text-content-muted">{{ t('user.role.none') }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('user.col.status')" width="130">
          <template #default="{ row }">
            <el-tag
              v-if="row.isDisabled"
              size="small"
              type="danger"
            >
              {{ t('user.status.disabled') }}
            </el-tag>
            <el-tag
              v-else-if="row.mustChangePassword"
              size="small"
              type="warning"
            >
              {{ t('user.status.mustChange') }}
            </el-tag>
            <el-tag v-else size="small" type="success">
              {{ t('user.status.enabled') }}
            </el-tag>
          </template>
        </el-table-column>

        <el-table-column :label="t('user.col.created')" width="180">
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
                icon="i-carbon-user-role"
                :label="t('user.action.roles')"
                :hint="t('user.action.rolesHint')"
                appearance="outlined"
                @click="openAccess(row)"
              />
              <IconActionButton
                icon="i-carbon-screen"
                :label="t('user.action.sessions')"
                :hint="t('user.action.sessionsHint')"
                appearance="outlined"
                @click="openSessions(row)"
              />
              <IconActionButton
                :icon="row.isDisabled ? 'i-carbon-toggle-on' : 'i-carbon-toggle-off'"
                :label="row.isDisabled ? t('user.action.enable') : t('user.action.disable')"
                :hint="row.isDisabled ? t('user.action.enableHint') : t('user.action.disableHint')"
                :disabled="isSelf(row) && !row.isDisabled"
                :loading="busyIds.has(row.id)"
                appearance="outlined"
                @click="toggleEnabled(row)"
              />
              <IconActionButton
                icon="i-carbon-password"
                :label="t('user.action.resetPassword')"
                appearance="outlined"
                @click="openReset(row)"
              />
              <!-- 自己那一行禁用删除：后端有同样的护栏，让按钮命中一次错误不如直接挡住。
                   hint 把「为什么点不了」说清楚，否则只剩一个没有解释的灰色图标。 -->
              <IconActionButton
                icon="i-carbon-trash-can"
                :label="t('common.delete')"
                :hint="t('user.delete.selfHint')"
                tone="danger"
                :disabled="isSelf(row)"
                :loading="busyIds.has(row.id)"
                appearance="outlined"
                @click="onDelete(row)"
              />
            </div>
          </template>
        </el-table-column>
      </el-table>

      <EmptyState v-if="isEmpty" icon="i-carbon-user-multiple" :description="t('user.empty')">
        <el-button type="primary" @click="createDialogVisible = true">
          {{ t('user.action.create') }}
        </el-button>
      </EmptyState>

      <div v-if="!error && pageCount > 1" class="flex items-center justify-end gap-2 px-4 py-3">
        <el-button size="small" :disabled="pageIndex === 0" @click="goToPage(pageIndex - 1)">
          {{ t('common.prev') }}
        </el-button>
        <span class="text-xs text-content-muted">{{ pageIndex + 1 }} / {{ pageCount }}</span>
        <el-button
          size="small"
          :disabled="pageIndex + 1 >= pageCount"
          @click="goToPage(pageIndex + 1)"
        >
          {{ t('common.next') }}
        </el-button>
      </div>
    </SectionCard>

    <p class="mt-3 text-xs text-content-faint">{{ t('user.footnote') }}</p>

    <UserFormDialog v-model="createDialogVisible" @created="onCreate" />
    <ResetPasswordDialog v-model="resetDialogVisible" :user="resetTarget" @updated="load" />
    <HostAccessDialog v-model="accessDialogVisible" :user="accessTarget" @saved="emitSaved" />
    <UserSessionsDialog v-model="sessionsDialogVisible" :user="sessionsTarget" @changed="load" />

    <!--
      手机端的删除确认：输入**用户名**才让提交。
      ⚠️ 主机名这一栏写「全局作用域」：删用户不是某台机器上的操作，
      它影响这个账号在**所有**主机上的访问。
    -->
    <MobileDangerConfirm
      v-model="removeVisible"
      mode="name"
      :host="t('permission.scope.global')"
      :action="t('common.delete')"
      :object-name="removeTarget?.username ?? ''"
      :submitting="removeBusy"
      @confirm="confirmRemove"
    >
      <p class="text-xs text-status-warn">{{ t('user.confirm.delete.sessions') }}</p>
      <p class="text-xs text-content-muted">{{ t('user.confirm.delete.soft') }}</p>
    </MobileDangerConfirm>
  </div>
</template>
