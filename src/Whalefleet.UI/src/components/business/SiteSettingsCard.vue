<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { getSiteSettings, saveSiteSettings, type SiteSettings } from '@/api/site'
import { updateSiteName } from '@/composables/useSiteName'
import SectionCard from '@/components/common/SectionCard.vue'

const { t } = useI18n()
const settings = ref<SiteSettings>()
const deploymentLimit = ref(0)
const uploadLimit = ref('')
const busy = ref(false)
const status = ref<'saved' | 'failed'>()

async function load() {
  busy.value = true
  status.value = undefined
  try {
    const result = await getSiteSettings()
    settings.value = result.settings
    deploymentLimit.value = result.deploymentUploadLimit
    uploadLimit.value = String(result.settings.maxUploadBytes ?? '')
  } catch {
    status.value = 'failed'
  } finally {
    busy.value = false
  }
}

async function save() {
  if (!settings.value) return
  busy.value = true
  status.value = undefined
  try {
    settings.value = await saveSiteSettings({
      ...settings.value, maxUploadBytes: uploadLimit.value === '' ? null : Number(uploadLimit.value)
    })
    updateSiteName(settings.value.siteName)
    status.value = 'saved'
  } catch {
    status.value = 'failed'
  } finally {
    busy.value = false
  }
}

onMounted(load)
</script>

<template>
  <SectionCard :title="t('site.title')">
    <el-form v-if="settings" label-position="top" @submit.prevent="save">
      <el-form-item :label="t('site.name')">
        <el-input v-model="settings.siteName" maxlength="80" />
      </el-form-item>
      <el-form-item :label="t('site.landingPage')">
        <el-select v-model="settings.landingPage">
          <el-option value="overview" :label="t('site.overview')" />
          <el-option value="hosts" :label="t('site.hosts')" />
          <el-option value="host-dashboard" :label="t('site.hostDashboard')" />
        </el-select>
      </el-form-item>
      <el-form-item v-if="settings.landingPage === 'host-dashboard'" :label="t('site.host')">
        <el-input :model-value="settings.landingHost ?? ''" @update:model-value="settings.landingHost = $event" />
      </el-form-item>
      <el-form-item :label="t('site.maxSession')">
        <el-input-number v-model="settings.maxSessionMinutes" :min="0" :max="43200" :precision="0" />
      </el-form-item>
      <el-form-item :label="t('site.idleSession')">
        <el-input-number v-model="settings.idleSessionMinutes" :min="0" :max="43200" :precision="0" />
      </el-form-item>
      <p>{{ t('site.sessionHint') }}</p>
      <el-form-item :label="t('site.uploadLimit')">
        <el-input v-model="uploadLimit" inputmode="numeric" :placeholder="String(deploymentLimit)" />
        <span>{{ t('site.uploadHint', { limit: deploymentLimit }) }}</span>
      </el-form-item>
      <el-button type="primary" native-type="submit" :loading="busy">{{ t('site.save') }}</el-button>
    </el-form>
    <p v-if="status" role="status">{{ t(status === 'saved' ? 'site.saved' : 'site.failed') }}</p>
    <el-button v-if="status === 'failed'" :loading="busy" @click="load">{{ t('common.retry') }}</el-button>
  </SectionCard>
</template>
