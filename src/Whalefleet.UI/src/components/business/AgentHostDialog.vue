<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessageBox } from 'element-plus'

import {
  configureDirectAgent, connectAgentHost, createAgentHost, issueAgentPairingCode, manageAgentMigration,
  revokeAgentPairing, updateHost, type AgentConnectionStatus
} from '@/api/host'
import type { AdminHostSummary } from '@/types/api'
import { AGENT_STATE_LABELS } from '@/utils/agent-status'
import { canConnectAgent, isValidAgentForm } from '@/utils/agent-host'

const props = defineProps<{ host: AdminHostSummary | null }>()
const visible = defineModel<boolean>({ required: true })
const emit = defineEmits<{ changed: [] }>()
const { t } = useI18n()
const savedName = ref('')
const name = ref('')
const mode = ref<'direct' | 'edge'>('edge')
const endpoint = ref('')
const credential = ref('')
const authorityPem = ref('')
const pairingCode = ref('')
const expiresAt = ref('')
const status = ref<AgentConnectionStatus | null>(null)
const busy = ref(false)
const error = ref('')
const enabled = ref(true)
const editingDirect = ref(false)

const migrating = computed(() => props.host !== null && props.host.type !== 'agent')
const hostName = computed(() => props.host?.name ?? savedName.value)
const currentMode = computed(() => status.value?.mode ?? props.host?.agentMode ?? (savedName.value ? mode.value : null))
const currentState = computed(() => status.value?.state ?? props.host?.agentState)
const needsConfiguration = computed(() => !currentMode.value || editingDirect.value)
const valid = computed(() => isValidAgentForm({
  name: name.value,
  migrating: migrating.value,
  mode: mode.value,
  endpoint: endpoint.value,
  credential: credential.value
}))
const title = computed(() => migrating.value ? t('host.agent.migrate') : t('host.agent.manage'))

watch(visible, (open) => {
  if (!open) return
  savedName.value = ''
  name.value = props.host?.name ?? ''
  mode.value = 'edge'
  endpoint.value = ''
  credential.value = ''
  authorityPem.value = ''
  pairingCode.value = ''
  expiresAt.value = ''
  status.value = null
  error.value = ''
  enabled.value = props.host?.enabled ?? true
  editingDirect.value = false
  if (props.host) void execute(refresh)
})

async function execute(action: () => Promise<void>): Promise<void> {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    await action()
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
  } finally {
    busy.value = false
  }
}

async function refresh(): Promise<void> {
  if (hostName.value) status.value = await manageAgentMigration(hostName.value, 'status')
}

async function save(): Promise<void> {
  const connection = mode.value === 'edge' ? { mode: mode.value } : {
    mode: mode.value, endpoint: endpoint.value.trim(), credential: credential.value,
    authorityPem: authorityPem.value.trim() || undefined
  }
  if (editingDirect.value) {
    status.value = await configureDirectAgent(hostName.value, connection)
    editingDirect.value = false
  } else if (migrating.value) status.value = await manageAgentMigration(hostName.value, 'prepare', connection)
  else savedName.value = (await createAgentHost(name.value.trim(), connection)).name
  credential.value = ''
  await refresh()
  emit('changed')
}

async function pair(): Promise<void> {
  const response = await issueAgentPairingCode(hostName.value)
  pairingCode.value = response.code
  expiresAt.value = new Date(response.expiresAt).toLocaleString()
}

async function revoke(): Promise<void> {
  try {
    await ElMessageBox.confirm(t('host.agent.revokeConfirm'), t('host.agent.revoke'), { type: 'warning' })
  } catch {
    return
  }
  status.value = await revokeAgentPairing(hostName.value)
  pairingCode.value = ''
  emit('changed')
}

async function confirm(): Promise<void> {
  status.value = await manageAgentMigration(hostName.value, 'confirm')
  emit('changed')
  visible.value = false
}

async function cancel(): Promise<void> {
  await manageAgentMigration(hostName.value, 'cancel')
  pairingCode.value = ''
  await refresh()
  emit('changed')
}

function editDirect(): void {
  endpoint.value = props.host?.endpoint ?? endpoint.value
  mode.value = 'direct'
  editingDirect.value = true
}

async function toggleEnabled(): Promise<void> {
  enabled.value = (await updateHost(hostName.value, { enabled: !enabled.value })).enabled
  await refresh()
  emit('changed')
}
</script>

<template>
  <el-dialog v-model="visible" :title="title" width="min(640px, 94vw)" :close-on-click-modal="!busy">
    <el-alert v-if="error" class="mb-3" type="error" :title="error" :closable="false" show-icon />
    <el-form v-if="needsConfiguration" label-position="top" :disabled="busy" @submit.prevent>
      <el-form-item v-if="!migrating && !editingDirect" :label="t('host.form.name')" required>
        <el-input v-model="name" />
      </el-form-item>
      <el-form-item :label="t('host.agent.mode')">
        <el-radio-group v-model="mode" :disabled="editingDirect">
          <el-radio-button value="edge">{{ t('host.agent.edge') }}</el-radio-button>
          <el-radio-button value="direct">{{ t('host.agent.direct') }}</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <template v-if="mode === 'direct'">
        <el-form-item :label="t('host.form.endpoint')" required>
          <el-input v-model="endpoint" placeholder="https://agent.example.com:8443" />
        </el-form-item>
        <el-form-item :label="t('host.agent.credential')" required>
          <el-input v-model="credential" type="password" autocomplete="new-password" />
        </el-form-item>
        <el-form-item :label="t('host.agent.ca')">
          <el-input v-model="authorityPem" type="textarea" />
        </el-form-item>
      </template>
      <el-button type="primary" :disabled="!valid" :loading="busy" @click="execute(save)">
        {{ migrating ? t('host.agent.prepare') : t('common.save') }}
      </el-button>
    </el-form>
    <template v-else>
      <p class="mb-3 text-sm">
        {{ hostName }} · {{ currentMode === 'direct' ? t('host.agent.direct') : t('host.agent.edge') }}
        <span v-if="currentState"> · {{ t(AGENT_STATE_LABELS[currentState]) }}</span>
        <span v-if="status?.version"> · {{ status.version }}</span>
      </p>
      <div v-if="pairingCode" class="mb-4">
        <el-input :model-value="pairingCode" readonly :aria-label="t('host.agent.pairingCode')" />
        <p class="mt-1 text-xs text-content-muted">{{ t('host.agent.expires', { date: expiresAt }) }}</p>
      </div>
      <div class="flex flex-wrap gap-2">
        <el-button :loading="busy" @click="execute(refresh)">{{ t('common.refresh') }}</el-button>
        <el-button
          v-if="currentMode === 'edge' && currentState === 'unpaired'"
          :disabled="busy" @click="execute(pair)"
        >{{ t('host.agent.pair') }}</el-button>
        <template v-if="migrating">
          <el-button type="primary" :disabled="busy" @click="execute(confirm)">{{ t('host.agent.confirm') }}</el-button>
          <el-button :disabled="busy" @click="execute(cancel)">{{ t('host.agent.cancelMigration') }}</el-button>
        </template>
        <template v-else>
          <el-button
            v-if="currentMode === 'direct' && currentState === 'unpaired'"
            :disabled="busy" @click="editDirect"
          >{{ t('common.edit') }}</el-button>
          <el-button
            :disabled="busy || !canConnectAgent(currentState, enabled)"
            @click="execute(async () => { status = await connectAgentHost(hostName); emit('changed') })"
          >{{ t('host.agent.connect') }}</el-button>
          <el-button :disabled="busy" @click="execute(toggleEnabled)">
            {{ enabled ? t('host.agent.disable') : t('host.agent.enable') }}
          </el-button>
          <el-button
            v-if="currentState !== 'unpaired' && currentState !== 'revocationPending'"
            type="danger" plain :disabled="busy" @click="execute(revoke)"
          >{{ t('host.agent.revoke') }}</el-button>
        </template>
      </div>
    </template>
  </el-dialog>
</template>
