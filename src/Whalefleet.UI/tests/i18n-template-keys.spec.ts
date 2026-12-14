import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'

import { describe, expect, it } from 'vitest'

import en from '../src/locales/en-US.json'
import zh from '../src/locales/zh-CN.json'

/**
 * 模板里引用的 i18n key 必须**已登记**。
 *
 * ## 为什么这道守卫是必需的
 * 词条文件漏登记一个 key 时，**所有现有检查都是绿的**：
 * · 「中英 key 集合一致」——两边同时缺，集合照样一致；
 * · 「每条词条都能编译」——缺的 key 压根不在集合里，不会被遍历到；
 * · `pnpm typecheck` 是**空跑**（根 tsconfig 是 solution 形态，`vue-tsc --noEmit` 一个文件都不检查）；
 * · `pnpm build` 只做打包，同样不报「key 不存在」。
 *
 * 而症状是**页面上直接显示原始 key 路径**——实测就发生在告警规则页：
 * 副标题渲染成 `page.alerts.subtitle`，一个页面上出现英文 key 字符串。
 *
 * 因此这里扫源码里所有 `t('字面量')` 调用，逐个对照两个语言包。
 */

/**
 * 源码根目录（`src/`）。
 *
 * 用 `process.cwd()` 而不是 `import.meta.url`：vitest 的运行环境里
 * `import.meta.url` 不是 file URL（`fileURLToPath` 会抛「The URL must be of scheme file」），
 * 而 vitest 的工作目录就是 `src/Whalefleet.UI`，`src/` 就在它下面。
 */
const SRC_ROOT = join(process.cwd(), 'src')

/**
 * 把嵌套词条摊平成点号键。
 */
function flatten(node: unknown, prefix = ''): Record<string, string> {
  const out: Record<string, string> = {}
  if (typeof node !== 'object' || node === null) return out
  for (const [key, value] of Object.entries(node as Record<string, unknown>)) {
    const path = prefix ? `${prefix}.${key}` : key
    if (typeof value === 'string') {
      out[path] = value
    } else {
      Object.assign(out, flatten(value, path))
    }
  }
  return out
}

/**
 * 去掉注释：注释里出现的 `t('...')` 只是举例，不是真的引用。
 *
 * 顺序有讲究——先去掉 HTML 注释与块注释，再去掉行注释；
 * 行注释的正则不匹配 `://`，免得把 URL 里的双斜杠当成注释起点。
 */
function stripComments(source: string): string {
  return source
    .replace(/<!--[\s\S]*?-->/g, '')
    .replace(/\/\*[\s\S]*?\*\//g, '')
    .replace(/(^|[^:])\/\/[^\n]*/g, '$1')
}

/**
 * 递归收集 `.vue` 文件。
 */
function collectVueFiles(dir: string): string[] {
  const out: string[] = []

  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry)

    if (statSync(full).isDirectory()) {
      out.push(...collectVueFiles(full))
      continue
    }

    if (full.endsWith('.vue')) {
      out.push(full)
    }
  }

  return out
}

/**
 * 扫出源码里所有 `t('字面量')` 的 key。
 *
 * 只认**字面量**：`` t(`a.${b}`) `` 这类拼接出来的 key 无法静态判定，跳过。
 */
function collectTemplateKeys(files: string[]): Map<string, string[]> {
  const usage = new Map<string, string[]>()
  const pattern = /\bt\(\s*(['"])([^'"]+)\1\s*\)/g

  for (const file of files) {
    const source = stripComments(readFileSync(file, 'utf8'))
    let match: RegExpExecArray | null

    while ((match = pattern.exec(source)) !== null) {
      const key = match[2] as string
      const list = usage.get(key) ?? []
      list.push(file.replace(SRC_ROOT, ''))
      usage.set(key, list)
    }
  }

  return usage
}

const enFlat = flatten(en)
const zhFlat = flatten(zh)
const usage = collectTemplateKeys(collectVueFiles(SRC_ROOT))

describe('模板引用的 i18n key', () => {
  it('源码里确实扫到了 key（否则这道守卫是空跑）', () => {
    expect(usage.size).toBeGreaterThan(50)
  })

  it('模板里引用的 key 在中英文语言包里都已登记', () => {
    const missing: string[] = []

    for (const [key, files] of usage) {
      if (!zhFlat[key]) {
        missing.push(`zh-CN 缺少 ${key}（${files[0]}）`)
      }

      if (!enFlat[key]) {
        missing.push(`en-US 缺少 ${key}（${files[0]}）`)
      }
    }

    expect(missing).toEqual([])
  })
})