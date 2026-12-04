import { request } from '@/api'

const adminBackup = '/api/v1/admin/backups'
let downloadSequence = 0
export const restoreReceiptKey = 'whalefleet:restore-receipt'

export type RestoreState = 'staged' | 'restarting' | 'awaitingActivation' | 'rolledBack' | 'activated'

export async function exportPlatformBackup() {
  const { ticket } = await request<{ ticket: string }>({ url: `${adminBackup}/export-ticket`, method: 'post' })
  const frame = document.createElement('iframe')
  frame.hidden = true
  frame.name = `whalefleet-backup-${++downloadSequence}`
  document.body.append(frame)
  const form = document.createElement('form')
  form.method = 'post'
  form.action = `${adminBackup}/download`
  form.target = frame.name
  const field = document.createElement('input')
  field.type = 'hidden'
  field.name = 'ticket'
  field.value = ticket
  form.append(field)
  document.body.append(form)
  form.submit()
  form.remove()
  setTimeout(() => frame.remove(), 120000)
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
  return request<{
    isPending: boolean
    hosts: { name: string; type: string; agentMode: string | null; enabled: boolean }[]
    webhookCount: number
    policyCount: number
  }>({ url: `${adminBackup}/activation-status`, method: 'post' })
}

export function activateRestoredPlatform(password: string) {
  return request<void>({ url: `${adminBackup}/activate`, method: 'post', data: { password, sourceStopped: true } })
}
