/**
 * 44px 触控目标的**测量口径**（0.20.0 移动端适配 · 批次 D3c）。
 *
 * ## 为什么口径要落进仓库
 *
 * 口径写在文档里，下一个人还是会按自己的尺子量一遍：
 * 「Element Plus 的 switch 是个 40×20 的小药丸，豁免它吧」——
 * 而那个药丸**是可见的、也是能点的**，豁免它等于把它从尺子上抹掉。
 * 所以口径不写在文档里，写成**代码**：探针脚本从这里读，
 * 任何人想改口径，都必须先改这份清单（改动会立刻反映在所有实测数字上）。
 *
 * ## 与计划的对应
 *
 * 本文件逐条对应 `docs/v0.20.0-mobile-plan-0.19-adaptation.md` §1.6：
 *
 * 1. **只统计可见目标** —— `display:none` / `visibility:hidden` / `opacity:0` /
 *    尺寸为 0 / `aria-hidden="true"` 子树 / 绝对定位到视口外 ⇒ 一律不计。
 *    ⚠️ **收起的 `<details>` 折叠区里的内容也不计**：Chrome 用
 *    `::details-content { content-visibility: hidden }` 收起折叠区，
 *    被收起的元素**自身样式全是正常的、getBoundingClientRect 也非零**，
 *    但用户根本看不到 ⇒ 判定可见性必须用 `checkVisibility()`，
 *    它会把祖先的 `content-visibility:hidden` 一并算进去。
 * 2. **排除 EP 视觉隐藏的原生控件** —— 见 {@link EP_HIDDEN_CONTROLS}。
 *    ⚠️ **`el-switch__core` 不在豁免名单里**：它是**可见**的药丸（实测 40×20），
 *    该量的是外层 `.el-switch`（实测 44×44）⇒ 见 {@link INTERACTIVE_ANCESTORS}。
 * 3. **内部原生控件量可交互祖先** —— 见 {@link INTERACTIVE_ANCESTORS}。
 * 4. **判定** —— 高与宽**都** ≥ 44 CSS px；纯文字链接触控目标按其可点矩形量。
 */

/** 触控目标下限（CSS px）。 */
export const MIN_TOUCH_PX = 44

/**
 * EP **视觉隐藏**的原生控件：点击由外层 `label` / wrapper 承接，量的是外层。
 *
 * ⚠️ 这里**不能**加 `el-switch__core`：
 * 它是可见的药丸（40×20），也是用户真的能点的目标；
 * 豁免它 ⇒ 一个看得见、点得到的控件从尺子上消失。
 * 它的正确处理方式是**改量外层** `.el-switch`（{@link INTERACTIVE_ANCESTORS}）。
 */
export const EP_HIDDEN_CONTROLS = [
  'el-radio__original',
  'el-radio-button__original-radio',
  'el-checkbox__original',
  'el-switch__input'
]

/**
 * EP 表单项的**标题**（`el-form-item__label`）。
 *
 * ⚠️ 它**不是控件**，是字段的名字：
 * - `label-position="top"` 时标题排在输入框**上方**，输入框才是用户要点的那个；
 * - 输入框自己已经被量过（`el-input__inner` → `.el-input__wrapper`，
 *   `el-select__input` → `.el-select__wrapper`，见 {@link INTERACTIVE_ANCESTORS}）；
 * - 把标题也当成「触控目标」量，于是量出一个 22px 高的「缺陷」，
 *   而要让标题本身长到 44px，既没有可点的东西，还把表单撑散。
 *
 * ⚠️ 这条豁免**只针对表单项标题**：
 * 单选 / 复选 / 开关的整行可点区仍然是外层 `.el-radio` / `.el-checkbox` /
 * `.el-switch`（它们各自在 {@link TARGET_SELECTOR} 里），不受影响。
 */
export const EP_FIELD_CAPTIONS = ['el-form-item__label']

/**
 * 内部控件 → **应当改量其可交互祖先**的选择器。
 *
 * 这些控件本身是 EP 的实现细节（一个 20×20 的输入框、一个 40×20 的轨道），
 * 用户手指点的是外层包装器 ⇒ 量外层。
 */
export const INTERACTIVE_ANCESTORS = {
  'el-select__input': '.el-select__wrapper',
  'el-input__inner': '.el-input__wrapper',
  'el-switch__core': '.el-switch'
}

/**
 * 被扫描的可见目标选择器。
 *
 * `label` 在列：单选 / 复选的整行可点区就是它。
 * `.el-radio` / `.el-radio-button` / `.el-checkbox` / `.el-switch` 在列：
 * 它们是 EP 的**外层**，点击由它们承接。
 */
export const TARGET_SELECTOR = [
  'button',
  'a',
  'input',
  'select',
  'textarea',
  '[role="button"]',
  'label',
  '.el-radio',
  '.el-radio-button',
  '.el-checkbox',
  '.el-switch'
].join(', ')
