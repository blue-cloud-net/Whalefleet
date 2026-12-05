<script setup lang="ts">
import { ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import { listUserSessions, revokeAllUserSessions, revokeUserSession } from '@/api/user'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { formatDateTime } from '@/utils/datetime'
import IconActionButton from '@/components/common/IconActionButton.vue'
import type { AdminUserSummary, UserSessionSummary } from '@/types/api'

/**
 * 会话管理对话框（0.13.0）。
 *
 * ## 为什么展示「指纹」与「浏览器」
 * 管理员要回答的问题是「哪一条是可疑的那一台」。
 * 只有时间戳时，多台设备看起来一模一样；UA 与指纹前缀是唯一能区分它们的线索。
 *
 * ⚠️ **指纹只用于展示**：它不参与任何校验，服务端也不会因为指纹变化而拒绝请求。
 * 因此界面上不要写「指纹不匹配」这种暗示它是安全措施的话。
 */
const props = defineProps<{
  modelValue: boolean
  user: AdminUserSummary | null
}>()

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  changed: []
}>()

const { t } = useI18n()

const sessions = ref<UserSessionSummary[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
const busy = ref(false)

/**
 * 手机布局（0.20.0 移动端适配，任务 S14）。
 *
 * ⚠️ 这里不用 `useMobileFormDialog`：会话列表**没有草稿**
 * （它是一次性读 + 一次撤销），用不上草稿保护那套。
 */
const mobile = useMobileLayout()

/** 对话框打开时收起底部导航条（否则它会压住对话框底部）。 */
useHideMobileBottomBar(() => mobile.value && props.modelValue)

async function load(): Promise<void> {
  if (!props.user) return

  loading.value = true
  error.value = null
  try {
    sessions.value = await listUserSessions(props.user.id)
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
    sessions.value = []
  } finally {
    loading.value = false
  }
}

async function revoke(session: UserSessionSummary): Promise<void> {
  if (!props.user) return

  try {
    await ElMessageBox.confirm(
      t('user.session.revokeConfirm'),
      t('user.session.revoke'),
      { confirmButtonText: t('user.session.revoke'), cancelButtonText: t('common.cancel'), type: 'warning' }
    )
  } catch {
    return
  }

  busy.value = true
  try {
    await revokeUserSession(props.user.id, session.sessionId)
    ElMessage.success(t('user.session.revoked'))
    await load()
    emit('changed')
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    busy.value = false
  }
}

async function revokeAll(): Promise<void> {
  if (!props.user) return

  try {
    await ElMessageBox.confirm(
      t('user.session.revokeAllConfirm'),
      t('user.session.revokeAll'),
      { confirmButtonText: t('user.session.revokeAll'), cancelButtonText: t('common.cancel'), type: 'warning' }
    )
  } catch {
    return
  }

  busy.value = true
  try {
    const count = await revokeAllUserSessions(props.user.id)
    ElMessage.success(t('user.session.revokedAll', { count }))
    await load()
    emit('changed')
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    busy.value = false
  }
}

function close(): void {
  emit('update:modelValue', false)
}

watch(
  () => props.modelValue,
  (open) => {
    if (open) void load()
  }
)
</script>

<template>
  <el-dialog
    :model-value="modelValue"
    :title="t('user.session.title')"
    width="min(920px, 92vw)"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    @update:model-value="emit('update:modelValue', $event)"
  >
    <div class="flex items-center justify-between gap-3 flex-wrap mb-3">
      <span class="text-sm text-content-body">{{ user?.username }}</span>
      <!--
        ⚠️ 手机端用原生 `button`（44px）：Element Plus 的 small 按钮只有 24px 高，
        够不到手机上的触控门槛。
      -->
      <button
        v-if="mobile"
        type="button"
        class="mobile-session-action is-neutral"
        :disabled="busy"
        @click="revokeAll"
      >
        {{ t('user.session.revokeAll') }}
      </button>
      <el-button v-else size="small" :loading="busy" @click="revokeAll">
        {{ t('user.session.revokeAll') }}
      </el-button>
    </div>

    <div v-if="error" class="py-6 flex flex-col items-center gap-3">
      <p class="text-sm text-content-muted">{{ error }}</p>
      <el-button size="small" @click="load">{{ t('common.retry') }}</el-button>
    </div>

    <!--
      手机端：会话用**单栏清单**（不是表格）。
      ⚠️ 桌面那张表有六列，在 390px 宽的屏幕上只能横向滚动，
      而「强制登出」恰好在最后一列——最需要被看到的操作最难被找到。
    -->
    <div v-if="mobile" v-loading="loading" class="grid gap-2">
      <p v-if="!loading && sessions.length === 0" class="text-sm text-content-muted">
        {{ t('user.session.empty') }}
      </p>
      <div v-for="row in sessions" :key="row.sessionId" class="mobile-session-row">
        <div class="min-w-0">
          <div class="text-sm text-content-body">{{ formatDateTime(row.createdAt) }}</div>
          <div class="text-xs text-content-muted">
            {{ row.createdIp ?? '—' }} · {{ row.userAgent ?? '—' }}
          </div>
          <div class="text-xs text-content-faint">
            {{ t('user.session.col.fingerprint') }}: {{ row.deviceFingerprint?.slice(0, 12) ?? '—' }}
          </div>
        </div>
        <button
          type="button"
          class="mobile-session-action"
          :disabled="busy"
          @click="revoke(row)"
        >
          {{ t('user.session.revoke') }}
        </button>
      </div>
    </div>

    <el-table v-else v-loading="loading" :data="sessions" size="small" empty-text="">
      <el-table-column :label="t('user.session.col.created')" width="160">
        <template #default="{ row }">
          <span class="text-xs">{{ formatDateTime(row.createdAt) }}</span>
        </template>
      </el-table-column>

      <el-table-column :label="t('user.session.col.expires')" width="160">
        <template #default="{ row }">
          <span class="text-xs">{{ formatDateTime(row.expiresAt) }}</span>
        </template>
      </el-table-column>

      <el-table-column :label="t('user.session.col.ip')" width="130">
        <template #default="{ row }">
          <span class="text-xs">{{ row.createdIp ?? '—' }}</span>
        </template>
      </el-table-column>

      <el-table-column :label="t('user.session.col.userAgent')" min-width="220">
        <template #default="{ row }">
          <span class="text-xs app-truncate" :title="row.userAgent ?? ''">
            {{ row.userAgent ?? '—' }}
          </span>
        </template>
      </el-table-column>

      <el-table-column :label="t('user.session.col.fingerprint')" width="150">
        <template #default="{ row }">
          <code class="text-xs">{{ row.deviceFingerprint?.slice(0, 12) ?? '—' }}</code>
        </template>
      </el-table-column>

      <!--
        行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
        方形描边图标按钮（28px 见方）。
        列宽 60px：一个 28px 按钮 + EP `.cell` 的左右各 12px 内边距 = 52px，取 60。
        ⚠️ 「撤销会话」用 `i-carbon-logout`（把人从这次会话里踢出去），
        不是 `i-carbon-close`——叉号在别处表示「关闭对话框」。
        ⚠️ 危险色只给**图标**（`tone="danger"`），框体保持中性：
        满屏红框会把整张表变成警报器（见 `row-action-style.ts`）。
      -->
      <el-table-column :label="t('container.col.actions')" width="60" align="right">
        <template #default="{ row }">
          <div class="flex items-center justify-end">
            <IconActionButton
              icon="i-carbon-logout"
              :label="t('user.session.revoke')"
              tone="danger"
              appearance="outlined"
              :loading="busy"
              @click="revoke(row)"
            />
          </div>
        </template>
      </el-table-column>

      <template #empty>
        <span class="text-sm text-content-muted">{{ t('user.session.empty') }}</span>
      </template>
    </el-table>

    <template #footer>
      <el-button @click="close">{{ t('common.close') }}</el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
/*
  手机端会话清单的行。
  ⚠️ 触控目标 ≥ 44px：桌面表格里那个 28px 的图标按钮
  在手机上既不可发现也不够高。
*/
.mobile-session-row {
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
.mobile-session-action {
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
.mobile-session-action:disabled {
  opacity: .5;
  cursor: not-allowed;
}
/* 「全部登出」不是危险动作：框体保持中性色 */
.mobile-session-action.is-neutral {
  color: rgb(var(--text-body));
}
</style>
