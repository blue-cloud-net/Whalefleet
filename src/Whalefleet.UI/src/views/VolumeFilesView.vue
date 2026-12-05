<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import FileBrowser from '@/components/business/FileBrowser.vue'
import { useAuthStore } from '@/stores/auth'

/**
 * 数据卷文件浏览页（0.14.0；0.20.0 补手机形态）。
 *
 * ## 卷没有「文件接口」
 * Docker 只给容器提供 `/archive`，卷只能靠**临时挂载**——后端为此创建一次性
 * 辅助容器（带专属标签，用完立即删除）。因此这一页的每次列举 / 下载
 * 都比容器内浏览多一次容器创建开销，**大目录请优先走容器路径**。
 *
 * ## 辅助镜像按需拉取
 * 镜像不存在时首次浏览会很慢（要拉一个小镜像）。界面不做额外提示：
 * 拉取是**一次性的**，之后再进就快了。
 *
 * ## 手机形态
 * - 沿用**既有路由**（`hosts/:hostId/volumes/:name/files`），不新开一条；
 * - 页头自带「返回卷列表」：这一页是卷列表的下钻，退出必须回到卷列表，
 *   而不是掉回资源页（底栏那条路径由 `mobileResourceParent` 兜着）；
 * - **底栏隐藏**：文件浏览要占满整屏，底栏只是干扰；
 * - 目录条目与路径条的排布由 `FileBrowser` 自己负责（它有手机分支）。
 */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const auth = useAuthStore()

const hostId = computed(() => String(route.params.hostId ?? ''))
const volumeName = computed(() => String(route.params.name ?? ''))
const allowWrite = ref(auth.hasPermission('volume.write'))

const mobile = useMobileLayout()
/** 手机上浏览文件时隐藏底栏：这一页要的是整屏。 */
useHideMobileBottomBar(() => mobile.value)

/** 回卷列表。 */
function backToList(): void {
  void router.push({ name: 'host-volumes', params: { hostId: hostId.value } })
}
</script>

<template>
  <div class="app-page">
    <!-- 手机页头：返回 + 标题 + 当前主机。桌面用统一的 PageHeader。 -->
    <header v-if="mobile" class="mb-3 flex items-center gap-2">
      <button type="button" class="volume-files-back" @click="backToList">
        <span class="i-carbon-chevron-left" aria-hidden="true" />{{ t('nav.volumes') }}
      </button>

      <div class="min-w-0 flex-1">
        <p class="app-truncate text-sm font-semibold text-content-strong">
          {{ t('fileBrowser.volume.title') }} · {{ volumeName }}
        </p>
        <p class="app-truncate text-xs text-content-muted">{{ hostId }}</p>
      </div>
    </header>

    <PageHeader
      v-else
      icon="i-carbon-folder"
      :title="t('fileBrowser.volume.title')"
      :resource-name="volumeName"
      :title-tip="t('fileBrowser.volume.helperHint')"
    >
      <template #actions>
        <el-button @click="backToList">{{ t('nav.volumes') }}</el-button>
      </template>
    </PageHeader>

    <!-- 手机上不留卡片外框：路径条与条目列表本身就是内容，外框只会多一圈边框。 -->
    <SectionCard v-if="!mobile">
      <FileBrowser
        :host-id="hostId"
        kind="volume"
        :target="volumeName"
        :allow-write="allowWrite"
      />
    </SectionCard>

    <FileBrowser
      v-else
      :host-id="hostId"
      kind="volume"
      :target="volumeName"
      :allow-write="allowWrite"
    />
  </div>
</template>

<style scoped>
/* 返回按钮：触控目标 ≥ 44px，与设计稿的页头返回一致。 */
.volume-files-back {
  display: inline-flex;
  min-height: 44px;
  align-items: center;
  gap: 0.25rem;
  padding-inline: 0.375rem;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: rgb(var(--text-body));
  font: inherit;
  font-size: 0.875rem;
}
</style>
