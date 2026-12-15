<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { mobileActivityTabs } from '@/utils/mobile-navigation'

/**
 * 「动态」区的三个子页标签（手机端）。
 *
 * ## 为什么它待在**内容区**而不是全局页头
 *
 * 早先这三个子页的顶部是一条**全局吸顶条**：`text-lg` 的「动态」二字 + 一排标签。
 * 而其它手机页（概览 / 管理 / 资源 / 容器）的标题都是**内容区里的大标题**
 * （`text-xl`，随页面一起滚走）——于是动态区看起来像另一个产品：
 * 多一条别的页都没有的玻璃条，还把大标题挤到下面。
 * 现在标签行下沉到标题下方，三个子页与其它页**同一种顶部语言**。
 *
 * ## 权限过滤
 *
 * 审计要 `audit.read`（内置 `auditor` 角色只有这一项）。
 * 少了过滤，标签页会指向一个会被路由守卫弹回总览的入口。
 */
const { t } = useI18n()
const route = useRoute()
const auth = useAuthStore()

const tabs = computed(() =>
  mobileActivityTabs
    .filter((tab) => !tab.permission || auth.hasPermission(tab.permission))
    .map((tab) => ({ name: tab.route, title: t(tab.titleKey) }))
)
</script>

<template>
  <nav class="mobile-activity-tabs" :aria-label="t('mobile.activity')">
    <RouterLink
      v-for="tab in tabs"
      :key="tab.name"
      :to="{ name: tab.name }"
      class="mobile-activity-tabs__item"
      :aria-current="route.name === tab.name ? 'page' : undefined"
    >
      {{ tab.title }}
    </RouterLink>
  </nav>
</template>

<style scoped>
/**
 * 标签行：横滑，**每个标签 ≥ 44px 高**（触控目标下限）。
 *
 * ⚠️ 不用等分网格：英文标签（Notifications / Audit Logs / Recent Logs）
 * 在 320px 视口下等分会挤到换行；横滑 + 不换行是唯一不会撑破页面的做法。
 */
.mobile-activity-tabs {
  display: flex;
  gap: .25rem;
  overflow-x: auto;
  scrollbar-width: none;
}

.mobile-activity-tabs::-webkit-scrollbar {
  display: none;
}

.mobile-activity-tabs__item {
  flex: none;
  display: flex;
  align-items: center;
  min-height: 44px;
  padding-inline: .75rem;
  font-size: .875rem;
  color: rgb(var(--text-body));
  text-decoration: none;
  border-block-end: 2px solid transparent;
  transition: color .15s ease, border-color .15s ease;
}

.mobile-activity-tabs__item[aria-current="page"] {
  color: var(--el-color-primary);
  font-weight: 600;
  border-block-end-color: rgb(var(--brand-500));
}
</style>
