<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMobileLayout } from '@/composables/useMobileLayout'

/**
 * 复制按钮（0.0.14）。
 *
 * ## 为什么不用 el-button 直接写
 * 「复制到剪贴板」这件事里有三处容易做错的地方，散落在各视图里必然出现一处漏：
 * 1. **降级**：`navigator.clipboard` 只在 HTTPS / localhost 下可用，
 *    http 部署的实例上它是 `undefined`——不判空直接 `undefined.writeText()` 会抛。
 * 2. **反馈**：复制成功要有一个可见信号，否则用户不知道成没成，会反复点。
 * 3. **非安全上下文回退**：老办法 `document.execCommand('copy')` 仍然可用。
 *
 * 抽出来之后这三点只实现一次，`ContainerInspectView` / `ImageInspectView` /
 * 命令面板都能直接用。
 *
 * @param value 要复制的文本（通常是 ID / 连接串）
 */
const props = withDefaults(
  defineProps<{
    value: string
    /** 是否同时把文本本体展示出来（默认只给一个图标按钮） */
    inline?: boolean
    /** 图标按钮尺寸 */
    size?: 'sm' | 'md'
    /**
     * 命中区档位。
     *
     * - `'compact'`（默认）：保持 24×24。**行内**使用（JSON 树里逐值复制）时必须用它：
     *   放大命中区要么用负 margin 外扩（会抢到相邻行的点击）、
     *   要么占真实布局位（会让每一行都高 44px，JSON 树明显变长）。
     * - `'comfortable'`：**独立出现**的复制按钮（如编排详情页的 YAML 复制）用它，
     *   命中区 44×44，且占真实布局位——因此不会与任何邻居重叠。
     */
    hit?: 'compact' | 'comfortable'
  }>(),
  { inline: false, size: 'sm', hit: 'compact' }
)

const { t } = useI18n()

/**
 * 是否处于手机形态。
 *
 * ⚠️ 判定**只有一个出处**：`useMobileLayout()`（内部用
 * `utils/mobile-breakpoint.ts` 的 `MOBILE_MEDIA_QUERY`，与 UnoCSS 的
 * `mobile:` 变体同源）。**不要在这里另写一份媒体查询** ——
 * 副本会漂移，漂移的后果是「手机壳套桌面尺寸」。
 */
const isMobile = useMobileLayout()

/**
 * 已复制状态用值而非布尔量。
 *
 * 需要和「点击后立刻又点一次」区分：布尔量在第二次点击时会因为状态还是
 * `true` 而不重新计时，按钮上的对勾会一直亮着——用户无法确认第二次复制有没有生效。
 * 用时间戳可以在任意时刻重新计时。
 */
const copiedAt = ref(0)

const justCopied = computed(() => Date.now() - copiedAt.value < 2000)

let timer: ReturnType<typeof setTimeout> | null = null

/** 是否处于「无剪贴板 API」的环境（http + 非 localhost）。 */
const clipboardUnavailable =
  typeof navigator === 'undefined' || typeof navigator.clipboard?.writeText !== 'function'

function finish(): void {
  copiedAt.value = Date.now()

  // 清掉上一次的对勾计时，否则旧 timer 会把状态提前改回 false
  if (timer !== null) clearTimeout(timer)
  timer = setTimeout(() => {
    copiedAt.value = 0
    timer = null
  }, 2000)
}

/**
 * 非安全上下文回退：临时 textarea + execCommand。
 *
 * 已废弃，但**没有替代品**——clipboard API 在 http 下就是不可用，
 * 而自托管 Whalefleet 很常见地被部署在 http 内网地址上。
 * 因此这条路径必须留着，否则那批用户会完全无法复制。
 */
function fallbackCopy(): boolean {
  if (typeof document === 'undefined' || typeof document.execCommand !== 'function') return false

  const area = document.createElement('textarea')
  area.value = props.value
  // 不能用 display:none——不可见的元素无法被选中文本，execCommand 会失败
  area.setAttribute('readonly', '')
  area.style.position = 'fixed'
  area.style.opacity = '0'
  document.body.appendChild(area)
  area.select()

  try {
    return document.execCommand('copy')
  } catch {
    return false
  } finally {
    document.body.removeChild(area)
  }
}

async function copy(): Promise<void> {
  if (clipboardUnavailable) {
    if (fallbackCopy()) finish()
    return
  }

  try {
    await navigator.clipboard.writeText(props.value)
    finish()
  } catch {
    // 用户拒绝了剪贴板权限时 navigator.clipboard 也会 reject，
    // 这时退到 execCommand 通常还能成功
    if (fallbackCopy()) finish()
  }
}

onBeforeUnmount(() => {
  if (timer !== null) clearTimeout(timer)
})
</script>

<template>
  <span class="inline-flex items-center gap-1.5 min-w-0">
    <code v-if="inline" class="app-truncate font-mono text-xs text-content-body">{{ value }}</code>

    <button
      type="button"
      class="app-copy-btn"
      :class="[
        size === 'sm' ? 'w-6 h-6' : 'w-7 h-7',
        {
          'is-mobile': isMobile,
          'is-md': size === 'md',
          'is-comfortable': props.hit === 'comfortable'
        }
      ]"
      :title="justCopied ? t('common.copied') : t('common.copy')"
      :aria-label="justCopied ? t('common.copied') : t('common.copy')"
      @click.stop="copy"
    >
      <span
        class="inline-block transition-transform duration-150"
        :class="justCopied ? 'i-carbon-checkmark text-status-ok' : 'i-carbon-copy text-content-faint'"
      />
    </button>
  </span>
</template>

<style scoped>
/* 图标按钮：一圈淡边框 + 悬停提亮。不用 el-button 是为了把它嵌进代码 / 值旁边
   时不引入 EP 的按钮高度与内边距。 */
.app-copy-btn {
  display: inline-grid;
  place-items: center;
  border-radius: var(--radius-sm);
  border: 1px solid var(--border-subtle);
  background: var(--surface-sunken);
  color: inherit;
  cursor: pointer;
  flex-shrink: 0;
  transition: background-color 0.2s ease, border-color 0.2s ease;
}

.app-copy-btn:hover {
  background: var(--surface-hover);
  border-color: var(--border-strong);
}

/*
  手机端「独立出现」的复制按钮（`hit="comfortable"`）：命中区 ≥ 44×44，
  但**看得见的方框不变**（仍是 24×24）。
  设计稿的 44px 是「触控目标（命中区）」的口径，不是视觉尺寸；
  把按钮连同图标一起放大，这一行的密度就变了。

  ⚠️ **命中区必须占真实布局位（`margin: 0`）**：
  负 margin 那种「外扩」做法会让命中区**盖到邻居身上**——
  实测在 JSON 树里 10 个复制按钮的命中区**每一个**都与相邻的 JSON 行按钮、
  以及彼此重叠 ⇒ 点复制按钮上下 10px 的那条带会触发复制而不是展开行，
  点 A 还可能复制 B。
  占真实布局位则从根上不可能重叠（代价：按钮所在行会宽 20px，
  这正是「独立出现」的按钮该付的代价）。

  ⚠️ 桌面端**不受影响**：这些规则只在 `.is-mobile` 下生效。
*/
.app-copy-btn.is-mobile.is-comfortable {
  position: relative;
  width: 44px;
  height: 44px;
  margin: 0;
  border: 0;
  background: transparent;
}

.app-copy-btn.is-mobile.is-comfortable::before {
  content: '';
  position: absolute;
  inset: 10px;
  border-radius: var(--radius-sm);
  border: 1px solid var(--border-subtle);
  background: var(--surface-sunken);
  transition: background-color 0.2s ease, border-color 0.2s ease;
}

/* md 档位原本是 28×28，可见方框画在正中 28px 处。 */
.app-copy-btn.is-mobile.is-comfortable.is-md::before {
  inset: 8px;
}

/*
  ⚠️ ::before 是定位元素（会盖在图标上面），图标要显式抬一层。
*/
.app-copy-btn.is-mobile.is-comfortable > span {
  position: relative;
  z-index: 1;
}

/* 悬停底色落在 ::before（可见方框）上，而不是按钮本体（44×44 的空白区）。 */
.app-copy-btn.is-mobile.is-comfortable:hover {
  background: transparent;
  border-color: transparent;
}

.app-copy-btn.is-mobile.is-comfortable:hover::before {
  background: var(--surface-hover);
  border-color: var(--border-strong);
}
</style>