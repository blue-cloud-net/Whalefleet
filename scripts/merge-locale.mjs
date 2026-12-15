#!/usr/bin/env node
/**
 * 词条片段深合并（开发期辅助工具，不参与生产构建）。
 *
 * ## 为什么需要它
 *
 * 手机端适配是一次**多代理并行**的改动：每个代理只负责自己那几个页面，
 * 但都要新增 i18n 词条。如果让每个代理都去改 `src/locales/zh-CN.json`，
 * 它们会**互相覆盖**（两个进程各写一整个文件，后写的把先写的抹掉，
 * 而且 git 层面看不出谁丢了词条——最后就是「某几条文案变成了 key 路径」）。
 *
 * 所以约定改成：代理**只报告**「key → 中文 / 英文」，主会话把这些词条写成
 * 一个片段文件，再由本工具统一深合并进两个语言包。合并是机械操作，
 * 不依赖手改大 JSON，也不会漏。
 *
 * ## 用法
 *
 * ```
 * node scripts/merge-locale.mjs <片段.json>
 * ```
 *
 * 片段文件的形状（两个语言都必须在）：
 *
 * ```json
 * {
 *   "zh-CN": { "mobile": { "containers": { "apply": "应用" } } },
 *   "en-US": { "mobile": { "containers": { "apply": "Apply" } } }
 * }
 * ```
 *
 * ## 行为
 *
 * - **深合并**：片段里已有的键覆盖语言包里的同名键；没有的键追加到父对象末尾。
 * - **冲突即报错**：片段里的值与语言包里的值**不同**时直接失败并打印路径。
 *   这不是繁琐——同一个 key 在两种语言里给出不同语义的事故在仓库里发生过
 *   （`container.health.starting` 一度中英不同义），必须在合并这一步拦住。
 * - **中英键集合一致**：片段里 zh 与 en 的键集合必须相同，否则失败。
 * - 写回时保持仓库既有格式：2 空格缩进 + 末尾换行。
 *
 * ⚠️ **已知副作用：整数样式的键会被挪到前面。**
 * JS 对象把 `"1909"` 这类**整数样式**的键排在所有字符串键之前（语言自身规定，
 * 与插入顺序无关），所以 `JSON.parse` 再 `JSON.stringify` 之后，
 * 仓库里 `variables.error` 那种「`nameInvalid` 与 `"1909"`/`"1913"`/`"1914"` 并列」
 * 的对象里，数字键会被提到前面、`nameInvalid` 被挪到后面。
 * 这**不影响语义**（vue-i18n 按点号路径查找，键序无意义；守卫测试比对的是键集合），
 * 但会让语言包的 diff 多出几行挪位。合并只在每轮末尾做一次，噪声可控。
 */

import { readFileSync, writeFileSync } from 'node:fs'

const [, , fragmentPath] = process.argv

if (!fragmentPath) {
  console.error('用法：node scripts/merge-locale.mjs <片段.json>')
  process.exit(1)
}

const LOCALES = ['zh-CN', 'en-US']
const localeDir = 'src/Whalefleet.UI/src/locales'

/** 把嵌套对象摊平成点号键，便于比对与定位冲突。 */
function flatten(node, prefix = '', out = {}) {
  if (typeof node !== 'object' || node === null) return out

  for (const [key, value] of Object.entries(node)) {
    const path = prefix ? `${prefix}.${key}` : key
    if (typeof value === 'string') out[path] = value
    else Object.assign(out, flatten(value, path, out))
  }

  return out
}

/**
 * 深合并 `source` 到 `target`；同键值不同则记进 conflicts。
 *
 * ⚠️ **字符串键不能同时拥有子键**：`mobile.hosts.connection` 是字符串「连接」，
 * 而 `mobile.hosts.connection.socket` 又是一个对象——JSON 里同一个键不能既是
 * 字符串又是对象。这种情况**必须报错**，不能「把字符串换成对象」——
 * 那会静默丢掉标签文案，而症状是界面上某一行的键值对整块消失。
 */
function merge(target, source, path, conflicts) {
  for (const [key, value] of Object.entries(source)) {
    const nextPath = path ? `${path}.${key}` : key

    if (typeof value === 'object' && value !== null) {
      if (typeof target[key] === 'string') {
        conflicts.push({
          path: nextPath,
          existing: target[key],
          incoming: '(对象)',
          fatal: '该键已是字符串，不能再有子键'
        })
        continue
      }
      if (typeof target[key] !== 'object' || target[key] === null) {
        target[key] = {}
      }
      merge(target[key], value, nextPath, conflicts)
      continue
    }

    if (typeof target[key] === 'object' && target[key] !== null) {
      conflicts.push({
        path: nextPath,
        existing: '(对象)',
        incoming: value,
        fatal: '该键已是对象，不能再是字符串'
      })
      continue
    }

    if (target[key] !== undefined && target[key] !== value) {
      conflicts.push({ path: nextPath, existing: target[key], incoming: value })
    }

    target[key] = value
  }

  return target
}

const fragment = JSON.parse(readFileSync(fragmentPath, 'utf8'))

for (const locale of LOCALES) {
  if (typeof fragment[locale] !== 'object' || fragment[locale] === null) {
    throw new Error(`片段缺少 ${locale} 段`)
  }
}

const zhKeys = Object.keys(flatten(fragment['zh-CN'])).sort()
const enKeys = Object.keys(flatten(fragment['en-US'])).sort()

if (zhKeys.join('\n') !== enKeys.join('\n')) {
  const onlyZh = zhKeys.filter((key) => !enKeys.includes(key))
  const onlyEn = enKeys.filter((key) => !zhKeys.includes(key))

  throw new Error(
    `片段的中英键集合不一致。\n  只在 zh-CN：${onlyZh.join(', ') || '（无）'}\n  只在 en-US：${onlyEn.join(', ') || '（无）'}`
  )
}

let changed = 0

for (const locale of LOCALES) {
  const path = `${localeDir}/${locale}.json`
  const target = JSON.parse(readFileSync(path, 'utf8'))
  const conflicts = []

  merge(target, fragment[locale], '', conflicts)

  if (conflicts.length > 0) {
    console.error(`✖ ${locale} 有 ${conflicts.length} 处值冲突：`)
    for (const item of conflicts) {
      console.error(`  ${item.path}\n    现有：${item.existing}\n    传入：${item.incoming}`)
      if (item.fatal) console.error(`    原因：${item.fatal}`)
    }
    process.exit(1)
  }

  const output = `${JSON.stringify(target, null, 2)}\n`
  const before = readFileSync(path, 'utf8')

  if (output !== before) {
    writeFileSync(path, output, 'utf8')
    changed += 1
    console.log(`已更新 ${path}`)
  } else {
    console.log(`无变化 ${path}`)
  }
}

console.log(`完成：合并 ${zhKeys.length} 条词条，更新 ${changed} 个语言包。`)
