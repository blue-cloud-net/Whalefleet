import type { AgentHostState } from '@/types/api'

export const AGENT_STATE_LABELS: Record<AgentHostState, string> = {
  unpaired: 'host.agent.state.unpaired',
  standby: 'host.agent.state.standby',
  connecting: 'host.agent.state.connecting',
  connected: 'host.agent.state.connected',
  offline: 'host.agent.state.offline',
  connectionError: 'host.agent.state.connectionError',
  disabled: 'host.agent.state.disabled',
  revocationPending: 'host.agent.state.revocationPending'
}
