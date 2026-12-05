<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiRequestError } from '@/api'
import { createTerminalToken } from '@/api/container'
import { shouldUseMock } from '@/mocks/switch'
import { buildResizeFrame, buildTerminalSocketUrl, terminalCloseKey } from '@/utils/terminal-url'
import type { FitAddon } from '@xterm/addon-fit'
import type { MockTerminal } from '@/realtime/mock-terminal'
import type { Terminal } from '@xterm/xterm'

/**
 * 容器交互式终端面板（0.8.0；0.20.0 补手机形态）。
 *
 * ## 为什么 xterm 是动态 import
 * xterm 加两个 addon 约 300 KB。它只在「用户真的点开终端」时才有用，
 * 静态引入会让每个访问容器详情页的人都下载一遍。因此这里用 `await import(...)`
 * 把 xterm 拆成独立 chunk，**点开才加载**。
 *
 * ## 为什么先要令牌再连
 * 浏览器建 WebSocket 不能带自定义头，令牌只能进 URL；而 WebSocket 握手失败时
 * 前端拿不到响应体与状态码（只有一个 `close`，通常 1006）。
 * 所以「容器不存在 / 未运行 / 没权限」这些诊断必须由 `terminal-token` 这一步给出。
 *
 * ## 为什么不做自动重连
 * 终端是有状态的双向流：断线后容器里的那条 exec 会话已经结束，
 * 自动重连只会得到一个新的空 shell，而用户会以为「命令还在跑」。
 * 因此断线后显式显示「已断开」，由用户决定要不要重开。
 *
 * ## 手机形态（`touch`）
 * 手机上终端是**整屏**的：控制条在上、xterm 居中、常用键行贴底。
 * 高度不能靠猜——`100vh` 是布局视口，手机地址栏与软键盘都在它之外，
 * 软键盘拉起时它纹丝不动，终端会被顶到屏幕外；
 * 因此这里量的是**视觉视口**（`visualViewport`）底边到终端区顶边的距离，
 * 量出来的值是**确定的像素值**，fit() 因此能算出正确的行列数
 * （高度写成百分比或不定高，fit() 会算出 0 行）。
 */

const props = withDefaults(defineProps<{
  /** 主机标识（主机名） */
  hostId: string
  /** 容器 ID */
  containerId: string
  /** 是否禁用入口（容器未运行等） */
  disabled?: boolean
  /** 禁用原因（i18n key）；`disabled` 为真时显示 */
  disabledReason?: string | null
  active?: boolean
  touch?: boolean
}>(), { active: true, touch: false })

/**
 * 打开会话失败。
 *
 * 页面据此把「权限不足」渲染成**无权限态**（而不是一行灰字）：
 * 终端入口的权限是**主机作用域**的，失败码是后端给的，前端猜不出来。
 */
const emit = defineEmits<{
  failed: [payload: { code?: number; message: string }]
}>()

const { t } = useI18n()

/** 可选的 shell（与后端 `Terminal:AllowedShells` 默认值一致）。 */
const SHELLS = ['/bin/sh', '/bin/bash', '/bin/ash', '/bin/zsh']

/** 连接状态。 */
type TerminalStatus = 'idle' | 'connecting' | 'connected' | 'closed'

const shell = ref('/bin/sh')
const command = ref('')
const showAdvanced = ref(false)
const status = ref<TerminalStatus>('idle')
const message = ref('')
/** 终端容器是否已渲染（xterm 需要一个有尺寸的宿主元素）。 */
const started = ref(false)
const terminalHost = ref<HTMLElement | null>(null)
/** 组件根节点：量「终端区可用高度」时要用它的上边界。 */
const rootRef = ref<HTMLElement | null>(null)

const encoder = new TextEncoder()
const hasFocus = ref(false)
/** 触屏形态下终端区可用的确定高度（px）。 */
const availableHeight = ref<number>()

/**
 * 触屏形态下的高度下限。
 *
 * 控件行与常用键行已经占掉一部分，剩下的至少要留一点给 xterm——
 * 否则软键盘拉起时终端区被压到 0，`fit()` 会算出 0 行。
 */
const MIN_TOUCH_HEIGHT = 180

const TOUCH_KEYS = [
  { label: 'Esc', value: '\u001b' },
  { label: 'Tab', value: '\t' },
  { label: '←', direction: 'D' },
  { label: '↑', direction: 'A' },
  { label: '↓', direction: 'B' },
  { label: '→', direction: 'C' },
  { label: 'Ctrl+C', value: '\u0003' },
  { label: 'Ctrl+D', value: '\u0004' }
] as const

let terminal: Terminal | null = null
let fitAddon: FitAddon | null = null
let socket: WebSocket | null = null
let mockTerminal: MockTerminal | null = null
let resizeObserver: ResizeObserver | null = null
let themeObserver: MutationObserver | null = null

// 关闭或卸载后，尚未结束的动态导入和令牌请求不能再建立连接。
let attempt = 0
let lastSizeFrame: string | null = null
// 视口监听的清理函数（视觉视口 / 窗口的 resize 与 scroll）。
let viewportCleanup: (() => void) | null = null

const busy = computed(() => status.value === 'connecting' || status.value === 'connected')

const openLabelKey = computed(() =>
  status.value === 'closed' ? 'container.terminal.reconnect' : 'container.terminal.open'
)

const statusLabelKey = computed(() => `container.terminal.status.${status.value}`)

/** 状态药丸的色调。 */
const statusClass = computed(() => {
  switch (status.value) {
    case 'connected': return 'terminal-status--ok'
    case 'connecting': return 'terminal-status--busy'
    case 'closed': return 'terminal-status--down'
    default: return ''
  }
})

/** 深色主题的 xterm 调色板。 */
const DARK_THEME = {
  background: '#1b1f27',
  foreground: '#e5e7eb',
  cursor: '#7aa2f7',
  selectionBackground: '#3b4252',
  black: '#1b1f27',
  red: '#f7768e',
  green: '#9ece6a',
  yellow: '#e0af68',
  blue: '#7aa2f7',
  magenta: '#bb9af7',
  cyan: '#7dcfff',
  white: '#c0caf5'
}

/** 浅色主题的 xterm 调色板。 */
const LIGHT_THEME = {
  background: '#ffffff',
  foreground: '#1f2937',
  cursor: '#2563eb',
  selectionBackground: '#dbeafe',
  black: '#1f2937',
  red: '#b91c1c',
  green: '#15803d',
  yellow: '#a16207',
  blue: '#1d4ed8',
  magenta: '#7e22ce',
  cyan: '#0e7490',
  white: '#4b5563'
}

/**
 * 当前应使用的调色板。
 *
 * ⚠️ **canvas 不继承 CSS 变量**：xterm 把颜色画进 canvas，`var(--brand-500)` 这类值
 * 连解析都解析不出来（会退化成默认的黑色）。因此这里给的是**字面量**，
 * 并在主题切换时重新 `options.theme = …`（见 `observeTheme`）。
 */
function currentTheme(): Record<string, string> {
  const dark = typeof document !== 'undefined'
    && document.documentElement.classList.contains('dark')

  return props.touch || dark ? DARK_THEME : LIGHT_THEME
}

/**
 * 量出「终端区」当前可用的确定高度（px）。
 *
 * ## 为什么不能直接用 `100vh` / `100dvh`
 * - `100vh` 是**布局视口**：手机浏览器的地址栏、底部工具栏、软键盘都在它之外，
 *   软键盘拉起时它纹丝不动 ⇒ 终端被顶到屏幕外；
 * - `100dvh` 会随地址栏收放跳动，横竖屏切换时给出的是另一个值。
 *
 * ## 量的是什么
 * **视觉视口**（`visualViewport`）的底边到终端区顶边的距离。
 * 终端区上方是容器详情壳的页头与标签栏，下方是常用键行——
 * 两边都不该由终端自己猜，而要由实际布局算出来。
 * 软键盘拉起时视觉视口变矮 ⇒ 可用高度同步变小 ⇒ 终端不会被顶飞。
 */
function measureAvailableHeight(): void {
  if (!props.touch || !props.active) return

  const root = rootRef.value
  if (!root) return

  const viewport = typeof window === 'undefined' ? undefined : window.visualViewport
  if (!viewport) return

  const rect = root.getBoundingClientRect()
  // 视觉视口的底边（换算到布局视口坐标）。
  const bottom = viewport.offsetTop + viewport.height
  const available = Math.round(bottom - rect.top)

  availableHeight.value = Math.max(MIN_TOUCH_HEIGHT, available)
}

/** 监听视觉视口与窗口的尺寸/滚动变化（软键盘、地址栏、横竖屏都会触发）。 */
function observeViewport(): void {
  if (viewportCleanup || !props.touch) return

  const viewport = typeof window === 'undefined' ? undefined : window.visualViewport
  if (!viewport) return

  const handler = () => measureAvailableHeight()

  viewport.addEventListener('resize', handler)
  viewport.addEventListener('scroll', handler)
  window.addEventListener('resize', handler)
  window.addEventListener('scroll', handler)

  viewportCleanup = () => {
    viewport.removeEventListener('resize', handler)
    viewport.removeEventListener('scroll', handler)
    window.removeEventListener('resize', handler)
    window.removeEventListener('scroll', handler)
  }
}

/**
 * 懒加载 xterm 并挂到宿主元素上。
 */
async function ensureTerminal(current: number): Promise<void> {
  if (terminal) return

  started.value = true
  await nextTick()

  const [{ Terminal }, { FitAddon }, { WebLinksAddon }] = await Promise.all([
    import('@xterm/xterm'),
    import('@xterm/addon-fit'),
    import('@xterm/addon-web-links')
  ])

  await import('@xterm/xterm/css/xterm.css')

  if (current !== attempt || !terminalHost.value) return

  const term = new Terminal({
    cursorBlink: true,
    disableStdin: !props.active,
    fontSize: 13,
    fontFamily: 'ui-monospace, SFMono-Regular, Menlo, Consolas, monospace',
    scrollback: 5000,
    theme: currentTheme()
  })

  const fit = new FitAddon()
  term.loadAddon(fit)
  term.loadAddon(new WebLinksAddon())
  term.open(terminalHost.value)
  term.onData(sendInput)

  terminal = term
  fitAddon = fit
  fitVisibleTerminal()

  resizeObserver = new ResizeObserver(fitVisibleTerminal)
  resizeObserver.observe(terminalHost.value)
  observeTheme()
}

function sendInput(data: string): void {
  if (!props.active || status.value !== 'connected') return

  if (socket?.readyState === WebSocket.OPEN) {
    socket.send(encoder.encode(data))
  } else {
    mockTerminal?.write(data)
  }
}

function sendTouchKey(key: typeof TOUCH_KEYS[number]): void {
  if ('value' in key) {
    sendInput(key.value)
    return
  }

  const introducer = terminal?.modes.applicationCursorKeysMode ? 'O' : '['
  sendInput(`\u001b${introducer}${key.direction}`)
}

function toggleKeyboard(): void {
  if (hasFocus.value) {
    terminal?.blur()
  } else if (props.active && status.value === 'connected') {
    // 直接在点击事件内聚焦，让移动浏览器允许拉起软键盘。
    terminal?.focus()
  }
}

/** 只在宿主可见并处于活动标签时调整尺寸。 */
function fitVisibleTerminal(): void {
  if (!props.active || !terminal || !terminalHost.value?.clientWidth || !terminalHost.value.clientHeight) return

  fitAddon?.fit()
  const frame = buildResizeFrame(terminal.cols, terminal.rows)
  if (frame === null || frame === lastSizeFrame) return

  if (socket?.readyState === WebSocket.OPEN) {
    socket.send(frame)
    lastSizeFrame = frame
  } else if (mockTerminal) {
    mockTerminal.resize(terminal.cols, terminal.rows)
    lastSizeFrame = frame
  }
}

/** 监听主题切换并重新着色。 */
function observeTheme(): void {
  if (themeObserver) return

  themeObserver = new MutationObserver(() => {
    if (terminal) {
      terminal.options.theme = currentTheme()
    }
  })
  themeObserver.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
}

/** 打开（或重开）终端。 */
async function open(): Promise<void> {
  if (busy.value || props.disabled || !props.active) return

  const current = ++attempt
  status.value = 'connecting'
  message.value = ''

  try {
    await ensureTerminal(current)
    if (current !== attempt) return

    // DEV 门控需在调用点，避免 mock 代码进入生产产物。
    if (import.meta.env.DEV && shouldUseMock()) {
      await startMock(current)
      return
    }

    const token = await createTerminalToken(props.hostId, {
      containerId: props.containerId,
      shell: shell.value,
      command: command.value.trim() || undefined,
      columns: terminal?.cols,
      rows: terminal?.rows
    })
    if (current !== attempt) return

    connect(buildTerminalSocketUrl({
      hostId: props.hostId,
      token: token.terminalToken,
      columns: terminal?.cols,
      rows: terminal?.rows
    }))
  } catch (error) {
    if (current !== attempt) return

    status.value = 'closed'
    message.value = error instanceof ApiRequestError
      ? error.message
      : t('container.terminal.connectFailed')

    emit('failed', {
      code: error instanceof ApiRequestError ? error.code : undefined,
      message: message.value
    })
  }
}

function onConnected(): void {
  status.value = 'connected'
  lastSizeFrame = null
  if (props.active && !props.touch) terminal?.focus()
  fitVisibleTerminal()
}

function connect(url: string): void {
  const ws = new WebSocket(url)
  ws.binaryType = 'arraybuffer'
  socket = ws

  ws.onopen = () => {
    if (socket === ws) onConnected()
  }

  // 终端输出是二进制，控制帧只在上行方向发送。
  ws.onmessage = (event: MessageEvent<ArrayBuffer>) => {
    if (socket === ws) terminal?.write(new Uint8Array(event.data))
  }

  ws.onclose = () => {
    if (socket !== ws) return

    const wasConnected = status.value === 'connected'
    socket = null
    status.value = 'closed'
    message.value = t(terminalCloseKey(wasConnected))
    terminal?.blur()
  }
}

async function startMock(current: number): Promise<void> {
  const { createMockTerminal } = await import('@/realtime/mock-terminal')
  if (current !== attempt) return

  const fake = createMockTerminal()
  mockTerminal = fake
  fake.start(
    (chunk) => {
      if (mockTerminal === fake) terminal?.write(chunk)
    },
    () => {
      if (mockTerminal !== fake) return

      mockTerminal = null
      status.value = 'closed'
      message.value = t('container.terminal.closed')
      terminal?.blur()
    }
  )

  onConnected()
}

function close(): void {
  attempt++
  const ws = socket
  socket = null
  if (ws) {
    ws.onopen = ws.onmessage = ws.onclose = null
    ws.close()
  }

  const fake = mockTerminal
  mockTerminal = null
  fake?.dispose()

  terminal?.blur()
  hasFocus.value = false
  status.value = 'idle'
  message.value = ''
}

watch(() => props.active, async (active) => {
  if (terminal) terminal.options.disableStdin = !active
  if (!active) {
    terminal?.blur()
    hasFocus.value = false
    return
  }

  await nextTick()
  measureAvailableHeight()
  fitVisibleTerminal()
})

watch(() => props.touch, (touch) => {
  if (terminal) terminal.options.theme = currentTheme()

  if (touch) {
    observeViewport()
    void nextTick(measureAvailableHeight)
    return
  }

  viewportCleanup?.()
  viewportCleanup = null
})

onMounted(() => {
  observeViewport()
  measureAvailableHeight()
})

onBeforeUnmount(() => {
  close()
  resizeObserver?.disconnect()
  themeObserver?.disconnect()
  viewportCleanup?.()
  resizeObserver = null
  themeObserver = null
  viewportCleanup = null
  fitAddon = null
  terminal?.dispose()
  terminal = null
})
</script>

<template>
  <div
    ref="rootRef"
    class="flex flex-col gap-3"
    :class="{ 'terminal-touch': props.touch }"
    :style="props.touch && availableHeight ? { '--terminal-viewport-height': `${availableHeight}px` } : undefined"
  >
    <!--
      控制条：状态药丸 + 打开/关闭 + 触屏的键盘开关。
      ⚠️ el-select 上的 w-* 必须带 `!`（AGENTS 陷阱 47）：Element Plus 把宽度写死成
      `var(--el-select-width)`，而 EP 样式表排在 uno.css 之后，同特异度下 EP 赢。
    -->
    <div class="flex flex-wrap items-center gap-2">
      <span class="terminal-status" :class="statusClass" role="status">
        <span class="terminal-status-dot" aria-hidden="true" />
        {{ t(statusLabelKey) }}
      </span>

      <el-select
        v-if="!props.touch || !busy"
        v-model="shell"
        class="!w-40"
        :disabled="busy"
        :aria-label="t('container.terminal.title')"
      >
        <el-option v-for="item in SHELLS" :key="item" :label="item" :value="item" />
      </el-select>

      <el-button
        v-if="!busy"
        type="primary"
        :disabled="props.disabled"
        @click="open"
      >
        {{ t(openLabelKey) }}
      </el-button>

      <el-button v-else @click="close">
        {{ t('container.terminal.close') }}
      </el-button>

      <code v-if="props.touch && busy" class="text-xs text-content-muted">{{ shell }}</code>

      <el-button
        v-if="props.touch && status === 'connected'"
        @pointerdown.prevent
        @click="toggleKeyboard"
      >
        {{ t(hasFocus ? 'container.terminal.hideKeyboard' : 'container.terminal.openKeyboard') }}
      </el-button>

      <el-button
        v-if="!busy"
        text
        type="primary"
        @click="showAdvanced = !showAdvanced"
      >
        {{ t('container.terminal.advanced') }}
      </el-button>
    </div>

    <el-alert
      v-if="props.disabled"
      type="info"
      :closable="false"
      :title="props.disabledReason ? t(props.disabledReason) : t('container.terminal.notRunning')"
    />

    <el-alert v-if="!props.touch || !started" type="warning" :closable="false" :title="t('container.terminal.warning')" />

    <!-- 自定义命令：折叠项。允许执行一条命令等价于「在 shell 里敲一遍」，默认不展示以免被误当成输入框。 -->
    <div v-if="showAdvanced && !busy" class="flex flex-col gap-2">
      <el-input
        v-model="command"
        :placeholder="t('container.terminal.commandPlaceholder')"
        :maxlength="2000"
        clearable
      />
      <span class="text-xs text-text-secondary">{{ t('container.terminal.commandHint') }}</span>
    </div>

    <!-- xterm 的宿主：必须有确定尺寸，否则 fit() 算不出行列数。 -->
    <div
      v-show="started"
      ref="terminalHost"
      class="terminal-host"
      @focusin="hasFocus = true"
      @focusout="hasFocus = false"
    />

    <div v-if="props.touch && status === 'connected'" class="terminal-touch-keys">
      <button
        v-for="key in TOUCH_KEYS"
        :key="key.label"
        type="button"
        @pointerdown.prevent
        @click="sendTouchKey(key)"
      >
        {{ key.label }}
      </button>
    </div>
    <div v-if="message" class="text-sm text-content-body" role="status">{{ message }}</div>
  </div>
</template>

<style scoped>
/*
  行高 / 尺寸必须精确：xterm 依据宿主元素的实际像素尺寸计算行列数，
  用 UnoCSS 的 `h-80` 一类工具类在主题切换或字体加载完成时会抖动，
  因此这里把高度与字号写在 scoped CSS 里（与 LogViewport 的做法一致）。

  高度默认 22rem，可由宿主通过 `--terminal-height` 覆盖——独立终端页
  （`ContainerTerminalView`）把「扣掉页头之后剩下的视口」给了它。
  覆盖值同样必须是**确定的高度**（像素或 calc），百分比会让 fit() 算出 0 行。
*/
.terminal-host {
  height: var(--terminal-height, 22rem);
  padding: 8px;
  overflow: hidden;
  border-radius: 6px;
  background: var(--app-terminal-bg, #1b1f27);
}

/*
  触屏形态：终端区占满「视觉视口里剩下的那块」。
  ⚠️ 高度是**确定的像素值**（`--terminal-viewport-height` 由脚本量出），
  宿主用 flex 拿到剩余空间——它的**用值**仍是确定的像素，fit() 因此算得出行列数。
  写成百分比、或父级高度不定 ⇒ fit() 会算出 0 行。
  常用键行与控制条不参与伸缩（flex: none），否则软键盘拉起时它们会被压扁。
*/
.terminal-touch {
  height: var(--terminal-viewport-height, 100dvh);
  overflow: hidden;
}

.terminal-touch > * {
  flex: none;
}

.terminal-touch .terminal-host {
  flex: 1 1 auto;
  height: auto;
  min-height: 0;
}

.terminal-touch :deep(.el-button) {
  min-height: 44px;
  margin-inline-start: 0;
}

/* 状态药丸：状态是「有没有连上」，必须一眼可见而不是一行灰字。 */
.terminal-status {
  display: inline-flex;
  align-items: center;
  gap: 0.375rem;
  padding: 0.125rem 0.5rem;
  border-radius: 999px;
  background: var(--surface-card-hover);
  color: rgb(var(--text-muted));
  font-size: 0.75rem;
  white-space: nowrap;
}

.terminal-status-dot {
  width: 0.5rem;
  height: 0.5rem;
  border-radius: 999px;
  background: rgb(var(--text-faint));
}

.terminal-status--ok .terminal-status-dot {
  background: rgb(var(--status-ok));
}

.terminal-status--busy .terminal-status-dot {
  background: rgb(var(--status-warn));
}

.terminal-status--down .terminal-status-dot {
  background: rgb(var(--status-down));
}

.terminal-touch-keys {
  display: flex;
  flex-wrap: wrap;
  gap: 4px;
}

.terminal-touch-keys button {
  min-width: 44px;
  min-height: 44px;
  padding: 0 6px;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-sm);
  background: var(--surface-card);
  color: rgb(var(--text-body));
  font-family: monospace;
  /* 字号压到 12px：8 个常用键在 390px 宽的屏上要占两行才放得下 */
  font-size: 0.75rem;
}
</style>
