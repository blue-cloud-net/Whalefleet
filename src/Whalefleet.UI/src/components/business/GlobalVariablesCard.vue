<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import {
  createGlobalVariable,
  listGlobalVariables,
  removeGlobalVariable,
  updateGlobalVariable
} from '@/api/variables'
import { ApiRequestError } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceMenu, { type MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import type { EnvVariableDto } from '@/types/api'

/**
 * 全局环境变量卡片（0.15.0）。
 *
 * ## 为什么在「全局设置」而不是主机详情里
 * 全局变量对所有 Compose 项目生效，包括还没建出来的项目。
 * 把它挂在某台主机下，等于让「新增一台主机」变成「再填一遍全部变量」——
 * 而 N 份副本迟早会漂移（改了其中一份，其它主机开始认不上）。
 *
 * ## 值永不回显
 * 表格里只显示后端给的遮罩串（`hasValue` 为假时显示「—」）。编辑时值输入框
 * **默认为空**：留空表示「不改值」，要清空值得点「清空值」按钮。
 * 让输入框预填成 `••••••` 会诱导用户把它当成真值提交，一保存就把口令写成了圆点。
 *
 * ## 密钥与 Webhook 覆盖是联动不可变量
 * 勾上「密钥」后「允许 Webhook 覆盖」自动取消并禁用。后端也确实会强制置否
 * （`is_secret = 0 OR webhook_overridable = 0` 是数据库 CHECK）——
 * Webhook 是匿名入口，凭据就是 URL 里的令牌，而 URL 会进反代的 access log。
 *
 * ## 手机形态为什么是卡片而不是表格（0.20.0）
 * 桌面那张表有 5 列、列宽合计 730px。手机容器只有 324px，
 * 而 Element Plus 的表头容器是 `overflow-x: hidden` ⇒ 表头被裁掉、
 * 「描述」与「操作」两列**整列在屏幕外** ⇒ 手机上既读不到备注，
 * 也**没法编辑或删除变量**。所以手机分支改成「一条变量一张小卡」，
 * 做法与 `ComposeVariablesCard.vue` 的手机形态一致。
 */
const { t, te } = useI18n()
const auth = useAuthStore()

/** 变量列表。 */
const items = ref<EnvVariableDto[]>([])

/** 正在加载。 */
const loading = ref(false)

/** 正在提交。 */
const saving = ref(false)

/** 对话框是否可见。 */
const dialogVisible = ref(false)

/** 正在编辑的变量名；`null` 表示新增。 */
const editingName = ref<string | null>(null)

/** 表单。 */
const form = reactive({
  name: '',
  value: '',
  isSecret: false,
  webhookOverridable: false,
  description: ''
})

/** 是否可写。 */
const canWrite = computed(() => auth.hasPermission('variable.write'))

/**
 * 手机上的**全屏单栏**表单（0.20.0）。
 *
 * 内容区自己滚，取消 / 保存固定在底部；软键盘弹起时保存按钮仍然够得着。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(dialogVisible, saving)

/** 手机端删除确认：待删除的目标（`null` = 没有待确认的删除）。 */
const removeTarget = ref<EnvVariableDto | null>(null)
/** 手机端删除确认框是否可见。 */
const removeVisible = ref(false)
/** 删除执行中。 */
const removeBusy = ref(false)

/** 表单标题。 */
const dialogTitle = computed(() =>
  editingName.value === null ? t('variables.global.add') : t('variables.global.edit')
)

/**
 * 变量名是否合法（与后端 `EnvVariableName` 同一规则）。
 *
 * 前端先拦一道不是「重复校验」，而是为了让错误**落在输入框上**：
 * 后端只回一句 `1909`，用户还得自己猜是哪个字符不合法。
 */
function isNameValid(name: string): boolean {
  return /^[A-Za-z_][A-Za-z0-9_]*$/.test(name) && name.length <= 64
}

/**
 * 读取错误码对应的提示；未登记的错误码回退到后端消息。
 *
 * @param error 捕获到的异常。
 * @returns 提示文案。
 */
function describeError(error: unknown): string {
  if (error instanceof ApiRequestError) {
    const key = `variables.error.${error.code}`

    if (te(key)) {
      return t(key)
    }

    return error.message
  }

  return t('common.operationFailed')
}

/** 加载列表。 */
async function load(): Promise<void> {
  loading.value = true

  try {
    items.value = await listGlobalVariables()
  } catch (error) {
    ElMessage.error(describeError(error))
  } finally {
    loading.value = false
  }
}

/** 打开新增对话框。 */
function openCreate(): void {
  editingName.value = null
  form.name = ''
  form.value = ''
  form.isSecret = false
  form.webhookOverridable = false
  form.description = ''
  dialogVisible.value = true
}

/**
 * 打开编辑对话框。
 *
 * @param item 待编辑的变量。
 */
function openEdit(item: EnvVariableDto): void {
  editingName.value = item.name
  form.name = item.name
  // 值不回显：留空 = 不改值。
  form.value = ''
  form.isSecret = item.isSecret
  form.webhookOverridable = item.webhookOverridable
  form.description = item.description ?? ''
  dialogVisible.value = true
}

/**
 * 有输入 ⇒ 算草稿。
 *
 * 打开后什么都不填就退出，不该被「要不要放弃」的弹窗拦住。
 */
watch([() => form.name, () => form.value, () => form.description], () => {
  if (!dialogVisible.value) return
  dirty.value = form.name.length > 0 || form.value.length > 0 || form.description.length > 0
})

/** 提交表单。 */
async function submit(): Promise<void> {
  const name = form.name.trim()

  if (!isNameValid(name)) {
    ElMessage.error(t('variables.error.nameInvalid'))

    return
  }

  saving.value = true

  try {
    const payload = {
      name,
      // 空串 = 「不改值」：不要把它当成本地值提交，否则一次编辑就把口令写成空串。
      value: form.value === '' ? null : form.value,
      isSecret: form.isSecret,
      // 密钥恒不可覆盖：后端也会强制，这里只是别让界面显示出矛盾状态。
      webhookOverridable: form.isSecret ? false : form.webhookOverridable,
      description: form.description.trim() === '' ? null : form.description.trim()
    }

    if (editingName.value === null) {
      await createGlobalVariable(payload)
    } else {
      await updateGlobalVariable(editingName.value, payload)
    }

    ElMessage.success(t('common.saved'))
    dialogVisible.value = false
    await load()
  } catch (error) {
    ElMessage.error(describeError(error))
  } finally {
    saving.value = false
  }
}

/**
 * 删除变量（**桌面路径**）。
 *
 * 手机走 `MobileDangerConfirm`：软键盘弹起后小弹窗里几乎读不到
 * 「删的是谁」，而删掉一个全局变量会让引用它的项目**直接部署不了**——
 * 这一步值得让用户多看一眼。
 *
 * @param item 待删除的变量。
 */
async function removeOnDesktop(item: EnvVariableDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      t('variables.global.removeConfirm', { name: item.name }),
      t('common.confirmTitle'),
      { type: 'warning' }
    )
  } catch {
    return
  }

  await performRemove(item)
}

/**
 * 删除变量（入口）：按当前布局选确认方式。
 *
 * @param item 待删除的变量。
 */
function remove(item: EnvVariableDto): void {
  if (mobile.value) {
    removeTarget.value = item
    removeVisible.value = true

    return
  }

  void removeOnDesktop(item)
}

/**
 * 手机端危险确认通过 ⇒ 真正删除。
 */
async function confirmRemove(): Promise<void> {
  const target = removeTarget.value
  if (!target) return

  await performRemove(target)
}

/**
 * 真正删除。
 *
 * @param item 待删除的变量。
 */
async function performRemove(item: EnvVariableDto): Promise<void> {
  removeBusy.value = true

  try {
    await removeGlobalVariable(item.name)
    ElMessage.success(t('common.deleted'))
    removeVisible.value = false
    await load()
  } catch (error) {
    ElMessage.error(describeError(error))
  } finally {
    removeBusy.value = false
  }
}

/**
 * 手机端的行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * 每一项都**带文字**：手机上的纯图标要靠猜，
 * 而「编辑」与「删除」的差别正是最不该靠猜的地方。
 *
 * @param item 目标变量。
 * @returns 动作清单。
 */
function variableActions(item: EnvVariableDto): MobileResourceAction[] {
  return [
    { label: t('common.edit'), icon: 'i-carbon-edit', run: () => openEdit(item) },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      run: () => remove(item)
    }
  ]
}

/**
 * 取消。
 *
 * 手机上走 `close()`（带草稿保护）：改了值又退出要问一次。
 * 桌面上保持原来的「直接关闭」。
 */
function cancel(): void {
  if (mobile.value) {
    close()

    return
  }

  dialogVisible.value = false
}

/**
 * 从手机转回桌面时收起手机专属的确认框。
 *
 * ⚠️ 确认框在 `v-if="mobile"` 下会被卸载，但 `removeVisible` 仍是 `true` ⇒
 * 转回桌面再转回手机，它又弹出来（旋转残留）。
 */
watch(mobile, (narrow) => {
  if (!narrow) removeVisible.value = false
})

onMounted(load)
</script>

<template>
  <!-- 桌面：原来的表格，一行未动。 -->
  <SectionCard v-if="!mobile" :title="t('variables.global.title')" :description="t('variables.global.hint')">
    <template #actions>
      <el-button
        v-if="canWrite"
        type="primary"
        size="small"
        icon="i-carbon-add"
        @click="openCreate"
      >
        {{ t('variables.global.add') }}
      </el-button>
    </template>

    <div v-loading="loading">
      <EmptyState
        v-if="items.length === 0"
        icon="i-carbon-value-variable"
        :description="t('variables.global.empty')"
        compact
      />

      <el-table v-else :data="items" size="small">
        <el-table-column prop="name" :label="t('variables.name')" min-width="160">
          <template #default="{ row }">
            <span class="font-mono text-xs">{{ row.name }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('variables.value')" min-width="120">
          <template #default="{ row }">
            <!-- 值永不回显：要么是遮罩串，要么是「—」（尚未设置值） -->
            <span v-if="row.hasValue" class="font-mono text-xs">{{ row.valueMasked }}</span>
            <span v-else class="text-content-faint">—</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('variables.flags')" min-width="150">
          <template #default="{ row }">
            <div class="flex flex-wrap items-center gap-1">
              <el-tag v-if="row.isSecret" size="small" type="danger">{{ t('variables.secret') }}</el-tag>
              <!--
                普通变量不显示「非密钥」标签（默认状态不值得占位），
                但「可被 Webhook 覆盖」必须显示——它是**授予了一条远程改值通道**。
              -->
              <el-tag v-if="row.webhookOverridable" size="small" type="warning">
                {{ t('variables.webhookOverridable') }}
              </el-tag>
            </div>
          </template>
        </el-table-column>

        <el-table-column :label="t('variables.description')" min-width="180">
          <template #default="{ row }">
            <span class="text-xs text-content-body">{{ row.description ?? '—' }}</span>
          </template>
        </el-table-column>

        <el-table-column v-if="canWrite" :label="t('common.actions')" width="120" align="right">
          <template #default="{ row }">
            <!-- ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：方形描边按钮 -->
            <div class="flex items-center justify-end gap-1">
              <IconActionButton
                icon="i-carbon-edit"
                :label="t('common.edit')"
                appearance="outlined"
                @click="openEdit(row)"
              />
              <IconActionButton
                icon="i-carbon-trash-can"
                :label="t('common.delete')"
                tone="danger"
                appearance="outlined"
                @click="remove(row)"
              />
            </div>
          </template>
        </el-table-column>
      </el-table>
    </div>
  </SectionCard>

  <!-- 手机形态：一条变量一张小卡（没有表格）。 -->
  <div v-else class="mobile-variables">
    <p class="text-xs text-content-muted">{{ t('variables.global.hint') }}</p>

    <el-button
      v-if="canWrite"
      type="primary"
      class="mobile-variables-add"
      icon="i-carbon-add"
      @click="openCreate"
    >
      {{ t('variables.global.add') }}
    </el-button>

    <div v-loading="loading" class="mobile-variables-body">
      <EmptyState
        v-if="items.length === 0"
        icon="i-carbon-value-variable"
        :description="t('variables.global.empty')"
        compact
      />

      <div v-for="item in items" :key="item.name" class="mobile-variable">
        <div class="mobile-variable-head">
          <span class="mobile-variable-name">{{ item.name }}</span>
          <span class="mobile-variable-flags">
            <el-tag v-if="item.isSecret" size="small" type="danger">
              {{ t('variables.secret') }}
            </el-tag>
            <el-tag v-if="item.webhookOverridable" size="small" type="warning">
              {{ t('variables.webhookOverridable') }}
            </el-tag>
          </span>
        </div>

        <div class="mobile-variable-body">
          <!-- 值永不回显：要么是遮罩串，要么是「—」（尚未设置值） -->
          <span class="mobile-variable-value">
            {{ item.hasValue ? (item.valueMasked ?? '—') : '—' }}
          </span>
          <MobileResourceMenu
            v-if="canWrite"
            :label="`${item.name} · ${t('common.actions')}`"
            :actions="variableActions(item)"
          />
        </div>

        <!--
          备注在桌面是独立的一列；手机上表格被裁掉时这列会整列看不见，
          所以这里必须补一行出来——否则「这个变量是干什么的」在手机上就丢了。
        -->
        <p v-if="item.description" class="mobile-variable-desc">{{ item.description }}</p>
      </div>
    </div>
  </div>

  <!-- 手机端危险确认：删除全局变量。 -->
  <MobileDangerConfirm
    v-if="mobile"
    v-model="removeVisible"
    mode="name"
    :host="t('permission.scope.global')"
    :action="t('common.delete')"
    :object-name="removeTarget?.name ?? ''"
    :submitting="removeBusy"
    @confirm="confirmRemove"
  />

  <el-dialog
    v-model="dialogVisible"
    :title="dialogTitle"
    width="min(32rem, 92vw)"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    :close-on-click-modal="!saving"
    :close-on-press-escape="!saving"
    :footer-class="mobile
      ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card'
      : ''"
  >
    <el-form label-position="top">
      <el-form-item :label="t('variables.name')">
        <el-input
          v-model="form.name"
          class="!w-full"
          :disabled="editingName !== null"
          placeholder="DATABASE_PASSWORD"
        />
        <p class="mt-1 text-xs text-content-faint">{{ t('variables.nameHint') }}</p>
      </el-form-item>

      <el-form-item :label="t('variables.value')">
        <el-input
          v-model="form.value"
          class="!w-full"
          type="password"
          show-password
          :placeholder="editingName === null ? '' : t('variables.valueKeepHint')"
        />
      </el-form-item>

      <el-form-item>
        <div class="space-y-2">
          <el-checkbox v-model="form.isSecret">{{ t('variables.secretHint') }}</el-checkbox>
          <!--
            密钥不可被 Webhook 覆盖：勾上密钥后这里自动取消并禁用。
            后端也确实会强制（数据库 CHECK），界面上的禁用只是让矛盾状态不可见。
          -->
          <el-checkbox v-model="form.webhookOverridable" :disabled="form.isSecret">
            {{ t('variables.webhookOverridableHint') }}
          </el-checkbox>
        </div>
      </el-form-item>

      <el-form-item :label="t('variables.description')">
        <el-input v-model="form.description" class="!w-full" maxlength="200" show-word-limit />
      </el-form-item>
    </el-form>

    <template #footer>
      <el-button size="small" @click="cancel">{{ t('common.cancel') }}</el-button>
      <el-button type="primary" size="small" :loading="saving" @click="submit">
        {{ t('common.save') }}
      </el-button>
    </template>
  </el-dialog>
</template>

<style scoped>
/*
  手机形态：一条变量一张小卡。
  ⚠️ 变量名用 `overflow-wrap: anywhere` 而不是省略：
  变量名是要照着填进 YAML 的，截断了就没法照抄。
*/
.mobile-variables,
.mobile-variables-body {
  display: grid;
  min-width: 0;
  gap: .5rem;
}
.mobile-variables-add {
  width: 100%;
  min-height: 44px;
}
.mobile-variable {
  display: grid;
  min-width: 0;
  gap: .25rem;
  padding: .5rem .75rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
}
.mobile-variable-head {
  display: flex;
  align-items: flex-start;
  justify-content: space-between;
  gap: .375rem;
  min-width: 0;
}
.mobile-variable-name {
  min-width: 0;
  overflow-wrap: anywhere;
  color: rgb(var(--text-strong));
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: .8125rem;
}
.mobile-variable-flags {
  display: flex;
  flex: none;
  flex-wrap: wrap;
  gap: .25rem;
}
.mobile-variable-body {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  min-width: 0;
}
.mobile-variable-value {
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-muted));
  font-family: ui-monospace, SFMono-Regular, Menlo, Consolas, monospace;
  font-size: .75rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}
.mobile-variable-desc {
  margin: 0;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  overflow-wrap: anywhere;
}
</style>
