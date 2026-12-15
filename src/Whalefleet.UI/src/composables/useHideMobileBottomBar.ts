import { inject, onScopeDispose, watch, type InjectionKey } from 'vue'

export const mobileBottomBarHiders: InjectionKey<Set<symbol>> = Symbol('mobileBottomBarHiders')

export function useHideMobileBottomBar(active: () => boolean): void {
  const hiders = inject(mobileBottomBarHiders, null)
  if (!hiders) return

  const caller = Symbol()
  watch(active, (hidden) => {
    if (hidden) hiders.add(caller)
    else hiders.delete(caller)
  }, { immediate: true })
  onScopeDispose(() => hiders.delete(caller))
}
