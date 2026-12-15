<script setup lang="ts">
import { nextTick, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import SectionCard from '@/components/common/SectionCard.vue'
import { useAuthStore } from '@/stores/auth'
import { getSecuritySettings, updateSecuritySettings } from '@/api/security-settings'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import type { SecurityPolicyOptions } from '@/types/api'

/**
 * 密码策略卡片（0.13.0）。
 *
 * ## 为什么只对 `user.write` 显示
 * 它是**实例级**设置：一份管所有人的密码强度与有效期。
 * 后端由 `user.write` 把守，前端提前隐藏只是为了让非管理员不去点一个必然 403 的保存按钮。
 *
 * ## 为什么保存后不重新拉取
 * 接口原样返回保存后的策略，直接用返回值覆盖即可——
 * 多一次往返只会让「保存成功」与「界面更新」之间多一个可失败的环节。
 *
 * ## 手机上为什么变成**全屏对话框**
 * 五个字段（含两个数字输入）在 390px 宽的一栏里排下来，
 * 输入框会被挤到只剩几十像素，而数字输入框还要给增减按钮留位置。
 * 全屏单栏之后：字段竖排、内容区自己滚、取消 / 保存固定在底部，
 * 软键盘弹起时保存键仍然够得着。
 */
const { t } = useI18n()
const auth = useAuthStore()

const visible = ref(false)
const loading = ref(false)
const saving = ref(false)
const error = ref<string | null>(null)

const form = ref<SecurityPolicyOptions>({
  minLength: 10,
  requireLetter: true,
  requireDigitOrSymbol: true,
  passwordExpiryDays: 0,
  mustChangeOnFirstLogin: true
})

/** 手机上：编辑入口打开的对话框 */
const editVisible = ref(false)
/** 错误提示本身：出错时把它滚进可视区 */
const errorRef = ref<HTMLElement | null>(null)

const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(editVisible, saving)

/** 表单被改过 ⇒ 关闭时提示「放弃修改」 */
function markDirty(): void {
  dirty.value = true
}

async function load(): Promise<void> {
  loading.value = true
  try {
    form.value = await getSecuritySettings()
    visible.value = true
    error.value = null
  } catch {
    // 无权 / 后端不可用：整张卡片不渲染，而不是显示一堆禁用控件。
    visible.value = false
  } finally {
    loading.value = false
  }
}

/** 手机端：打开编辑对话框。 */
function openEdit(): void {
  error.value = null
  dirty.value = false
  editVisible.value = true
}

async function save(): Promise<void> {
  saving.value = true
  error.value = null
  try {
    form.value = await updateSecuritySettings(form.value)
    ElMessage.success(t('common.saved'))
    if (mobile.value) editVisible.value = false
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
    // 手机上错误在对话框下半部分，可能落在软键盘遮住的那半屏里——
    // 不滚过去的话用户只看到「点了没反应」。
    //
    // ⚠️ 这里滚的是**错误提示本身**而不是某个字段：
    // 密码策略的保存失败是整体失败（后端拒绝整份策略），
    // 没有「哪个字段填错了」这回事，硬指一个字段反而会指错。
    if (mobile.value) {
      await nextTick()
      errorRef.value?.scrollIntoView({ block: 'center' })
    }
  } finally {
    saving.value = false
  }
}

onMounted(load)
</script>

<template>
  <SectionCard v-if="visible && auth.hasPermission('user.write')" :title="t('settings.security.title')">
    <p class="mb-4 text-sm text-content-body">
      {{ t('settings.security.description') }}
    </p>

    <!--
      手机端：卡片只给**摘要 + 编辑入口**，
      真正的表单在全屏对话框里（见下方）。
    -->
    <template v-if="mobile">
      <dl class="security-summary">
        <div class="security-summary-row">
          <dt>{{ t('settings.security.minLength') }}</dt>
          <dd>{{ form.minLength }}</dd>
        </div>
        <div class="security-summary-row">
          <dt>{{ t('settings.security.requireLetter') }}</dt>
          <dd>{{ form.requireLetter ? t('common.enabled') : t('common.disabled') }}</dd>
        </div>
        <div class="security-summary-row">
          <dt>{{ t('settings.security.requireDigitOrSymbol') }}</dt>
          <dd>{{ form.requireDigitOrSymbol ? t('common.enabled') : t('common.disabled') }}</dd>
        </div>
        <div class="security-summary-row">
          <dt>{{ t('settings.security.expiry') }}</dt>
          <dd>{{ form.passwordExpiryDays }}</dd>
        </div>
        <div class="security-summary-row">
          <dt>{{ t('settings.security.mustChangeOnFirstLogin') }}</dt>
          <dd>{{ form.mustChangeOnFirstLogin ? t('common.enabled') : t('common.disabled') }}</dd>
        </div>
      </dl>

      <p v-if="error" role="alert" class="mt-3 text-sm text-status-danger">{{ error }}</p>

      <el-button type="primary" class="!min-h-11 w-full mt-4" @click="openEdit">
        {{ t('common.edit') }}
      </el-button>
    </template>

    <div v-else v-loading="loading" class="space-y-4">
      <div class="flex items-center justify-between gap-4 flex-wrap">
        <span class="text-sm text-content-body">{{ t('settings.security.minLength') }}</span>
        <el-input-number v-model="form.minLength" :min="1" :max="1024" size="small" />
      </div>

      <div class="flex items-center justify-between gap-4 flex-wrap">
        <span class="text-sm text-content-body">{{ t('settings.security.requireLetter') }}</span>
        <el-switch v-model="form.requireLetter" />
      </div>

      <div class="flex items-center justify-between gap-4 flex-wrap">
        <span class="text-sm text-content-body">{{ t('settings.security.requireDigitOrSymbol') }}</span>
        <el-switch v-model="form.requireDigitOrSymbol" />
      </div>

      <div class="flex items-center justify-between gap-4 flex-wrap">
        <div class="min-w-0">
          <span class="text-sm text-content-body">{{ t('settings.security.expiry') }}</span>
          <p class="text-xs text-content-muted">{{ t('settings.security.expiryHint') }}</p>
        </div>
        <el-input-number v-model="form.passwordExpiryDays" :min="0" :max="3650" size="small" />
      </div>

      <div class="flex items-center justify-between gap-4 flex-wrap">
        <span class="text-sm text-content-body">{{ t('settings.security.mustChangeOnFirstLogin') }}</span>
        <el-switch v-model="form.mustChangeOnFirstLogin" />
      </div>

      <p v-if="error" role="alert" class="text-sm text-status-danger">{{ error }}</p>

      <div class="flex justify-end">
        <el-button type="primary" :loading="saving" @click="save">
          {{ t('common.save') }}
        </el-button>
      </div>
    </div>
  </SectionCard>

  <!--
    手机端的编辑对话框：全屏单栏，内容区自己滚，取消 / 保存固定在底部。
    ⚠️ 字段的 44px 触控高度由 `styles/main.css` 的 `.mobile-form-dialog` 统一处理。
  -->
  <el-dialog
    v-if="mobile"
    v-model="editVisible"
    class="mobile-form-dialog"
    :style="style"
    :before-close="beforeClose"
    :footer-class="'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'"
    :title="t('settings.security.title')"
    :fullscreen="mobile"
    width="min(480px, 92vw)"
  >
    <div>
      <p class="mb-4 text-sm text-content-body">
        {{ t('settings.security.description') }}
      </p>

      <div class="space-y-4">
        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.security.minLength') }}</span>
          <el-input-number v-model="form.minLength" :min="1" :max="1024" @change="markDirty" />
        </div>

        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.security.requireLetter') }}</span>
          <el-switch v-model="form.requireLetter" @change="markDirty" />
        </div>

        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.security.requireDigitOrSymbol') }}</span>
          <el-switch v-model="form.requireDigitOrSymbol" @change="markDirty" />
        </div>

        <div class="flex items-center justify-between gap-4 flex-wrap">
          <div class="min-w-0">
            <span class="text-sm text-content-body">{{ t('settings.security.expiry') }}</span>
            <p class="text-xs text-content-muted">{{ t('settings.security.expiryHint') }}</p>
          </div>
          <el-input-number v-model="form.passwordExpiryDays" :min="0" :max="3650" @change="markDirty" />
        </div>

        <div class="flex items-center justify-between gap-4 flex-wrap">
          <span class="text-sm text-content-body">{{ t('settings.security.mustChangeOnFirstLogin') }}</span>
          <el-switch v-model="form.mustChangeOnFirstLogin" @change="markDirty" />
        </div>

        <p v-if="error" ref="errorRef" role="alert" class="text-sm text-status-danger">{{ error }}</p>
      </div>
    </div>

    <template #footer>
      <el-button class="!min-h-11 flex-1" @click="close()">{{ t('common.cancel') }}</el-button>
      <el-button type="primary" class="!min-h-11 flex-1" :loading="saving" @click="save">
        {{ t('common.save') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
/*
  摘要项：键固定不压缩，值才允许省略——
  键被压缩会让「最小长度」读成「小长度」。
*/
.security-summary {
  display: grid;
  gap: .375rem;
}
.security-summary-row {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: 1rem;
  min-width: 0;
}
.security-summary dt {
  min-width: 0;
  color: rgb(var(--text-body));
  font-size: .875rem;
}
.security-summary dd {
  flex: none;
  color: rgb(var(--text-muted));
  font-size: .875rem;
  font-variant-numeric: tabular-nums;
}

/*
  开关的触控目标：EP 的 `.el-switch` 默认高 32px，手机上不够。
  这里只抬**高度**（内核仍是 20px），视觉不变，可点区域变高。
*/
:deep(.el-dialog.mobile-form-dialog .el-switch) {
  height: 44px;
}
</style>
