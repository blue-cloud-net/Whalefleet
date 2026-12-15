<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import SectionCard from '@/components/common/SectionCard.vue'
import {
  getAuthorizationSettings,
  updateAuthorizationSettings,
  type ContainerPermissionMode
} from '@/api/authorization-settings'
const { t } = useI18n()
const allowed = ref(false)
const mode = ref<ContainerPermissionMode>('inheritHost')
const saving = ref(false)
const error = ref('')
onMounted(async () => {
  try {
    mode.value = (await getAuthorizationSettings()).containerPermissionMode
    allowed.value = true
  } catch {
    allowed.value = false
  }
})
async function save() {
  saving.value = true
  error.value = ''
  try {
    await updateAuthorizationSettings({ containerPermissionMode: mode.value })
    ElMessage.success(t('containerRbac.saved'))
  } catch (e) {
    error.value = String(e)
  } finally {
    saving.value = false
  }
}
</script>
<template>
  <SectionCard v-if="allowed" :title="t('containerRbac.settings')">
    <p class="mb-4 text-sm text-content-body">
      {{ t('containerRbac.explanation') }}
    </p>
    <el-radio-group
      v-model="mode"
      class="flex max-w-full flex-col items-start gap-3"
      :aria-label="t('containerRbac.settings')"
    >
      <!--
        ⚠️ `mobile:max-w-full` + `mobile:whitespace-normal`：
        EP 的 `.el-radio` 带 `white-space: nowrap`，而单选文案
        「未分配的容器继承主机权限（默认）」在 320 视口下比卡片内容盒还宽
        （实测 276 > 254，超 22px）⇒ 文字被卡片（`overflow-hidden`）裁掉。
        手机端允许折行，桌面端保持原样。
      -->
      <el-radio value="inheritHost" class="mobile:max-w-full mobile:whitespace-normal">{{ t('containerRbac.inheritHost') }}</el-radio>
      <el-radio value="requireAssignment" class="mobile:max-w-full mobile:whitespace-normal">{{ t('containerRbac.requireAssignment') }}</el-radio>
    </el-radio-group>
    <p v-if="error" role="alert">{{ error }}</p>
    <el-button class="mt-4" type="primary" :loading="saving" @click="save">
      {{ t('common.save') }}
    </el-button>
  </SectionCard>
</template>
