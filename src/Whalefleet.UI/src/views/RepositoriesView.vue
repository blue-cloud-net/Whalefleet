<script setup lang="ts">
import { computed, h, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import RepositoryFormDialog from '@/components/business/RepositoryFormDialog.vue'
import { listRepositories, removeRepository, testRepository } from '@/api/repository'
import { ApiRequestError } from '@/api'
import { describeRepositoryTest } from '@/utils/repository-display'
import { formatDateTime } from '@/utils/datetime'
import { useAuthStore } from '@/stores/auth'
import { useMobileLayout } from '@/composables/useMobileLayout'
import type { RepositorySummary } from '@/types/api'

/**
 * 私有仓库配置页（0.4.0，**全局作用域**）。
 *
 * ## 为什么没有搜索框 / 分页 / 批量条
 * 仓库配置是「一个内网 Harbor、一个 GHSA 镜像仓库」这种量级的东西，
 * 通常个位数。给它配分页与批量删除，用户会以为这里应该有几十上百条。
 * 地址多了之后确实需要搜索，但那时再加——现在加只会让页面看起来空。
 *
 * ## 为什么把「账号」列拆成两个徽标
 * `hasCredentials` 回答的是「这条配置带不带账号」，但用户真正关心的是
 * 「推送时会用哪个账号」。匿名配置必须**显式写「匿名」**：空单元格会被读成
 * 「后端没返回」，而它的实际含义是「这条配置不会发送任何凭据」。
 */
const { t } = useI18n()
const auth = useAuthStore()

const repositories = ref<RepositorySummary[]>([])
const loading = ref(false)
const error = ref<string | null>(null)
/** 失败时的错误码：用来区分「没权限」与「其它失败」 */
const errorCode = ref<number | null>(null)
const formVisible = ref(false)
/** 正在测试的配置 id：让那一行的按钮转圈，而不是整页转圈 */
const testingIds = ref<Set<string>>(new Set())
/** 正在删除的配置 id */
const removingIds = ref<Set<string>>(new Set())

/** 能否改动（新增 / 删除 / 测试都要 `repository.write`：test 会拿凭据去连地址） */
const canWrite = computed(() => auth.hasPermission('repository.write'))

const isEmpty = computed(() => !loading.value && error.value === null && repositories.value.length === 0)

/* ==================================================================
 * 手机布局（0.20.0 移动端适配，任务 S15）
 * ================================================================== */

/** 手机布局判定：与 UnoCSS 的 `mobile:` 变体、`.mobile-form-dialog` 同一个媒体查询 */
const isMobile = useMobileLayout()

/** 手机端的搜索关键字（**服务端**过滤，见 `listRepositories({ search })`） */
const search = ref('')

/** 有搜索词 ⇒ 空清单要显示成「没有匹配的结果」而不是「一条都没有」 */
const hasSearch = computed(() => search.value.trim().length > 0)

/**
 * 手机端的反馈态。
 *
 * | 情况 | 状态 |
 * |------|------|
 * | 加载中 | `loading`（只出骨架） |
 * | 没权限（1500 / 1501） | `forbidden`（说清缺什么权限） |
 * | 其它失败 | `error`（显示服务端给的原因） |
 * | 有搜索但没结果 | `no-match`（与「一条都没登记」区分开） |
 * | 什么都没有 | `empty`（给「新增配置」的出口） |
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    return errorCode.value === 1500 || errorCode.value === 1501 ? 'forbidden' : 'error'
  }
  if (repositories.value.length === 0) return hasSearch.value ? 'no-match' : 'empty'
  return null
})

/** 反馈态的下一步：空清单给「新增配置」，筛选无结果给「清除筛选」。 */
const mobileStateAction = computed<MobileStateAction | undefined>(() => {
  if (mobileState.value === 'empty' && canWrite.value) {
    return { label: t('repository.action.add'), icon: 'i-carbon-add', run: openCreate }
  }
  if (mobileState.value === 'no-match') {
    return { label: t('mobile.common.clearFilters'), icon: 'i-carbon-filter-remove', run: clearMobileSearch }
  }
  return undefined
})

/** 页头 `⋯` 里的页面级动作：新增配置 / 刷新。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  ...(canWrite.value
    ? [{ label: t('repository.action.add'), icon: 'i-carbon-add', run: openCreate }]
    : []),
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: () => void load() }
])

/**
 * 手机端删除确认（`MobileDangerConfirm` 的「输入资源名」档）。
 *
 * 仓库配置是**全局**资源，没有主机维度，所以「确认范围」写的是全局作用域。
 */
const removeConfirmVisible = ref(false)
const removeTarget = ref<RepositorySummary | null>(null)

function openCreate(): void {
  formVisible.value = true
}

function clearMobileSearch(): void {
  search.value = ''
  void load()
}

/** 搜索在**服务端**做：仓库少，但地址一多，前端过滤只能筛到当前页。 */
function applyMobileSearch(keyword: string): void {
  search.value = keyword.trim()
  void load()
}

async function load(): Promise<void> {
  loading.value = true
  try {
    const keyword = search.value.trim()
    repositories.value = await listRepositories(keyword ? { search: keyword } : {})
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof ApiRequestError ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
  } finally {
    loading.value = false
  }
}

function markBusy(target: typeof testingIds, id: string, busy: boolean): void {
  const next = new Set(target.value)
  if (busy) next.add(id)
  else next.delete(id)
  target.value = next
}

/* ==================================================================
 * 连通性测试
 * ================================================================== */

/**
 * 测试结论的三个阶段。
 *
 * - `testing`：正在连（手机端要能看出「转圈了」）；
 * - `ok` / `warn` / `error`：三种结局**色调必须不同**，否则用户会把
 *   「连通但没带凭据」也当成成功。
 */
type TestPhase = 'testing' | 'ok' | 'warn' | 'error'

/** 每条配置最近一次测试的结论：手机端在卡片上直接显示，不靠一闪而过的 toast */
const testStates = ref<Record<string, { phase: TestPhase; text: string }>>({})

function setTestState(id: string, phase: TestPhase, text: string): void {
  testStates.value = { ...testStates.value, [id]: { phase, text } }
}

/**
 * 取某条配置最近一次测试的结论。
 *
 * ⚠️ 为什么不给 `undefined`：模板里写 `testStates[row.id].phase` 时，
 * 索引结果在类型上是「可能没有的」（`noUncheckedIndexedAccess`），
 * 模板直接取属性就会被类型检查判错。
 * 这里统一收口成一个函数，缺省给一个空结论 ⇒ 模板里永远是具体值。
 */
function testStateOf(id: string): { phase: TestPhase; text: string } {
  return testStates.value[id] ?? { phase: 'idle' as TestPhase, text: '' }
}

/** 结论 → 药丸色调。 */
function testTone(phase: TestPhase): 'ok' | 'warn' | 'down' | 'idle' {
  if (phase === 'ok') return 'ok'
  if (phase === 'warn') return 'warn'
  if (phase === 'error') return 'down'
  return 'idle'
}

/**
 * 测试已保存的配置。
 *
 * 结论用 `ElMessage` 而不是行内展开：一条配置的测试结果是**瞬时**的，
 * 而表格行里塞一段会随刷新消失的说明，比弹一条消息更容易被忽略。
 * 三种结论的色调必须不同（成功 / 匿名 / 不可达），否则用户会把
 * 「连通但没带凭据」也当成成功。
 *
 * ⚠️ 手机端额外把结论**留在卡片上**：toast 一闪就没了，
 * 用户回头想确认「刚才那条到底通没通」时无处可查。
 */
async function onTest(registry: RepositorySummary): Promise<void> {
  markBusy(testingIds, registry.id, true)
  setTestState(registry.id, 'testing', t('repository.form.testing'))
  try {
    const result = await testRepository({ id: registry.id })
    const verdict = describeRepositoryTest(result)

    setTestState(
      registry.id,
      verdict.tone === 'ok' ? 'ok' : verdict.tone === 'warn' ? 'warn' : 'error',
      result.message || t(verdict.messageKey)
    )

    ElMessage({
      type: verdict.tone === 'ok' ? 'success' : verdict.tone === 'warn' ? 'warning' : 'error',
      message: `${registry.name}：${result.message || t(verdict.messageKey)}`,
      showClose: true
    })
  } catch (e) {
    // 1804 / 1805 走异常路径（后端把「不连通」当失败响应），文案原样展示
    const message = e instanceof Error ? e.message : String(e)
    setTestState(registry.id, 'error', message)
    ElMessage({ type: 'error', message, showClose: true })
  } finally {
    markBusy(testingIds, registry.id, false)
  }
}

/**
 * 删除配置。
 *
 * 确认框里要说明**影响面**：删掉后引用该地址的镜像将无法推送凭据
 * （推送会退化成匿名，公开仓库仍能成，私有仓库则 1804/1807）。
 * 只说「删除后不可恢复」，用户不知道自己在拆什么。
 */
async function onRemove(registry: RepositorySummary): Promise<void> {
  if (isMobile.value) {
    // 手机端用「输入资源名」确认：纯图标按钮 + 系统弹窗在手机上不可靠
    removeTarget.value = registry
    removeConfirmVisible.value = true
    return
  }

  try {
    await ElMessageBox.confirm(
      h('div', { class: 'flex flex-col gap-1' }, [
        h('span', t('repository.confirm.remove.message', { name: registry.name })),
        h('span', { class: 'text-status-warn text-xs' }, t('repository.confirm.remove.impact'))
      ]),
      t('repository.confirm.remove.title'),
      {
        confirmButtonText: t('common.delete'),
        cancelButtonText: t('common.cancel'),
        type: 'warning'
      }
    )
  } catch {
    // 用户取消：不是错误
    return
  }

  await doRemove(registry)
}

/** 手机端确认之后走这里。 */
async function confirmRemove(): Promise<void> {
  const target = removeTarget.value
  if (!target) return
  removeConfirmVisible.value = false
  await doRemove(target)
}

/** 真正删除。 */
async function doRemove(registry: RepositorySummary): Promise<void> {
  markBusy(removingIds, registry.id, true)
  try {
    await removeRepository(registry.id)
    ElMessage({ type: 'success', message: t('repository.removed', { name: registry.name }) })
    await load()
  } finally {
    markBusy(removingIds, registry.id, false)
  }
}

/**
 * 手机端行级动作（进卡片右侧**唯一**的 `⋯`）。
 *
 * ⚠️ 「测试连接」必须是**有文字**的入口：手机上纯图标按钮读不出来，
 * 而它恰恰是这个页面唯一带副作用的动作（会拿凭据去连地址）。
 */
function mobileRowActions(registry: RepositorySummary): MobileResourceAction[] {
  return [
    {
      label: t('repository.action.test'),
      icon: 'i-carbon-data-check',
      disabled: !canWrite.value || testingIds.value.has(registry.id),
      run: () => onTest(registry)
    },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      disabled: !canWrite.value || removingIds.value.has(registry.id),
      run: () => onRemove(registry)
    }
  ]
}

async function onCreated(): Promise<void> {
  formVisible.value = false
  await load()
}

onMounted(load)
</script>

<template>
  <div>
    <PageHeader
      v-if="!isMobile"
      icon="i-carbon-container-registry"
      :title="t('nav.repositories')"
      :subtitle="t('page.repositories.subtitle')"
      narrow
    >
      <template #actions>
        <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
        <el-button v-if="canWrite" type="primary" @click="formVisible = true">
          {{ t('repository.action.add') }}
        </el-button>
      </template>
    </PageHeader>

    <!--
      手机端：**只挂载这一份**。
      ⚠️ 桌面端的 `<el-table>` 在下面（`v-else`），手机视口下**不会**被渲染——
      表格在手机上要横向滚动才能看到操作列，而行内动作是纯图标按钮（不可发现）。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('nav.repositories')"
      :total-label="t('repository.total', { total: repositories.length })"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
      :state-action="mobileStateAction"
      :empty="mobileState === 'empty' ? t('repository.empty.title') : undefined"
      :search="search"
      :search-placeholder="t('common.search')"
      @apply="applyMobileSearch"
      @retry="load"
    >
      <MobileResourceCard
        v-for="row in repositories"
        :key="row.id"
        :title="row.name"
        :actions="mobileRowActions(row)"
        passive
      >
        <!--
          「匿名」徽标必须在卡片上就看得见：匿名配置推送时不发送任何凭据，
          用户先推失败、再回头看配置才知道差别在哪。
        -->
        <template #badge>
          <StatusBadge v-if="!row.hasCredentials" tone="idle">
            {{ t('repository.badge.anonymous') }}
          </StatusBadge>
        </template>

        <span class="repo-field">
          <span class="repo-key">{{ t('repository.col.address') }}</span>
          <span class="repo-value font-mono">{{ row.serverAddress }}</span>
        </span>
        <span class="repo-field">
          <span class="repo-key">{{ t('repository.col.account') }}</span>
          <span class="repo-value">{{ row.hasCredentials ? row.username : t('repository.badge.anonymous') }}</span>
        </span>
        <span class="repo-field">
          <span class="repo-key">{{ t('repository.col.created') }}</span>
          <span class="repo-value">{{ formatDateTime(row.createdAt) }}</span>
        </span>

        <!--
          连通性测试的结论**留在卡片上**：
          toast 一闪就没，用户回头想确认「刚才那条到底通没通」时无处可查。
          三种结局用不同色调（ok / warn / down），不然「连通但没带凭据」
          会被读成成功。
        -->
        <span v-if="testStates[row.id]" class="repo-field">
          <StatusBadge :tone="testTone(testStateOf(row.id).phase)">
            {{ testStateOf(row.id).text }}
          </StatusBadge>
        </span>
      </MobileResourceCard>
    </MobileResourceList>

    <SectionCard v-else density="flush">
      <template #actions>
        <span class="text-xs text-content-muted">{{ loading && repositories.length === 0 ? t('common.loading') : t('repository.total', { total: repositories.length }) }}</span>
      </template>

      <div v-if="error" class="p-6 flex flex-col items-center gap-3">
        <p class="text-sm text-content-muted">{{ error }}</p>
        <el-button @click="load">{{ t('common.retry') }}</el-button>
      </div>

      <template v-else>
        <el-table v-loading="loading" :data="repositories" :row-key="(row: RepositorySummary) => row.id" empty-text="">
          <el-table-column :label="t('repository.col.name')" min-width="180">
            <template #default="{ row }">
              <div class="min-w-0">
                <div class="app-truncate font-medium text-content-strong">{{ row.name }}</div>
                <div v-if="row.description" class="app-truncate text-xs text-content-faint">
                  {{ row.description }}
                </div>
              </div>
            </template>
          </el-table-column>

          <el-table-column :label="t('repository.col.address')" min-width="200">
            <template #default="{ row }">
              <span class="font-mono text-xs text-content-body">{{ row.serverAddress }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('repository.col.account')" min-width="160">
            <template #default="{ row }">
              <!-- 匿名必须显式写出来：空单元格会被读成「后端没返回」， -->
              <!-- 而实际含义是「推送时不发送任何凭据」，两者处置完全不同 -->
              <span v-if="row.hasCredentials" class="text-xs text-content-body">
                {{ row.username }}
              </span>
              <span v-else class="text-xs text-content-faint">{{ t('repository.badge.anonymous') }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('repository.col.created')" width="170">
            <template #default="{ row }">
              <span class="text-xs text-content-muted">{{ formatDateTime(row.createdAt) }}</span>
            </template>
          </el-table-column>

          <el-table-column :label="t('container.col.actions')" :width="canWrite ? 120 : 44">
            <template #default="{ row }">
              <!--
                ⚠️ 与容器列表**同一套外观**（`appearance="outlined"`）：
                方形描边按钮（28px 见方）。
                列宽 120px：两个 28px 按钮 + 一个 4px 间隙 = 60px，
                再加 EP `.cell` 的左右各 12px 内边距 → 120px 刚好。
              -->
              <div class="flex items-center gap-1">
                <IconActionButton
                  v-if="canWrite"
                  icon="i-carbon-data-check"
                  :label="t('repository.action.test')"
                  :loading="testingIds.has(row.id)"
                  appearance="outlined"
                  @click="onTest(row)"
                />
                <IconActionButton
                  v-if="canWrite"
                  icon="i-carbon-trash-can"
                  :label="t('common.delete')"
                  tone="danger"
                  :loading="removingIds.has(row.id)"
                  appearance="outlined"
                  @click="onRemove(row)"
                />
              </div>
            </template>
          </el-table-column>
        </el-table>

        <EmptyState
          v-if="isEmpty"
          icon="i-carbon-container-registry"
          :description="t('repository.empty.title')"
        >
          <template #default>
            <el-button v-if="canWrite" type="primary" @click="formVisible = true">
              {{ t('repository.action.add') }}
            </el-button>
          </template>
        </EmptyState>
      </template>
    </SectionCard>

    <p class="mt-3 text-xs text-content-faint">{{ t('repository.footnote') }}</p>

    <RepositoryFormDialog v-model="formVisible" @created="onCreated" />

    <!--
      手机端的删除确认（桌面端仍用系统确认框）。
      ⚠️ 确认范围写的是**全局作用域**：仓库配置不属于任何一台主机。
    -->
    <MobileDangerConfirm
      v-if="isMobile"
      v-model="removeConfirmVisible"
      mode="name"
      :host="t('permission.scope.global')"
      :action="t('common.delete')"
      :object-name="removeTarget?.name ?? ''"
      :submitting="removeTarget ? removingIds.has(removeTarget.id) : false"
      @confirm="confirmRemove"
    >
      <p class="text-xs text-status-warn">{{ t('repository.confirm.remove.impact') }}</p>
    </MobileDangerConfirm>
  </div>
</template>

<style scoped>
/*
  摘要项由调用方经插槽传入 ⇒ 带着**本组件**的作用域标记，
  `MobileResourceCard` 的 scoped 样式够不着，只能在这里约束。
*/
.repo-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.repo-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.repo-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
