<script setup lang="ts">
import { onScopeDispose, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { inspectContainerRaw } from '@/api/container'
import SectionCard from '@/components/common/SectionCard.vue'

const props = defineProps<{ hostId: string; containerId: string }>()
const { t } = useI18n()
const content = ref('')
const error = ref('')
const loading = ref(false)
const code = ref<HTMLElement | null>(null)
let request: AbortController | undefined

async function load(): Promise<void> {
  request?.abort()
  const current = new AbortController()
  request = current
  loading.value = true
  content.value = ''
  error.value = ''
  try {
    const result = await inspectContainerRaw(props.hostId, props.containerId, current.signal)
    if (!current.signal.aborted) content.value = result
  } catch (cause) {
    if (!current.signal.aborted) error.value = cause instanceof Error ? cause.message : String(cause)
  } finally {
    if (!current.signal.aborted) loading.value = false
  }
}

async function copy(): Promise<void> {
  try {
    await navigator.clipboard.writeText(content.value)
  } catch {
    const selection = window.getSelection()
    if (!selection || !code.value) return
    const range = document.createRange()
    range.selectNodeContents(code.value)
    selection.removeAllRanges()
    selection.addRange(range)
    try {
      if (!document.execCommand('copy')) throw new Error('Copy unavailable')
      selection.removeAllRanges()
    } catch {
      ElMessage.warning(t('common.copyFailed'))
      return
    }
  }
  ElMessage.success(t('common.copied'))
}

onScopeDispose(() => request?.abort())
void load()
</script>

<template>
  <SectionCard :description="t('container.detail.inspectSensitive')">
    <template #actions>
      <!--
        ⚠️ 手机端这两个按钮是**触控目标**：EP 默认 32px < 44px 门槛。
        用 `mobile:` 变体只抬高手机端，桌面端保持 32px 不变。
      -->
      <el-button class="mobile:!min-h-11" :loading="loading" @click="load">
        {{ error ? t('common.retry') : t('container.action.refresh') }}
      </el-button>
      <el-button class="mobile:!min-h-11" :disabled="!content" type="primary" @click="copy">
        {{ t('container.detail.copyJson') }}
      </el-button>
    </template>
    <p v-if="error" role="alert" class="text-sm text-status-down">{{ error }}</p>
    <div v-else v-loading="loading" class="min-h-16">
      <pre
        v-if="content"
        tabindex="0"
        :aria-label="t('container.detail.inspectJson')"
        class="max-h-[65vh] overflow-auto rounded bg-surface-sunken p-3 text-xs leading-relaxed"
      ><code ref="code">{{ content }}</code></pre>
    </div>
  </SectionCard>
</template>
