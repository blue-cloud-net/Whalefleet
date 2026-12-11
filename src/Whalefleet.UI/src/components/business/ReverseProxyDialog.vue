<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { renderNginxServer, renderTraefikLabels } from '@/utils/reverse-proxy'
import { useMobileLayout } from '@/composables/useMobileLayout'

interface Service {
  name: string
  ports: number[]
}
const props = defineProps<{ services: Service[] }>()
const { t } = useI18n()
const visible = ref(false)
const serviceName = ref('')
const format = ref<'traefik' | 'nginx'>('traefik')
const domain = ref('')
const port = ref('')
const upstream = ref('')
const network = ref('')
const tlsResolver = ref('')
const service = computed(() => props.services.find(item => item.name === serviceName.value))
const output = computed(() => {
  if (!service.value) return null
  const endpoint = { domain: domain.value.trim(), port: port.value.trim() }
  return format.value === 'traefik'
    ? renderTraefikLabels({ ...endpoint, network: network.value.trim(), tlsResolver: tlsResolver.value.trim() })
    : renderNginxServer({ ...endpoint, upstream: upstream.value.trim() })
})

/**
 * 手机布局？
 *
 * ⚠️ **只用来给触发按钮补触控高度**（EP 默认 32px < 44px 门槛），
 * 其余行为两端一致。
 */
const mobile = useMobileLayout()

watch([service, format], ([selected]) => {
  port.value = format.value === 'traefik' && selected?.ports.length === 1
    ? String(selected.ports[0]) : ''
})

function open() {
  serviceName.value = props.services.length === 1 ? (props.services[0]?.name ?? '') : ''
  visible.value = true
}

async function copy() {
  if (!output.value) return
  try {
    await navigator.clipboard.writeText(output.value)
    ElMessage.success(t('proxy.copied'))
  } catch {
    ElMessage.error(t('proxy.copyFailed'))
  }
}
</script>

<template>
  <!--
    ⚠️ 触发按钮：**手机上补触控高度**（EP 默认 32px，低于 44px 门槛）。
    桌面端不动。
  -->
  <el-button :class="mobile ? '!min-h-11' : ''" :disabled="services.length === 0" @click="open">{{ t('proxy.title') }}</el-button>
  <el-dialog v-model="visible" :title="t('proxy.title')" width="min(36rem, 95vw)">
    <el-form label-position="top">
      <el-form-item v-if="services.length > 1" :label="t('proxy.service')">
        <el-select v-model="serviceName">
          <el-option v-for="entry in services" :key="entry.name" :label="entry.name" :value="entry.name" />
        </el-select>
      </el-form-item>
      <el-form-item :label="t('proxy.format')">
        <el-radio-group v-model="format">
          <el-radio-button value="traefik">Traefik</el-radio-button>
          <el-radio-button value="nginx">nginx</el-radio-button>
        </el-radio-group>
      </el-form-item>
      <el-form-item :label="t('proxy.domain')">
        <el-input v-model="domain" placeholder="app.example.com" />
      </el-form-item>
      <el-form-item :label="t(format === 'traefik' ? 'proxy.containerPort' : 'proxy.upstreamPort')">
        <el-select v-if="format === 'traefik' && service?.ports.length" v-model="port" filterable allow-create>
          <el-option v-for="option in service.ports" :key="option" :label="String(option)" :value="String(option)" />
        </el-select>
        <el-input v-else v-model="port" inputmode="numeric" />
      </el-form-item>
      <template v-if="format === 'traefik'">
        <el-form-item :label="t('proxy.network')"><el-input v-model="network" /></el-form-item>
        <el-form-item :label="t('proxy.tlsResolver')"><el-input v-model="tlsResolver" /></el-form-item>
      </template>
      <el-form-item v-else :label="t('proxy.upstream')"><el-input v-model="upstream" /></el-form-item>
      <p>{{ t(format === 'traefik' ? 'proxy.traefikHint' : 'proxy.nginxHint') }}</p>
      <el-input v-if="output" :model-value="output" type="textarea" :rows="8" readonly :aria-label="t('proxy.preview')" />
    </el-form>
    <template #footer>
      <el-button type="primary" :disabled="!output" @click="copy">{{ t('proxy.copy') }}</el-button>
    </template>
  </el-dialog>
</template>
