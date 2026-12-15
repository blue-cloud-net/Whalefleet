import { describe, expect, it, afterEach } from 'vitest'
import { mount, type VueWrapper } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { i18n } from '../src/locales'
import zh from '../src/locales/zh-CN.json'
import en from '../src/locales/en-US.json'
import MobileDangerConfirm, {
  DANGER_CONFIRM_KEYS,
  dangerConfirmCopy,
  type DangerConfirmMode,
  type DangerTranslate
} from '../src/components/common/MobileDangerConfirm.vue'

/**
 * 危险确认的**两档文案互不相同**（0.20.0 移动端适配，任务 S12）。
 *
 * ## 守的是什么
 *
 * AGENTS.md 陷阱 84：**同一个对话框的不同档位必须有不同的标题与副标题**。
 * 副标题是用户点「确认」前**唯一的判断依据**——
 * 「删一个具名容器」与「清一批无名镜像」共用一句话，
 * 用户就不知道自己点下去会发生什么。
 *
 * ## 为什么用**纯函数**来守
 *
 * 文案由 `dangerConfirmCopy(mode, params, translate)` 生成：
 * 它不碰组件状态、不读全局单例，只把「档位 + 范围」翻译成一组文案。
 * 于是「各档文案互不相同」这条约束可以**脱离界面**直接断言——
 * 不用挂组件、不用点按钮，也不会因为渲染时序而漏判。
 *
 * ## 词条还没进语言包时怎么办
 *
 * 本文件自带一份**测试用词条**（`FIXTURES`），并在用例开始前登记进 i18n 实例，
 * 这样「副标题写清主机 + 动作 + 对象」这条断言**现在就能生效**。
 * 语言包合并之后，`describe('语言包合并后')` 那组用例会接手，
 * 校验「语言包里的文案与这里的样例一致」——
 * 防止实现与词条各写各的。
 */

/** 本用例自带的样例词条（语言包合并前用它们渲染，合并后用来对账）。 */
const FIXTURES = {
  'zh-CN': {
    mobile: {
      danger: {
        name: {
          title: '{action}{object}',
          subtitle: '确认范围：{host} 上的 {object}（{action}）。此操作不可撤销。',
          confirm: '确认删除',
          placeholder: '输入资源名以确认',
          prompt: '输入 **{object}** 以确认。',
          fieldLabel: '确认输入',
          matched: '确认内容匹配。',
          mismatch: '输入与 {object} 不一致。'
        },
        phrase: {
          title: '{action}{scope}',
          subtitle: '确认范围：{host} 上的 {scope}（{action}）。此操作不可撤销。',
          confirm: '确认清理',
          placeholder: '输入固定短语以确认',
          prompt: '输入 **{phrase}** 以确认。',
          fieldLabel: '确认输入',
          matched: '确认内容匹配。',
          mismatch: '输入与 {phrase} 不一致。'
        }
      }
    }
  },
  'en-US': {
    mobile: {
      danger: {
        name: {
          title: '{action} {object}',
          subtitle: 'Scope: {object} on {host} ({action}). This cannot be undone.',
          confirm: 'Confirm delete',
          placeholder: 'Type the resource name to confirm',
          prompt: 'Type **{object}** to confirm.',
          fieldLabel: 'Confirmation',
          matched: 'Confirmation matches.',
          mismatch: 'Input does not match {object}.'
        },
        phrase: {
          title: '{action} {scope}',
          subtitle: 'Scope: {scope} on {host} ({action}). This cannot be undone.',
          confirm: 'Confirm prune',
          placeholder: 'Type the confirmation phrase to confirm',
          prompt: 'Type **{phrase}** to confirm.',
          fieldLabel: 'Confirmation',
          matched: 'Confirmation matches.',
          mismatch: 'Input does not match {phrase}.'
        }
      }
    }
  }
} as const

/**
 * 把样例词条登记进 i18n 实例。
 *
 * ⚠️ 语言包里**已经有**同名词条时以语言包为准——
 * 这样「合并之后」的行为不需要改用例。
 */
function registerFixtures(): void {
  for (const locale of ['zh-CN', 'en-US'] as const) {
    const current = i18n.global.messages.value[locale] as Record<string, unknown>
    const fixture = FIXTURES[locale] as unknown as Record<string, unknown>

    const merged = {
      ...current,
      mobile: {
        ...(current.mobile as Record<string, unknown> | undefined),
        ...(fixture.mobile as Record<string, unknown>)
      }
    }

    // 词条对象的形状由语言包本身决定，这里按 vue-i18n 期望的类型登记。
    i18n.global.setLocaleMessage(
      locale,
      merged as Parameters<typeof i18n.global.setLocaleMessage>[1]
    )
  }
  i18n.global.locale.value = 'zh-CN'
}

registerFixtures()

/** 用真实 i18n 实例翻译（缺词条时 vue-i18n 返回 key 路径，只告警不报错）。 */
const translate: DangerTranslate = (key, named) =>
  named === undefined ? i18n.global.t(key) : i18n.global.t(key, named)

const PARAMS = {
  host: 'prod-nas-01',
  action: '删除',
  objectName: 'web-api',
  scope: '未使用镜像',
  phrase: '确认清理'
} as const

/** 两档各自的文案。 */
function copies(): Record<DangerConfirmMode, ReturnType<typeof dangerConfirmCopy>> {
  return {
    name: dangerConfirmCopy('name', PARAMS, translate),
    phrase: dangerConfirmCopy('phrase', PARAMS, translate)
  }
}

afterEach(() => {
  document.body.innerHTML = ''
})

describe('危险确认的两档文案', () => {
  it('两档的标题与副标题互不相同', () => {
    const { name, phrase } = copies()

    expect(name.title).not.toBe(phrase.title)
    expect(name.subtitle).not.toBe(phrase.subtitle)
  })

  it('两档的确认按钮文字与输入占位符也互不相同', () => {
    const { name, phrase } = copies()

    expect(name.confirmLabel).not.toBe(phrase.confirmLabel)
    expect(name.placeholder).not.toBe(phrase.placeholder)
  })

  it('两档各用各的词条（key 集合不相交）', () => {
    const nameKeys = Object.values(DANGER_CONFIRM_KEYS.name)
    const phraseKeys = Object.values(DANGER_CONFIRM_KEYS.phrase)

    for (const key of nameKeys) {
      expect(phraseKeys).not.toContain(key)
    }
    expect(new Set([...nameKeys, ...phraseKeys]).size).toBe(nameKeys.length + phraseKeys.length)
  })

  it('两档的期望输入不同：name 档要资源名，phrase 档要固定短语', () => {
    const { name, phrase } = copies()

    expect(name.expected).toBe('web-api')
    expect(phrase.expected).toBe('确认清理')
  })

  it('副标题写清「主机 + 动作 + 对象 / 范围」', () => {
    const { name, phrase } = copies()

    // name 档：主机 + 动作 + 资源名
    expect(name.subtitle).toContain('prod-nas-01')
    expect(name.subtitle).toContain('删除')
    expect(name.subtitle).toContain('web-api')

    // phrase 档：主机 + 动作 + 范围
    expect(phrase.subtitle).toContain('prod-nas-01')
    expect(phrase.subtitle).toContain('删除')
    expect(phrase.subtitle).toContain('未使用镜像')
  })
})

/**
 * 界面上的两档：**标题不同** + **输入不匹配时提交禁用**。
 */
describe('危险确认对话框', () => {
  async function mountConfirm(
    props: Record<string, unknown>
  ): Promise<{ wrapper: VueWrapper; confirm: HTMLButtonElement }> {
    const wrapper = mount(MobileDangerConfirm, {
      props: { modelValue: true, ...props } as never,
      global: { plugins: [ElementPlus, i18n] },
      attachTo: document.body
    })

    await wrapper.vm.$nextTick()
    await wrapper.vm.$nextTick()

    const buttons = Array.from(
      document.body.querySelectorAll<HTMLButtonElement>('.danger-confirm-button')
    )
    const confirm = buttons.find((button) => button.classList.contains('is-danger'))
    if (!confirm) throw new Error('确认按钮没渲染出来')

    return { wrapper, confirm }
  }

  function input(): HTMLInputElement {
    const field = document.body.querySelector<HTMLInputElement>('.danger-confirm-input')
    if (!field) throw new Error('输入框没渲染出来')
    return field
  }

  function type(value: string): void {
    const field = input()
    field.value = value
    field.dispatchEvent(new Event('input'))
  }

  /** 取当前渲染出来的标题与副标题。 */
  function head(): { title: string; subtitle: string } {
    return {
      title: document.body.querySelector('.danger-confirm-title')?.textContent ?? '',
      subtitle: document.body.querySelector('.danger-confirm-subtitle')?.textContent ?? ''
    }
  }

  it('name 档：输入不匹配时提交按钮禁用，匹配后放开', async () => {
    const { wrapper, confirm } = await mountConfirm({
      mode: 'name',
      host: 'prod-nas-01',
      action: '删除',
      objectName: 'web-api'
    })

    // 还没输 ⇒ 禁用
    expect(confirm.disabled).toBe(true)

    // 输错了 ⇒ 仍然禁用，而且给的是一句可读的原因
    type('web')
    await wrapper.vm.$nextTick()
    expect(confirm.disabled).toBe(true)
    expect(document.body.textContent).toContain('输入与 web-api 不一致')

    // 输对了 ⇒ 放开
    type('web-api')
    await wrapper.vm.$nextTick()
    expect(confirm.disabled).toBe(false)

    wrapper.unmount()
  })

  it('phrase 档：输入不匹配时提交按钮禁用，匹配后放开', async () => {
    const { wrapper, confirm } = await mountConfirm({
      mode: 'phrase',
      host: 'prod-nas-01',
      action: '清理',
      scope: '未使用镜像',
      phrase: '确认清理'
    })

    expect(confirm.disabled).toBe(true)

    type('确认')
    await wrapper.vm.$nextTick()
    expect(confirm.disabled).toBe(true)

    type('确认清理')
    await wrapper.vm.$nextTick()
    expect(confirm.disabled).toBe(false)

    wrapper.unmount()
  })

  it('两档渲染出来的标题与副标题不同，且都带主机名', async () => {
    const { wrapper: nameWrapper } = await mountConfirm({
      mode: 'name',
      host: 'prod-nas-01',
      action: '删除',
      objectName: 'web-api'
    })
    const name = head()
    nameWrapper.unmount()
    document.body.innerHTML = ''

    const { wrapper: phraseWrapper } = await mountConfirm({
      mode: 'phrase',
      host: 'prod-nas-01',
      action: '清理',
      scope: '未使用镜像',
      phrase: '确认清理'
    })
    const phrase = head()
    phraseWrapper.unmount()

    // 两档都写出了主机名（确认范围的一部分）
    expect(name.subtitle).toContain('prod-nas-01')
    expect(phrase.subtitle).toContain('prod-nas-01')
    // 两档的标题与副标题都不同
    expect(name.title).not.toBe(phrase.title)
    expect(name.subtitle).not.toBe(phrase.subtitle)
  })
})

/**
 * 语言包合并之后的**对账**。
 *
 * ⚠️ 语言包里还没有这些 key 时整组跳过——合并之后这组用例会接手，
 * 校验「语言包里的文案与本文件的样例一致」。
 */
const localeHasKeys = (() => {
  const mobile = (zh as Record<string, unknown>).mobile as Record<string, unknown> | undefined
  const danger = mobile?.danger as Record<string, unknown> | undefined
  return Boolean(danger?.name && danger?.phrase)
})()

describe.skipIf(!localeHasKeys)('语言包合并后', () => {
  /** 取语言包里某一档的词条。 */
  function dangerOf(source: unknown): Record<string, Record<string, string>> {
    const mobile = (source as Record<string, unknown>).mobile as Record<string, unknown>
    return mobile.danger as Record<string, Record<string, string>>
  }

  it('中文词条与样例一致', () => {
    const danger = dangerOf(zh)
    const fixture = FIXTURES['zh-CN'].mobile.danger

    for (const mode of ['name', 'phrase'] as const) {
      for (const key of Object.keys(DANGER_CONFIRM_KEYS[mode]) as (keyof typeof DANGER_CONFIRM_KEYS.name)[]) {
        expect(danger[mode]?.[key], `${mode}.${key}`).toBe(fixture[mode][key])
      }
    }
  })

  it('英文词条与样例一致', () => {
    const danger = dangerOf(en)
    const fixture = FIXTURES['en-US'].mobile.danger

    for (const mode of ['name', 'phrase'] as const) {
      for (const key of Object.keys(DANGER_CONFIRM_KEYS[mode]) as (keyof typeof DANGER_CONFIRM_KEYS.name)[]) {
        expect(danger[mode]?.[key], `${mode}.${key}`).toBe(fixture[mode][key])
      }
    }
  })
})
