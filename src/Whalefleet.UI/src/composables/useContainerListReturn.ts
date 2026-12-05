import { nextTick } from 'vue'
import { onBeforeRouteLeave, useRoute, type RouteLocationNormalized, type RouteLocationRaw } from 'vue-router'
import { useAuthStore } from '@/stores/auth'
import { mobileResourceParent } from '@/utils/mobile-navigation'
import {
  clearContainerListSource,
  containerSourceLocation,
  readContainerListSource,
  rememberContainerListSource
} from '@/utils/container-list-source'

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

/**
 * 详情页「返回」的目标。
 *
 * ## 两种情形
 * - **有来源记录**（从容器列表点进来的）→ 回那个列表的 URL。
 *   URL 里带着当时的查询条件，列表页再按记录恢复页码与滚动锚点
 *   （见 `useContainerListReturn` 的 `sourcePage` / `restoreScroll`）。
 * - **没有来源记录**（深链打开 / 从「动态」跳过来）→ 回**这个容器所属主机**的容器列表。
 *   此时不能回「上一条历史」——那条历史可能是别的页面，甚至是一条已经失效的深链。
 *
 * @param route 当前路由（详情页）。
 * @param userId 当前用户标识（来源记录按用户隔离）。
 * @param hostId 当前容器所属的主机。
 * @returns 路由目标。
 */
export function resolveContainerReturn(
  route: RouteLocationNormalized,
  userId: string | undefined,
  hostId: string
): RouteLocationRaw {
  const source = containerSourceLocation(route, userId)
  if (source) return source

  return { name: 'host-containers', params: { hostId } }
}
