# UI 布局规范

> 本文档约束所有 view 组件的视觉、导航与交互约定。从 **0.0.7** 一次性定义，后续所有迭代复用。
> UI 基建：UnoCSS（utility-first）+ Element Plus 2.14+（复杂组件）。详见 [constraints.md](./constraints.md#前端)。

---

## 整体布局（桌面端 ≥1280px）

```mermaid
flowchart TB
    subgraph TopBar["TopBar（64px 固定顶栏）"]
        direction LR
        Logo["Logo"]
        Crumb["面包屑<br/>Home / Containers / nginx"]
        Right["HostSelector ▾ · 通知 🔔 · 用户 ▾"]
    end

    subgraph Body["主体区"]
        direction LR
        Sidebar["Sidebar（200px，可折叠 → 64px）<br/>概览 · 容器 · 镜像 · 数据卷 · 网络<br/>── ADMIN ── 主机 · 用户<br/>[折叠按钮]"]
        Content["Content（带滚动，主内容区）<br/>RouterView"]
    end

    TopBar --> Body
```

---

## 断点

UnoCSS 默认 + 自定义：

| 断点 | 宽度 | 行为 |
|------|------|------|
| `sm` | ≥640px | 侧边栏图标列模式 |
| `md` | ≥768px | 侧边栏图标+文字 |
| `lg` | ≥1024px | 侧边栏完整文字+描述 |
| `xl` | ≥1280px | 默认设计宽度 |
| `2xl` | ≥1536px | 内容区居中、最大宽度限制 |

**当前窄屏实现（<640px）**：
- 顶栏简化为 汉堡 + Logo + 标题 + 主题/通知/用户（命令面板在 `sm` 起才出现在顶栏正中）
- 侧边栏变抽屉式（drawer），默认隐藏
- 面包屑隐藏（`lg` 起才显示，理由见下）
- 列表工具条改两行：筛选独占首行，计数与动作在第二行
- 分页条改两行：翻页居中一行，「总数 + 每页条数」在第二行

### 窄屏布局约定（<640px）

本节记录当前抽屉、顶栏和表格的窄屏实现。采用 0.20.0 手机壳的页面使用下节的底栏与卡片规则。

| 约定 | 理由 |
|------|------|
| **页面级横向溢出必须为 0** | `document.documentElement.scrollWidth` 不得大于 `clientWidth`。移动端横向溢出会让整页可横向拖动，表格随之被拖出视野。表格列宽合计超出视口时由 `el-table` **内部**横向滚动承担，那不是页面溢出 |
| **顶栏窄屏是两列** | 窄屏下中列的命令面板是 `display:none`，而 **CSS Grid 里 `display:none` 的元素不占位**——三列网格 `1fr auto 1fr` 会自动放置错位：右列被塞进 `auto` 列，左列只分到一半宽度，品牌名被截成「Wha」而右边空一大片。窄屏必须改用 `grid-cols-[1fr_auto]`，并给三列**显式** `col-start-*`（不靠自动放置） |
| **分页条的 `layout` 要换掉** | `el-pagination` 的 `layout` 决定**渲染哪些子节点**，CSS 只能藏不能少（藏起来的节点仍在 DOM 里、仍参与布局测量）。宽屏的 `prev, pager, next, jumper, total` 在 390px 下必然溢出，窄屏换成 `prev, pager, next`，页码按钮数同时从 7 压到 5 |
| **需要「少渲染点东西」时才用 JS** | 结构性差异走 `useMediaQuery`（`src/composables/useMediaQuery.ts`）；纯排版差异一律用 CSS 断点。JS 方案首帧必须同步取初值，否则会闪一下宽屏布局 |
| **工具条用 `order-*` + `basis-full` 换行** | 换的是**视觉顺序**，DOM 顺序不变——宽屏（`sm` 以上）这些类不生效，桌面布局不受影响。窄屏第一行是筛选（`basis-full`，搜索框撑满整行），第二行是已选计数与动作 |
| **搜索框在窄屏吃掉剩余宽度** | 统一由 `styles/main.css` 的 `@media (max-width: 639px)` 处理（`flex: 1 1 0%; min-width: 0`），**不要**在每个列表页单独改宽度类。`flex-basis: 0` 会让 flex 布局忽略 `width`，因此调用方写的 `!w-40` 在窄屏自动失效——这正是「搜索框撑满」能只写一处的原因 |
| **可换行的区域一律 `flex-wrap` + `min-w-0`** | `shrink-0` 会让按钮组硬撑出容器边界；`min-w-0` 允许它被压缩到内容宽度以下，元素才能在内部换行 |

> **表格目前仍是 `el-table`，尚未转卡片列表。** 窄屏下的实际行为是：
> 列宽合计超出视口 → `el-table` 内部出现横向滚动（表头与表体同步），**页面本身不横向滚动**。
> 正式手机布局排在 `0.20.0`，见 [移动端设计稿](./v0.20.0/mobile-design.md)。

### 0.20.0 手机布局（计划）

- 手机布局在视口小于 640 CSS px，或主指针为粗指针且宽度小于 1024 CSS px 时启用。「概览 · 资源 · 动态 · 管理」底栏显示在四个入口页、资源列表和动态标签。可滚动内容留出底栏与安全区。横屏底栏图标和文字并排。详情、管理子页及全屏表单用返回页头。
- 动态用「通知 · 审计 · 日志」三个平级标签，默认打开通知。审计按现有权限显示，日志列出最近访问的容器日志入口，未读标记只反映通知。返回资源时，恢复当前账号最近使用且仍获授权的主机。
- 手机资源列表以卡片呈现。页头只保留一个「筛选」入口和一个页面 `⋯`。容器卡片主体进详情，右侧只有一个行级 `⋯`。筛选条件摘要可省略，命中数独立显示。批量选择从页面菜单进入，页头直接显示数量和退出入口，批量操作栏替代一级底栏。退出后清空选区并恢复原滚动位置。桌面表格继续使用现有工具条和常驻批量按钮。
- 手机容器详情使用「概览 · 日志 · 终端 · 文件」，每个标签对应原有深链。终端保留独立路由、懒加载和短时令牌。同一容器内切标签释放焦点并保留会话，离开详情、切换主机或注销时关闭。实际断线由用户重新连接。桌面继续使用独立终端页。

批次任务、路由返回和会话验收见 [移动端设计稿](./v0.20.0/mobile-design.md)。页面和状态示例见 [v3 图册](./v0.20.0/prototype/index.html)。

### 窄屏自查：用真实视口截图，而不是靠推测

`scripts/mobile-shot.mjs` 驱动 headless Chrome 以指定视口宽度渲染页面并截图，
同时量出三样东西：**页面级横向溢出**（`scrollWidth - clientWidth`）、
**关键元素的实际宽度**（如品牌名是否被截断）、**工具条各子元素的位置**
（用来判断有没有元素独占一行、留下看不见的空行）。

```bash
# 1) 起一个开着调试端口的 headless Chrome
docker run -d --name cdp -p 9333:9222 --add-host=host.docker.internal:host-gateway \
  chromedp/headless-shell:latest --no-sandbox --disable-gpu --hide-scrollbars

# 2) 截图（容器内访问宿主要用 host.docker.internal，不是 127.0.0.1）
$env:WF_TOKEN = (登录后取到的 accessToken)
node scripts/mobile-shot.mjs http://host.docker.internal:30123/hosts/local/volumes shots/volumes-390.png 390 844
```

> ⚠️ 令牌必须在**访问目标 URL 之前**写入 localStorage：先打开目标页会被路由守卫踢到
> `/login`（URL 随之改变），此时再 reload 只会停在登录页，截出来的根本不是目标页面。

---

## 组件分层

| 层 | 用途 | 示例 | 位置 |
|---|---|---|---|
| **Layout 层** | 顶级布局 | `AppLayout`（+ `AppBreadcrumb` / `AppSidebar` / `SidebarNav` / `UserMenu`） | `src/Whalefleet.UI/src/layouts/` |
| **通用组件** | 跨页面复用 | `EmptyState`、`PlaceholderSection`、`SectionCard`、`StatCard`、`PageHeader`、`StatusDot`、`IconActionButton`、`LangSwitcher`、`ThemeSwitcher`、`MockBadge`（开发期）；0.0.14 新增 `StatusBadge`、`JsonTree`、`CopyableText`、`CommandPalette`、`ShortcutHelpDialog`；0.7.0 新增 `ListToolbar`（列表页统一工具条）、`EmphasisText`（渲染词条里的 `**强调**`）；新增 `BrandMark`（品牌标，顶栏与登录页，见 [logo/README.md](./logo/README.md)） | `src/Whalefleet.UI/src/components/common/` |
| **业务组件** | 领域专用 | `HostHero`、`ResourceTile`、`HostCard`、`HostGroupSection`、`HostSelector`；各 `*Dialog.vue`（创建 / 编辑 / 改密）；0.0.14 新增 `ContainerStatusBadge`、`ImageSize`、`PortMappingEditor`、`EnvVarEditor`、`VolumeMountEditor` | `src/Whalefleet.UI/src/components/business/` |
| **View 层** | 路由对应的页面 | 每个路由一个 .vue 文件 | `src/Whalefleet.UI/src/views/` |

> 加载态用 `el-skeleton` 直接写，不单独包一层 `Skeleton.vue`——包装组件省下的
> 那点模板量换不来一次额外的间接层。

### 行式输入编辑器（0.0.14，0.7.0 改为表格优先）

端口 / 挂载 / 环境变量三个字段统一由 `*Editor.vue` 承担，三条约定：

1. **双模**：**表格**（默认）与**批量粘贴**共用同一份解析逻辑
   （`utils/container-input.ts`）。分成两条解析路径必然出现「粘贴能建、手填建不了」。
   表格优先是因为「改一两个值」更常见，而粘贴框做不到；粘贴保留是因为
   「从 Compose 文件抄一整段」是高频动作。
2. **出错行号必须回传父级**（`v-model:error-line`）：解析失败时编辑器给出的结构化
   数组只含出错行**之前**的合法部分，父级若看不到行号就会提交这份残缺数据，
   建出一个「少了一条环境变量却提示成功」的容器。因此编辑器自己显示错误
   （带行号），父级据此禁用提交。
3. **表格模式下的校验由 model 直接算**：粘贴模式靠解析器报错，表格模式没有解析器，
   因此编辑器自己逐行判定（键名合法 / 端口范围 / 容器内路径必须绝对），
   并把第一行出错的行号回传父级。

> **不要给编辑器加后端没有的开关。** 挂载类型（bind / 具名卷）就是现成的反例：
> 后端 `ContainerVolumeMapping` 没有 `type` 字段，类型由 Docker 按来源路径是否存在
> 判定，界面上加下拉只会得到一个「选了也不生效」的选项。

> 新增组件前先确认真会有人用。仓库里曾有一个 `HostStatusPanel.vue`——
> 内容与 `HostStatusView.vue` 重复且全仓无引用，属于死代码，已删除。
> 删它时记得用 `grep` 确认零引用，而不是看文件名像在用。

---

## 导航约定

### 侧边栏菜单分组

菜单项**从路由表自动派生**（`AppLayout.navItems`），按 `meta.scope` 切换两套菜单：

| 作用域 | 菜单项 | 可见角色 | 阶段 |
|--------|--------|---------|------|
| `global` | 总览 / 全局设置 | admin + user | 0.0.7+ |
| `global` | 管理：主机管理 / 用户管理 / 角色 / 仓库 | **admin only**（仓库按 `repository.read` 判） | 0.0.8 · 仓库 0.4.0 |
| `host` | 概览（落地页，单独渲染，不从路由表派生） | admin + user | 0.0.7+ |
| `host` | 状态 / 容器 / 镜像 / 数据卷 / 网络 / 编排 / 事件 | admin + user | 0.0.7+ |

- **状态页内的页签不单列菜单项**：「容器占用」是主机「状态」页内的页签（0.19.0 起），
  **不新增侧边栏项**——侧边栏是**资源类型轴**，容器占用排名不是一种资源类型，
  而是「这台机器现在怎么样」在容器粒度上的下钻视角
- 菜单项为「图标 + 标题」两列布局
- 当前路由对应菜单项**高亮**：品牌色底 + 文字加粗（`app-nav-active`）
- 折叠状态记 localStorage（key 在 `stores/theme.ts`，勿硬编码）
- **主机作用域的侧边栏顶部**渲染分组标题（服务器图标 + 主机名）、「概览」与「返回总览」
  - 展开态的分组标题取代了原来的「主机身份卡」——它与顶栏 `HostSelector` 完全重复，
    同一屏里主机名曾出现三次（顶栏 / 侧栏 / 面包屑），现收敛为两处（顶栏 / 页面主标题）
  - **折叠态仍保留可点的状态点**：此时它是菜单区内唯一能进主机概览的入口，不可一并删掉
- 路由声明顺序即菜单顺序；调整 `router/index.ts` 中的**排列顺序**即可改变菜单顺序
- **菜单顺序与能力交付节奏对齐**：容器 / 镜像排在 0.0.11 / 0.0.12，「编排」（Compose）
  依赖它们且后端排在 0.10.0，因此置于网络之后；`tests/routes.spec.ts` 钉住这个顺序
- 纯重定向路由（`hosts/:hostId`）与内容与其他菜单项重叠的页面（`host-dashboard`）
  **必须**声明 `meta.showInSidebar: false`，否则会被当成菜单项，因缺 `meta.title` 而在 `t(undefined)` 处抛错

### 总览页主机列表（长条形 + 分组）

总览页用**长条形**条目而非卡片网格（便于横向对比多台服务器的同类指标），并按**分组**聚合：

```mermaid
flowchart TB
    subgraph Prod["生产环境（1 台）"]
        R1["● prod-01 · 远程 TCP<br/>tcp://10.0.0.11:2376<br/>linux/aarch64 · Docker 27.3.1<br/>容器 / 镜像 / 卷 / 网络 四个计数<br/>在线 ✎ ℹ 📈 →"]
    end

    subgraph Staging["测试环境（1 台）"]
        R2["● staging-01 · 远程 TCP<br/>tcp://10.0.0.21:2375<br/>版本缺失 → 整行省略<br/>离线 ✎ ℹ 📈 →"]
    end

    NoGroup["未分组（0 台）：无成员的分组不渲染"]
    style NoGroup stroke-dasharray: 4 4
```

- 一行一台主机：`名称 + 类型` / `endpoint` / `版本` ｜ 四个资源计数 ｜ `状态 + 行内按钮 + 箭头`
- **整行可点**进入主机（`role="button"` + `tabindex="0"` + `@keydown` 响应 Enter/Space）
- 行内两个图标按钮：**编辑**（admin-only，占位）/ **状态图**，均用 `@click.stop` 避免触发整行导航
  - 早先还有个「详情」按钮，但它与「状态图」**绑的是同一个处理函数**（详情本该指概览，
    而整行点击已经能进概览），属于纯冗余，已删除
- 分组按 `order` 升序；**无成员的分组不渲染**；未分组主机恒排在末尾
- 分组显示名与描述**均走 i18n**（store 存 `nameKey` / `descriptionKey`，不存字面文案）
- 窄屏（<1024px）用 `flex-wrap` 折行，不做横向滚动
- 版本等元信息**缺失时整行省略**，不显示占位符
- 计数在后端聚合接口就绪前显示占位 `—`（含义见下方「缺失态」一节）

### 顶栏组件（从左到右）

| 组件 | 说明 | 阶段 |
|------|------|------|
| 折叠按钮 / 汉堡 | 桌面端切换侧栏折叠，移动端开抽屉。**并入 Logo 所在的左侧组**，不单独占位（早先它孤零零占在最左，与 Logo 之间隔了空隙，看起来像一个无主的图标） | 0.0.7 |
| Logo（点击回总览） | 点击跳 `/overview`。渲染用 `BrandMark` 组件（I-3 品牌标：蓝色渐变徽章 + 白鲸 + 体内 W），**不是** `i-carbon-cube`——立方体是**资源图标**（容器），当产品图标是历史遗留。规范见 [logo/README.md](./logo/README.md) | 0.0.14 引入品牌 |
| 面包屑（`el-breadcrumb`） | 由 `utils/breadcrumbs.ts` 的纯函数从路由 meta 派生：全局 `总览 / {当前页}`；主机作用域 `总览 / {主机名} / {当前页}`（主机名链到该主机概览）。各页面**不要**自己写面包屑。**`lg`（≥1024px）起才显示**：EP 的面包屑是 `flex-wrap: wrap`，容器一窄就把每段竖着摞起来（「总览 / local / 数据卷」变成三行），在顶栏里像渲染坏了；640–1024 这一段左列也放不下（`1fr` 只分到一半） | 0.0.7 |
| HostSelector（下拉） | 主机作用域：显示当前主机名 + 状态点；全局作用域：显示「选择主机」占位。点开列出全部可访问主机，**切换后停留在当前资源页**；admin 可见「管理主机」入口 | 0.0.11 |
| 语言切换 / 主题切换 | 顶栏独立控件（切换频繁，不藏进下拉） | 0.0.7 |
| 通知按钮（铃铛） | 容器异常退出（`die` / `oom`）通知，未读小红点 + 下拉列表 | 0.5.0 |
| 用户菜单（头像下拉） | 用户名 / 角色标签 / 修改密码 / 登出（修改密码已随 0.0.13 加进下拉） | 0.0.7 |

> 铃铛位于**主题切换之后、用户菜单之前**：通知是「需要马上知道」的事，
> 而用户菜单里的都是「主动去设置」的事。位置不能反。

### 通知铃铛（0.5.0）

| 约定 | 内容 |
|------|------|
| 位置 | 顶栏右列，主题切换按钮**之后**、用户菜单**之前** |
| 未读标记 | 铃铛右上角红点（`bg-danger`）。**必须同时给 `sr-only` 文本**——只靠颜色传达状态对读屏用户不可用 |
| 下拉内容 | 最近的通知（容器名 + 退出码 / OOM 说明 + 主机名 + 短 ID），**最多 20 条**（超出丢最旧的） |
| 打开即清零 | 打开下拉时未读数清零（不做「逐条已读」——那要落库，0.11.0 才有） |
| 可见性 | **服务端保证**：推送前逐连接判该用户对这台主机有没有 `host.read`。前端不按主机过滤 |
| 通知的**范围** | 只有**异常退出**（`die` / `oom`）。容器**正常停止**不通知——那是用户自己的操作，页面自己会刷新 |
| 开关 | 设置页「实时更新 → 容器异常退出通知」，默认开 |

> 通知是**内存态**的：刷新页面就没了。这是有意的——0.5.0 的通知只回答
> 「此刻有没有出事」，错过的事件没有补看的必要（要看当前状态，去查容器详情即可）。
> 完整的历史通知中心排在 0.11.0。

### 容器日志页（0.5.0）

| 元素 | 约定 |
|------|------|
| 工具条 | 状态点（实时通道是否连着）/ 显示行数 / 实时跟随 / 显示时间戳 / 自动换行 / 含 stderr / 暂停·继续 |
| 视图 | **虚拟滚动**：只渲染视口附近约 500 行；其余用等高占位撑出滚动条 |
| 行 | 序号列 + 时间戳列 + 正文列。正文默认**换行**显示（长行折行）；关掉换行则一行一行、超出用省略号（`title` 里有全文） |
| 向上加载 | 滚到顶部时加载更早的日志，插入到**头部**，并把滚动位置**同步下移同样的高度**（锚点保持） |
| 实时跟随 | 默认开。**用户向上滚动会自动关掉它**——否则看历史时会被新行一次次拽回底部；关掉后右下角出现「回到底部」 |
| 暂停 | 停止把新行并入视图；到达的行**缓冲**而不是丢弃，恢复后补上 |
| 丢行提示 | 服务端推送过快导致丢行时，顶部提示「已丢弃 N 行」——不静默丢 |

> **「实时跟随」是页面级开关**，而设置页的三个「实时更新」开关是**全局**的
> （列表刷新 / 详情页指标 / 铃铛通知）。两者不是一回事，别混。

### 主机作用域两页的职责切分

| 页面 | 回答的问题 | 内容 |
|------|-----------|------|
| **概览** `/hosts/:hostId/dashboard` | 这台机器**是谁** | 主机名 / 状态 / 类型 / endpoint（可复制）；四类资源计数作为通往各资源页的入口；Docker 版本等技术信息；**daemon 信息**（0.6.0 起：内核 / 驱动 / 运行时 / 插件 / registry） |
| **状态** `/hosts/:hostId/status` | 它**现在怎么样** | 磁盘用量（`system/df`，0.6.0 起）；**宿主机级 CPU / 内存 / 负载 / 磁盘容量使用率 / 网络收发速率**（0.19.0 起，经 Agent 或平台本地采集，不经 Docker API）；**「容器占用」页签**（0.19.0 起）给出该主机上容器的占用排名；容器级实时明细见容器列表；近期事件（未接入） |

两页**不要重复**同一块内容。0.0.7 时它们几乎逐字相同（都含运行状态 + 四类计数 + 运行时长），
用户点「状态」看到的还是那四个破折号。

> **主机「运行时间」0.6.0 移除**：Docker Engine API 不提供守护进程启动时刻，
> 也不提供宿主 boot time——`/info` 的 `SystemTime` 是**当前时间**。它算出来的「已运行 x」
> 恒为 0 秒。因此该字段与相关文案在 0.6.0 一并删除，而不是换个口径继续显示一个假的。
> 容器级的「已运行 x」不受影响（`inspect` 的 `State.StartedAt` 是真的）。

**概览页的三段式结构**：

1. `HostHero`（业务组件）——主机身份 + 操作位 + 离线提示
2. 四个 `ResourceTile`——资源计数，整块可点进入对应资源页
3. 技术信息卡——恒显，缺失字段显示弱化的「—」而非整行隐藏
4. daemon 信息卡（0.6.0 起）——内核 / 驱动 / 运行时 / 插件 / registry；
   **`daemon` 缺失时整卡不渲染**，而不是渲染一堆「—」

### 缺失态：区分「没数据」与「真的是零」

计数与版本的真实来源是 0.0.8 的聚合接口，就绪前可能整体缺失。规则：

- **计数缺失**：`ResourceTile` 走缺失态——图标与数值降为 `content-faint`，
  并给 `missing-hint`（离线还是未同步）作为 `title` 与 `aria-label`。
  **不用整块 `opacity`**，那会把「容器 / 镜像」标签也压暗，反而更难读。
- **技术信息缺失**：卡片**恒显**，缺字段显示 `—`，末尾给一句统一说明。
  早先的写法是「字段缺失就整行不 push」，于是离线主机那块直接消失、页面只剩四个破折号，
  看起来像加载失败。
- **离线主机**：用独立提示条说明「数据来自上次成功同步，可能已过期」，
  否则用户会以为页面卡住。

---

## 全局快捷键（0.0.14 起）

单键裸用（`c` / `i` / `v`）会与输入法候选、切窗口、系统快捷键打架，因此一律走
**`g` 前缀的 chord**：按下 `g` 后 1.5 秒内按第二个键，超时作废（VS Code 的同款约定）。

| 快捷键 | 动作 | 生效范围 |
|--------|------|----------|
| `Ctrl+K` / `Cmd+K` | 打开命令面板（命令搜索 + 页面跳转） | 全局 |
| `?` | 弹出快捷键速查弹窗 | 全局 |
| `g` + `b` | 折叠 / 展开侧边栏 | 主机作用域 |
| `g` + `c` | 跳 Containers 页 | 主机作用域 |
| `g` + `i` | 跳 Images 页 | 主机作用域 |
| `g` + `v` | 跳 Volumes 页 | 主机作用域 |
| `g` + `n` | 跳 Networks 页 | 主机作用域 |
| `g` + `d` | 跳 Dashboard 页 | 主机作用域 |
| `g` + `s` | 跳主机 Status 页 | 主机作用域 |

**三条约束**（缺一条就会毁掉快捷键本身）：

1. **输入框内一律不劫持**。焦点在 `input` / `textarea` / `contenteditable` 时全部放行——
   用户在搜索框里打 `g` 是要打字母。
2. **不抢占带修饰键的组合**。除 `Ctrl/Cmd+K` 外一律交还浏览器与系统（复制 / 粘贴 /
   撤销…）。抢了会让用户「复制粘贴失灵」，比没有快捷键糟糕得多。
3. **chord 可撤销**。`g` 之后的第二个键无论是什么都先清空待定状态——用户按了 `g`
   又改主意继续打字，那个字母不能被当成跳转。误跳转比不跳转更糟。

> 主机关联键在**全局作用域不注册**，快捷键速查弹窗里也不会列出它们：主机作用域路由
> 都带 `:hostId`，缺参数会让 vue-router 抛 "Missing required param"（白屏级别）。

> **不做**：容器行内快捷键（如选中后按 r 重启）——避免误操作，所有写操作走显式按钮 + 二次确认。

---

## 主题系统

### 颜色 token（CSS 变量）

### 语义颜色令牌（CSS 变量）

> **组件不得直接写 `gray-500` / `bg-white` / `dark:` 变体**，一律用下表的语义类。
> 原因：裸色值不带语义，换主题或调暗度时要逐处改；亮暗两套值也极易漂移
> （历史上 `app-card` 就曾写死 `bg-white dark:bg-gray-800`，而 `--surface-card` 早已存在）。

令牌定义在 `src/styles/main.css` 的 `:root` / `html.dark` 两处，通过 `uno.config.ts` 的
`theme.colors` 映射为 UnoCSS 类名：

| 令牌 | UnoCSS 前缀 | 亮色 | 暗色 | 用途 |
|------|-------------|------|------|------|
| `--surface-page` | `bg-surface-page` | `#f6f8fa` | `#0b0f14` | 页面底色 |
| `--surface-card` | `bg-surface-card` | `#ffffff` | `#141a21` | 卡片、顶栏、侧栏 |
| `--surface-card-hover` | `bg-surface-card-hover` | `#fbfcfe` | `#1a222b` | 可交互卡片悬浮 |
| `--surface-sunken` | `bg-surface-sunken` | `#f1f5f9` | `#1b232c` | 磁贴底、chip 底 |
| `--surface-hover` | `bg-surface-hover` | `#eef2f7` | `#212b35` | 导航项 / 图标按钮悬浮 |
| `--surface-elevated` | — | `#ffffff` | `#1a222b` | 浮层（映射给 Element Plus） |
| `--border-subtle` | `border-line-subtle` | `#e2e8f0` | `#2a3441` | 卡片描边、分隔线 |
| `--border-strong` | `border-line-strong` | `#cbd5e1` | `#3b4857` | 可交互元素 hover 描边 |
| `--text-strong` | `text-content-strong` | `15 23 42` | `226 232 240` | 标题、强调数值 |
| `--text-body` | `text-content-body` | `51 65 85` | `203 213 225` | 正文 |
| `--text-muted` | `text-content-muted` | `100 116 139` | `148 163 184` | 次要说明、标签 |
| `--text-faint` | `text-content-faint` | `148 163 184` | `100 116 139` | 占位符、禁用态 |
| `--status-ok` | `text/bg-status-ok` | `22 163 74` | `74 222 128` | 在线 / 成功 |
| `--status-down` | `text/bg-status-down` | `220 38 38` | `248 113 113` | 离线 / 错误 |
| `--status-idle` | `text/bg-status-idle` | `148 163 184` | `100 116 139` | 未知 / 中性 |
| `--status-*-soft` | `bg-status-*-soft` | 淡色铺底 | 同值低透明度 | 状态药丸底色 |

- **文本与状态令牌是 RGB 三元组**（`15 23 42` 而非 `#0f172a`），
  这样才能用 `text-content-muted/70` 这类透明度修饰符
- `--surface-*` / `--border-*` 是不透明值，不需要透明度
- 层级刻度 `--z-sticky/--z-dropdown/--z-drawer/--z-toast` 同样收口，不再随手写 `z-20`
- Element Plus 走 `--el-*` 变量，`main.css` 末尾做**变量桥接**（含 `--el-text-color-*`
  直接引用语义令牌），因此暗色只需翻转令牌值，EP 组件自动跟随，不会两处漂移
- 圆角、阴影、动效时长令牌（`--radius-*` / `--shadow-*` / `--duration-*`）保持原样

### 主机状态语义

`online / offline / unknown` 三态的颜色与文案**统一取自 `utils/host-status.ts`**：

```ts
hostTone(status)                    // → 'ok' | 'down' | 'idle'（未登记一律 idle）
HOST_TONE_LABEL_KEY[tone]           // → i18n key（函数返回 key 而非文案，可脱开组件单测）
HOST_TONE_CHIP[tone]                // 药丸：柔和底色 + 同色系文字 + 同色系描边
HOST_TONE_DOT[tone]                 // 状态点实心色
HOST_TONE_RAIL[tone]                // 卡片左侧色条
```

> 历史上这套映射在 `StatusDot` / `HostCard` / `HostSelector` 三处各写一遍且已漂移
> （有的带 `dark:` 变体、有的没有）。**新增状态色一律走这个工具**，勿再内联色值。
> `tests/host-status.spec.ts` 钉住三态一一对应且各色调不缺项。

### 主题切换

- 「主题模式」（亮 / 暗 / 跟随系统）与「主题色」（蓝 / 绿 / 紫）在设置页调整，顶栏留图标入口
- 状态存 localStorage，**由 Pinia 持久化插件托管**（key: `whalefleet:theme`），
  勿在组件里手写 `localStorage.setItem('theme_mode', …)`——那个键名并不存在
- 切换时通过 `<html>` 上的 class 控制（`dark` / `theme-blue` / `theme-green` / `theme-purple`）

| 模式 | 值 |
|------|----|
| 亮色 | `<html>` 无 `dark` class |
| 暗色 | `<html>` 含 `dark` class |
| 跟随系统 | `<html>` 含 `theme-system` class；`dark` class 由系统偏好实时增删 |

| 主题色 | 主色 |
|--------|------|
| 蓝 | `#409EFF` |
| 绿 | `#67C23A` |
| 紫 | `#7A40B8` |

#### 「跟随系统」的三条硬约定

1. **系统偏好必须进 state，不能在 getter 里现读 `matchMedia`**
   （`stores/theme.ts` 的 `systemDark`）。Pinia 的 getter 是 computed，只在响应式依赖变化时重算，
   而 `matchMedia` 不是响应式——现读的结果永远停在页面加载那一刻，
   「跟随系统」会退化成「跟随页面加载时的系统」。
   监听器由 store 的 `bindSystemThemeListener()` 注册，**全局只绑一次**
   （闸门是 store state 上的一个布尔；`useTheme()` 会被多个组件调用，放那儿必然叠加监听器）。
2. **首屏必须在第一次绘制前同步主题**：`index.html` 里有内联脚本读同一个持久化键，
   直接给 `<html>` 打 class。否则 Vue 挂载前会先闪一帧白底，移动端网络慢时能闪几百毫秒。
   ⚠️ 内联脚本里的**键名与形状必须与 store 一致**，改了一处要改另一处。
3. **必须声明 `color-scheme`**：`index.html` 的 `<meta name="color-scheme" content="light dark">`
   加 `main.css` 的 `:root { color-scheme: light dark }` / `html.dark { color-scheme: dark }`。
   声明 `light dark`（**不是** `light`）等于告诉浏览器「我自己会处理明暗」，
   它便不再套「强制暗色」，只负责按 `color-scheme` 渲染滚动条 / 表单控件 / 画布底色。
   ⚠️ 写成 `light`（或 `only light`）等于声明「我只有亮色」——
   浏览器在系统暗色下会自作主张给整页反相，对用 CSS 变量做主题的页面是灾难：
   **文字被压成灰块、`mask` 出来的图标变成实心方块、颜色也不成体系**。
   同理，**不要**补 `html:not(.dark) { color-scheme: light }`——那等于把声明撤回去。

#### 暗色下的 Element Plus 变量桥接

`main.css` 末尾把 `--el-*` 桥接到本项目的语义令牌，**但选择器必须写成 `:root, html.dark`**：

- EP 的暗色包 `element-plus/theme-chalk/dark/css-vars.css` 用的是 `html.dark`（特异度 0,1,1）；
- 只写 `:root`（0,1,0）时，暗色下这些变量**全部由 EP 赢**，桥接形同虚设——
  弹窗 / 下拉 / 输入框是 EP 的中性灰 `#141414`，卡片是我们的 `#141a21`，两套灰并排出现；
- 写成 `:root, html.dark` 后同特异度，靠**本文件在 EP 样式表之后**（见 `main.ts` 的 import 顺序）取胜。

改这块时务必同时确认 `main.ts` 的样式表顺序没变，否则暗色下 EP 组件会集体跑偏。

---

## 通用交互约定

表格工具条、状态计数、常驻批量按钮与行内动作外观描述的是表格版。0.20.0 手机卡片的筛选、行菜单和选择模式见 [手机布局](#0200-手机布局计划)。数据查询、操作权限和确认规则由两端共用。

| 场景 | 约定 |
|------|------|
| **危险操作**（删除、停止） | 必须二次确认（`el-popconfirm` 或 `el-dialog`）；按钮用 `danger` 类型 |
| **浮层要传送到 `<body>`** | `el-dialog` 的 `append-to-body` 默认是 **false** ⇒ 对话框**就地渲染**在调用点里。而顶栏带 `backdrop-blur`，`backdrop-filter` 会成为其 `position: fixed` 后代的**包含块** ⇒ 就地渲染的浮层被钉在顶栏那条几十像素高的窄条上、推出可视区 ⇒ 症状是「点了没反应，只有头部多出一道阴影」，控制台零报错。因此**渲染在带 `backdrop-filter` / `filter` / `transform` 的祖先里的 `el-dialog` 必须带 `append-to-body`**（`el-popover` / `el-tooltip` 默认已 `teleported`，不受影响）。由 `tests/header-dialog.spec.ts` 守卫 |
| **加载态** | 列表用骨架屏（`el-skeleton`，底色已在 `main.css` 桥接到 `--border-subtle`）；按钮用 loading 态禁用；禁止「按钮无反馈」 |
| **空状态** | 用 `EmptyState`（图标 + 文案 + 可选 CTA）。`tone` 区分「正常为空」(`neutral`) 与「出错了」(`warning` / `error`)——两者都画成灰色卡片会让用户以为是自己操作的问题 |
| **功能未实现** | 用 `PlaceholderSection`（版本徽章 + 能力清单 + 排期说明），**不要**用空卡片 |
| **主机离线** | 用独立提示条说明「数据来自上次成功同步，可能已过期」，不要只把数字换成 `—` |
| **错误提示** | 业务错误通过 `ElMessage.error`；字段校验用 `el-form` 内联 |
| **成功反馈** | 短操作 `ElMessage.success`；长操作（pull / build / exec）走进度条对话框 |
| **功能未就绪的点击** | 统一 `ElMessage.info` 说明「X 接口就绪后开放」，**不要**静默无响应（参照 `HostCard` 的编辑按钮） |
| **复制** | `navigator.clipboard` 在非安全上下文不可用，必须 `try/catch` 并降级提示 |
| **表单** | 必填项标 `*`；提交按钮在表单未变 dirty 时禁用 |
| **表格** | 默认显示「名称 / 状态 / 创建时间 / 操作」四列；行内动作一律用 `IconActionButton`（图标 + tooltip 文字标签），文字按钮只留在页头 / 工具条；操作列**左对齐**（表头与图标同侧）；分页（默认 20 条/页，可在用户偏好设置中调整 10/20/50/100） |
| **行内动作按钮的外观**（0.16.0） | 行内动作是**方形描边**按钮（28×28、8px 圆角、1px `--border-subtle` 描边、底色 `--surface-card-hover`），不是裸图标：`appearance="outlined"`。样式类名集中在 `components/common/row-action-style.ts`（`rowActionOutlinedClass(tone)`）**「更多」下拉的触发器与 `IconActionButton` 必须共用它**——同一排里混着两种框，用户会以为是两套东西；而两者不能合并实现（「更多」触发器必须是根节点为单一元素的 `el-button`，否则 `el-dropdown` 的 `ElOnlyChild` 挂不上指令、**菜单永远点不开**）。三条硬约束：① **危险动作（停止 / 删除）只把图标换成 `--status-down`，框体保持中性**——满屏红框会把整张表变成警报器；② 悬停用 `enabled:hover:` 限定符（EP 的禁用态只换颜色，我们的 `!` 类会盖过它），禁用态用 `[&.is-disabled]:!opacity-50`（**不是 `disabled:`**——`loading` 时 EP 也置原生 disabled，转圈的按钮会被一起调暗）；③ ⚠️ **这些类名写在 `.ts` 里，UnoCSS 默认不扫 `.ts`** ⇒ 必须由 `uno.config.ts` import 进 safelist，否则产物里没有这些规则、按钮静默变成「没尺寸没边框的裸按钮」且**无任何报错**。⚠️ **行动作格里不许直接写 `el-button`**（包括 `text` 文字按钮与裸图标按钮）——行动作只有 `IconActionButton` 一个入口：它自带 tooltip / `aria-label`，而 `el-button` 没有任何属性组合能长得和它一样（`text` 会清掉边框、`plain` 走 EP 中性色而非我们的 token、`size` 管不到 outlined 的尺寸）。这条最容易漏，因为「压根没用 `IconActionButton`、直接写个文字按钮」的代码全绿；`tests/row-action-consistency.spec.ts` 已按「列头文案含 `actions` ⇒ 行插槽里不许出现 `el-button`」守卫（唯一例外是主机**标签列**里的 `+`：它是单元格内容的一部分，紧跟在一排 tag chip 后面）。⚠️ **表格外同样不许有裸图标按钮**：卡片行 / 表单行 / 列表行里的图标动作（主机卡片的编辑与状态、环境变量 / 端口 / 挂载编辑器的删除、容器角色分配的撤销）都必须走 `IconActionButton`；页面级的图标按钮（刷新 / 显示列 / 面包屑导航）在守卫测试的 `ICON_ONLY_BUTTON_EXCEPTIONS` 里**按「文件 + 图标」**登记后豁免 |
| **容器列表的列选择**（0.12.0） | 列选择面板覆盖**全部可关列**，而不再只有三个指标列（只列指标时它读起来像「指标开关」而不是「显示哪些列」）。按成本分两组：**基础信息**（镜像 / 状态 / 端口 / 创建时间，默认全开，关掉只影响渲染、不省任何请求）与**运行指标**（CPU / 内存 / 网络，默认全关，每开一列给每个可见容器多占一条到守护进程的流）。**名称列刻意不可关**——它既是行身份又是进详情的唯一入口，关掉会得到一张点不进任何地方的表；面板里必须写一句 `nameFixed` 说明，否则用户会以为漏了一项。列可见性存 `preferences.containerColumns`，切换时**按 `CONTAINER_COLUMNS` 重建**（展开旧对象会把旧版遗留的 `health` 与用户手改的野键一路带下去），新增列时必须同时补 `CONTAINER_COLUMNS` / `CONTAINER_COLUMN_DEFAULTS` / 列名 `Record` 三处 |
| **指标单元格与迷你图**（0.12.0） | 三个指标列统一「**数值在上、迷你图在下**」的纵向布局，列宽固定 112px。早先是横排，一列 130–150px 装不下「160.0 MB / 62.5 GB」这类文案，于是单元格内折行——一行指标变成两行文字，表行高被撑开（看上去就是「挤在一堆」）。**内存只显示已用量**，上限移到 tooltip（要判断「离满还有多远」看图形高度比例就够了）。迷你图必须有**外壳**（`MetricSparkline`：1px `border-line-subtle` + `bg-surface-sunken` + 半程虚线 + 基线）：早先的裸图上限是**每行自己算的峰值**，于是一个恒定 0.5% 的容器与一个在 40%–60% 震荡的容器画出两条一样的曲线——只能看出「有没有起伏」，看不出「处于什么水位」。现在上限由调用方给定（CPU/内存 100、网络取峰值），框顶即上限、框底即 0，并且**上限必须同时写进 tooltip**（外壳只能表达相对高度）。缩放数学收在 `utils/metric-chart.ts`（纯函数，可单测） |
| **列表工具条** | 五个列表页（容器 / 镜像 / 卷 / 网络 / 主机）共用 `ListToolbar`，**一律放在卡片头部右侧**，且**分三组**：① 筛选（搜索框，输入去抖 300ms + 回车即时 + 可清空；命中计数）│ ② 批量（动作）│ ③ 页面操作（图标刷新按钮 → 列设置）。⚠️ **容器的状态档位不在工具条上**（见「状态筛选 chips」）。组间用 `gap-x-4` 留白 + 一条 1px 竖线（`bg-line-subtle`，`hidden md:block`）——三组回答的是三个不同问题（找哪几条 / 对它们做什么 / 这一页怎么刷新与显示），挤成一排时批量按钮会被读成搜索栏的附属品。**「已选 N 项」在工具条最左，占恒定宽度槽位**（`min-w-[4rem]`，计数为 0 时留空不删）：它是状态读数而非控件，且宽度一变（右对齐的工具条就会把所有控件平移，实测批量按钮左移 130 多像素）——所以槽位必须恒定。不传 `selected-count` = 该列表不支持批量选择，槽位不渲染。**没有「取消选择」按钮**：表头「全选」复选框再点一次、逐行复选框、批量动作执行后各页自己清空，三条路足够。**批量动作用「图标 + 文字」+ 标准带框按钮**（`IconActionButton` 的 `show-label` → `plain`）：它是「这一页支持批量操作」的唯一提示且高频，纯图标得逐个悬停才能分清启动与删除；行内动作则保持纯图标（配文字会把表格撑宽）。**批量按钮之间用 `gap-1` 读成一个按钮组**。**批量按钮必须常驻**：选中才出现的批量条入口不可发现，而常驻 + 禁用既有可发现性、也不会让人怀疑页面坏了。**刷新 / 列设置用图标**：低频开关不值得占一个按钮的宽度。**窄屏（<640px）改两行**：筛选独占首行（`basis-full`，搜索框撑满），已选计数与批量/页面动作在第二行（`order-*` 只影响窄屏的视觉顺序，DOM 顺序与宽屏布局不变） |
| **状态筛选 chips**（控制台改版） | 容器页的四个状态档位（全部 / 运行中 / 已停止 / 失败）**放页头右侧**，用 `StatusFilterChips`（一排带计数的药丸），**不再用下拉**。下拉把「有哪几档、各有多少个」藏在一层折叠里——想看「失败有几个」得先点开才知道那个选项存在，而这一页最重要的判断恰恰是「有多少个不正常的」。**计数必须来自服务端分面**（`counts`），口径是「搜索命中集合、状态筛选之前」，因此选中任何一档时其余三档的数字仍然在（否则 chips 失去对照意义）。⚠️ **chips 的 `active` 与 `v-model` 必须同源**——两者由不同来源派生时，「高亮的那一档和实际筛选的那一档不是同一个」看起来完全正常，几乎不可能靠点几下发现 |
| **Compose 分组视图**（控制台改版） | 容器列表页可切「列表 / 按 Compose 项目分组」（`ViewModeSwitch`，偏好持久化）。分组视图用 `el-table` 的**树形数据**：独立容器**平铺置顶**（不给「未分组」组——独立容器不是一个项目），每个 Compose 项目一个可折叠组行，显示「项目名 · Compose · N / M 在运行」。⚠️ **组摘要必须用服务端的 `counts.byProject`**（跨页真实）——分页在服务端、分组在前端，一个项目的容器会跨页断开，只按当前页统计会得到「1 of 1」这种看着正常、实则误导的数字。**组级动作与子行动作分开插槽**（`group-actions` / `row-actions`）：两者作用对象不同（项目 vs 容器），混在一排图标里会让人点错，而点错的后果是停掉一整个项目。**切视图必须清空选择**——组行的身份是「项目」、容器行是容器 id，留下的选择会指向看不见的行 |
| **状态标签** | 容器/镜像状态用统一 `StatusBadge` 组件（颜色 + 图标 + 文本）；主机三态色走 `utils/host-status.ts` |
| **容器生命周期动作**（0.7.0） | 动作的**可用性由 Docker 语义决定**、判定**只写一处**（`utils/container-actions.ts`），行内按钮 / 批量按钮 / 详情页三处共用：暂停中的容器仍算「还活着」（仍需 `force` 才能删）但**不能被暂停**，「启动」只对没在跑的容器有意义，「恢复」只对已暂停的有意义。**详情页自成一体**：生命周期动作 + 「更多」菜单（复制 / 编辑 / 重建 / 追加挂载），操作一个容器不必回列表页。**批量动作条自适应**：够宽时七个全平铺，不够时四个高频（启动 / 停止 / 重启 / 删除）常驻、其余（终止 / 暂停 / 继续）进「更多」下拉——但**按钮常驻禁用**，不靠「选中才出现」 |
| **时间格式** | 列表显示相对时间（「2 分钟前」）；详情显示绝对时间（带时区） |
| **数字格式** | 字节大小自动单位（B / KB / MB / GB / TB）；时间 ms / s / min 自动选择 |
| **定义列表** | 标签**定宽、值紧随其后**，不要 `justify-between` 右对齐——两列布局下会让标签与值隔出四百多像素，眼睛必须横跨整列才能关联 |

### 三种「非正常态」不可混用

| 状态 | 含义 | 用什么 |
|------|------|---------|
| **加载中** | 请求在途，内容马上会来 | `el-skeleton`，形状与真实布局一致，**不出文案** |
| **空** | 请求成功，确实没有数据 | `EmptyState`，给出原因与下一步 |
| **离线** | 拿不到数据，但上次有 | 提示条 + 弱化占位值，说明数据可能已过期 |
| **未实现** | 功能还在排期里 | `PlaceholderSection`，标版本与能力清单 |

混淆这四者的代价是用户分不清「页面坏了 / 功能没做 / 这台机器正好没数据 / 还在加载」。

---

## 资源视觉标识（UnoCSS 图标）

通过 `presetIcons` + Iconify 按需加载，**统一用 carbon 图标集**（`@iconify-json/carbon`）：

| 资源 / 元素 | 图标 class |
|------|------------|
| 总览（所有服务器） | `i-carbon-dashboard` |
| 全局设置 | `i-carbon-settings-adjust` |
| 主机管理 / 服务器分组标题 | `i-carbon-data-center` |
| 主机（总览统计磁贴） | `i-carbon-data-center` |
| 主机分组 / 未分组 | `i-carbon-folder` / `i-carbon-folder-off` |
| 容器 | `i-carbon-cube` |
| 镜像 | `i-carbon-archive` |
| 数据卷 | `i-carbon-data-volume` |
| 网络 | `i-carbon-network-3`（状态页指标用 `i-carbon-network-4`） |
| 编排 | `i-carbon-layers` |
| 事件（操作审计） | `i-carbon-events` |
| 用户管理 / 用户头像 | `i-carbon-user-multiple` / `i-carbon-user-avatar` |
| 本地 Socket 型主机 | `i-carbon-terminal` |
| 远程 TCP 型主机 | `i-carbon-cloud-satellite` |
| 品牌标识（产品图标） | `BrandMark` 组件（`components/common/BrandMark.vue`），**不是** UnoCSS 图标——见 [logo/README.md](./logo/README.md) |
| 在线 / 离线 / 未知状态点 | 颜色由 `utils/host-status.ts` 给，形状统一为圆点 |
| 主题切换 | `i-carbon-sun` / `i-carbon-moon` / `i-carbon-asleep` |
| 折叠侧边栏 | `i-carbon-side-panel-close` / `i-carbon-side-panel-open` |
| 移动端菜单 | `i-carbon-menu` |
| 复制 / 刷新 / 警告 / 信息 | `i-carbon-copy` / `i-carbon-renew` / `i-carbon-warning-alt` / `i-carbon-information` |

> 动态拼接的图标类（写在 `router/index.ts` 的 `meta.icon` 等处）**必须进 `uno.config.ts` 的
> `safelist`**，否则构建时被摇树移除，表现为「图标不显示」。

> **图标名必须是 Carbon 里真实存在的名字。** Carbon 没有 `-alt` 变体
> （`data-center-alt`、`server`、`cluster` 全部不存在），UnoCSS 对不存在的图标
> **只告警不报错**，编译照过，运行时表现为「底色方块在、图标不见」。
> `uno.config.ts` 的 `assertIconsExist()` 会在 `vite dev/build` 时对全部 safelist
> 图标做存在性校验并直接抛错，新增图标时用这条兜住。
>
> ```bash
> # 想确认某个名字存在与否：
> node -e "const i=require('@iconify-json/carbon/icons.json');console.log(!!i.icons['<名字>'])"
> ```

---

## 路由结构

```mermaid
flowchart LR
    Login["/login<br/>LoginView（独立 AuthLayout，无顶栏侧栏）"]
    Root["/<br/>AppLayout 容器，redirect → /overview"]

    subgraph G["全局作用域（scope: global）"]
        direction TB
        Overview["/overview → OverviewView<br/>（所有服务器总览，默认页）"]
        Settings["/settings → SettingsView<br/>（主题 / 语言 / 每页条数）"]
        Hosts["/hosts → HostsView<br/>（admin，主机 CRUD）"]
        Users["/users → UsersView（admin）"]
        Roles["/roles → RolesView<br/>（admin，角色与权限矩阵）"]
        Repos["/repositories → RepositoriesView<br/>（需 repository.read）"]
    end

    subgraph H["主机作用域（scope: host）"]
        direction TB
        Dash["/hosts/:hostId → redirect → /hosts/:hostId/dashboard"]
        Dashboard["/hosts/:hostId/dashboard → HostDashboardView<br/>（落地页，不进侧边栏）"]
        Status["/hosts/:hostId/status → HostStatusView<br/>（状态图，菜单第一项）"]
        Composes["/hosts/:hostId/composes → ComposesView（0.10.0+）"]
        Containers["/hosts/:hostId/containers → ContainersView"]
        Inspect["/hosts/:hostId/containers/:id/inspect<br/>→ ContainerInspectView（配置快照）"]
        Logs["/hosts/:hostId/containers/:id/logs<br/>→ ContainerLogsView（实时日志）"]
        Terminal["/hosts/:hostId/containers/:id/terminal<br/>→ ContainerTerminalView（现行独立页）"]
        Images["/hosts/:hostId/images → ImagesView"]
        Volumes["/hosts/:hostId/volumes → VolumesView（0.2.0+）"]
        Networks["/hosts/:hostId/networks → NetworksView（0.2.0+）"]
        Events["/hosts/:hostId/events → EventsView<br/>（操作审计，0.9.0+ 占位）"]
        ComposeDetail["/hosts/:hostId/composes/:name<br/>→ ComposeProjectDetailView（0.10.0+）"]
        RepoList["/hosts/:hostId/repositories<br/>→ RepositoryListView（0.4.0+）"]
    end

    Root --> G
    Root --> H
    Dash --> Dashboard
    Containers --> Inspect
    Containers --> Logs
    Containers --> Terminal
    Composes --> ComposeDetail
```

> **注意**：`/hosts`（主机管理，admin CRUD）与 `/hosts/:hostId/**`（某台主机的资源作用域）
> 是两个不同语义，共存不冲突。`/hosts/:hostId` 是纯重定向，必须声明 `meta.showInSidebar: false`。
>
> **状态页内的页签不产生路由**：「容器占用」是 `HostStatusView` 内的 `el-tabs` 页签
> （组件本地 state，刷新回默认页签、不支持 URL 深链），**不新增路由、不新增侧边栏项**
> ⇒ `router/index.ts` 与 `tests/routes.spec.ts` 均不变。

0.20.0 手机容器详情以当前路由选中标签，共享页头和同一容器的终端会话。详情返回、浏览器历史与主机切换规则见 [容器详情标签](./v0.20.0/mobile-design.md#容器详情标签)。

0.20.0 手机容器详情以当前路由选中标签，共享页头和同一容器的终端会话。详情返回、浏览器历史与主机切换规则见 [容器详情标签](./v0.20.0/mobile-design.md#容器详情标签)。

### 路由 meta

```ts
interface RouteMeta {
  title: string;             // i18n key，用于面包屑与浏览器标题
  icon?: string;             // UnoCSS icon class
  scope?: 'global' | 'host'; // 默认 'global'；决定侧边栏渲染哪套菜单
  group?: 'manage';          // 全局作用域的分组标题（当前仅管理组）
  requiresAdmin?: boolean;   // true → 仅 admin 可见，路由守卫拦截
  showInSidebar?: boolean;   // 默认 true；false 表示不在侧边栏显示（详情页 / 纯重定向）
  breadcrumb?: 'auto' | 'none';
}
```

### 作用域与 API 路径的关系

| 场景 | `useHostStore.currentId` | 请求路径 |
|------|--------------------------|----------|
| 全局作用域路由 | `''`（守卫调 `clearCurrent()`） | `/api/v1/auth/...`、`/api/v1/admin/...`（**无** `hostId` 段） |
| 主机作用域路由 | URL 的 `:hostId`（守卫调 `setCurrent()`） | `/api/v1/hosts/{hostId}/...` |
| 未知 hostId | 守卫直接重定向 `/overview` | — |

`src/api/*.ts` 的每个方法**显式接收 `hostId`** 并拼进 URL；不再通过请求头传递主机标识。
无 `hostId` 的全局端点与主机作用域端点在**路径形态上就不同**，因此不存在「把总览请求误当作某台机器的资源操作」这类问题。

### 令牌与会话续期

| 关注点 | 约定 |
|--------|------|
| 存储 | 令牌对 + 用户摘要存 `localStorage` 的 `whalefleet:auth`（Pinia 持久化插件） |
| 注入 | 请求拦截器按 `auth.accessToken` 注入 `Authorization`；**不再**注入 `X-Host-Id` |
| 401 | 拦截器**静默刷新一次**并重放原请求；刷新不可用才清会话并整页跳 `/login?redirect=...` |
| 启动 | **不做预刷新**——只在请求真的收到 401 时才续期 |
| 登录成功 | 用 `router.replace(redirect \|\| '/overview')`：回退不应回到登录页 |
| 失败文案 | 按**错误码**映射 i18n，不透出后端 `message`（后端文案是中文，英文界面会中英夹杂） |

三条容易踩的规则：

1. **刷新必须整体覆盖两个令牌**。服务端每次刷新都轮换刷新令牌，沿用旧值再刷一次会被判定为**重放**，
   进而撤销该用户全部会话（见 [api-spec.md](./api-spec.md) 的轮换语义表）。
2. **并发 401 只能触发一次刷新**。刷新令牌是一次性的：两个请求各刷一次，第二个就是重放。
   `api/index.ts` 用模块级 `refreshInFlight` Promise 复用在途结果。
3. **认证端点自身的 401 不重放、也不跳转**。否则「密码输错」会变成「先刷一次再报错」，
   「刷新令牌失效」还会表现成「被登出」。

> `auth.bootstrap()` 刻意留空（状态由持久化插件还原）：多标签页共用同一份 `localStorage`，
> 若每个标签页启动都预刷一次，第二次就是重放 → 表现为「一开新标签页就被踢下线」。

---

## 文件组织约定

```mermaid
mindmap
  root((src/Whalefleet.UI/src))
    api（RPC 风格方法）
    assets（静态资源）
    components
      common（通用组件，跨业务复用）
      business（业务组件，领域专用）
    composables（复用 Composition 函数）
      useTheme.ts
      useShortcuts.ts
    layouts（应用外壳及其组成部件）
      AppLayout.vue（顶栏 + 侧边栏 + 内容区）
      AppBreadcrumb.vue（顶栏面包屑）
      UserMenu.vue（用户名 / 角色 / 登出）
      AppSidebar.vue（桌面侧栏 + 移动端抽屉）
      SidebarNav.vue（侧边栏菜单内容）
      AuthLayout.vue
    locales（zh-CN / en-US，键必须同步）
    router
      index.ts
      guards.ts（鉴权 + 角色守卫）
    stores（Pinia）
      auth.ts（令牌对 + 用户摘要，持久化）
      host.ts（主机列表 + 分组 + currentId，不持久化）
      theme.ts（主题 + 侧栏折叠，持久化）
      preferences.ts（每页条数等偏好）
    styles
      main.css（设计令牌 + Element Plus 变量桥接 + 页面级动画）
    types（TypeScript 类型）
    utils（纯函数工具，可脱开组件单测）
      breadcrumbs.ts（面包屑层级派生）
      datetime.ts（时间 / 时长格式化）
      host-status.ts（主机三态语义映射 ok / down / idle）
    views（路由对应的页面组件）
```

> 主机作用域请求的 URL 由各 api 模块按显式 hostId 参数拼出。

---

## CSS / UnoCSS 使用约定

- **布局类**优先使用 UnoCSS：`flex`、`grid`、`gap-*`、`p-*`、`m-*`、`w-*`、`h-*`
- **状态类**优先使用 UnoCSS：`hover:`、`focus:`、`active:`、`disabled:`
- **响应式**用 UnoCSS 前缀：`sm:`、`md:`、`lg:`、`xl:`、`2xl:`
- **颜色一律用语义类**（`bg-surface-card` / `text-content-muted` / `border-line-subtle`），
  见上文「语义颜色令牌」。写 `gray-500`、`bg-white` 或 `dark:` 变体都属于绕过令牌层，
  review 时应打回
- **共享外观抽成 shortcut**（`app-card` / `app-card-interactive` / `app-stat-tile` /
  `app-chip` / `app-nav-*` / `app-page-title`），页面里不要重复写卡片边框阴影这类组合
- **避免**写自定义 CSS 文件散落各处；确需全局动画或 Element Plus 覆盖时加到 `styles/main.css`
- **不要新建 `tokens.css` / `overrides.css`**：设计令牌与 EP 桥接已统一收口在 `main.css`
  （历史上 `tokens.css` 与 `uno.config.ts` 各存一份色值，正是漂移的源头）

### 卡片悬浮反馈

可交互卡片统一 `app-card-interactive`，其中包含三件事：

1. 保持位置稳定，悬浮时只改变表面、描边与阴影
2. 描边转品牌色 `hover:border-brand-300`
3. **表面提亮 `hover:bg-surface-card-hover`**

第 3 条是暗色模式下的主要反馈信号——那里 `shadow-md` 几乎不可见，
只靠「阴影变化 + 边框变色」用户会看不出卡片能点。

### 主题色切换实现

品牌色通过 `--brand-50` … `--brand-900` 十个变量注入，UnoCSS 侧映射为
`brand-50` … `brand-900`，因此切换主题色无需改任何组件：

```vue
<!-- 跟随三色主题 -->
<el-button type="primary" class="bg-brand-500 hover:bg-brand-600">Primary Action</el-button>
```

---

## 设计参考

- Element Plus 默认风格（https://element-plus.org）
- Material Design 间距与字号规范
- 现代管理后台惯例：侧边栏 + 顶栏布局（Portainer CE / Rancher / Kuboard 等）


## 全平台视觉基线

以数据密集的运维控制台为方向：中性底色、清晰的卡片层级、少量品牌强调。
保留蓝／绿／紫三色与亮／暗模式，所有主题共用组件结构。

- **令牌层级**：`main.css` 中的 `--space-*`、`--font-*` 为基础刻度；
  `--spacing-page`、`--spacing-panel` 为语义间距；`--control-height`、
  `--table-cell-padding` 为组件尺寸。Element Plus 变量引用同一来源。
- **页面间距**：手机 16px、平板 24px、桌面 32px；面板内边距 20px，手机 16px。
- **字体**：正文使用系统无衬线字体栈，不请求外部字体；页面标题 20／24px，
  表格标题 12px，正文 14px，指标 24px。数字使用等宽数字特性。
- **标题**：`PageHeader` 使用 40px 品牌淡底图标容器；`SectionCard` 使用轻微下沉色的标题区。
- **统计**：`StatCard` 是静态信息卡，不采用可点击卡片的悬浮反馈；警告色引用状态令牌。
- **表格**：表头下沉底色、单元格上下 12px、行悬浮提亮，选中行使用品牌淡底。
- **控件**：默认高度 36px，圆角引用统一刻度，小尺寸控件沿用 Element Plus 的紧凑规格。
  表单、分页、弹窗、禁用态与浮层使用公共主题桥接。
- **动效**：可交互卡片保持位置稳定；键盘焦点环、减少动态效果规则统一由公共样式控制。
- **窄屏**：区块标题区允许折行，弹窗限制在视口内，键值对收为单列。当前表格工具条保留三组结构。0.20.0 手机卡片按 [手机布局](#0200-手机布局计划) 集中筛选和操作。
