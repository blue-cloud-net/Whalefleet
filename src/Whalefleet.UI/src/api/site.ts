import { request } from '@/api'

export interface SiteSettings {
  siteName: string
  landingPage: 'overview' | 'hosts' | 'host-dashboard'
  landingHost: string | null
  maxUploadBytes: number | null
  maxSessionMinutes: number
  idleSessionMinutes: number
  revision: number
}

export function getPublicSite() {
  return request<{ siteName: string }>({ url: '/api/v1/site/info', method: 'get' })
}

export function getSite() {
  return request<Omit<SiteSettings, 'revision' | 'maxSessionMinutes' | 'idleSessionMinutes'>>({ url: '/api/v1/site/get', method: 'post' })
}

export function getSiteSettings() {
  return request<{ settings: SiteSettings; deploymentUploadLimit: number }>({
    url: '/api/v1/admin/settings/site/get', method: 'post'
  })
}

export function saveSiteSettings(settings: SiteSettings) {
  return request<SiteSettings>({ url: '/api/v1/admin/settings/site/update', method: 'post', data: settings })
}
