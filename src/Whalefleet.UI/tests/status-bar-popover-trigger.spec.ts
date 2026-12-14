import { describe, expect, it } from 'vitest'
import { readFileSync } from 'node:fs'
import { join } from 'node:path'

/**
 * 页脚指标浮层的触发器绑定（0.19.0）。
 *
 * ## 为什么要守这个
 * `el-popover` 的 `trigger` 支持「数组」形式（如 `['hover', 'focus']`），
 * 但**必须写成 `:trigger`（动态绑定）**。
 *
 * 写成静态属性 `trigger="['hover', 'focus']"` 时，Vue **不会**求值——
 * 模板表达式只在 `:prop` 形式下才计算，静态属性拿到的是字面字符串
 * `"['hover', 'focus']"`。
 * 而 Element Plus 的 `isTriggerType` 只认两种形态：
 * 数组里**包含**该项，或字符串**正好等于**该项。
 * 拿到那串字面量时两者都不成立 ⇒ 触发器判定为「什么都不是」⇒
 * **浮层永远打不开**。
 *
 * ## 为什么这个坑特别难查
 * 症状极具误导性：
 * - DOM 里浮层内容**齐全**（读 `.el-popover` 的 text 能读到「缺值 / 找不到目标网卡 /
 *   打开配置帮助」），因为内容是常驻渲染的；
 * - 但浮层 `display:none`，鼠标悬停、键盘聚焦、点按**全都毫无反应**。
 * 于是很容易得出「浮层渲染了，是触发器没生效 / 是 EP 的 bug / 是浏览器问题」的结论，
 * 根本想不到是**模板静态属性不求值**这一条。
 *
 * 实测（2026-12-09）就是这么定位出来的：编译产物里 `trigger:"['hover'` 是一段字符串，
 * 而不是数组字面量。
 */
describe('页脚指标浮层的 trigger 绑定', () => {
  const source = readFileSync(
    join(process.cwd(), 'src', 'layouts', 'AppStatusBar.vue'),
    'utf-8'
  )

  it('el-popover 的 trigger 必须是动态绑定（:trigger），不能是静态属性', () => {
    // 静态属性形式：Vue 不求值 ⇒ EP 拿到的是字符串字面量 ⇒ 触发器永远不生效。
    expect(source).not.toMatch(/<el-popover[\s\S]{0,400}?\strigger="\[/)
    // 动态绑定形式：表达式会被求值成真正的数组。
    expect(source).toMatch(/:trigger="popoverTriggers"/)
  })

  it('触发器数组同时包含 hover 与 focus（桌面悬停 + 键盘聚焦都要能看原因）', () => {
    expect(source).toMatch(/const popoverTriggers: string\[\] = \['hover', 'focus'\]/)
  })

  it('触发器数组不含 click（hover 已打开时再点会把它关掉）', () => {
    const match = source.match(/const popoverTriggers: string\[\] = \[([^\]]*)\]/)
    expect(match).not.toBeNull()
    expect(match?.[1]).not.toContain('click')
  })
})