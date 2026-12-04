import { request } from '@/api'
import type { AppLocale } from '@/locales'
import type { PageSize } from '@/stores/preferences'
import type { ThemeColor, ThemeMode } from '@/stores/theme'

export interface UserPreferences {
  themeMode: ThemeMode
  themeColor: ThemeColor
  locale: AppLocale
  pageSize: PageSize
}

const prefix = '/api/v1/me/preferences'

export function getUserPreferences() {
  return request<{ preferences: UserPreferences | null }>({ url: `${prefix}/get`, method: 'post' })
}

export function updateUserPreferences(patch: Partial<UserPreferences>, initializeOnly = false) {
  return request<UserPreferences>({
    url: `${prefix}/update`, method: 'post', data: { ...patch, initializeOnly }
  })
}
