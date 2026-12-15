# 0.20.0 移动端适配 · 阶段四之二：0.19.0 新增功能的移动化适配计划

> 基线：`feat/v0.20.0` 已 rebase 到 `feat/v0.19.0`（`1154826`），rebase 收尾提交 `b49aed9`。
> 本计划只覆盖 **0.19.0 新增功能在手机端的呈现**，不重做已完成的 24 页移动适配。
> 本稿为**第 9 版**：按顾问第 2 轮定夺（A2 取甲 / 批次 B 照做）、第 3 轮风险实测结论
> （A1 不挂趋势图、触屏无读点交互）、第 4 轮风险实测结论（A2 不删现有数据、
> 真实指标通路已验证、`el-switch` 口径修正、帮助页锚点）、第 5 轮风险实测结论
> （**概览页点主机卡不跳转的真缺陷**、页头标准家族、A1 改为手机版指标列表）、
> 第 6 轮风险实测结论（A0 跳转目标 = 主机名、手机状态页指标数据源已通、
> A5 桌面零变化已核、D3 四项「修」而非「记」）、第 7 轮修正
> （§1.5 与 A1 的矛盾、D2 守卫口径、「其余页面都中招」的核实结果、
> A0 修完的三项验证、A3b 批次收尾条件）、第 8 轮清理
> （小节编号连续化 §1.1–§1.9、风险表与 D2 的引用同步）后重写。

---

## 一、背景：rebase 带来了什么

`feat/v0.20.0` 原先从 `3cdec7b` 分出，落后 `feat/v0.19.0` 65 个提交。
rebase 后 0.20 分支同时获得了 **0.19.0（性能监控）** 与 **0.18.0（平台与部署配置）** 的成果。

### 1.1 0.19.0 新增的 UI 面（6 个业务组件 + 1 个路由）

| 组件 / 路由 | 落点 | 手机端现状（实测） |
|---|---|---|
| `HostPerformanceCards.vue`（220 行） | `HostDashboardView` **桌面**分支 | ❌ 手机没有；手机只有 0.20 自制的静态「机器性能」卡（核数 / 内存总量） |
| `HostMetricsTrends.vue`（588 行 SVG） | `HostStatusView` **桌面**分支（页签「主机指标」） | ❌ 手机分支仍是「不支持」占位块（实测 390 视口正文命中「不支持」×3）；且该组件的读点交互**触屏不可用**（见 §1.5） |
| `ContainerUsagePanel.vue`（`el-table` 6 列，min-width 合计 ~840px） | `HostStatusView` **桌面**分支（页签「容器占用」） | ❌ 手机端完全没有容器占用的入口 |
| `HostMetricsHelpView.vue`（249 行） | 新路由 `help/host-metrics`（不进侧边栏，靠 URL hash 定位章节） | ⚠️ 390 实测：溢出 0、正文可读，但**本章节目录 6 个锚点链接实测 358×28**，高度不足 44px ⇒ 批次 C1 必修 |
| `SiteSettingsCard.vue` / `PlatformBackupCard.vue` | `SettingsView` | ✅ 与桌面同源单栏；按下方 44px 口径实测：设置页**可见**小目标只剩 1 处真实不足（`input[type=file]` 265×27），其余 14 处是 EP 视觉隐藏的原生控件（`el-radio__original` 等）或 `el-select` 内部 input（外层 wrapper 实测 160×44，已达标） |
| `ReverseProxyDialog.vue` | `ContainerInspectView` / `ComposeDetailView` 的**桌面**分支 | ⚠️ 手机端详情页有「配置」折叠区，但反代入口只在桌面标签页内 |

### 1.2 手机端与桌面端的**口径冲突**（本计划的核心问题）

0.20 的手机分支是自己写的「静态规格」口径，0.19 桌面端是「真实采样」口径：

- 手机「机器性能」：CPU 核数 · 内存总量（静态，来自 `/info`）
- 桌面「性能卡」：CPU% / 内存% / 负载 / 磁盘% / 网络速率 + 短趋势（真实采样，来自 Agent）
- 手机状态页「实时指标」：**「不支持」占位**（沿用 0.19 之前的旧文案）
- 桌面状态页：真实趋势图 + 容器占用页签

⇒ **同一台主机在手机上和桌面上显示两套性能信息，且手机那套是过时的**。
这不是「手机没做」，是「手机上说了假话」——用户拿手机看这台机器，会以为它不支持性能采集。

### 1.3 0.19 worktree 的在途改动（冲突预警）

`feat/v0.19.0` worktree 有**未提交**改动，其中 `ContainerUsagePanel.vue` 改了 **+523 行**，
新增 `ContainerUsageChart.vue`（418 行，容器占用的图表视图）、`IconViewSwitch.vue`（表格/图表切换）、
`SortableTableHeader.vue`（可排序表头）。

⇒ **批次 B（容器占用）与 0.19 的在途改动正面重叠**。
**顾问定夺：批次 B 照做**，但**不改 `ContainerUsagePanel.vue` 本体**，另建手机版组件；
基线锁定 `1154826` 已提交态，0.19 后续提交图表视图后再 rebase 一次。

### 1.4 本轮实测基线（2026-12-03，mock `default` 场景，headless Edge）

| 页面 | 视口 | 页面级横向溢出 | 可见 <44px 目标 | 关键结论 |
|---|---|---|---|---|
| 手机概览 `/hosts/local` | 390×844 | **0** | 1（「全部资源」链接 42×44） | 机器性能 ✓、Docker 情况 ✓、容器列表 ✓（在首屏之下）；页头 20px |
| 手机概览 | 320×568 | **0** | 1（同上） | 卡片**内部**溢出 2 处：`section.app-card` 297/286、`ul.mt-2 grid gap-1` 281/254 |
| 手机状态 `/hosts/local/status` | 390×844 | **0** | 0 | 「不支持」×3 在位；页头 **18px**（比其它手机页矮一号） |
| 手机状态 | 320×568 | **0** | 0 | 同上 |
| 设置 `/settings` | 390×844 | **0** | 1（`input[type=file]` 265×27） | `el-select` 外层 wrapper 160×44 已达标 |

> `dev` 分支无新提交（`git log --oneline feat/v0.19.0..dev` 为空）⇒ **不需要再次 rebase dev**。

### 1.5 顾问第三轮风险的实测结论（决定 A1 选型）

| 风险 | 实测证据 | 结论 |
|---|---|---|
| 手机概览的容器列表「没见过」 | 滚动 `main` 到底部后截图（`dash-bottom.png`）：容器名 + 镜像 + 状态徽章齐全（keycloak / running、blog-web-1 / 已停止、paused-prewarm / 过渡中…） | ✅ 存在且可读，只是位于首屏之下 |
| `HostMetricsTrends` 的读点交互触屏能不能用 | `HostMetricsTrends.vue:537-543` 只有 `@mousemove` / `@mouseleave` / `@keydown` + `tabindex="0"` | ❌ 触屏无 hover、无硬件键盘 ⇒ **读点交互不可用**，5 张图挂上去等于给用户 5 张读不出数值的图 |
| 桌面状态页的「暂停 / 继续」是常驻按钮 | `HostStatusView.vue:544-558` 的常驻 `el-button`；手机端页头只有 `⋯` 菜单（`mobilePageActions`，`HostStatusView.vue:344-347`） | 手机端不设常驻按钮 ⇒ **不挂 `HostMetricsTrends`**（它需要 `paused` prop）⇒ 暂停/继续的问题随之消失 |
| A2 甲的降级信号从哪来 | `HostMetricsState` 七态（`utils/host-metrics.ts:287-303`）：`ok` / `loading` / `no-sample` / `needs-agent` / `stale` / `failed` / `offline`；store 暴露 `state`（`stores/host-metrics.ts:107`）；`hostRows` 提供核数与内存总量（`HostDashboardView.vue:225-251`） | 降级判定用 `metrics.state`：落在 `needs-agent` / `no-sample` / `failed`（即**没有真实读数**）时才显示静态规格卡 |

⇒ **A1 的选型结论（此处为第 3 轮当时的中间结论，已被 §1.8④ 取代）**：
当时定的是「不挂 `HostMetricsTrends`，改挂 `HostPerformanceCards`」；
第 5 轮查实「A1 与 A2 挂同一组件会让手机状态页变成概览页的复制品」后，
A1 改为**新增手机版指标列表**（见 A1）。最终以 **A1** 为准。

### 1.6 44px 触控目标的测量口径（写进计划，避免「按错的尺子验收」）

1. **只统计可见目标**：`display:none` / `visibility:hidden` / `opacity:0` / 尺寸为 0 /
   `aria-hidden="true"` 子树 / 绝对定位到视口外 ⇒ 一律不计。
2. **排除 EP 视觉隐藏的原生控件**：`el-radio__original`、`el-radio-button__original-radio`、
   `el-checkbox__original`、`el-switch__input`——它们的点击由外层 `label` / wrapper 承接，
   量的是**外层**。
   ⚠️ **`el-switch__core` 不在豁免名单里**：它是**可见**的药丸（实测 40×20），
   豁免它等于把一个能看见、也能点到的控件从尺子上抹掉；该量的是外层 `.el-switch`
   （实测 **44×44**，已达标）。
3. **内部原生控件量可交互祖先**：`el-select__input`、`el-input__inner` 量其
   `.el-select__wrapper` / `.el-input__wrapper` 的尺寸（实测设置页 select 外层 160×44，已达标）。
4. **判定**：可见目标的高与宽**都 ≥ 44 CSS px**；纯文字链接触控目标按其可点矩形量。

> 按此口径实测设置页：`.el-radio` 246×44、`.el-radio-button` 44–70×44、`.el-switch` 44×44
> **全部达标**；唯一真实不足的是 `input[type=file]` 265×27。

### 1.7 顾问第四轮风险的实测结论
| 风险 | 实测证据 | 结论 |
|---|---|---|
| A2 甲会不会把「现有数据」删掉 | `hostRows`（`HostDashboardView.vue:225-251`）共 **5 行**：操作系统 / 架构 / 内核 / CPU 核数 / 内存总量 —— 前三行是**规格**（不是性能，永远有值），后两行才是**性能类** | 用户原话是「概览里面**除了现有数据**，还应该像 pc 端差不多」⇒ **规格三行常驻保留**；核数 / 内存总量在有真实读数时由性能卡接管、降级时由静态规格补位。**一行都不删** |
| 真实指标那条路能不能跑通 | `--mock agent` 的 `agent-01`，桌面 1280 实测：5 张卡全部出真值——CPU **19.1%** / 内存 **47.2%**（30.2 GiB / 64.0 GiB）/ 1 分钟负载 **0.84** / 磁盘 **40.7%**（208.2 / 512.0 GiB）/ 网络 下行 **64.7 KiB/s** 上行 **48.3 KiB/s**；状态文案为「更新于…秒前」（`ok`），非 `needs-agent` / `no-sample` / `failed` | ✅ 数据通路可用：A2 在手机端复用同一组件即可拿到真值，无需另接数据源 |
| 真实读数在哪台主机上 | mock `default` 场景的 `local` 是 socket 主机 ⇒ 走平台本地采集；`agent` 场景的 `agent-01` 是 Agent 主机 ⇒ 真实采样 | 手机端验收要**两台都看**：`local`（本地采集）与 `agent-01`（Agent 上报），避免只验到一条路径 |
| 帮助页（0.19 新路由）在手机上能不能用 | `/help/host-metrics` 390 实测：页面级溢出 **0**、正文卡片可读、章节锚点可点；但**本章节目录 6 个锚点实测 358×28**，高度不足 44px | ⇒ 批次 C1 必须修锚点高度（`min-h-11`），不是「看着还行就算过」 |

### 1.8 顾问第五轮风险的实测结论（含一处真缺陷）

**① 页头标准家族的实测基线（18 个手机页，390 视口）**

| 家族 | 页面 | 字号 |
|---|---|---|
| `text-xl`（**标准**） | 概览 / 主机管理 / 用户 / 团队 / 角色 / 仓库 / 审计 / 告警 / 通知 / 最近日志 / 资源入口 / 管理 / 主机概览 / 容器列表（标题 span） | **20px**（14 页） |
| `app-page-title` | 设置页 / 主机指标帮助页 | 18px（`text-lg sm:text-xl` ⇒ 手机 <640px 时 18px） |
| 手写 `text-lg` | 主机状态页 | 18px |
| （误报） | 容器列表页 h1 外壳继承 14px，**可见标题 span 本身是 `text-xl`** | 20px |

设计稿 §3.12 已写明标准：主机概览页头用 `text-xl`，**「与其它手机页同字号」** ⇒
**标准 = 20px**，`app-page-title` 的 `text-lg sm:text-xl` 是唯一的例外来源。

**② 发现真缺陷：概览页点主机卡不跳转**

- 实测：`/overview` 390 视口点击 `button.mobile-host-card__body`，
  路径在 100 / 400 / 1200 / 2500 ms **四个采样点恒为 `/overview`**；
  该按钮在 DOM 里**没有 `aria-label`**。
- 根因：`HostCard` 的 `enterOnActivate?: boolean`（`HostCard.vue:59`）**没有默认值**，
  编译后是 `enterOnActivate: { type: Boolean, required: false }`
  ⇒ **Vue 的 Boolean 缺省转换把「没传」变成 `false`** ⇒
  `onActivate()` 里的 `props.enterOnActivate !== false` **永远不成立** ⇒
  `enter()` 不执行 ⇒ 只 `emit('activate')`，而概览页没监听该事件 ⇒ **点了没反应**。
- 影响面（`grep -rn "<HostCard" src/` 只有 3 处，已逐处核对）：
  - `HostsView.vue:503` —— **显式传 `false`**（主机管理页的批量选择，本意如此）⇒ 不受影响；
  - `OverviewView.vue:336`（手机分支）—— **不传** ⇒ 受影响，**点主机卡不跳转**；
  - `OverviewView.vue:510`（桌面分支）—— 桌面卡走的是 `@click="enter"`，**不经过 `onActivate`** ⇒ 不受影响。
  ⇒ 真正中招的只有**概览页的手机主机卡**这一处，其它 `?: boolean` 组件已排查
  （`FileBrowser.allowWrite` 的两个调用点都**显式传值** ⇒ 不受 Boolean 缺省转换影响）。
- 修法：给该 prop 一个默认值 `withDefaults(..., { enterOnActivate: true })`
  ⇒ 概览页恢复「点主机进该主机资源入口」，主机管理页显式传 `false` 的语义不变。
  桌面分支走的是 `@click="enter"`，不受影响。
- **回归面已核对**（顾问第九轮问的「默认翻转会不会带坏主机管理页」）：
  - `tests/mobile-top-consistency.spec.ts` 四条规则里**没有一条**断言 `enterOnActivate`
    （它断言的是「动态区无吸顶条」「三个子页都挂活动标签」「主机卡给机器性能 / Docker 情况两行」
    「详情页三段」）⇒ 加默认值不会撞它；
  - `HostsView.vue:503-514` 显式 `:enter-on-activate="false"` + `@activate="selectMobileRow(row)"`
    ⇒ 主机管理页「点卡片＝切选区 / 打开编辑」的语义**原样保留**；
  - ⇒ 真正的风险只有「概览页恢复导航」这一处**预期内**的行为变化。

**③ 44px 探针口径已与 §1.6 对齐**

- 豁免名单由 `el-switch__core` 改为 `el-switch__input`（前者是**可见**药丸 40×20）；
  `el-select__input` / `el-input__inner` 量可交互祖先。
- 按修正口径复测 `/settings` 390：可见小目标 = **1**（`input[type=file]` 265×27），
  与 §1.6 一致。

**④ A1 与 A2 若挂同一组件，状态页会变成概览页的复制品**

⇒ A1 改为**手机版指标列表**（新增组件，读同一个 store，「当前值 + 迷你走势」，
一行一个指标），与概览页的**卡片网格**在形态上区分开；两页数值仍同源同值。

### 1.9 顾问第六轮风险的实测结论

| 风险 | 实测证据 | 结论 |
|---|---|---|
| A0 修好 prop 后，跳转目标对不对 | 后端 `HostQueryService.Map`：`new HostOverviewSummary(Id: host.Name, Name: host.Name, ...)` ⇒ **`HostOverview.id` 就是主机名**（不是 Guid），与 AGENTS.md「`hostId` 就是 `DockerHost.Name`」一致；mock 的 `hosts/list` 同样 `id === name` | ✅ A0 修好后应跳到 `/hosts/prod-01/dashboard`（主机名），**验收时按这个断言**，不是按 Guid |
| A1 的手机版指标列表在手机上有数据吗 | `/hosts/agent-01/status` 390 实测：页面发出 **`POST /api/v1/hosts/agent-01/metrics`（1 次）** ⇒ 手机状态页的 `useHostMetricsStore` 已被填充（此刻页面上仍是「不支持」占位，是因为组件还没换） | ✅ 数据源在手机上通；A1 只需换呈现，不需要另接数据 |
| A5 改 `app-page-title` 会不会动到桌面 / 打破测试 | 全仓前端测试 grep `text-lg` / `18px`：**只命中 `mobile-top-consistency.spec.ts:12` 的一段注释**（讲的是动态区吸顶条，不是页头字号），**没有任何测试断言页头 18px**；且 `text-lg sm:text-xl` → `text-xl` 只改 base（<640px），≥640px 本来就是 `sm:text-xl` | ✅ 桌面零变化、无测试要改 |
| D3 里「复验」到底修不修 | —— | **修**。320 概览的 2 处卡片内溢出、「全部资源」链接 42×44、帮助页锚点 28px、设置页 `input[type=file]` 265×27 —— 四项**都要修**，不是只记录；否则验收第 3 条必然挂 |

---

## 二、适配范围与批次

### 批次 A：性能口径对齐 + 顶部统一（最高优先）

**目标**：手机端不再显示「不支持」，改为与桌面同源的**真实指标**；顶部标题层级统一。

| 项 | 内容 |
|---|---|
| A0 | **修「概览页点主机卡不跳转」**（§1.8② 实测到的真缺陷）：`HostCard` 的 `enterOnActivate?: boolean` 加默认值 `withDefaults(..., { enterOnActivate: true })`。这是用户原话「概览里面……还可以点进去」的落地前提 ⇒ 本批次必须先修。**修完必须验三件事**：① `pnpm test` 全绿（尤其 `mobile-top-consistency.spec.ts`——主机管理页的批量选择靠 `enter-on-activate="false"`，加默认值不能把它带坏）；② 重跑点击实测，路径应变为 **`/hosts/prod-01/dashboard`**（主机名）；③ `HostsView` 的行选择行为不变 |
| A1 | `HostStatusView` 手机分支：删除「实时指标 = 不支持」占位块，改为挂**手机版指标列表**（新增组件，读同一个 `useHostMetricsStore`，「当前值 + 迷你走势」，一行一个指标）。**不挂 `HostMetricsTrends`**：它的读点只由 `@mousemove` / `@keydown` 驱动（`HostMetricsTrends.vue:537-543`），触屏没有 hover、也没有硬件键盘 ⇒ 挂上去是 5 张读不出数值的图；它还需要 `paused` prop，而桌面的「暂停 / 继续」是常驻按钮，手机端不设常驻按钮。**也不挂 `HostPerformanceCards`**：那是概览页的卡片网格，手机状态页再挂一次就成了概览页的复制品（§1.8④） |
| A2 | `HostDashboardView` 手机分支：静态「机器性能」卡替换为 **`HostPerformanceCards`**（与桌面同组件同数据）。**顾问定夺：取甲——只留真实卡，静态规格（核数 / 内存总量）仅在真实指标不可用时作为降级态显示**，不两块并存（避免同一台机器出现两个内存数字） |
| A2b | 降级判定用 `metrics.state`（`stores/host-metrics.ts:107`）：落在 `needs-agent` / `no-sample` / `failed`（**没有真实读数**）时才显示静态规格卡，其余状态只显示真实卡 |
| A2c | **现有数据一行不删**（用户原话「概览里面除了现有数据」）：`hostRows` 的 5 行里，**操作系统 / 架构 / 内核**是规格不是性能 ⇒ **常驻保留**；**CPU 核数 / 内存总量**是性能类 ⇒ 有真实读数时由性能卡接管，降级时补位 |
| A3 | 窄屏排布：`HostPerformanceCards` 桌面是 `sm:grid-cols-2 xl:grid-cols-3`，手机单列；5 张卡的 `MetricSparkline` 必须是**当前值 + 迷你走势**，不引入读点交互（触屏不可用）。**390 / 320 必须实测**：若出现横向溢出或文字压扁，改「指标纵向列表」而不是硬塞 |
| A3b | **批次 A 的收尾条件**（避免「写完就算做完」）：A1 的手机版指标列表是**本批次新建**的组件，落地后必须在 390 视口对 `local` 与 `agent-01` 各截一张，确认① 指标出真值、② 页面里**不再出现「不支持」**、③ 横向溢出 = 0、④ 与状态页不是概览页的复制品——**这四条没实测过，批次 A 不算完成** |
| A4 | 降级口径：Agent 未接入 / 采集失败时显示「—」并给出原因（沿用 0.19 的 `MISSING` 与 `useHostMetricsStatus` 的七种状态），**不显示 0** |
| A5 | 顶部统一（用户此前明确要求「动态的顶部，与其他的不一样，统一风格」）：标准 = **20px（`text-xl`）**，设计稿 §3.12 已写明「与其它手机页同字号」。实测偏离 2 处 ⇒ ① `HostStatusView` 手机分支页头 `h1`（现 `text-lg` / 18px）→ `text-xl`；② `uno.config.ts` 的 `app-page-title`（现 `text-lg sm:text-xl` ⇒ 手机 18px）→ 改 `text-xl`：**只影响 < 640px，桌面（≥640px 本来就是 `sm:text-xl`）零变化**，一处同时覆盖设置页与主机指标帮助页 |

### 批次 B：容器占用进手机

| 项 | 内容 |
|---|---|
| B1 | `HostStatusView` 手机分支新增「容器占用」区（不用页签，手机单栏纵向） |
| B2 | 新增手机版容器占用组件（**不改 `ContainerUsagePanel.vue`**）：桌面 `el-table` 6 列、min-width 合计 ~840px，手机端改**卡片呈现**（参照 `MobileResourceCard` 口径），不靠内部横向滚动 |
| B3 | 容器占用是**只读**面板，手机端不提供任何操作入口 |
| B4 | **数据源已确认同源**：`src/Whalefleet.UI/src/stores/container-usage.ts` 在 `1154826` 已提交态即存在（`git ls-tree` 核实），`ContainerUsagePanel` 读 `useContainerUsageStore()`，store 走 `getContainerUsage(target)` 的 API 层 ⇒ 手机版组件**读同一个 store**，与桌面同源同值，不另起通道 |

### 批次 C：帮助页与入口补齐

| 项 | 内容 |
|---|---|
| C1 | `HostMetricsHelpView` 手机端适配：390 实测溢出 0、正文可读，但**本章节目录 6 个锚点实测 358×28** ⇒ 锚点高度必须补到 ≥ 44px（`min-h-11`）；另确认章节锚点跳转不被 `scrollBehavior` 吞掉、外链打开正常 |
| C2 | 手机端「缺值 → 配置帮助」的入口：桌面在页脚浮层里，手机没有页脚 ⇒ 用 `useHostMetricsStatus` 的状态文案说清「为什么是 —」（`needs-agent` / `no-sample` / `failed` / `stale` / `offline` 七态各有各的处境），并在需要时给出「配置帮助」入口（`/help/host-metrics`） |
| C3 | `ReverseProxyDialog` 在手机容器详情 / 编排详情的可达性 |

### 批次 D：守卫与实测

| 项 | 内容 |
|---|---|
| D1 | 新增守卫 spec：手机分支不得再出现「不支持」占位文案（`status.unsupported` / `status.realtimeHint`） |
| D2 | 新增守卫 spec：**概览页**手机分支必须引用 `HostPerformanceCards`（防止它退回桌面专属）。⚠️ 只管概览页：手机状态页按 A1 用的是**手机版指标列表**，不是这个组件 |
| D3 | 390 / 320 视口实测：页面级横向溢出 = 0、按 §1.6 口径可见触控目标 ≥ 44px、容器占用卡片可读 |
| D3a | **修掉** 320 概览的 2 处卡片**内部**溢出（`section.app-card` 297/286、`ul.mt-2 grid gap-1` 281/254）—— 页面级溢出虽是 0，但内容被卡片裁掉，读者看到的是「少了一截」 |
| D3c | **探针口径随尺子走**：§1.6 的豁免名单与祖先规则要落进仓库里的探针脚本（本轮用的是 `/tmp` 临时脚本，口径已与 §1.6 对齐但**不落盘**⇒ 下一个人会重犯「`el-switch__core` 被豁免」这个错）。批次 D 把探针固化到 `scripts/` 下，D3 每次都用它 |
| D3b | **两条采集路径都要验**：`local`（socket 主机，走平台本地采集）与 `agent-01`（Agent 主机，走 Agent 上报）各截 390 一张，确认**指标出真值**（概览页＝`HostPerformanceCards` 的卡片，状态页＝A1 的手机版指标列表）、且与桌面同值（桌面实测值见 §1.7） |
| D3d | **修掉**「全部资源」链接 42×44（宽 < 44）：补 `min-w-11`（高度已有 `min-h-11`） |
| D4 | 桌面回归：1280 视口下性能卡 / 趋势图 / 容器占用与 rebase 前一致 |
| D5 | **修掉** 设置页 `input[type=file]` 265×27（高度 < 44）：文件选择控件补触控高度 |

---

## 三、明确不做的事

| 不做 | 理由 |
|---|---|
| 不改后端 / 不改 0.19 的采集与聚合逻辑 | 0.19 还在优化界面，动它会持续冲突 |
| 不做 `ContainerUsageChart` 图表视图的手机适配 | 该组件尚未提交（418 行在途），等提交后单独评估 |
| 不做 `IconViewSwitch`（表格/图表切换）的手机适配 | 同上，且手机端默认就是卡片形态 |
| 不重做已完成的 24 页移动适配 | 本轮只补 0.19 新增面 |
| 不动桌面分支的结构 | 桌面已有页签结构与真实组件，手机端另起分支实现 |
| 不部署 / 不推送 | 与既有约定一致，提交只留在本地分支 |

---

## 四、验收口径

1. `pnpm lint` = 0 错误；`npx vue-tsc -p tsconfig.app.json --noEmit` 与基线逐文件对比无新增；
   `pnpm test` 全绿；`pnpm build` 成功；词条中英键集合一致（经 `scripts/merge-locale.mjs` 合并）。
2. 手机端**不再出现**「宿主机级 CPU / 内存 / 网络不支持」；性能数据与桌面同源同值；
   没有真实读数时显示静态规格卡 **且**给出状态原因（`needs-agent` / `no-sample` / `failed` …），
   **不显示 0**。
3. 390 与 320 视口下：页面级横向溢出 = 0；**按 §1.6 口径**可见触控目标 ≥ 44px；容器占用卡片可读可滚；
   下列四项**必须已修**（不是「记录」）：320 概览的 2 处卡片内溢出、「全部资源」链接 42×44、
   帮助页章节锚点 28px、设置页 `input[type=file]` 265×27；
   `local` 与 `agent-01` 两条采集路径的手机端读数与桌面同值。
4. 桌面端性能卡、趋势图、容器占用与 rebase 前行为一致（1280 视口复验）。
5. 概览页点主机卡能进该主机资源入口（实测：点击后路径变为 `/hosts/<hostId>`，
   卡片按钮带 `aria-label`）——用户原话「还可以点进去」的落地验收。
6. 文档：`docs/v0.20.0/mobile-progress.md` 补记本轮实测数字。

---

## 五、风险与依赖

| 风险 | 应对 |
|---|---|
| 0.19 提交在途改动后需再次 rebase | 批次 B/C 只碰手机分支与新组件，**不改 `ContainerUsagePanel.vue` 本体** |
| A1 若仍挂 `HostMetricsTrends`，390 / 320 下读点不可用 | **已定**：A1 不挂它，改为**手机版指标列表**（当前值 + 迷你走势，触屏可用）；概览页才用 `HostPerformanceCards` |
| 0.18 的 `PlatformBackupCard` / `SiteSettingsCard` 已随 rebase 进入分支 | 与桌面同源单栏，本轮只需按 §1.6 口径复测（已知 1 处 `input[type=file]` 不足） |
| `HostPerformanceCards` 依赖 `useHostMetricsStore` 的轮询链 | 该链在 `AppLayout` 里驱动（`AppLayout.vue:101-133`），手机壳已保留（rebase 时并集保留）⇒ 手机端进入主机作用域即有数据 |
| mock 的模块级会话状态在整页跳转后归零 | 已修：身份从令牌还原、refresh token 集合与账号偏好落 `sessionStorage`（`mocks/handlers/auth.ts`），实测整页跳转后仍停在目标页 |
| 0.19 基线测试数 | 已记录：65 文件 / 1538 用例全绿，作为后续对比基线 |
