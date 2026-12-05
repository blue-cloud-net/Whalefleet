<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import { getHostDiskUsage } from '@/api/host'
import { pruneImages } from '@/api/image'
import { pruneVolumes } from '@/api/volume'
import { buildPrunePreview, pruneCandidateLabel } from '@/utils/prune-preview'
import { formatBytes } from '@/utils/container-status'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import EmphasisText from '@/components/common/EmphasisText.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import type { PruneResult } from '@/types/api'
import type { PrunePreview } from '@/utils/prune-preview'

/**
 * 资源清理对话框（0.7.0）：镜像与数据卷共用。
 *
 * ## 为什么必须先看清单再确认
 * 清理端点的请求里**没有「要删哪些」**——选哪些由守护进程按
 * 「没有被任何容器使用 / 引用」判断。因此本对话框唯一的安全阀就是
 * **在动手之前把候选清单摆出来**。
 *
 * ## 为什么预览与实际结果可能不一致（而且要如实说）
 * - 预览来自 `GET /hosts/{hostId}/system/df`，是**策略级**的候选；
 * - 守护进程在真正删除时还会**跳过带挂载选项的卷**（那些其实不是本地卷），
 *   并按自己的引用计数判断。
 *
 * 因此结果区展示的是**实际删掉了什么**（后端回传的 `deleted`），
 * 而不是把预览原样再念一遍。
 *
 * ## 手机上改为全屏单栏面板（0.20.0，任务 B6-1）
 * 清理要在手机上**能从头做完**：看清候选清单、确认、看到结果。
 * 手机布局下扩成全屏单栏（`useMobileFormDialog`）：内容区自己滚，
 * 取消与确认固定在底部。
 * ⚠️ 三档范围的标题与副标题**一个字都不能改**——它们是这套流程的安全阀。
 */
/**
 * 清理的三种范围。
 *
 * ⚠️ **它们必须各自有独立的标题与副标题**：
 * 「清理悬空镜像」与「清理所有未使用镜像」删掉的东西**完全不同**，
 * 而两者的不可逆程度差了一个数量级（后者会连带删掉有标签的镜像）。
 * 共用一句话 = 用户在点「确认清理」之前不知道自己在删什么。
 */
type PruneScope = 'dangling' | 'all' | 'volumes'

/**
 * 范围 → 标题 / 副标题的 i18n key。
 *
 * ⚠️ **必须显式映射，不能在模板里拼 ``t(`prune.title.${scope}`)``**：
 * 拼出来的 key 一旦不存在，vue-i18n **只告警不报错**，界面上直接显示
 * `prune.title.dangling` 这种原始 key 路径——构建与测试都拦不住
 * （见 AGENTS.md「常见陷阱」）。显式映射让「范围」与「词条」的关系
 * 一眼可查，新增范围时漏登记词条也会在这里露出来。
 */
const SCOPE_TITLE_KEYS: Record<PruneScope, string> = {
  dangling: 'prune.title.dangling',
  all: 'prune.title.all',
  volumes: 'prune.title.volumes'
}

const SCOPE_SUBTITLE_KEYS: Record<PruneScope, string> = {
  dangling: 'prune.subtitle.dangling',
  all: 'prune.subtitle.all',
  volumes: 'prune.subtitle.volumes'
}

/**
 * 范围 → **短名词**（固定短语确认那一步拼标题用）。
 *
 * ⚠️ 必须显式映射，不能在模板里拼 ``t(`prune.scope.${scope}`)``——
 * 拼出来的 key 不存在时 vue-i18n 只告警不报错，界面上直接显示 key 路径。
 */
const SCOPE_SHORT_KEYS: Record<PruneScope, string> = {
  dangling: 'prune.scope.dangling',
  all: 'prune.scope.all',
  volumes: 'prune.scope.volumes'
}

const props = defineProps<{
  hostId: string
  /**
   * 清理范围。
   *
   * - `dangling` = 只清悬空镜像（一个标签都不剩的）；
   * - `all` = 清所有未被容器使用的镜像（等价 `docker image prune -a`）；
   * - `volumes` = 清未被引用的数据卷。
   */
  scope: PruneScope
}>()

const visible = defineModel<boolean>({ required: true })

const emit = defineEmits<{ done: [] }>()

const { t } = useI18n()

const loading = ref(false)
const submitting = ref(false)
const errorMessage = ref<string | null>(null)
const preview = ref<PrunePreview>({ candidates: [], unknownCount: 0, reclaimable: null, totalCount: null })

/**
 * 「高级」折叠区当前展开的折叠项名称。
 *
 * ⚠️ **必须是数组**：Element Plus 的 `el-collapse` 的 `modelValue` 契约是
 * `Array | String | Number`，传布尔值会触发 prop 类型告警，且展开状态
 * 由 `name` 匹配决定——布尔值永远匹配不上任何 `name`，折叠项因此打不开。
 * 这里用**名称数组**（而不是布尔量）正是为了对上那个契约。
 */
const advancedOpen = ref<string[]>([])
/** 标签过滤表达式（`key` 或 `key=value`）；空串 = 不过滤。 */
const label = ref('')

/** 清理完成后的实际结果；非 `null` 时对话框切到「结果」视图。 */
const result = ref<PruneResult | null>(null)

/**
 * 手机端的**固定短语确认**闸门（设计稿 10-operations 第 8 张图）。
 *
 * ⚠️ **只在手机端生效**：桌面上点「确认清理」直接执行。
 * 清理是**批量不可逆**操作，而这一档没有对象名可输——
 * 用户能确认的是**意图**（「就是要清理」）而不是**对象**。
 */
const phraseConfirmVisible = ref(false)

/**
 * 只有「全量清理」两档要过短语闸门。
 *
 * ⚠️ 清**悬空镜像**（一个标签都不剩的残留）不进闸门：
 * 它的破坏面小一个数量级，而设计稿也只给「未使用镜像」配了短语确认。
 */
const needsPhraseGate = computed(() => props.scope === 'all' || props.scope === 'volumes')

/**
 * 手机上的全屏单栏面板：内容区自己滚，取消 / 确认固定在底部。
 *
 * ⚠️ `dirty` 只保护**标签过滤**那一处输入：清单与范围是服务端给的，
 * 用户改不了；被保护的是「手滑关掉，白填一遍标签过滤」。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(visible, submitting)

watch(mobile, (narrow) => {
  // ⚠️ 同 `ContainersView`：离开手机布局时确认组件会被卸载，
  // 不主动关掉的话转回来会**重新弹出一个还开着的确认框**。
  if (!narrow) phraseConfirmVisible.value = false
})

const isImages = computed(() => props.scope !== 'volumes')

/**
 * 是否只清悬空镜像。
 *
 * 悬空的判据是「一个标签都不剩」——**不是**「没被容器使用」。
 * 后者对应 `all` 范围，会连带删掉有标签的镜像。
 */
const danglingOnly = computed(() => props.scope === 'dangling')

const byteUnits = computed(() => ({
  b: t('unit.byte'),
  kib: t('unit.kib'),
  mib: t('unit.mib'),
  gib: t('unit.gib')
}))

/**
 * 填了标签过滤时，预览**不再**等于实际清理范围。
 *
 * `system/df` 不支持按标签过滤，因此预览永远是全量候选；
 * 而实际清理只动带该标签的资源。不说清楚就成了隐性谎报。
 */
const hasLabelFilter = computed(() => label.value.trim().length > 0)

/** 候选为空时不该让用户点「清理」——那是一次没有任何效果的不可逆操作。 */
const canSubmit = computed(
  () => !submitting.value && !loading.value && preview.value.candidates.length > 0
)

async function load(): Promise<void> {
  loading.value = true
  errorMessage.value = null

  try {
    const usage = await getHostDiskUsage(
      props.hostId,
      isImages.value ? 'image' : 'volume'
    )

    preview.value = buildPrunePreview(isImages.value ? usage.images : usage.volumes, {
      danglingOnly: isImages.value ? danglingOnly.value : undefined
    })
  } catch (e) {
    errorMessage.value = e instanceof Error ? e.message : String(e)
    preview.value = { candidates: [], unknownCount: 0, reclaimable: null, totalCount: null }
  } finally {
    loading.value = false
  }
}

watch(visible, (open) => {
  if (!open) return

  label.value = ''
  advancedOpen.value = []
  result.value = null
  // 重新打开就是一份新草稿：上一次没提交的标签过滤不该被「放弃草稿」拦住。
  dirty.value = false
  void load()
})

// ⚠️ 只有**用户改过**标签过滤才算草稿。
watch(label, () => {
  if (!visible.value) return
  dirty.value = true
})

/**
 * 提交清理。
 *
 * ⚠️ 手机端先过**固定短语确认**（`needsPhraseGate`），桌面上直接执行。
 */
function submit(): void {
  if (!canSubmit.value) return

  if (mobile.value && needsPhraseGate.value) {
    phraseConfirmVisible.value = true
    return
  }

  void executePrune()
}

/** 真正调用清理端点。 */
async function executePrune(): Promise<void> {
  if (!canSubmit.value) return

  submitting.value = true
  errorMessage.value = null

  try {
    const trimmed = label.value.trim()
    const payload = trimmed.length > 0 ? { label: trimmed } : {}

    result.value = isImages.value
      ? await pruneImages(props.hostId, {
          ...payload,
          danglingOnly: danglingOnly.value
        })
      : await pruneVolumes(props.hostId, payload)

    ElMessage.success(t('prune.done', { count: result.value.deleted.length }))

    // 清理已经执行完了，标签过滤的草稿不再有意义：这时再问「要不要放弃草稿」是多余的。
    dirty.value = false

    // 结果要在对话框里显示（实际删了什么），因此不立刻关闭
    emit('done')
  } catch (e) {
    errorMessage.value = e instanceof Error ? e.message : String(e)
  } finally {
    submitting.value = false
  }
}


/** 短语匹配后真正清理。 */
async function onPhraseConfirm(): Promise<void> {
  phraseConfirmVisible.value = false
  await executePrune()
}

</script>

<template>
  <el-dialog
    v-model="visible"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    :title="t(SCOPE_TITLE_KEYS[scope])"
    width="560px"
  >
    <!-- 结果视图：展示「实际删掉了什么」 -->
    <div v-if="result !== null">
      <p class="text-sm text-content-strong">
        {{ t('prune.result.count', { count: result.deleted.length }) }}
      </p>
      <p class="mt-1 text-xs text-content-muted">
        {{ t('prune.result.reclaimed', { size: formatBytes(result.reclaimedBytes, byteUnits) }) }}
      </p>

      <ul v-if="result.deleted.length > 0" class="mt-3 max-h-48 space-y-1 overflow-y-auto">
        <li
          v-for="item in result.deleted"
          :key="item"
          class="break-all font-mono text-xs text-content-muted"
        >
          {{ item }}
        </li>
      </ul>
    </div>

    <!-- 预览视图 -->
    <div v-else v-loading="loading">
      <p class="text-sm text-content-muted">
        <EmphasisText :text="t(SCOPE_SUBTITLE_KEYS[scope])" />
      </p>

      <p v-if="errorMessage !== null" class="mt-3 text-sm text-status-down">
        {{ errorMessage }}
      </p>

      <!--
        「高级」折叠项：标签过滤。
        ⚠️ 默认收起——它是低频用法，而默认展开会让常规清理看起来更复杂。
      -->
      <el-collapse v-model="advancedOpen" class="mt-3">
        <el-collapse-item :title="t('prune.advanced')" name="advanced">
          <label class="text-xs text-content-muted" for="prune-label">{{ t('prune.label.title') }}</label>
          <el-input
            id="prune-label"
            v-model="label"
            class="mt-1"
            size="small"
            :placeholder="t('prune.label.placeholder')"
          />
          <p class="mt-1 text-xs text-content-faint">{{ t('prune.label.hint') }}</p>
        </el-collapse-item>
      </el-collapse>

      <!--
        填了标签过滤时的必读提示：预览是全量候选，实际只清理带该标签的资源。
        不说清楚就是隐性谎报——用户会以为清单里那些都会被删。
      -->
      <p v-if="hasLabelFilter" class="mt-3 text-xs text-status-warn">
        <EmphasisText :text="t('prune.label.previewNote')" />
      </p>

      <div class="mt-4 flex items-baseline justify-between">
        <span class="text-sm font-medium text-content-strong">
          {{ t('prune.candidates', { count: preview.candidates.length }) }}
        </span>
        <span class="text-xs text-content-muted">
          {{ t('prune.reclaimable', { size: formatBytes(preview.reclaimable, byteUnits) }) }}
        </span>
      </div>

      <p v-if="preview.candidates.length === 0 && !loading" class="mt-2 text-sm text-content-faint">
        {{ t('prune.empty') }}
      </p>

      <!--
        候选清单：桌面上限 224px，手机上给到 45vh——
        全屏面板里还只给 224px 的话，用户会以为「就这几个」。
      -->
      <ul v-else class="mt-2 space-y-1 overflow-y-auto" :class="mobile ? 'max-h-[45vh]' : 'max-h-56'">
        <li
          v-for="item in preview.candidates"
          :key="item.id"
          class="flex items-baseline justify-between gap-3 text-xs"
        >
          <span class="min-w-0 break-all font-mono text-content-muted">
            {{ pruneCandidateLabel(item) }}
          </span>
          <span class="shrink-0 text-content-faint">
            {{ formatBytes(item.size, byteUnits) }}
          </span>
        </li>
      </ul>

      <!-- 用量未知的条目：不进候选，但必须让人知道有它们存在 -->
      <p v-if="preview.unknownCount > 0" class="mt-2 text-xs text-status-warn">
        {{ t('prune.unknown', { count: preview.unknownCount }) }}
      </p>

      <!-- 卷特有：带挂载选项的卷不会被清理 -->
      <p v-if="!isImages" class="mt-2 text-xs text-content-faint">
        {{ t('prune.bindMount') }}
      </p>
    </div>

    <template #footer>
      <!-- 取消与确认放在同一个操作区：清单可能很长，按钮不能被顶走。 -->
      <div class="flex gap-2">
        <template v-if="result !== null">
          <el-button class="flex-1" @click="close">{{ t('prune.close') }}</el-button>
        </template>
        <template v-else>
          <el-button class="flex-1" :disabled="submitting" @click="close">{{ t('common.cancel') }}</el-button>
          <el-button
            class="flex-1"
            type="danger"
            :loading="submitting"
            :disabled="!canSubmit"
            @click="submit"
          >
            {{ t('prune.confirm') }}
          </el-button>
        </template>
      </div>
    </template>
  </el-dialog>

  <!--
    固定短语确认（手机端，设计稿 10-operations 第 8 张图）。

    ⚠️ 放在 `el-dialog` **外面**：它是另一个对话框。
    ⚠️ 短语本身是**词条**（`prune.confirm`），不是组件内置的字面量——
    短语是业务口径，通用组件不该决定它。
  -->
  <MobileDangerConfirm
    v-if="mobile"
    v-model="phraseConfirmVisible"
    mode="phrase"
    :host="hostId"
    :action="t('prune.verb')"
    :scope="t(SCOPE_SHORT_KEYS[scope])"
    :phrase="t('prune.confirm')"
    :submitting="submitting"
    @confirm="onPhraseConfirm"
  />
</template>
