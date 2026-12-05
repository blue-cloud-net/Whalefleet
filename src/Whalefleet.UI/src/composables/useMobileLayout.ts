import { onScopeDispose, readonly, shallowRef } from 'vue'
import { MOBILE_MEDIA_QUERY } from '@/utils/mobile-breakpoint'

/**
 * 是否处于手机布局。
 *
 * ⚠️ **首帧同步决定**：`matchMedia` 的初值是同步可读的，
 * 所以首帧就能知道该渲染手机版还是桌面版，不会「先渲染桌面版再跳成手机版」
 * （那一下闪动在列表页会表现为 1000 行表格先渲染一遍再被替换掉）。
 *
 * 判定条件只有一个出处：`MOBILE_MEDIA_QUERY`（见 `utils/mobile-breakpoint.ts`）。
 * **不要在这里另写一份媒体查询** —— CSS 侧（UnoCSS 的 `mobile:` 变体与
 * `styles/main.css` 的窄屏块）用的是同一个字符串，
 * 两边不一致就会出现「手机壳套桌面 CSS」。
 */
export function useMobileLayout() {
  const media = typeof window === 'undefined'
    ? undefined
    : window.matchMedia?.(MOBILE_MEDIA_QUERY)
  const matches = shallowRef(media?.matches ?? false)

  function onChange(event: MediaQueryListEvent) {
    matches.value = event.matches
  }

  media?.addEventListener?.('change', onChange)
  onScopeDispose(() => media?.removeEventListener?.('change', onChange))

  return readonly(matches)
}
