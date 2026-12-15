<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import {
  activateRestoredPlatform, applyPlatformBackup, downloadPlatformBackup, getActivationStatus, getExportStatus,
  getRestoreStatus, restoreReceiptKey, stagePlatformBackup, startPlatformBackup, updateActivationHost
} from '@/api/backup'
import SectionCard from '@/components/common/SectionCard.vue'
import { useAuthStore } from '@/stores/auth'

const { t } = useI18n()
const router = useRouter()
const auth = useAuthStore()
const file = ref<File>()
const fileInput = ref<HTMLInputElement | null>(null)
const receipt = ref('')
const password = ref('')
const pending = ref(false)
const activation = ref<Awaited<ReturnType<typeof getActivationStatus>>>()
const confirmedSourceStopped = ref(false)
const busy = ref(false)
const feedback = ref('')
const exportKey = 'whalefleet:export-ticket'
const exportTicket = ref('')
const exportState = ref<Awaited<ReturnType<typeof getExportStatus>>['state']>()
const exportMessages = {
  snapshot: 'backup.exportSnapshot',
  packaging: 'backup.exportPackaging',
  ready: 'backup.exportReady',
  failed: 'backup.failed'
} as const
const editingHost = ref('')
const editedEnabled = ref(false)
const editedEndpoint = ref('')
const editedType = ref<'socket' | 'tcp'>()
let exportTimer: ReturnType<typeof setTimeout> | undefined
let pollTimer: ReturnType<typeof setTimeout> | undefined
let disposed = false

async function perform(action: () => Promise<void>) {
  busy.value = true
  feedback.value = ''
  try {
    await action()
  } catch {
    feedback.value = t('backup.failed')
  } finally {
    busy.value = false
  }
}

function chooseFile(event: Event) {
  file.value = (event.target as HTMLInputElement).files?.[0]
  receipt.value = ''
  password.value = ''
  feedback.value = ''
}

/**
 * 打开系统文件选择器。
 *
 * ⚠️ 原生 `<input type="file">` **视觉隐藏**（`class="hidden"`），
 * 由可见按钮代劳——原生控件在手机上只有 27px 高，且样式与文案都不可控。
 */
function pickFile(): void {
  fileInput.value?.click()
}

async function pollExport(ticket: string) {
  try {
    const { state } = await getExportStatus(ticket)
    if (disposed) return
    exportState.value = state
    if (state === 'snapshot' || state === 'packaging') {
      exportTimer = setTimeout(() => void pollExport(ticket), 1000)
    } else if (state === 'failed') {
      sessionStorage.removeItem(exportKey)
      exportTicket.value = ''
    }
  } catch {
    if (disposed) return
    sessionStorage.removeItem(exportKey)
    exportTicket.value = ''
    exportState.value = 'failed'
  }
}

function startExport() {
  return perform(async () => {
    const { ticket } = await startPlatformBackup()
    sessionStorage.setItem(exportKey, ticket)
    if (disposed) return
    exportTicket.value = ticket
    exportState.value = 'snapshot'
    void pollExport(ticket)
  })
}

function download() {
  downloadPlatformBackup(exportTicket.value)
  sessionStorage.removeItem(exportKey)
  exportTicket.value = ''
  exportState.value = undefined
}

function editHost(host: NonNullable<typeof activation.value>['hosts'][number]) {
  editingHost.value = host.name
  editedEnabled.value = host.enabled
  editedEndpoint.value = ''
  editedType.value = host.type === 'agent' ? undefined : host.type === 'tcp' ? 'tcp' : 'socket'
}

function saveHost() {
  return perform(async () => {
    const originalType = activation.value?.hosts.find(host => host.name === editingHost.value)?.type
    const changedType = originalType === editedType.value ? undefined : editedType.value
    await updateActivationHost(editingHost.value, editedEnabled.value, editedEndpoint.value.trim() || undefined, changedType)
    activation.value = await getActivationStatus()
    editingHost.value = ''
    feedback.value = t('backup.hostSaved')
  })
}

function stage() {
  return perform(async () => {
    if (file.value) {
      receipt.value = (await stagePlatformBackup(file.value)).receipt
      feedback.value = t('backup.validated')
    }
  })
}

async function pollRestore(value: string, attempts = 0) {
  if (disposed) return
  try {
    const { state } = await getRestoreStatus(value)
    if (disposed) return
    if (state === 'awaitingActivation') {
      auth.clearSession()
      await router.replace({ name: 'login', query: { redirect: '/settings' } })
      return
    }
    if (state === 'rolledBack' || state === 'activated') {
      sessionStorage.removeItem(restoreReceiptKey)
      busy.value = false
      feedback.value = t(state === 'rolledBack' ? 'backup.rolledBack' : 'backup.activated')
      return
    }
  } catch {
    // The port is briefly unavailable while the supervisor restarts the instance.
  }
  if (disposed) return
  if (attempts >= 120) {
    busy.value = false
    feedback.value = t('backup.reconnectTimeout')
    return
  }
  pollTimer = setTimeout(() => void pollRestore(value, attempts + 1), 1000)
}

async function restore() {
  busy.value = true
  try {
    await applyPlatformBackup(receipt.value, password.value)
    sessionStorage.setItem(restoreReceiptKey, receipt.value)
    feedback.value = t('backup.restarting')
    void pollRestore(receipt.value)
  } catch {
    feedback.value = t('backup.failed')
    busy.value = false
  } finally {
    password.value = ''
  }
}

function activate() {
  return perform(async () => {
    try {
      await activateRestoredPlatform(password.value)
      sessionStorage.removeItem(restoreReceiptKey)
      window.location.assign('/overview')
    } finally {
      password.value = ''
    }
  })
}

onMounted(async () => {
  try {
    activation.value = await getActivationStatus()
    pending.value = activation.value.isPending
    const existingExport = sessionStorage.getItem(exportKey)
    if (existingExport && !pending.value) {
      exportTicket.value = existingExport
      void pollExport(existingExport)
    }
    const existingReceipt = sessionStorage.getItem(restoreReceiptKey)
    if (existingReceipt && !pending.value) {
      feedback.value = t('backup.restarting')
      busy.value = true
      void pollRestore(existingReceipt)
    }
  } catch {
    feedback.value = t('backup.failed')
  }
})

onUnmounted(() => {
  disposed = true
  clearTimeout(pollTimer)
  clearTimeout(exportTimer)
})
</script>

<template>
  <SectionCard :title="t('backup.title')">
    <div class="space-y-4">
      <template v-if="pending">
        <p>{{ t('backup.pending') }}</p>
        <template v-if="activation">
          <ul class="list-disc pl-5">
            <li v-for="host in activation.hosts" :key="host.name">
              {{ host.name }} · {{ host.agentMode ?? host.type }} ·
              {{ t(host.enabled ? 'backup.hostEnabled' : 'backup.hostDisabled') }}
              <el-button size="small" :disabled="busy" @click="editHost(host)">{{ t('backup.editHost') }}</el-button>
              <form v-if="editingHost === host.name" class="my-2 flex flex-wrap items-center gap-2" @submit.prevent="saveHost">
                <el-checkbox v-model="editedEnabled">{{ t('backup.hostEnabled') }}</el-checkbox>
                <el-select v-if="host.type !== 'agent'" v-model="editedType" :aria-label="t('backup.hostType')" class="max-w-40">
                  <el-option label="Docker socket" value="socket" />
                  <el-option label="TCP" value="tcp" />
                </el-select>
                <el-input v-if="host.type !== 'agent'" v-model="editedEndpoint"
                  :aria-label="t('backup.hostEndpoint')" :placeholder="t('backup.hostEndpoint')" />
                <el-button native-type="submit" :loading="busy"
                  :disabled="!!editedType && editedType !== host.type && !editedEndpoint.trim()">{{ t('common.save') }}</el-button>
                <el-button :disabled="busy" @click="editingHost = ''">{{ t('common.cancel') }}</el-button>
              </form>
            </li>
          </ul>
          <p>{{ t('backup.activeAutomation', { webhooks: activation.webhookCount, policies: activation.policyCount }) }}</p>
        </template>
        <el-checkbox v-model="confirmedSourceStopped">{{ t('backup.sourceStopped') }}</el-checkbox>
        <el-input v-model="password" type="password" autocomplete="current-password" :aria-label="t('backup.password')" />
        <el-button type="primary" :disabled="!confirmedSourceStopped || !password || !!editingHost" :loading="busy" @click="activate">
          {{ t('backup.activate') }}
        </el-button>
      </template>
      <template v-else>
        <p>{{ t('backup.description') }}</p>
        <el-button v-if="exportState === 'ready'" :disabled="busy" @click="download">{{ t('backup.download') }}</el-button>
        <el-button v-else :disabled="busy || !!exportTicket" @click="startExport">{{ t('backup.startExport') }}</el-button>
        <p v-if="exportState" role="status">{{ t(exportMessages[exportState]) }}</p>
        <div class="flex flex-wrap items-center gap-3">
          <!--
            文件选择（批次 D5）。
            ⚠️ 原生 `<input type="file">` 在手机上实测只有 **265×27**——
            高度不足 44px，而它是这一行里唯一的输入控件。
            改成「隐藏原生 input + 可见按钮」（与 `FileBrowser` 同一范式）：
            原生控件在移动端的选择器与文案都无法控制，而按钮能。
          -->
          <input
            ref="fileInput"
            type="file"
            accept=".zip,application/zip"
            class="hidden"
            :aria-label="t('backup.choose')"
            :disabled="busy"
            @change="chooseFile"
          />
          <el-button class="!min-h-11" :disabled="busy" @click="pickFile">
            {{ t('backup.choose') }}
          </el-button>
          <span v-if="file" class="text-sm break-all">{{ file.name }}</span>
          <el-button :disabled="!file || busy" @click="stage">{{ t('backup.validate') }}</el-button>
        </div>
        <template v-if="receipt">
          <p>{{ t('backup.confirmHint') }}</p>
          <el-input v-model="password" type="password" autocomplete="current-password" :aria-label="t('backup.password')" />
          <el-button type="danger" :disabled="!password" :loading="busy" @click="restore">
            {{ t('backup.restore') }}
          </el-button>
        </template>
      </template>
      <p v-if="feedback" role="status">{{ feedback }}</p>
    </div>
  </SectionCard>
</template>
