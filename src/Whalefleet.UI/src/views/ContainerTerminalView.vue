<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import { inspectContainer } from '@/api/container'
import { ApiRequestError } from '@/api'
import { canPerform, actionDisabledReason } from '@/utils/container-actions'
import type { ContainerDetail } from '@/types/api'

// 手机详情壳在同一容器的标签之间保留终端组件，桌面仍通过独立路由进入。
const props = withDefaults(defineProps<{
  active?: boolean
  embedded?: boolean
}>(), { active: true, embedded: false })

const ContainerTerminal = defineAsyncComponent(
  () => import('@/components/business/ContainerTerminal.vue')
)

const { t } = useI18n()
const route = useRoute()
const router = useRouter()

const hostId = computed(() => String(route.params.hostId ?? ''))
const containerId = computed(() => String(route.params.id ?? ''))

const detail = ref<ContainerDetail | null>(null)
const loading = ref(false)
const error = ref<string | null>(null)
let request = 0

/** 终端能否打开：容器必须处于运行中（暂停中同样不行，exec 会挂住）。 */
const terminalDisabled = computed(() =>
  detail.value ? !canPerform('terminal', detail.value.state.status) : true
)

const disabledReason = computed(() =>
  detail.value ? actionDisabledReason('terminal', detail.value.state.status) : null
)

async function load(): Promise<void> {
  const host = hostId.value
  const container = containerId.value
  if (!host || !container) return

  const current = ++request
  loading.value = true
  error.value = null
  try {
    const result = await inspectContainer(host, container)
    if (current === request) detail.value = result
  } catch (e) {
    if (current === request) error.value = e instanceof ApiRequestError ? e.message : String(e)
  } finally {
    if (current === request) loading.value = false
  }
}

function backToList(): void {
  void router.push({ name: 'host-containers', params: { hostId: hostId.value } })
}

function backToInspect(): void {
  void router.push({
    name: 'host-container-inspect',
    params: { hostId: hostId.value, id: containerId.value }
  })
}

watch([hostId, containerId], () => {
  detail.value = null
  void load()
}, { immediate: true })

onBeforeUnmount(() => { request++ })
</script>

<template>
  <div>
    <PageHeader
      v-if="!props.embedded"
      icon="i-carbon-terminal"
      :title="t('container.terminal.title')"
      :resource-name="detail?.name"
      :resource-image="detail?.image"
    >
      <template #actions>
        <el-button @click="backToList">{{ t('container.backToList') }}</el-button>
        <el-button @click="backToInspect">{{ t('container.detail.title') }}</el-button>
        <el-button :loading="loading" type="primary" @click="load">
          {{ t('container.action.refresh') }}
        </el-button>
      </template>

      <template v-if="detail" #badge>
        <ContainerStatusBadge :status="detail.state.status" class="ml-2 align-middle" />
      </template>
    </PageHeader>

    <div v-if="error" class="app-section">
      <EmptyState
        icon="i-carbon-warning-alt"
        :description="error"
      >
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </EmptyState>
    </div>

    <p v-if="loading && !detail" class="text-sm text-content-muted" role="status">
      {{ t('common.loading') }}
    </p>

    <SectionCard
      v-if="detail"
      :description="props.embedded ? undefined : t('container.terminal.hint')"
      :density="props.embedded ? 'dense' : 'normal'"
    >
      <!--
        `--terminal-height` 把 xterm 宿主的高度交给**页面**决定：
        组件自己的 scoped CSS 里默认 22rem（嵌在别处时的安全值），
        而独立页可以把「扣掉页头与卡片头之后剩下的视口」全给终端——
        终端越高，一次能看到的输出越多，这才是它单独成页的意义。
        ⚠️ 高度必须是**确定的像素值**（`calc` 也可以），
        百分比或 `flex-1` 会让 fit() 在首帧算出行列数为 0。
      -->
      <div class="app-terminal-page">
        <ContainerTerminal
          :key="JSON.stringify([hostId, containerId])"
          :active="props.active"
          :touch="props.embedded"
          :host-id="hostId"
          :container-id="containerId"
          :disabled="terminalDisabled"
          :disabled-reason="disabledReason"
        />
      </div>
    </SectionCard>
  </div>
</template>

<style scoped>
.app-terminal-page {
  /* ⚠️ 减去 `--statusbar-h`（底部性能页脚，32px）：页脚是 fixed 定位的，
     内容区不会把它顶开——不扣这一段，终端的最后一行输入会被压在页脚底下，
     而「终端输入看不见」恰恰是这一页最不能出的问题。 */
  --terminal-height: clamp(24rem, calc(100vh - 22rem - var(--statusbar-h)), 56rem);
}
</style>
