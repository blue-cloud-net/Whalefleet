<script setup lang="ts">
withDefaults(defineProps<{ size?: number | string }>(), { size: 24 })

const logoUrl = `${import.meta.env.BASE_URL}app-logo.png`
</script>

<template>
  <img
    :src="logoUrl"
    :width="size"
    :height="size"
    class="inline-block shrink-0 rounded-[22%]"
    alt=""
  />
</template>
