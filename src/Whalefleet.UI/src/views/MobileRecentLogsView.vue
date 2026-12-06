<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileActivityTabs from '@/components/common/MobileActivityTabs.vue'
import type { MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import { readRecentContainerLogs } from '@/utils/mobile-navigation'

/**
 * 手机端「动态 → 最近容器日志」子页。
 *
 * ## 这份清单存在哪
 *
 * 会话内（`sessionStorage`），不是服务端数据：
 * 「我刚看过哪些容器的日志」是**个人的、临时的**行为痕迹，
 * 落库会变成一份没人维护的历史表。换标签页就清空，正好符合「最近」的语义。
 *
 * 记录由容器日志页写入（见 `utils/mobile-navigation.ts` 的 `updateRecentContainerLogs`），
 * 这一页只负责读。
 *
 * ## 为什么每次进来都重新读
 *
 * 清单在 `sessionStorage` 里，页面不会因为它变化而重渲染；
 * 但用户可能刚从某个容器日志页回来（那条记录是**回来之后**才写进去的）。
 * 因此挂载时重读一次，而不是在 setup 里读一次就信它。
 */

type RecentEntry = ReturnType<typeof readRecentContainerLogs>[number]

const { t } = useI18n()
const router = useRouter()
const auth = useAuthStore()

const entries = ref<RecentEntry[]>([])

function refresh(): void {
  entries.value = readRecentContainerLogs(auth.user?.id)
}

onMounted(refresh)

/** 一条都还没有 = 空态，给「去资源里选一个容器」这个出口。 */
const state = computed<MobileStateKind | undefined>(() =>
  entries.value.length ? undefined : 'empty'
)

const stateAction = computed(() =>
  state.value === 'empty'
    ? {
        label: t('mobile.chooseContainer'),
        icon: 'i-carbon-cube',
        run: () => {
          void router.push({ name: 'mobile-resources' })
        }
      }
    : undefined
)

function open(entry: RecentEntry): void {
  void router.push({
    name: 'host-container-logs',
    params: { hostId: entry.hostId, id: entry.id }
  })
}
</script>

<template>
  <MobileResourceList
    :title="t('mobile.recentLogs')"
    :total-label="t('mobile.containers.results', { count: entries.length })"
    :actions="[]"
    :state="state"
    :state-action="stateAction"
  >
    <!-- 「动态」区的三个子页标签：标题正下方，与其它手机页同一种顶部语言。 -->
    <template #below-heading>
      <MobileActivityTabs />
    </template>

    <MobileResourceCard
      v-for="entry in entries"
      :key="`${entry.hostId}/${entry.id}`"
      :title="entry.name"
      :actions="[]"
      @activate="open(entry)"
    >
      <template #badge>
        <span class="i-carbon-terminal text-brand-500 text-xl leading-none" aria-hidden="true" />
      </template>
      <span>{{ entry.hostId }}</span>
    </MobileResourceCard>
  </MobileResourceList>
</template>
