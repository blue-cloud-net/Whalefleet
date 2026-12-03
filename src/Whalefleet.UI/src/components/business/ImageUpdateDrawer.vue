<script setup lang="ts">
/**
 * 镜像更新中心（0.15.0）。
 *
 * ## 为什么要有它
 * 列表里的镜像更新标记只回答「有没有更新」，不回答「怎么更新」。
 * 只给结论不给动作的功能，用户用第二次就不用了——于是这个标记变成装饰。
 * 更新中心把「结论」与「处置」放在一起：哪些容器有更新、为什么、
 * 本地与远端差在哪个摘要，然后一键处置。
 *
 * ## 为什么不把「更新」做成表格里的一列按钮
 * 一列按钮会占掉一列宽度（这份表格已经很宽了），
 * 而且大多数行这一列都是空的——只有「有更新」的行才需要它，
 * 而「有更新」的行往往只有两三个。抽屉按需打开，代价为零。
 *
 * ## 判定口径写在最上面
 * 「可更新」是个容易误解的词：它指的是**仓库里这个标签指向的摘要变了**，
 * 而不是「镜像版本号变大了」。不写清楚，用户会以为看到的是版本号。
 */
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import EmptyState from '@/components/common/EmptyState.vue'
import ImageUpdateIndicator from '@/components/business/ImageUpdateIndicator.vue'
import { shortDigest, summarizeImageUpdates, type ImageUpdateRow } from '@/utils/image-update'
import { formatDate, formatTime } from '@/utils/datetime'

const props = withDefaults(
  defineProps<{
    /** 抽屉开关。 */
    modelValue: boolean
    /** 容器与其更新结论（由调用方组装，组件本身不取数）。 */
    rows: ImageUpdateRow[]
    /** 正在检查。 */
    checking?: boolean
    /** 正在更新。 */
    updating?: boolean
  }>(),
  { checking: false, updating: false }
)

const emit = defineEmits<{
  'update:modelValue': [value: boolean]
  /** 重新检查全部。 */
  check: []
  /** 重新检查一个容器。 */
  'check-one': [containerId: string]
  /** 更新并重建（传入要处置的容器 ID）。 */
  apply: [containerIds: string[]]
}>()

const { t } = useI18n()

const visible = computed({
  get: () => props.modelValue,
  set: (value: boolean) => emit('update:modelValue', value)
})

const summary = computed(() => summarizeImageUpdates(props.rows.map((row) => row.result)))

/**
 * 行的排序：**先要处理的在前**。
 *
 * 有更新 → 查不到 → 检查失败 → 已是最新。
 * 「已是最新」沉到最后：它是绝大多数，排在前面会把要处理的行挤到下面。
 */
const sortedRows = computed(() => {
  const rank: Record<string, number> = {
    available: 0,
    undeterminable: 1,
    failed: 2,
    unchecked: 3,
    current: 4
  }
  return [...props.rows].sort(
    (left, right) => (rank[left.result.state] ?? 9) - (rank[right.result.state] ?? 9)
  )
})

/** 有更新的容器 ID（批量更新的作用对象）。 */
const updatableIds = computed(() =>
  props.rows.filter((row) => row.result.state === 'available').map((row) => row.id)
)

</script>

<template>
  <!--
    宽度：`min(900px, 94vw)`。
    ⚠️ **为什么是 900 而不是 820**：这张表现在有六列，
    固定列加起来 512px，而「容器名 + 镜像名」两列至少要 320px 才不截断——
    820px 时镜像名会被砍掉一截（仓库地址 + 团队 + 名字 + 标签，恰恰是最该看清的部分）。
    `94vw` 是窄屏兜底：固定 900px 在 800px 宽的屏上会溢出视口。
  -->
  <el-drawer v-model="visible" :title="t('container.imageUpdate.center')" size="min(900px, 94vw)">
    <div class="flex flex-col gap-4">
      <!--
        判定口径：写在最上面，因为「可更新」这个词本身有歧义。
        不用 tooltip——tooltip 要悬停才看得见，而这一页的主旨就是这句话。
      -->
      <div class="flex items-start gap-2 rounded-md bg-surface-sunken px-3 py-2">
        <span class="i-carbon-information mt-0.5 !w-[1em] !h-[1em] text-content-muted" />
        <p class="text-xs leading-relaxed text-content-muted">
          {{ t('container.imageUpdate.criteria') }}
        </p>
      </div>

      <!-- 概览：四档计数，一眼看出「有几个要处理」。 -->
      <div class="flex flex-wrap gap-2">
        <span class="app-chip bg-status-warn-soft/60 text-status-warn ring-status-warn/25">
          {{ t('container.imageUpdate.available') }} · {{ summary.available }}
        </span>
        <span class="app-chip bg-status-idle-soft/60 text-status-idle ring-status-idle/30">
          {{ t('container.imageUpdate.undeterminable') }} · {{ summary.undeterminable }}
        </span>
        <span class="app-chip bg-status-down-soft/60 text-status-down ring-status-down/25">
          {{ t('container.imageUpdate.failed') }} · {{ summary.failed }}
        </span>
        <span class="app-chip bg-status-ok-soft/60 text-status-ok ring-status-ok/25">
          {{ t('container.imageUpdate.current') }} · {{ summary.current }}
        </span>
      </div>

      <div class="flex items-center justify-between gap-3">
        <p class="text-sm text-content-muted">{{ t('container.imageUpdate.checkedCount', { count: summary.total }) }}</p>
        <el-button :loading="checking" @click="emit('check')">
          {{ t('container.imageUpdate.checkAll') }}
        </el-button>
      </div>

      <!--
        表格用**原生 table**（`app-table`）而不是 el-table：
        这份表没有排序、没有分页、没有多选，也不需要虚拟滚动——
        为一个几行的小表引入整套 el-table 只会多出一堆 EP 主题的麻烦。
      -->
      <div v-if="sortedRows.length > 0" class="app-table-wrap">
        <table class="app-table">
          <thead>
            <tr>
              <th class="app-table-head">{{ t('container.col.name') }}</th>
              <th class="app-table-head">{{ t('container.col.image') }}</th>
              <!--
                状态列**必须给固定宽度**：表格是 auto 布局，长摘要会把列宽撑开，
                药丸被挤成竖排（一行一个字）——那不是「紧凑」，是读不出来。
              -->
              <th class="app-table-head w-28">{{ t('container.imageUpdate.colState') }}</th>
              <th class="app-table-head w-48">{{ t('container.imageUpdate.colDigest') }}</th>
              <!--
                发布时间列：回答「仓库里这个版本是什么时候发布的」。
                ⚠️ **与摘要列一样分两行**（日期一行、时间一行）：
                一行放不下 19 个字符，而截断的「2026-12-0…」正好丢掉最要紧的信息。
              -->
              <th class="app-table-head w-28">{{ t('container.imageUpdate.colPublishedAt') }}</th>
              <th class="app-table-head w-24 text-right">{{ t('container.col.actions') }}</th>
            </tr>
          </thead>
          <tbody>
            <tr v-for="row in sortedRows" :key="row.id">
              <td class="app-table-cell">
                <span class="app-truncate block max-w-36">{{ row.name }}</span>
              </td>
              <td class="app-table-cell">
                <span class="app-truncate block max-w-44 font-mono text-xs">{{ row.image }}</span>
              </td>
              <td class="app-table-cell whitespace-nowrap">
                <ImageUpdateIndicator
                  :state="row.result.state"
                  :reason="row.result.reason"
                  :local-digest="row.result.localDigest"
                  :remote-digest="row.result.remoteDigest"
                  :published-at="row.result.publishedAt"
                  show-label
                />
              </td>
              <!--
                摘要**分两行**（本地一行、远端一行）：并成一行时「本地 → 远端」
                要 38 个字符宽，把整张表撑到抽屉外面——最右边的「操作」列
                （也就是唯一能点的那一列）会被挤出可视区。
              -->
              <td class="app-table-cell font-mono text-xs text-content-muted">
                <span class="block whitespace-nowrap">{{ shortDigest(row.result.localDigest) || '—' }}</span>
                <span class="block whitespace-nowrap text-content-faint">
                  → {{ shortDigest(row.result.remoteDigest) || '—' }}
                </span>
              </td>
              <!--
                发布时间：仓库里那个版本的构建时刻。
                ⚠️ **空的时候不写「未知」**：它可能确实查不到（老镜像没写 created），
                写「未知」会让人以为这个版本没有发布时间。
              -->
              <td class="app-table-cell text-xs text-content-muted">
                <span v-if="row.result.publishedAt" class="block whitespace-nowrap">
                  {{ formatDate(row.result.publishedAt) }}
                </span>
                <span v-if="row.result.publishedAt" class="block whitespace-nowrap text-content-faint">
                  {{ formatTime(row.result.publishedAt) }}
                </span>
                <span v-else class="block whitespace-nowrap text-content-faint">—</span>
              </td>
              <td class="app-table-cell text-right">
                <el-button
                  v-if="row.result.state === 'available'"
                  link
                  type="primary"
                  :disabled="updating"
                  @click="emit('apply', [row.id])"
                >
                  {{ t('container.imageUpdate.updateOne') }}
                </el-button>
                <el-button
                  v-else
                  link
                  :disabled="checking"
                  @click="emit('check-one', row.id)"
                >
                  {{ t('container.imageUpdate.check') }}
                </el-button>
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <EmptyState
        v-else
        compact
        icon="i-carbon-checkmark-outline"
        :description="t('container.imageUpdate.empty')"
      />
    </div>

    <template #footer>
      <div class="flex items-center justify-between gap-3">
        <span class="text-sm text-content-muted">
          {{ t('container.imageUpdate.availableCount', { count: updatableIds.length }) }}
        </span>
        <el-button
          type="primary"
          :loading="updating"
          :disabled="updatableIds.length === 0"
          @click="emit('apply', updatableIds)"
        >
          {{ t('container.imageUpdate.updateAll') }}
        </el-button>
      </div>
    </template>
  </el-drawer>
</template>
