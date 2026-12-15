// 从项目真实依赖的 Carbon 图标集生成原型用的 icons.css。
//
// 为什么不用 CDN 或手写路径：
//   · 原型要离线可开、截图可复现，CDN 会让「图没出来」变成环境问题；
//   · 手写 SVG 路径必然与产品里的图标漂移，而图标名写错在 UnoCSS 里是**静默失败**
//     （只 warn 不报错，表现为底色方块在、图形不见）——原型不能带上这个坑。
//
// 用法（在工作树里，node 可用即可）：
//   node docs/v0.20.0/prototype/tools/gen-icons.mjs
//
// 产物：assets/icons.css。每个图标一条 `--ico` 变量 + 一个 `.i-carbon-<name>` 类，
// 配合 proto.css 的 `.ico`（mask + currentColor）使用，颜色跟随文字色、亮暗自动跟随。

import { writeFileSync } from 'node:fs'
import { createRequire } from 'node:module'
import { fileURLToPath } from 'node:url'

// 脚本在 docs/ 下，Node 的向上查找到不了 src/Whalefleet.UI/node_modules，
// 因此显式以 UI 包的 package.json 为锚点解析依赖。
const require = createRequire(
  fileURLToPath(new URL('../../../../src/Whalefleet.UI/package.json', import.meta.url))
)
const carbon = require('@iconify-json/carbon/icons.json')

/**
 * 原型用到的图标。写错名字会在下面硬拦，而不是静默丢图标。
 * 清单刻意留得宽一些：并行出图时各组只允许用这里已有的图标，
 * 谁也不必去改这个共享文件（并发改同一文件必然互相覆盖）。
 */
const ICONS = [
  // 壳层与导航
  'menu', 'close', 'notification', 'notification-new', 'search', 'filter', 'filter-edit',
  'filter-remove', 'edit-filter', 'renew', 'reset', 'undo', 'redo', 'rotate', 'settings',
  'settings-adjust', 'settings-services', 'user', 'user-avatar', 'user-multiple', 'user-role',
  'user-follow', 'group', 'tools', 'catalog', 'container-registry',
  'chevron-right', 'chevron-down', 'chevron-left', 'arrow-left', 'arrow-right', 'arrow-up',
  'arrow-down', 'caret-left', 'caret-right', 'caret-down', 'caret-up',
  'side-panel-open', 'open-panel-left', 'open-panel-right',
  'overflow-menu-horizontal', 'overflow-menu-vertical', 'add', 'add-alt', 'checkmark',
  'checkmark-filled', 'checkmark-outline', 'checkbox', 'checkbox-checked', 'radio-button',
  'circle-dash', 'list', 'grid', 'row', 'column', 'tree-view', 'move', 'draggable',
  'launch', 'share', 'bookmark', 'star', 'pin', 'view', 'save',
  // 资源
  'container-software', 'image', 'archive', 'data-volume', 'network-3', 'layers', 'cube',
  'data-center', 'dashboard', 'activity', 'terminal', 'document', 'document-add', 'folder',
  'folder-add', 'folder-off', 'events', 'data-base', 'data-refinery', 'delivery', 'flow',
  'connection', 'unplug', 'tag', 'tag-group', 'cloud', 'api', 'code', 'debug', 'security', 'policy',
  // 动作
  'play', 'stop', 'restart', 'pause', 'trash-can', 'edit', 'download', 'upload', 'copy',
  'text-align-left', 'document-view', 'chart-line', 'chart-line-data', 'meter', 'meter-alt',
  'calendar', 'time', 'hourglass', 'sort-ascending', 'sort-descending', 'arrows-vertical',
  'clean',
  // 状态
  'warning', 'warning-alt', 'warning-square', 'error', 'error-outline', 'misuse', 'unknown',
  'information', 'information-square', 'help', 'cloud-offline', 'cloud-satellite', 'locked',
  'unlocked', 'password',
  // v2 新增：底栏 / 详情标签 / 日志与终端 / 横屏示例
  'text-wrap', 'keyboard', 'phone', 'tablet', 'laptop', 'recently-viewed',
  'dot-mark', 'circle-filled', 'batch-job', 'select-window', 'subtract',
  'view-off', 'document-download', 'folder-details', 'machine-learning',
  'sight', 'align-horizontal-left', 'chart-column', 'report',
  // 手机壳层的状态栏装饰
  'battery-full', 'wifi'
]

const missing = ICONS.filter((name) => !(name in carbon.icons))
if (missing.length > 0) {
  throw new Error(`[gen-icons] Carbon 里没有这些图标：\n  - ${missing.join('\n  - ')}`)
}

const width = carbon.width ?? 32
const height = carbon.height ?? 32

function toDataUri(body) {
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${width} ${height}" fill="#000">${body}</svg>`
  return `url("data:image/svg+xml,${encodeURIComponent(svg)}")`
}

const lines = [
  '/* 由 tools/gen-icons.mjs 生成，请勿手改。来源：@iconify-json/carbon */',
  '/* 用法：<span class="ico i-carbon-menu"></span>（.ico 定义在 proto.css） */'
]

for (const name of ICONS) {
  const icon = carbon.icons[name]
  lines.push(`.i-carbon-${name} { --ico: ${toDataUri(icon.body)}; }`)
}

const out = fileURLToPath(new URL('../assets/icons.css', import.meta.url))
writeFileSync(out, lines.join('\n') + '\n', 'utf-8')
console.log(`[gen-icons] 写入 ${out}（${ICONS.length} 个图标）`)
