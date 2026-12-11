<script setup lang="ts">
import { useAuthStore } from '@/stores/auth'
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessageBox } from 'element-plus'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { assignUserRole, listRoles, listUserRoleAssignments, revokeUserRole } from '@/api/role'
import type { RoleAssignmentSummary, RoleSummary } from '@/types/api'
import IconActionButton from '@/components/common/IconActionButton.vue'
const props = defineProps<{
  userId?: string
  host?: string
  containerId?: string
}>()
const { t } = useI18n()
const auth = useAuthStore()
const user = ref(props.userId ?? '')
const host = ref(props.host ?? '')
const container = ref(props.containerId ?? '')
const role = ref('')
const roles = ref<RoleSummary[]>([])
const assignments = ref<RoleAssignmentSummary[]>([])
const allAssignments = ref<RoleAssignmentSummary[]>([])
function permissionsFor(rows: RoleAssignmentSummary[]): Set<string> {
  return new Set(
    rows
      .flatMap((row) => roles.value.find((item) => item.id === row.roleId)?.permissions ?? [])
      .filter((name) => name.startsWith('container.'))
  )
}
const upperPermissions = computed(() =>
  permissionsFor(
    allAssignments.value.filter(
      (row) => !row.containerId && (row.hostId === null || row.hostName === host.value)
    )
  )
)
const effectivePermissions = computed(() => {
  const rows = assignments.value.filter(
    (row) => row.hostName === host.value && row.containerId === container.value
  )
  const admin = allAssignments.value.some(
    (row) =>
      row.hostId === null &&
      roles.value.some((role) => role.id === row.roleId && role.isBuiltIn && role.name === 'admin')
  )
  if (admin) return [...upperPermissions.value]
  if (!rows.length)
    return allAssignments.value[0]?.containerPermissionMode === 'requireAssignment'
      ? []
      : [...upperPermissions.value]
  const granted = permissionsFor(rows)
  return [...upperPermissions.value].filter((name) => granted.has(name))
})
const busy = ref(false)
const error = ref('')
/**
 * 手机布局（0.20.0 移动端适配，任务 S14）。
 *
 * ⚠️ 「撤销分配」在桌面是 28px 的图标按钮，
 * 那个尺寸在手机上既不可发现也不够 44px 触控门槛，
 * 因此手机端换成带文字的 44px 按钮（桌面分支不动）。
 */
const mobile = useMobileLayout()
watch(
  () => props.userId,
  (value) => {
    user.value = value ?? ''
    assignments.value = []
    allAssignments.value = []
  }
)
watch(() => [props.host, props.containerId] as const, ([nextHost, nextContainer]) => {
  host.value = nextHost ?? ''
  container.value = nextContainer ?? ''
  assignments.value = []
  allAssignments.value = []
})
async function load() {
  if (!user.value) return
  busy.value = true
  error.value = ''
  try {
    const [allRoles, rows] = await Promise.all([listRoles(), listUserRoleAssignments(user.value)])
    roles.value = allRoles
    allAssignments.value = rows
    assignments.value = rows.filter(
      (row) =>
        row.containerId &&
        (!props.containerId || row.containerId === props.containerId) &&
        (!props.host || row.hostName === props.host)
    )
  } catch (e) {
    error.value = String(e)
  } finally {
    busy.value = false
  }
}
async function assign() {
  if (!user.value || !host.value || !container.value || !role.value) return
  busy.value = true
  error.value = ''
  try {
    const assigned = await assignUserRole(user.value, {
      host: host.value,
      containerId: container.value,
      roleId: role.value
    })
    container.value = assigned.containerId ?? container.value
    await load()
  } catch (e) {
    error.value = String(e)
  } finally {
    busy.value = false
  }
}
async function revoke(row: RoleAssignmentSummary) {
  try {
    await ElMessageBox.confirm(
      t(
        row.containerPermissionMode === 'requireAssignment'
          ? 'containerRbac.revokeStrict'
          : 'containerRbac.revokeInherited'
      ),
      t(
        row.containerPermissionMode === 'requireAssignment'
          ? 'containerRbac.revokeStrictTitle'
          : 'containerRbac.revokeInheritedTitle'
      ),
      {
        type: 'warning'
      }
    )
  } catch {
    return
  }
  busy.value = true
  error.value = ''
  try {
    await revokeUserRole(user.value, {
      host: row.hostName,
      containerId: row.containerId,
      roleId: row.roleId
    })
    await load()
  } catch (e) {
    error.value = String(e)
  } finally {
    busy.value = false
  }
}
</script>
<template>
  <section class="mt-5 space-y-3" :aria-label="t('containerRbac.title')">
    <h3 class="font-semibold">{{ t('containerRbac.title') }}</h3>
    <p class="text-sm text-content-body">
      {{ t('containerRbac.explanation') }}
    </p>
    <dl v-if="allAssignments.length" class="text-sm space-y-2">
      <div>
        <dt class="font-medium">{{ t('containerRbac.hostUpper') }}</dt>
        <dd>{{ [...upperPermissions].join(', ') || '—' }}</dd>
      </div>
      <div>
        <dt class="font-medium">{{ t('containerRbac.effective') }}</dt>
        <dd>{{ effectivePermissions.join(', ') || '—' }}</dd>
      </div>
    </dl>
    <el-form label-position="top" @submit.prevent="assign">
      <el-form-item v-if="!props.userId" :label="t('containerRbac.user')">
        <el-input v-model="user" />
      </el-form-item>
      <el-form-item v-if="!props.host" :label="t('containerRbac.host')">
        <el-input v-model="host" />
      </el-form-item>
      <el-form-item v-if="!props.containerId" :label="t('containerRbac.container')">
        <el-input v-model="container" />
      </el-form-item>
      <!--
        ⚠️ 手机端这两个按钮是**触控目标**：EP 默认 32px < 44px 门槛。
        用 `mobile:` 变体只抬高手机端，桌面端保持 32px 不变。
      -->
      <el-button class="mobile:!min-h-11" :loading="busy" :disabled="!user" @click="load">
        {{ t('containerRbac.load') }}
      </el-button>
      <el-form-item :label="t('containerRbac.role')">
        <el-select v-model="role" class="!w-full">
          <el-option
            v-for="item in roles"
            :key="item.id"
            :value="item.id"
            :label="item.displayName || item.name"
          />
        </el-select>
      </el-form-item>
      <el-button
        type="primary"
        class="mobile:!min-h-11"
        :loading="busy"
        :disabled="!auth.hasPermission('role.write') || !user || !host || !container || !role"
        @click="assign"
      >
        {{ t('containerRbac.assign') }}
      </el-button>
    </el-form>
    <p v-if="error" role="alert">{{ error }}</p>
    <ul class="space-y-2">
      <li v-for="row in assignments" :key="row.id" class="flex items-center justify-between gap-3">
        <span class="break-all">
          {{ row.hostName }} · {{ row.containerId }} · {{ row.roleDisplayName || row.role }}
        </span>
        <!--
          ⚠️ 与「撤销分配」同类的行内动作，外观统一成方形描边
          （`appearance="outlined"`）：危险色只落在图标上（`tone="danger"`），
          框体保持中性——满屏红框会把整页变成警报器。
          ⚠️ 手机端换成带文字的 44px 按钮：28px 的图标按钮在手机上不可发现。
        -->
        <button
          v-if="mobile"
          type="button"
          class="mobile-rbac-revoke"
          :disabled="busy || !auth.hasPermission('role.write')"
          @click="revoke(row)"
        >
          {{ t('containerRbac.revoke') }}
        </button>
        <IconActionButton
          v-else
          icon="i-carbon-trash-can"
          :label="t('containerRbac.revoke')"
          tone="danger"
          appearance="outlined"
          :disabled="busy || !auth.hasPermission('role.write')"
          @click="revoke(row)"
        />
      </li>
    </ul>
  </section>
</template>

<style scoped>
/* 手机端「撤销分配」：触控目标 ≥ 44px，且带文字（图标要靠猜） */
.mobile-rbac-revoke {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 .75rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--status-down));
  font: inherit;
  font-size: .875rem;
  white-space: nowrap;
}
.mobile-rbac-revoke:disabled {
  opacity: .5;
  cursor: not-allowed;
}
</style>
