/**
 * 行内动作按钮（**方形描边**）的外观类名。
 *
 * ## 为什么要单独抽一个模块
 * 行内动作这一格里有两个来源不同的按钮：
 *  - `IconActionButton`（自带 tooltip 的图标按钮）；
 *  - 「更多」下拉的触发器——它**必须**是根节点为单一元素的 `el-button`
 *    （EP 的 `el-dropdown` 用 `ElOnlyChild` 取插槽里的第一个节点并挂
 *    forwardRef 运行时指令；组件若是多根 fragment，指令挂不上去，
 *    **菜单永远点不开**，见 AGENTS.md 陷阱 56）。
 *
 * 两边必须长得**一模一样**——同一排里混着两种框，用户会以为是两套东西——
 * 而它们的实现又不能合并（一个要 tooltip，一个要单根），所以外观只能抽出来共用。
 *
 * ## 外观取值（对齐参考实现 kiri 的行内按钮）
 * - 28px 见方的方框、8px 圆角（`--radius-md`）；
 * - 1px 描边用 `--border-subtle`；
 * - 底色比行底色**略亮**（`--surface-card-hover`），悬停时描边与底色一起提一档
 *   （`--surface-hover` + `--border-strong`），图标同时转 `--text-strong`；
 * - 图标默认 `--text-muted`；**危险动作（停止 / 删除）只把图标换成
 *   `--status-down`，框仍然是中性色**——颜色是「这个动作会打断 / 销毁」的信号，
 *   满屏红框只会把整张表变成警报器。
 *
 * ⚠️ 几乎每条都带 `!` 前缀：EP 把按钮的宽高、padding、背景、边框色都写死了，
 * 同特异度下谁赢取决于样式表注入顺序（见 AGENTS.md 陷阱 47）。
 * `enabled:hover:` 是为了**禁用态不响应悬停**（EP 的禁用态只换颜色，
 * 而我们的 `!` 类会盖过它，不加这个限定符的话，禁用按钮照样会「亮起来」）。
 *
 * ## ⚠️ 这些类名必须进 UnoCSS 的 safelist
 * 本文件是 **`.ts`**，而 UnoCSS 默认的扫描范围**不含 `.ts`**
 * （只含 `vue / jsx / tsx / md / html` 等）——类名写在字符串里，
 * 静态提取器扫不到 ⇒ **产物里根本没有这几条规则**，按钮会渲染成
 * 「没尺寸、没边框、没底色」的样子，而且**没有任何报错**
 * （与 AGENTS.md 陷阱 11「主题变量写错 → 类全部静默失效」是同一类坑）。
 * 因此 `uno.config.ts` 直接 import 下面的常量数组进 safelist，
 * 让**类名的唯一出处就是本文件**（改这里一处，产物跟着变）。
 */

/** 两种色调共用的框体类名。 */
export const ROW_ACTION_BASE_TOKENS = [
  '!w-7',
  '!h-7',
  '!p-0',
  '!text-base',
  '!rounded-md',
  '!border-line-subtle',
  '!bg-surface-card-hover',
  'enabled:hover:!bg-surface-hover',
  'enabled:hover:!border-line-strong',
  // ⚠️ 用 `[&.is-disabled]` 而不是 `disabled:`：
  // `disabled:` 匹配的是**原生 disabled 属性**，而 EP 在 `loading` 时
  // 也会把按钮置为原生 disabled（`use-button` 里 `props.disabled = disabled || loading`）——
  // 于是转圈的按钮会被一起调暗，看起来像「坏了」。
  // `is-disabled` 是 EP 只在 `props.disabled` 为真时才加的类，语义刚好。
  '[&.is-disabled]:!opacity-50'
] as const

/** 中立色：图标默认 `--text-muted`，悬停转 `--text-strong`。 */
export const ROW_ACTION_NEUTRAL_TOKENS = [
  '!text-content-muted',
  'enabled:hover:!text-content-strong'
] as const

/** 危险色：图标用 `--status-down`（框体仍是中性色）。 */
export const ROW_ACTION_DANGER_TOKENS = [
  '!text-status-down',
  'enabled:hover:!text-status-down'
] as const

/**
 * 取一组行内动作按钮的外观类名。
 *
 * @param tone `danger` 时图标与悬停图标都用危险色；框体不变。
 */
export function rowActionOutlinedClass(tone: 'default' | 'danger' = 'default'): string {
  const tokens =
    tone === 'danger'
      ? [...ROW_ACTION_BASE_TOKENS, ...ROW_ACTION_DANGER_TOKENS]
      : [...ROW_ACTION_BASE_TOKENS, ...ROW_ACTION_NEUTRAL_TOKENS]
  return tokens.join(' ')
}
