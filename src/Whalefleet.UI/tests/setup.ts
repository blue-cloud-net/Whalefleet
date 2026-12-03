import { config } from '@vue/test-utils'

// 全局桩：Element Plus 在 jsdom 下部分组件需要 ResizeObserver
globalThis.ResizeObserver = class {
  observe() {}
  unobserve() {}
  disconnect() {}
}

/**
 * 全局桩：`localStorage`（仅在缺失时补上）。
 *
 * ## 为什么需要它
 * Node 22+ 自带一个**内置** `localStorage` 全局，但没给 `--localstorage-file`
 * 时它不可用——访问时只会打印一条 ExperimentalWarning 并给出 `undefined`。
 * 而 vitest 的 jsdom 环境把这个内置全局照搬到了 `globalThis`，
 * 于是 `window.localStorage` 拿到的是 `undefined` 而不是 jsdom 的实现：
 *
 * > TypeError: Cannot read properties of undefined (reading 'getItem')
 *
 * 崩在 `src/locales/index.ts` 的 `resolveInitialLocale()`——
 * 任何 import 到 `src/locales` 的用例都会**整份文件挂掉**（不是单条用例失败），
 * 症状看起来像「测试文件写错了」，与它真正的原因八竿子打不着。
 *
 * 这里补一个内存版实现：**只在缺失时补**，jsdom 自己有实现时一律不碰。
 */
const win = globalThis.window as (Window & typeof globalThis) | undefined
if (win && !win.localStorage) {
  const mem = new Map<string, string>()
  const stub: Storage = {
    getItem: (key: string) => (mem.has(key) ? mem.get(key)! : null),
    setItem: (key: string, value: string) => void mem.set(key, String(value)),
    removeItem: (key: string) => void mem.delete(key),
    clear: () => mem.clear(),
    key: (index: number) => Array.from(mem.keys())[index] ?? null,
    get length() {
      return mem.size
    }
  }
  // ⚠️ 用 defineProperty 而不是直接赋值：`localStorage` 在 DOM 规范里是**只读访问器**，
  // 直接赋值在严格模式（ESM）下会抛 TypeError，反而把整个测试环境带崩。
  try {
    Object.defineProperty(win, 'localStorage', {
      value: stub,
      configurable: true,
      writable: true
    })
  } catch {
    // 极端环境下不可定义：此时只能放弃桩（相关用例会以明确的 TypeError 失败，而不是静默）
  }
}

config.global.stubs = {
  transition: false
}
