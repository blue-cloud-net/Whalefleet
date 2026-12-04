import { request } from '@/api'
import { useAuthStore } from '@/stores/auth'

export function startSessionActivity() {
  const auth = useAuthStore()
  let sentAt = 0
  let pending: ReturnType<typeof setTimeout> | undefined
  let token = ''

  function notify() {
    pending = undefined
    if (!auth.isAuthenticated || auth.mustChangePassword || token !== auth.accessToken
      || document.visibilityState !== 'visible') return
    sentAt = Date.now()
    void request({ url: '/api/v1/auth/activity', method: 'post' }).catch(() => undefined)
  }

  function activity(event: Event) {
    if (!event.isTrusted || !auth.isAuthenticated || document.visibilityState !== 'visible') return
    if (token !== auth.accessToken) {
      if (pending) clearTimeout(pending)
      pending = undefined
      token = auth.accessToken
      sentAt = 0
    }
    if (pending) return
    const remaining = 15000 - (Date.now() - sentAt)
    if (remaining <= 0) notify()
    else pending = setTimeout(notify, remaining)
  }

  window.addEventListener('pointerdown', activity, { passive: true })
  window.addEventListener('keydown', activity)
}
