import { nextTick } from 'vue'

/**
 * 把第一个出错的字段滚进可视区（0.20.0 手机表单壳用）。
 *
 * ## 为什么需要它
 *
 * 手机上的表单是**全屏单栏**：内容区自己滚，页脚固定在底部。
 * 软键盘弹起时可视区只剩半屏，而错误提示是**显示在出错字段下方**的——
 * 「字段在视口里、错误提示在视口外」完全可能（长表单里尤其如此）。
 * 那种状态下用户点「提交」，按钮有反应却什么也没发生，
 * 看起来就像按钮坏了，而不是像「有个字段没填对」。
 *
 * ## 为什么按 `is-error` 找
 *
 * Element Plus 的 `el-form-item` 在 `error` 属性非空时会把内部校验态置为 `error`，
 * 于是元素上带上 `is-error` 类。
 * ⚠️ 但那是**属性变化**触发的（`watch(() => props.error)`），
 * 所以要等一次 `nextTick` 才查得到——早一帧查到的会是空列表。
 *
 * @param scope 表单根元素（`el-form` 的 `$el`）；查不到时什么都不做。
 */
export function scrollFirstErrorIntoView(scope: Element | null | undefined): void {
  void nextTick(() => {
    if (!scope) return

    const target = scope.querySelector<HTMLElement>('.el-form-item.is-error')

    // `block: 'center'` 而不是 `'nearest'`：错误提示在字段**下方**，
    // 贴边对齐的话提示本身仍在视口外。
    target?.scrollIntoView({ block: 'center' })
  })
}
