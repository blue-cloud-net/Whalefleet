<script setup lang="ts">
import { onMounted, onUnmounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import {
  activateRestoredPlatform, applyPlatformBackup, exportPlatformBackup, getActivationStatus,
  getRestoreStatus, restoreReceiptKey, stagePlatformBackup
} from '@/api/backup'
import SectionCard from '@/components/common/SectionCard.vue'
import { useAuthStore } from '@/stores/auth'

const { t } = useI18n()
const router = useRouter()
const auth = useAuthStore()
const file = ref<File>()
const receipt = ref('')
const password = ref('')
const pending = ref(false)
const activation = ref<Awaited<ReturnType<typeof getActivationStatus>>>()
const confirmedSourceStopped = ref(false)
const busy = ref(false)
const feedback = ref('')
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

function download() {
  return perform(exportPlatformBackup)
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
            </li>
          </ul>
          <p>{{ t('backup.activeAutomation', { webhooks: activation.webhookCount, policies: activation.policyCount }) }}</p>
        </template>
        <el-checkbox v-model="confirmedSourceStopped">{{ t('backup.sourceStopped') }}</el-checkbox>
        <el-input v-model="password" type="password" autocomplete="current-password" :aria-label="t('backup.password')" />
        <el-button type="primary" :disabled="!confirmedSourceStopped || !password" :loading="busy" @click="activate">
          {{ t('backup.activate') }}
        </el-button>
      </template>
      <template v-else>
        <p>{{ t('backup.description') }}</p>
        <el-button :disabled="busy" @click="download">{{ t('backup.download') }}</el-button>
        <div class="flex flex-wrap items-center gap-3">
          <input type="file" accept=".zip,application/zip" :aria-label="t('backup.choose')" :disabled="busy" @change="chooseFile">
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
