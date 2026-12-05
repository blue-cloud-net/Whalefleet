import { computed, inject, ref, watch, watchEffect, type Ref } from 'vue'
import { matchedRouteKey, onBeforeRouteLeave } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { ElMessageBox } from 'element-plus'
import { useMobileLayout } from './useMobileLayout'
import { useHideMobileBottomBar } from './useHideMobileBottomBar'

export function useMobileFormDialog(visible: Ref<boolean>, submitting: Ref<boolean>) {
  const mobile = useMobileLayout()
  const { t } = useI18n()
  const dirty = ref(false)
  const protectDraft = ref(false)
  const viewportHeight = ref<number>()
  const viewportOffset = ref(0)
  let confirmation: Promise<boolean> | undefined

  useHideMobileBottomBar(() => mobile.value && visible.value)

  watch([visible, mobile], ([open, narrow]) => {
    if (!open) {
      dirty.value = false
      protectDraft.value = false
    } else if (narrow) {
      protectDraft.value = true
    }
  }, { immediate: true })

  watchEffect((onCleanup) => {
    const viewport = mobile.value && visible.value && window.visualViewport
    if (!viewport) return

    function fit() {
      const current = window.visualViewport
      viewportHeight.value = current?.height
      viewportOffset.value = current?.offsetTop ?? 0
    }

    fit()
    viewport.addEventListener('resize', fit)
    viewport.addEventListener('scroll', fit)
    onCleanup(() => {
      viewport.removeEventListener('resize', fit)
      viewport.removeEventListener('scroll', fit)
    })
  })

  const style = computed(() => mobile.value ? {
    '--mobile-form-height': viewportHeight.value ? `${viewportHeight.value}px` : '100dvh',
    '--mobile-form-offset': `${viewportOffset.value}px`
  } : undefined)

  async function mayLeave(): Promise<boolean> {
    if (!visible.value || !protectDraft.value) return true
    if (submitting.value) return false
    if (!dirty.value) return true
    confirmation ??= ElMessageBox.confirm(
      t('mobile.discardDraftMessage'),
      t('mobile.discardDraftTitle'),
      {
        confirmButtonText: t('mobile.discardDraft'),
        cancelButtonText: t('mobile.continueEditing'),
        type: 'warning',
        autofocus: false
      }
    ).then(() => true, () => false).finally(() => { confirmation = undefined })
    return confirmation
  }

  function close() {
    void mayLeave().then((allowed) => {
      if (allowed) visible.value = false
    })
  }

  function beforeClose(done: () => void) {
    void mayLeave().then((allowed) => {
      if (allowed) done()
    })
  }

  if (inject(matchedRouteKey, null)) onBeforeRouteLeave(mayLeave)

  return { mobile, dirty, style, close, beforeClose }
}
