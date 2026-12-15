/**
 * 手机布局的**唯一判定来源**。
 *
 * ## 为什么必须只有一个来源
 *
 * 设计规范（`docs/v0.20.0/mobile-design.md`）写的是：
 * 「视口小于 640 CSS px 时使用手机布局。主指针为粗指针且视口小于 1024 CSS px 时也使用手机布局，
 * 用**同一个媒体查询**驱动 CSS 和 `useMediaQuery`。」
 *
 * 「同一个媒体查询」不是修辞，是**正确性要求**：JS 决定「渲染哪一套组件」，
 * CSS 决定「这一套组件长什么样」。两边一旦不是同一个条件，就会出现
 * **手机壳套桌面 CSS** 的状态——最典型的是**手机横屏**：
 * iPhone 横屏宽 932 CSS px、粗指针 ⇒ JS 走手机布局，
 * 而只写 `max-width: 639px` 的 CSS 规则不生效 ⇒
 * 页头操作区拿到桌面那套「不许压缩」的规则 ⇒ **横向溢出**。
 * 而「零页面级横向溢出」是 0.20.0 的硬验收项。
 *
 * ## 三个地方必须逐字一致
 *
 * 1. 本文件的 `MOBILE_MEDIA_QUERY`（JS 侧，喂给 `window.matchMedia`）；
 * 2. `uno.config.ts` 里的 `mobile:` 变体（CSS 侧，喂给 UnoCSS）；
 * 3. `styles/main.css` 里那段全局窄屏规则（CSS 侧，手写媒体查询）。
 *
 * 守卫测试 `tests/mobile-breakpoint.spec.ts` 会逐字比对这三处，
 * 少改一处就红。
 *
 * ## 为什么是「≤639」而不是「<640」
 *
 * CSS 的 `max-width: 640px` 是**包含** 640 的，而 JS 的 `width < 640px` 不包含。
 * 验收口径是「639 ↔ 640 切换」，所以统一取 **≤639**（桌面从 640 起）。
 */

/**
 * 手机布局的媒体查询。
 *
 * - 窄屏（任何指针）：`≤ 639px`
 * - 粗指针设备（手机横屏、平板）：`≤ 1023px`
 */
export const MOBILE_MEDIA_QUERY = '(max-width: 639px), (pointer: coarse) and (max-width: 1023px)'

/**
 * 桌面布局的媒体查询（= 手机布局的补集）。
 *
 * ⚠️ **不要手写 `min-width: 640px` 当桌面**：那是「≥640 且主指针是精细指针」
 * 或「≥1024」的并集，与 `MOBILE_MEDIA_QUERY` 的补集并不等价。
 * 桌面侧一律用 `desktop:` 变体。
 */
export const DESKTOP_MEDIA_QUERY = '(min-width: 640px) and (pointer: fine), (min-width: 1024px)'
