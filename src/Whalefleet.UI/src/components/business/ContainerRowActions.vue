<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import IconActionButton from '@/components/common/IconActionButton.vue'
import { rowActionOutlinedClass } from '@/components/common/row-action-style'
import { ICON_BOX_TOKENS } from '@/components/common/icon-box-style'
import { canPerform, isActive } from '@/utils/container-actions'
import type { ContainerRowActionKey } from '@/utils/container-row-actions'
import { TIP_DELAY_MS } from '@/utils/tooltip'
import type { ContainerSummary } from '@/types/api'

/**
 * 容器列表的**行内动作**（0.16.0）。
 *
 * ## 为什么它必须是独立组件，而不是插槽里的一段模板
 * 行动作列是整张表里**最重**的一格：五个 `IconActionButton`（每个自带一个
 * `el-tooltip` → `ElPopper` → floating-ui）+ 一个 `el-dropdown`。
 *
 * 0.16.0 之前这段内容直接写在 `ContainersView` 的 `row-actions` 插槽里，
 * 于是它踩上了 Vue 的两个坑：
 * ① 插槽是**带作用域**的（`FORWARDED`）→ `renderSlot` 给它包一个
 *    `patchFlag = BAIL` 的 Fragment → 该子树的 `optimized` 变成 `false`；
 * ② `optimized = false` 时，`shouldUpdateComponent` 走「手动 render function」
 *    分支：**只要组件带插槽子节点就一律重渲染**（`el-dropdown` 正好带）。
 *
 * 结果是：虚拟列表窗口每动一次，**复用的行里那个下拉菜单也被整个重渲染**
 * （含 floating-ui 的重新定位 → 强制布局）。实测 1000 行连续滚动时，
 * 这一格独占约 28ms/帧——总帧耗时 52ms，其余所有列加起来才 17ms。
 *
 * ## 这个组件怎么把成本降下去
 * 组件**没有插槽子节点**（内容全在它自己的模板里），因此 Vue 的 props 比较
 * 能走到最后：`row` 与 `busy` 都没变 ⇒ **整格跳过**，一行都不重画。
 * 只有真正滚进窗口的新行才会挂载它。
 *
 * ## 职责边界
 * 这里只管**画**：有哪些动作、什么图标、什么时候禁用、文案是什么。
 * 「点了之后做什么」由页面负责（`emit('action', key)`）——
 * 组件不认识页面的路由、对话框与请求。
 */
const props = withDefaults(
  defineProps<{
    /** 这一行的容器。 */
    row: ContainerSummary
    /** 该容器正在执行操作（转圈 / 置灰）。 */
    busy?: boolean
    mobile?: boolean
  }>(),
  { busy: false }
)

const emit = defineEmits<{
  /** 用户点了某个动作；参数是动作标识。 */
  action: [key: ContainerRowActionKey]
}>()

const { t } = useI18n()

/**
 * 「能不能改」与「正在改」是**两件事**，必须分开。
 *
 * ⚠️ 早先这里把两者合成一个 `locked`，于是「正在操作」要转圈、
 * 「没写权限」只要置灰——两种不同的反馈挤在一个标记里，
 * 结果是**只读用户的启停按钮永远在转圈**：转圈的语义是「正在执行」，
 * 而那个容器根本没有可以被执行的操作。
 * 现在：`loading` 只跟「正在执行」走，`disabled` 只跟「没有权限 / 状态不允许」走。
 */
const canWrite = computed(() => props.row.effectivePermissions.includes('container.write'))

/** 没有写权限时的禁用原因（tooltip）。 */
const noPermissionHint = computed(() =>
  canWrite.value ? undefined : t('container.action.disabled.permission')
)

const active = computed(() => isActive(props.row.state))
const paused = computed(() => props.row.state === 'paused')

/**
 * 「更多」触发器的图标盒尺寸（1em 见方）。
 *
 * ⚠️ 与 `IconActionButton` 共用同一份定义（`icon-box-style.ts`）——
 * 同一排按钮的图标必须**一样大**，否则一排里最后一个明显大一圈。
 */
const iconBoxClass = ICON_BOX_TOKENS.join(' ')

/** 平铺在行内的高频动作。 */
interface FlatAction {
  key: ContainerRowActionKey
  /** Carbon 图标类名（`i-carbon-*`）。 */
  icon: string
  label: string
  /** 危险动作（会打断运行 / 会销毁）用红色图标。 */
  tone?: 'default' | 'danger'
  /** 正在执行：按钮转圈。 */
  loading?: boolean
  disabled?: boolean
  /** 禁用原因（tooltip）；不写则用 `label`。 */
  hint?: string
}

/**
 * 四个平铺动作 + 一个「更多」触发器。
 *
 * ## 为什么从六个减到四个（0.16.0）
 * 平铺区要读成一个**按钮组**，而不是一堆散落的图标：
 * 一排 6 个 28px 按钮（168px）加上外边距后**超过行动作列的可用宽度**，
 * 最后一个按钮（删除）会被单元格裁掉一截——看着像渲染坏了。
 * 现在平铺区只留 4 个（112px + 4 个 4px 间隙 = 128px），
 * 低频动作收进「更多」菜单（见 `moreActions`）。
 *
 * ## 为什么「详情」收进菜单而不是留在行内
 * 容器**名本身就是详情入口**（`ContainerListTable` 的名称列可点），
 * 行内再放一个「详情」图标是同一个入口的第二个按钮。
 * 留着会让平铺区多占 32px，却不增加任何能力。
 *
 * ## 顺序即频率
 * 启停 → 重启 → 日志 → 终端 → 删除：前两个是日常操作，日志是排障入口，
 * 删除在最后（危险动作不占最好的位置）。
 */
const flatActions = computed<FlatAction[]>(() => [
  {
    // ⚠️ **已暂停时主按钮是「继续」而不是「停止」**：暂停中的进程收不到 SIGTERM，
    // 点「停止」会先等满超时（默认 10 秒）才 SIGKILL——界面看起来就像卡住了。
    // 而「继续」是那个状态下唯一即时生效的动作。
    key: 'power',
    icon: paused.value ? 'i-carbon-play' : active.value ? 'i-carbon-stop' : 'i-carbon-play',
    label: t(
      paused.value
        ? 'container.action.resume'
        : active.value
          ? 'container.action.stop'
          : 'container.action.start'
    ),
    // ⚠️ **红色 = 「这个动作会打断当前运行」**：运行中按下去是「停止」，
    // 它终止进程、可能丢数据——和「删除」同属一类，图标就该是红的。
    // 「启动 / 继续」不打断任何东西，保持中性色。
    tone: active.value && !paused.value ? 'danger' : 'default',
    loading: props.busy,
    disabled: !canWrite.value,
    hint: noPermissionHint.value
  },
  {
    // 用 restart 而非 renew：renew 是双箭头**对向**环绕，是「刷新 / 同步」的标准符号，
    // 与页面右上角的刷新按钮（也是 renew）撞成同一个形状；restart 的两枚箭头同向，
    // 才读得出「从头再跑一遍」。
    key: 'restart',
    icon: 'i-carbon-restart',
    label: t('container.action.restart'),
    disabled: props.busy || !canWrite.value || paused.value,
    hint: paused.value ? t('container.action.disabled.restart') : noPermissionHint.value
  },
  {
    // 只读动作：日志不写任何状态，因此**不吃写权限这一条**。
    key: 'logs',
    icon: 'i-carbon-document',
    label: t('container.action.logs')
  },
  {
    key: 'terminal',
    icon: 'i-carbon-terminal',
    label: t('container.action.terminal'),
    disabled: props.busy || !canPerform('terminal', props.row.state),
    hint: canPerform('terminal', props.row.state) ? undefined : t('container.action.disabled.terminal')
  },
  {
    key: 'remove',
    icon: 'i-carbon-trash-can',
    label: t('container.action.remove'),
    tone: 'danger',
    disabled: props.busy || !canWrite.value,
    hint: noPermissionHint.value
  }
])

/**
 * 收进「更多」下拉的动作。
 *
 * ## 为什么收进下拉而不是继续平铺图标按钮
 * 平铺下去一行就是十来个图标（操作列要撑到 220px 以上），
 * 而这些多是**低频**操作——「改了配置之后才会想用」。
 * 平铺的代价是：最常用的「启动 / 停止」被挤到离鼠标更远的位置，
 * 且扫视时难区分哪个是可逆的、哪个会重建容器。
 * 收进下拉后，平铺区只留高频与危险操作，而「会重建容器」的那几项
 * 也能在菜单里单独写上警告副标题。
 */
interface MoreAction {
  key: ContainerRowActionKey
  /** Carbon 图标类名（`i-carbon-*`）。 */
  icon: string
  label: string
  /** 副标题：用于把「会重建容器」这类后果直接写在菜单里。 */
  hint?: string
  disabled?: boolean
  /** 在这一项之前画一条分隔线（EP 的 `divided`）。 */
  divided?: boolean
}

const moreActions = computed<MoreAction[]>(() => [
  {
    key: 'detail',
    icon: 'i-carbon-document-view',
    label: t('container.action.detail')
  },
  {
    // 导出（0.14.0）：只读动作，因此不吃「没有写权限」——
    // 只读用户同样该能把自己的容器带走。
    key: 'export',
    icon: 'i-carbon-download',
    label: t('container.action.export')
  },
  {
    key: 'pause',
    icon: 'i-carbon-pause',
    label: t('container.action.pause'),
    disabled: !canWrite.value || !canPerform('pause', props.row.state),
    // 分组线：上面一组是「看一眼」（详情 / 导出），下面开始是「动它」。
    divided: true
  },
  {
    key: 'resume',
    icon: 'i-carbon-play',
    label: t('container.action.resume'),
    disabled: !canWrite.value || !canPerform('resume', props.row.state)
  },
  {
    key: 'kill',
    icon: 'i-carbon-warning',
    label: t('container.action.kill'),
    disabled: !canWrite.value || !canPerform('kill', props.row.state)
  },
  {
    key: 'rename',
    icon: 'i-carbon-text-align-left',
    label: t('container.action.rename'),
    disabled: !canWrite.value
  },
  {
    key: 'update',
    icon: 'i-carbon-settings-adjust',
    label: t('container.action.update'),
    disabled: !canWrite.value
  },
  {
    key: 'duplicate',
    icon: 'i-carbon-copy',
    label: t('container.action.duplicate'),
    disabled: !canWrite.value
  },
  {
    key: 'recreate',
    icon: 'i-carbon-renew',
    label: t('container.action.recreate'),
    // ⚠️ 危险色 + 副标题：它与「追加挂载」一样会**替换**容器，
    // 而菜单里没有二次确认对话框的停留时间，必须一眼看出它不一样。
    hint: t('container.recreate.warning'),
    disabled: !canWrite.value,
    // 分组线：下面三项都会**替换**容器，与上面那组「常规操作」分开。
    divided: true
  },
  {
    key: 'edit',
    icon: 'i-carbon-edit',
    label: t('container.action.edit'),
    hint: t('container.recreate.warning'),
    disabled: !canWrite.value
  },
  {
    key: 'add-volumes',
    icon: 'i-carbon-add-alt',
    label: t('container.action.addVolumes'),
    // ⚠️ 危险色 + 副标题：它是本组里唯一会**替换**容器的操作，
    // 而菜单里没有二次确认对话框的停留时间，必须一眼看出它不一样。
    hint: t('container.addVolumes.warning'),
    disabled: !canWrite.value
  }
])
const mobileActions = computed(() => [
  ...flatActions.value.filter(({ key }) => key !== 'remove'),
  ...moreActions.value.filter(({ key }) => key !== 'detail' && !(key === 'resume' && paused.value)),
  ...flatActions.value.filter(({ key }) => key === 'remove')
].map((action) => {
  const writeAction = !['logs', 'terminal', 'export'].includes(action.key)
  const disabled = action.disabled || (writeAction && props.busy)
  const hint = disabled && writeAction && !canWrite.value
    ? t('container.action.disabled.permission')
    : action.hint
  return { ...action, hint, disabled }
}))
</script>

<template>
  <el-dropdown v-if="mobile" trigger="click" :persistent="false" :max-height="340">
    <button
      type="button"
      class="size-11 shrink-0 rounded-md border border-line-subtle bg-surface-card-hover flex items-center justify-center"
      :aria-label="`${row.name}: ${t('container.action.more')}`"
    >
      <span class="i-carbon-overflow-menu-horizontal" aria-hidden="true" />
    </button>
    <template #dropdown>
      <el-dropdown-menu>
        <el-dropdown-item
          v-for="action in mobileActions"
          :key="action.key"
          :disabled="action.disabled"
          class="!min-h-11"
          @click="emit('action', action.key)"
        >
          <span :class="action.icon" aria-hidden="true" />
          <span class="ml-2 py-1 leading-tight">
            <span class="block">{{ action.label }}</span>
            <small v-if="action.hint" class="block max-w-48 whitespace-normal">{{ action.hint }}</small>
          </span>
        </el-dropdown-item>
      </el-dropdown-menu>
    </template>
  </el-dropdown>
  <template v-else>
  <!--
    ⚠️ 平铺区用 `appearance="outlined"`：一排等大的**方形描边**按钮
    （28px 见方、1px 描边、图标着色）读成一个按钮组，
    比无边框的圆点图标更容易被当成「能点的东西」。
    外观定义见 `row-action-style.ts`（与下面的「更多」触发器共用同一套类名）。
  -->
  <IconActionButton
    v-for="action in flatActions"
    :key="action.key"
    :icon="action.icon"
    :label="action.label"
    :tone="action.tone ?? 'default'"
    :loading="action.loading"
    :disabled="action.disabled"
    :hint="action.hint"
    appearance="outlined"
    @click="emit('action', action.key)"
  />
  <!--
    ⚠️ **下拉的触发器必须是根节点为单一元素的组件**（这里用 `el-button`），
    **不能直接放 `IconActionButton`**。

    原因：EP 的 `el-dropdown` 把默认插槽交给 `ElOnlyChild`，
    它对插槽里的第一个节点 `cloneVNode` 并挂上 **forwardRef 运行时指令**，
    靠指令的 `mounted` 钩子拿到真正的 DOM 元素。
    而 `IconActionButton` 的根是 `el-tooltip`（→ `ElPopper`）——
    **多根的 fragment**。指令挂到组件上会告警
    「Runtime directive used on component with non-element root node」，
    并且**指令不生效** → 下拉拿不到触发元素 → **菜单永远点不开**。
    （与 `el-popover` 的 reference 插槽是同一个坑，见 AGENTS.md 陷阱 49。）

    `el-button` 的根是 `<button>`（单一元素），指令能正常落到 DOM 上。
    tooltip 挂**按钮内部的图标**上，与「显示列」按钮的写法一致。
  -->
  <!--
    ⚠️ `:persistent="false"` 是**性能关键**，不能省。

    `el-dropdown` 的 `persistent` **默认是 `true`**（与 `el-tooltip` 相反）：
    菜单**永远渲染**，关闭时只是被藏起来。于是每一行都常驻十来个
    `el-dropdown-item`——1000 行窗口 14 行就是 **150 多个菜单项组件**，
    外加 14 个活着的 popper。

    活着的 popper 会挂 floating-ui 的 `autoUpdate`：它给**所有可滚动祖先**
    （这里就是表格的滚动容器）注册 scroll 监听，**每次滚动都重新定位一次**
    ⇒ 每帧几百次 `getBoundingClientRect` ⇒ 每次都是**强制布局**
    （DOM 刚被改动过，布局缓存已失效）。

    实测（1000 行、连续滚动）：改之前一帧 417 次强制布局读取、
    帧耗时 52ms；改成 `false` 后菜单只在打开时存在，
    强制布局读取掉到个位数。
  -->
  <el-dropdown trigger="click" :persistent="false">
    <el-button
      :class="rowActionOutlinedClass('default')"
      :aria-label="t('container.action.more')"
      :disabled="props.busy"
    >
      <!--
        ⚠️ **这里的图标必须自己钉成 1em 见方**（`iconBoxClass`）：
        它**不在 `#icon` 插槽里**（外面包着 `el-tooltip`），
        因此没有 EP 的 `.el-icon` 外壳包裹 —— 外壳才是那个「1em 见方」的约束。
        没有它时，1.2em 的 Carbon 图标（19.2px）在 28px 的按钮里会显得
        **比旁边四个图标大一圈**（实测 19.2×19.2 vs 16×19.2），
        一排按钮大小不齐。

        ⚠️ 不能改成 `#icon` 插槽：那样 `el-tooltip` 会被包进 `.el-icon` 里，
        而 tooltip 的根是多根 fragment ⇒ `ElOnlyChild` 拿不到真实 DOM
        ⇒ tooltip 失效（与本文件下方「触发器不能用 IconActionButton」同源）。
      -->
      <el-tooltip
        :content="t('container.action.more')"
        placement="top"
        :show-after="TIP_DELAY_MS"
      >
        <span :class="['i-carbon-overflow-menu-horizontal', iconBoxClass]" />
      </el-tooltip>
    </el-button>
    <template #dropdown>
      <el-dropdown-menu>
        <el-dropdown-item
          v-for="action in moreActions"
          :key="action.key"
          :disabled="action.disabled"
          :divided="action.divided"
          @click="emit('action', action.key)"
        >
          <span :class="action.icon" aria-hidden="true" />
          <span class="ml-2">{{ action.label }}</span>
          <span
            v-if="action.hint"
            class="ml-2 text-xs text-status-warn"
          >{{ action.hint }}</span>
        </el-dropdown-item>
      </el-dropdown-menu>
    </template>
  </el-dropdown>
  </template>
</template>
