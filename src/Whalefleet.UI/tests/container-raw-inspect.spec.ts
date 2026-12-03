import { flushPromises, mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { createI18n } from 'vue-i18n'
import { describe, expect, it, vi } from 'vitest'
import ContainerRawInspect from '@/components/business/ContainerRawInspect.vue'
import { inspectContainerRaw } from '@/api/container'
import en from '@/locales/en-US.json'

vi.mock('@/api/container', () => ({ inspectContainerRaw: vi.fn() }))

describe('ContainerRawInspect', () => {
  it('retries, copies the displayed JSON verbatim, and cancels on unmount', async () => {
    const content = '{\n  "Id": "mysql",\n  "Value": 9007199254740993\n}'
    const load = vi.mocked(inspectContainerRaw)
    load.mockRejectedValueOnce(new Error('Docker unavailable')).mockResolvedValueOnce(content)
    const writeText = vi.fn().mockResolvedValue(undefined)
    const originalClipboard = Object.getOwnPropertyDescriptor(navigator, 'clipboard')
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: { writeText } })
    const originalExecCommand = Object.getOwnPropertyDescriptor(document, 'execCommand')
    const copySelection = vi.fn(() => window.getSelection()?.toString() === content)
    Object.defineProperty(document, 'execCommand', { configurable: true, value: copySelection })
    try {
      const wrapper = mount(ContainerRawInspect, {
        attachTo: document.body,
        props: { hostId: 'local', containerId: 'mysql' },
        global: { plugins: [ElementPlus, createI18n({ legacy: false, locale: 'en', messages: { en } })] }
      })
      await flushPromises()
      expect(wrapper.get('[role="alert"]').text()).toBe('Docker unavailable')
      await wrapper.findAll('button')[0]!.trigger('click')
      await flushPromises()
      expect(wrapper.get('code').element.textContent).toBe(content)
      await wrapper.findAll('button')[1]!.trigger('click')
      expect(writeText).toHaveBeenCalledWith(content)
      writeText.mockRejectedValueOnce(new Error('Clipboard unavailable'))
      await wrapper.findAll('button')[1]!.trigger('click')
      await flushPromises()
      expect(copySelection).toHaveBeenCalledWith('copy')
      expect(copySelection.mock.results[0]?.value).toBe(true)
      const signal = load.mock.calls.at(-1)![2]
      wrapper.unmount()
      expect(signal.aborted).toBe(true)
    } finally {
      if (originalExecCommand) Object.defineProperty(document, 'execCommand', originalExecCommand)
      else Reflect.deleteProperty(document, 'execCommand')
      if (originalClipboard) Object.defineProperty(navigator, 'clipboard', originalClipboard)
      else Reflect.deleteProperty(navigator, 'clipboard')
    }
  })
})
