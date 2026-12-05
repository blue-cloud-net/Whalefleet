<script setup lang="ts">
import { siteName } from '@/composables/useSiteName'
import { computed, onBeforeUnmount, provide, reactive, ref, shallowRef, watch } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { resourceBreadcrumbKey, type ResourceBreadcrumb } from '@/composables/useResourceBreadcrumb'
import { useTheme } from '@/composables/useTheme'
import { useShortcuts } from '@/composables/useShortcuts'
import { requestCreateContainer, requestPullImage } from '@/composables/useActionBus'
import { useHostMetricsStore } from '@/stores/host-metrics'
import { shouldUseMock } from '@/mocks/switch'
import MobileNavigation from '@/layouts/MobileNavigation.vue'
import { mobileBottomBarHiders } from '@/composables/useHideMobileBottomBar'
import { useMobileLayout } from '@/composables/useMobileLayout'
import { useAuthStore } from '@/stores/auth'
import { useHostStore } from '@/stores/host'
import { mobileResourceParent, rememberMobileHost } from '@/utils/mobile-navigation'
import AppBreadcrumb from '@/layouts/AppBreadcrumb.vue'
import AppSidebar from '@/layouts/AppSidebar.vue'
import AppStatusBar from '@/layouts/AppStatusBar.vue'
import UserMenu from '@/layouts/UserMenu.vue'
import CommandPalette from '@/components/common/CommandPalette.vue'
import ShortcutHelpDialog from '@/components/common/ShortcutHelpDialog.vue'
import ThemeSwitcher from '@/components/common/ThemeSwitcher.vue'
import MockBadge from '@/components/common/MockBadge.vue'
import NotificationBell from '@/components/common/NotificationBell.vue'
import BrandMark from '@/components/common/BrandMark.vue'
import HostSelector from '@/components/business/HostSelector.vue'

/**
 * 应用外壳：顶栏 + 侧边栏 + 内容区。
 *
 * 三块各自是独立组件（都在 `layouts/` 下）：顶栏里的面包屑与用户菜单、侧边栏及其菜单内容
 * 自成一体。本文件只负责把它们摆到位置，并处理布局级状态（移动端抽屉开关、内容宽度）。
 *
 * **顶栏的「值不值得放在这里」判据**：功能切换得越频繁越该留在视线内（主题 / 侧栏折叠 /
 * 主机切换），一年用几次的一律收进用户菜单（改密、语言、主题色）。
 * 早期版本把语言 + 主题模式 + 主题色三个控件并排挂在右侧，顶栏右半边读起来像一排图标；
 * 现在右侧只留「主机切换 + 用户头像」两件真正需要反复点的东西。
 */

provide(resourceBreadcrumbKey, shallowRef<ResourceBreadcrumb | null>(null))

const route = useRoute()
const router = useRouter()
const { t } = useI18n()
const { sidebarCollapsed, toggleSidebar } = useTheme()

const isMobile = useMobileLayout()
const bottomBarHiders = reactive(new Set<symbol>())
provide(mobileBottomBarHiders, bottomBarHiders)
const auth = useAuthStore()
const hosts = useHostStore()
watch(
  [() => auth.user?.id, () => route.params.hostId, () => [...hosts.hosts, ...hosts.navigationHosts], isMobile],
  ([userId, hostId, authorized, mobile], previous) => {
    if (previous?.[0] && previous[0] !== userId) rememberMobileHost()
    if (mobile && typeof hostId === 'string' && authorized.some((host) => host.id === hostId)) {
      rememberMobileHost(userId, hostId)
    }
  },
  { immediate: true }
)


/** 移动端抽屉开关（顶栏的菜单按钮打开，由侧边栏组件消费） */
const drawerOpen = ref(false)

/** 当前是否处于主机作用域（`route.meta.scope === 'host'`）。 */
const isHostScope = computed(() => route.meta.scope === 'host')

/**
 * 是否有可用的主机上下文。
 *
 * 主机作用域的路由都带 `:hostId`，缺参数会让 vue-router 抛
 * "Missing required param"（白屏级别）。快捷键与命令面板因此都先问这个函数，
 * 在全局作用域下干脆不注册 / 不列出，而不是注册完再靠守卫弹回总览。
 */
const hasHostContext = computed(() => isHostScope.value && route.params.hostId !== undefined)

/**
 * 是否是 Mac —— 只为按键提示文案。
 *
 * 用 `navigator.platform` 而不是 `userAgent`：UA 在 iPad 桌面模式下会声称自己是
 * Mac，而那台设备接的是实体键盘，显示 ⌘K 才是对的，因此这个判断反而正好合适。
 */
const isMac = /Mac|iP(hone|ad|od)/.test(
  typeof navigator === 'undefined' ? '' : navigator.platform
)

const paletteVisible = ref(false)
const shortcutsVisible = ref(false)

/**
 * 宿主机指标的**单一查询链**（主机性能展示改造 · 第一阶段）。
 *
 * 为什么由外壳驱动：页脚跨页面常驻，而概览页与状态页是路由组件（进出即销毁）。
 * 若由页面各自发起，同一台主机上会同时存在三条查询链。
 * 外壳的寿命正好覆盖「主机作用域」——进入主机就开，离开就关。
 */
const hostMetrics = useHostMetricsStore()

/**
 * 当前是否处于主机作用域（`route.meta.scope === 'host'`）。
 *
 * 已在上面定义；这里另取一份带主机 id 的，供指标查询链使用。
 */
const scopedHostId = computed(() =>
  isHostScope.value && route.params.hostId !== undefined ? String(route.params.hostId) : ''
)

/**
 * 进入主机 → 立即查询并开始 15 秒刷新；离开主机 → 取消请求并清空。
 *
 * ⚠️ `immediate: true`：深链直接落在主机页时，watcher 的首次触发必须立刻发生——
 * 否则首屏要等下一次导航才开始轮询。
 */
watch(
  scopedHostId,
  (id) => {
    if (id) {
      hostMetrics.start(id)
      return
    }

    hostMetrics.stop()
  },
  { immediate: true }
)

// 外壳卸载（登出 / 应用关闭）时停掉轮询，别让定时器留在后台
onBeforeUnmount(() => {
  hostMetrics.stop()
})

/** 快捷键注册。返回的 rows 供帮助弹窗渲染——两者共用同一份注册表。 */
const { rows: shortcutRows } = useShortcuts({
  hasHostContext: () => hasHostContext.value,
  openCommandPalette: () => {
    paletteVisible.value = true
  },
  showHelp: () => {
    shortcutsVisible.value = true
  },
  toggleSidebar
})

/**
 * 命令面板的动作回调。
 *
 * 「创建容器 / 拉取镜像」通过动作总线转给当前页面的对话框（对话框开关仍是各视图的局部状态），
 * 这样命令面板不需要知道任何视图的实现细节。
 */
const paletteActions = {
  createContainer: requestCreateContainer,
  pullImage: requestPullImage,
  showShortcuts: () => {
    shortcutsVisible.value = true
  },
  toggleSidebar
}

/**
 * mock 是否开启。
 *
 * 用 `import.meta.env.DEV` 门控，生产构建下整段与 MockBadge 一起被摇掉。
 */
const mockEnabled = import.meta.env.DEV && shouldUseMock()

/**
 * 内容区宽度。
 *
 * 默认全宽（`app-page` 自带的 `max-w-[1600px]`）——表格类页面列多，
 * 收窄到 6xl 会让「名称 / 镜像 / 端口」同时挤到换行，反而更窄。
 *
 * 只有 `meta.narrow` 的页才收窄到 `max-w-6xl`：它们是详情 / 日志页，
 * 正文是一行行长文本（环境变量、连接串、日志），1600px 的行宽眼睛要横跨整个屏幕才对得上行尾。
 * 做成**默认宽、按需窄**而非反过来，是为了新增列表页时不必记得挂标记——
 * 忘了的后果是多出一段空行，而反过来则是表格被挤到换行。
 */
const contentWidth = computed(() => (route.meta.narrow === true ? 'max-w-6xl' : ''))
const pageKey = computed(() => mobileResourceParent(route.name) === 'host-containers'
  ? JSON.stringify([route.params.hostId, route.params.id])
  : route.path)


// 路由切换时关闭移动端抽屉
watch(
  () => route.path,
  () => {
    drawerOpen.value = false
  }
)

function goOverview() {
  router.push({ name: 'overview' })
}
</script>

<template>
  <div
    class="min-h-screen flex flex-col bg-surface-page"
    :class="{ 'statusbar-hidden': scopedHostId === '', 'mobile-shell': isMobile }"
  >
    <MobileNavigation v-if="isMobile" placement="header" />
    <!--
      ===== 顶栏 56px（`--header-h`）：毛玻璃 + 细下边线，滚动时内容从下方穿过 =====

      ⚠️ **高度不写死**：用 `h-[var(--header-h)]` 引用令牌。
      此前这里是写死的 16（Tailwind 的 4rem），而侧栏的吸顶偏移与高度又是同一高度的两份拷贝——
      三处硬编码意味着「改顶栏高度」必须记得改三处，漏一处就错位 8px，
      而且症状是「侧栏比顶栏高一点」，很难立刻联想到是高度不同步。
      现在唯一来源是 `main.css` 的 `--header-h`（密度档：4rem → 3.5rem）。

      布局用 **左中右三列网格**（`1fr auto 1fr`）而不是「左 + flex-1 撑开 + 右」。
      命令面板是全站唯一的全局搜索入口，把它放在正中，两侧内容再多也不会把它挤偏；
      `auto` 列的宽度由按钮自身决定，两侧 `1fr` 等宽 → 中列始终落在视觉中线。
      `overflow-hidden` 是必要的：面包屑是 `whitespace-nowrap` 的，长主机名
      不裁剪的话会顶开中列，「居中」在那一刻就失效了。

      ## ⚠️ 窄屏为什么必须是两列（`grid-cols-[1fr_auto]`）
      中列的命令面板是 `hidden sm:flex`——窄屏下它是 `display:none`。
      而 **CSS Grid 里 `display:none` 的元素根本不参与布局**：
      三个子元素只剩两个时，自动放置会把右列塞进**第 2 列（`auto`）**，
      第 3 列（`1fr`）空着——于是「三列等分」变成了「左列 1fr + 右列自适应 + 右侧空一列」。

      实测（390px 视口）：可用宽 366px，右列内容 104px → 剩下的 262px 被两个 `1fr` 平分，
      左列只拿到 131px。品牌区（汉堡 32 + Logo 24 + 间距）先吃掉 72px，
      留给「Whalefleet」的只剩 59px —— 标题被截成「Wha」，
      而右边还空着一大片。**看起来像「品牌名被挤没了」，实际是网格自己错位了。**

      窄屏改成两列（`1fr auto`）：左列拿走全部剩余宽度，右列按内容自适应贴右，
      品牌名完整显示。宽屏再切回三列（`sm:grid-cols-[1fr_auto_1fr]`）。
    -->
    <!--
      ⚠️ **手机端用 `v-if` 而不是 `v-show`**：`v-show` 只切 `display`，
      桌面顶栏（连同里面的主机选择器 / 铃铃 / 用户菜单）会**继续留在 DOM 里**——
      它们各自的挂载副作用（订阅、轮询）也跟着继续跑，而手机上这些控件一个都用不上；
      留在 DOM 里的顶栏还会让「这一页到底有几个页头」永远算不准：
      容器详情页自己的页头 + 这条看不见的顶栏 ⇒ 计数是 2 不是 1。
      桌面顶栏与手机壳是**两套壳**，不是同一套的两种样式。
    -->
    <header
      v-if="!isMobile"
      class="h-[var(--header-h)] shrink-0 sticky top-0 z-20 grid grid-cols-[1fr_auto] sm:grid-cols-[1fr_auto_1fr] items-center gap-2 px-3 sm:px-4 bg-surface-card/80 backdrop-blur-md backdrop-saturate-150 border-b border-line-subtle"
    >
      <!-- 左列：品牌区 + 面包屑 -->
      <div class="col-start-1 row-start-1 flex items-center gap-2 min-w-0 overflow-hidden">
        <!--
          品牌区：折叠按钮 / 汉堡 / Logo / 标题 合成一组。

          **组内用 `gap-3`（12px）而不是 `gap-2`**：这个 12px 不是随手挑的，而是为了
          让面包屑前那道竖线正好落在**侧边栏的右边框**上，形成一条贯穿顶栏与侧栏的直线。
          实测坐标（侧边栏展开 = `w-50` = 200px）：
            折叠按钮 16–48 → `gap-2` 时竖线在 196px，差 4px 对不齐；
            改成 `gap-3` 后 Logo 整体右移 4px，竖线正好落在 200px。
          产品名 `app.title` 中英文都是 `Whalefleet`（定长），所以这条对齐不会被 i18n 撑歪。
          ⚠️ 若日后产品名改长或侧边栏宽度调整，这里要重新量一次——这条竖线没有约束在代码里。

          ⚠️ 窄屏允许这组被压缩（`mobile:shrink mobile:min-w-0`）：
          整组是 `shrink-0` 时，它的宽度恒等于内容宽——标题再长也不会触发
          `app-truncate` 的省略号，而是被左列的 `overflow-hidden` **硬切一刀**
          （截图中「Whalefleet」变成「Wha」，断口齐齐的，没有省略号）。
          允许压缩后，超长时是「Whalefle…」这种带省略号的优雅降级。
        -->
        <div class="flex items-center gap-2.5 shrink-0 mobile:shrink mobile:min-w-0">
          <!-- 移动端：打开侧边栏抽屉 -->
          <el-button
            text
            class="lg:!hidden !w-8 !h-8 !p-0 rounded-md"
            :aria-label="t('common.menu')"
            @click="drawerOpen = true"
          >
            <span class="i-carbon-menu text-xl leading-none" />
          </el-button>

          <!-- 侧栏折叠/展开：图标表达「点击后将发生的动作」 -->
          <!-- 折叠时显示 open(← 面板向左展开)，展开时显示 close(→ 面板向右收起) -->
          <!--
            `!ml-0` 是必需的，不是微调：Element Plus 有 `.el-button + .el-button { margin-left: 12px }`，
            而上一行的汉堡按钮在桌面端是 `display: none` —— **`display:none` 不会让 `+` 选择器失效**，
            它仍在 DOM 里、仍是前一个兄弟，于是折叠按钮白拿 12px 左边距（实测 left=28，
            比顶栏 16px 内边距还右 12px）。不抵消它，按钮就永远对不齐顶栏左缘。
            用 `!ml-0` 而不是负边距：负值会连移动端的汉堡按钮一起拽走。
          -->
          <el-button
            text
            class="!hidden lg:!inline-flex !w-8 !h-8 !p-0 !ml-0 rounded-md"
            :aria-label="t('common.sidebar')"
            @click="toggleSidebar"
          >
            <span
              class="text-xl leading-none transition-transform duration-200"
              :class="sidebarCollapsed ? 'i-carbon-side-panel-open' : 'i-carbon-side-panel-close'"
            />
          </el-button>

          <!-- Logo / 标题（点击回全局总览） -->
          <!--
            品牌位用 `BrandMark` 组件（I-3 蓝色渐变徽章）。
            ⚠️ 这里的 `i-carbon-cube` **不是**资源图标，而是产品图标——2026-12 才换成品牌标。
            资源位（容器 / 镜像 / 卷 / 网络）的 `i-carbon-cube` 一律保持不变，
            换品牌时别误伤（守卫见 tests/brand-mark.spec.ts）。

            `-ml-1` 已去掉：它原本用来抵消自身 `px-1.5` 的内边距，让立方体贴齐顶栏左缘，
            但折叠按钮改成 32×32 方形后，这个负边距会啃掉组内间距——
            实测两个按钮的盒子重叠了 2px（折叠 28–60 / Logo 58–190），
            看上去就是「折叠按钮紧贴产品图标」。改由组内 `gap-2` 负责间距。
          -->
          <button
            class="flex items-center gap-2 min-w-0 group rounded-md px-1.5 py-1 transition-colors hover:bg-surface-hover"
            @click="goOverview"
          >
            <BrandMark
              :size="24"
              class="shrink-0 transition-transform duration-300 group-hover:scale-110"
            />
            <span
              class="font-semibold tracking-tight text-content-strong transition-colors group-hover:text-brand-600 dark:group-hover:text-brand-400 app-truncate"
            >
              {{ siteName }}
            </span>
          </button>
        </div>

        <!--
          面包屑：与品牌区之间用竖线分隔，弱化处理不抢主标题。

          ⚠️ **`lg` 起才显示**（不是 `sm`）：EP 的 `.el-breadcrumb` 是 `flex-wrap: wrap`，
          容器一窄它就把每一段竖着摞起来（「总览 / local / 数据卷」变成三行），
          在顶栏里看起来像渲染坏了。
          而 640–1023 这一段本来就放不下：左列只分到
          `(屏宽 - 内边距 - 命令面板 256px) / 2`，减去品牌区后留给面包屑的不足 90px。
          `lg`（1024px）起侧栏同时展开、列位够宽，面包屑才能单行显示。
          窄屏与平板的信息缺口由**页面标题 + 顶部主机选择器**补上。
        -->
        <span
          class="hidden lg:flex items-center pl-3 border-l border-line-subtle min-w-0 overflow-hidden"
        >
          <AppBreadcrumb />
        </span>
      </div>

      <!--
        中列：命令面板入口。刻意在顶栏留一个可见按钮而不只靠 Ctrl+K：
        快捷键是「已经知道的人才会用」的功能，首次用户没有任何路径发现它。
        按钮上的 ⌘K / Ctrl K 提示同时起到「教学」作用。
        放在正中还有个副作用上的好处——它是全站唯一与「当前在哪台机器」无关的操作，
        居中让它读起来像一个全局搜索框，而不是某个页面的工具条按钮。

        `w-64 sm:w-64 xl:w-96` 而不是定宽：定宽在窄屏会挤掉两侧控件，
        而搜索框「宽一点更好用」——这是唯一一个值得多占地方的地方。
        ⚠️ `sm` 段刻意不再加宽（保持 256px）：640px 视口下三列平分，
        中列每多占 64px，两侧就各少 32px，左列要同时装品牌名与面包屑，
        挤到 640px 时「Whalefleet」就会重新被截断。
      -->
      <button
        class="col-start-2 row-start-1 hidden sm:flex items-center gap-2 w-64 xl:w-96 rounded-md border border-line-subtle bg-surface-sunken px-3 py-1.5 text-xs text-content-faint hover:bg-surface-hover hover:border-line-strong transition-colors"
        :aria-label="t('command.placeholder')"
        @click="paletteVisible = true"
      >
        <span class="i-carbon-search shrink-0" />
        <span class="app-truncate">{{ t('command.trigger') }}</span>
        <kbd class="app-kbd ml-auto shrink-0">{{ isMac ? '⌘K' : 'Ctrl K' }}</kbd>
      </button>

      <!--
        右列：主机选择 + 主题切换 + 用户菜单。
        主机选择与主题按钮相邻——两者都是「全局偏好 / 当前上下文」类控件，
        而左侧只回答「我认得这个站、我在这台机器的哪个页面」，不混入会被频繁切换的项。
        靠外的是主机：它比主题更常被点到（换机器看的东西和换明暗不在一个频率上）。

        ⚠️ `col-start-2 sm:col-start-3`：窄屏是「左列 1fr + 右列 auto」两列，
        宽屏才是三列。显式指定列位而不是靠自动放置——
        自动放置在「中间那列 display:none」时会把右列塞进第 2 列（见上方注释）。
      -->
      <div class="col-start-2 row-start-1 sm:col-start-3 flex items-center justify-end gap-1 min-w-0">
        <!-- mock 开启时显眼的角标：避免「前端在打假数据却以为是真后端」 -->
        <MockBadge v-if="mockEnabled" />

        <!-- 主机选择：主机作用域显示当前主机，全局作用域显示「选择主机」占位 -->
        <div class="hidden md:flex items-center gap-1 min-w-0">
          <HostSelector />
        </div>

        <ThemeSwitcher />

        <!-- 铃铛：容器异常退出通知（0.5.0）。放在用户菜单之前——
             通知是「需要马上知道」的事，而用户菜单里的都是「主动去设置」的事。 -->
        <NotificationBell />

        <UserMenu />
      </div>
    </header>

    <div class="flex flex-1 min-h-0">
      <AppSidebar v-if="!isMobile" v-model:drawer-open="drawerOpen" :collapsed="sidebarCollapsed" />

      <!-- ===== 内容区 ===== -->
      <!--
        `lg:pb-[var(--statusbar-h)]`：底部状态栏是 fixed 定位，常驻视口底部，
        内容区必须让出这 28px，否则最后一行表格永远压在状态栏底下看不见。
        窄屏没有状态栏（`hidden lg:flex`），因此也不需要这段留白。
      -->
      <main class="app-scroll-area flex-1 min-w-0 overflow-y-auto lg:pb-[var(--statusbar-h)]">
        <div class="app-page" :class="contentWidth">
          <RouterView v-slot="{ Component }">
            <Transition name="app-view" mode="out-in">
              <!--
                key 用 **path 而不是 fullPath**：query 变了不该把整页重新挂载。
                fullPath 会让「改个筛选条件」也走一遍「旧组件离场 → 新组件入场」，
                实测这一趟要 150 ms 上下（`app-view` 过渡的 out-in 等待），
                正好把「筛选后首屏 < 200 ms」的预算吃掉一大半。
                需要按 query 响应的页面自己 watch route.query（容器列表页就这么做）。
              -->
              <component :is="Component" :key="pageKey" />
            </Transition>
          </RouterView>
        </div>
      </main>
    </div>

    <!-- 命令面板与快捷键帮助：挂在 layout 上，全站仅一份 -->
    <CommandPalette
      v-model="paletteVisible"
      :has-host-context="() => hasHostContext"
      :actions="paletteActions"
    />
    <ShortcutHelpDialog v-model="shortcutsVisible" :rows="shortcutRows" />

    <!--
      底部常驻状态栏（lg+）。

      ⚠️ 它是根 flex 列的**最后一个子元素**：根列是 `min-h-screen flex flex-col`，
      内容区 `flex-1 min-h-0` 会自动让出这 28px，**内容区自己滚、底栏不滚**——
      底栏要是跟着内容一起滚走，它就只是一条普通页脚，不再是「状态栏」。
    -->
    <MobileNavigation v-if="isMobile && !bottomBarHiders.size" placement="footer" />
    <AppStatusBar v-if="!isMobile" />
  </div>
</template>

<style scoped>
.mobile-shell {
  min-height: 0;
  height: 100dvh;
  padding-block-start: env(safe-area-inset-top);
  padding-inline: env(safe-area-inset-left) env(safe-area-inset-right);
}

/* 键帽：与 CommandPalette / ShortcutHelpDialog 里的一致，三处各写一遍样式不划算，
   但共用一个 SFC 会让「一个样式」变成一个必须 import 的组件——这里取后者更轻。 */
.app-kbd {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: 1.5rem;
  padding: 0 0.3rem;
  font-family: 'JetBrains Mono', ui-monospace, monospace;
  font-size: 0.68rem;
  line-height: 1.5;
  border-radius: var(--radius-sm);
  border: 1px solid var(--border-subtle);
  background: var(--surface-card);
  color: var(--text-muted);
}
</style>
