import { nextTick } from 'vue'
import { onBeforeRouteLeave, useRoute } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { mobileResourceParent } from '@/utils/mobile-navigation'
import { clearContainerListSource, readContainerListSource, rememberContainerListSource } from '@/utils/container-list-source'

export function useContainerListReturn(pageIndex: () => number) {
  const auth = useAuthStore()
  const route = useRoute()

  function scrollArea() {
    return document.querySelector<HTMLElement>('main.app-scroll-area')
  }

  function cards() {
    return Array.from(document.querySelectorAll<HTMLElement>('[data-mobile-container-id]'))
  }

  onBeforeRouteLeave((to, from) => {
    const userId = auth.user?.id
    const hostId = from.params.hostId
    const containerId = to.params.id
    if (!userId || typeof hostId !== 'string' || typeof containerId !== 'string' ||
      to.params.hostId !== hostId || mobileResourceParent(to.name) !== 'host-containers') return

    const area = scrollArea()
    if (!area || !area.closest('.mobile-shell')) return

    const bounds = area.getBoundingClientRect()
    const first = cards().find((card) => card.getBoundingClientRect().bottom > bounds.top)
    rememberContainerListSource({
      userId,
      hostId,
      containerId,
      url: from.fullPath,
      pageIndex: pageIndex(),
      anchor: first?.dataset.mobileContainerId,
      offset: first ? first.getBoundingClientRect().top - bounds.top : 0,
      scrollTop: area.scrollTop
    })
  })

  function currentSource() {
    const source = readContainerListSource(auth.user?.id)
    return route.fullPath === source?.url ? source : null
  }

  async function restoreScroll(scrollToAnchor?: (anchor: string) => void | Promise<void>) {
    const source = currentSource()
    if (!source) return

    await nextTick()
    const area = scrollArea()
    if (!area || !area.closest('.mobile-shell')) return

    area.scrollTop = source.scrollTop
    if (source.anchor && scrollToAnchor) await scrollToAnchor(source.anchor)
    await nextTick()
    const anchor = cards().find((card) => card.dataset.mobileContainerId === source.anchor)
    if (anchor) {
      area.scrollTop += anchor.getBoundingClientRect().top -
        area.getBoundingClientRect().top - source.offset
    }
    clearContainerListSource()
  }

  return { sourcePage: () => currentSource()?.pageIndex, restoreScroll }
}
