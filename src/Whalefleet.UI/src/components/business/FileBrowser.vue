<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useI18n } from 'vue-i18n'
import { ElMessage } from 'element-plus'
import EmptyState from '@/components/common/EmptyState.vue'
import IconActionButton from '@/components/common/IconActionButton.vue'
import MobileStateBlock from '@/components/common/MobileStateBlock.vue'
import { downloadContainerFile, downloadVolumeFile, listContainerFiles, listVolumeFiles, writeContainerFile, writeVolumeFile } from '@/api/transfer'
import { formatDateTime } from '@/utils/datetime'
import { saveBlob } from '@/utils/download'
import type { FileEntry, FileListResult, FileEntryKind } from '@/types/api'

/**
 * 文件浏览器（容器与卷共用；0.20.0 补手机形态）。
 *
 * ## 为什么容器与卷共用同一个组件
 * 两侧的**交互**完全一致（面包屑、下载、上传、空目录提示），差别只在
 * API 走哪条路。若各写一份，任何一处文案或行为修正都要改两遍——
 * 而两份迟早会分叉。
 *
 * ## 上行目录靠后端的 `parentPath`，不靠前端拼字符串
 * 路径规范化（去掉 `.`、统一 `\`、处理末尾斜杠）有一套规则，前端再实现一遍必然
 * 与后端不一致；不一致时症状是「点上一级跳到了别处」。后端已经把父目录算好了。
 *
 * ## 为什么列目录可能被截断
 * Docker 没有「列目录」接口，列举靠读目标路径的 tar 条目。条目极多时读完整份
 * 代价不可控，因此后端有上限——`truncated` 必须提示，否则用户会以为
 * 「目录里就这么多东西」。
 *
 * ## 手机形态的三条硬要求
 * 1. **零页面级横向溢出**：路径只做**局部横向滚动**，长文件名省略；
 * 2. **反馈态走 `MobileStateBlock`**：加载只出骨架，失败给出重试出口，
 *    请求没成功时不显示「共 0 个」（那是假的）；
 * 3. **触控目标 ≥ 44px**：上一级目录与上传按钮都是 44 见方。
 */

const props = defineProps<{
  hostId: string
  /** 浏览对象类型 */
  kind: 'container' | 'volume'
  /** 容器 ID 或卷名 */
  target: string
  /** 是否允许写入（由主机 / 全局设置决定；后端仍会兜底校验） */
  allowWrite?: boolean
}>()

const { t } = useI18n()
const mobile = useMobileLayout()
let targetVersion = 0
let listingVersion = 0
let uploadPath: string | undefined

const listing = ref<FileListResult | null>(null)
const path = ref<string | undefined>(undefined)
const loading = ref(false)
const error = ref<string | null>(null)
/** 路径跳转输入框的内容（只在目录被截断时出现）。 */
const pathInput = ref('')
/** 正在下载的条目路径：只让那一行转圈 */
const downloading = ref<string | null>(null)

/**
 * 路径是否超出可视宽度。
 *
 * ⚠️ **没得滑还渐隐是误导**：渐隐的作用是提示「右边还有」，
 * 路径放得下的时候给一圈渐隐只会被读成「文字被切掉了」。
 */
const pathOverflow = ref(false)
const pathRef = ref<HTMLElement | null>(null)

/** 更新路径条的渐隐提示。 */
function updatePathOverflow(): void {
  const element = pathRef.value
  pathOverflow.value = !!element && element.scrollWidth - element.clientWidth > 1
}

const uploading = ref(false)
const uploadError = ref<string | null>(null)
const uploadPercent = ref<number | null>(null)
/** 正在上传的文件名：进度卡片要给名字，不能只有一串百分比。 */
const uploadName = ref<string | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)

/** 当前目录路径（后端规范化后的值）。 */
const currentPath = computed(() => listing.value?.path ?? '/')

/** 面包屑：把 `/a/b/c` 切成可点击的段。 */
const crumbs = computed(() => {
  const segments = currentPath.value.split('/').filter(Boolean)
  const items: Array<{ label: string; path: string }> = []

  let accumulated = ''

  for (const segment of segments) {
    accumulated += `/${segment}`
    items.push({ label: segment, path: accumulated })
  }

  return items
})

/** 是否有上一级可去。 */
const parentPath = computed(() => listing.value?.parentPath ?? null)

/** 目录在前、文件在后；同级按名称排序（与后端口径一致，前端只做兜底排序）。 */
const entries = computed(() => listing.value?.entries ?? [])

/** 失败态的「重试」出口。 */
const retryAction = computed(() => ({
  label: t('common.retry'),
  icon: 'i-carbon-renew',
  run: () => { void load() }
}))

watch(
  () => [props.hostId, props.kind, props.target],
  () => {
    targetVersion++
    path.value = undefined
    listing.value = null
    uploading.value = false
    uploadError.value = null
    uploadPercent.value = null
    uploadName.value = null
    downloading.value = null
    uploadPath = undefined
    void load()
  }
)

let pathObserver: ResizeObserver | null = null

onMounted(() => {
  void load()
  pathObserver = new ResizeObserver(updatePathOverflow)
  if (pathRef.value) pathObserver.observe(pathRef.value)
})

onUnmounted(() => {
  targetVersion++
  listingVersion++
  pathObserver?.disconnect()
  pathObserver = null
})

// 目录切换后路径长度会变，渐隐提示要跟着重算。
watch(listing, () => { void nextTick(updatePathOverflow) })

/** 载入当前目录。 */
async function load(): Promise<void> {
  const request = ++listingVersion
  loading.value = true
  error.value = null

  try {
    const result =
      props.kind === 'container'
        ? await listContainerFiles(props.hostId, props.target, path.value)
        : await listVolumeFiles(props.hostId, props.target, path.value)
    if (request === listingVersion) listing.value = result
  } catch (cause) {
    if (request !== listingVersion) return
    error.value = cause instanceof Error ? cause.message : t('fileBrowser.loadFailed')
    listing.value = null
  } finally {
    if (request === listingVersion) loading.value = false
  }
}

/** 进入指定目录。 */
function enter(target: string): void {
  path.value = target
  void load()
}

/**
 * 跳到输入框里的路径。
 *
 * ## 为什么需要它
 * 目录过大时后端只返回**按名称排序的前一段**——用户可能看不到想去的子目录
 * （比如 `/var`）。没有直达手段的话，被截断掉的那部分就永远够不着，
 * 「截断」就从「少显示一些」变成了「看不到」。
 */
function jumpTo(): void {
  const target = pathInput.value.trim()

  if (!target) {
    return
  }

  enter(target.startsWith('/') ? target : `/${target}`)
}

/** 打开条目：目录进入，文件下载。 */
function activate(entry: FileEntry): void {
  if (entry.kind === 'directory') {
    enter(entry.path)
    return
  }

  void download(entry)
}

/** 下载单个文件。 */
async function download(entry: FileEntry): Promise<void> {
  if (entry.kind === 'directory') {
    return
  }

  const version = targetVersion
  downloading.value = entry.path

  try {
    const blob =
      props.kind === 'container'
        ? await downloadContainerFile(props.hostId, props.target, entry.path)
        : await downloadVolumeFile(props.hostId, props.target, entry.path)

    if (version === targetVersion) saveBlob(blob, entry.name)
  } catch {
    // The API interceptor reports download failures.
  } finally {
    if (version === targetVersion && downloading.value === entry.path) downloading.value = null
  }
}

/** 打开系统文件选择框。 */
function pickFile(): void {
  if (uploading.value || props.allowWrite === false) return
  uploadPath = currentPath.value
  fileInput.value?.click()
}

/** 选中文件后立即上传（同名覆盖由提示先说明，不再二次弹窗）。 */
async function onFileSelected(event: Event): Promise<void> {
  const input = event.target as HTMLInputElement
  const file = input.files?.[0]

  // 清空 value：否则选中同一个文件第二次不会触发 change
  input.value = ''

  const destination = uploadPath
  uploadPath = undefined
  if (!file || destination === undefined || uploading.value || props.allowWrite === false) return

  const version = targetVersion
  uploading.value = true
  uploadError.value = null
  uploadPercent.value = 0
  uploadName.value = file.name

  function onProgress(percent: number | null): void {
    if (version === targetVersion) uploadPercent.value = percent
  }

  try {
    if (props.kind === 'container') {
      await writeContainerFile(props.hostId, props.target, destination, file, onProgress)
    } else {
      await writeVolumeFile(props.hostId, props.target, destination, file, onProgress)
    }

    if (version !== targetVersion) return
    ElMessage.success(t('fileBrowser.uploadSucceeded', { name: file.name }))
    if (currentPath.value === destination) await load()
  } catch (failure) {
    if (version === targetVersion) {
      uploadError.value = failure instanceof Error ? failure.message : String(failure)
    }
  } finally {
    if (version === targetVersion) {
      uploading.value = false
      uploadPercent.value = null
      uploadName.value = null
    }
  }
}

/** 条目类型文案（显式映射，不在模板里拼 i18n key）。 */
const KIND_LABELS: Record<FileEntryKind, string> = {
  directory: 'fileBrowser.kind.directory',
  file: 'fileBrowser.kind.file',
  symlink: 'fileBrowser.kind.symlink',
  other: 'fileBrowser.kind.other'
}

/** 条目类型文案。 */
function kindLabel(kind: FileEntryKind): string {
  return t(KIND_LABELS[kind] ?? 'fileBrowser.kind.other')
}

/** 条目可用的人性化大小（目录不给大小——Docker 不报，写 0 会被读成「空目录」）。 */
function sizeLabel(entry: FileEntry): string {
  if (entry.kind === 'directory') {
    return '—'
  }

  return formatBytes(entry.sizeBytes)
}

/** 字节数 → 可读大小。 */
function formatBytes(bytes: number): string {
  if (bytes < 1024) {
    return `${bytes} B`
  }

  const units = ['KB', 'MB', 'GB', 'TB']
  let value = bytes / 1024
  let index = 0

  while (value >= 1024 && index < units.length - 1) {
    value /= 1024
    index += 1
  }

  return `${value.toFixed(value >= 10 ? 0 : 1)} ${units[index]}`
}
</script>

<template>
  <div class="flex flex-col gap-3">
    <!-- 工具条：面包屑在左（路径永远是最重要的上下文），操作在右。 -->
    <div v-if="mobile" class="flex flex-col gap-2">
      <!--
        手机：路径条。
        ⚠️ 路径只做**局部横向滚动**——一条深路径若撑开整页，
        用户会以为整个界面坏了（零页面级横向溢出是硬验收项）。
        右侧的渐隐提示「还能往右滑」。
      -->
      <div class="file-pathbar">
        <button
          type="button"
          class="file-up"
          :aria-label="t('fileBrowser.up')"
          :disabled="!parentPath"
          @click="parentPath && enter(parentPath)"
        >
          <span class="i-carbon-arrow-up" aria-hidden="true" />
        </button>

        <div
          ref="pathRef"
          class="file-path"
          :class="{ 'file-path--overflow': pathOverflow }"
          tabindex="0"
          @scroll="updatePathOverflow"
        >
          {{ currentPath }}
        </div>

        <el-button
          class="!h-11 shrink-0"
          :disabled="allowWrite === false"
          :loading="uploading"
          @click="pickFile"
        >
          {{ t('fileBrowser.upload') }}
        </el-button>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <el-button class="!min-h-11" :loading="loading" @click="load">
          {{ t('fileBrowser.refresh') }}
        </el-button>
        <span v-if="allowWrite === false" class="text-xs text-content-muted">
          {{ t('fileBrowser.writeDisabled') }}
        </span>
      </div>
    </div>
    <div v-else class="flex flex-wrap items-center justify-between gap-3">
      <div class="flex min-w-0 flex-wrap items-center gap-1 text-sm">
        <el-button
          text
          size="small"
          :class="['!px-1', { 'text-content-muted': !parentPath }]"
          :disabled="!parentPath"
          :title="t('fileBrowser.up')"
          @click="parentPath && enter(parentPath)"
        >
          <span class="i-carbon-arrow-up" aria-hidden="true" />
        </el-button>

        <button
          type="button"
          class="rounded px-1 hover:bg-surface-hover"
          :class="currentPath === '/' ? 'font-medium' : 'text-content-muted'"
          @click="enter('/')"
        >
          {{ t('fileBrowser.root') }}
        </button>

        <template v-for="crumb in crumbs" :key="crumb.path">
          <span class="text-content-muted">/</span>
          <button
            type="button"
            class="rounded px-1 hover:bg-surface-hover"
            :class="crumb.path === currentPath ? 'font-medium' : 'text-content-muted'"
            @click="enter(crumb.path)"
          >
            {{ crumb.label }}
          </button>
        </template>
      </div>

      <div class="flex items-center gap-2">
        <span v-if="uploading" class="text-xs text-content-muted">
          {{
            uploadPercent == null
              ? t('fileBrowser.uploadDialog.hint')
              : t('fileBrowser.uploadDialog.progress', { progress: uploadPercent })
          }}
        </span>

        <el-button size="small" :loading="loading" @click="load">
          {{ t('fileBrowser.refresh') }}
        </el-button>

        <el-tooltip
          v-if="allowWrite === false"
          :content="t('fileBrowser.writeDisabled')"
          placement="top"
        >
          <span>
            <el-button size="small" disabled>
              {{ t('fileBrowser.upload') }}
            </el-button>
          </span>
        </el-tooltip>
        <el-button v-else size="small" :loading="uploading" @click="pickFile">
          {{ t('fileBrowser.upload') }}
        </el-button>

      </div>
    </div>

    <input ref="fileInput" type="file" class="hidden" @change="onFileSelected" />

    <!-- 上传失败：手机给一条可重试的横幅，桌面给红框。 -->
    <div v-if="uploadError && !mobile" class="rounded border border-danger/40 bg-danger/5 p-3 text-sm">
      {{ uploadError }}
      <el-button class="!min-h-11" @click="pickFile">{{ t('common.retry') }}</el-button>
    </div>

    <div v-if="uploadError && mobile" class="file-transfer-error" role="alert">
      <span class="i-carbon-warning-alt shrink-0" aria-hidden="true" />
      <p class="min-w-0 flex-1 text-sm">{{ uploadError }}</p>
      <el-button class="!min-h-11 shrink-0" @click="pickFile">
        {{ t('fileBrowser.reselectFile') }}
      </el-button>
    </div>

    <!--
      截断提示：必须显眼，否则用户会以为目录里就这么多东西。
      附带路径跳转框——目录过大时后端只返回「按名称排序的前一段」，
      没有直达手段的话，被截断掉的那部分永远够不着。
    -->
    <el-alert v-if="listing?.truncated" type="warning" :closable="false" show-icon>
      <template #title>{{ t('fileBrowser.truncated') }}</template>
      <!--
        ⚠️ `is-mobile` 不是装饰，是**手机端分支**的标记：
        跳转框在桌面端也渲染（鼠标操作，24px 高的小控件够用），
        只有手机端要抬到 44px 触控目标 ⇒ 尺寸规则挂在 `.is-mobile` 上。
      -->
      <div class="file-jump flex flex-wrap items-center gap-2" :class="{ 'is-mobile': mobile }">
        <el-input
          v-model="pathInput"
          size="small"
          class="w-72"
          :placeholder="t('fileBrowser.pathPlaceholder')"
          @keyup.enter="jumpTo"
        />
        <el-button size="small" @click="jumpTo">{{ t('fileBrowser.jump') }}</el-button>
      </div>
    </el-alert>

    <el-alert
      v-if="uploading && allowWrite !== false"
      type="info"
      :closable="false"
      show-icon
      :title="t('fileBrowser.overwriteHint')"
    />

    <!-- 手机：上传进度——路径、当前文件与实际进度同时可见。 -->
    <section v-if="mobile && uploading" class="file-transfer">
      <p class="file-transfer-title">
        {{ uploadName }} · {{ t('fileBrowser.uploadDialog.progress', { progress: uploadPercent ?? 0 }) }}
      </p>
      <el-progress :percentage="uploadPercent ?? 0" :stroke-width="6" :show-text="false" />
    </section>

    <!-- 手机：反馈态 + 纵向条目列表。 -->
    <template v-if="mobile">
      <!--
        加载态**只出骨架、不出文案**：一句「加载中…」既占位置又反复闪烁。
        失败态也不显示命中数——请求没成功时「共 0 个」是假的。
      -->
      <MobileStateBlock v-if="loading && !listing" kind="loading" />

      <MobileStateBlock
        v-else-if="error"
        kind="error"
        :description="error"
        :action="retryAction"
      />

      <MobileStateBlock
        v-else-if="entries.length === 0"
        kind="empty"
        :description="t('fileBrowser.empty')"
      />

      <div v-else class="app-card">
        <ul class="m-0 list-none p-0">
          <li
            v-for="entry in entries"
            :key="entry.path"
            class="border-b border-line-subtle last:border-b-0"
          >
            <!--
              整行是一个按钮：点目录进入、点文件下载。
              行高 48px（≥44px 触控目标），长文件名省略而不是把页面撑宽。
            -->
            <button
              type="button"
              class="file-row"
              :disabled="downloading === entry.path"
              :title="entry.path"
              @click="activate(entry)"
            >
              <span
                class="shrink-0 text-base"
                :class="entry.kind === 'directory' ? 'i-carbon-folder' : 'i-carbon-document'"
                aria-hidden="true"
              />
              <span class="min-w-0 flex-1 truncate">{{ entry.name }}</span>
              <span
                v-if="downloading === entry.path"
                class="i-carbon-renew file-row-busy shrink-0"
                aria-hidden="true"
              />
              <span v-else class="shrink-0 text-xs text-content-muted">
                {{ entry.kind === 'directory' ? kindLabel(entry.kind) : sizeLabel(entry) }}
              </span>
              <span
                v-if="entry.kind === 'directory'"
                class="i-carbon-chevron-right shrink-0"
                aria-hidden="true"
              />
            </button>
          </li>
        </ul>
      </div>
    </template>

    <!-- 桌面：失败态或表格。 -->
    <template v-else>
      <div v-if="error" class="rounded border border-danger/40 bg-danger/5 p-3 text-sm">
        {{ error }}
      </div>

      <el-table
        v-else
        v-loading="loading"
        :data="entries"
        empty-text=""
        size="small"
        class="w-full"
        row-key="path"
        @row-dblclick="activate"
      >
        <el-table-column :label="t('fileBrowser.col.name')" min-width="240">
          <template #default="{ row }">
            <button
              type="button"
              class="flex min-w-0 items-center gap-2 text-left"
              :title="row.path"
              @click="activate(row)"
            >
              <span
                class="shrink-0 text-base"
                :class="row.kind === 'directory' ? 'i-carbon-folder' : 'i-carbon-document'"
                aria-hidden="true"
              />
              <span class="truncate">{{ row.name }}</span>
              <span v-if="row.linkTarget" class="shrink-0 text-xs text-content-muted">
                → {{ row.linkTarget }}
              </span>
            </button>
          </template>
        </el-table-column>

        <el-table-column :label="t('fileBrowser.col.kind')" width="110">
          <template #default="{ row }">
            <span class="text-xs text-content-muted">{{ kindLabel(row.kind) }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('fileBrowser.col.size')" width="110" align="right">
          <template #default="{ row }">
            <span class="tabular-nums text-xs">{{ sizeLabel(row) }}</span>
          </template>
        </el-table-column>

        <el-table-column :label="t('fileBrowser.col.modified')" width="180">
          <template #default="{ row }">
            <span class="text-xs text-content-muted">
              {{ row.modifiedAt ? formatDateTime(row.modifiedAt) : '—' }}
            </span>
          </template>
        </el-table-column>

        <!--
          行动作：与容器列表**同一套外观**（`appearance="outlined"`）——
          方形描边图标按钮（28px 见方）。
          列宽 60px：一个 28px 按钮 + EP `.cell` 的左右各 12px 内边距 = 52px，取 60。
          ⚠️ 原先是一个 `el-button text` + `:title`：`title` 只是浏览器原生提示，
          既不是 tooltip 也不是 `aria-label`（读屏读不到），改用组件的 `label`。
        -->
        <el-table-column width="60" align="right">
          <template #default="{ row }">
            <div class="flex items-center justify-end">
              <IconActionButton
                v-if="row.kind !== 'directory'"
                icon="i-carbon-download"
                :label="t('fileBrowser.download')"
                appearance="outlined"
                :loading="downloading === row.path"
                @click="download(row)"
              />
            </div>
          </template>
        </el-table-column>

        <template #empty>
          <!--
            ⚠️ `empty-text=""` 不能省：加载中本插槽渲染为空，
            EP 会**回退到自己的默认文案**「暂无数据」——
            那又是一句「这个目录是空的」，只是换了个说法。
            空串让加载中只留加载遮罩。
            加载中不渲染「这个目录是空的」：
            加载态与空态混在一起时，用户会把「还在读」读成「目录里没有东西」——
            而实测目录过大时后端要读几十秒，正是最容易误判成空目录的时候。
          -->
          <EmptyState
            v-if="!loading"
            compact
            icon="i-carbon-folder"
            :description="t('fileBrowser.empty')"
          />
        </template>
      </el-table>
    </template>
  </div>
</template>

<style scoped>
/*
  手机：路径条。
  ⚠️ 路径**只做局部横向滚动**——它撑不开页面，只在自己那一格内滑。
  右侧渐隐提示「还能往右滑」（与设计稿的 `.pb-path` 一致）。
*/
.file-pathbar {
  display: flex;
  align-items: center;
  gap: 0.5rem;
}

/* 上一级目录：触控目标 44 × 44 */
.file-up {
  display: grid;
  place-items: center;
  width: 44px;
  height: 44px;
  flex: none;
  border: 1px solid var(--border-subtle);
  border-radius: var(--radius-md);
  background: var(--surface-card-hover);
  color: rgb(var(--text-body));
}

.file-up:disabled {
  opacity: 0.5;
}

.file-path {
  flex: 1 1 auto;
  min-width: 0;
  overflow-x: auto;
  white-space: nowrap;
  color: rgb(var(--text-body));
  font-family: var(--font-mono);
  font-size: 0.75rem;
}

/* 右侧渐隐：**只在真的还有内容可滑时**出现——没得滑还渐隐会被读成「文字被切了」 */
.file-path--overflow {
  mask: linear-gradient(to right, #000 calc(100% - 24px), transparent);
  -webkit-mask: linear-gradient(to right, #000 calc(100% - 24px), transparent);
}

/* 条目行：行高 48px（≥44px 触控目标），长文件名省略而不是把页面撑宽 */
.file-row {
  display: flex;
  align-items: center;
  gap: 0.625rem;
  width: 100%;
  min-height: 48px;
  padding-inline: 0.75rem;
  border: 0;
  background: transparent;
  color: rgb(var(--text-body));
  font: inherit;
  text-align: left;
}

/* 正在下载的那一行：只让这一行转圈 */
.file-row-busy {
  animation: file-row-spin 1s linear infinite;
}

@keyframes file-row-spin {
  to {
    transform: rotate(360deg);
  }
}

/* 上传进度：路径、文件名与实际进度同时可见 */
.file-transfer {
  display: grid;
  gap: 0.375rem;
  padding: 0.625rem 0.75rem;
  border-radius: var(--radius-md);
  background: var(--surface-card);
  box-shadow: inset 0 0 0 1px var(--border-subtle);
}

.file-transfer-title {
  margin: 0;
  overflow: hidden;
  color: rgb(var(--text-body));
  font-size: 0.8125rem;
  text-overflow: ellipsis;
  white-space: nowrap;
}

/* 上传失败：当前目录保持原位，用户可以重新选择文件 */
.file-transfer-error {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  padding: 0.625rem 0.75rem;
  border-radius: var(--radius-md);
  background: rgb(var(--status-down) / 0.06);
  box-shadow: inset 0 0 0 1px rgb(var(--status-down) / 0.25);
  color: rgb(var(--text-body));
}

/*
  手机：截断提示里的「跳转」框（0.20.0 移动端触控目标修复）。

  ## 为什么这一处要单独抬
  这一段在**桌面端也渲染**，而桌面端是鼠标操作 ⇒ EP 的 `size="small"`
  （输入框 24px、按钮 24px 高）在桌面上完全够用。
  但手机上是手指点：24px 高的「跳转」按钮是条扁条，点不准。

  同页的「上传 / 刷新 / 返回」早就是 44px ⇒ 这三处是**漏改**，不是设计取舍。

  ## 为什么用 `.is-mobile` 而不是再写一份媒体查询
  「是不是手机」已经由 JS 用同一个媒体查询（`utils/mobile-breakpoint.ts`）判过了
  （本组件的 `mobile`）。在这里再写一份媒体查询，就多出一处可能漂移的副本，
  而漂移的后果是「手机壳配桌面尺寸」。

  ## 为什么改的是 `.el-input__wrapper` 而不是 `<input>`
  仓库的触控目标尺子（`scripts/mobile-touch-rules.mjs`）规定：
  `el-input__inner` 要**改量其可交互祖先** `.el-input__wrapper`
  ——用户手指点的是外层包装器，`<input>` 本身只有 22px 高，量它没有意义。
*/
.file-jump.is-mobile :deep(.el-input__wrapper) {
  min-height: 44px;
}

.file-jump.is-mobile :deep(.el-button) {
  min-height: 44px;
}
</style>
