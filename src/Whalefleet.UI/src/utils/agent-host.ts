import type { AgentHostState } from '@/types/api'

/**
 * Agent 主机连接表单的纯校验逻辑（0.17.0）。
 *
 * ## 为什么收口到这里
 * 直连模式的「能不能提交」曾经是一条写在模板里的正则：
 * `^https://` + 恰好 64 位十六进制。它有两个问题：
 *
 * 1. **规则与后端不一致**：后端 `AgentHostsController.Validate()` 还要求
 *    「根路径、无 userinfo / query / fragment」，前端不管，于是用户填完提交，
 *    只能靠一条 400 才知道自己写错了。
 * 2. **没法单测**：写在 `computed` 里的正则只能靠 mount 组件去碰，
 *    而 mount 一个带 Element Plus 的对话框很重。
 *
 * 这里把规则收成纯函数，组件只负责收集输入。
 * 规则**逐条对齐后端**，前端先拦一道，后端仍会再校验一次（前端校验不是信任边界）。
 */

/** 连接模式：`edge` 走平台中转，`direct` 由 Agent 直连平台。 */
export type AgentConnectionMode = 'direct' | 'edge'

/** 安装凭据必须是 64 位十六进制（后端 `AgentHostsController.Validate()` 的同一口径）。 */
const CREDENTIAL_PATTERN = /^[a-f\d]{64}$/i

/**
 * 直连地址必须是 HTTPS 根路径。
 *
 * 后端要求 `uri.AbsolutePath == "/"`，且不带 userinfo / query / fragment——
 * 因为 Agent 用这个地址做 TLS 握手与反向代理回连，多一层路径会让
 * 「平台地址」与「Agent 实际监听的路径」对不上。
 */
export function isValidAgentEndpoint(endpoint: string): boolean {
  const value = endpoint.trim()
  if (!/^https:\/\//i.test(value)) return false

  let url: URL
  try {
    url = new URL(value)
  } catch {
    return false
  }

  return url.pathname === '/'
    && !url.username
    && !url.password
    && !url.search
    && !url.hash
}

/** 安装凭据必须是 64 位十六进制。 */
export function isValidAgentCredential(credential: string): boolean {
  return CREDENTIAL_PATTERN.test(credential.trim())
}

/**
 * 连接配置是否可用。
 *
 * Edge 模式不需要额外信息（配对码走一次性流程），直连模式要 HTTPS 地址 + 64 位凭据。
 */
export function isValidAgentConnection(
  mode: AgentConnectionMode,
  endpoint: string,
  credential: string
): boolean {
  if (mode === 'edge') return true
  return isValidAgentEndpoint(endpoint) && isValidAgentCredential(credential)
}

/** 表单输入（对话框收集到的原始值）。 */
export interface AgentFormInput {
  /** 主机名。迁移场景下沿用原主机名，因此可以为空。 */
  name: string
  /** 是否是从 Socket / TCP 主机迁移到 Agent。 */
  migrating: boolean
  mode: AgentConnectionMode
  endpoint: string
  credential: string
}

/**
 * 整个表单是否可提交。
 *
 * 迁移场景不需要填主机名（沿用原主机）；新建场景必须填。
 */
export function isValidAgentForm(input: AgentFormInput): boolean {
  if (!input.migrating && input.name.trim() === '') return false
  return isValidAgentConnection(input.mode, input.endpoint, input.credential)
}

/**
 * 「连接并检查状态」按钮是否可用。
 *
 * 待配对（还没有凭据）与等待撤销确认（凭据已作废）时都连不上；
 * 主机被停用时同样连不上——此时按钮禁用比点了报 502 好。
 */
export function canConnectAgent(state: AgentHostState | undefined | null, enabled: boolean): boolean {
  if (!enabled) return false
  return state !== 'unpaired' && state !== 'revocationPending'
}
