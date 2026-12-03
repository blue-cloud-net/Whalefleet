<script setup lang="ts">
import { computed } from 'vue'
import { rowActionOutlinedClass } from '@/components/common/row-action-style'
import { ICON_BOX_TOKENS } from '@/components/common/icon-box-style'

/**
 * 行内图标动作按钮：图标 + 悬浮提示。
 *
 * ## 为什么要抽这个组件（而不是每个页面各写一遍）
 * 表格行里的动作按钮一旦图标化，就必须同时具备三样东西，缺一不可：
 *  1. **文字标签收进 tooltip** —— 图标本身说不清是「重启」还是「重新加载」；
 *  2. **`<span>` 包裹** —— 按钮 loading / disabled 时不派发 `mouseenter`，
 *     直接把 `el-tooltip` 挂在 `el-button` 上，操作进行中 tooltip 就永远弹不出来，
 *     用户只剩一个没有说明的转圈；
 *  3. **`aria-label`** —— 图标按钮没有可见文字，屏幕阅读器读不出它是干什么的。
 * 三样乘以每页四五个动作，就是几十行几乎相同的标记。抽出来后「图标 + 文案 + 颜色」
 * 由调用方一行说清，包裹逻辑只写一次。
 *
 * ## ⚠️ 新增图标必须同步 safelist
 * `icon` 是**动态字符串**（`:class="icon"`），UnoCSS 的静态提取器扫不到，
 * 必须写进 `uno.config.ts` 的 safelist，否则运行时表现为「按钮在、图标不见」。
 * 和路由 `meta.icon` 是同一个坑，见那里的 `collectRouteIcons` 与 `assertIconsExist`
 * （后者会在 dev/build 期直接抛错，所以名字写错不会静默溜过去）。
 */
const props = withDefaults(
  defineProps<{
    /** Carbon 图标类名，如 `i-carbon-trash-can`；必须是 safelist 里已有的名字 */
    icon: string
    /** 悬浮提示文案，同时作为无障碍标签 */
    label: string
    tone?: 'default' | 'danger'
    /**
     * 外观形态：
     *  - `icon`（默认）：**无边框圆形**图标按钮——行内动作的既有形态；
     *  - `outlined`：**方形描边**按钮（28px 见方、1px 描边、图标着色），
     *    对齐参考实现 kiri 的行内按钮：一排等大的方框读成一个「按钮组」，
     *    悬停时才亮起边框，比无边框的圆点更容易被当成可点的按钮。
     *
     * ⚠️ `outlined` 与 `showLabel` **互斥**：带文字的是工具条上的批量动作，
     * 那里要的是标准带框按钮（`plain`），尺寸由文字撑开；
     * 两者同时给时以 `showLabel` 为准。
     */
    appearance?: 'icon' | 'outlined'
    /**
     * 按钮尺寸：
     *  - `small`：EP 原生 small 圆形按钮（24px），行内动作的常规尺寸；
     *  - `medium`：28px 圆形按钮 + 16px 图标——24px 在密集表格里**偏小**，
     *    图标细到要凑近看，因此容器 / 镜像列表的行内动作改用它；
     *  - `default`：EP 原生 default 尺寸（32px）。
     *
     * `medium` 用「small 尺寸 + 尺寸覆写类」实现，而不是用 EP 的 `default`：
     * EP 的 default 圆形按钮是 32px 且字号 14px，图标相对按钮偏小，
     * 而这里要的是「图标也跟着变大」——两者比例要一起调。
     */
    size?: 'small' | 'medium' | 'default'
    /** 执行中：转圈并禁用 */
    loading?: boolean
    disabled?: boolean
    /**
     * 禁用原因提示：按钮 `disabled` 时用它替代 `label` 作为 tooltip 内容。
     *
     * 用于「按钮看得见但当前点不了」的场景（例如不能删除自己那一行）——
     * 这时只说「删除」等于让人对着一个永远点不动的按钮猜原因。
     * `aria-label` 始终保持 `label`，因为无障碍名称该是**动作**，
     * 禁用原因由 tooltip 补充说明即可。
     */
    hint?: string
    /** tooltip 方位；默认顶部——行内按钮的常规位置 */
    placement?: 'top' | 'bottom' | 'left' | 'right'
    /**
     * 显示文字标签（图标 + 文字），用于工具条上的批量动作。
     *
     * 行内动作只给图标是刻意的：一行里四五个图标再配上文字会把表格撑得很宽。
     * 但**工具条上的批量动作相反**——它是「这一页支持批量操作」的唯一提示，
     * 只给图标时用户得逐个悬停才知道哪个是启动、哪个是删除，
     * 而它们恰恰是高频动作，值不得让人去猜。
     *
     * 开启后：按钮变成**标准的 el-button**（`plain`：有边框、有底色），
     * 而不是行内那种无边框的文字按钮——
     * 工具条上的批量动作是「可以点的按钮」，行内动作是「表格里的小图标」，
     * 两者用同一套外观会让用户分不清哪个是正式动作。
     *
     * 且 `label` 的 tooltip **不再弹**（文字已经写在按钮上，再弹一遍是噪音），
     * 只有 `disabled` + `hint` 时仍弹——禁用原因只能靠 tooltip 说。
     */
    showLabel?: boolean
  }>(),
  {
    tone: 'default',
    appearance: 'icon',
    size: 'small',
    loading: false,
    disabled: false,
    placement: 'top',
    showLabel: false
  }
)

const emit = defineEmits<{ click: [event: MouseEvent] }>()

/**
 * `medium` 的尺寸覆写类。
 *
 * ⚠️ 必须带 UnoCSS 的 important 前缀（`!`）：EP 的 `.el-button--small.is-circle`
 * 把 `width` / `padding` 写死了（`width: var(--el-button-size)`、`padding: 5px`），
 * 同特异度下**样式表在前的会输**——EP 的样式表在 `main.ts` 里 import，
 * 组件样式是构建期注入的，谁先谁后并不稳定。这里用 `!` 直接压过它，
 * 不依赖注入顺序。
 */
const MEDIUM_CLASS = '!w-7 !h-7 !p-0 !text-base'

const elButtonSize = computed(() => (props.size === 'medium' ? 'small' : props.size))

/** 方形描边形态（带文字时无效——见 `appearance` 的注释）。 */
const isOutlined = computed(() => props.appearance === 'outlined' && !props.showLabel)

/**
 * 图标盒的类名：把图标**钉成 1em 见方**。
 *
 * ⚠️ **不钉的话图形会被压扁**（不是溢出，是被压扁）：
 * `.el-icon` 外壳是 1em 见方，而 Carbon 图标是 1.2em
 * ⇒ flex 把它的宽度压到外壳宽、高度仍是 1.2em
 * ⇒ 图标盒变成 16 宽 × 19.2 高，而 `mask-size:100% 100%`
 * 会把方形 SVG 拉伸填满 ⇒ **图形本身变形**。
 * 详见 `icon-box-style.ts`。
 */
const iconBoxClass = computed(() => ICON_BOX_TOKENS.join(' '))

/**
 * 覆写类只作用于**纯图标**形态：`showLabel` 是标准带框按钮，
 * 尺寸由文字撑开，套圆形尺寸会把它压扁。
 */
const buttonClass = computed(() => {
  if (isOutlined.value) return rowActionOutlinedClass(props.tone)
  if (props.size === 'medium' && !props.showLabel) return MEDIUM_CLASS
  return undefined
})

/**
 * tooltip 延迟：相邻几个按钮鼠标横扫过去时，无延迟会连成一片闪。
 * 300ms 足够用户在某个按钮上停稳再判断要不要读提示。
 */
const SHOW_AFTER = 300
</script>

<template>
  <el-tooltip
    :content="disabled && hint ? hint : label"
    :placement="placement"
    :show-after="SHOW_AFTER"
    :disabled="showLabel && !(disabled && hint)"
  >
    <!-- 这层 span 是功能必需的，不是为了样式：见文件头第 2 条 -->
    <span class="inline-flex">
      <!--
        ⚠️ `text` 与 `plain` 互斥：行内动作用 `text`（无边框的纯图标），
        工具条上的批量动作用 `plain`（标准带框按钮）——两套外观区分
        「表格里的小图标」与「工具条上可以点的正式动作」。

        ⚠️ 方形描边形态（`appearance="outlined"`）**三个都不加**：
        `text` 会把边框宽度清成 0（EP 的 `.el-button.is-text{border:0 solid transparent}`），
        `circle` 会把圆角改成 50%。它走 EP 的默认按钮，再由
        `row-action-style.ts` 的类名覆写尺寸 / 底色 / 描边 / 图标色。
      -->
      <el-button
        :text="!showLabel && !isOutlined"
        :plain="showLabel"
        :circle="!showLabel && !isOutlined"
        :size="elButtonSize"
        :class="buttonClass"
        :type="tone"
        :loading="loading"
        :disabled="disabled"
        :aria-label="label"
        @click="emit('click', $event)"
      >
        <!--
          ⚠️ 图标必须放在 `icon` 插槽里（不是默认插槽）：EP 在 `loading` 时
          会用转圈图标**替换** `icon` 插槽的内容，两个都渲染就成了「转圈 + 图标」。

          ⚠️ **图标盒必须钉成 1em 见方**（`iconBoxClass`）：不钉的话
          1.2em 的 Carbon 图标会被 1em 的 `.el-icon` 外壳**压扁**，
          方形 SVG 被 `mask-size:100% 100%` 拉成竖条——看着就是「图标歪了」。
        -->
        <template #icon>
          <span :class="[icon, iconBoxClass]" aria-hidden="true" />
        </template>
        <!--
          ⚠️ **默认插槽必须是「条件插槽」**（`#default` + `v-if`），不能写成
          `<template v-if="showLabel">`。

          区别不是写法风格，而是**渲染结果不同**：
          - `<template v-if="showLabel">`：**插槽始终存在**，只是内容为空
            ⇒ EP 照样渲染出 `<span class="el-button__text">`（空标签）
            ⇒ 它紧跟在 `.el-icon` 之后，吃到
            `.el-button [class*=el-icon]+span{margin-left:6px}`
            （small 尺寸是 4px）⇒ **整个图标被左推 2px**，与按钮框不同心。
          - `<template #default v-if="showLabel">`：条件为假时插槽**不存在**
            ⇒ EP 走 `createCommentVNode` 分支 ⇒ **不渲染那个 span**
            ⇒ 图标真正居中。

          ⚠️ 实测偏左量：`dx = -1.99px`（图标中心相对按钮框中心）。
        -->
        <template v-if="showLabel" #default>{{ label }}</template>
      </el-button>
    </span>
  </el-tooltip>
</template>
