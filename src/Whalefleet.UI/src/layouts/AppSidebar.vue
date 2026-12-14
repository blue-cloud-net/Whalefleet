<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import SidebarNav from '@/layouts/SidebarNav.vue'

/**
 * 侧边栏容器：桌面端固定侧栏 + 移动端抽屉。
 *
 * 同一套菜单（`SidebarNav`）在两处复用，容器只负责断点、宽度与抽屉开关——
 * 菜单内容与"用哪套菜单"的判断都留在 `SidebarNav` 里。
 */

withDefaults(defineProps<{ collapsed?: boolean }>(), { collapsed: false })

/** 移动端抽屉开关（由顶栏的菜单按钮控制） */
const drawerOpen = defineModel<boolean>('drawerOpen', { default: false })

const { t } = useI18n()
</script>

<template>
  <!-- ===== 桌面端侧边栏（lg 及以上） ===== -->
  <!--
    ⚠️ `sticky top-[var(--header-h)]` + `h-[calc(100vh-var(--header-h))]` 是**功能必需**，不是装饰：

    根布局是 `min-h-screen flex flex-col`——高度是「至少一屏」，不是「恰好一屏」。
    内容比一屏高时，整条高度链就变成内容高度，于是滚的是**文档**而不是 `main`；
    侧栏作为普通 flex 子项跟着文档一起滚上去，`nav` 里那句 `overflow-y-auto`
    根本轮不到生效（它的高度也是内容撑的）。

    钉住它需要三件一起：
      ① `sticky top-[var(--header-h)]`——贴在顶栏下面；
      ② `h-[calc(100vh-var(--header-h))]`——给出**确定**高度，`nav` 的 `flex-1 overflow-y-auto`
         才有意义（菜单比视口长时自己滚，而不是把整个文档撑高）；
      ③ `self-start`——不写它的话，flex 的 `align-items: stretch` 会先把交叉轴尺寸
         拉满，显式高度在某些情况下被压掉。

    ⚠️ **两处都引用令牌**：顶栏高度在 `main.css` 里只有一个来源，
    侧栏不再持有第二份拷贝（此前是「吸顶偏移 16」与「高度 100vh 减 4rem」两份写死的值）。
    侧栏高度还要减掉底部状态栏（lg+ 常驻），这条算式写在 `--sidebar-h` 令牌里。

    ⚠️ 这里敢用 `100vh` 而不必提防移动端地址栏：本元素是 `hidden lg:flex`，
    只在小屏以上出现，而桌面浏览器的地址栏不会伸缩。
  -->
  <aside
    class="hidden lg:flex flex-col shrink-0 self-start sticky top-[var(--header-h)] h-[var(--sidebar-h)] border-r border-line-subtle bg-surface-card transition-[width] duration-200 ease-out"
    :class="collapsed ? 'w-16' : 'w-50'"
  >
    <nav class="flex-1 p-2 space-y-0.5 overflow-y-auto">
      <SidebarNav :collapsed="collapsed" variant="desktop" />
    </nav>

    <!--
      ⚠️ **这里不再有主机状态卡**（主机性能展示改造 · 第一阶段）。
      原先左下角那张卡放的是「运行数 / 核数 / 内存上限」，而它有两个致命问题：
      ① 侧栏可以折叠成图标条，卡随之消失——「切到容器列表看一眼 CPU」就做不到了；
      ② 内存那一栏是**静态上限**（Docker `/info` 只给 `MemTotal`），却长得像「当前占用」。

      宿主机性能改由**底部固定页脚**承担（`AppStatusBar`）：它恒在视口底部，
      且显示的是 Agent 采集的**真实**占用。侧栏保留「概览」「状态」两个入口。
    -->

    <!-- 折叠态底部的展开提示 -->
    <div v-if="collapsed" class="p-2 border-t border-line-subtle text-center">
      <span class="text-[10px] text-content-faint">{{ t('common.sidebar') }}</span>
    </div>
  </aside>

  <!-- ===== 移动端抽屉（lg 以下，永不折叠） ===== -->
  <el-drawer v-model="drawerOpen" direction="ltr" :size="260" :with-header="false">
    <nav class="flex flex-col gap-1">
      <SidebarNav variant="drawer" />
    </nav>
  </el-drawer>
</template>
