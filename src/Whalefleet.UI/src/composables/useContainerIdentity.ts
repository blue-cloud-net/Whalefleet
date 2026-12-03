import { shallowRef, watch, type Ref } from 'vue'
import { inspectContainer } from '@/api/container'

export function useContainerIdentity(hostId: Ref<string>, containerId: Ref<string>) {
  const identity = shallowRef<{ name: string; image: string } | null>(null)

  watch([hostId, containerId], async ([host, id], _, onCleanup) => {
    identity.value = null
    if (!host || !id) return

    let active = true
    onCleanup(() => { active = false })

    try {
      const { name, image } = await inspectContainer(host, id)
      if (active) identity.value = { name, image }
    } catch {
      // 日志和文件可独立加载。
    }
  }, { immediate: true })

  return identity
}
