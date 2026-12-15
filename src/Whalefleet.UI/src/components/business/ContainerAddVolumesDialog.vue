<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { addContainerVolumes } from '@/api/container'
import VolumeMountEditor from '@/components/business/VolumeMountEditor.vue'
import { toVolumePayload, type VolumeMount } from '@/utils/container-input'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'

/**
 * 为已存在容器追加挂载（0.3.0）。
 *
 * ## ⚠️ 这个对话框会重建容器，提示必须放在最显眼处
 * Docker 没有「给已存在容器加挂载」的接口——只能重建，因此**容器 ID 一定变**。
 * 用户如果只看到「追加挂载成功」，回到列表会发现原来的行消失了、冒出一个陌生容器，
 * 而他并没有被告知过任何东西被替换。因此：
 * - 标题下方第一行就说「会重建」；
 * - 成功后提示里带上**新容器名**与「旧容器已改名保留、可自行删除」这句。
 *
 * ## 为什么文案要强调「旧容器保留」
 * 后端把旧容器**改名保留**（`whalefleet-replaced-*`）而不是删除——那是重建失败时的后手。
 * 成功后它会以一个陌生名字留在列表里，不说清楚的话用户既不敢删、也不知道是什么。
 *
 * ## 手机上改为全屏单栏面板（0.20.0，任务 S11）
 * 手机布局下扩成全屏单栏（`useMobileFormDialog`），内容区自己滚，
 * 取消与「追加并重建」固定在底部，软键盘弹出时提交仍然够得着；
 * 填过的挂载没提交就离开会问「放弃修改？」——
 * 挂载是**逐行**填的，重填一遍比改名麻烦得多。
 */
const { t } = useI18n()

const props = defineProps<{
  hostId: string
  containerId: string | null
  /** 容器当前名字（重建后会沿用这个名字） */
  currentName: string
}>()

const visible = defineModel<boolean>({ required: true })

const emit = defineEmits<{ recreated: [replacedContainerId: string | null] }>()

const volumeEntries = ref<VolumeMount[]>([])
/** 出错的行号（`null` = 全部合法）；与 `CreateContainerDialog` 共用同一个编辑器契约。 */
const volumeError = ref<number | null>(null)
const submitting = ref(false)

/**
 * 是否随重建一起启动。
 *
 * ⚠️ 刻意**不给默认值**：省略时后端沿用原容器的运行状态，
 * 而擅自启动一个本来就没运行的容器是用户没要求的副作用。
 */
const start = ref<boolean | null>(null)

/**
 * 手机上的全屏单栏面板：内容区自己滚，取消 / 追加并重建固定在底部。
 *
 * ⚠️ `dirty` 保护**填过的挂载行**与「是否随重建一起启动」这个选择：
 * 挂载是逐行填的，误触返回后重填一遍的成本远高于改个名字。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(visible, submitting)

const hasInputError = computed(() => volumeError.value !== null)

const canSubmit = computed(
  () => volumeEntries.value.length > 0 && !hasInputError.value && !submitting.value
)

watch(visible, (open) => {
  if (!open) return

  volumeEntries.value = []
  volumeError.value = null
  start.value = null
})

// ⚠️ 只有**用户动过**才算草稿：打开时的复位（挂载清空、开关回默认）不算。
watch([volumeEntries, start], () => {
  if (!visible.value) return

  dirty.value = volumeEntries.value.length > 0 || start.value !== null
})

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

async function submit(): Promise<void> {
  // ⚠️ `toVolumePayload` 是**单条**映射器（与 `ContainerConfigForm` 同一个用法）：
  // 直接把数组丢进去会得到 `source/destination` 全是 `undefined` 的一条，
  // 而后端要的是「挂载列表」——症状是请求发得出去、挂载却一条都没加上。
  const volumes = volumeEntries.value.map((mount) => toVolumePayload(mount))

  submitting.value = true

  try {
    const result = await addContainerVolumes(
      props.hostId,
      props.containerId ?? '',
      volumes,
      start.value ?? undefined
    )

    visible.value = false

    // ⚠️ `replacedContainerId` 非空即「发生了重建」，这正是要告诉用户的那件事。
    ElMessage({
      type: 'success',
      message: result.replacedContainerId
        ? t('container.addVolumes.doneRecreated', { name: result.name })
        : t('container.addVolumes.done'),
      showClose: true
    })

    emit('recreated', result.replacedContainerId)
  } catch {
    // 错误由全局拦截器提示（例如目标路径重复 → 1000，它会指明是哪个路径）。
    // 对话框保持打开，让用户改完再提交。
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
    :title="t('container.addVolumes.title')"
    :width="560"
    @close="visible = false"
  >
    <div class="mb-3 rounded-md border border-status-warn/40 bg-status-warn/10 px-3 py-2">
      <p class="text-sm font-medium text-status-warn">
        {{ t('container.addVolumes.warning') }}
      </p>
      <p class="mt-1 text-xs text-content-muted">
        {{ t('container.addVolumes.warningHint', { name: currentName }) }}
      </p>
    </div>

    <el-form label-position="top" @submit.prevent="submit">
      <el-form-item :label="t('container.addVolumes.volumes')">
        <VolumeMountEditor
          v-model="volumeEntries"
          v-model:error-line="volumeError"
          :host-id="hostId"
        />
      </el-form-item>

      <el-form-item>
        <el-checkbox v-model="start" :true-value="true" :false-value="false">
          {{ t('container.addVolumes.start') }}
        </el-checkbox>
        <p class="mt-1 text-xs text-content-muted">
          {{ t('container.addVolumes.startHint') }}
        </p>
      </el-form-item>
    </el-form>

    <template #footer>
      <!--
        ⚠️ 手机上按钮**等宽铺满**（触控目标够宽），桌面上保持原来的右对齐小按钮。
        同一套 DOM、两套互斥的类名——不会出现「手机与桌面同时生效」的中间态。
      -->
      <el-button :class="mobile ? 'flex-1' : ''" @click="cancel">
        {{ t('common.cancel') }}
      </el-button>
      <el-button
        :class="mobile ? 'flex-1' : ''"
        type="warning"
        :loading="submitting"
        :disabled="!canSubmit"
        @click="submit"
      >
        {{ t('container.addVolumes.submit') }}
      </el-button>
    </template>
  </el-dialog>
</template>
