#!/usr/bin/env node
/**
 * 找出 src 里 `t('...')` 用到的、但两个语言包里都**没有**的词条键。
 *
 * 为什么要它：vue-i18n 对缺失键**只告警不报错**，界面上直接显示一串 key 路径
 * （AGENTS.md 前端约定里明确禁止这种拼法）。编译、lint、单测全绿，
 * 只有真正渲染到那一句才会炸——所以必须静态扫一遍。
 *
 * 用法：node scripts/check-locale-keys.mjs [src 目录]
 */
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join, relative } from 'node:path'

const root = process.argv[2] ?? 'src'
const localeDir = join(root, 'locales')

function walk(dir, out = []) {
  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry)
    const st = statSync(full)
    if (st.isDirectory()) walk(full, out)
    else if (/\.(vue|ts)$/.test(entry)) out.push(full)
  }
  return out
}

function flatten(obj, prefix = '', out = new Set()) {
  for (const [k, v] of Object.entries(obj ?? {})) {
    const key = prefix ? `${prefix}.${k}` : k
    if (v && typeof v === 'object' && !Array.isArray(v)) flatten(v, key, out)
    else out.add(key)
  }
  return out
}

function collectKeys(text) {
  const keys = new Set()
  // t('a.b.c') / t("a.b.c") —— 模板字符串与变量不做静态判断
  const re = /\bt\(\s*'([a-zA-Z0-9_.]+)'/g
  let m
  while ((m = re.exec(text))) keys.add(m[1])
  return keys
}

const locales = {}
for (const name of ['zh-CN', 'en-US']) {
  const raw = readFileSync(join(localeDir, `${name}.json`), 'utf8')
  locales[name] = flatten(JSON.parse(raw))
}

const used = new Map()
for (const file of walk(root)) {
  const text = readFileSync(file, 'utf8')
  for (const key of collectKeys(text)) {
    if (!used.has(key)) used.set(key, [])
    used.get(key).push(relative(root, file))
  }
}

const missing = []
for (const [key, files] of used) {
  const inZh = locales['zh-CN'].has(key)
  const inEn = locales['en-US'].has(key)
  if (!inZh || !inEn) {
    missing.push({ key, zh: inZh, en: inEn, files: files.slice(0, 3) })
  }
}

console.log(`扫描文件：${walk(root).length}，用到键：${used.size}`)
console.log(`语言包键数：zh-CN ${locales['zh-CN'].size} / en-US ${locales['en-US'].size}`)
console.log(`缺失或单边缺失：${missing.length}`)
for (const m of missing) {
  const flags = `${m.zh ? '' : 'zh缺失 '}${m.en ? '' : 'en缺失 '}`
  console.log(`  ${m.key}  [${flags.trim()}]  ← ${m.files.join(', ')}`)
}
process.exit(0)
