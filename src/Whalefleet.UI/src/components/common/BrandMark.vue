<script setup lang="ts">
import { BRAND_BADGE_PATH, BRAND_VIEWBOX, BRAND_WHALE_PATH, BRAND_W_PATH } from '@/utils/brand-mark'

/**
 * Whalefleet 品牌标。
 *
 * ## 为什么是一个组件而不是各处内联 SVG
 * 品牌位有三处（顶栏、登录页，以及将来的邮件/文档模板），路径数据有 7KB。
 * 复制三份意味着改一次造型要改三个地方——而路径一旦抄错，症状是
 * 「某个页面少了一块鲸」，极难联想到是内联 SVG 抄错了。
 *
 * ## 颜色怎么来的
 * 底板用 `fill="currentColor"`，颜色由组件根节点的 `text-brand-500` 决定。
 * `--brand-500` 是**主题令牌**（蓝 64 158 255 / 绿 103 194 58 / 紫 122 64 184），
 * 所以切主题时徽章底色自动跟着变，**不需要为三个主题各画一版图标**。
 *
 * 鲸身是纯白 `#fff`，体内 W 是**真镂空**（`fill-rule="evenodd"` + W 作为第二个子路径），
 * 所以 W 透出的是底板颜色——底色变主题色时 W 跟着一起变，不会出现「W 还是旧的深蓝」。
 *
 * ⚠️ **别给鲸身加 `text-white` 之类的类**：鲸身的白是写死的 `#ffffff`，
 * 与主题无关；只有底板跟随主题。
 */
withDefaults(defineProps<{ size?: number | string }>(), { size: 24 })

/** 鲸体 + 体内 W 合并成一条路径：evenodd 让 W 成为挖空 */
const whaleWithCutout = `${BRAND_WHALE_PATH} ${BRAND_W_PATH}`
</script>

<template>
  <svg
    xmlns="http://www.w3.org/2000/svg"
    :viewBox="BRAND_VIEWBOX"
    :width="size"
    :height="size"
    class="inline-block shrink-0 text-brand-500"
    aria-hidden="true"
    focusable="false"
  >
    <!-- 徽章底板：跟随主题色 -->
    <path :d="BRAND_BADGE_PATH" fill="currentColor" />
    <!-- 鲸身（白）+ 体内 W（镂空，透出底板色） -->
    <path :d="whaleWithCutout" fill="#ffffff" fill-rule="evenodd" />
  </svg>
</template>
