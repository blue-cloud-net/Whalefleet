import { describe, expect, it, vi, beforeEach } from 'vitest'
import { mount } from '@vue/test-utils'
import ElementPlus from 'element-plus'
import { createI18n } from 'vue-i18n'
import { nextTick } from 'vue'

import en from '../src/locales/en-US.json'
import zh from '../src/locales/zh-CN.json'
import AgentHostDialog from '../src/components/business/AgentHostDialog.vue'
import { AGENT_STATE_LABELS } from '../src/utils/agent-status'
import {
  canConnectAgent,
  isValidAgentConnection,
  isValidAgentCredential,
  isValidAgentEndpoint,
  isValidAgentForm
} from '../src/utils/agent-host'
import type { AdminHostSummary } from '../src/types/api'

/**
 * Agent 主机管理（0.17.0）的前端守卫。
 *
 * ## 守的是什么
 * 1. **直连配置的前端校验必须与后端同口径**（HTTPS 根路径 + 64 位十六进制凭据）。
 *    前端原先只有一条 `^https://` 正则，用户填了带路径的地址也能提交，
 *    最后只能靠后端一条 400 才知道自己写错了。
 * 2. **状态词条不能漏**：`AGENT_STATE_LABELS` 覆盖的每个 key 都必须在中英两个语言包里存在，
 *    否则界面会直接显示 `host.agent.state.xxx` 这样的字面 key 路径。
 * 3. **一个对话框承载三种场景**（新建 / 管理 / 从 Socket 迁移），
 *    按钮的取舍必须按场景区分——迁移场景不该出现「签发配对码」，
 *    待配对的直连主机也不该出现「签发配对码」。
 */

/** Agent API 全量打桩：组件只认这几个函数。 */
const api = vi.hoisted(() => ({
  manageAgentMigration: vi.fn(),
  createAgentHost: vi.fn(),
  configureDirectAgent: vi.fn(),
  connectAgentHost: vi.fn(),
  issueAgentPairingCode: vi.fn(),
  revokeAgentPairing: vi.fn(),
  updateHost: vi.fn()
}))

vi.mock('../src/api/host', () => api)

/**
 * ⚠️ 这里**不**用 `src/locales` 导出的实例：那个模块在导入时会读 `window.localStorage`
 * 决定初始语言，jsdom 环境里没有它就会在收集阶段抛错。
 * 直接用词条 JSON 造一个同配置的实例，拿到的是同一批真实文案。
 */
const i18n = createI18n({
  legacy: false,
  locale: 'zh-CN',
  fallbackLocale: 'en-US',
  messages: { 'en-US': en, 'zh-CN': zh }
})

const CREDENTIAL = 'a'.repeat(64)

function host(overrides: Partial<AdminHostSummary> = {}): AdminHostSummary {
  return {
    id: '11111111-1111-1111-1111-111111111111',
    name: 'edge-1',
    type: 'agent',
    endpoint: 'agent:edge',
    enabled: true,
    reachable: null,
    authKind: 'none',
    groupId: null,
    agentMode: 'edge',
    agentState: 'standby',
    agentVersion: '0.17.0',
    agentLastSeenAt: null,
    ...overrides
  }
}

async function render(props: { host: AdminHostSummary | null } = { host: null }) {
  const wrapper = mount(AgentHostDialog, {
    global: { plugins: [i18n, ElementPlus] },
    props: { host: props.host, modelValue: true }
  })

  // `el-dialog` 先渲染遮罩与骨架，下一轮才把内容挂上去
  await nextTick()
  await nextTick()

  return wrapper
}

beforeEach(() => {
  // 词条渲染那组用例会把 locale 切到 en-US，这里复位，免得后面的断言看错语言
  i18n.global.locale.value = 'zh-CN'
  api.manageAgentMigration.mockReset()
  api.createAgentHost.mockReset()
  api.configureDirectAgent.mockReset()
  api.connectAgentHost.mockReset()
  api.issueAgentPairingCode.mockReset()
  api.revokeAgentPairing.mockReset()
  api.updateHost.mockReset()
  api.manageAgentMigration.mockResolvedValue({
    mode: 'edge',
    state: 'standby',
    version: '0.17.0',
    lastSeenAt: null,
    dockerReachable: null
  })
})

describe('Agent 直连配置的校验规则与后端同口径', () => {
  it('Edge 模式不需要地址与凭据', () => {
    expect(isValidAgentConnection('edge', '', '')).toBe(true)
  })

  it('直连必须走 HTTPS', () => {
    expect(isValidAgentEndpoint('http://agent.example.com')).toBe(false)
    expect(isValidAgentEndpoint('https://agent.example.com')).toBe(true)
  })

  it('直连地址必须是根路径：带路径、查询串、片段、账号都不行', () => {
    expect(isValidAgentEndpoint('https://agent.example.com/api')).toBe(false)
    expect(isValidAgentEndpoint('https://agent.example.com?x=1')).toBe(false)
    expect(isValidAgentEndpoint('https://agent.example.com#frag')).toBe(false)
    expect(isValidAgentEndpoint('https://user:pass@agent.example.com')).toBe(false)
  })

  it('安装凭据必须是 64 位十六进制', () => {
    expect(isValidAgentCredential(CREDENTIAL)).toBe(true)
    expect(isValidAgentCredential(CREDENTIAL.toUpperCase())).toBe(true)
    expect(isValidAgentCredential('a'.repeat(63))).toBe(false)
    expect(isValidAgentCredential('a'.repeat(65))).toBe(false)
    expect(isValidAgentCredential('z'.repeat(64))).toBe(false)
  })

  it('直连模式地址与凭据缺一不可', () => {
    expect(isValidAgentConnection('direct', 'https://agent.example.com', CREDENTIAL)).toBe(true)
    expect(isValidAgentConnection('direct', '', CREDENTIAL)).toBe(false)
    expect(isValidAgentConnection('direct', 'https://agent.example.com', '')).toBe(false)
  })

  it('新建必须填主机名，迁移沿用原主机名因此可以为空', () => {
    expect(isValidAgentForm({
      name: '',
      migrating: false,
      mode: 'edge',
      endpoint: '',
      credential: ''
    })).toBe(false)

    expect(isValidAgentForm({
      name: '',
      migrating: true,
      mode: 'edge',
      endpoint: '',
      credential: ''
    })).toBe(true)

    expect(isValidAgentForm({
      name: 'edge-1',
      migrating: false,
      mode: 'edge',
      endpoint: '',
      credential: ''
    })).toBe(true)
  })

  it('待配对与等待撤销确认时不允许发起连接，主机停用时也不允许', () => {
    expect(canConnectAgent('standby', true)).toBe(true)
    expect(canConnectAgent('unpaired', true)).toBe(false)
    expect(canConnectAgent('revocationPending', true)).toBe(false)
    expect(canConnectAgent('connected', false)).toBe(false)
  })
})

describe('Agent 状态词条在两种语言下都已登记', () => {
  const states = Object.keys(AGENT_STATE_LABELS)

  it('八种状态都有对应词条', () => {
    expect(states).toHaveLength(8)
  })

  it('每个状态的中英文词条都存在（否则界面会显示字面 key 路径）', () => {
    const zhFlat = JSON.stringify(zh)
    const enFlat = JSON.stringify(en)

    for (const state of states) {
      const key = AGENT_STATE_LABELS[state as keyof typeof AGENT_STATE_LABELS]
      expect(key, `${state} 缺少词条 key`).toBeTruthy()
      expect(zhFlat, `zh 缺少 ${key}`).toContain(key.split('.').pop() as string)
      expect(enFlat, `en 缺少 ${key}`).toContain(key.split('.').pop() as string)
    }
  })

  it('用真实 i18n 实例逐条渲染，解析不出来就说明词条没登记', () => {
    for (const locale of ['zh-CN', 'en-US'] as const) {
      i18n.global.locale.value = locale
      for (const state of states) {
        const key = AGENT_STATE_LABELS[state as keyof typeof AGENT_STATE_LABELS]
        expect(i18n.global.t(key), `${locale}:${key}`).not.toBe(key)
      }
    }
  })
})

describe('Agent 对话框按场景取舍按钮', () => {
  it('新建场景要填主机名', async () => {
    const wrapper = await render()

    expect(wrapper.text()).toContain('主机名')
    expect(wrapper.text()).toContain('保存')
    expect(wrapper.text()).not.toContain('签发配对码')
  })

  it('迁移场景标题是「切换到 Agent」，且不出现主机名输入', async () => {
    const wrapper = await render({
      host: host({ name: 'local', type: 'socket', agentMode: null, agentState: null, endpoint: '/var/run/docker.sock' })
    })

    expect(wrapper.find('.el-dialog__title').text()).toBe('切换到 Agent')
    expect(wrapper.text()).not.toContain('主机名')
    expect(wrapper.text()).toContain('准备切换')
  })

  it('管理场景显示当前状态，不再出现「准备切换」', async () => {
    const wrapper = await render({ host: host() })

    expect(wrapper.find('.el-dialog__title').text()).toBe('Agent 管理')
    expect(wrapper.text()).toContain('待命')
    expect(wrapper.text()).not.toContain('准备切换')
    // 已配对的主机不再提供「签发配对码」——再签一个也用不上
    expect(wrapper.text()).not.toContain('签发配对码')
  })

  it('待配对的 Edge 主机提供「签发配对码」', async () => {
    api.manageAgentMigration.mockResolvedValue({
      mode: 'edge',
      state: 'unpaired',
      version: null,
      lastSeenAt: null,
      dockerReachable: null
    })

    const wrapper = await render({ host: host({ agentState: 'unpaired' }) })

    expect(wrapper.text()).toContain('签发配对码')
  })

  it('待配对的直连主机不出「签发配对码」，但可以编辑连接配置', async () => {
    api.manageAgentMigration.mockResolvedValue({
      mode: 'direct',
      state: 'unpaired',
      version: null,
      lastSeenAt: null,
      dockerReachable: null
    })

    const wrapper = await render({ host: host({ agentMode: 'direct', agentState: 'unpaired' }) })

    expect(wrapper.text()).not.toContain('签发配对码')
    expect(wrapper.text()).toContain('编辑')
  })

  it('签发配对码后一次性配对码出现在界面里', async () => {
    api.manageAgentMigration.mockResolvedValue({
      mode: 'edge',
      state: 'unpaired',
      version: null,
      lastSeenAt: null,
      dockerReachable: null
    })
    api.issueAgentPairingCode.mockResolvedValue({
      code: 'b'.repeat(64),
      expiresAt: '2026-01-01T00:00:00Z'
    })

    const wrapper = await render({ host: host({ agentState: 'unpaired' }) })
    const pairButton = wrapper.findAll('button').find((button) => button.text() === '签发配对码')
    expect(pairButton).toBeTruthy()

    await pairButton!.trigger('click')
    await nextTick()
    await nextTick()

    expect(api.issueAgentPairingCode).toHaveBeenCalledWith('edge-1')
    const values = wrapper.findAll('input').map((input) => (input.element as HTMLInputElement).value)
    expect(values).toContain('b'.repeat(64))
  })
})
