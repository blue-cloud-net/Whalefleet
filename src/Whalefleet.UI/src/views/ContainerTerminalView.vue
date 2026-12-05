<script setup lang="ts">
import { computed, defineAsyncComponent, onBeforeUnmount, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'
import { inspectContainer } from '@/api/container'
import { ApiRequestError } from '@/api'
import { ErrorCode } from '@/types/api'
import { canPerform, actionDisabledReason } from '@/utils/container-actions'
import type { ContainerDetail } from '@/types/api'

/**
 * 容器终端页（独立路由）。
 *
 * ## 手机与桌面的分工
 * 手机上这一页是**容器详情壳**的一个标签（概览 / 日志 / 终端 / 文件）：
 * 页头、返回与标签由壳提供，这里只出**终端本体**——
 * 再套一层桌面的卡片外框，只会把本来就窄的屏幕再切窄一圈。
 *
 * 桌面端仍是这一页独占整屏：终端要的是**列数**，
 * 与详情页那种「一行行长文本」的窄栏不是一个诉求。
 *
 * ## 反馈态走 MobileStateBlock
 * 「加载中」「容器没在跑」「这台主机上没有终端权限」三件事
 * 都不该只是一行灰字——手机用户没有第二次读的机会。
 */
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
const mobile = useMobileLayout()

/**
 * 手机上终端要占满整屏：底栏（概览 / 资源 / 动态 / 管理）在这里只是干扰。
 *
 * ⚠️ 容器详情壳也会藏底栏（整个详情页都藏），这里再藏一次是**兜底**：
 * 这一页单独可达时（深链、别的入口）也仍然整屏。
 */
useHideMobileBottomBar(() => true)

const hostId = computed(() => String(route.params.hostId ?? ''))
const containerId = computed(() => String(route.params.id ?? ''))

/** 手机形态：详情壳的标签内容。 */
const mobileShell = computed(() => mobile.value || props.embedded)

const detail = ref<ContainerDetail | null>(null)
const loading = ref(false)
const error = ref<string | null>(null)
/** 打开终端会话失败时的错误码与文案（据此渲染「无权限」态）。 */
const failure = ref<{ code?: number; message: string } | null>(null)
let request = 0

/** 终端能否打开：容器必须处于运行中（暂停中同样不行，exec 会挂住）。 */
const terminalDisabled = computed(() =>
  detail.value ? !canPerform('terminal', detail.value.state.status) : true
)

const disabledReason = computed(() =>
  detail.value ? actionDisabledReason('terminal', detail.value.state.status) : null
)

/**
 * 权限类错误码。
 *
 * 终端入口的权限是**主机作用域**的：全局有效权限集里没有它，
 * 所以「能不能开终端」只能由后端的 `terminal-token` 回答（失败码 1502）。
 */
const FORBIDDEN_CODES: number[] = [
  ErrorCode.ResourceForbidden,
  ErrorCode.HostForbidden,
  ErrorCode.OperationForbidden
]

/** 手机端的反馈态（`null` = 正常渲染终端本体）。 */
interface MobileFeedback {
  kind: 'loading' | 'empty' | 'no-match' | 'forbidden' | 'error' | 'offline'
  title?: string
  description?: string
  action?: { label: string; icon?: string; run: () => void | Promise<void> }
}

const mobileState = computed<MobileFeedback | null>(() => {
  if (loading.value && !detail.value) {
    return { kind: 'loading' }
  }

  if (error.value) {
    return {
      kind: 'error',
      title: t('mobile.common.state.error'),
      description: error.value,
      action: { label: t('mobile.retry'), icon: 'i-carbon-renew', run: () => { void load() } }
    }
  }

  // 会话被拒：多半是这台主机上没有终端权限，而不是「没连上」。
  if (failure.value?.code !== undefined && FORBIDDEN_CODES.includes(failure.value.code)) {
    return {
      kind: 'forbidden',
      description: failure.value.message,
      action: { label: t('mobile.common.backToOverview'), run: backToInspect }
    }
  }

  // 容器没在跑：终端根本开不了，说清楚比给一个点不动的按钮好。
  //
  // ⚠️ 标题与说明**不能是同一句话**：`container.action.disabled.terminal`
  // 与 `container.terminal.notRunning` 的文案一模一样，
  // 两处都渲染出来就是同一行字说了两遍。
  if (detail.value && terminalDisabled.value) {
    return {
      kind: 'empty',
      title: disabledReason.value ? t(disabledReason.value) : t('container.terminal.notRunning'),
      description: '',
      action: { label: t('mobile.common.backToOverview'), run: backToInspect }
    }
  }

  return null
})

async function load(): Promise<void> {
  const host = hostId.value
  const container = containerId.value
  if (!host || !container) return

  const current = ++request
  loading.value = true
  error.value = null
  failure.value = null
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

/** 会话打开失败：把错误码交给页面（页面据此渲染「无权限」态）。 */
function onTerminalFailed(payload: { code?: number; message: string }): void {
  failure.value = payload
}

watch([hostId, containerId], () => {
  detail.value = null
  void load()
}, { immediate: true })

onBeforeUnmount(() => { request++ })
</script>

<template>
  <div :class="{ 'app-page': !mobileShell }">
    <PageHeader
      v-if="!mobileShell"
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

    <!--
      手机：终端本体占满整屏。
      页头、返回与标签由容器详情壳提供，这里**不再套卡片**——
      卡片外框在 390px 的屏上只是多一圈边框与内边距。
    -->
    <template v-if="mobileShell">
      <MobileStateBlock
        v-if="mobileState"
        :kind="mobileState.kind"
        :title="mobileState.title"
        :description="mobileState.description"
        :action="mobileState.action"
      />

      <ContainerTerminal
        v-else
        :key="JSON.stringify([hostId, containerId])"
        :active="props.active"
        :touch="props.embedded || mobile"
        :host-id="hostId"
        :container-id="containerId"
        :disabled="terminalDisabled"
        :disabled-reason="disabledReason"
        @failed="onTerminalFailed"
      />
    </template>

    <template v-else>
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
            @failed="onTerminalFailed"
          />
        </div>
      </SectionCard>
    </template>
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
