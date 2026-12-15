<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { pullImage } from '@/api/image'
import { splitImageReference } from '@/utils/image-display'
import { createProgressToken, useImageProgress } from '@/composables/useImageProgress'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import type { ImagePullResult } from '@/types/api'

/**
 * 拉取镜像对话框（0.0.12）。
 *
 * ## 为什么把「仓库:标签」拆成两条参数在这里做
 * 后端规则是：`tag` 省略时按 `latest`；**若 `image` 已含标签又另传 `tag`，返回 `1000`/400**
 * （而不是拼成 `nginx:1.27:alpine`——那是 Docker 会接受但语义完全不是用户所想的写法）。
 * 因此本对话框只留**一个**输入框：用户怎么写都行，由 `splitImageReference()`
 * 负责拆成两条参数。分两个输入框会逼用户先理解后端的参数划分，
 * 而他们脑子里想的就是一条 `nginx:1.27`。
 *
 * ## 0.5.0 的实时进度
 * 拉取仍然是一次**阻塞的 HTTP 请求**（后端聚合完才返回），但过程会通过
 * 通知 Hub 推进度：客户端先生成一个进度令牌，订阅它，再把同一个令牌
 * 放进拉取请求。进度条因此是**真实**的，而不是「转圈 + 拉取中」。
 *
 * ## 手机上改为全屏单栏面板（0.20.0，任务 B6-1）
 * 拉取要在手机上**能从头做完**：输入镜像名、看清拆解结果、按下提交。
 * 因此手机布局下扩成全屏单栏（`useMobileFormDialog`），内容区自己滚，
 * 取消与提交固定在底部，软键盘弹出时提交仍然够得着。
 * 进度与结果**原样保留**——那是拉取过程中唯一的信息来源。
 */
const props = defineProps<{
  /** 当前主机 id（等于主机名） */
  hostId: string
}>()

/** 与父组件的 `v-model` 对接；组件只有一个开关，用默认的 `modelValue`。 */
const visible = defineModel<boolean>({ required: true })

const emit = defineEmits<{ pulled: [ImagePullResult] }>()

const { t } = useI18n()

const reference = ref('')
const platform = ref('')
const submitting = ref(false)
const errorMessage = ref<string | null>(null)

/**
 * 手机上的全屏单栏面板：内容区自己滚，取消 / 提交固定在底部。
 *
 * ⚠️ `dirty` 用来保护**没提交的输入**：手机上「误触返回」比桌面常见得多，
 * 而拉取一次要几十秒，重新填一遍镜像名很烦人。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(visible, submitting)

/** 实时进度（0.5.0）。 */
const progress = useImageProgress()

/** 当前进度百分比；`null` 表示服务端算不出总体进度。 */
const progressPercent = computed(() => progress.progress.value?.percent ?? null)

/** 最近一条状态原文。 */
const progressStatus = computed(() => progress.progress.value?.status ?? '')

/** 实时预览拆解结果：让用户提交前就看到「会去拉什么」。 */
const preview = computed(() => {
  const { image, tag } = splitImageReference(reference.value)

  if (image.length === 0) return null

  return { image, tag: tag ?? 'latest' }
})

watch(visible, (open) => {
  if (!open) return

  errorMessage.value = null
  platform.value = ''
  // 重新打开就是一份新草稿：上一次没提交的内容不该被「放弃草稿」拦住。
  dirty.value = false
})

// ⚠️ 只有**用户改过**输入才算草稿：预填 / 重置都不算。
watch([reference, platform], () => {
  if (!visible.value) return
  dirty.value = true
})

async function submit(): Promise<void> {
  const { image, tag } = splitImageReference(reference.value)

  if (image.length === 0) {
    errorMessage.value = t('image.pull.required')
    return
  }

  submitting.value = true
  errorMessage.value = null

  // 先生成令牌并订阅，再发起拉取——反过来会有「拉取已经开始但还没订阅上」的窗口。
  const token = createProgressToken()
  progress.start(token)

  try {
    const result = await pullImage(props.hostId, {
      image,
      tag,
      platform: platform.value.trim() || undefined,
      progressToken: token
    })

    ElMessage({
      type: 'success',
      message: t('image.pull.done', { reference: result.reference }),
      showClose: true
    })
    reference.value = ''
    dirty.value = false
    emit('pulled', result)
  } catch (e) {
    // 两类失败都要能看懂：1401「镜像 / 仓库不存在」、1402「仓库拒绝或网络中断」。
    // 后者在 Docker 侧 HTTP 仍是 200，错误只在进度流里，由后端翻译——因此这里的
    // 文案要能容纳「被拒绝」这种非网络原因。
    errorMessage.value = e instanceof Error ? e.message : String(e)
  } finally {
    progress.stop()
    submitting.value = false
  }
}


</script>

<template>
  <el-dialog
    v-model="visible"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    :title="t('image.pull.title')"
    width="min(520px, 92vw)"
    :close-on-click-modal="!submitting"
    :close-on-press-escape="!submitting"
  >
    <el-form label-position="top" @submit.prevent>
      <el-form-item :label="t('image.pull.reference')" required>
        <el-input
          v-model="reference"
          :placeholder="t('image.pull.referencePlaceholder')"
          :disabled="submitting"
          @keyup.enter="submit"
        />
        <p class="mt-1 text-xs text-content-muted">{{ t('image.pull.referenceHint') }}</p>
      </el-form-item>

      <el-form-item :label="t('image.pull.platform')">
        <el-input
          v-model="platform"
          :placeholder="t('image.pull.platformPlaceholder')"
          :disabled="submitting"
        />
        <p class="mt-1 text-xs text-content-muted">{{ t('image.pull.platformHint') }}</p>
      </el-form-item>

      <!-- 提交前把拆解结果摆出来：否则用户看到「已拉取 nginx:latest」才发现自己写的标签被吃掉了 -->
      <div v-if="preview" class="flex items-center justify-between gap-2 text-xs">
        <span class="text-content-muted">{{ t('image.pull.preview') }}</span>
        <span class="font-mono text-content-body">{{ preview.image }}:{{ preview.tag }}</span>
      </div>

      <el-alert
        v-if="errorMessage"
        class="mt-3"
        type="error"
        :closable="false"
        :title="errorMessage"
      />

      <p v-if="submitting" class="mt-3 text-xs text-content-muted">
        {{ t('image.pull.waiting') }}
      </p>

      <!-- 实时进度条（0.5.0）。百分比算不出来时用不确定态条纹，而不是假装是 0%。 -->
      <div v-if="submitting" class="mt-3 flex flex-col gap-1">
        <el-progress
          v-if="progressPercent !== null"
          :percentage="progressPercent"
          :stroke-width="8"
        />
        <el-progress v-else :indeterminate="true" :stroke-width="8" :show-text="false" />
        <p v-if="progressStatus" class="truncate text-xs text-content-faint">
          {{ progressStatus }}
        </p>
      </div>
    </el-form>

    <template #footer>
      <!--
        取消 / 提交放在**同一个操作区**：手机上内容区可能很长，
        按钮分散在两处的话，提交键会被顶到屏幕外。
      -->
      <div class="flex gap-2">
        <el-button class="flex-1" :disabled="submitting" @click="close">{{ t('common.cancel') }}</el-button>
        <el-button class="flex-1" type="primary" :loading="submitting" @click="submit">
          {{ submitting ? t('image.pull.submitting') : t('image.action.pull') }}
        </el-button>
      </div>
    </template>
  </el-dialog>
</template>
