import { describe, expect, it } from 'vitest'
import { readFileSync, readdirSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'
import { effectScope } from 'vue'
import { MOBILE_MEDIA_QUERY, DESKTOP_MEDIA_QUERY } from '../src/utils/mobile-breakpoint'
import { useMobileLayout } from '../src/composables/useMobileLayout'

/**
 * 手机布局断点的**单一来源**守卫。
 *
 * ## 为什么必须守它
 *
 * 设计规范（`docs/v0.20.0-mobile-design.md`）写的是：
 * 「视口小于 640 CSS px 时使用手机布局。主指针为粗指针且视口小于 1024 CSS px 时也使用手机布局，
 * 用**同一个媒体查询**驱动 CSS 和 `useMediaQuery`。」
 *
 * 「同一个媒体查询」不是修辞，是**正确性要求**：
 * JS 决定「渲染哪一套组件」，CSS 决定「这一套组件长什么样」。
 * 两边一旦不是同一个条件，就会出现 **手机壳套桌面 CSS**——
 * 最典型的是**手机横屏**：iPhone 横屏宽 932 CSS px、主指针是粗指针，
 * JS 走手机布局，而只写 `max-width: 639px` 的 CSS 规则不生效，
 * 页头操作区因此拿到桌面那套「不许压缩」的规则 ⇒ **横向溢出**。
 * 而「零页面级横向溢出」是 0.20.0 的硬验收项。
 *
 * 这类错**没有编译期保证**：UnoCSS 只知道「有没有生成这条规则」，
 * 不会告诉你「这条规则在另一个断点上才生效」。
 *
 * ## 守的规则
 * ① `useMobileLayout` 问 `window.matchMedia` 的必须是 `MOBILE_MEDIA_QUERY` 本身；
 * ② `uno.config.ts` 的 `mobile:` / `desktop:` 变体与 `styles/main.css` 的窄屏块
 *    必须用**同一个字符串**；
 * ③ src 里不许再出现 `max-sm:`（UnoCSS 自带的宽度变体，只知道 640）；
 * ④ src 的 `@media` 里不许再出现旧的断点值 `640px`。
 */

const SRC_ROOT = join(process.cwd(), 'src')

function walk(dir: string, out: string[] = []): string[] {
  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry)
    if (statSync(full).isDirectory()) walk(full, out)
    else if (/\.(vue|ts|css)$/.test(entry)) out.push(full)
  }
  return out
}

const ALL_FILES = walk(SRC_ROOT)

describe('手机布局断点的单一来源', () => {
  it('useMobileLayout 用的就是 MOBILE_MEDIA_QUERY', () => {
    const asked: string[] = []
    const original = window.matchMedia
    window.matchMedia = ((query: string) => {
      asked.push(query)
      return {
        matches: false,
        media: query,
        onchange: null,
        addEventListener: () => {},
        removeEventListener: () => {},
        addListener: () => {},
        removeListener: () => {},
        dispatchEvent: () => false
      } as unknown as MediaQueryList
    }) as typeof window.matchMedia

    try {
      const scope = effectScope()
      scope.run(() => {
        useMobileLayout()
      })
      scope.stop()
    } finally {
      window.matchMedia = original
    }

    expect(asked).toEqual([MOBILE_MEDIA_QUERY])
  })

  it('MOBILE_MEDIA_QUERY 与 DESIGN 文档里的口径一致', () => {
    // ≤639px（窄屏）或 粗指针且 ≤1023px（手机横屏 / 平板）
    expect(MOBILE_MEDIA_QUERY).toBe('(max-width: 639px), (pointer: coarse) and (max-width: 1023px)')
    // 桌面 = 手机布局的补集，不是「≥640px」
    expect(DESKTOP_MEDIA_QUERY).toContain('pointer: fine')
    expect(DESKTOP_MEDIA_QUERY).toContain('min-width: 1024px')
  })

  it('uno.config.ts 的 mobile:/desktop: 变体与全局窄屏块用的是同一个字符串', () => {
    const uno = readFileSync(join(process.cwd(), 'uno.config.ts'), 'utf8')
    const css = readFileSync(join(SRC_ROOT, 'styles/main.css'), 'utf8')

    // uno.config.ts 必须**引用常量**，不能自己抄一份字面量
    expect(uno).toContain("from './src/utils/mobile-breakpoint'")
    expect(uno).toContain('@media ${MOBILE_MEDIA_QUERY}')
    expect(uno).toContain('@media ${DESKTOP_MEDIA_QUERY}')
    expect(uno).toContain("matcher.startsWith('mobile:')")
    expect(uno).toContain("matcher.startsWith('desktop:')")

    // main.css 是手写媒体查询，只能写字面量 —— 必须与常量逐字相同
    expect(css).toContain(MOBILE_MEDIA_QUERY)
  })

  it('src 里不再有 max-sm: 与旧的 640px 断点值', () => {
    const offenders: string[] = []
    for (const file of ALL_FILES) {
      const text = readFileSync(file, 'utf8')
      const rel = relative(SRC_ROOT, file)
      if (text.includes('max-sm:')) offenders.push(`${rel}: max-sm:`)
      for (const m of text.matchAll(/@media\s+([^ {]+)/g)) {
        const query = m[1]
        if (/(max-width:\s*640px|width\s*<\s*640px)/.test(query)) {
          offenders.push(`${rel}: @media ${query}`)
        }
      }
    }
    expect(offenders).toEqual([])
  })
})
