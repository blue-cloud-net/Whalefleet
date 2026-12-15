#!/usr/bin/env node
/**
 * 44px 触控目标探针（0.20.0 移动端适配 · 批次 D3c）。
 *
 * ## 它解决什么
 *
 * 「手机上有没有小于 44px 的可点目标」这个问题，**不能靠读 CSS 回答**：
 * 类名会骗人（UnoCSS 的类名写在 `.ts` 里就静默失效），
 * 尺寸也骗人（EP 的输入框是一个 32px 的 `input` 套在 44px 的 wrapper 里）。
 * 唯一的答案是在**真实渲染出来的页面**上量。
 *
 * ## 为什么口径写在代码里而不是文档里
 *
 * 口径写在文档里，每个人还是会按自己的尺子量一遍——
 * 「`el-switch__core` 是个 40×20 的小药丸，豁免它吧」，
 * 而那个药丸**是可见的、也是能点的**，豁免它等于把它从尺子上抹掉。
 * 所以口径��在 `mobile-touch-rules.mjs`（唯一出处），探针从这里读。
 *
 * ## 用法
 *
 * ```bash
 * # 生成探针表达式（浏览器里求值），再喂给 mobile-shot.mjs
 * P=$(node scripts/mobile-touch-probe.mjs)
 * node scripts/mobile-shot.mjs "$URL" out.png --width 390 --height 844 \
 *   --mock default --user admin --reset-storage --probe "$P"
 * ```
 *
 * 输出里与本探针相关的字段：
 * - `smallVisibleCount` / `smallVisible`：**可见**且高或宽不足 44px 的目标；
 * - `overflowPx`：页面级横向溢出（`documentElement.scrollWidth - clientWidth`）；
 * - `overflowingCount` / `overflowing`：**内容被裁掉**的元素
 *   （`scrollWidth > clientWidth` 且自身不横向滚动 ⇒ 内容被父级裁剪）。
 *
 * ⚠️ `smallRaw` 只是「量到的全部不足目标」，含被豁免与不可见的；
 *    验收看的是 `smallVisible`。
 */

import { fileURLToPath } from 'node:url'
import { dirname, join, resolve } from 'node:path'
import {
  MIN_TOUCH_PX,
  EP_HIDDEN_CONTROLS,
  EP_FIELD_CAPTIONS,
  INTERACTIVE_ANCESTORS,
  TARGET_SELECTOR
} from './mobile-touch-rules.mjs'

const here = dirname(fileURLToPath(import.meta.url))

/**
 * 探针表达式（浏览器内求值）。
 *
 * ⚠️ 这段代码**在浏览器上下文里跑**，不是 Node 里跑：
 * 它只能用页面的 `document` / `window`，不能 import 任何模块。
 * 因此规则以**字面量**注入（由 `mobile-touch-rules.mjs` 生成），
 * 唯一出处仍是那个规则文件。
 */
export function buildProbeExpression() {
  const rules = JSON.stringify({
    min: MIN_TOUCH_PX,
    hidden: EP_HIDDEN_CONTROLS,
    captions: EP_FIELD_CAPTIONS,
    ancestors: INTERACTIVE_ANCESTORS,
    selector: TARGET_SELECTOR
  })

  return `(async () => {
  const RULES = ${rules};
  const q = (sel) => Array.from(document.querySelectorAll(sel));
  const clsOf = (el) => {
    const c = el.className;
    if (!c) return '';
    if (typeof c === 'string') return c;
    if (c.baseVal !== undefined) return c.baseVal;
    return '';
  };
  const hasClass = (el, name) => clsOf(el).split(/\\s+/).includes(name);

  /**
   * 可见性判定。
   *
   * ⚠️ **必须用 checkVisibility()，不能只看元素自身的样式**：
   * Chrome 对**收起的 details 折叠区**用 content-visibility: hidden，
   * 于是折叠区里的元素：
   *   - 自身的 computed display / visibility / opacity **全是正常的**；
   *   - getBoundingClientRect() **照样返回非零**（Chrome 保留了布局盒）；
   *   - 但它**根本没被渲染**，用户看不到、也点不到。
   * 只看自身样式 ⇒ 折叠区里的控件被算成「可见的小目标」，
   * 于是量出一堆页面根本不显示的假缺陷（实测：容器详情页 2 个 22px 高的
   * el-form-item__label，都在收起的「容器角色分配」折叠区里）。
   *
   * checkVisibility() 会把祖先的 display:none / visibility:hidden /
   * content-visibility:hidden 一并算进去 ⇒ 这才是「用户真的看得见」。
   */
  const isVisuallyHidden = (el) => {
    if (typeof el.checkVisibility === 'function') {
      if (!el.checkVisibility({ checkOpacity: true, checkVisibilityCSS: true })) return true;
    }
    const cs = getComputedStyle(el);
    if (cs.display === 'none' || cs.visibility === 'hidden' || cs.opacity === '0') return true;
    if (el.closest('[aria-hidden="true"]')) return true;
    const r = el.getBoundingClientRect();
    if (r.width === 0 && r.height === 0) return true;
    // EP 的视觉隐藏原生控件：绝对定位到视口外
    if (cs.position === 'absolute' && (r.right < 0 || r.bottom < 0 || r.left > window.innerWidth + 1)) return true;
    return false;
  };

  /**
   * 量哪个元素。
   *
   * ⚠️ 内部控件（el-select__input / el-input__inner / el-switch__core）
   * 改量它的**可交互祖先**——用户手指点的是外层包装器。
   * ⚠️ el-switch__core **不是**被豁免，而是改量外层 .el-switch：
   *   它是可见的药丸（40×20），也是用户真的能点的目标。
   */
  const measuredOf = (el) => {
    for (const [childClass, ancestorSel] of Object.entries(RULES.ancestors)) {
      if (!hasClass(el, childClass)) continue;
      const ancestor = el.closest(ancestorSel);
      if (ancestor) return ancestor;
    }
    return el;
  };

  const isExempt = (el) =>
    RULES.hidden.some((c) => hasClass(el, c)) ||
    RULES.captions.some((c) => hasClass(el, c));

  const raw = [];
  const visible = [];

  q(RULES.selector).forEach((el) => {
    if (isExempt(el)) return;

    const target = measuredOf(el);
    const r = target.getBoundingClientRect();
    const item = {
      tag: el.tagName.toLowerCase(),
      cls: clsOf(el).slice(0, 70),
      measured: target === el ? 'self' : 'ancestor',
      measuredCls: clsOf(target).slice(0, 50),
      w: Math.round(r.width),
      h: Math.round(r.height)
    };

    if (r.width < RULES.min || r.height < RULES.min) {
      raw.push(item);
      if (!isVisuallyHidden(el) && !isVisuallyHidden(target)) visible.push(item);
    }
  });

  /**
   * 内容被裁掉的元素。
   *
   * ⚠️ 两种情况要分开报：
   * - overflowing（overflow-x 为 visible / clip）：内容**溢出到盒子外**，
   *   会压到邻居身上或引起页面级横向滚动；
   * - clipped（overflow-x 为 hidden）：内容**被父级裁掉**——
   *   页面级溢出是 0，但读者看到的是「少了一截」，这是最难发现的一类。
   * - 故意横向滚动的容器（筛选 chips 条，overflow-x 为 auto / scroll）**不算**。
   *
   * ⚠️ **text-overflow: ellipsis 的元素不算「被裁掉」**：
   * 那是 truncate 的**设计意图**——名字太长时显示省略号，
   * 内容确实被裁了，但裁得对。把它算成缺陷只会让人去「修」正常行为。
   */
  const overflowing = [];
  const clipped = [];
  q('*').forEach((el) => {
    if (el.scrollWidth - el.clientWidth <= 2 || el.clientWidth <= 0) return;
    const cs = getComputedStyle(el);
    const item = {
      tag: el.tagName.toLowerCase(),
      cls: clsOf(el).slice(0, 60),
      sw: el.scrollWidth,
      cw: el.clientWidth
    };
    if (cs.overflowX === 'visible' || cs.overflowX === 'clip') overflowing.push(item);
    else if (cs.overflowX === 'hidden' && cs.textOverflow !== 'ellipsis') clipped.push(item);
  });

  const body = document.body.innerText || '';

  return {
    url: location.pathname,
    viewport: window.innerWidth + 'x' + window.innerHeight,
    overflowPx: document.documentElement.scrollWidth - document.documentElement.clientWidth,
    isMobileClass: !!document.querySelector('.mobile-shell'),
    smallRawCount: raw.length,
    smallRaw: raw.slice(0, 12),
    smallVisibleCount: visible.length,
    smallVisible: visible.slice(0, 12),
    overflowingCount: overflowing.length,
    overflowing: overflowing.slice(0, 8),
    clippedCount: clipped.length,
    clipped: clipped.slice(0, 8),
    hasUnsupported: body.includes('\\u4e0d\\u652f\\u6301'),
    headerFont: (() => {
      const h = document.querySelector('h1');
      return h ? getComputedStyle(h).fontSize : null;
    })()
  };
})()`
}

// 直接运行时打印表达式（供 shell 捕获）
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  process.stdout.write(buildProbeExpression())
}

// 供其它脚本 import
export const PROBE_SCRIPT_PATH = join(here, 'mobile-touch-probe.mjs')
