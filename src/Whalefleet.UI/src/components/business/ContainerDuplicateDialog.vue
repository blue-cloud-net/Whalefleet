<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, type FormInstance } from 'element-plus'
import { duplicateContainer } from '@/api/container'
import { isValidContainerName } from '@/utils/advanced-input'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import { scrollFirstErrorIntoView } from '@/components/business/mobile-form-scroll'

/**
 * 容器复制对话框（0.3.0）。
 *
 * ## 为什么这里的提示语不带任何警告语气
 * 复制是**纯增量**操作：新建一个配置相同的兄弟容器，原容器毫发无损
 * （不停止、不改名、不删除）。所以确认框不需要像「重建」那样警告——
 * 反过来说，若这里写成警告，用户会以为复制有风险而不敢用，
 * 而它其实比删除安全得多。
 *
 * ⚠️ 真正的警告在 `ContainerAddVolumesDialog` 里（那个操作会替换容器）。
 * 两个对话框长得像、语义却相反，因此文案必须区分清楚，不能互相复用。
 *
 * ## 手机上改为全屏单栏面板（0.20.0，任务 S11）
 * 手机布局下扩成全屏单栏（`useMobileFormDialog`），取消与复制固定在底部，
 * 软键盘弹出时提交仍然够得着；填过的新名字没提交就离开会问「放弃修改？」。
 */
const { t } = useI18n()

const props = defineProps<{
  hostId: string
  containerId: string | null
  /** 源容器名，用作默认名「原名 + `-copy`」 */
  currentName: string
}>()

const visible = defineModel<boolean>({ required: true })

const emit = defineEmits<{ duplicated: [containerId: string] }>()

const name = ref('')
const start = ref(false)
const submitting = ref(false)
const nameError = ref<string | null>(null)

/** 表单根元素（用于把出错的那一项滚进可视区）。 */
const formRoot = ref<FormInstance | null>(null)

/** 留空表示「用默认名」，由后端按「原名 + `-copy`」并在冲突时递增。 */
const useDefaultName = computed(() => name.value.trim().length === 0)

/**
 * 手机上的全屏单栏面板：内容区自己滚，取消 / 复制固定在底部。
 *
 * ⚠️ `dirty` 只保护**用户自己填的名字**与「创建后立即启动」这个选择：
 * 两者填了没提交就关掉，都要重填一遍。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(visible, submitting)

const canSubmit = computed(() => !submitting.value)

/**
 * 取消。
 *
 * ⚠️ 手机上走 `close()`（带草稿保护），桌面上保持原来的「直接关闭」。
 */
function cancel(): void {
  if (mobile.value) {
    close()
    return
  }

  visible.value = false
}

watch(visible, (open) => {
  if (!open) return

  name.value = ''
  start.value = false
  nameError.value = null
})

watch(name, () => {
  nameError.value = null
})

// ⚠️ 只有**用户改过**才算草稿：打开时的重置（名字清空、开关回默认）不算。
watch([name, start], () => {
  if (!visible.value) return

  dirty.value = name.value.trim().length > 0 || start.value
})

async function submit(): Promise<void> {
  const target = name.value.trim()

  if (target.length > 0 && !isValidContainerName(target)) {
    nameError.value = t('container.duplicate.invalid')
    // ⚠️ 把出错的那一项滚进可视区（手机上错误提示在输入框下方，可能落在视口外）。
    scrollFirstErrorIntoView(formRoot.value?.$el)
    return
  }

  submitting.value = true

  try {
    const result = await duplicateContainer(props.hostId, props.containerId ?? '', {
      ...(target.length > 0 ? { name: target } : {}),
      start: start.value
    })

    visible.value = false
    ElMessage({ type: 'success', message: t('container.duplicate.done', { name: result.name }) })
    emit('duplicated', result.containerId)
  } catch {
    // 错误由全局拦截器提示；对话框保持打开。
  } finally {
    submitting.value = false
  }
}
</script>

<template>
  <el-dialog
    :model-value="visible"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    :footer-class="mobile ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card' : ''"
    :body-class="mobile ? 'pb-4' : ''"
    :title="t('container.duplicate.title')"
    :width="460"
    @close="visible = false"
  >
    <el-form ref="formRoot" label-position="top" @submit.prevent="submit">
      <el-form-item :label="t('container.duplicate.nameLabel')" :error="nameError ?? undefined">
        <el-input v-model="name" :placeholder="t('container.duplicate.namePlaceholder', { name: currentName })" />
      </el-form-item>

      <el-form-item>
        <el-checkbox v-model="start">
          {{ t('container.duplicate.start') }}
        </el-checkbox>
      </el-form-item>

      <p class="text-xs text-content-muted">
        {{ useDefaultName ? t('container.duplicate.defaultName', { name: currentName }) : '' }}
        {{ t('container.duplicate.hint') }}
      </p>
    </el-form>

    <template #footer>
      <el-button :class="mobile ? 'flex-1' : ''" @click="cancel">
        {{ t('common.cancel') }}
      </el-button>
      <el-button
        :class="mobile ? 'flex-1' : ''"
        type="primary"
        :loading="submitting"
        :disabled="!canSubmit"
        @click="submit"
      >
        {{ t('container.duplicate.submit') }}
      </el-button>
    </template>
  </el-dialog>
</template>
