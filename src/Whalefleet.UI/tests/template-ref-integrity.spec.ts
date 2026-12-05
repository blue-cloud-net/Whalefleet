import { describe, expect, it } from 'vitest'
import { readdirSync, readFileSync, statSync } from 'node:fs'
import { join } from 'node:path'

/**
 * 「脚本 ref 与模板 ref 同名」的守卫。
 *
 * ## 守的是什么
 *
 * Vue 的模板 ref 靠**同名**绑定：脚本里写
 *
 * ```ts
 * const operationDialogs = ref<InstanceType<typeof ContainerOperationDialogs> | null>(null)
 * ```
 *
 * 模板里必须写 `ref="operationDialogs"`，否则脚本那个 ref **永远是 `null`**。
 *
 * ## 为什么这条必须用测试守
 *
 * 调用点几乎都写成 `operationDialogs.value?.openRename()` ——
 * **可选链把「未挂载」这件事整个吞掉**：
 *
 * - 不报错、不告警、构建通过、类型检查通过；
 * - 单测如果只测逻辑不测挂载，同样全绿；
 * - 用户侧症状是「点了重命名 / 编辑并重建 / 复制 / 重建 / 追加挂载 / 终止，**什么都没发生**」。
 *
 * 0.20.0 的移动端适配就踩过这个坑：`ContainersView.vue` 与
 * `ContainerInspectView.vue` 的 `<ContainerOperationDialogs>` 都漏了模板 ref，
 * 七个操作对话框**从界面点不开**（既存缺陷，HEAD 里就有）。
 *
 * ## 为什么用静态扫描而不是挂组件测
 *
 * 挂组件要造一堆上下文（路由、store、mock），成本高且脆；
 * 而这个缺陷是**纯文本层面**的：声明了 `ref<InstanceType<…>>` 却没在模板里
 * 用同名 `ref="…"` 绑它。扫源码就能查准，也不会漏掉「某个分支才渲染」的组件。
 *
 * ## 判据
 *
 * - 声明侧：`const <名字> = ref<InstanceType<...>>(...)`（或 `ref<InstanceType<...> | null>(null)`）。
 * - 绑定侧：模板里出现 `ref="<名字>"`。
 *
 * ⚠️ 只扫 `<script setup>` 里**顶层**的 `const` 声明——
 * 函数内部的局部 ref 不需要模板绑定。
 */

const SRC = 'src'

/** 递归收集所有 `.vue` 文件。 */
function collectVueFiles(dir: string): string[] {
  const out: string[] = []

  for (const entry of readdirSync(dir)) {
    const full = join(dir, entry)
    if (statSync(full).isDirectory()) {
      out.push(...collectVueFiles(full))
    } else if (entry.endsWith('.vue')) {
      out.push(full)
    }
  }

  return out
}

/**
 * 顶层 `const <名字> = ref<InstanceType<…>>(…)` 的名字。
 *
 * ⚠️ **只取顶层**：函数体内部的 `const x = ref<InstanceType<…>>` 是局部量，
 * 不参与模板 ref 绑定。按「缩进为 0」过滤。
 */
function declaredTemplateRefs(source: string): string[] {
  const names: string[] = []
  const pattern = /^const\s+([A-Za-z_$][\w$]*)\s*=\s*ref\s*<\s*InstanceType\s*</gm

  let match = pattern.exec(source)
  while (match !== null) {
    names.push(match[1])
    match = pattern.exec(source)
  }

  return names
}

describe('模板 ref 与脚本 ref 同名', () => {
  const files = collectVueFiles(SRC)
  const mismatches: string[] = []

  for (const file of files) {
    const source = readFileSync(file, 'utf8')

    for (const name of declaredTemplateRefs(source)) {
      const bound = new RegExp(`\\bref\\s*=\\s*["']${name}["']`).test(source)
      if (!bound) mismatches.push(`${file}: 声明了 ${name}，模板里没有 ref="${name}"`)
    }
  }

  it('声明了 ref<InstanceType<…>> 的地方都在模板里绑了同名 ref', () => {
    expect(mismatches).toEqual([])
  })

  it('扫描确实覆盖到了文件（防止规则写错导致空跑）', () => {
    expect(files.length).toBeGreaterThan(50)
  })
})
