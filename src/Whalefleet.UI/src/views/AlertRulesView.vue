<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ElMessage, ElMessageBox } from 'element-plus'
import PageHeader from '@/components/common/PageHeader.vue'
import SectionCard from '@/components/common/SectionCard.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileResourceList from '@/components/common/MobileResourceList.vue'
import MobileResourceCard from '@/components/common/MobileResourceCard.vue'
import MobileDangerConfirm from '@/components/common/MobileDangerConfirm.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import StatusBadge from '@/components/common/StatusBadge.vue'
import type { MobileResourceAction } from '@/components/common/MobileResourceMenu.vue'
import type { MobileStateAction, MobileStateKind } from '@/components/common/MobileStateBlock.vue'
import {
  createAlertRule,
  createNotificationChannel,
  listAlertRules,
  listNotificationChannels,
  removeAlertRule,
  removeNotificationChannel,
  setAlertRuleEnabled,
  testNotificationChannel,
  updateAlertRule,
  updateNotificationChannel
} from '@/api/alert'
import { ApiRequestError } from '@/api'
import { useAuthStore } from '@/stores/auth'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useMobileFormDialog } from '@/composables/useMobileFormDialog'
import type {
  AlertKind,
  AlertRule,
  AlertSeverity,
  NotificationChannel,
  NotificationChannelKind,
  SaveAlertRuleRequest,
  SaveNotificationChannelRequest
} from '@/types/api'

const { t } = useI18n()
const auth = useAuthStore()

const activeTab = ref<'rules' | 'channels'>('rules')
const rules = ref<AlertRule[]>([])
const channels = ref<NotificationChannel[]>([])
const loading = ref(false)
/** 失败信息与错误码：手机上要区分「没权限」与「其它失败」 */
const error = ref<string | null>(null)
const errorCode = ref<number | null>(null)
const canWrite = computed(() => auth.hasPermission('alert.write'))

const alertKinds: AlertKind[] = [
  'host-offline',
  'container-cpu',
  'container-memory',
  'container-network',
  'login-failure-surge'
]

const severities: AlertSeverity[] = ['info', 'warning', 'critical']
const channelKinds: NotificationChannelKind[] = ['webhook', 'email']

/**
 * 词条的**显式映射**（不在模板里拼 key）。
 *
 * ⚠️ `t(`alert.kind.${kind}`)` 这种写法一旦 key 拼错，vue-i18n **只告警不报错**，
 * 界面上直接显示原始 key 路径（AGENTS.md 前端约定）。
 */
const KIND_LABEL_KEY: Record<AlertKind, string> = {
  'host-offline': 'alert.kind.host-offline',
  'container-cpu': 'alert.kind.container-cpu',
  'container-memory': 'alert.kind.container-memory',
  'container-network': 'alert.kind.container-network',
  'login-failure-surge': 'alert.kind.login-failure-surge'
}

const SEVERITY_LABEL_KEY: Record<AlertSeverity, string> = {
  info: 'alert.severity.info',
  warning: 'alert.severity.warning',
  critical: 'alert.severity.critical'
}

const CHANNEL_KIND_LABEL_KEY: Record<NotificationChannelKind, string> = {
  webhook: 'alert.channelKind.webhook',
  email: 'alert.channelKind.email'
}

const ruleDialog = ref(false)
const editingRuleId = ref<string | null>(null)
const ruleForm = reactive({
  kind: 'container-cpu' as AlertKind,
  host: '',
  enabled: false,
  infoThreshold: 70 as number | null,
  warningThreshold: 85 as number | null,
  criticalThreshold: 95 as number | null,
  severity: 'warning' as AlertSeverity,
  consecutiveSamples: 3,
  windowSeconds: null as number | null,
  cooldownSeconds: 300,
  channelIds: [] as string[]
})

const channelDialog = ref(false)
const editingChannelId = ref<string | null>(null)
const channelForm = reactive({
  name: '',
  kind: 'webhook' as NotificationChannelKind,
  enabled: true,
  webhookUrl: '',
  webhookBearerToken: '',
  emailRecipients: [] as string[]
})

const emailText = ref('')

const isThresholdKind = computed(() => ruleForm.kind !== 'host-offline')

/* ==================================================================
 * 手机布局（0.20.0 移动端适配，任务 S15）
 * ================================================================== */

/** 手机布局判定：与 UnoCSS 的 `mobile:` 变体、`.mobile-form-dialog` 同一个媒体查询 */
const isMobile = useMobileLayout()

/** 规则表单的保存中：手机上要能点出「正在保存」 */
const ruleSaving = ref(false)
/** 渠道表单的保存中 */
const channelSaving = ref(false)

/**
 * 两个表单各自的全屏壳。
 *
 * ⚠️ `useMobileFormDialog` 每次调用都会注册一条路由离开守卫，
 * 两个对话框各调一次互不影响（守卫是并存的，不是覆盖关系）。
 */
const {
  dirty: ruleDirty,
  style: ruleStyle,
  close: ruleClose,
  beforeClose: ruleBeforeClose
} = useMobileFormDialog(ruleDialog, ruleSaving)
const {
  dirty: channelDirty,
  style: channelStyle,
  close: channelClose,
  beforeClose: channelBeforeClose
} = useMobileFormDialog(channelDialog, channelSaving)

/** 表单被改过 ⇒ 关闭时提示「放弃修改」 */
function markRuleDirty(): void {
  ruleDirty.value = true
}

function markChannelDirty(): void {
  channelDirty.value = true
}

/**
 * 手机端的列表级反馈态。
 *
 * ⚠️ **空态不在这里**：规则与渠道是**两个**列表，空的是当前标签页那一个。
 * 若把「空」交给列表级，切换标签页的按钮会被空态一起吃掉——
 * 用户在「规则为空」时反而没法切到「通知渠道」。
 */
const mobileState = computed<MobileStateKind | null>(() => {
  if (loading.value) return 'loading'
  if (error.value !== null) {
    return errorCode.value === 1500 || errorCode.value === 1501 ? 'forbidden' : 'error'
  }
  return null
})

/** 页头 `⋯` 里的页面级动作：新增（随当前标签页变）/ 刷新。 */
const mobilePageActions = computed<MobileResourceAction[]>(() => [
  ...(canWrite.value
    ? [
        activeTab.value === 'rules'
          ? { label: t('alert.rule.add'), icon: 'i-carbon-add', run: openCreateRule }
          : { label: t('alert.channel.add'), icon: 'i-carbon-add', run: openCreateChannel }
      ]
    : []),
  { label: t('common.refresh'), icon: 'i-carbon-renew', run: () => void load() }
])

/** 当前标签页的命中数（服务端返回的条数，不是本页渲染了几条）。 */
const mobileTotalLabel = computed(() =>
  activeTab.value === 'rules'
    ? t('common.totalItems', { total: rules.value.length })
    : t('common.totalItems', { total: channels.value.length })
)

/** 当前标签页是不是空的。 */
const mobileTabEmpty = computed(() =>
  activeTab.value === 'rules' ? rules.value.length === 0 : channels.value.length === 0
)

/** 空态的下一步：给「新增规则 / 新增渠道」的出口。 */
const mobileEmptyAction = computed<MobileStateAction | undefined>(() => {
  if (!canWrite.value) return undefined
  if (activeTab.value === 'rules') {
    return { label: t('alert.rule.add'), icon: 'i-carbon-add', run: openCreateRule }
  }
  return { label: t('alert.channel.add'), icon: 'i-carbon-add', run: openCreateChannel }
})

/**
 * 手机端删除确认（`MobileDangerConfirm` 的「输入资源名」档）。
 *
 * ⚠️ 规则没有名字，只有「种类 + 作用范围」，所以让用户输入**种类**：
 * 「主机离线」这种词比地址好认，而地址在规则集合里通常只有一两个。
 */
const ruleRemoveVisible = ref(false)
const ruleRemoveTarget = ref<AlertRule | null>(null)
/** 渠道删除确认 */
const channelRemoveVisible = ref(false)
const channelRemoveTarget = ref<NotificationChannel | null>(null)

/** 渠道测试的结论：留在卡片上，不靠一闪而过的 toast */
const channelTestStates = ref<Record<string, { ok: boolean; text: string }>>({})

/**
 * 取某个渠道最近一次测试的结论。
 *
 * ⚠️ 索引结果在类型上「可能没有的」，模板直接取属性会被类型检查判错，
 * 这里统一收口成一个函数，缺省给一个空结论。
 */
function channelTestStateOf(id: string): { ok: boolean; text: string } {
  return channelTestStates.value[id] ?? { ok: false, text: '' }
}

/** 规则绑定的通知渠道**名字**（卡片上要看得见「推给谁」，不是一个数字）。 */
function channelNamesOf(rule: AlertRule): string {
  const names = rule.channelIds
    .map((id) => channels.value.find((channel) => channel.id === id)?.name)
    .filter((name): name is string => !!name)
  // ⚠️ 没绑渠道时写「—」而不是把字段名再抄一遍：
  // 「通知渠道 通知渠道」读起来像内容重复，而「通知渠道 —」才说得清
  // 「这一栏是空的」。「—」是本项目表示「没有值」的既有约定
  // （见 `layouts/HostStatusCard.vue`）。
  return names.length > 0 ? names.join('、') : '—'
}

/** 规则行级动作（进卡片右侧**唯一**的 `⋯`）。 */
function mobileRuleActions(rule: AlertRule): MobileResourceAction[] {
  return [
    {
      label: rule.enabled ? t('common.disabled') : t('common.enabled'),
      icon: 'i-carbon-power',
      disabled: !canWrite.value,
      run: () => toggleRule(rule, !rule.enabled)
    },
    {
      label: t('common.edit'),
      icon: 'i-carbon-edit',
      disabled: !canWrite.value,
      run: () => openEditRule(rule)
    },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      disabled: !canWrite.value,
      run: () => openRemoveRule(rule)
    }
  ]
}

/** 渠道行级动作。 */
function mobileChannelActions(channel: NotificationChannel): MobileResourceAction[] {
  return [
    {
      label: t('alert.channel.test'),
      icon: 'i-carbon-send-alt',
      disabled: !canWrite.value,
      run: () => testChannel(channel)
    },
    {
      label: t('common.edit'),
      icon: 'i-carbon-edit',
      disabled: !canWrite.value,
      run: () => openEditChannel(channel)
    },
    {
      label: t('common.delete'),
      icon: 'i-carbon-trash-can',
      danger: true,
      disabled: !canWrite.value,
      run: () => openRemoveChannel(channel)
    }
  ]
}

function openRemoveRule(rule: AlertRule): void {
  ruleRemoveTarget.value = rule
  ruleRemoveVisible.value = true
}

function openRemoveChannel(channel: NotificationChannel): void {
  channelRemoveTarget.value = channel
  channelRemoveVisible.value = true
}

async function load(): Promise<void> {
  loading.value = true
  try {
    const [loadedRules, loadedChannels] = await Promise.all([
      listAlertRules(),
      listNotificationChannels()
    ])
    rules.value = loadedRules
    channels.value = loadedChannels
    error.value = null
    errorCode.value = null
  } catch (e) {
    error.value = e instanceof Error ? e.message : String(e)
    errorCode.value = e instanceof ApiRequestError ? e.code : null
    // 手机上由反馈态承载错误文案，再弹一次 toast 是重复打扰
    if (!isMobile.value) ElMessage.error(error.value)
  } finally {
    loading.value = false
  }
}

function openCreateRule(): void {
  editingRuleId.value = null
  Object.assign(ruleForm, {
    kind: 'container-cpu',
    host: '',
    enabled: false,
    infoThreshold: 70,
    warningThreshold: 85,
    criticalThreshold: 95,
    severity: 'warning',
    consecutiveSamples: 3,
    windowSeconds: null,
    cooldownSeconds: 300,
    channelIds: []
  })
  ruleDialog.value = true
}

function openEditRule(rule: AlertRule): void {
  editingRuleId.value = rule.id
  Object.assign(ruleForm, {
    kind: rule.kind,
    host: rule.hostName ?? '',
    enabled: rule.enabled,
    infoThreshold: rule.infoThreshold,
    warningThreshold: rule.warningThreshold,
    criticalThreshold: rule.criticalThreshold,
    severity: rule.severity,
    consecutiveSamples: rule.consecutiveSamples,
    windowSeconds: rule.windowSeconds,
    cooldownSeconds: rule.cooldownSeconds,
    channelIds: [...rule.channelIds]
  })
  ruleDialog.value = true
}

async function saveRule(): Promise<void> {
  ruleSaving.value = true
  try {
    const payload: SaveAlertRuleRequest = {
      id: editingRuleId.value ?? undefined,
      host: ruleForm.host.trim() || null,
      kind: ruleForm.kind,
      enabled: ruleForm.enabled,
      infoThreshold: isThresholdKind.value ? ruleForm.infoThreshold : null,
      warningThreshold: isThresholdKind.value ? ruleForm.warningThreshold : null,
      criticalThreshold: isThresholdKind.value ? ruleForm.criticalThreshold : null,
      severity: ruleForm.severity,
      consecutiveSamples: ruleForm.consecutiveSamples,
      windowSeconds: ruleForm.kind === 'login-failure-surge' ? ruleForm.windowSeconds : null,
      cooldownSeconds: ruleForm.cooldownSeconds,
      channelIds: [...ruleForm.channelIds]
    }

    if (editingRuleId.value) {
      await updateAlertRule(payload)
    } else {
      await createAlertRule(payload)
    }

    ruleDialog.value = false
    ElMessage.success(t('common.saved'))
    await load()
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    ruleSaving.value = false
  }
}

async function toggleRule(rule: AlertRule, enabled: boolean): Promise<void> {
  try {
    await setAlertRuleEnabled(rule.id, enabled)
    rule.enabled = enabled
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
    await load()
  }
}

async function removeRule(rule: AlertRule): Promise<void> {
  try {
    await ElMessageBox.confirm(t('alert.confirm.remove'), t('common.delete'), { type: 'warning' })
  } catch {
    return
  }
  await removeAlertRule(rule.id)
  await load()
}

/** 手机端确认之后走这里。 */
async function confirmRemoveRule(): Promise<void> {
  const target = ruleRemoveTarget.value
  if (!target) return
  ruleRemoveVisible.value = false
  await removeAlertRule(target.id)
  await load()
}

function openCreateChannel(): void {
  editingChannelId.value = null
  Object.assign(channelForm, {
    name: '',
    kind: 'webhook',
    enabled: true,
    webhookUrl: '',
    webhookBearerToken: '',
    emailRecipients: []
  })
  emailText.value = ''
  channelDialog.value = true
}

function openEditChannel(channel: NotificationChannel): void {
  editingChannelId.value = channel.id
  Object.assign(channelForm, {
    name: channel.name,
    kind: channel.kind,
    enabled: channel.enabled,
    webhookUrl: channel.webhookUrl ?? '',
    webhookBearerToken: '',
    emailRecipients: channel.emailRecipients ?? []
  })
  emailText.value = (channel.emailRecipients ?? []).join(', ')
  channelDialog.value = true
}

async function saveChannel(): Promise<void> {
  channelSaving.value = true
  try {
    const payload: SaveNotificationChannelRequest = {
      id: editingChannelId.value ?? undefined,
      name: channelForm.name,
      kind: channelForm.kind,
      enabled: channelForm.enabled,
      webhookUrl: channelForm.kind === 'webhook' ? channelForm.webhookUrl.trim() : null,
      webhookBearerToken:
        channelForm.kind === 'webhook' && channelForm.webhookBearerToken.trim().length > 0
          ? channelForm.webhookBearerToken.trim()
          : null,
      emailRecipients:
        channelForm.kind === 'email'
          ? emailText.value
              .split(',')
              .map((value) => value.trim())
              .filter((value) => value.length > 0)
          : null
    }

    if (editingChannelId.value) {
      await updateNotificationChannel(payload)
    } else {
      await createNotificationChannel(payload)
    }

    channelDialog.value = false
    ElMessage.success(t('common.saved'))
    await load()
  } catch (e) {
    ElMessage.error(e instanceof Error ? e.message : String(e))
  } finally {
    channelSaving.value = false
  }
}

async function testChannel(channel: NotificationChannel): Promise<void> {
  try {
    await testNotificationChannel(channel.id)
    channelTestStates.value = {
      ...channelTestStates.value,
      [channel.id]: { ok: true, text: t('alert.channel.testOk') }
    }
    ElMessage.success(t('alert.channel.testOk'))
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e)
    channelTestStates.value = {
      ...channelTestStates.value,
      [channel.id]: { ok: false, text: message }
    }
    ElMessage.error(message)
  }
}

async function removeChannel(channel: NotificationChannel): Promise<void> {
  try {
    await ElMessageBox.confirm(t('alert.channel.confirmRemove'), t('common.delete'), {
      type: 'warning'
    })
  } catch {
    return
  }
  await removeNotificationChannel(channel.id)
  await load()
}

/** 手机端确认之后走这里。 */
async function confirmRemoveChannel(): Promise<void> {
  const target = channelRemoveTarget.value
  if (!target) return
  channelRemoveVisible.value = false
  await removeNotificationChannel(target.id)
  await load()
}

onMounted(load)
</script>

<template>
  <div>
    <PageHeader
      v-if="!isMobile"
      icon="i-carbon-warning-alt"
      :title="t('nav.alerts')"
      :subtitle="t('page.alerts.subtitle')"
    >
      <template #actions>
        <el-button :loading="loading" @click="load">{{ t('common.refresh') }}</el-button>
      </template>
    </PageHeader>

    <!--
      手机端：**只挂载这一份**。
      ⚠️ 桌面端的 `<el-table>` 在下面（`v-else`），手机视口下不会被渲染——
      规则表有 6 列，操作列要横向滚动才看得到，而行内动作是纯图标按钮。
    -->
    <MobileResourceList
      v-if="isMobile"
      :title="t('nav.alerts')"
      :total-label="mobileTotalLabel"
      :actions="mobilePageActions"
      :loading="loading"
      :error="error"
      :state="mobileState ?? undefined"
    >
      <!--
        规则 / 渠道切换：手机上不用 `el-tabs`（标签条本身能横向滚动，
        而下面还要放卡片），改成两个**有文字**的分段按钮。
        ⚠️ 它必须在**列表内容**里、而不是空态里——
        空态会替换掉整个内容区，切换按钮会被一起吃掉，
        用户在「规则为空」时就再也切不到「通知渠道」了。
      -->
      <div class="alert-mobile-tabs" role="tablist">
        <button
          type="button"
          role="tab"
          class="alert-mobile-tab"
          :class="{ 'is-active': activeTab === 'rules' }"
          :aria-selected="activeTab === 'rules'"
          @click="activeTab = 'rules'"
        >
          {{ t('alert.tab.rules') }}
        </button>
        <button
          type="button"
          role="tab"
          class="alert-mobile-tab"
          :class="{ 'is-active': activeTab === 'channels' }"
          :aria-selected="activeTab === 'channels'"
          @click="activeTab = 'channels'"
        >
          {{ t('alert.tab.channels') }}
        </button>
      </div>

      <!-- 当前标签页为空：就地给空态（保住上面的切换按钮） -->
      <MobileStateBlock
        v-if="mobileTabEmpty"
        kind="empty"
        :title="activeTab === 'rules' ? t('alert.rule.empty') : t('alert.channel.empty')"
        :action="mobileEmptyAction"
      />

      <!-- 告警规则卡片 -->
      <template v-else-if="activeTab === 'rules'">
        <MobileResourceCard
          v-for="row in rules"
          :key="row.id"
          :title="t(KIND_LABEL_KEY[row.kind])"
          :actions="mobileRuleActions(row)"
          passive
        >
          <template #badge>
            <StatusBadge :tone="row.enabled ? 'ok' : 'idle'">
              {{ row.enabled ? t('common.enabled') : t('common.disabled') }}
            </StatusBadge>
          </template>

          <span class="alert-field">
            <span class="alert-key">{{ t('alert.rule.scope') }}</span>
            <span class="alert-value">{{ row.hostName || t('alert.rule.global') }}</span>
          </span>
          <!--
            「严重度」与「阈值」是**二选一**，与桌面表格同一口径：
            阈值型规则（CPU / 内存 / 网络）的三个阈值**本身就是**三级严重度，
            这时再补一句静态的「严重度：警告」既是废话，也会让人以为
            这条规则只在警告级别触发。非阈值型规则（主机离线）才看严重度。
          -->
          <span v-if="row.infoThreshold === null" class="alert-field">
            <span class="alert-key">{{ t('alert.rule.severity') }}</span>
            <span class="alert-value">{{ t(SEVERITY_LABEL_KEY[row.severity]) }}</span>
          </span>
          <span v-else class="alert-field">
            <span class="alert-key">{{ t('alert.rule.thresholds') }}</span>
            <span class="alert-value">
              {{ row.infoThreshold }} / {{ row.warningThreshold }} / {{ row.criticalThreshold }}
            </span>
          </span>
          <span class="alert-field">
            <span class="alert-key">{{ t('alert.rule.channels') }}</span>
            <span class="alert-value">{{ channelNamesOf(row) }}</span>
          </span>
          <span class="alert-field">
            <span class="alert-key">{{ t('alert.rule.cooldown') }}</span>
            <span class="alert-value">{{ row.cooldownSeconds }}</span>
          </span>
        </MobileResourceCard>
      </template>

      <!-- 通知渠道卡片 -->
      <template v-else>
        <MobileResourceCard
          v-for="row in channels"
          :key="row.id"
          :title="row.name"
          :actions="mobileChannelActions(row)"
          passive
        >
          <template #badge>
            <StatusBadge :tone="row.enabled ? 'ok' : 'idle'">
              {{ row.enabled ? t('common.enabled') : t('common.disabled') }}
            </StatusBadge>
          </template>

          <span class="alert-field">
            <span class="alert-key">{{ t('alert.channel.kind') }}</span>
            <span class="alert-value">{{ t(CHANNEL_KIND_LABEL_KEY[row.kind]) }}</span>
          </span>
          <span class="alert-field">
            <span class="alert-key">{{ t('alert.channel.target') }}</span>
            <span class="alert-value">
              {{ row.kind === 'webhook' ? row.webhookUrl : (row.emailRecipients ?? []).join(', ') }}
            </span>
          </span>
          <span v-if="channelTestStates[row.id]" class="alert-field">
            <StatusBadge :tone="channelTestStateOf(row.id).ok ? 'ok' : 'down'">
              {{ channelTestStateOf(row.id).text }}
            </StatusBadge>
          </span>
        </MobileResourceCard>
      </template>
    </MobileResourceList>

    <SectionCard v-else>
      <el-tabs v-model="activeTab">
        <el-tab-pane :label="t('alert.tab.rules')" name="rules">
          <div class="flex justify-end mb-3">
            <el-button v-if="canWrite" type="primary" @click="openCreateRule">
              {{ t('alert.rule.add') }}
            </el-button>
          </div>

          <EmptyState v-if="rules.length === 0 && !loading" icon="i-carbon-warning-alt" :title="t('alert.rule.empty')" />

          <el-table v-else v-loading="loading" :data="rules" row-key="id">
            <el-table-column :label="t('alert.rule.kind')" min-width="180">
              <template #default="{ row }">{{ t(`alert.kind.${row.kind}`) }}</template>
            </el-table-column>
            <el-table-column :label="t('alert.rule.scope')" width="160">
              <template #default="{ row }">{{ row.hostName || t('alert.rule.global') }}</template>
            </el-table-column>
            <el-table-column :label="t('alert.rule.thresholds')" min-width="200">
              <template #default="{ row }">
                <span v-if="row.infoThreshold !== null">
                  {{ row.infoThreshold }} / {{ row.warningThreshold }} / {{ row.criticalThreshold }}
                </span>
                <span v-else>{{ t(`alert.severity.${row.severity}`) }}</span>
              </template>
            </el-table-column>
            <el-table-column :label="t('alert.rule.cooldown')" width="110">
              <template #default="{ row }">{{ row.cooldownSeconds }}s</template>
            </el-table-column>
            <el-table-column :label="t('alert.rule.enabled')" width="100">
              <template #default="{ row }">
                <el-switch
                  :model-value="row.enabled"
                  :disabled="!canWrite"
                  @change="(value: string | number | boolean) => toggleRule(row, Boolean(value))"
                />
              </template>
            </el-table-column>
            <!--
              行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
              方形描边图标按钮（28px 见方），一排等大的方框读成一个「按钮组」。
              ⚠️ 原先这里是两个 `el-button text` 文字按钮，全站只有这一页还留着
              文字按钮——同一类「行内动作」在别的页是方框、这里是一行字，读起来是两套体系。
              列宽 120px：两个 28px 按钮 + 一个 4px 间隙 = 60px，
              加 EP `.cell` 的左右各 12px 内边距 → 120px 刚好。
            -->
            <el-table-column v-if="canWrite" :label="t('common.actions')" width="120" align="right">
              <template #default="{ row }">
                <div class="flex items-center justify-end gap-1">
                  <IconActionButton
                    icon="i-carbon-edit"
                    :label="t('common.edit')"
                    appearance="outlined"
                    @click="openEditRule(row)"
                  />
                  <IconActionButton
                    icon="i-carbon-trash-can"
                    :label="t('common.delete')"
                    tone="danger"
                    appearance="outlined"
                    @click="removeRule(row)"
                  />
                </div>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>

        <el-tab-pane :label="t('alert.tab.channels')" name="channels">
          <div class="flex justify-end mb-3">
            <el-button v-if="canWrite" type="primary" @click="openCreateChannel">
              {{ t('alert.channel.add') }}
            </el-button>
          </div>

          <EmptyState v-if="channels.length === 0 && !loading" icon="i-carbon-send-alt" :title="t('alert.channel.empty')" />

          <el-table v-else v-loading="loading" :data="channels" row-key="id">
            <el-table-column prop="name" :label="t('alert.channel.name')" min-width="180" />
            <el-table-column :label="t('alert.channel.kind')" width="120">
              <template #default="{ row }">{{ t(`alert.channelKind.${row.kind}`) }}</template>
            </el-table-column>
            <el-table-column :label="t('alert.channel.target')" min-width="260">
              <template #default="{ row }">
                {{ row.kind === 'webhook' ? row.webhookUrl : (row.emailRecipients ?? []).join(', ') }}
              </template>
            </el-table-column>
            <el-table-column :label="t('alert.rule.enabled')" width="100">
              <template #default="{ row }">
                <el-tag :type="row.enabled ? 'success' : 'info'" size="small">
                  {{ row.enabled ? t('common.enabled') : t('common.disabled') }}
                </el-tag>
              </template>
            </el-table-column>
            <!--
              行动作：同规则表（`appearance="outlined"`）。
              列宽 124px：三个 28px 按钮 + 两个 4px 间隙 = 92px，
              加 EP `.cell` 的左右各 12px 内边距 → 124px 刚好。
              「测试」用 `i-carbon-send-alt`（发出一个测试通知），
              不用 `i-carbon-play`——那在别处表示「启动容器」。
            -->
            <el-table-column v-if="canWrite" :label="t('common.actions')" width="124" align="right">
              <template #default="{ row }">
                <div class="flex items-center justify-end gap-1">
                  <IconActionButton
                    icon="i-carbon-send-alt"
                    :label="t('alert.channel.test')"
                    appearance="outlined"
                    @click="testChannel(row)"
                  />
                  <IconActionButton
                    icon="i-carbon-edit"
                    :label="t('common.edit')"
                    appearance="outlined"
                    @click="openEditChannel(row)"
                  />
                  <IconActionButton
                    icon="i-carbon-trash-can"
                    :label="t('common.delete')"
                    tone="danger"
                    appearance="outlined"
                    @click="removeChannel(row)"
                  />
                </div>
              </template>
            </el-table-column>
          </el-table>
        </el-tab-pane>
      </el-tabs>
    </SectionCard>

    <!--
      规则表单：手机上是**全屏单栏**——
      内容区自己滚，取消 / 保存固定在底部（软键盘弹起时提交键必须还在够得着的地方）。
      ⚠️ 字段的 44px 触控高度由 `styles/main.css` 的 `.mobile-form-dialog` 统一处理，
      这里不重复写。
    -->
    <el-dialog
      v-model="ruleDialog"
      :title="editingRuleId ? t('alert.rule.edit') : t('alert.rule.add')"
      width="560px"
      :fullscreen="isMobile"
      :class="{ 'mobile-form-dialog': isMobile }"
      :style="ruleStyle"
      :before-close="ruleBeforeClose"
      :footer-class="isMobile ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card' : ''"
    >
      <el-form label-position="top" @submit.prevent="saveRule">
        <el-form-item :label="t('alert.rule.kind')">
          <el-select v-model="ruleForm.kind" class="w-full" @change="markRuleDirty">
            <el-option v-for="kind in alertKinds" :key="kind" :label="t(KIND_LABEL_KEY[kind])" :value="kind" />
          </el-select>
        </el-form-item>
        <el-form-item :label="t('alert.rule.scope')">
          <el-input v-model="ruleForm.host" clearable :placeholder="t('alert.rule.global')" @input="markRuleDirty" />
        </el-form-item>
        <el-form-item :label="t('alert.rule.enabled')">
          <el-switch v-model="ruleForm.enabled" @change="markRuleDirty" />
        </el-form-item>

        <!--
          阈值三档在手机上**竖排**：`grid-cols-3` 硬塞进 390px 会把每个
          输入框压到几十像素，而数字输入框还要留出增减按钮的宽度。
        -->
        <template v-if="isThresholdKind">
          <div class="grid grid-cols-3 gap-3 mobile:grid-cols-1">
            <el-form-item :label="t('alert.severity.info')">
              <el-input-number v-model="ruleForm.infoThreshold" :min="0" class="w-full" @change="markRuleDirty" />
            </el-form-item>
            <el-form-item :label="t('alert.severity.warning')">
              <el-input-number v-model="ruleForm.warningThreshold" :min="0" class="w-full" @change="markRuleDirty" />
            </el-form-item>
            <el-form-item :label="t('alert.severity.critical')">
              <el-input-number v-model="ruleForm.criticalThreshold" :min="0" class="w-full" @change="markRuleDirty" />
            </el-form-item>
          </div>
        </template>
        <el-form-item v-else :label="t('alert.rule.severity')">
          <el-select v-model="ruleForm.severity" class="w-full" @change="markRuleDirty">
            <el-option v-for="value in severities" :key="value" :label="t(SEVERITY_LABEL_KEY[value])" :value="value" />
          </el-select>
        </el-form-item>

        <div class="grid grid-cols-2 gap-3 mobile:grid-cols-1">
          <el-form-item :label="t('alert.rule.consecutive')">
            <el-input-number v-model="ruleForm.consecutiveSamples" :min="1" :max="100" class="w-full" @change="markRuleDirty" />
          </el-form-item>
          <el-form-item :label="t('alert.rule.cooldown')">
            <el-input-number v-model="ruleForm.cooldownSeconds" :min="0" :max="86400" class="w-full" @change="markRuleDirty" />
          </el-form-item>
        </div>

        <el-form-item v-if="ruleForm.kind === 'login-failure-surge'" :label="t('alert.rule.window')">
          <el-input-number v-model="ruleForm.windowSeconds" :min="1" :max="86400" class="w-full" @change="markRuleDirty" />
        </el-form-item>

        <el-form-item :label="t('alert.rule.channels')">
          <el-select v-model="ruleForm.channelIds" multiple class="w-full" @change="markRuleDirty">
            <el-option v-for="channel in channels" :key="channel.id" :label="channel.name" :value="channel.id" />
          </el-select>
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :class="isMobile ? '!min-h-11 flex-1' : ''" @click="ruleClose()">
          {{ t('common.cancel') }}
        </el-button>
        <el-button
          :class="isMobile ? '!min-h-11 flex-1' : ''"
          type="primary"
          :loading="ruleSaving"
          @click="saveRule"
        >
          {{ t('common.save') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 渠道表单：同上，手机全屏单栏。 -->
    <el-dialog
      v-model="channelDialog"
      :title="editingChannelId ? t('alert.channel.edit') : t('alert.channel.add')"
      width="520px"
      :fullscreen="isMobile"
      :class="{ 'mobile-form-dialog': isMobile }"
      :style="channelStyle"
      :before-close="channelBeforeClose"
      :footer-class="isMobile ? 'sticky bottom-0 z-10 flex flex-wrap gap-2 border-t border-line-subtle bg-surface-card' : ''"
    >
      <el-form label-position="top" @submit.prevent="saveChannel">
        <el-form-item :label="t('alert.channel.name')">
          <el-input v-model="channelForm.name" @input="markChannelDirty" />
        </el-form-item>
        <el-form-item :label="t('alert.channel.kind')">
          <el-select v-model="channelForm.kind" class="w-full" @change="markChannelDirty">
            <el-option v-for="kind in channelKinds" :key="kind" :label="t(CHANNEL_KIND_LABEL_KEY[kind])" :value="kind" />
          </el-select>
        </el-form-item>
        <el-form-item :label="t('alert.rule.enabled')">
          <el-switch v-model="channelForm.enabled" @change="markChannelDirty" />
        </el-form-item>

        <template v-if="channelForm.kind === 'webhook'">
          <el-form-item :label="t('alert.channel.webhookUrl')">
            <el-input v-model="channelForm.webhookUrl" placeholder="https://..." @input="markChannelDirty" />
          </el-form-item>
          <el-form-item :label="t('alert.channel.bearerToken')">
            <el-input
              v-model="channelForm.webhookBearerToken"
              show-password
              :placeholder="t('alert.channel.tokenHint')"
              @input="markChannelDirty"
            />
          </el-form-item>
        </template>
        <el-form-item v-else :label="t('alert.channel.recipients')">
          <el-input v-model="emailText" :placeholder="t('alert.channel.recipientsHint')" @input="markChannelDirty" />
        </el-form-item>
      </el-form>
      <template #footer>
        <el-button :class="isMobile ? '!min-h-11 flex-1' : ''" @click="channelClose()">
          {{ t('common.cancel') }}
        </el-button>
        <el-button
          :class="isMobile ? '!min-h-11 flex-1' : ''"
          type="primary"
          :loading="channelSaving"
          @click="saveChannel"
        >
          {{ t('common.save') }}
        </el-button>
      </template>
    </el-dialog>

    <!-- 手机端的删除确认（桌面端仍用系统确认框）。 -->
    <MobileDangerConfirm
      v-if="isMobile"
      v-model="ruleRemoveVisible"
      mode="name"
      :host="ruleRemoveTarget?.hostName || t('alert.rule.global')"
      :action="t('common.delete')"
      :object-name="ruleRemoveTarget ? t(KIND_LABEL_KEY[ruleRemoveTarget.kind]) : ''"
      @confirm="confirmRemoveRule"
    />
    <MobileDangerConfirm
      v-if="isMobile"
      v-model="channelRemoveVisible"
      mode="name"
      :host="t('permission.scope.global')"
      :action="t('common.delete')"
      :object-name="channelRemoveTarget?.name ?? ''"
      @confirm="confirmRemoveChannel"
    >
      <p class="text-xs text-status-warn">{{ t('alert.channel.confirmRemove') }}</p>
    </MobileDangerConfirm>
  </div>
</template>

<style scoped>
/*
  全屏表单里的**开关**也要 44px 触控高度。

  ⚠️ `styles/main.css` 的 `.mobile-form-dialog` 块只抬了
  输入框 / 下拉框 / 复选框，**没有管开关**——
  而开关在这两个表单里是「启用」的唯一入口，触控目标不够就点不准。
  这里按同一个口径补上（只改高度，内核仍是 20px，视觉不变）。
*/
:deep(.el-dialog.mobile-form-dialog .el-switch) {
  height: 44px;
}

/*
  全屏表单里的**数字输入框增减键**也要够到 44px 触控目标。

  ⚠️ Element Plus 把增减键**绝对定位**在输入框左右两侧：
  宽 = 输入框高度（默认 32px），高 = 输入框高 − 2px（`top:1px; bottom:1px`）。
  ⇒ 在手机全屏表单里（输入框 44px 高）实测 **32 × 42**，
  **两个维度都不足 44px** ⇒ 手指要点准。

  这里只放大**命中区**，不动输入框本体的尺寸：
  - 宽 32 → 44px（左右各多 12px）；
  - 高 42 → 44px（`top:0; bottom:0`，贴到输入框的上下边缘，
    高度随输入框走 ⇒ 输入框再高也不会低于 44px）。

  ⚠️ 按钮变宽后会压到框里的数字 ⇒ 同步把 wrapper 的左右内边距
  从 EP 默认的 42px（= 输入框高 + 10）抬到 46px（= 44 + 1px 偏移），
  让数字与按钮不重叠。

  ⚠️ 选择器必须带 `.mobile-form-dialog`：
  该类**只在手机布局时**才加到对话框根节点上（见 `utils/mobile-breakpoint.ts`），
  不带它 ⇒ 桌面端的 `el-input-number` 会被一起改掉（EP 默认尺寸必须保持不变）。
*/
:deep(.el-dialog.mobile-form-dialog .el-input-number__increase),
:deep(.el-dialog.mobile-form-dialog .el-input-number__decrease) {
  width: 44px;
  min-height: 44px;
  top: 0;
  bottom: 0;
}

:deep(.el-dialog.mobile-form-dialog .el-input-number .el-input__wrapper) {
  padding-left: 46px;
  padding-right: 46px;
}

/*
  摘要项由调用方经插槽传入 ⇒ 带着**本组件**的作用域标记，
  `MobileResourceCard` 的 scoped 样式够不着，只能在这里约束。
*/
.alert-field {
  display: inline-flex;
  min-width: 0;
  align-items: baseline;
  gap: .25rem;
}
.alert-key {
  flex: none;
  color: rgb(var(--text-faint));
}
.alert-value {
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/*
  规则 / 渠道切换：两个**有文字**的分段按钮。
  触控目标 44px 高——手机上 `el-tabs` 的标签条本身能横向滚动，
  底下还要放卡片，标签条会被挤到看不见。
*/
.alert-mobile-tabs {
  display: grid;
  grid-template-columns: 1fr 1fr;
  gap: .25rem;
  padding: .25rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
}
.alert-mobile-tab {
  min-height: 44px;
  padding: 0 .5rem;
  border: 0;
  border-radius: var(--radius-sm);
  background: transparent;
  color: rgb(var(--text-muted));
  font: inherit;
  font-size: .875rem;
  text-align: center;
}
.alert-mobile-tab.is-active {
  background: rgb(var(--brand-500) / .12);
  color: rgb(var(--brand-600));
  font-weight: 600;
}
</style>
