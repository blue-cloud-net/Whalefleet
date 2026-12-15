<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useHideMobileBottomBar } from '@/composables/useHideMobileBottomBar'
import MobileResourceMenu, { type MobileResourceAction } from './MobileResourceMenu.vue'
import MobileStateBlock, { type MobileStateAction, type MobileStateKind } from './MobileStateBlock.vue'

/**
 * 移动端的**通用资源列表**（镜像 / 卷 / 网络 / 主机 / Compose 共用）。
 *
 * ## 页头只有两个入口
 *
 * - **一个「筛选」**：搜索与排序全在面板里；
 * - **一个页面级 `⋯`**：页面级动作（刷新 / 新建 / 批量选择）。
 *
 * 页头上**没有**常驻的搜索框：手机上它会把页头塞满，
 * 真正要读的东西（条件摘要 + 命中数）反而被挤掉。
 *
 * ## 条件摘要与命中数是**两件事**
 *
 * - 摘要：**用户已经启用**了哪些条件（单行省略，可以没有）；
 * - 命中数：**服务端**返回的命中条数（与分页同源）。
 *
 * ⚠️ 命中数不能用「本页渲染了几条」顶替：分页时那是 20，
 * 而用户问的是「这台主机上一共命中多少」。
 * ⚠️ 请求失败时**不显示命中数**——请求没成功，0 是假的，
 * 此时显示的是「结果不可用」。
 *
 * ## 「取消」不查询
 *
 * 筛选面板里的改动先落在草稿上，只有「应用」才写回共用查询；
 * 「取消」直接丢掉草稿——面板开着时列表仍是原条件。
 *
 * ## 六种反馈态
 *
 * 加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败 / 主机离线
 * 统一交给 `MobileStateBlock` 渲染，本组件只负责**判断当前是哪种**。
 */

interface FilterChoice {
  value: string
  label: string
}

const props = defineProps<{
  /** 页面标题 */
  title: string
  /** 用 `h2` 而不是 `h1`（嵌在别的页面里时） */
  subsection?: boolean
  /** **服务端**命中数（与分页同源）；请求失败时不显示它 */
  totalLabel: string
  /** 页面级动作（进 `⋯` 菜单） */
  actions: MobileResourceAction[]
  /** 当前的搜索关键字（`undefined` = 没有搜索框） */
  search?: string
  /** 搜索框占位文案 */
  searchPlaceholder?: string
  /** 筛选面板里下拉框的标题 */
  filterLabel?: string
  /** 筛选面板里下拉框的当前值 */
  filterValue?: string
  /** 筛选面板里下拉框的选项 */
  filterChoices?: FilterChoice[]
  /** 正在加载 */
  loading?: boolean
  /** 错误信息（`null` = 没有错误） */
  error?: string | null
  /** 空态文案（给了就说明清单是空的） */
  empty?: string
  /** 当前页（从 0 开始） */
  pageIndex?: number
  /** 总页数 */
  pageCount?: number
  /** 是否处于批量选择模式 */
  selecting?: boolean
  /** 已选条数 */
  selectedCount?: number
  /** 批量动作（选择模式下贴在底部） */
  batchAction?: MobileResourceAction
  /**
   * 「批量选择」入口插在页面级菜单的**第几项**（从 0 开始）。
   *
   * 不给时追加到**末尾**。
   *
   * ## 为什么需要它
   * 页面级菜单里既有常规动作（拉取 / 刷新），也有**危险动作**（清理 / 批量删除）。
   * 把「批量选择」默认排在最后，它就排在危险项**后面**——
   * 而它其实是常规入口，放在危险项后面会被读成「清理的一部分」。
   */
  selectActionIndex?: number
  /**
   * 反馈态类型。
   *
   * 不给时由 `loading` / `error` / `empty` 自动推导：
   * 失败 → `error`，加载中 → `loading`，清单为空 → `empty`。
   * 需要区分「筛选无结果」「权限不足」「主机离线」时由调用方显式指定。
   */
  state?: MobileStateKind
  /** 反馈态标题（覆盖组件默认文案） */
  stateTitle?: string
  /** 反馈态说明（覆盖组件默认文案） */
  stateDescription?: string
  /**
   * 离线态的**实际观测时间**（如 `14:32`）。
   *
   * 给了 = 有快照（内容照常展示 + 顶部横幅）；不给 = 无快照（显示「状态未知」）。
   */
  observedAt?: string
  /** 反馈态的下一步（覆盖默认的「重试」） */
  stateAction?: MobileStateAction
  /** 反馈态的次下一步 */
  stateSecondaryAction?: MobileStateAction
}>()

const emit = defineEmits<{
  apply: [search: string, value: string]
  retry: []
  'change-page': [index: number]
  'exit-selection': []
  'enter-selection': []
}>()

const { t } = useI18n()

const filterOpen = ref(false)
useHideMobileBottomBar(() => filterOpen.value || !!props.selecting)

/** 页面级菜单：非选择模式下追加一个「批量选择」。 */
const pageActions = computed(() => {
  if (!props.batchAction || props.selecting) return props.actions

  const entry = { label: t('mobile.common.selectItems'), run: () => emit('enter-selection') }
  const index = props.selectActionIndex
  if (index === undefined || index < 0 || index > props.actions.length) {
    return [...props.actions, entry]
  }

  // ⚠️ 插入位置越界时**退回末尾**，不能抛错：
  // 调用方传错一个数字不该让整页菜单消失。
  return [...props.actions.slice(0, index), entry, ...props.actions.slice(index)]
})

const draftSearch = ref('')
const draftChoice = ref('')

function openFilter() {
  draftSearch.value = props.search ?? ''
  draftChoice.value = props.filterValue ?? ''
  filterOpen.value = true
}

function submit() {
  filterOpen.value = false
  if (
    draftSearch.value.trim() === (props.search ?? '').trim() &&
    draftChoice.value === (props.filterValue ?? '')
  ) {
    return
  }
  emit('apply', draftSearch.value.trim(), draftChoice.value)
}

/* ==================================================================
 * 反馈态
 * ================================================================== */

/** 当前处于哪种反馈态（`null` = 有内容，正常渲染列表）。 */
const stateKind = computed<MobileStateKind | null>(() => {
  if (props.state) return props.state
  if (props.error) return 'error'
  if (props.loading) return 'loading'
  if (props.empty) return 'empty'
  return null
})

/**
 * 反馈态的说明文字。
 *
 * 默认取服务端的错误信息（失败态）或空态文案（空清单 / 筛选无结果）。
 * ⚠️ 离线态不用它们：那条横幅要写的是**实际观测时间**。
 */
const stateDescription = computed(() => {
  if (props.stateDescription) return props.stateDescription
  if (stateKind.value === 'offline') return undefined
  return props.error ?? props.empty ?? undefined
})

/** 反馈态的下一步：失败与离线默认给「重试」，其余由调用方给。 */
const stateAction = computed<MobileStateAction | undefined>(() => {
  if (props.stateAction) return props.stateAction
  if (stateKind.value === 'error') {
    return { label: t('common.retry'), icon: 'i-carbon-renew', run: () => emit('retry') }
  }
  if (stateKind.value === 'offline') {
    return {
      label: t('mobile.common.retryConnection'),
      icon: 'i-carbon-renew',
      run: () => emit('retry')
    }
  }
  return undefined
})

/** 传给 `MobileStateBlock` 的参数（两种渲染方式共用一份，避免写两遍）。 */
const stateProps = computed(() => ({
  kind: (stateKind.value ?? 'empty') as MobileStateKind,
  title: props.stateTitle,
  description: stateDescription.value,
  observedAt: props.observedAt,
  action: stateAction.value,
  secondaryAction: props.stateSecondaryAction
}))

/* ==================================================================
 * 列表头
 * ================================================================== */

/**
 * **已启用条件**的单行摘要。
 *
 * ⚠️ 摘要回答的是「我现在在看哪一类」，不是「这个页面有什么」——
 * 所以它可以没有（比如没筛任何东西），而命中数**始终单独保留**。
 */
const summaryText = computed(() =>
  [
    props.search,
    props.filterValue
      ? props.filterChoices?.find((choice) => choice.value === props.filterValue)?.label
      : ''
  ]
    .filter(Boolean)
    .join(' · ')
)

/** 有没有筛选入口（搜索框或下拉框，二者有其一即可）。 */
const hasFilter = computed(() => props.search !== undefined || !!props.filterChoices?.length)
</script>

<template>
  <section class="mobile-resource-list" :aria-label="title">
    <div class="mobile-resource-heading">
      <component
        :is="subsection ? 'h2' : 'h1'"
        class="min-w-0 flex-1 break-words font-semibold"
        :class="subsection ? 'text-base' : 'text-xl'"
      >
        {{ title }}
      </component>
      <!--
        页头右侧的**附加内容**（管理页的主题切换 / 账户菜单）。

        ⚠️ 单独开插槽，而不是让调用方把它们塞进 `actions`：
        `actions` 是**进 `⋯` 菜单**的动作，图标按钮塞进去会变成菜单项——
        而这两个按钮是「点一下就执行」，不该再多点一次。
      -->
      <slot name="header-extra" />
      <MobileResourceMenu
        v-if="pageActions.length"
        :label="t('common.actions')"
        :actions="pageActions"
      />
    </div>

    <!--
      标题**正下方**的附加内容（如「动态」区的三个子页标签）。
      ⚠️ 单独开插槽而不是塞进默认插槽：默认插槽在工具条**下面**，
      标签会被「筛选 / 命中数」那一条隔开，看着就不像页头的一部分。
    -->
    <slot name="below-heading" />

    <!-- 选择模式：已选条数 + 退出。 -->
    <div v-if="selecting" class="mobile-resource-toolbar">
      <span>{{ t('common.selected', { count: selectedCount ?? 0 }) }}</span>
      <button class="mobile-text-button" type="button" @click="$emit('exit-selection')">
        {{ t('mobile.common.exitSelection') }}
      </button>
    </div>

    <!--
      列表头：**一个筛选入口 + 一行摘要 + 命中数**。
      ⚠️ 加载中不显示命中数（还没拿到，别拿 0 糊弄）；失败时换成「结果不可用」。
    -->
    <div v-else class="mobile-resource-toolbar">
      <button v-if="hasFilter" class="mobile-text-button" type="button" @click="openFilter">
        <span class="i-carbon-filter" aria-hidden="true" />{{ t('mobile.common.filter') }}
      </button>
      <span v-if="loading" class="mobile-filter-summary mobile-skeleton-bar" aria-hidden="true" />
      <span v-else-if="summaryText" class="mobile-filter-summary" :title="summaryText">
        {{ summaryText }}
      </span>
      <span v-if="!loading" class="mobile-resource-count">
        {{ error ? t('mobile.common.resultsUnavailable') : totalLabel }}
      </span>
    </div>

    <!--
      反馈态：加载 / 空清单 / 筛选无结果 / 权限不足 / 请求失败 / 主机离线。
      ⚠️ 离线且**有快照**时只挂一条横幅，内容照常展示（下面那个 `slot`）。
    -->
    <template v-if="stateKind === 'offline' && observedAt">
      <MobileStateBlock kind="offline" :observed-at="observedAt" :action="stateAction" />
      <slot />
    </template>
    <template v-else-if="stateKind">
      <MobileStateBlock v-if="$slots.state" v-bind="stateProps">
        <slot name="state" />
      </MobileStateBlock>
      <MobileStateBlock v-else v-bind="stateProps" />
    </template>
    <slot v-else />

    <div
      v-if="!error && pageCount !== undefined && pageCount > 1 && pageIndex !== undefined"
      class="mobile-resource-pager"
    >
      <button
        type="button"
        class="mobile-text-button"
        :disabled="loading || pageIndex === 0"
        @click="$emit('change-page', pageIndex - 1)"
      >
        {{ t('common.prev') }}
      </button>
      <span aria-live="polite">{{ pageIndex + 1 }} / {{ pageCount }}</span>
      <button
        type="button"
        class="mobile-text-button"
        :disabled="loading || pageIndex + 1 >= pageCount"
        @click="$emit('change-page', pageIndex + 1)"
      >
        {{ t('common.next') }}
      </button>
    </div>

    <div v-if="selecting && batchAction" class="mobile-resource-batch">
      <button
        type="button"
        class="mobile-text-button"
        :class="{ 'text-status-down': batchAction.danger }"
        :disabled="batchAction.disabled"
        @click="batchAction.run()"
      >
        {{ batchAction.label }}
      </button>
    </div>

    <el-drawer v-model="filterOpen" :title="t('mobile.common.filter')" direction="btt" size="auto">
      <form class="grid gap-3" @submit.prevent="submit">
        <label v-if="search !== undefined" class="grid gap-1">
          <span>{{ t('common.search') }}</span>
          <input
            v-model="draftSearch"
            type="search"
            class="mobile-filter-input"
            :placeholder="searchPlaceholder"
          />
        </label>
        <label v-if="filterChoices?.length" class="grid gap-1">
          <span>{{ filterLabel ?? t('mobile.common.sort') }}</span>
          <select v-model="draftChoice" class="mobile-filter-input">
            <option v-for="choice in filterChoices" :key="choice.value" :value="choice.value">
              {{ choice.label }}
            </option>
          </select>
        </label>
        <div class="flex justify-end gap-2">
          <button type="button" class="mobile-text-button" @click="filterOpen = false">
            {{ t('common.cancel') }}
          </button>
          <button type="submit" class="mobile-text-button">{{ t('mobile.common.apply') }}</button>
        </div>
      </form>
    </el-drawer>
  </section>
</template>

<style scoped>
.mobile-resource-list {
  display: grid;
  gap: .625rem;
  min-width: 0;
}
.mobile-resource-heading,
.mobile-resource-toolbar,
.mobile-resource-pager {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: .5rem;
  min-width: 0;
}
.mobile-resource-pager {
  justify-content: center;
}
/* 条件摘要：可省略，保留时单行省略 */
.mobile-filter-summary {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}
/* 加载中的摘要占位：形状与真摘要一致，不出文案 */
.mobile-skeleton-bar {
  height: .75rem;
  flex: 0 1 8rem;
  border-radius: var(--radius-sm);
  background: linear-gradient(
    90deg,
    var(--border-subtle) 25%,
    color-mix(in srgb, var(--border-subtle) 45%, transparent) 37%,
    var(--border-subtle) 63%
  );
  background-size: 400% 100%;
}
/* 命中数：**单独保留**，不与摘要混成一句话 */
.mobile-resource-count {
  flex: none;
  margin-inline-start: auto;
  color: rgb(var(--text-muted));
  font-size: .75rem;
  font-variant-numeric: tabular-nums;
  white-space: nowrap;
}
.mobile-text-button,
.mobile-filter-input {
  min-height: 44px;
  padding-inline: .625rem;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card);
  color: inherit;
  font: inherit;
}
.mobile-text-button {
  display: inline-flex;
  align-items: center;
  gap: .375rem;
}
.mobile-text-button:disabled {
  opacity: .5;
}
.mobile-resource-batch {
  position: sticky;
  inset-block-end: 0;
  display: flex;
  justify-content: flex-end;
  padding: .375rem;
  background: var(--surface-page);
}
</style>
