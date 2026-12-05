<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useHostStore } from '@/stores/host'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import type { MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { hostTone, HOST_TONE_CHIP, HOST_TONE_LABEL_KEY } from '@/utils/host-status'
import { formatTime } from '@/utils/datetime'
import { mobileHostTarget, mobileResourceEntries } from '@/utils/mobile-navigation'

/**
 * 手机端的「资源」入口页。
 *
 * ## 同一个组件，两种角色
 *
 * - **全局作用域**（`/resources`）：还没有主机上下文 ⇒ 先选一台主机；
 * - **主机作用域**（`/hosts/:hostId/resources`）：已经有主机 ⇒ 直接列资源入口。
 *
 * 分成两个角色而不是两个页面，是因为「选主机」与「列资源」是同一条动线的两段：
 * 用户从底栏点「资源」时，若没有当前主机就落到选主机页，选完就落到资源磁贴页。
 *
 * ## 为什么用共享卡层而不是自己画
 *
 * 手机端的列表外观（卡片、筛选、命中数、六种反馈态）由 `MobileResourceList`
 * 与 `MobileResourceCard` 统一负责；这一页只负责**判断当前是哪种状态**、
 * **渲染该渲染的那一份内容**。自己画一套的后果是六种反馈态在这一页永远缺几种。
 *
 * ## ⚠️ 一次只挂载一份内容
 *
 * 选主机与资源磁贴是 `v-if / v-else` 关系，不是同时渲染——
 * 两份都在 DOM 里时，主机列表与磁贴列表会互相影响测量，
 * 也让「这一页到底显示了什么」在调试时说不清。
 */

/**
 * 主机连接方式的 i18n key（显式登记，不在模板里拼）。
 *
 * ⚠️ 键名写成**字面量联合**而不是 `Record<string, string>`：
 * 后者带字符串索引签名，取值会被推成 `string | undefined`，
 * `t()` 随即报「参数可能是 undefined」。
 */
const HOST_CONNECTION_KEY: Record<'socket' | 'tcp' | 'agent', string> = {
  socket: 'mobile.hosts.connectionType.socket',
  tcp: 'mobile.hosts.connectionType.tcp',
  agent: 'mobile.hosts.connectionType.agent'
}

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const hosts = useHostStore()

const search = ref('')
/** 主机列表的观测时刻（离线横幅要写「最后已知状态是什么时候」）。 */
const observedAt = ref('')

const hostId = computed(() => (typeof route.params.hostId === 'string' ? route.params.hostId : ''))
/** 当前是否在主机作用域。 */
const hostScope = computed(() => hostId.value !== '')
const currentHost = computed(() => hosts.currentHost)

/** 可见主机（按搜索关键字过滤）。 */
const visibleHosts = computed(() => {
  const term = search.value.trim().toLowerCase()
  return hosts.navigationHosts.filter((host) => !term || host.name.toLowerCase().includes(term))
})

async function loadHosts(): Promise<void> {
  await hosts.loadNavigationHosts()
  if (!hosts.navigationError) observedAt.value = formatTime(new Date().toISOString())
}

watch(
  () => route.name,
  (name) => {
    if (name === 'mobile-resources' || name === 'host-resources') void loadHosts()
  },
  { immediate: true }
)

/**
 * 反馈态（六态）。
 *
 * - **全局作用域**：加载中 / 请求失败 / 一台主机都没有 / 搜索没命中；
 * - **主机作用域**：这台主机不在可见列表里（没权限）/ 它离线了。
 *
 * ⚠️ **离线不是「什么都没有」**：资源入口在主机离线时仍然点得进去
 * （每个资源页自己会显示离线态），所以离线走**横幅**而不是整页替换，
 * 入口不能因此消失。
 */
const state = computed<MobileStateKind | undefined>(() => {
  if (hostScope.value) {
    if (!currentHost.value) return 'forbidden'
    if (currentHost.value.status === 'offline') return 'offline'
    return undefined
  }

  if (hosts.navigationLoading) return 'loading'
  if (hosts.navigationError) return 'error'
  if (!hosts.navigationHosts.length) return 'empty'
  if (search.value.trim() && !visibleHosts.value.length) return 'no-match'
  return undefined
})

/** 反馈态的出口：每一种都有一条走得通的路。 */
const stateAction = computed(() => {
  if (state.value === 'no-match') {
    return {
      label: t('mobile.common.clearFilters'),
      icon: 'i-carbon-filter-remove',
      run: () => {
        search.value = ''
      }
    }
  }

  if (state.value === 'empty') {
    return { label: t('common.refresh'), icon: 'i-carbon-renew', run: loadHosts }
  }

  if (state.value === 'forbidden') {
    return {
      label: t('mobile.common.backToOverview'),
      icon: 'i-carbon-arrow-left',
      run: () => {
        void router.push('/overview')
      }
    }
  }

  return undefined
})

/** 次出口：没权限或没有主机时，回总览是唯一走得通的路。 */
const stateSecondaryAction = computed(() => {
  if (state.value !== 'empty' && state.value !== 'forbidden') return undefined

  return {
    label: t('mobile.common.backToOverview'),
    icon: 'i-carbon-arrow-left',
    run: () => {
      void router.push('/overview')
    }
  }
})

const title = computed(() => (hostScope.value ? t('mobile.resources') : t('mobile.chooseHost')))

const totalLabel = computed(() => {
  if (hostScope.value) {
    // 命中数在这一页指的是**资源类别数**——这一页列的就是这几类入口。
    return t('mobile.containers.results', { count: mobileResourceEntries.length })
  }

  return t('mobile.hosts.summary', {
    total: hosts.navigationHosts.length,
    offline: hosts.navigationHosts.filter((host) => host.status === 'offline').length
  })
})

/**
 * 页面级动作（进页头的 `⋯`）。
 *
 * ⚠️ 页面上**只留这一个入口**：手机上把「切换主机」摊成常驻按钮，
 * 会把资源磁贴的首屏位置吃掉，而「换主机」是一次性动作。
 */
const pageActions = computed(() => {
  if (hostScope.value) {
    return [
      {
        label: t('mobile.switchHost'),
        icon: 'i-carbon-data-center',
        run: () => {
          void router.push({ name: 'mobile-resources' })
        }
      }
    ]
  }

  return [{ label: t('common.refresh'), icon: 'i-carbon-renew', run: loadHosts }]
})

/**
 * 资源磁贴上的计数。
 *
 * ⚠️ 编排**没有**计数项：后端不统计 Compose 项目数，
 * 给它编一个「0」等于在说「这台机器上没有任何编排」——那是假的。
 */
const countLabels = computed<Record<string, string>>(() => {
  const counts = currentHost.value?.counts
  const labels: Record<string, string> = {}
  if (!counts) return labels

  labels['host-containers'] = t('mobile.containers.results', { count: counts.containers })
  labels['host-images'] = t('mobile.containers.results', { count: counts.images })
  labels['host-volumes'] = t('mobile.containers.results', { count: counts.volumes })
  labels['host-networks'] = t('mobile.containers.results', { count: counts.networks })
  return labels
})

function openResource(routeName: string): void {
  void router.push({ name: routeName, params: { hostId: hostId.value } })
}

function openHost(hostIdValue: string): void {
  void router.push(mobileHostTarget(hostIdValue, route.query.list))
}

/** 筛选面板「应用」后回调（第一个参数是搜索文本）。 */
function onApply(searchText: string): void {
  search.value = searchText
}
</script>

<template>
  <MobileResourceList
    :title="title"
    :total-label="totalLabel"
    :actions="pageActions"
    :search="hostScope ? undefined : search"
    :search-placeholder="t('mobile.searchHosts')"
    :loading="hosts.navigationLoading && !hostScope"
    :error="hostScope ? null : hosts.navigationError"
    :state="state"
    :observed-at="observedAt"
    :state-action="stateAction"
    :state-secondary-action="stateSecondaryAction"
    @apply="onApply"
  >
    <!-- 主机作用域：当前主机 + 资源入口磁贴。 -->
    <template v-if="hostScope">
      <div v-if="currentHost" class="app-card flex items-center justify-between gap-3 p-3">
        <div class="min-w-0">
          <div class="text-xs text-content-muted">{{ t('mobile.currentHost') }}</div>
          <div class="break-all font-semibold">{{ currentHost.name }}</div>
        </div>
        <span
          class="shrink-0 rounded-full px-2 py-0.5 text-xs"
          :class="HOST_TONE_CHIP[hostTone(currentHost.status)]"
        >
          {{ t(HOST_TONE_LABEL_KEY[hostTone(currentHost.status)]) }}
        </span>
      </div>

      <MobileResourceCard
        v-for="entry in mobileResourceEntries"
        :key="entry.route"
        :title="t(entry.titleKey)"
        :actions="[]"
        @activate="openResource(entry.route)"
      >
        <template #badge>
          <span :class="entry.icon" class="text-brand-500 text-xl leading-none" aria-hidden="true" />
        </template>
        <span v-if="countLabels[entry.route]">{{ countLabels[entry.route] }}</span>
      </MobileResourceCard>
    </template>

    <!-- 全局作用域：选一台主机。 -->
    <template v-else>
      <MobileResourceCard
        v-for="host in visibleHosts"
        :key="host.id"
        :title="host.name"
        :actions="[]"
        @activate="openHost(host.id)"
      >
        <template #badge>
          <span
            class="rounded-full px-2 py-0.5 text-xs"
            :class="HOST_TONE_CHIP[hostTone(host.status)]"
          >
            {{ t(HOST_TONE_LABEL_KEY[hostTone(host.status)]) }}
          </span>
        </template>
        <span>{{ t(HOST_CONNECTION_KEY[host.type]) }}</span>
      </MobileResourceCard>
    </template>
  </MobileResourceList>
</template>
