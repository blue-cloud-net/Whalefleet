<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import UserMenu from '@/layouts/UserMenu.vue'
import ThemeSwitcher from '@/components/common/ThemeSwitcher.vue'

const auth = useAuthStore()
const router = useRouter()
const { t } = useI18n()
const links = computed(() => router.options.routes
  .find((item) => item.path === '/')?.children
  ?.filter(({ meta, name }) => name === 'settings' || (
    name !== 'audit' && meta?.group === 'manage' &&
    (!meta.requiresAdmin || auth.isAdmin) &&
    (!meta.requiresPermission || auth.hasPermission(meta.requiresPermission))
  )) ?? [])
</script>

<template>
  <section class="grid gap-3">
    <div class="flex items-center justify-between gap-2">
      <h1 class="text-xl font-semibold">{{ t('mobile.manage') }}</h1>
      <div class="flex items-center gap-2">
        <ThemeSwitcher />
        <UserMenu />
      </div>
    </div>
    <RouterLink
      v-for="link in links"
      :key="link.path"
      :to="{ name: link.name }"
      class="app-card min-h-11 flex items-center gap-3 px-3 text-content-body"
    >
      <span aria-hidden="true" :class="link.meta?.icon" />{{ t(String(link.meta?.title)) }}
    </RouterLink>
  </section>
</template>
