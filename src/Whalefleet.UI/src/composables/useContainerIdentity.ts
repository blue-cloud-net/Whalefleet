import { shallowRef, watch, type Ref } from 'vue'
import { inspectContainer } from '@/api/container'

export function useContainerIdentity(hostId: Ref<string>, containerId: Ref<string>, enabled: Readonly<Ref<boolean>> = shallowRef(true)) {
  const identity = shallowRef<{ name: string; image: string; effectivePermissions: string[] } | null>(null)

  watch([hostId, containerId, enabled], async ([host, id, activeView], _, onCleanup) => {
    identity.value = null
    if (!host || !id || !activeView) return

    let active = true
    onCleanup(() => { active = false })

    try {
      const { name, image, effectivePermissions } = await inspectContainer(host, id)
      if (active) identity.value = { name, image, effectivePermissions }
    } catch {
      // 日志和文件可独立加载。
    }
  }, { immediate: true })

  return identity
}
