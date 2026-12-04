import { ref, watch } from 'vue'

import { getUserPreferences, updateUserPreferences, type UserPreferences } from '@/api/preferences'
import { i18n, setLocale, type AppLocale } from '@/locales'
import { useAuthStore } from '@/stores/auth'
import { usePreferencesStore } from '@/stores/preferences'
import { useThemeStore } from '@/stores/theme'

const legacyClaim = 'whalefleet:preferences-imported'
const defaults: UserPreferences = { themeMode: 'system', themeColor: 'blue', locale: 'zh-CN', pageSize: 20 }

export const preferencesSyncError = ref(false)
export const retryPreferencesSync = ref<() => void>(() => undefined)

function readStorage(key: string): string | null {
  try { return localStorage.getItem(key) } catch { return null }
}

function writeStorage(key: string, value: string) {
  try { localStorage.setItem(key, value) } catch { /* Storage can be unavailable. */ }
}

function cacheKey(userId: string) {
  return `whalefleet:account-preferences:${userId}`
}

export function startAccountPreferencesSync() {
  const auth = useAuthStore()
  const theme = useThemeStore()
  const preferences = usePreferencesStore()
  const snapshot = (): UserPreferences => ({
    themeMode: theme.mode,
    themeColor: theme.color,
    locale: i18n.global.locale.value as AppLocale,
    pageSize: preferences.pageSize
  })
  const legacy = snapshot()
  let generation = 0
  let applying = false
  let queue = Promise.resolve()
  let unsaved: Partial<UserPreferences> = {}
  let saved: UserPreferences | undefined

  function apply(value: UserPreferences) {
    applying = true
    theme.setMode(value.themeMode)
    theme.setColor(value.themeColor)
    setLocale(value.locale)
    preferences.setPageSize(value.pageSize)
    applying = false
  }

  function save(userId: string, current: number) {
    queue = queue.then(async () => {
      if (current !== generation || Object.keys(unsaved).length === 0) return
      const patch = unsaved
      unsaved = {}
      try {
        const result = await updateUserPreferences(patch)
        if (current !== generation) return
        saved = result
        writeStorage(cacheKey(userId), JSON.stringify(result))
        preferencesSyncError.value = false
      } catch {
        if (current !== generation) return
        unsaved = { ...patch, ...unsaved }
        preferencesSyncError.value = true
      }
    })
  }

  watch(() => auth.user && !auth.mustChangePassword ? auth.user.id : null, async userId => {
    const current = ++generation
    unsaved = {}
    saved = undefined
    queue = Promise.resolve()
    preferencesSyncError.value = false
    if (!userId) {
      if (current > 1) apply(legacy)
      return
    }

    const initial = readStorage(legacyClaim) ? defaults : legacy
    const cache = readStorage(cacheKey(userId))
    let cached: UserPreferences | undefined
    try { cached = cache ? JSON.parse(cache) as UserPreferences : undefined } catch { /* Ignore a broken cache. */ }
    apply(cached ?? initial)

    const load = async () => {
      try {
        const response = await getUserPreferences()
        if (current !== generation) return
        const result = response.preferences
          ?? await updateUserPreferences(readStorage(legacyClaim) ? defaults : initial, true)
        if (current !== generation) return
        if (!response.preferences) writeStorage(legacyClaim, '1')
        saved = result
        writeStorage(cacheKey(userId), JSON.stringify(result))
        apply({ ...result, ...unsaved })
        preferencesSyncError.value = false
        save(userId, current)
      } catch {
        if (current === generation) preferencesSyncError.value = true
      }
    }

    retryPreferencesSync.value = () => {
      if (current !== generation) return
      if (saved) save(userId, current)
      else void load()
    }
    await load()
  }, { immediate: true, flush: 'sync' })

  watch(snapshot, (next, previous) => {
    if (applying || !auth.user || auth.mustChangePassword) return
    if (next.themeMode !== previous.themeMode) unsaved.themeMode = next.themeMode
    if (next.themeColor !== previous.themeColor) unsaved.themeColor = next.themeColor
    if (next.locale !== previous.locale) unsaved.locale = next.locale
    if (next.pageSize !== previous.pageSize) unsaved.pageSize = next.pageSize
    if (saved) save(auth.user.id, generation)
  }, { flush: 'sync' })
}
