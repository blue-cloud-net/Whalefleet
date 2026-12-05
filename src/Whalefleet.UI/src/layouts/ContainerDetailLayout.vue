<script setup lang="ts">
import { computed, defineAsyncComponent, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { provideContainerDetailActions, useContainerIdentity } from '@/composables/useContainerIdentity'
import { resolveContainerReturn } from '@/composables/useContainerListReturn'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import { useAuthStore } from '@/stores/auth'
import { clearContainerListSource } from '@/utils/container-list-source'
import { mobileHostTarget } from '@/utils/mobile-navigation'
import ContainerStatusBadge from '@/components/business/ContainerStatusBadge.vue'

/**
 * 容器详情**壳**（0.20.0 移动端适配）。
 *
 * ## 它负责什么
 * - **一个共用页头**：返回 + 容器名 + 「⋯」菜单，副行给主机与状态；
 * - **四个标签**：概览 / 日志 / 终端 / 文件，各自是独立路由（前进 / 后退可用，
 *   刷新与分享链接直接落在当前标签）；
 * - **没有底栏**：详情是全屏任务页，底栏（概览 / 资源 / 动态 / 管理）与它无关；
 * - **返回要恢复来源**：从容器列表点进来时回到那个列表（连同查询、页码与滚动锚点）。
 *
 * ## 为什么终端要单独处理
 * 终端是**长时间的双向会话**：切到别的标签再切回来，会话必须还在。
 * 因此它用 `v-show` 而不是 `v-if` 挂在壳里（`terminalMounted` 一旦为真就不再摘掉），
 * 且**不**走 `RouterView`（那会随路由切换被卸载）。
 */
const TerminalView = defineAsyncComponent(() => import('@/views/ContainerTerminalView.vue'))

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()
const mobile = useMobileLayout()

const hostId = computed(() => String(route.params.hostId ?? ''))
const id = computed(() => String(route.params.id ?? ''))

/**
 * 壳的身份只在手机端用（桌面端的页头由详情页自己出）。
 * 关掉即省掉一次 `inspect` 请求——桌面上壳与详情页会各查一次。
 */
const identity = useContainerIdentity(hostId, id, mobile)

const isTerminal = computed(() => route.name === 'host-container-terminal')
const terminalMounted = ref(false)

watch(isTerminal, (active) => {
  if (active || !mobile.value) terminalMounted.value = active
}, { immediate: true })

/** 详情是全屏任务页：底栏在这里没有意义，藏掉它。 */
useHideMobileBottomBar(() => mobile.value)

/** 页头「⋯」菜单：条目由当前子页面登记（见 `useRegisterContainerDetailActions`）。 */
const actionSlot = provideContainerDetailActions()
const actions = computed(() => actionSlot.actions.value)

/**
 * 返回来源列表。
 *
 * - 从容器列表点进来的 → 回那个列表（查询条件、页码、滚动锚点都由列表页恢复）；
 * - 深链打开 / 从「动态」跳过来的 → 回**这个容器所属主机**的容器列表。
 */
function goBack(): void {
  void router.push(resolveContainerReturn(route, auth.user?.id, hostId.value))
}

/**
 * 主机切换：按目标主机与资源类别构造路由。
 *
 * ⚠️ 容器 ID 是**某台主机上的**资源，换主机后同一个 ID 大概率不存在——
 * 留在原路由上只会看到一个 404。因此这里把用户送到新主机的容器列表，
 * 并清掉属于旧主机的来源记录（否则返回时会跳回旧主机的列表）。
 */
watch(hostId, (next, previous) => {
  if (!previous || next === previous) return

  clearContainerListSource()
  void router.replace(mobileHostTarget(next, 'host-containers'))
})

const tabs = [
  { name: 'host-container-inspect', title: 'mobile.overview' },
  { name: 'host-container-logs', title: 'mobile.logs' },
  { name: 'host-container-terminal', title: 'mobile.terminal' },
  { name: 'host-container-files', title: 'mobile.files' }
]
</script>

<template>
  <div :class="{ 'mobile-container-detail': mobile }">
    <!--
      手机端的**共用页头**：返回 + 容器名 + 一个「⋯」，副行给主机与状态。

      ⚠️ 页头只有三个可点的东西：返回、标签、「⋯」。
      动作全在「⋯」里——平铺一排按钮在手机上会把容器名挤没。
    -->
    <header v-if="mobile" class="mobile-detail-header">
      <div class="mobile-detail-bar">
        <button type="button" class="mobile-detail-back" @click="goBack">
          <span class="i-carbon-chevron-left" aria-hidden="true" />
          <span>{{ t('mobile.containerDetail.back') }}</span>
        </button>

        <div class="mobile-detail-titles">
          <h1 class="mobile-detail-title" :title="identity?.name ?? id">
            {{ identity?.name ?? id }}
          </h1>
          <p class="mobile-detail-subtitle">
            <span class="truncate">{{ hostId }}</span>
            <span aria-hidden="true">·</span>
            <ContainerStatusBadge :status="identity?.status" :health="identity?.health" />
          </p>
        </div>

        <!--
          「⋯」菜单：条目由当前子页面登记。

          ⚠️ **触发器必须是根为单一元素的 `<button>`**：
          EP 的 `el-dropdown` 用 `ElOnlyChild` 取插槽第一个节点并挂 forwardRef 指令，
          组件是多根 fragment 时指令挂不上去 ⇒ **菜单永远点不开**（且无任何报错）。
        -->
        <el-dropdown v-if="actions.length" trigger="click" placement="bottom-end">
          <button
            type="button"
            class="mobile-detail-more"
            :aria-label="t('mobile.containerDetail.more')"
          >
            <el-tooltip
              :content="t('mobile.containerDetail.more')"
              placement="bottom"
              :show-after="400"
            >
              <span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" />
            </el-tooltip>
          </button>

          <template #dropdown>
            <el-dropdown-menu>
              <el-dropdown-item
                v-for="action in actions"
                :key="action.label"
                :disabled="action.disabled"
                :divided="action.divided"
                :class="{ 'text-status-down': action.danger }"
                @click="action.run()"
              >
                <span
                  v-if="action.icon"
                  class="mobile-detail-action-icon"
                  :class="action.icon"
                  aria-hidden="true"
                />
                <span>{{ action.label }}</span>
                <!--
                  禁用原因**跟着菜单项显示**：置灰但仍可读，
                  否则用户只知道「点不动」，不知道要先把容器启动起来。
                -->
                <span
                  v-if="action.disabled && action.disabledReason"
                  class="mobile-detail-action-reason"
                >
                  {{ action.disabledReason }}
                </span>
              </el-dropdown-item>
            </el-dropdown-menu>
          </template>
        </el-dropdown>
      </div>

      <nav class="mobile-detail-tabs" :aria-label="t('mobile.containerDetail.tabs')">
        <RouterLink v-for="tab in tabs" :key="tab.name" :to="{ name: tab.name, params: { hostId, id } }">
          {{ t(tab.title) }}
        </RouterLink>
      </nav>
    </header>

    <TerminalView v-if="terminalMounted" v-show="isTerminal" :active="isTerminal" :embedded="mobile" />
    <RouterView v-if="!isTerminal" />
  </div>
</template>

<style scoped>
/*
 * 页头是**吸顶**的：日志与配置都是长内容，
 * 滚下去之后仍要能看到「这是哪个容器」和返回按钮。
 */
.mobile-detail-header {
  position: sticky;
  top: 0;
  z-index: 20;
  margin-block-end: .75rem;
  background: var(--surface-page);
}

.mobile-detail-bar {
  display: grid;
  grid-template-columns: auto minmax(0, 1fr) auto;
  align-items: center;
  gap: .5rem;
  padding-block: .25rem;
}

/* 返回按钮：触控目标不低于 44px */
.mobile-detail-back {
  display: inline-flex;
  align-items: center;
  gap: .125rem;
  min-height: 44px;
  padding-inline: .25rem;
  color: rgb(var(--text-body));
  font-size: .875rem;
  white-space: nowrap;
}

.mobile-detail-titles {
  min-width: 0;
}

.mobile-detail-title {
  margin: 0;
  overflow: hidden;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  font-weight: 650;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.mobile-detail-subtitle {
  display: flex;
  align-items: center;
  gap: .375rem;
  min-width: 0;
  margin: 0;
  color: rgb(var(--text-muted));
  font-size: .75rem;
}

.mobile-detail-more {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  flex: none;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--text-muted));
  font-size: 1.125rem;
}

.mobile-detail-more:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
  outline-offset: 2px;
}

/* 菜单项：图标 + 文字，整行可点，高度不低于 44px */
.mobile-detail-action-icon {
  margin-inline-end: 10px;
  color: rgb(var(--text-muted));
  font-size: 1.0625rem;
}

.text-status-down .mobile-detail-action-icon {
  color: currentColor;
}

.mobile-detail-action-reason {
  margin-inline-start: .5rem;
  color: rgb(var(--text-faint));
  font-size: .75rem;
}

.mobile-detail-tabs {
  display: grid;
  grid-template-columns: repeat(4, minmax(0, 1fr));
  background: var(--surface-card);
  border-block-end: 1px solid var(--border-subtle);
}

.mobile-detail-tabs a {
  min-height: 44px;
  display: grid;
  place-items: center;
  color: rgb(var(--text-body));
  font-size: .875rem;
  text-decoration: none;
}

.mobile-detail-tabs a[aria-current="page"] {
  color: var(--el-color-primary);
  box-shadow: inset 0 -2px rgb(var(--brand-500));
  font-weight: 650;
}
</style>
