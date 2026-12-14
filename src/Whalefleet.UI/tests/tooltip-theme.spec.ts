import { describe, expect, it } from 'vitest'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'

/**
 * 暗色主题下 `el-tooltip` 的气泡底色（0.19.0 修）。
 *
 * ## 缺陷是什么
 * `el-tooltip` 默认 `effect="dark"`，EP 的实现是**反色**气泡：
 * 底色取 `--el-popper-bg-color-dark`，而它的值是 `var(--el-text-color-primary)`；
 * 文字再取 `var(--el-bg-color)`——即「气泡底色 = 主色、文字 = 背景色」。
 *
 * 亮色下这是对的：主色深 ⇒ 深底浅字，是 EP 的经典 tooltip。
 * <br/>
 * ⚠️ **暗色下就成了白底深字**：本项目把 `--el-text-color-primary` 桥接成了
 * `rgb(var(--text-strong))`，而暗色主题的 `--text-strong` 是 **226 232 240**（浅色）
 * ⇒ 气泡底色 `#e2e8f0`，文字 `--el-bg-color` = `--surface-card`（深色）
 * ⇒ **纯白气泡 + 深字**。
 *
 * ## 为什么它特别难被当成 bug
 * - **它不是「渲染坏了」，是「渲染得太亮」**：布局、文字、位置全对，
 *   只是颜色亮得刺眼 ⇒ 很容易被当成「设计如此」；
 * - **它只在暗色下出现**：亮色主题一切正常 ⇒ 只在暗色下走查的人才会撞上；
 * - **它是全站的**：全仓 32 处 `el-tooltip` 都没写 `effect`
 *   ⇒ 表格行内动作、工具条、页签……每一处提示都炸出一块亮白，
 *   而旁边的下拉 / 选择器 / 气泡框（都是 `--surface-elevated` 深底）
 *   完全是两套颜色 ⇒ 看起来像「有的浮层没做暗色」。
 *
 * ## 为什么守「选择器作用域」而不只是「有没有这条规则」
 * 修法有两条路：
 * 1. 全局改（不带 `html.dark`）⇒ 亮色主题的深色气泡也变成浅色，
 *    那是**回退**——EP 的深色气泡在亮色下本来就是对的；
 * 2. 只在 `html.dark` 下改 ⇒ 亮色原样保留，暗色与其它浮层统一。
 * <br/>
 * ⇒ 守卫必须同时断言「规则存在」与「规则被 `html.dark` 限定」。
 */
describe('暗色主题下 el-tooltip 的气泡底色', () => {
  const css = readFileSync(join(process.cwd(), 'src', 'styles', 'main.css'), 'utf-8')

  /**
   * 取出一条规则块的选择器与声明体。
   *
   * ⚠️ 正则要求 `{` 紧跟在选择器后面（只允许空白），
   * 因此**不会**误匹配 `... .el-popper.is-dark > .el-popper__arrow::before {`——
   * 那条箭头规则里有 `>`，正则匹配不到。
   */
  function rule(selector: string): { body: string } | null {
    const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
    const match = new RegExp(`${escaped}\\s*\\{([^}]*)\\}`).exec(css)

    return match ? { body: match[1] } : null
  }

  it('存在 html.dark 作用域下的 is-dark 气泡规则', () => {
    expect(rule('html.dark .el-popper.is-dark')).not.toBeNull()
  })

  it('气泡底色用 --surface-elevated，而不是 --el-text-color-primary', () => {
    const found = rule('html.dark .el-popper.is-dark')
    expect(found).not.toBeNull()

    const body = found!.body

    // 底色必须是浮层表面（与下拉 / 选择器 / 气泡框同一套）。
    expect(body).toMatch(/background:\s*var\(--surface-elevated\)/)

    // ⚠️ 不能再用「文字主色」当底色：暗色下它是浅色 ⇒ 白气泡。
    expect(body).not.toMatch(/background:\s*var\(--el-text-color-primary\)/)
  })

  it('气泡文字用 --text-body（暗色下是浅色，配深底才读得出）', () => {
    const found = rule('html.dark .el-popper.is-dark')
    expect(found).not.toBeNull()
    expect(found!.body).toMatch(/color:\s*rgb\(var\(--text-body\)\)/)
  })

  it('箭头跟着气泡走（底色 + 描边都要换，否则箭头上留一圈亮边）', () => {
    const found = rule('html.dark .el-popper.is-dark > .el-popper__arrow::before')
    expect(found).not.toBeNull()

    expect(found!.body).toMatch(/background:\s*var\(--surface-elevated\)/)
    expect(found!.body).toMatch(/border-color:\s*var\(--border-subtle\)/)
  })

  it('不改亮色主题：不得存在不带 html.dark 限定的 is-dark 覆盖', () => {
    // ⚠️ 只写 `.el-popper.is-dark { ... }` 会把亮色下的深色气泡也改成浅色——
    // 那是回退，EP 的深色气泡在亮色下本来就是对的。
    expect(css).not.toMatch(/^\s*\.el-popper\.is-dark\s*\{/m)
  })
})
