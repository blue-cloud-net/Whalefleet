<script setup lang="ts">
export interface MobileResourceAction {
  label: string
  run: () => void | Promise<void>
  disabled?: boolean
  danger?: boolean
}

defineProps<{
  label: string
  actions: MobileResourceAction[]
}>()
</script>

<template>
  <el-dropdown trigger="click" placement="bottom-end">
    <button type="button" class="resource-menu-button" :aria-label="label">
      <span class="i-carbon-overflow-menu-vertical text-lg" aria-hidden="true" />
    </button>
    <template #dropdown>
      <el-dropdown-menu>
        <el-dropdown-item
          v-for="item in actions"
          :key="item.label"
          :disabled="item.disabled"
          :class="{ 'text-status-down': item.danger }"
          @click="item.run()"
        >
          {{ item.label }}
        </el-dropdown-item>
      </el-dropdown-menu>
    </template>
  </el-dropdown>
</template>

<style scoped>
.resource-menu-button {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--text-muted));
}
.resource-menu-button:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
  outline-offset: 2px;
}
</style>
