<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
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
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import {
  createRole,
  listPermissionDefinitions,
  listRoles,
  removeRole,
  setDefaultRole,
  setRolePermissions,
  updateRole
} from '@/api/role'
import { ApiRequestError } from '@/api'
import { domainLabelKey, permissionLabelKey, roleText, scopeLabelKey } from '@/utils/roles'
import type { PermissionDefinition, PermissionScope, RoleSummary } from '@/types/api'

/**
 * 角色与权限管理页（0.1.0，需 `role.read` / `role.write`）。
 *
 * ## 权限矩阵的列来自**后端目录**，不是前端写死的一份
 * 页面进入时拉一次 `/admin/roles/permissions`，遍历它渲染每一行。
 * 在前端留一份副本的话，后端新增一个权限时界面会**静默地少一行**——
 * 没有任何异常，只是某个能力永远勾不上。这是这一页唯一不能妥协的地方。
 *
 * ## 内置角色为什么只读
 * 它们的权限集随迁移固定（`Role.SetPermissions` 对内置角色抛异常，接口返回 `1513`）。
 * 因此矩阵里内置角色那一列整列禁用，并给出说明——
 * 让管理员点了才报错，比直接告诉他「这一列本来就不能改」糟得多。
 *
 * ## 为什么「设为默认」是单向按钮
 * 后端 `set-default` 的请求体只有一个角色定位字段，**没有 `isDefault`**：
 * 「取消默认」的方式是把别的角色设为默认。因此界面上不提供「取消默认」按钮——
 * 它没有对应的请求，做出来只会变成一个点了没反应的开关。
 */
const { t } = useI18n()

/**
 * 手机布局。
 *
 * 手机端走**卡片列表**：桌面表格的操作列要横向滚动才看得见，
 * 而行内纯图标按钮在手机上既不可发现也不够 44px。
 *
 * ⚠️ **权限矩阵不跟着改单列**：设计稿要求它保留局部二维滚动
 * （权限 × 角色 本来就是二维关系，改成单列会丢掉「哪个角色有哪些权限」
 * 这个一眼可读的事实）。矩阵在自己的 `overflow-x-auto` 容器里滚，
 * 页面级横向溢出仍然是 0。
 */
const isMobile = useMobileLayout()
const router = useRouter()

const roles = ref<RoleSummary[]>([])
const permissions = ref<PermissionDefinition[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
/** 失败时的错误码：用于区分「没权限」与「一般失败」两种手机反馈态。 */
const errorCode = ref<number | null>(null)
/** 正在保存权限的角色主键；用于只锁住那一列。 */
const savingRoleId = ref<string | null>(null)

const createVisible = ref(false)
const editVisible = ref(false)
const formName = ref('')
const formDisplayName = ref('')
const formDescription = ref('')
const formPermissions = ref<string[]>([])
const formSubmitting = ref(false)
const formError = ref<string | null>(null)
/** 编辑目标；非 null 即「编辑」模式（角色标识不可改）。 */
const editTarget = ref<RoleSummary | null>(null)

// ===== 手机端删除确认 =====
/** 待删除的角色（`null` = 没有待确认的删除）。 */
const removeTarget = ref<RoleSummary | null>(null)
const removeVisible = ref(false)
const removeBusy = ref(false)

/**
 * 新建与编辑两个对话框的**共同可见性**。
 *
 * ⚠️ 它们共用一个 `useMobileFormDialog` 实例：
 * 两个实例会各自注册一次路由离开守卫，脏表单会被问两遍「放弃修改？」。
 * 用一个可写 computed 把两个对话框的可见性合并成一个值，
 * 守卫、草稿保护、全屏样式都只有一份。
 */
const roleFormVisible = computed({
  get: () => createVisible.value || editVisible.value,
  set: (open: boolean) => {
    createVisible.value = open
    editVisible.value = open
  }
})

/**
 * 手机上的**全屏单栏**表单壳（新建 / 编辑角色共用）。
 *
 * ⚠️ 内容区自己滚，取消 / 保存固定在底部；改过没提交就离开会问「放弃修改？」。
 */
const roleFormMobile = useMobileFormDialog(roleFormVisible, formSubmitting)
const {
  mobile: roleFormIsMobile,
  dirty: roleFormDirty,
  style: roleFormStyle,
  close: closeRoleForm,
  beforeClose: beforeRoleFormClose
} = roleFormMobile

/**
 * 表单**打开那一刻**的内容（草稿基线）。
 *
 * ⚠️ 草稿判定必须与基线**比对**：打开对话框时表单会被重置成新的一份，
 * 那次重置若被算成改动，用户一点「取消」就会被问「放弃修改？」。
 */
const roleFormBaseline = ref('')

function resetRoleFormBaseline(): void {
  roleFormBaseline.value = JSON.stringify({
    name: formName.value,
    displayName: formDisplayName.value,
    description: formDescription.value,
    permissions: formPermissions.value
  })
}

watch(
  [formName, formDisplayName, formDescription, formPermissions],
  () => {
    if (!roleFormVisible.value) return
    roleFormDirty.value =
      JSON.stringify({
        name: formName.value,
        displayName: formDisplayName.value,
        description: formDescription.value,
        permissions: formPermissions.value
      }) !== roleFormBaseline.value
  },
  { deep: true }
)

const isEmpty = computed(() => !loading.value && error.value === null && roles.value.length === 0)

/** 权限矩阵的分组：按作用域 → 资源域，**保持后端目录的顺序**。 */
const groups = computed(() => {
  const result: { scope: PermissionScope; domain: string; items: PermissionDefinition[] }[] = []

  for (const permission of permissions.value) {
    const last = result.at(-1)

    if (last !== undefined && last.scope === permission.scope && last.domain === permission.domain) {
      last.items.push(permission)
      continue
    }

    result.push({ scope: permission.scope, domain: permission.domain, items: [permission] })
  }

  return result
})

const hasCustomRole = computed(() => roles.value.some((role) => !role.isBuiltIn))

onMounted(() => {
  void load()
})

async function load(): Promise<void> {
  loading.value = true

  try {
    const [roleList, permissionList] = await Promise.all([
      listRoles(),
      listPermissionDefinitions()
    ])

    roles.value = roleList
    permissions.value = permissionList
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

function roleName(role: RoleSummary): string {
  return roleText(role, t)
}

function domainText(domain: string): string {
  const key = domainLabelKey(domain)

  return key === null ? domain : t(key)
}

function scopeText(scope: string): string {
  const key = scopeLabelKey(scope)

  return key === null ? scope : t(key)
}

/**
 * 权限的展示文案。
 *
 * 走 `utils/roles.ts` 的**显式映射表**而不是拼 key：权限名本身含点
 * （`host.read`），拼出来的 `permission.host.read` 一旦没登记，
 * vue-i18n 只告警不报错，界面上直接显示 key 路径本身。
 * 未登记的权限回退显示标识——可读、可搜，且不会被误认为界面出了问题。
 */
function permissionText(permission: PermissionDefinition): string {
  const key = permissionLabelKey(permission.name)

  return key === null ? permission.name : t(key)
}

/** 该角色是否具备某权限。 */
function hasPermission(role: RoleSummary, permission: string): boolean {
  return role.permissions.includes(permission)
}

/**
 * 勾选即**覆盖式**保存该角色的权限集。
 *
 * 不做「先攒改动再点保存」：后端 `set-permissions` 本来就是覆盖语义
 * （「这个角色勾成什么样」一次写入就够），攒改动多出的本地状态
 * 只会带来「界面显示 A、库里有 B」这种最难查的不一致。
 * 代价是每个角色需要它自己的保存中状态，否则一次点击会把整页锁住。
 */
async function togglePermission(
  role: RoleSummary,
  permission: string,
  on: boolean
): Promise<void> {
  if (role.isBuiltIn || savingRoleId.value !== null) return

  const next = on
    ? [...role.permissions, permission]
    : role.permissions.filter((item) => item !== permission)

  savingRoleId.value = role.id

  try {
    await setRolePermissions({ roleId: role.id, permissions: next })
    await load()
    ElMessage({ type: 'success', message: t('roles.matrix.saved', { name: roleName(role) }) })
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
  } finally {
    savingRoleId.value = null
  }
}

function openCreate(): void {
  editTarget.value = null
  formName.value = ''
  formDisplayName.value = ''
  formDescription.value = ''
  formPermissions.value = []
  formError.value = null
  resetRoleFormBaseline()
  createVisible.value = true
}

function openEdit(role: RoleSummary): void {
  editTarget.value = role
  formName.value = role.name
  formDisplayName.value = role.displayName ?? ''
  formDescription.value = role.description ?? ''
  formError.value = null
  resetRoleFormBaseline()
  editVisible.value = true
}

/** 新建 / 编辑提交。两者共用一处错误显示与一个提交中状态。 */
async function submitForm(): Promise<void> {
  if (formSubmitting.value) return

  formSubmitting.value = true
  formError.value = null

  try {
    if (editTarget.value === null) {
      const created = await createRole({
        name: formName.value.trim(),
        displayName: formDisplayName.value.trim(),
        description: formDescription.value.trim(),
        permissions: formPermissions.value
      })

      createVisible.value = false
      ElMessage({ type: 'success', message: t('roles.create.done', { name: roleName(created) }) })
    } else {
      const updated = await updateRole({
        roleId: editTarget.value.id,
        displayName: formDisplayName.value.trim(),
        description: formDescription.value.trim()
      })

      editVisible.value = false
      ElMessage({ type: 'success', message: t('roles.edit.done', { name: roleName(updated) }) })
    }

    await load()
  } catch (e) {
    formError.value = e instanceof ApiRequestError ? e.message : String(e)
  } finally {
    formSubmitting.value = false
  }
}

async function onSetDefault(role: RoleSummary): Promise<void> {
  try {
    await setDefaultRole({ roleId: role.id })
    await load()
    ElMessage({ type: 'success', message: t('roles.setDefault.done', { name: roleName(role) }) })
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
  }
}

/**
 * 删除角色。
 *
 * 界面对「仍有分配」的角色**不预先禁用删除按钮**，而是在确认框里把后果说清楚：
 * 还有谁在用是后端才知道的事（`assignmentCount` 是服务端聚合的），
 * 而这里显示的数字可能已经过期。让用户点一次并收到 `1512` 的明确解释，
 * 比一个点不动的灰按钮更容易理解。
 */
/**
 * 删除一个角色。
 *
 * ⚠️ 桌面与手机走**两条不同的确认路径**：
 * - 桌面：`ElMessageBox.confirm`；
 * - 手机：`MobileDangerConfirm`（全屏单栏 + 输入角色标识才让提交）。
 *
 * 角色标识是**稳定的引用**（可读名称可能被改），因此确认框要求输入标识。
 */
async function onDelete(role: RoleSummary): Promise<void> {
  if (isMobile.value) {
    removeTarget.value = role
    removeVisible.value = true
    return
  }

  try {
    await ElMessageBox.confirm(
      role.assignmentCount > 0
        ? t('roles.delete.confirm.inUse', { name: roleName(role), count: role.assignmentCount })
        : t('roles.delete.confirm.message', { name: roleName(role) }),
      t('roles.delete.confirm.title'),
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

  await performDelete(role)
}

/** 真正执行删除（两条确认路径共用）。 */
async function performDelete(role: RoleSummary): Promise<void> {
  try {
    await removeRole({ roleId: role.id })
    removeVisible.value = false
    await load()
    ElMessage({ type: 'success', message: t('roles.delete.done', { name: roleName(role) }) })
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
  }
}

/**
 * 删除确认里那句话（跟桌面确认框同一口径）。
 *
 * ⚠️ 「仍有 N 条有效分配」时后端会拒绝删除（1512），
 * 这句话必须出现在确认**之前**，而不是等用户提交后才报。
 */
const removeConfirmText = computed(() => {
  const role = removeTarget.value
  if (!role) return ''

  return role.assignmentCount > 0
    ? t('roles.delete.confirm.inUse', { name: roleName(role), count: role.assignmentCount })
    : t('roles.delete.confirm.message', { name: roleName(role) })
})

/** 手机端危险确认通过。 */
async function confirmRemove(): Promise<void> {
  const target = removeTarget.value
  if (!target) return

  await performDelete(target)
}
/**
 * 手机端的反馈态。
 *
 * | 情况 | 状态 | 为什么这么分 |
 * |------|------|-------------|
 * | 加载中 | `loading` | 只出骨架，不出文案 |
 * | 没权限（1500 / 1501 / 1502） | `forbidden` | 说清是权限问题，而不是一句「加载失败」 |
 * | 其它失败 | `error` | 显示服务端给的原因 |
 * | 一个角色都没有 | `empty` | 给「新建角色」的出口 |
 *
 * ⚠️ 角色列表是**一次拉全量**（没有服务端搜索 / 分页），
 * 因此手机上不会出现「筛选无结果」：前端过滤在分页列表里只会筛到当前页。
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    if (errorCode.value === 1500 || errorCode.value === 1501 || errorCode.value === 1502) {
      return 'forbidden'
    }
    return 'error'
  }
  if (roles.value.length === 0) return 'empty'
  return null
})

/**
 * 反馈态的下一步。
 *
 * - **空清单** → 「新建角色」；
 * - **没权限** → 「返回总览」（权限不足时待在这一页没有出路）；
 * - 失败由 `MobileResourceList` 自己给「重试」。
 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty') {
    return { label: t('roles.action.create'), icon: 'i-carbon-add', run: openCreate }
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

/** 页面级动作（进页头的 `⋯`）。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  { label: t('roles.action.create'), icon: 'i-carbon-add', run: openCreate },
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: load }
])

/**
 * 行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * 每一项都**带文字**：手机上的纯图标要靠猜。
 */
function mobileRowActions(role: RoleSummary): MobileResourceAction[] {
  return [
    {
      label: t('roles.action.setDefault'),
      icon: 'i-carbon-star',
      disabled: role.isDefault,
      run: () => onSetDefault(role)
    },
    {
      label: t('common.edit'),
      icon: 'i-carbon-edit',
      run: () => openEdit(role)
    },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      // 内置角色随系统发布，删不掉（与桌面表格同一条规则）
      disabled: role.isBuiltIn,
      run: () => onDelete(role)
    }
  ]
}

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
      icon="i-carbon-user-role"
      :title="t('nav.roles')"
      :subtitle="t('page.roles.subtitle')"
      narrow
    >
      <template #actions>
        <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
        <el-button type="primary" @click="openCreate">{{ t('roles.action.create') }}</el-button>
      </template>
    </PageHeader>

    <!--
      手机形态：**卡片列表**。
      ⚠️ 与桌面表格**互斥挂载**（`v-if` / `v-else`）。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('nav.roles')"
      :total-label="t('roles.total', { total: roles.length })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :empty="isEmpty ? t('roles.empty') : undefined"
      @retry="load"
    >
      <MobileResourceCard
        v-for="row in roles"
        :key="row.id"
        :title="roleName(row)"
        :actions="mobileRowActions(row)"
        passive
      >
        <!--
          标题行右侧：**内置**与**默认**两个徽标。
          ⚠️ 内置角色删不掉、默认角色已被选用——
          这两条信息必须先于用户去点删除就出现。
        -->
        <template #badge>
          <el-tag v-if="row.isBuiltIn" size="small" type="info">
            {{ t('roles.badge.builtIn') }}
          </el-tag>
          <el-tag v-if="row.isDefault" size="small" type="success">
            {{ t('roles.badge.default') }}
          </el-tag>
        </template>

        <span class="mobile-role-field">
          <span class="mobile-role-key">{{ t('roles.col.permissions') }}</span>
          <span class="mobile-role-value">{{ row.permissions.length }}</span>
        </span>
        <span class="mobile-role-field">
          <span class="mobile-role-key">{{ t('roles.col.assignments') }}</span>
          <span class="mobile-role-value">{{ row.assignmentCount }}</span>
        </span>
        <span v-if="row.description" class="text-xs text-content-muted app-truncate">
          {{ row.description }}
        </span>
      </MobileResourceCard>
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <span class="text-xs text-content-muted">{{ loading && roles.length === 0 ? t('common.loading') : t('roles.total', { total: roles.length }) }}</span>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <el-table
        v-else
        v-loading="loading"
        :data="roles"
        :row-key="(row: RoleSummary) => row.id"
        empty-text=""
      >
        <el-table-column :label="t('roles.col.name')" min-width="220">
          <template #default="{ row }">
            <div class="flex items-center gap-2">
              <span class="font-medium text-content-strong">{{ roleName(row) }}</span>
              <el-tag v-if="row.isBuiltIn" size="small" type="info">
                {{ t('roles.badge.builtIn') }}
              </el-tag>
              <el-tag v-if="row.isDefault" size="small" type="success">
                {{ t('roles.badge.default') }}
              </el-tag>
            </div>
            <div class="font-mono text-xs text-content-faint">{{ row.name }}</div>
          </template>
        </el-table-column>

        <el-table-column :label="t('roles.col.description')" min-width="240">
          <template #default="{ row }">
            <span class="text-xs text-content-muted">{{ row.description ?? '—' }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('roles.col.permissions')" width="110" align="right">
          <template #default="{ row }">
            <span class="text-sm">{{ row.permissions.length }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('roles.col.assignments')" width="110" align="right">
          <template #default="{ row }">
            <span class="text-sm">{{ row.assignmentCount }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('container.col.actions')" width="124">
          <template #default="{ row }">
            <!--
              ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：
              方形描边按钮（28px 见方）。
              列宽 124px：三个 28px 按钮 + 两个 4px 间隙 = 92px，
              再加 EP `.cell` 的左右各 12px 内边距 → 124px 刚好。
            -->
            <div class="flex items-center gap-1">
              <IconActionButton
                icon="i-carbon-star"
                :label="t('roles.action.setDefault')"
                :hint="t('roles.action.setDefaultHint')"
                :disabled="row.isDefault"
                appearance="outlined"
                @click="onSetDefault(row)"
              />
              <IconActionButton
                icon="i-carbon-edit"
                :label="t('common.edit')"
                appearance="outlined"
                @click="openEdit(row)"
              />
              <IconActionButton
                icon="i-carbon-trash-can"
                :label="t('common.delete')"
                :hint="t('roles.delete.hint')"
                tone="danger"
                :disabled="row.isBuiltIn"
                appearance="outlined"
                @click="onDelete(row)"
              />
            </div>
          </template>
        </el-table-column>
      </el-table>

      <EmptyState v-if="isEmpty" icon="i-carbon-user-role" :description="t('roles.empty')">
        <el-button type="primary" @click="openCreate">{{ t('roles.action.create') }}</el-button>
      </EmptyState>
    </SectionCard>

    <SectionCard :title="t('roles.matrix.title')" class="mt-4">
      <template #actions>
        <span class="text-xs text-content-muted">{{ t('roles.matrix.hint') }}</span>
      </template>

      <div v-if="!hasCustomRole && roles.length > 0" class="mb-3">
        <el-alert type="info" :closable="false" :title="t('roles.matrix.builtInOnly')" />
      </div>

      <!--
        ⚠️ 权限矩阵**保持二维滚动**（设计稿原文）。
        容器自带 `overflow-x-auto` ⇒ 横向滚动发生在**矩阵内部**，
        页面级横向溢出仍然是 0。
        ⚠️ 首列 `sticky left-0`：横向滚动时权限名不能被推出视野，
        否则用户不知道自己在勾哪一个权限。
      -->
      <div v-loading="loading" class="roles-matrix-scroll">
        <!--
          手机端：权限矩阵里的复选框命中区要撑满单元格（≥44×44），
          类名由 `isMobile` 决定 ⇒ 桌面分支一行不动。
        -->
        <table class="w-full text-sm" :class="{ 'roles-matrix-mobile': isMobile }">
          <thead>
            <tr class="border-b border-line-subtle text-xs text-content-muted">
              <th class="sticky left-0 bg-surface-card py-2 pr-3 text-left font-medium">
                {{ t('roles.matrix.permission') }}
              </th>
              <th
                v-for="role in roles"
                :key="role.id"
                class="min-w-24 px-2 py-2 text-center font-medium"
              >
                <div class="app-truncate">{{ roleName(role) }}</div>
                <div class="font-mono text-[10px] font-normal text-content-faint">
                  {{ role.name }}
                </div>
              </th>
            </tr>
          </thead>
          <tbody v-for="group in groups" :key="`${group.scope}.${group.domain}`">
            <tr class="bg-surface-sunken">
              <td
                class="sticky left-0 bg-surface-sunken py-1 pr-3 text-xs font-medium text-content-muted"
                :colspan="roles.length + 1"
              >
                {{ scopeText(group.scope) }} · {{ domainText(group.domain) }}
              </td>
            </tr>
            <tr
              v-for="permission in group.items"
              :key="permission.name"
              class="border-b border-line-subtle last:border-b-0"
            >
              <td class="sticky left-0 bg-surface-card py-2 pr-3">
                <div class="text-sm text-content-body">{{ permissionText(permission) }}</div>
                <div class="font-mono text-xs text-content-faint">{{ permission.name }}</div>
              </td>
              <td
                v-for="role in roles"
                :key="`${role.id}-${permission.name}`"
                class="px-2 py-2 text-center"
              >
                <el-checkbox
                  :model-value="hasPermission(role, permission.name)"
                  :disabled="role.isBuiltIn || savingRoleId !== null"
                  @update:model-value="
                    (value: unknown) => togglePermission(role, permission.name, value === true)
                  "
                />
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <p class="mt-3 text-xs text-content-faint">{{ t('roles.matrix.footnote') }}</p>
    </SectionCard>

    <!--
      新建角色。
      ⚠️ 手机上扩成**全屏单栏**（`useMobileFormDialog`）：内容区自己滚，
      取消 / 创建固定在底部；改过没提交就离开会问「放弃修改？」。
    -->
    <el-dialog
      v-model="createVisible"
      :title="t('roles.create.title')"
      width="min(560px, 92vw)"
      :fullscreen="roleFormIsMobile"
      :class="{ 'mobile-form-dialog': roleFormIsMobile }"
      :style="roleFormStyle"
      :before-close="beforeRoleFormClose"
      :close-on-click-modal="!formSubmitting"
      :close-on-press-escape="!formSubmitting"
      :footer-class="roleFormIsMobile
        ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
        : ''"
    >
      <el-form label-position="top" @submit.prevent>
        <el-form-item :label="t('roles.form.name')" required>
          <el-input
            v-model="formName"
            :placeholder="t('roles.form.namePlaceholder')"
            :disabled="formSubmitting"
          />
          <p class="mt-1 text-xs text-content-muted">{{ t('roles.form.nameHint') }}</p>
        </el-form-item>

        <el-form-item :label="t('roles.form.displayName')">
          <el-input v-model="formDisplayName" :disabled="formSubmitting" />
        </el-form-item>

        <el-form-item :label="t('roles.form.description')">
          <el-input v-model="formDescription" type="textarea" :rows="2" :disabled="formSubmitting" />
        </el-form-item>

        <el-form-item :label="t('roles.form.permissions')">
          <el-select
            v-model="formPermissions"
            multiple
            clearable
            class="w-full"
            :disabled="formSubmitting"
            :placeholder="t('roles.form.permissionsPlaceholder')"
          >
            <el-option
              v-for="permission in permissions"
              :key="permission.name"
              :label="permissionText(permission)"
              :value="permission.name"
            />
          </el-select>
          <p class="mt-1 text-xs text-content-muted">{{ t('roles.form.permissionsHint') }}</p>
        </el-form-item>

        <el-alert v-if="formError" type="error" :closable="false" :title="formError" />
      </el-form>

      <template #footer>
        <el-button
          :class="roleFormIsMobile ? 'flex-1' : ''"
          :disabled="formSubmitting"
          @click="closeRoleForm"
        >
          {{ t('common.cancel') }}
        </el-button>
        <el-button
          :class="roleFormIsMobile ? 'flex-1' : ''"
          type="primary"
          :loading="formSubmitting"
          :disabled="formName.trim().length === 0"
          @click="submitForm"
        >
          {{ t('roles.form.submit') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 编辑角色（标识不可改） -->
    <el-dialog
      v-model="editVisible"
      :title="t('roles.edit.title')"
      width="min(520px, 92vw)"
      :fullscreen="roleFormIsMobile"
      :class="{ 'mobile-form-dialog': roleFormIsMobile }"
      :style="roleFormStyle"
      :before-close="beforeRoleFormClose"
      :close-on-click-modal="!formSubmitting"
      :close-on-press-escape="!formSubmitting"
      :footer-class="roleFormIsMobile
        ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
        : ''"
    >
      <el-form label-position="top" @submit.prevent>
        <el-form-item :label="t('roles.form.name')">
          <el-input :model-value="formName" disabled />
          <p class="mt-1 text-xs text-content-muted">{{ t('roles.form.nameImmutable') }}</p>
        </el-form-item>

        <el-form-item :label="t('roles.form.displayName')">
          <el-input v-model="formDisplayName" :disabled="formSubmitting" />
        </el-form-item>

        <el-form-item :label="t('roles.form.description')">
          <el-input v-model="formDescription" type="textarea" :rows="2" :disabled="formSubmitting" />
        </el-form-item>

        <el-alert v-if="formError" type="error" :closable="false" :title="formError" />
      </el-form>

      <template #footer>
        <el-button
          :class="roleFormIsMobile ? 'flex-1' : ''"
          :disabled="formSubmitting"
          @click="closeRoleForm"
        >
          {{ t('common.cancel') }}
        </el-button>
        <el-button
          :class="roleFormIsMobile ? 'flex-1' : ''"
          type="primary"
          :loading="formSubmitting"
          @click="submitForm"
        >
          {{ t('common.save') }}
        </el-button>
      </template>
    </el-dialog>

    <!--
      手机端的删除确认：输入**角色标识**才让提交。
      ⚠️ 主机名这一栏写「全局作用域」：角色是全库定义，
      不属于某台机器。
    -->
    <MobileDangerConfirm
      v-model="removeVisible"
      mode="name"
      :host="t('permission.scope.global')"
      :action="t('common.delete')"
      :object-name="removeTarget?.name ?? ''"
      :submitting="removeBusy"
      @confirm="confirmRemove"
    >
      <p class="text-xs text-content-muted">{{ removeConfirmText }}</p>
    </MobileDangerConfirm>
  </div>
</template>

<style scoped>
/*
  手机端角色卡片的摘要项。
  ⚠️ 摘要项由调用方经插槽传入 ⇒ 只能在这里约束
  （`MobileResourceCard` 的 scoped 样式够不着）。
*/
.mobile-role-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.mobile-role-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.mobile-role-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/*
  权限矩阵的横向滚动容器。
  ⚠️ `max-width: 100%` + `overflow-x: auto`：
  矩阵比屏幕宽时**在矩阵内部**横向滚动，页面本身不产生横向溢出。
*/
.roles-matrix-scroll {
  max-width: 100%;
  overflow-x: auto;
  -webkit-overflow-scrolling: touch;
}

/*
  手机端权限矩阵的触控目标。
  ⚠️ EP 的 `.el-checkbox` 是 `height: 32px` 的 inline-flex，
  可见的小方块只有 14×14 ⇒ 命中区宽 14、高 32，两个方向都不达 44。
  这里让**整个单元格**成为命中区：label 撑满单元格宽、抬到 44 高，
  可见的 14px 小方块仍然居中显示（视觉不变）。
  ⚠️ 手机判定走 `useMobileLayout()`（与 CSS 侧 `mobile:` 变体同源），
  不在这里另写一份媒体查询。
*/
.roles-matrix-mobile :deep(.el-checkbox) {
  width: 100%;
  min-height: 44px;
  /* EP 默认 `margin-right: 30px`，撑满宽后会顶出单元格 */
  margin-right: 0;
  justify-content: center;
}
</style>
