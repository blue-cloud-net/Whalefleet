<script lang="ts">
/**
 * 危险确认的**两档**（0.20.0 移动端适配，任务 S12）。
 *
 * ## 为什么是「两档」而不是一档
 *
 * 危险动作的可逆程度差别很大，用同一个确认方式会两头不讨好：
 *
 * - **删一个具名对象**（容器 `web-api`、镜像 `nginx:1.27`）⇒ 输入**资源名**。
 *   名字唯一、用户认得，输入它就说明「我知道我要删的是哪一个」。
 * - **清理一批无名对象**（本主机上未使用的镜像）⇒ 没有名字可输，
 *   只能输入一个**固定短语**（如「确认清理」）。
 *   这类操作的范围是「凡是没被用的都算」，用户能确认的是**意图**而不是**对象**。
 *
 * ## 两档的标题与副标题**必须不同**
 *
 * 副标题是用户点「确认」前**唯一的判断依据**——它要写清
 * 「主机 + 动作 + 对象 / 范围」。两档共用一句话，
 * 就等于用户在「删一个容器」和「清一批镜像」面前看到同一张脸。
 *
 * ⚠️ 这条由 `src/components/common/__tests__/danger-confirm.spec.ts` 守着
 * （AGENTS.md 陷阱 84）。
 */

/** 危险确认的档位。 */
export type DangerConfirmMode = 'name' | 'phrase'

/** 翻译函数签名（与 vue-i18n 的 `t` 兼容）。 */
export type DangerTranslate = (key: string, named?: Record<string, unknown>) => string

/** 确认范围要写清的三样：主机、动作、对象 / 范围。 */
export interface DangerConfirmParams {
  /** 主机名。 */
  host: string
  /** 动作（**已本地化**的动词，如「删除」「清理」）。 */
  action: string
  /** 资源名（`name` 档用）。 */
  objectName?: string
  /** 范围（`phrase` 档用，如「未使用镜像」）。 */
  scope?: string
  /** 固定短语（`phrase` 档用，如「确认清理」）。 */
  phrase?: string
}

/** 一档确认的全部文案。 */
export interface DangerConfirmCopy {
  /** 标题。 */
  title: string
  /** 副标题：主机 + 动作 + 对象 / 范围。 */
  subtitle: string
  /** 确认按钮文字。 */
  confirmLabel: string
  /** 输入框占位符。 */
  placeholder: string
  /** 输入提示句（要输入什么）。 */
  prompt: string
  /** 输入框标签。 */
  fieldLabel: string
  /** 输入匹配后的提示。 */
  matchedHint: string
  /** 输入不匹配时的提示。 */
  mismatchHint: string
  /** 期望输入的原文（`name` 档是资源名，`phrase` 档是固定短语）。 */
  expected: string
}

/**
 * 各档的词条 key。
 *
 * ⚠️ **显式映射，不在模板里拼 ``t(`mobile.danger.${mode}.title`)``**：
 * 拼出来的 key 一旦不存在，vue-i18n **只告警不报错**，界面上直接显示
 * `mobile.danger.name.title` 这种原始 key 路径（AGENTS.md 前端约定）。
 */
export const DANGER_CONFIRM_KEYS = {
  name: {
    title: 'mobile.danger.name.title',
    subtitle: 'mobile.danger.name.subtitle',
    confirm: 'mobile.danger.name.confirm',
    placeholder: 'mobile.danger.name.placeholder',
    prompt: 'mobile.danger.name.prompt',
    fieldLabel: 'mobile.danger.name.fieldLabel',
    matched: 'mobile.danger.name.matched',
    mismatch: 'mobile.danger.name.mismatch'
  },
  phrase: {
    title: 'mobile.danger.phrase.title',
    subtitle: 'mobile.danger.phrase.subtitle',
    confirm: 'mobile.danger.phrase.confirm',
    placeholder: 'mobile.danger.phrase.placeholder',
    prompt: 'mobile.danger.phrase.prompt',
    fieldLabel: 'mobile.danger.phrase.fieldLabel',
    matched: 'mobile.danger.phrase.matched',
    mismatch: 'mobile.danger.phrase.mismatch'
  }
} as const

/**
 * 取一档确认的全部文案。
 *
 * ## 纯函数
 *
 * 不碰组件状态、不读全局单例，只把「档位 + 范围」翻译成一组文案。
 * 这样「各档文案互不相同」这条约束可以**脱离界面**直接断言
 * （见 `__tests__/danger-confirm.spec.ts`）。
 *
 * @param mode 档位。
 * @param params 确认范围（主机 / 动作 / 对象 / 范围 / 短语）。
 * @param translate 翻译函数（vue-i18n 的 `t`）。
 */
export function dangerConfirmCopy(
  mode: DangerConfirmMode,
  params: DangerConfirmParams,
  translate: DangerTranslate
): DangerConfirmCopy {
  const keys = DANGER_CONFIRM_KEYS[mode]
  const object = params.objectName ?? ''
  const scope = params.scope ?? ''
  const phrase = params.phrase ?? ''

  if (mode === 'name') {
    return {
      title: translate(keys.title, { action: params.action, object }),
      subtitle: translate(keys.subtitle, { host: params.host, action: params.action, object }),
      confirmLabel: translate(keys.confirm),
      placeholder: translate(keys.placeholder),
      prompt: translate(keys.prompt, { object }),
      fieldLabel: translate(keys.fieldLabel),
      matchedHint: translate(keys.matched),
      mismatchHint: translate(keys.mismatch, { object }),
      expected: object
    }
  }

  return {
    title: translate(keys.title, { action: params.action, scope }),
    subtitle: translate(keys.subtitle, { host: params.host, action: params.action, scope }),
    confirmLabel: translate(keys.confirm),
    placeholder: translate(keys.placeholder),
    prompt: translate(keys.prompt, { phrase }),
    fieldLabel: translate(keys.fieldLabel),
    matchedHint: translate(keys.matched),
    mismatchHint: translate(keys.mismatch, { phrase }),
    expected: phrase
  }
}
</script>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import EmphasisText from '@/components/common/EmphasisText.vue'

/**
 * 危险确认对话框（手机全屏单栏 / 桌面居中弹窗）。
 *
 * ## 提交按钮在输入不匹配时**禁用**
 *
 * 不是「点了才报错」：按钮灰着，用户就知道还差一步。
 * 同时给一句**可读**的提示（不只是输入框变红）——
 * 「输入与 web-api 不一致」比一个红框有用得多。
 *
 * ## 为什么副标题里必须有主机名
 *
 * 危险确认弹窗是从**列表页**弹出来的，上下文是「这一页」；
 * 但用户真正要确认的是「**这台主机**上的这个东西」。
 * 只写「删除 web-api」时，用户分不清自己是不是在另一台机器上看到了同名容器。
 */
const props = withDefaults(
  defineProps<{
    /** 档位：`name` = 输入资源名；`phrase` = 输入固定短语。 */
    mode: DangerConfirmMode
    /** 主机名（写进副标题）。 */
    host: string
    /** 动作（**已本地化**的动词，如「删除」「清理」）。 */
    action: string
    /** 资源名（`name` 档用）。 */
    objectName?: string
    /** 范围（`phrase` 档用，如「未使用镜像」）。 */
    scope?: string
    /** 固定短语（`phrase` 档用，如「确认清理」）。 */
    phrase?: string
    /** 动作执行中（确认按钮转圈且禁用）。 */
    submitting?: boolean
  }>(),
  { objectName: '', scope: '', phrase: '', submitting: false }
)

const emit = defineEmits<{ confirm: [] }>()

/** 可见性（`v-model`）。 */
const visible = defineModel<boolean>({ required: true })

const { t } = useI18n()

/** 把 vue-i18n 的 `t` 收成组件能用的形状（少一层重载噪音）。 */
const translate: DangerTranslate = (key, named) =>
  named === undefined ? t(key) : t(key, named)

/** 本档的全部文案。 */
const copy = computed(() =>
  dangerConfirmCopy(
    props.mode,
    {
      host: props.host,
      action: props.action,
      objectName: props.objectName,
      scope: props.scope,
      phrase: props.phrase
    },
    translate
  )
)

/** 用户输入的确认内容。 */
const input = ref('')

/** 提交中（供草稿保护判断「正在执行就别关」）。 */
const submittingRef = computed(() => props.submitting)

/**
 * 手机上扩成全屏单栏（`useMobileFormDialog`）：内容区自己滚，
 * 取消 / 确认固定在底部；软键盘弹出时按**可视视口**收缩。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(visible, submittingRef)

/**
 * 输入是否与期望一致。
 *
 * ⚠️ **去首尾空白后逐字比较，不做大小写折叠**：
 * 镜像引用（`nginx:1.27`）与容器名都是大小写敏感的，
 * 折叠大小写会让「看起来对」的输入真的放行一个不同的对象。
 */
const matched = computed(
  () => copy.value.expected.length > 0 && input.value.trim() === copy.value.expected.trim()
)

/** 有输入但不匹配 ⇒ 提示 + 输入框标红。 */
const showMismatch = computed(() => input.value.trim().length > 0 && !matched.value)

/** 提交按钮的可用条件：输入必须已经匹配。 */
const canConfirm = computed(() => matched.value && !props.submitting)

watch(visible, (open) => {
  if (!open) return
  // 重新打开就是一份新草稿：上一次没提交完的输入不该留着。
  input.value = ''
  dirty.value = false
})

watch(input, (value) => {
  // 只有**用户真的输入了**才算草稿：空输入不该拦住「取消」。
  dirty.value = value.length > 0
})

/** 确认。 */
function confirm(): void {
  if (!canConfirm.value) return
  emit('confirm')
}
</script>

<template>
  <el-dialog
    v-model="visible"
    class="danger-confirm-dialog"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    :close-on-click-modal="false"
    width="520px"
    append-to-body
  >
    <template #header>
      <div class="danger-confirm-head">
        <h2 class="danger-confirm-title">{{ copy.title }}</h2>
        <p class="danger-confirm-subtitle">{{ copy.subtitle }}</p>
      </div>
    </template>

    <div class="danger-confirm-body">
      <p class="danger-confirm-prompt">
        <EmphasisText :text="copy.prompt" />
      </p>

      <label class="danger-confirm-field">
        <span class="danger-confirm-label">{{ copy.fieldLabel }}</span>
        <input
          v-model="input"
          type="text"
          class="danger-confirm-input"
          :class="{ 'is-invalid': showMismatch }"
          :placeholder="copy.placeholder"
          :aria-invalid="showMismatch ? 'true' : 'false'"
          autocomplete="off"
          autocapitalize="none"
          spellcheck="false"
        />
        <!--
          不匹配时给**可读**的原因，不只是把框变红：
          红框只说「错了」，这句话说「差在哪儿」。
        -->
        <span v-if="showMismatch" class="danger-confirm-hint is-bad">{{ copy.mismatchHint }}</span>
        <span v-else-if="matched" class="danger-confirm-hint is-ok">{{ copy.matchedHint }}</span>
      </label>

      <!-- 附加说明（如「仍有 2 个容器在用」）。 -->
      <slot />
    </div>

    <template #footer>
      <div class="danger-confirm-actions">
        <button
          type="button"
          class="danger-confirm-button"
          :disabled="submitting"
          @click="close"
        >
          {{ t('common.cancel') }}
        </button>
        <button
          type="button"
          class="danger-confirm-button is-danger"
          :disabled="!canConfirm"
          @click="confirm"
        >
          {{ copy.confirmLabel }}
        </button>
      </div>
    </template>
  </el-dialog>
</template>

<style scoped>
.danger-confirm-head {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .25rem;
}
.danger-confirm-title {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: 1rem;
  font-weight: 600;
  line-height: 1.4;
}
.danger-confirm-subtitle {
  margin: 0;
  color: rgb(var(--text-muted));
  font-size: .8125rem;
  line-height: 1.55;
  overflow-wrap: anywhere;
}
.danger-confirm-body {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .75rem;
}
.danger-confirm-prompt {
  margin: 0;
  color: rgb(var(--text-body));
  font-size: .875rem;
  line-height: 1.6;
}
.danger-confirm-field {
  display: flex;
  min-width: 0;
  flex-direction: column;
  gap: .3125rem;
}
.danger-confirm-label {
  color: rgb(var(--text-muted));
  font-size: .8125rem;
  font-weight: 600;
}
/* 触控目标 ≥ 44px；失焦不塌陷 */
.danger-confirm-input {
  width: 100%;
  min-height: 44px;
  padding: 9px 11px;
  border: 1px solid var(--border-strong);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: rgb(var(--text-strong));
  font: inherit;
  font-size: .9375rem;
}
.danger-confirm-input:focus-visible {
  outline: 2px solid rgb(var(--brand-500));
  outline-offset: 1px;
}
.danger-confirm-input.is-invalid {
  border-color: rgb(var(--status-down));
}
.danger-confirm-hint {
  font-size: .75rem;
  font-weight: 500;
  line-height: 1.5;
}
.danger-confirm-hint.is-bad {
  color: rgb(var(--status-down));
}
.danger-confirm-hint.is-ok {
  color: rgb(var(--status-ok));
}
.danger-confirm-actions {
  display: flex;
  gap: .5rem;
}
/* 触控目标 ≥ 44px */
.danger-confirm-button {
  display: inline-flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  min-height: 44px;
  padding: 0 .875rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: rgb(var(--text-body));
  font: inherit;
  font-size: .875rem;
  white-space: nowrap;
}
.danger-confirm-button:disabled {
  opacity: .5;
  cursor: not-allowed;
}
/* 危险动作：整块用 `--status-down`，而不是只给个红字 */
.danger-confirm-button.is-danger {
  border-color: transparent;
  background: rgb(var(--status-down));
  color: #fff;
  font-weight: 600;
}
</style>
