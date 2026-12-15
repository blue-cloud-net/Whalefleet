<script setup lang="ts">
import { computed, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import {
  createComposeVariable,
  listComposeVariables,
  removeComposeVariable,
  updateComposeVariable
} from '@/api/variables'
import { ApiRequestError } from '@/api'
import { useAuthStore } from '@/stores/auth'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import EmphasisText from '@/components/common/EmphasisText.vue'
import MobileResourceMenu, { type MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import type { EnvVariableDto } from '@/types/api'

/**
 * Compose 项目变量卡片（0.15.0）。
 *
 * ## 三个清单一起展示，因为它们是同一个问题的三个侧面
 * 「这个项目部署时会拿到什么」= 项目自己的变量 + 从全局继承的变量 +
 * **引用了但没定义的变量**。拆成三张卡片会让用户以为它们是三件事。
 *
 * ## 继承来的变量在这里**只读**
 * 它们的家在「全局设置」。在项目页改一条全局变量，会同时改掉所有其它项目的
 * 部署结果——这种「改一处、炸一片」的操作不该藏在某个项目的详情页里。
 *
 * ## 未定义变量是部署前的最后一道提醒
 * 后端遇到 `${VAR}` 而变量不存在时**不会替换成空串**，而是直接报 `1908`——
 * 空串是最糟的结果（容器起来了，配置却是空的）。因此这里必须在点「部署」之前
 * 就把缺的变量名列出来。
 */
const props = defineProps<{
  /** 当前主机标识。 */
  hostId: string
  /** Compose 项目名。 */
  composeName: string
}>()

const emit = defineEmits<{ changed: [] }>()

const { t, te } = useI18n()
const auth = useAuthStore()

/** 项目自己的变量。 */
const project = ref<EnvVariableDto[]>([])

/** 从全局继承的变量。 */
const inherited = ref<EnvVariableDto[]>([])

/** YAML 引用了但没定义（且全局也没有）的变量名。 */
const undefinedNames = ref<string[]>([])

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

/** 是否可写（`compose.write` 是这个端点的门槛）。 */
const canWrite = computed(() => auth.hasPermission('compose.write'))

/**
 * 手机端的**全屏单栏编辑面板**。
 *
 * ⚠️ 变量编辑框在桌面上是 32rem 宽的对话框，直接搬到手机上会超出视口
 * （对话框宽度是写死的，不像 `width` 那样带 `min()` 兜底）。
 * 这里复用 `useMobileFormDialog`：手机上整屏单栏、内容自己滚、
 * 关闭时拦住「改了没保存」。
 */
const { mobile, dirty, style, close, beforeClose } = useMobileFormDialog(dialogVisible, saving)

/**
 * 变量行级动作（手机端进卡片右侧唯一的 `⋯`）。
 *
 * @param item 待操作的变量。
 * @returns 动作列表。
 */
function variableActions(item: EnvVariableDto): MobileResourceAction[] {
  return [
    { label: t('common.edit'), icon: 'i-carbon-edit', run: () => openEdit(item) },
    { label: t('common.delete'), icon: 'i-carbon-trash-can', danger: true, run: () => remove(item) }
  ]
}

/** 对话框标题。 */
const dialogTitle = computed(() =>
  editingName.value === null ? t('variables.project.add') : t('variables.project.edit')
)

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

/** 加载三个清单。 */
async function load(): Promise<void> {
  if (!props.hostId || !props.composeName) return

  loading.value = true

  try {
    const data = await listComposeVariables(props.hostId, props.composeName)
    project.value = data.project
    inherited.value = data.inherited
    undefinedNames.value = data.undefined
  } catch (error) {
    ElMessage.error(describeError(error))
  } finally {
    loading.value = false
  }
}

/** 打开新增对话框。 */
function openCreate(): void {
  editingName.value = null
  dirty.value = false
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
  dirty.value = false
  form.name = item.name
  // 值不回显：留空 = 不改值。
  form.value = ''
  form.isSecret = item.isSecret
  form.webhookOverridable = item.webhookOverridable
  form.description = item.description ?? ''
  dialogVisible.value = true
}

/** 提交表单。 */
async function submit(): Promise<void> {
  const name = form.name.trim()

  if (!/^[A-Za-z_][A-Za-z0-9_]*$/.test(name) || name.length > 64) {
    ElMessage.error(t('variables.error.nameInvalid'))

    return
  }

  saving.value = true

  try {
    const payload = {
      name,
      value: form.value === '' ? null : form.value,
      isSecret: form.isSecret,
      webhookOverridable: form.isSecret ? false : form.webhookOverridable,
      description: form.description.trim() === '' ? null : form.description.trim()
    }

    if (editingName.value === null) {
      await createComposeVariable(props.hostId, props.composeName, payload)
    } else {
      await updateComposeVariable(props.hostId, props.composeName, editingName.value, payload)
    }

    ElMessage.success(t('common.saved'))
    dialogVisible.value = false
    await load()
    emit('changed')
  } catch (error) {
    ElMessage.error(describeError(error))
  } finally {
    saving.value = false
  }
}

/**
 * 删除项目级变量。
 *
 * @param item 待删除的变量。
 */
async function remove(item: EnvVariableDto): Promise<void> {
  try {
    await ElMessageBox.confirm(
      t('variables.project.removeConfirm', { name: item.name }),
      t('common.confirmTitle'),
      { type: 'warning' }
    )
  } catch {
    return
  }

  try {
    await removeComposeVariable(props.hostId, props.composeName, item.name)
    ElMessage.success(t('common.deleted'))
    await load()
    emit('changed')
  } catch (error) {
    ElMessage.error(describeError(error))
  }
}

/**
 * 草稿标记：手机上关掉面板时用它拦住「改了没保存」。
 *
 * ⚠️ 只有**用户改过**表单才算草稿——刚打开就关掉不该被拦。
 */
watch(
  () => [form.name, form.value, form.isSecret, form.webhookOverridable, form.description],
  () => {
    if (dialogVisible.value) dirty.value = true
  }
)

watch(() => [props.hostId, props.composeName], load, { immediate: true })
</script>

<template>
  <!--
    桌面形态：标题 + 表格。
    ⚠️ 手机上**不留 `el-table`**：它有固定列宽，变量名 / 值都很长，
    在窄屏上必然横向溢出——手机分支改成「一条变量一张小卡」的单列堆叠。
  -->
  <SectionCard v-if="!mobile" :title="t('variables.project.title')" :description="t('variables.project.hint')">
    <template #actions>
      <el-button
        v-if="canWrite"
        type="primary"
        size="small"
        icon="i-carbon-add"
        @click="openCreate"
      >
        {{ t('variables.project.add') }}
      </el-button>
    </template>

    <div v-loading="loading" class="space-y-4">
      <!--
        未定义变量必须排在最上面：它是「现在部署会失败」的唯一预告，
        排在两张表下面会被折叠区之外的内容挤到看不见。
      -->
      <div
        v-if="undefinedNames.length > 0"
        class="rounded-lg px-3 py-2 text-xs bg-status-warn-soft/50 text-status-warn ring-1 ring-status-warn/25"
      >
        <EmphasisText :text="t('variables.project.undefined', { names: undefinedNames.join(', ') })" />
      </div>

      <div v-if="project.length === 0 && inherited.length === 0 && undefinedNames.length === 0">
        <EmptyState
          icon="i-carbon-value-variable"
          :description="t('variables.project.empty')"
          compact
        />
      </div>

      <template v-else>
        <div v-if="project.length > 0">
          <h3 class="mb-2 text-xs font-semibold text-content-strong">
            {{ t('variables.project.own') }}
          </h3>
          <el-table :data="project" size="small">
            <el-table-column prop="name" :label="t('variables.name')" min-width="150">
              <template #default="{ row }">
                <span class="font-mono text-xs">{{ row.name }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('variables.value')" min-width="110">
              <template #default="{ row }">
                <span v-if="row.hasValue" class="font-mono text-xs">{{ row.valueMasked }}</span>
                <span v-else class="text-content-faint">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('variables.flags')" min-width="140">
              <template #default="{ row }">
                <div class="flex flex-wrap items-center gap-1">
                  <el-tag v-if="row.isSecret" size="small" type="danger">
                    {{ t('variables.secret') }}
                  </el-tag>
                  <el-tag v-if="row.webhookOverridable" size="small" type="warning">
                    {{ t('variables.webhookOverridable') }}
                  </el-tag>
                </div>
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

        <div v-if="inherited.length > 0">
          <h3 class="mb-2 text-xs font-semibold text-content-strong">
            {{ t('variables.project.inherited') }}
          </h3>
          <el-table :data="inherited" size="small">
            <el-table-column prop="name" :label="t('variables.name')" min-width="150">
              <template #default="{ row }">
                <span class="font-mono text-xs">{{ row.name }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('variables.value')" min-width="110">
              <template #default="{ row }">
                <span v-if="row.hasValue" class="font-mono text-xs">{{ row.valueMasked }}</span>
                <span v-else class="text-content-faint">—</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('variables.flags')" min-width="140">
              <template #default="{ row }">
                <div class="flex flex-wrap items-center gap-1">
                  <el-tag v-if="row.isSecret" size="small" type="danger">
                    {{ t('variables.secret') }}
                  </el-tag>
                  <el-tag v-if="row.webhookOverridable" size="small" type="warning">
                    {{ t('variables.webhookOverridable') }}
                  </el-tag>
                </div>
              </template>
            </el-table-column>
          </el-table>
          <p class="mt-2 text-xs text-content-faint">{{ t('variables.project.inheritedHint') }}</p>
        </div>
      </template>
    </div>

  </SectionCard>

  <!-- 手机形态：单列堆叠（没有表格）。 -->
  <div v-else class="mobile-variables">
    <p class="text-xs text-content-muted">{{ t('variables.project.hint') }}</p>

    <el-button
      v-if="canWrite"
      type="primary"
      class="w-full"
      icon="i-carbon-add"
      @click="openCreate"
    >
      {{ t('variables.project.add') }}
    </el-button>

    <div v-loading="loading" class="mobile-variables-body">
      <!--
        未定义变量必须排在最上面：它是「现在部署会失败」的唯一预告，
        排在两张清单下面会被折叠区之外的内容挤到看不见。
      -->
      <div
        v-if="undefinedNames.length > 0"
        class="rounded-lg px-3 py-2 text-xs bg-status-warn-soft/50 text-status-warn ring-1 ring-status-warn/25"
      >
        <EmphasisText :text="t('variables.project.undefined', { names: undefinedNames.join(', ') })" />
      </div>

      <EmptyState
        v-if="project.length === 0 && inherited.length === 0 && undefinedNames.length === 0"
        icon="i-carbon-value-variable"
        :description="t('variables.project.empty')"
        compact
      />

      <template v-else>
        <section v-if="project.length > 0" class="mobile-variables-group">
          <h3 class="mobile-variables-group-title">{{ t('variables.project.own') }}</h3>
          <div v-for="item in project" :key="item.name" class="mobile-variable">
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
              <span class="mobile-variable-value">
                {{ item.hasValue ? (item.valueMasked ?? '—') : '—' }}
              </span>
              <MobileResourceMenu
                v-if="canWrite"
                :label="`${item.name} · ${t('common.actions')}`"
                :actions="variableActions(item)"
              />
            </div>
          </div>
        </section>

        <!--
          继承来的变量在手机上**没有 `⋯`**：它们的家在「全局设置」，
          在项目页改一条全局变量会同时改掉所有其它项目的部署结果。
        -->
        <section v-if="inherited.length > 0" class="mobile-variables-group">
          <h3 class="mobile-variables-group-title">{{ t('variables.project.inherited') }}</h3>
          <div v-for="item in inherited" :key="item.name" class="mobile-variable">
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
              <span class="mobile-variable-value">
                {{ item.hasValue ? (item.valueMasked ?? '—') : '—' }}
              </span>
            </div>
          </div>
          <p class="text-xs text-content-faint">{{ t('variables.project.inheritedHint') }}</p>
        </section>
      </template>
    </div>
  </div>

  <!--
    变量编辑面板。
    ⚠️ 手机上整屏单栏（`useMobileFormDialog`）：对话框宽度是写死的 32rem，
    直接搬到手机上会超出视口。
  -->
  <el-dialog
    v-model="dialogVisible"
    :title="dialogTitle"
    :fullscreen="mobile"
    :class="{ 'mobile-form-dialog': mobile }"
    :style="style"
    :before-close="beforeClose"
    width="32rem"
    append-to-body
  >
      <el-form label-position="top">
        <el-form-item :label="t('variables.name')">
          <el-input v-model="form.name" class="!w-full" :disabled="editingName !== null" />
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
        <el-button size="small" @click="close">{{ t('common.cancel') }}</el-button>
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
.mobile-variables-body,
.mobile-variables-group {
  display: grid;
  min-width: 0;
  gap: .5rem;
}
.mobile-variables-group-title {
  margin: 0;
  color: rgb(var(--text-strong));
  font-size: .75rem;
  font-weight: 600;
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
</style>
