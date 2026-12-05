import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import ContainerTerminal from '@/components/business/ContainerTerminal.vue'

const harness = vi.hoisted(() => ({
  token: vi.fn(),
  input: (_value: string) => {},
  resize: () => {},
  focus: vi.fn(),
  blur: vi.fn(),
  dispose: vi.fn(),
  fit: vi.fn(),
  write: vi.fn(),
  columns: 80
}))

vi.mock('vue-i18n', () => ({ useI18n: () => ({ t: (key: string) => key }) }))
vi.mock('@/api/container', () => ({ createTerminalToken: harness.token }))
vi.mock('@/mocks/switch', () => ({ shouldUseMock: () => false }))
vi.mock('@xterm/xterm', () => ({
  Terminal: class {
    options = {}
    modes = { applicationCursorKeysMode: false }
    get cols() { return harness.columns }
    rows = 24
    focus = harness.focus
    blur = harness.blur
    dispose = harness.dispose
    write = harness.write
    loadAddon() {}
    open() {}
    onData(callback: (data: string) => void) { harness.input = callback }
  }
}))
vi.mock('@xterm/addon-fit', () => ({ FitAddon: class { fit = harness.fit } }))
vi.mock('@xterm/addon-web-links', () => ({ WebLinksAddon: class {} }))

class Socket {
  static OPEN = 1
  static instances: Socket[] = []
  readyState = 0
  onopen: (() => void) | null = null
  onclose: (() => void) | null = null
  send = vi.fn()
  close = vi.fn()
  constructor(public url: string) { Socket.instances.push(this) }
  establish() {
    this.readyState = Socket.OPEN
    this.onopen?.()
  }
}

function makePanel(touch = true) {
  const wrapper = mount(ContainerTerminal, {
    props: { hostId: 'local', containerId: 'container', touch },
    global: {
      stubs: {
        ElSelect: true,
        ElOption: true,
        ElInput: true,
        ElAlert: true,
        ElButton: { template: '<button><slot /></button>' }
      }
    }
  })
  const host = wrapper.get('.terminal-host').element
  Object.defineProperties(host, {
    clientWidth: { value: 390 },
    clientHeight: { value: 240 }
  })
  return wrapper
}

async function open(wrapper: ReturnType<typeof makePanel>) {
  await wrapper.get('button').trigger('click')
  await vi.waitFor(() => expect(Socket.instances).not.toHaveLength(0))
  return Socket.instances.at(-1)!
}

describe('container terminal session', () => {
  beforeEach(() => {
    Socket.instances = []
    harness.token.mockReset()
    harness.token.mockResolvedValue({ terminalToken: 'token' })
    harness.columns = 80
    harness.focus.mockReset()
    harness.blur.mockReset()
    harness.dispose.mockReset()
    harness.fit.mockReset()
    harness.write.mockReset()
    vi.stubGlobal('WebSocket', Socket)
    vi.stubGlobal('ResizeObserver', class {
      constructor(callback: () => void) { harness.resize = callback }
      observe() {}
      disconnect() {}
    })
  })

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it('suspends input and dimensions while hidden without replacing the session or its output', async () => {
    const wrapper = makePanel()
    const connection = await open(wrapper)
    connection.establish()
    await nextTick()

    expect(harness.focus).not.toHaveBeenCalled()
    expect(connection.send).toHaveBeenLastCalledWith('{"type":"resize","cols":80,"rows":24}')
    const keyboardButton = wrapper.findAll('button').find((button) => button.text() === 'container.terminal.openKeyboard')
    await keyboardButton!.trigger('click')
    expect(harness.focus).toHaveBeenCalledOnce()

    await wrapper.setProps({ active: false })
    expect(harness.blur).toHaveBeenCalledOnce()
    connection.send.mockClear()
    harness.columns = 42
    harness.input('hidden input')
    harness.resize()
    expect(connection.send).not.toHaveBeenCalled()

    await wrapper.setProps({ active: true })
    await nextTick()
    expect(connection.send).toHaveBeenLastCalledWith('{"type":"resize","cols":42,"rows":24}')
    expect(harness.focus).toHaveBeenCalledOnce()
    expect(harness.token).toHaveBeenCalledOnce()
    expect(harness.dispose).not.toHaveBeenCalled()

    const shortcut = wrapper.findAll('button').find((button) => button.text() === 'Ctrl+C')
    await shortcut!.trigger('click')
    expect(ArrayBuffer.isView(connection.send.mock.lastCall?.[0])).toBe(true)
    expect(Array.from(connection.send.mock.lastCall?.[0])).toEqual([3])
    harness.input('输入')
    expect(Array.from(connection.send.mock.lastCall?.[0])).toEqual(Array.from(new TextEncoder().encode('输入')))

    wrapper.unmount()
    expect(connection.close).toHaveBeenCalledOnce()
    expect(harness.dispose).toHaveBeenCalledOnce()
  })

  it('only creates a new connection when the user explicitly reconnects after a hidden disconnect', async () => {
    const wrapper = makePanel()
    const connection = await open(wrapper)
    connection.establish()
    await wrapper.setProps({ active: false })
    connection.onclose?.()
    await wrapper.setProps({ active: true })

    expect(wrapper.text()).toContain('container.terminal.closed')
    expect(harness.token).toHaveBeenCalledOnce()
    harness.token.mockResolvedValueOnce({ terminalToken: 'fresh-token' })
    await wrapper.get('button').trigger('click')
    await vi.waitFor(() => expect(Socket.instances).toHaveLength(2))
    expect(Socket.instances[1]?.url).toContain('token=fresh-token')
    expect(harness.dispose).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('keeps desktop keyboard focus and skips requesting a token for a disabled terminal', async () => {
    const wrapper = makePanel(false)
    await wrapper.setProps({ disabled: true })
    await wrapper.get('button').trigger('click')
    expect(harness.token).not.toHaveBeenCalled()

    await wrapper.setProps({ disabled: false })
    const connection = await open(wrapper)
    connection.establish()
    expect(harness.focus).toHaveBeenCalledOnce()
    expect(wrapper.text()).not.toContain('Ctrl+C')
    wrapper.unmount()
  })

  it('ignores a token that arrives after the view has been unmounted', async () => {
    let resolveToken!: (token: { terminalToken: string }) => void
    harness.token.mockReturnValueOnce(new Promise((resolve) => { resolveToken = resolve }))
    const wrapper = makePanel()
    await wrapper.get('button').trigger('click')
    await vi.waitFor(() => expect(harness.token).toHaveBeenCalledOnce())
    wrapper.unmount()

    resolveToken({ terminalToken: 'stale-token' })
    await flushPromises()
    expect(Socket.instances).toHaveLength(0)
  })
})
