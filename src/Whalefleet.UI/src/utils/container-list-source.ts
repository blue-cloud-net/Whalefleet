import type { RouteLocationNormalized } from 'vue-router'

interface ContainerListSource {
  userId: string
  hostId: string
  containerId: string
  url: string
  pageIndex: number
  anchor?: string
  offset: number
  scrollTop: number
}

const key = 'whalefleet:container-list-source'
let cached: ContainerListSource | null = null

export function clearContainerListSource(): void {
  cached = null
  try {
    sessionStorage.removeItem(key)
  } catch {
    // The current tab still has its in-memory state.
  }
}

export function rememberContainerListSource(source: ContainerListSource) {
  cached = source
  try {
    sessionStorage.setItem(key, JSON.stringify(source))
  } catch {
    // The current tab still has its in-memory state.
  }
}

export function readContainerListSource(userId?: string): ContainerListSource | null {
  if (!userId) return null

  try {
    cached ??= JSON.parse(sessionStorage.getItem(key) ?? 'null')
  } catch {
    // Read the in-memory record when storage is unavailable.
  }

  return cached?.userId === userId ? cached : null
}

export function containerSourceLocation(route: RouteLocationNormalized, userId?: string): string | undefined {
  const source = readContainerListSource(userId)
  if (source?.hostId === route.params.hostId && source?.containerId === route.params.id) {
    return source?.url
  }
}

