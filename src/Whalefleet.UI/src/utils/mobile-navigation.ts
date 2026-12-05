import type { RouteLocationRaw } from 'vue-router'

export const mobileResourceRoutes = [
  'host-containers', 'host-composes', 'host-images', 'host-volumes', 'host-networks'
] as const

export function mobileResourceParent(name: unknown): string {
  switch (name) {
    case 'host-container-inspect':
    case 'host-container-logs':
    case 'host-container-terminal':
    case 'host-container-files':
      return 'host-containers'
    case 'host-compose-detail':
      return 'host-composes'
    case 'host-image-inspect':
      return 'host-images'
    case 'host-volume-files':
      return 'host-volumes'
    default:
      return ''
  }
}

export function mobileHostTarget(hostId: string, list: unknown): RouteLocationRaw {
  const name = mobileResourceRoutes.find((route) => route === list) ?? 'host-resources'
  return { name, params: { hostId } }
}

const hostKey = 'whalefleet:mobile-host'

export function readMobileHost(userId: string): string | undefined {
  try {
    const record = JSON.parse(sessionStorage.getItem(hostKey) ?? 'null')
    if (record?.userId === userId && typeof record.hostId === 'string') return record.hostId
  } catch {
    // Storage may be unavailable in private browsing.
  }
}

export function rememberMobileHost(userId?: string, hostId?: string): void {
  try {
    if (userId && hostId) {
      sessionStorage.setItem(hostKey, JSON.stringify({ userId, hostId }))
    } else if (!userId) {
      sessionStorage.removeItem(hostKey)
    }
  } catch {
    // Navigation still works when storage is unavailable.
  }
}

interface RecentContainer {
  hostId: string
  id: string
  name: string
}

const logsKey = 'whalefleet:mobile-recent-logs'

export function readRecentContainerLogs(userId?: string): RecentContainer[] {
  if (!userId) return []

  try {
    const record = JSON.parse(sessionStorage.getItem(logsKey) ?? 'null')
    if (record?.userId !== userId || !Array.isArray(record.entries)) return []
    return record.entries.filter((entry: RecentContainer | null) =>
      entry && typeof entry.hostId === 'string' && typeof entry.id === 'string' &&
      typeof entry.name === 'string'
    )
  } catch {
    return []
  }
}

export function updateRecentContainerLogs(userId: string, entry: RecentContainer, remove = false): void {
  const other = readRecentContainerLogs(userId).filter(
    (item) => item.hostId !== entry.hostId || item.id !== entry.id
  )
  const entries = remove ? other : [entry, ...other].slice(0, 20)

  try {
    sessionStorage.setItem(logsKey, JSON.stringify({ userId, entries }))
  } catch {
    // Logs can still be opened when storage is unavailable.
  }
}

export function clearMobileNavigation(): void {
  rememberMobileHost()
  try {
    sessionStorage.removeItem(logsKey)
  } catch {
    // Storage is unavailable.
  }
}
