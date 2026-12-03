<script setup lang="ts">
import { computed, inject } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useHostStore } from '@/stores/host'
import { resourceBreadcrumbKey } from '@/composables/useResourceBreadcrumb'
import { buildCrumbs, type Crumb } from '@/utils/breadcrumbs'

/**
 * 顶栏面包屑：**自动从路由 meta 派生**，各页面不需要自己维护。
 *
 * 层级规则见 `utils/breadcrumbs.ts`（纯函数，已被单测覆盖）——
 * 主机作用域会带上主机名一段，既是「我在哪台机器上」的提示，也是回主机概览的入口。
 */

const route = useRoute()
const { t } = useI18n()
const host = useHostStore()

const resourceBreadcrumb = inject(resourceBreadcrumbKey, null)
const containerPages = new Set(['host-container-logs', 'host-container-terminal', 'host-container-files'])

const resourceParent = computed<Crumb | null>(() => {
  const resource = resourceBreadcrumb?.value
  if (!resource || resource.path !== route.path) return null

  const to =
    typeof route.name === 'string' && containerPages.has(route.name)
      ? { name: 'host-container-inspect', params: { hostId: route.params.hostId, id: route.params.id } }
      : undefined
  return { key: 'resource', label: resource.name, to }
})

const crumbs = computed(() =>
  buildCrumbs({
    titleKey: route.meta?.title,
    isHostScope: route.meta?.scope === 'host',
    currentHost: host.currentHost,
    parent: resourceParent.value,
    t: (key: string) => t(key)
  })
)
</script>

<template>
  <el-breadcrumb class="app-breadcrumb whitespace-nowrap" separator="/">
    <el-breadcrumb-item
      v-for="(crumb, index) in crumbs"
      :key="crumb.key"
      :class="{ 'app-breadcrumb__resource': crumb.key === 'resource' }"
      :to="index < crumbs.length - 1 ? crumb.to : undefined"
    >
      <span :title="crumb.label">{{ crumb.label }}</span>
    </el-breadcrumb-item>
  </el-breadcrumb>
</template>

<style scoped>
.app-breadcrumb {
  display: flex;
  flex-wrap: nowrap;
  min-width: 0;
}

.app-breadcrumb :deep(.el-breadcrumb__item) {
  flex: 0 0 auto;
}

.app-breadcrumb :deep(.app-breadcrumb__resource) {
  display: flex;
  flex: 0 1 auto;
  min-width: 0;
}

.app-breadcrumb__resource :deep(.el-breadcrumb__inner) {
  display: block;
  min-width: 0;
  max-width: 18ch;
  overflow: hidden;
  text-overflow: ellipsis;
}
</style>
