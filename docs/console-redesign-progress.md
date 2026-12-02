# 控制台改版 · 进度文档

本次改版的实施决策、验收结果和后续整合记录见下文。Windows 阶段的测试结果保留作历史记录。

---

## 1. 目标与范围

把 Whalefleet 的**控制台外壳**与**容器列表页**改成那种「数据密集的运维控制台」形态：
暗色紧凑密度、顶部状态筛选 chips（带计数）、按 Compose 项目分组的容器表、侧栏主机状态卡、底部常驻状态栏。

- **在范围内**：外壳（`AppLayout` / `AppSidebar` / `SidebarNav`）+ 容器列表页 + 支撑它们的后端契约
  （容器列表补 `composeProject` / `exitCode` / 分面计数）。
- **不在范围内**：镜像 / 卷 / 网络 / 主机四个列表页**只被动**吃到密度改版，不改信息结构。
- **不在范围内**：上一轮的 Logo 重绘（造型 F1 已定、渐变 I1–I3 已生成但未交付，
  文件在 `docs/brand/candidates/brand-I-*.png`）——保持原样，不动。

---

## 2. 用户已确认的决策（实施中不得擅自变更）

| # | 决策 |
|---|------|
| D1 | 四项借鉴点全要：Compose 分组、状态 chips + 计数、底部状态栏 + 侧栏主机卡、紧凑密度 |
| D2 | 额外要求「**列表 ↔ Compose 分组**」切换 |
| D3 | 前后端都可改 |
| D4 | **优先用 el-table**；只有它确实做不到时才自研表格，**且自研方案必须先交用户审核** |
| D5 | 单独工作目录 + 单独分支 + 单独进度文档 |
| D6 | 「失败」初始口径 = 已停止且退出码 ≠ 0，OOM 计入失败（实施时的 143 例外见 D10） |
| D7 | 独立容器（非 Compose）在分组视图里**平铺置顶**，不给「独立容器」组标题 |
| D8 | 密度**不提供**用户开关，直接改令牌 |

### 实施中新增的决策（由预研 / 代码事实推出，均不与 D1–D8 冲突）

| # | 决策 | 依据 |
|---|---|---|
| D9 | **分组行用方案 A（el-table 树形数据）**，不用 B（合成组行），**不进入自研表格** | 阶段 0 六条判据逐条实测通过（见 §5.3），A/B 都达标时按 D4 取改动更小者 |
| D10 | 「失败」判定收敛为 **退出码 ∉ {0, 143}**（≠ 计划字面口径） | 计划字面写「退出码 ≠ 0」，但仓库既有 mock 夹具写明 `exitCode: 143 // SIGTERM：正常停止，不是失败`；照字面实现会让每个 `docker stop` 过的容器都进「失败」桶。143 = `docker stop` 的 SIGTERM（128+15），表示「被要求停下」而非自己崩 |
| D11 | mock 的 `all=false` 口径**对齐后端**（运行类 = running/paused/restarting），并相应修正 `mock-contract.spec.ts` 的断言 | 原 mock 对旧契约 `all=false` 用的是严格 `state === 'running'`，**与后端不一致**（后端 `StateFilter.Running` → `IsRunning` 含 paused/restarting）。mock 的职责是复刻后端，不是比后端更严 |
| D12 | 后端分面计数**追加按项目维度的统计**（`counts.byProject`），让组摘要跨页也真实 | 分页在服务端、分组在前端 → 一个 Compose 项目可能跨页断开。若组摘要只按当前页子行统计，「N of M running」会变成「1 of 1」这种看着正常、实则误导的数字。与分面计数同源（同一份内存集合、状态筛选之前），**零额外 Docker 调用** |
| D13 | 组级三态复选框改用 **EP 原生树形选择**（`checkStrictly` 默认 false → 勾父行级联到子行，半选由 EP 维护） | 计划阶段 0 的 spike 提过「自定义列 + 页面自管 `Set<string>`」。改用 EP 原生后：折叠箭头、级联、半选、`reserve-selection` 跨轮询保持，全都是 EP 维护——自研那套要自己复刻这四件事，且必然与 EP 的选择状态漂移。**代价**：选择列**不能设 `selectable`**（设了组行复选框会变灰点不动） |
| D14 | `ContainerListTable` 的**插槽必须只有一个根元素** | EP 的列组件会把插槽内容用「假行」再渲染一份到隐藏测量容器 `.hidden-columns`；插槽返回多个根（`v-if`/`v-else` 编译成 Fragment）时那份副本会一起被带进去，于是页面里多出一个空按钮、点击它发出的是空行。见 §5 阶段 4c 的 E1 |
| D15 | **状态筛选从工具条搬到页头**（chips），工具条只留「行的」控件 | 计划 §4.2 / §3 的布局图明确画在页头右侧。工具条是**行的**操作区（搜索、批量、刷新、列设置）；把状态档位塞进去会让筛选离表格更远，而且两者混在一排里时工具条会被读成「筛选栏 + 操作栏」的一锅端。⚠️ 这与 `AGENTS.md` 既有约定（「工具条三组：筛选 = 搜索 → 状态下拉 → 命中计数」）不一致——**阶段 5 要同步改 AGENTS.md** |
| D16 | 组级「停止整个项目」**复用既有端点** `POST /api/v1/hosts/{hostId}/composes/stop`，不新增 | 该端点早就存在（编排详情页与编排列表页都在用），语义正是「停掉全部服务、容器保留」。计划 §3 把它写成「要做」，但没说要新写端点——实际不需要。⚠️ 它停的是**整个项目**（跨页，与分页无关），因此确认文案必须与单容器版**分开写**，否则用户会以为只停了一个 |

---

## 3. 阶段状态表

| 阶段 | 内容 | 状态 |
|---|---|---|
| -1 | 工作区准备（worktree + 分支 + 进度文档 + 基线） | ✅ 已完成 |
| 0 | 技术预研：el-table 能不能做出 树形组行（6 条判据） | ✅ 已完成（结论：方案 A） |
| 1 | 后端契约：`composeProject` / `exitCode` / 分面计数 / `state=failed` | ✅ 已完成 |
| 1b | 前端契约同步 + mock 复刻（types/api / api / utils / mocks） | ✅ 已完成 |
| 2 | 密度改版（令牌级） | ✅ 已完成 |
| 3 | 外壳（侧栏主机卡 + 底部状态栏 + 侧栏分组样式） | ✅ 已完成 |
| 4 | 容器页 改版（chips + 视图切换 + Compose 分组 + 偏好 + mock） | ✅ 已完成 4a–4d |
| 5 | i18n 词条 + `ui-guidelines.md` + `AGENTS.md` | ✅ 已完成（阶段 5） |
| 6 | 全量校验与收尾 | ✅ Windows 构建及 mock 走查已完成，真实 Docker 补验见 L5 |

---

## 4. 工作区与分支

| 项 | 值 |
|---|---|
| 分支 | `feat/console-redesign`（基于 `dev` @ `3e99769`） |
| 工作目录 | 主工作树（嵌套 worktree `.worktrees/feat-console-redesign` 已于 2026-12-02 移除） |
| 主仓库 `dev` | 11 月 28 日实施期间保持原分支，后续整合见第 10 节 |

### ⚠️ 跨平台注意事项（实测）

11 月 28 日的工作树登记使用 Windows／NAS 路径。12 月 2 日在 Linux 重新检出同一分支，旧目录另存为 `.worktrees/feat-console-redesign-windows-backup`。

### ⚠️ 前端工具链在 NAS 上的三个坑（实测，阶段 2–4 会反复用到）

| 坑 | 现象 | 处理 |
|---|---|---|
| **musl / glibc 原生绑定不匹配** | `node:22-alpine` 里 `vite` / `vitest` 报 `Cannot find native binding` | 依赖树里有三个 glibc 原生包：`@rollup/rollup-linux-x64-gnu`、`@oxc-parser/binding-linux-x64-gnu`、`@napi-rs/lzma-linux-x64-gnu`。从 npm registry 取同版本 musl 变体解包，放进 `.pnpm/<pkg>/node_modules/<scope>/` 与顶层 `node_modules/<scope>/` 两处（**node_modules 是 git-ignored 区域**）。esbuild 的 `@esbuild/linux-x64` 是静态 Go 二进制，musl 上通用，无需变体 |
| **NFS 上 Vite 收不到文件变更** | 改完代码，dev server 仍发**旧的 transform 结果**——看起来像「改了没生效」 | 仓库在 NFS 上，chokidar 的 inotify 不生效。用临时配置 `src/Whalefleet.UI/vite.spike.config.ts`（`server.watch.usePolling = true`）启动 dev server。⚠️ **该文件是临时产物，最终提交前必须删除** |
| **同一命令连开两个 Edge 无头实例** | 第二个实例静默失败（profile 锁） | 每次截图用**独立 profile 目录**；或每次单独一条命令 |

---

## 5. 每阶段完成记录

### 阶段 -1 · 工作区准备

- **做了什么**：
  - `git worktree add .worktrees/feat-console-redesign -b feat/console-redesign dev` → 成功（`3e99769`）。
  - 主仓库核对：`git status --short --untracked-files=all` 为空、分支仍为 `dev` ✅。
  - 建本进度文档。
  - 前端依赖：worktree 内 `pnpm install` **不可行**（本机无 pnpm；主仓库 `node_modules` 是 Linux 侧 pnpm 安装的，Windows 侧悬空）。
    改为在 NAS 上用**相对符号链接**把 worktree 的 `node_modules` 指向主仓库那份
    （`src/Whalefleet.UI/node_modules -> ../../../../src/Whalefleet.UI/node_modules`）。
- **基线快照（后续一切对比的基准）**：

| 检查 | 命令 | 基线值 | 备注 |
|---|---|---|---|
| 前端类型错误（逐文件） | `npx vue-tsc -p tsconfig.app.json --noEmit` | **40 个错误 / 19 个文件** | 逐文件计数存于 worktree 根 `.vuetsc-baseline.txt`（临时文件，提交前删除）。`pnpm typecheck` 是空跑（solution 形态 tsconfig），必须带 `-p tsconfig.app.json` |
| 前端单测 | `vitest run` | **807 条全绿 / 45 个文件** | |
| 前端 lint | `eslint . --max-warnings 0` | 退出码 0 | |
| 后端构建 | `dotnet build -c Release --nologo` | **0 错 / 47 个既存 CA2026 警告** | 警告全在集成测试项目；增量构建只报被重编译文件的警告，全量要 `-t:Rebuild` |
| 后端单测 | `dotnet test`（UnitTests） | 容器相关 83 条全绿 | 集成测试需真实 Docker，本机（Windows）无 `docker` 命令，**未能运行** |

- **NAS 只读属性**：worktree 内 `obj/` / `bin/` 产物在 SMB 上带 ReadOnly 属性，重复构建会 `UnauthorizedAccessException`。
  每次 `dotnet build` 前必须先清只读位（脚本见 §5.7）。

### 阶段 0 · 技术预研：el-table 的 树形组行

- **做法**：临时 spike 视图 `src/Whalefleet.UI/src/views/__spike_container_grouping.vue` + 临时路由
  `/__spike/container-grouping`，夹具 = 2 个 Compose 项目 × 3 容器 + 2 个独立容器（8 个容器）。
  **A（树形数据）与 B（合成组行 + span-method）并排实现**，同一份夹具、同一组开关。
- **实测环境**：MyPC 上 `node:22-alpine` 容器跑 vite dev server（端口 30131），
  Windows 侧用 Edge 无头（`--headless=new --screenshot`）出图。
  截图存于 `.worktrees/spike-shots/`（**worktree 之外**，不污染仓库）。

#### 六条判据逐条结论（A 与 B **都达标**）

| # | 判据 | A 树形数据 | B 合成组行 |
|---|---|---|---|
| 1 | 组行跨列显示「项目名 · Compose · N of M running」且不折行 | ✅ `span-method` 首列 `colspan=7`（名称…创建），单行不折 | ✅ 同左 |
| 2 | 组级三态复选框可用（全选 / 半选 / 未选），点它能选中或取消组内全部 | ✅ 交互测试 3 条断言通过 | ✅ 同左 |
| 3 | 子行有缩进，名称仍可点击进详情 | ✅ 缩进由 EP 树形提供；名称仍是 `<button>` | ✅ 缩进要自己加 `padding-left` |
| 4 | 组行右侧有独立动作区（停止项目 / 更多），不与子行动作混淆 | ✅ 动作列**不参与合并**（`column-key="actions"` 认列） | ✅ 同左 |
| 5 | 排序 / 列显示开关 / 分页 / 空态在两种视图下都不坏 | ✅ 隐藏 3 列后合并列数自适应 7→4；空态显示「暂无数据」 | ✅ 同左 |
| 6 | 既有 `container-list-table.spec.ts` / `render-smoke.spec.ts` 仍绿 | ✅ 全量 807 条绿 | ✅ |

#### 结论：**选 A（树形数据）**，不进入自研表格（D4 的前置条件未触发）

理由：
1. **折叠与缩进由 EP 原生提供**——B 要自己造折叠按钮、自己判断哪些子行要隐藏、自己算缩进；
   A 的 `default-expand-all` / `toggleRowExpansion` / 树形缩进是现成的。
2. **A/B 的代价相同处**（都要放弃 `type="selection"`、自管选择态 `Set<string>`）不构成差异。
3. **A 的两个实现约束**（写进正式实现）：
   - 树形要求 `row-key` 稳定唯一 → 组行用 `group:{project}`、子行用容器 ID；
   - **列合并范围不能靠数索引**：动作列用 `column-key="actions"` 认列，
     合并列数从「当前渲染列数」算（少算一列就会把动作列一起吃掉，症状是「组行右边空着」）。

#### 预研期间撞到的三个真问题（已写进正式实现的约束）

| # | 问题 | 症状 | 结论 |
|---|---|---|---|
| P1 | EP 的树形前缀（箭头 + 缩进）是**行内元素**，而单元格内容用了块级 `flex` 容器 | 箭头与复选框被拆成**两行** | 单元格内容必须用 `inline-flex`（+ `whitespace-nowrap`） |
| P2 | `span-method` 对「非首列」一律返回 `colspan: 0`，会**把动作列一起吃掉** | 组行右侧空着，表头却完全正常 | 动作列显式放行，且**用 `column-key` 认列**（列可见性一变索引就变） |
| P3 | 渲染列数少算一列（漏了常驻的「状态」列） | 「放行最后一列」放行成了「创建」列 → 组级动作不显示 | 合并列数与放行逻辑都必须由**同一份列定义**派生，不能两处各数一遍 |

### 阶段 1 · 后端契约

- **做了什么**：
  - 新增 `src/Whalefleet.Application/Containers/ContainerStatus.cs`：
    `IsRunning(state)`（running / paused / restarting）、`ParseExitCode(status)`（认 `Exited (` 与 `Dead (` 两种写法）、
    `IsFailed(state, exitCode)`（排除 0 与 143）。
  - `ContainerSummary` += `ComposeProject` / `ExitCode`；`ContainerListResult` += `Counts`；
    新增 `ContainerListCounts(All, Running, Stopped, Failed)`。
  - `ContainerStateFilter` += `Failed`；`Stopped` 语义收敛为「未运行 **且** 非失败」。
  - `ContainerService`：守护进程调用固定 `All = true`（分面计数要全量，状态筛选仍在内存里做）；
    `Filter` 拆为 `ApplyProjectScope` / `ApplySearch` / `ApplyState`；新增 `CountFacets`（**在状态筛选之前**统计）；
    `MapSummary` 补字段 + 新增 `MapComposeProject`（读 `ComposeLabels.Project`，空串 → `null`）。
  - 单测：新增 `ContainerStatusTests.cs`、`ContainerListFacetTests.cs`；扩展 `ContainerEndpointsTests.cs`
    （分面计数四档互斥可加 / 计数不受状态筛选影响 / `state=failed` 只返回失败容器）。
- **验证**：`dotnet build -c Release` **0 错**；容器相关单测 **83 条全过**；集成测试项目编译 0 错
  （**集成测试未运行**：本机无 Docker，见 §7 L5）。
- **提交 hash**：见 §9。

### 阶段 1b · 前端契约同步 + mock 复刻

- **做了什么**：
  - `types/api.ts`：`ContainerSummary` += `composeProject` / `exitCode`；`ContainerListResult` += `counts`。
  - `api/container.ts`：`ContainerStateFilter` 联合类型加 `'failed'`。
  - `utils/container-status.ts`：新增 `parseExitCodeFromStatus` / `isFailedContainer` / `countContainerFacets`
    （与后端同口径，供 mock 与界面共用——**解析/判定/计数各只有一个实现**）。
  - `mocks/data/containers.ts`：`toSummary` 补 `composeProject` / `exitCode`。
  - `mocks/handlers/containers.ts`：列表过滤顺序改为「项目范围 → 搜索 → 状态」（与后端一致）、新增 `failed` 筛选、
    响应补 `counts`。
  - `tests/mock-contract.spec.ts`：修正 `all=false` 的断言口径（D11）。
- **验证**：`vue-tsc` 仍为 **40 个错误**，与基线**逐文件一致** → 契约改动未引入新类型错误；
  `vitest run` **807 条全绿**（含 mock 契约测试）。

### 阶段 2 · 密度改版（令牌级）

- **做了什么**：
  - `styles/main.css`：`--spacing-page` space-8→6、`--spacing-panel` 5→4、`--control-height` 2.25rem→2rem、
    `--table-cell-padding` 3→2、`--header-h` 4rem→3.5rem；
    EP 表格覆盖 `.el-table .cell{padding:0 8px}` 与 `.el-table .el-table__cell{padding-block:var(--table-cell-padding)}`；
    对话框与 kv 表留白收窄。
  - **顶栏高度三处硬编码改为令牌**：`AppLayout.vue` 用 `h-[var(--header-h)]`、`AppSidebar.vue` 用
    `top-[var(--header-h)]` + `h-[var(--sidebar-h)]`；新增 `--statusbar-h` / `--sidebar-h`
    （侧栏高度算式放令牌里：UnoCSS 多 `var()` 任意值容易生成失败）。
  - `uno.config.ts`：`app-page` / `app-stat-tile` / `app-page-title` 收窄；
    `SidebarNav.vue` 菜单项 `py-1.5`、分组标签 10px + `tracking-[0.14em]`；`PageHeader.vue` `mb-4 sm:mb-5`。
- **验证**：`vite build` 成功（8.21s），**产物 CSS 确认三个布局类均生成**（UnoCSS 主题变量写错是编译期静默失败，
  必须验产物）；实机截图 `density-containers.png` 通过；vitest 807 绿、lint OK、vue-tsc 与基线逐文件一致。

### 阶段 3 · 外壳（主机卡 + 底栏）

- **做了什么**：
  - 新增 `layouts/HostStatusCard.vue`：主机名 + 状态点 + 运行 N/M + 核数 + **内存上限** + 查看状态 →；
    离线显示「—」而不用 0；**全局作用域整卡不渲染**；路由参数用 `currentHost.id`。
  - 新增 `layouts/AppStatusBar.vue`：左 mock 标记 / 中 主机·Docker 版本·运行/总数·核数 / 右空；
    **不显示**应用版本、内存占用、后端连接状态（没有数据源）；`fixed inset-x-0 bottom-0 z-30 hidden lg:flex`。
  - `AppLayout.vue` 挂载 `AppStatusBar`，内容区加 `lg:pb-[var(--statusbar-h)]` 让位
    （根布局 `min-h-screen` 时内容一长就滚文档，flex 末位子元素会被推出视口 → 底栏必须 `fixed`）。
  - `AppSidebar.vue` 挂载 `HostStatusCard`；词条新增 `sidebar.hostCard.*` 与 `statusbar.*`（中英两文件同步、行号对齐）。
- **验证**：vitest 807 绿、lint OK、vue-tsc 逐文件一致；
  实机截图 `shell-host-scope.png`（底栏 + 主机卡齐现）与 `shell-global-scope.png`（全局作用域正确隐藏）。

### 阶段 4a · 后端 `counts.byProject`（D12）

- **做了什么**：
  - `ContainerListCounts` 增加 `ByProject`（`IReadOnlyDictionary<string, ContainerProjectCount>`，init 属性，
    默认空字典 → 既有构造调用不受影响）；新增 `ContainerProjectCount(Total, Running)`。
  - `ContainerService.CountFacets` **一趟循环**同时产出四档计数与按项目计数——
    两者的口径必须完全一致（都在状态筛选之前），分成两遍统计迟早会漂；
    不属于任何 Compose 项目的容器归到**空串键**；键按**序数升序**输出（接口输出必须稳定）。
  - 前端契约同步：`types/api.ts` 加 `ContainerProjectCount` 与 `counts.byProject`；
    `utils/container-status.ts` 新增 `countContainerProjects`（与后端同口径，供 mock 与界面共用）；
    `mocks/handlers/containers.ts` 的 `counts` 补 `byProject`。
  - `docs/api-spec.md`：补齐容器列表响应契约（`composeProject` / `exitCode` / `counts` / `byProject`）、
    `state=failed` 档与「失败」口径——阶段 1 的字段此前**没有进文档**。
  - **顺带修掉一个 mock 的既有缺陷**：容器列表排序排的是「搜索后」而不是「状态筛选后」的集合，
    于是「选了状态档又点表头排序」会让状态筛选失效（列表里又冒出运行中的容器）。
    后端的顺序是「项目范围 → 搜索 → 状态 → 排序 → 分页」——已按后端对齐并补了守卫用例。
- **验证**：`dotnet build -c Release -t:Rebuild` **0 错**（40 个警告全部是既存 CA1014/CA1307/CA2208/CA2026/CA1861，
  **无一条来自本次改动的文件**）；UnitTests **743 条全过**（新增 4 条）；
  `vitest run` **814 条全绿 / 45 文件**（新增 7 条）；lint 退出码 0；
  `vue-tsc` **40 错**，与基线**逐文件完全一致**。
  ⚠️ 集成测试**未运行**（本机无 Docker，见 L5），新增断言已写入 `ContainerEndpointsTests.cs`。

### 阶段 4b · 前端底座（分组纯函数 + 视图偏好 + chips / 视图切换组件）

- **做了什么**：
  - 新增 `utils/container-grouping.ts`：`ContainerViewMode` / `CONTAINER_VIEW_MODES` /
    `groupContainers(rows, viewMode, projectCounts?)`。
    - **列表模式**：全部进 `standalone`；**分组模式**：独立容器平铺置顶、组序按项目名字典序；
      组摘要**优先**用服务端 `counts.byProject`（跨页真实），缺项才回落本页统计。
  - `stores/preferences.ts` 新增 `containerViewMode`（默认 `list`）+ `setContainerViewMode`；
    `setContainerStateFilter` 放行 `failed` 档。
  - 新增两个共用组件：`components/common/StatusFilterChips.vue`（带计数的状态档位）、
    `components/common/ViewModeSwitch.vue`（列表 / 分组分段控件）。
  - 词条：`container.filter.failed`、「仅运行中」→「运行中」、「仅未运行」→「已停止」
    （语义变了：该档**不含**失败容器）、空态提示同步、`container.view.{list,group}`。
- **验证**：`vitest run` **829 绿 / 46 文件**（新增 15 条：分组纯函数 8 + 偏好 7）；
  lint 退出码 0；`vue-tsc` 与基线逐文件一致。

### 阶段 4c · `ContainerListTable` 分组模式

- **做了什么**：
  - 表格新增 props `groups?: ComposeGroup<ContainerSummary>[]` 与 `grouped?: boolean`
    （**默认关闭**——本组件与编排详情页共用，编排详情页不需要分组，行为必须一字不变）。
  - 新增 `GroupRow`（`kind: 'group'`，**不是容器**：没有 `id`）、`isGroupRow`、
    `COLUMN_ORDER`（列顺序的**唯一来源**）、`isColumnVisible()` / `visibleColumns` /
    `firstDefaultIndex` / `actionsIndex` / `rows` / `rowKeyOf` / `groupRowSpan()` /
    `spanMethod()` / `onSelectionChange()` / `rowClassName()` / `groupSummary()`。
  - 组行的合并单元格规则：**选择列 1 格**（组级三态复选框由 EP 原生渲染）、
    **名称列横跨到行动作列之前**、**行动作列 1 格**（组级动作独立插槽 `group-actions`）、
    其余列 `colspan: 0`（EP 见到 0 就不画这一格）。
  - 样式：`.app-table-group-row`（下沉表面底色 + 组行箭头加重）；
    名称列在分组模式下加 `app-name-col` → 单元格改 flex（见下方「EP 的三个坑」）。
  - 词条：`container.group.{composeTag,runningOf}`（中英同步）。
  - 测试：`tests/container-list-table.spec.ts` 新增「分组视图」describe，**9 条**：
    组行渲染 / 合并跨度 / 关列后跨度跟着变 / 组级动作插槽 / 组级复选框级联 /
    半选 / 独立容器平铺且仍能进详情 / 子行带树形缩进 / 非分组模式不渲染组行。
- **验证**：`vitest run` **838 绿 / 46 文件**（新增 9 条）；lint 退出码 0；
  `vue-tsc` **40 错**，与基线**逐文件完全一致**（修掉了本次引入的 4 个：1 个 emit 载荷类型
  + 3 个 `span-method` 内联箭头的隐式 `any`）。

#### EP 的三个坑（本次踩到，值得单列）

| # | 坑 | 症状 | 正解 |
|---|----|------|------|
| E1 | **`el-table-column` 的插槽会被用「假行」再渲染一份**到隐藏的测量容器 `.hidden-columns`（假行是 `row: {}`），用来量列宽 | 插槽返回**多个根**时（`v-if`/`v-else` 会编译成 Fragment），那份副本把整块内容也带进去 → 页面里多出一个**空按钮**，排在真实行前面。点「容器名」发出的却是**空对象**，而表格看上去完全正常（副本在 `.hidden-columns` 里，不可见） | **插槽必须只有一个根元素**：把 `v-if`/`v-else` 放进根元素内部 |
| E2 | 树形前缀（层级缩进 `span.el-table__indent` + 展开箭头 `button.el-table__expand-icon`）是**行内元素**，与单元格内容是**兄弟节点** | 单元格内容是块级容器时，块盒另起一行 → 「组行下面多了一行空白」，**且不报错** | 把名称列的 `.cell` 改成 **flex**（前缀 `flex: none`，内容 `flex: 1 1 auto; min-width: 0`），且**只作用于表体**（`.el-table__body-wrapper`）——表头那一格也是 `.cell` |
| E3 | 复选框把变更绑在 input 的 **`change`** 事件上 | jsdom 里 `trigger('click')` 不产生 `change` → 「点了没反应」，看着像级联没实现 | 测试里用 **`setValue(true)`**；且 `is-indeterminate` 落在 **`.el-checkbox__input`** 上（不是 `.el-checkbox` label 上） |

### 阶段 4d · `ContainersView` 接线（chips / 视图切换 / 分组渲染 / 组级动作）

- **做了什么**：
  - **状态 chips 上页头**：工具条上的「状态下拉」**移除**，改为页头右侧四个带计数的 chip。
    下拉把「有哪几档、各有多少个」藏在一层折叠里——想看「失败有几个」得先点开才知道那个选项存在；
    而这一页最重要的判断恰恰是「有多少个不正常的」。
  - **视图切换也在页头**：分段控件（列表 / 分组）。
  - **接线**：`counts` 由 `load()` / `poll()` 写入（轮询也换——容器状态变了，chips 上的数字不跟着变就成了假数字）；
    `grouping` 由 `groupContainers(containers, viewMode, counts.byProject)` 派生；
    表格接 `:containers="grouping.standalone"` / `:groups` / `:grouped`。
  - **组级动作**（`group-actions` 插槽，与子行动作分开）：
    - **停止整个项目** → 复用**既有**端点 `POST /api/v1/hosts/{hostId}/composes/stop`
      （`useComposeTask` 轮询到终态；确认框文案独立于单容器版，并写明「容器会保留」）；
    - **进入编排详情** → 路由 `host-compose-detail`（传**原始**项目名，不自己 encode）。
  - **切视图要清空选择**：两种视图的行集合不同（组行的身份是「项目」，容器行是容器 id），
    留下的选择会指向**看不见的行**，而批量动作是对着那些行发请求的。
  - 词条：新增 `container.group.{action,stop}.*`；删除**已成孤儿**的 `container.filter.placeholder`
    （状态下拉移除后没人用了）。
- **顺带修掉一个 mock 的既有缺陷**：`render-smoke.spec.ts` 的 `listContainers` 桩**没复刻 `counts` 字段**。
  页头 chips 直接读 `counts.all` → 桩缺这个字段就让 `counts.value` 变成 undefined →
  chips 的 computed 抛错 → 渲染期冒出一堆**未捕获错误**，与真正的模板问题混在一起、极难分辨。
  已补上完整的 `counts`（含 `byProject`）。
- **新增测试**：`tests/containers-view.spec.ts`（4 条）——状态 chips 显示服务端计数 /
  点 chip 按那一档重新请求 / 列表模式无组行而分组模式有 / 切视图清空选择。
- **验证**：`vitest run` **842 绿 / 47 文件**（新增 4 条）；lint 退出码 0；
  `vue-tsc` **40 错**，与基线**逐文件完全一致**（0 新增）。

### 阶段 5 · 文档同步（`AGENTS.md` + `docs/ui-guidelines.md`）

- `AGENTS.md`：
  - 「五个列表页共用 `ListToolbar`」那段的筛选组**去掉「状态下拉」**，并写明
    容器的状态档位**在页头 chips 上**（D15），以及为什么（工具条是「行的」控件区）。
  - 陷阱表新增 **71 / 72 / 73**：EP 的三个坑（插槽假行多根、树形前缀与块级内容换行、
    复选框 `change` 事件 + `is-indeterminate` 的落点）。
- `docs/ui-guidelines.md`：
  - 「列表工具条」那行同步去掉「状态下拉」；
  - 新增「**状态筛选 chips**」与「**Compose 分组视图**」两行约定（含计数口径、
    跨页摘要、组级动作与子行动作必须分开、切视图必须清空选择）。

### 阶段 6 · 全量校验与实机走查

| 检查 | 结果 |
|---|---|
| `dotnet build -c Release --nologo -t:Rebuild` | **0 错 / 48 个分析器警告**。补验已移除新失败用例里的常量数组警告 |
| `dotnet test`（UnitTests） | **743 条全过** |
| `vitest run` | **842 条全过 / 47 个文件** |
| `eslint . --max-warnings 0` | 退出码 0 |
| `vue-tsc -p tsconfig.app.json --noEmit` | **40 错**，与基线**逐文件计数完全一致**（0 新增） |
| `vite build`（生产构建） | **成功**（8.44s）；`ContainersView` chunk 26.98 kB / gzip 8.75 kB |
| 实机走查 | 见下 |

**实机走查**（mock 模式，Edge 无头 + CDP 脚本 `spike-shots/shot.ps1`）：

| 截图 | 看点 | 结论 |
|---|---|---|
| `console-group-view.png` | 分组视图 + 状态 chips | ✅ 页头四档 chip（全部 3 / 运行中 2 / 已停止 1 / 失败 0，搜索后按命中集合重算）、视图切换、**组行「⌄ shop · Compose · 2 / 3 在运行」跨列合并**、右侧独立组级动作、子行带**树形缩进**且箭头未独占一行 |
| `console-narrow.png` | 390px 窄屏 | ✅ 筛选独占首行、批量动作次行、页头 chips 换行不溢出、底栏与主机卡按约定隐藏 |

> 走查工具说明：无头 Edge 的 `--screenshot` **只能截「加载完那一刻」**，既等不到 SPA 渲染完，
> 也点不了分段控件。因此改用 **CDP**（`Page.captureScreenshot` + `Runtime.evaluate`）。
> 两个坑：① CDP 响应**乱序**，必须按 `id` 匹配，否则会读到别的命令的响应；
> ② 合成器可能还在用旧帧，截图前要 `Emulation.setDeviceMetricsOverride` 强制出帧
> （否则两次截图字节数完全相同 = 像素一模一样）。

---

## 6. 决策日志（被否决的方案 + 原因）

| 时间 | 议题 | 决定 | 原因 |
|---|---|---|---|
| 2026-11-28 | 改版的工作区形态 | git worktree（Windows 侧新建） | 沿用仓库既有 `.worktrees/` 约定；Linux 侧建的 worktree 在 Windows 不可用 |
| 2026-11-28 | chips 计数的来源 | 服务端分面计数（`ContainerListResult.Counts`） | 与列表共用同一次守护进程调用与同一份内存集合；不新增端点、不新增 Docker 调用、不要求前端拉全量 |
| 2026-11-28 | 「失败」判定 | 列表 `Status` 文本解析退出码 | 零额外调用；解析失败即 `null`（保守不判失败） |
| 2026-11-28 | 「失败」口径 | 退出码 ∉ {0, **143**}（D10） | 143 是 `docker stop` 的 SIGTERM，算失败会让「失败」这一档收进每一个正常停过的容器 |
| 2026-11-28 | 宿主机 CPU / 内存「已用」 | **不显示** | Docker Engine API 无宿主机级实时指标端点（`HostDaemonDetail.cs:41-43`）；只给静态上限并标注「上限」 |
| 2026-11-28 | 参考产品的菜单计数 / 主机 Stop / 清理失败容器 / 共享列 / 应用版本号 | **全部不做** | 无数据源或无能力；且「清理失败容器」是破坏性动作 |
| 2026-11-28 | 分组行实现 | **方案 A（el-table 树形数据）**（D9） | 六条判据 A/B 都达标；A 的折叠与缩进是 EP 原生，自造代码最少 → 不需要自研表格（用户审核前置条件未触发） |
| 2026-11-28 | mock 的 `all=false` 口径 | 对齐后端（运行类含 paused / restarting），修正 mock 契约测试（D11） | mock 必须复刻后端；原写法比后端更严，与真实行为不符 |
| 2026-11-28 | 组摘要跨页 | 后端追加 `counts.byProject`（D12） | 分组在前端、分页在服务端，组可能跨页；只按当前页统计会给出「1 of 1」这种误导数字 |
| 2026-11-28 | `counts.byProject` 的键 | **项目名**；无项目的容器归到**空串键** | 空串与仓库既有约定一致（`el-option` 不接受 `null`，空串表达「无」）；不收录会让「未分组」那一组的摘要失去跨页真实性 |
| 2026-11-28 | api-spec 的版本标记 | 容器列表的新字段标 **0.16.0**（路线图里的「列表与查询」） | 新字段属于已有的列表与查询契约 |
| 2026-11-28 | `counts` 的统计位置 | 与四档计数**共用同一遍循环** | 两者口径必须完全一致（都在状态筛选之前）；分成两遍统计迟早会漂 |
| 2026-11-28 | 组级三态复选框 | 改用 **EP 原生树形选择**（D13） | 计划阶段 0 spike 的「自定义列 + 页面自管 Set」要自己复刻折叠、级联、半选、跨轮询保持四件事，且必然与 EP 的选择状态漂移；EP 原生全都有。代价是选择列不能设 `selectable` |
| 2026-11-28 | 表格插槽的根节点数 | **只允许一个根元素**（D14） | EP 用「假行」把插槽再渲染一份去量列宽；多根（Fragment）时那份副本把内容一起带进去，页面上多出一个空按钮、点击发出空行。见 §5 阶段 4c E1 |
| 2026-11-28 | 名称列的树形前缀与内容同格 | 单元格 `.cell` 改 **flex**（只在表体） | 前缀是行内元素，块级内容会让箭头独占一行且不报错；flex 让两者并排，且内容项能收缩 → 省略号位置正确。表头那格也是 `.cell`，必须用 `.el-table__body-wrapper` 限定作用域 |
| 2026-11-28 | 状态筛选的位置 | 从工具条搬到**页头**（D15） | 计划布局图明确画在页头；工具条是「行的」操作区，状态档位属于「我在看哪一类」。⚠️ 与 AGENTS.md 既有约定冲突，阶段 5 同步改 |
| 2026-11-28 | 组级「停止项目」 | 复用既有 `composes/stop` 端点（D16） | 端点已存在且语义正确（停全部服务、容器保留）；新写端点只会多一处契约 |

---

## 7. 遗留问题与未决项

| # | 事项 | 状态 |
|---|---|---|
| L1 | el-table 分组行能力（阶段 0 判据 1–6） | ✅ 已验证，结论：方案 A |
| L2 | 「失败」口径是否要单列 OOM | 已定（D6 + D10：归入失败，排除 143） |
| L3 | 密度是否提供用户开关 | 已定（D8：不提供） |
| L4 | 阶段 0 若判定 A/B 都不达标 → 自研表格方案需用户审核 | **未触发**（A/B 都达标） |
| L5 | 真实 Docker 容器列表测试 | ✅ 12 月 2 日修复两项夹具问题后，13 项通过，无跳过（见第 10 节） |
| L6 | 阶段 0/1 的改动尚未提交 | ✅ 已提交（B1-1 ~ B1-4，见 §9） |
| L7 | 临时文件待清理 | ✅ 已清理（阶段 6 收尾）：`src/Whalefleet.UI/vite.spike.config.ts`（轮询监听）、`src/Whalefleet.UI/public/__seed.html`（无头截图用种子页）、worktree 根 `.vuetsc-baseline.txt` / `.vuetsc-current.txt`、空目录 `src/Whalefleet.UI/scripts/`。**worktree 已 `git status` 干净**（`git status --porcelain` 输出为空）；走查用的 `shot.ps1` 与两张截图留在 worktree 外的 `spike-shots/`，不进仓库 |

---

## 8. 验收清单

| # | 验收项 | 状态 |
|---|---|---|
| 1 | 容器页页头右侧 4 个带计数的状态 chip；点击「运行中」后行数 == chip 数字 | ✅（阶段 4d 接线 + 守卫用例：chips 显示**服务端**计数、点 chip 按那一档重新请求） |
| 2 | 「全部」= 运行中 + 已停止 + 失败（互斥可加），后端单测钉住 | ✅（后端单测已钉住；界面 chips 已接上阶段 4d） |
| 3 | 视图切换可切换且跨刷新记住；非法偏好回落默认 | ✅（阶段 4b 偏好 + 阶段 4d 接线；守卫用例覆盖「切视图清空选择」） |
| 4 | 分组视图：组可折叠、组摘要、组级三态复选框、组级「停止项目」带独立文案确认 | ✅（阶段 4c 表格机制 + 阶段 4d 组级动作；「停止项目」复用既有 `composes/stop`，确认文案独立） |
| 5 | 独立容器在分组视图下不被吞掉，仍可进详情 | ✅（阶段 4c 有守卫用例：平铺置顶 + 名称仍是详情入口） |
| 6 | 侧栏主机卡：名称 / 状态 / 运行 N·共 M / 核数 / 内存上限；无主机上下文时隐藏；离线显示「—」 | ✅（阶段 3，实机截图 `shell-host-scope.png` / `shell-global-scope.png`） |
| 7 | 底部状态栏 lg+ 常驻，显示主机 Docker 版本与运行数；窄屏不显示、无横向滚动 | ✅（阶段 3，同上） |
| 8 | 密度提升一档后亮/暗 × 三主题无破版，`pnpm build` 产物验证通过 | ✅（阶段 2：`vite build` 成功 + 产物 CSS 确认三个布局类均生成 + 实机截图；阶段 6 再次 `vite build` 成功） |
| 9 | 中英词条齐全、`i18n.spec.ts` 全绿、`render-smoke.spec.ts` 无模板告警 | ✅（阶段 3 / 4b / 4c / 4d 的词条已补齐；`i18n.spec.ts` 与 `render-smoke.spec.ts` 全绿） |
| 10 | 后端构建、单测及新增字段的 Docker 集成断言 | ✅ 原分支构建无错误，743 项单测通过。12 月 2 日容器列表集成测试 13 项通过，既有分析器警告继续追踪 |
| 11 | 窄屏 390px 自查：工具条仍是「筛选首行、动作次行」 | ✅ 11 月 28 日 mock 走查，见阶段 6 |
| 12 | 全部改动只在 `.worktrees/feat-console-redesign` + `feat/console-redesign`；主仓库 `dev` 干净 | ✅（主仓库全程未改） |
| 13 | 本进度文档与代码状态一致 | ✅ |

---

## 9. 提交批次

| 批次 | 内容 | 范围 | hash |
|---|---|---|---|
| B1-1 | 后端契约：项目名 / 退出码 / 分面计数 / `state=failed` + 单测与集成测试 | `src/Whalefleet.Application/Containers/*`、`tests/Whalefleet.UnitTests/Containers/*`、`tests/Whalefleet.IntegrationTests/Endpoints/ContainerEndpointsTests.cs` | `f04c3f8` |
| B1-2 | 前端契约同步（类型 / 接口 / 纯函数 / 测试口径修正） | `src/Whalefleet.UI/src/{types,api,utils}/**`、`src/Whalefleet.UI/tests/*` | `79c5687` |
| B1-3 | mock 复刻分面计数与新字段 | `src/Whalefleet.UI/src/mocks/**` | `acb6bc3` |
| B1-4 | 进度文档（阶段 -1 / 0 / 1 / 1b 的完整记录与决策日志） | `docs/console-redesign-progress.md` | `da7b85a` |
| B2 | 密度令牌改版（令牌 + 三处硬编码收敛 + 产物 CSS 验证） | `src/Whalefleet.UI/src/{styles,layouts,components,uno.config.ts}` | `1465cdb` |
| B3 | 外壳（侧栏主机卡 + 底部状态栏 + 词条） | `src/Whalefleet.UI/src/layouts/**`、`src/Whalefleet.UI/src/locales/**` | `ad26e17` |
| B4-1 | 后端 `counts.byProject`（D12）+ 单测 + 集成断言 | `src/Whalefleet.Application/Containers/*`、`tests/**` | `c7ba0b2` |
| B4-2 | 前端契约同步（`byProject` 类型 + 纯函数 + 单测） | `src/Whalefleet.UI/src/{types,utils}/**`、`src/Whalefleet.UI/tests/container-status.spec.ts` | `d76f202` |
| B4-3 | mock 复刻按项目计数 | `src/Whalefleet.UI/src/mocks/**`、`src/Whalefleet.UI/tests/mock-contract.spec.ts` | `c28401d` |
| B4-4 | mock 排序改为排在状态筛选之后（既有缺陷） | `src/Whalefleet.UI/src/mocks/**`、`src/Whalefleet.UI/tests/mock-contract.spec.ts` | `5c171ad` |
| B4-5 | 容器列表响应契约进 api-spec（补齐阶段 1 遗漏的字段）+ 进度记录 | `docs/api-spec.md`、`docs/console-redesign-progress.md` | `7fe803a` |
| B4-6 | 前端底座：分组纯函数 + 视图偏好 + 纯函数单测 | `src/Whalefleet.UI/src/utils/container-grouping.ts`、`src/Whalefleet.UI/src/stores/preferences.ts`、`src/Whalefleet.UI/tests/*` | `135b564` |
| B4-7 | 状态筛选 chips 与视图切换组件 + 词条 | `src/Whalefleet.UI/src/components/common/{StatusFilterChips,ViewModeSwitch}.vue`、`src/Whalefleet.UI/src/locales/**` | `496784f` |
| B4-8 | `ContainerListTable` 分组模式（组行 / 三态复选框 / 组级动作）+ 样式与词条 + 守卫用例 | `src/Whalefleet.UI/src/components/business/ContainerListTable.vue`、`src/Whalefleet.UI/src/styles/main.css`、`src/Whalefleet.UI/src/locales/**`、`src/Whalefleet.UI/tests/container-list-table.spec.ts` | `83f3f95` |
| B4-9 | 进度文档：补记阶段 4b / 4c / 4c 的 EP 三个坑与 D13–D16 | `docs/console-redesign-progress.md` | `57dab22` |
| B4-10 | `ContainersView` 接线：状态 chips 上页头 + 视图切换 + 分组渲染 + 组级动作 | `src/Whalefleet.UI/src/views/ContainersView.vue`、`src/Whalefleet.UI/src/locales/**` | `53baa07` |
| B4-11 | 接线守卫用例 + 修 `render-smoke` 的 `listContainers` 桩（缺 `counts`） | `src/Whalefleet.UI/tests/containers-view.spec.ts`、`src/Whalefleet.UI/tests/render-smoke.spec.ts` | `2e08d38` |
| B4-12 | 整合 `dev` 后的单测夹具适配（快照缓存构造 + 标签筛选用例） | `tests/Whalefleet.UnitTests/Containers/ContainerListFacetTests.cs` | `c741cc0` |
| B4-13 | 整合 `dev` 后的前端接线用例同步（URL 恢复 / 分组虚拟滚动） | `src/Whalefleet.UI/tests/containers-view.spec.ts` | `4f29076` |

**批次 B1 的验证结果**（提交前实测）：

| 检查 | 结果 |
|---|---|
| `dotnet build -c Release --nologo` | **0 错**（37 个既存 CA2026 警告，全在集成测试项目；增量构建，全量 Rebuild 留到阶段 6） |
| `dotnet test`（UnitTests） | **739 条全过** |
| `vitest run` | **807 条全过 / 45 个文件** |
| `eslint . --max-warnings 0` | 退出码 0 |
| `vue-tsc -p tsconfig.app.json --noEmit` | **40 错 / 18 文件**，与基线**逐文件计数完全一致** |

> 11 月 28 日在 Windows 完成编译。真实 Docker 补验见第 10 节。

**当前状态（阶段 4d 提交前实测）**：

| 检查 | 结果 |
|---|---|
| `dotnet build -c Release --nologo -t:Rebuild` | **0 错 / 40 个警告**，全部是既存 CA1014 / CA1307 / CA2208 / CA2026 / CA1861，**无一条来自本次改动的文件** |
| `dotnet test`（UnitTests） | **743 条全过**（阶段 4a 新增 4 条；4b / 4c / 4d 是纯前端，Backend 无改动） |
| `vitest run` | **842 条全过 / 47 个文件**（4a 新增 7 条 + 4b 新增 15 条 + 4c 新增 9 条 + 4d 新增 4 条） |
| `eslint . --max-warnings 0` | 退出码 0 |
| `vue-tsc -p tsconfig.app.json --noEmit` | **40 错**，与基线**逐文件计数完全一致**（无新增） |

## 10. 2026-12-02 回归与分支整合

容器状态测试使用各自创建的 Docker 夹具。「已停止」同时准备从未启动的容器和运行中的容器，按唯一名称筛选并核对结果。「失败」用固定 shell 入口启动容器，经 inspect 确认退出码为 3，再检查列表状态。

分支上的真实 Docker 容器列表集成测试 13 项通过，无跳过。

整合 `dev` 后，状态计数基于用户有权查看且命中项目、标签和关键字的容器。状态筛选在计数之后执行，再排序和分页。四个状态档位共用 0.16 的 Docker 列表快照，关键字、标签和状态可随 URL 恢复。

普通列表的「全部」模式沿用 0.16 的虚拟窗口和按需挂载的行操作菜单。Compose 分组使用 Element Plus 树形表格，保留展开、级联选择、项目动作和跨页项目计数。切换视图会清空选择。390 px 下，搜索框和标签输入框分别占一行，表格宽度变化由表格内部滚动处理。

| 验证 | 结果 |
|---|---|
| Release 全量构建 | 0 错误，49 个分析器警告。此次整合产生的 CA1859 已消除 |
| 后端单测 | 757 项通过 |
| 真实 Docker 集成回归 | 950 项通过，2 项跳过，1 项失败。同一 registry 不可达用例在原 `dev` 上复现，均为预期 502、实得 200 |
| 前端 | 882 项测试通过，lint 和 `pnpm build` 通过。实际 Vue 类型检查与 `dev` 基线相同 |
| Chromium mock 走查 | 验证虚拟窗口滚到底部、Compose 分组切换、失败状态写入 URL，以及 390 px 下标签输入框和页面宽度。未重测 0.16 首屏延迟或滚动帧率 |

### 10.1 分支线性化（rebase 到 `dev`）

分支随后整体 rebase 到 `dev`（`4feb0e5`）：25 个分支提交线性重放，合并提交里的手工适配拆成 B4-12 / B4-13 两个提交补回。第 9 节的批次 hash 按重放后的新历史逐条更新。

重放后重新跑了一遍全量校验：Release 全量构建 0 错误、49 个分析器警告；后端单测 757 项通过；真实 Docker 集成回归 951 项通过、2 项跳过、0 项失败（上一轮那条 registry 不可达的失败本次未复现）；前端 882 项测试通过，eslint 与 `vite build` 通过。

⚠️ **本机跑前端测试必须加 `--localstorage-file`**：Node 26 暴露了实验性的全局 `localStorage`，它会遮蔽 jsdom 的实现，于是 7 个测试文件在收集阶段就报 `Cannot read properties of undefined (reading 'getItem')` / `(reading 'clear')`——症状是「`localStorage` 不存在」，与业务代码无关。

```bash
NODE_OPTIONS="--localstorage-file=/tmp/node-localstorage.json" pnpm test
```
