import { describe, expect, it, vi } from 'vitest'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'

/**
 * 顶栏里的对话框必须传送到 body（AGENTS.md 陷阱 101）。
 *
 * ## 复现的那个 bug
 * 顶栏用户菜单里的「修改密码」点下去**毫无反应**，屏幕上只多出一条压在顶栏上的暗色阴影带。
 *
 * ## 根因
 * 1. Element Plus 的 `el-dialog` 的 `append-to-body` 默认是 **false**
 *    ⇒ 对话框**就地渲染**在调用点的父节点里（源码：`disabled: appendTo !== 'body' ? false : !appendToBody`）。
 * 2. 顶栏 `<header>` 带 `backdrop-blur-md backdrop-saturate-150`。
 *    按 CSS Filter Effects 规范，`backdrop-filter` 不为 `none` 时，
 *    元素会成为其 `position: fixed` 后代的**包含块**。
 * 3. 于是遮罩 `.el-overlay`（`position: fixed; inset: 0`）不再相对**视口**，
 *    而是相对**顶栏那条几十像素高的窄条**；`.el-overlay-dialog` 同样只有那么高（`overflow: auto`），
 *    而对话框本体的 `margin-top: 15vh` 把它推到这块可视区之外 ⇒ **对话框根本不在屏幕上**。
 *
 * ## 为什么 jsdom 复现不出「看不见」
 * jsdom 不实现 CSS 包含块规则，`position: fixed` 在它眼里永远相对视口。
 * 因此这里守的是**确定的两件事**：
 * 1. **结构**：顶栏组件树里出现的 `el-dialog` 必须带 `append-to-body`（静态扫描）；
 * 2. **行为**：对话框的 DOM 确实落在 `document.body` 而不是组件原地（真挂载一次）。
 *
 * ## 为什么不能只守第 2 条
 * 挂载断言只覆盖「已经修好的那个组件」；静态扫描覆盖的是**这一类 bug**——
 * 以后有人在顶栏里再挂一个对话框、忘了 `append-to-body`，扫描会立刻失败。
 */

// ===== API 层桩：守卫不该发网络请求 =====
vi.mock('../src/api/user', () => ({
  updatePassword: vi.fn(async () => undefined)
}))

const SRC_DIR = join(process.cwd(), 'src')
const APP_LAYOUT = join(SRC_DIR, 'layouts', 'AppLayout.vue')

/**
 * 抽出「默认导入的本地组件」：名字 → 绝对路径。
 *
 * 只认 `@/` 开头的**默认导入**——那才是组件；`@/utils` / `@/stores` 这类是函数与状态，
 * 与「谁被渲染在顶栏里」无关。
 *
 * 同一个组件登记**两个键**（`UserMenu` 与 `user-menu`）：模板里两种写法都合法，
 * 只认一种的话，改成短横线写法就会让扫描「扫不到」——而扫不到时守卫是全绿的。
 */
function parseComponentImports(source: string): Map<string, string> {
  const imports = new Map<string, string>()
  const pattern = /import\s+([A-Za-z_$][\w$]*)\s+from\s+['"]@\/([^'"]+\.vue)['"]/g

  for (const match of source.matchAll(pattern)) {
    const path = join(SRC_DIR, match[2])

    imports.set(match[1], path)
    imports.set(match[1].replace(/([a-z\d])([A-Z])/g, '$1-$2').toLowerCase(), path)
  }

  return imports
}

/**
 * 取出模板里用到的组件标签。
 *
 * 收两种写法：大写开头的 `UserMenu`，以及短横线的 `user-menu`——
 * 后者与 Element Plus 的 `el-*` 混在一起，靠**导入表**区分（表里没有的就是 EP 的）。
 */
function componentTagsIn(scope: string): string[] {
  return [
    ...[...scope.matchAll(/<([A-Z][\w$]*)\b/g)].map((match) => match[1]),
    ...[...scope.matchAll(/<([a-z][\w$]*-[a-z][\w$-]*)\b/g)].map((match) => match[1])
  ]
}

/**
 * 抽出所有 `<el-dialog …>` 的**标签本体**（不含标签后面的正文）。
 *
 * ⚠️ **不能只判断文件里有没有出现过 `append-to-body` 这个词**：
 * 组件里那段解释成因的注释也会提到它，于是「属性真被删掉了」这条断言照样绿——
 * 守卫就变成了摆设。必须看**标签上**有没有这个属性。
 */
function dialogTags(source: string): string[] {
  const tags: string[] = []

  for (const match of source.matchAll(/<el-dialog\b/g)) {
    const start = match.index ?? 0
    let index = start + match[0].length
    let quote: string | null = null

    // 手工扫到标签结束：属性值里可能有 `>`（比如 `:title="a > b"`），
    // 所以要在引号外找 `>`。
    while (index < source.length) {
      const char = source[index]

      if (quote !== null) {
        if (char === quote) quote = null
      } else if (char === '"' || char === "'") {
        quote = char
      } else if (char === '>') {
        break
      }

      index++
    }

    tags.push(source.slice(start, index + 1))
  }

  return tags
}

/**
 * 收集「会渲染在顶栏 `<header>` 里」的组件文件。
 *
 * 从 `AppLayout.vue` 的 `<header>` 块出发，顺着 import 递归往下走。
 * 顶栏的组件树很小（UserMenu / ThemeSwitcher / NotificationBell / HostSelector / …），
 * 因此这个闭包是确定的几个文件，不会把整个应用拖进来。
 */
function collectHeaderComponents(): string[] {
  const layoutSource = readFileSync(APP_LAYOUT, 'utf8')
  const headerMatch = layoutSource.match(/<header\b[\s\S]*?<\/header>/)

  if (!headerMatch) throw new Error('AppLayout.vue 里找不到 <header> 块——扫描规则需要跟着改')

  const visited = new Set<string>()
  const queue: Array<{ file: string; scope: string }> = [
    { file: APP_LAYOUT, scope: headerMatch[0] }
  ]

  while (queue.length > 0) {
    const current = queue.shift()!
    const source = current.file === APP_LAYOUT ? current.scope : readFileSync(current.file, 'utf8')
    const imports = parseComponentImports(current.file === APP_LAYOUT ? layoutSource : source)

    for (const tag of componentTagsIn(source)) {
      const target = imports.get(tag)

      if (!target || visited.has(target)) continue

      visited.add(target)
      queue.push({ file: target, scope: '' })
    }
  }

  return [...visited]
}

describe('顶栏里的对话框必须传送到 body', () => {
  it('扫描能覆盖到顶栏用到的组件（含改密对话框）', () => {
    const files = collectHeaderComponents()

    // 扫描规则本身的可信度：扫不到东西时后面的断言会「因为没扫到而全绿」，
    // 所以先确认它确实扫到了顶栏的用户菜单与改密对话框。
    expect(files.some((f) => f.endsWith('UserMenu.vue')), '应扫到 UserMenu').toBe(true)
    expect(files.some((f) => f.endsWith('ChangePasswordDialog.vue')), '应扫到改密对话框').toBe(
      true
    )
  })

  it('顶栏组件树里的 el-dialog 都带 append-to-body', () => {
    const violations: string[] = []

    for (const file of collectHeaderComponents()) {
      const source = readFileSync(file, 'utf8')

      for (const tag of dialogTags(source)) {
        if (tag.includes('append-to-body')) continue

        violations.push(`${file} → ${tag.replace(/\s+/g, ' ')}`)
      }
    }

    expect(
      violations,
      '顶栏带 backdrop-filter，会成为 fixed 后代的包含块；顶栏里的对话框不带 append-to-body 就会消失'
    ).toEqual([])
  })

  it('修改密码对话框的 DOM 落在 body 上，而不是组件原地', async () => {
    const ChangePasswordDialog = (await import('../src/components/business/ChangePasswordDialog.vue'))
      .default

    i18n.global.locale.value = 'zh-CN'

    const wrapper = mount(ChangePasswordDialog, {
      props: { modelValue: true },
      global: { plugins: [i18n, ElementPlus] }
    })

    await wrapper.vm.$nextTick()
    await Promise.resolve()
    await wrapper.vm.$nextTick()

    // 传送后组件原地只剩一个 teleport 锚点，正文在 body 上。
    expect(wrapper.text(), '对话框不应就地渲染').not.toContain('修改密码')
    expect(document.body.textContent ?? '', '对话框应被传送到 body').toContain('修改密码')
    expect(document.body.querySelector('.el-overlay'), '遮罩应落在 body 上').not.toBeNull()

    wrapper.unmount()
  })
})
