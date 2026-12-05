import { onScopeDispose, readonly, shallowRef } from 'vue'

export function useMobileLayout() {
  const media = typeof window === 'undefined'
    ? undefined
    : window.matchMedia?.('(width < 640px), (pointer: coarse) and (width < 1024px)')
  const matches = shallowRef(media?.matches ?? false)

  function onChange(event: MediaQueryListEvent) {
    matches.value = event.matches
  }

  media?.addEventListener?.('change', onChange)
  onScopeDispose(() => media?.removeEventListener?.('change', onChange))

  return readonly(matches)
}
