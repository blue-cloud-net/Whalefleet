import { ref } from 'vue'
import { getPublicSite } from '@/api/site'

export const siteName = ref('Whalefleet')

export function updateSiteName(value: string) {
  siteName.value = value
  document.title = value
}

export async function loadSiteName() {
  try {
    updateSiteName((await getPublicSite()).siteName)
  } catch {
    // Retain the fallback while the site is unavailable.
  }
}
