import { request } from '@/api'

const adminBackup = '/api/v1/admin/backups'
export const restoreReceiptKey = 'whalefleet:restore-receipt'

export type RestoreState = 'staged' | 'restarting' | 'awaitingActivation' | 'rolledBack' | 'activated'

export function exportPlatformBackup() {
  return request<Blob>({ url: `${adminBackup}/export`, method: 'post', responseType: 'blob' })
}

export function stagePlatformBackup(file: File) {
  return request<{ receipt: string; expiresAt: string }>({
    url: `${adminBackup}/stage`,
    method: 'post',
    data: file,
    headers: { 'Content-Type': 'application/octet-stream' }
  })
}

export function applyPlatformBackup(receipt: string, password: string) {
  return request<{ state: RestoreState }>({
    url: `${adminBackup}/apply`, method: 'post', data: { receipt, password }
  })
}

export async function getRestoreStatus(receipt: string): Promise<{ state: RestoreState }> {
  const response = await fetch('/api/v1/backups/restore-status', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ receipt })
  })
  if (!response.ok) throw new Error('Restore status unavailable')
  const envelope = await response.json() as { data: { state: RestoreState } }
  return envelope.data
}

export function getActivationStatus() {
  return request<{ isPending: boolean }>({ url: `${adminBackup}/activation-status`, method: 'post' })
}

export function activateRestoredPlatform(password: string) {
  return request<void>({ url: `${adminBackup}/activate`, method: 'post', data: { password, sourceStopped: true } })
}
