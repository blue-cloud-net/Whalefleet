import type { InjectionKey, ShallowRef } from 'vue'

export interface ResourceBreadcrumb {
  path: string
  name: string
}

export const resourceBreadcrumbKey: InjectionKey<ShallowRef<ResourceBreadcrumb | null>> =
  Symbol('resourceBreadcrumb')
