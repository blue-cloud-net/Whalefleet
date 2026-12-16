# 0.20.0 移动端 Web 适配 · 进度文档

设计稿见 [v0.20.0/mobile-design.md](./mobile-design.md)，版本位置见
[roadmap.md](../roadmap.md#0200---移动端-web-适配)。本文件记录**实施决策、审核结论、验收结果与遗留项**。

> **当前状态（2026-12-15）**：`feat/v0.20.0` 已合并到 `dev`（合并提交 `7c4e986`，父提交含 `ef85d48`），
> 本轮分支开发与文档迁移结束；**尚未推送远端，也未部署**。真机验收（C7，iPhone Safari + Android Chrome）
> 和 C8 合并前验收仍未完成，因此路线图保持 🚧，不能把本文档视为 0.20 已验收。
>
> 历史记录：第四阶段之二曾将分支 rebase 到 `feat/v0.19.0` @ `1154826`，0.19 新增面的移动端适配
> 按 11 轮顾问审阅定稿的计划实施完毕，实测数字见 [§3.14](#314-第四阶段之二rebase-到-019-后的移动端适配本轮)。
> 2026-12-05 用户确认：v2 设计图**视为已通过审核**，实施范围为 **A + B + C 全部**。
> 2026-12-04 用户指示：dev 主目录有 3 个文档更新（方案级改版），已复制到本工作树，**按新文档重新规划并重新出图**。
>
> ⚠️ 下文中的「仍未做」「未推送」「待用户拍板」多为**当时轮次**的记录；当前状态以上方为准，
> 遗留缺口汇总见 [§5.1](#51-本轮314留下的未决项) 与验收记录 [§6](./baseline/mobile-acceptance-2026-12-14.md#6-未验证--遗留)。

---

## 1. 工作区与分支

| 项 | 值 |
|---|---|
| 分支 | `feat/v0.20.0`（基于 `dev` @ `3cdec7b`） |
| 工作目录 | `.worktrees/feat-v0.20.0`（嵌套 worktree，Linux 侧创建） |
| 前端依赖 | 工作树内 `pnpm install --frozen-lockfile` **真实安装**（不软链主仓库那份） |
| 设计图 | `docs/v0.20.0/prototype/`（静态 HTML 原型 + `shots/*.png` 截图） |

### 1.1 已复制进工作树的更新文档

用户确认「就是这三个」，已从 dev 主目录复制到本工作树（大小已核对一致）：

| 文件 | 变化 |
|---|---|
| `docs/v0.20.0/mobile-design.md` | 48105 → 57177 B，464 行。**方案级改版**（底栏取代顶栏 / 抽屉等） |
| `docs/ui-guidelines.md` | 53358 → 55441 B |
| `docs/roadmap.md` | 87186 → 87557 B |

以上为 v2 出图时记录。相关文档后来已在 `dev` 提交。

### ⚠️ 跨平台注意事项（实测）

| 事项 | 结论 |
|---|---|
| worktree 建在哪一侧 | **Linux 侧**（`ssh MyPC`）。工作树的 `.git` 文件里写的是绝对路径，跨 OS 创建会让另一侧 `git` 解析不到；v0.18.0 的工作树就是 Linux 侧登记的 |
| 前端命令 | 一律 `ssh MyPC`（`export PATH=$HOME/.nvm/versions/node/v26.13.1/bin:$PATH`）。Windows 侧跑不了 pnpm |
| 提交身份 | **Windows 侧没有配 `user.name` / `user.email`**，`git commit` 会失败；仓库既有作者是 `huansky <651494458@qq.com>`，配置在 MyPC 的全局 git config 里 ⇒ **提交走 `ssh MyPC`** |
| 读 / 写文件 | MCode 的 `read` / `write` 在这个 UNC 工作区**只能用工作区相对路径**；`edit` 要求绝对路径 ⇒ 不可用，小改动用 PowerShell 的 `[System.IO.File]::ReadAllText` / `WriteAllText`（UTF-8 无 BOM） |
| 删除 | `Remove-Item` 与裸 `mavis-trash` 都被安全策略拦；需要清理时用顶层 `rm -- <目标>` |

---

## 2. 设计阶段

### v3 图册 · 2026-12-05

在同一工作树整套重绘，交付 [11 组 81 个静态画面及对应 2× 截图](./prototype/index.html)。
重点覆盖 320px 长名称和命中数、横屏单层批量操作栏、容器详情折叠配置及恢复来源、全屏编辑和实时排障。
0.19.0 的离线快照、危险确认和批量反馈采用设计夹具。0.20.0 并行开发独立界面，共享能力由 0.19.0 提供，集成后联测。

### 2.0 方案改版：v1 → v2（2026-12-04）

v1 的 46 张图基于**旧设计稿**，已全部作废，**不再作为审核对象**。本轮按更新后的设计稿重出 v2。

| 维度 | v1（旧设计稿） | v2（当前设计稿） |
|---|---|---|
| 启用条件 | 视口 < 640 CSS px | 视口 < 640 CSS px，**或**主指针为粗指针且视口 < 1024 CSS px（覆盖手机横屏） |
| 一级导航 | 顶栏三件套（菜单 / 标题 / 通知）+ 导航抽屉 | **底栏四个带文字入口**：概览 · 资源 · 动态 · 管理 |
| 主机切换 | 页头里的主机 pill | 资源入口页的「当前主机 + 切换入口」行；概览点主机进资源入口 |
| 动态 | 通知（铃铛）+ 独立审计页 | **三个平级标签**：通知（默认）· 审计（需 `audit.read`）· 日志（最近容器日志入口） |
| 列表页头 | 搜索框 + 筛选入口 + 状态 chips + 常驻批量按钮 + 已应用筛选标签 | **一个「筛选」入口 + 一个页面级 `⋯`** + **一行摘要**（已启用条件 + 服务端命中数） |
| 卡片 | 名称入口 + 选框 + 一排行内动作按钮 | **主体进详情 + 右侧唯一一个 `⋯`**（带文字行菜单） |
| 批量 | 常驻「批量操作」入口 | **从页面菜单进入**；进入后才出现复选框 / 已选数 / 批量动作；页头菜单提供「退出选择」 |
| 容器详情 | 单页 + 页签（概览 / 环境变量 / 挂载 / 网络 / 原始 JSON）+ 动作按钮行 | **共用页头 + 四标签**（概览 / 日志 / 终端 / 文件），对应现有 `/inspect`、`/logs`、`/terminal`、`/files` 路由；底栏隐藏 |
| 底栏显示规则 | — | 四个入口页、资源列表、动态各标签显示；资源详情、管理子页、全屏表单隐藏 |

**为什么改**：v1 的页头开销在 390 宽下约 368px，首屏只放得下 2 张卡片；且「常驻批量按钮 + 一排行内动作」
在手机上既占版面又与「点卡片进详情」竞争点击目标。v2 把页面动作收进菜单、列表头压到一行，
并把容器详情从「一个塞满的页面」改成「四个可深链、可分享的标签」。

### 2.1 出图方式（已确认）

| 决策 | 内容 |
|---|---|
| 形式 | **静态 HTML 原型 + 截图**。令牌逐字取自产品 `main.css`；图标由产品依赖的 `@iconify-json/carbon` 生成（图标名写错会硬拦，不静默丢图标） |
| 范围 | 第一批「导航与资源浏览」（A2–A7）全部界面，共 9 组 **55 张** |
| 节奏 | 按页面成组给，组内逐张点评；全部通过后进入实施 |
| 载体 | 每张图是 390 × 844 的手机壳层；01 组另含一张 844 × 390 横屏示例；每组最后一张是第一张的同构暗色校验 |

出图规范见 [docs/v0.20.0/prototype/SPEC.md](./prototype/SPEC.md)（页面骨架、硬约束、类名词汇表、统一测试数据、各组界面清单、自检方法）。

### 2.2 v2 出图记录（已审核）

| 组 | 内容 | 设计稿任务 | 张数 | 状态 |
|---|---|---|---|---|
| 01 | 手机壳层与底栏 | A2 | 10 | 已出图 |
| 02 | 容器列表与筛选 | A4 / A5 | 9 | 已出图 |
| 03 | 容器详情四标签 | A3 | 9 | 已出图 |
| 04 | 主机与总览 | A6-1 | 5 | 已出图 |
| 05 | 镜像 | A6-2 | 4 | 已出图 |
| 06 | 卷 | A6-3 | 4 | 已出图 |
| 07 | 网络 | A6-4 | 3 | 已出图 |
| 08 | Compose | A6-5 | 4 | 已出图 |
| 09 | 统一浏览反馈 | A7 | 7 | 已出图 |

### 2.3 v2 图注中保留的讨论

逐组审核时的**待确认**都标在对应图的说明里（橙色）。已拍板的写进「已确认决策」，实施时不得擅自变更。

v2 出图时已标注的待确认项（示例，完整清单以各图说明为准）：

- 01-3：主机选择用**整页列表**还是底部面板（当前画整页）。
- 01-9：横屏是否把底栏收成图标-only 以换回内容高度（当前保留带文字底栏）。
- 09-7：无快照离线时是否仍保留筛选入口（当前保留，理由是它与主机状态无关）。

### 2.4 出图期间做过的跨组一致性修正

| 问题 | 处理 |
|---|---|
| 页头 / 面板小按钮的触控目标不统一（有的组 44px，有的组 36px） | `proto.css` 给 `.btn.sm` 加触控区外扩（视觉 36px、触控 44px），与 `.chip` 同一口径 |
| 卷文件页的长路径在静态图上像被裁 | 路径区加右侧渐隐，读成「可滑动」 |
| 网络详情的「断开」用了 `i-carbon-close` 顶替 | 补 `i-carbon-unplug`（产品里就是它）并替换 |
| 跨组数字不一致 | 统一到 `SPEC.md` §5：主机 A 容器 24 = 运行中 18 + 已停止 5 + 失败 1；镜像 4；卷 9（2 个用量未知）；网络 3；Compose 3 |
| v2 新增图标（底栏 / 详情标签 / 日志与终端 / 横屏示例） | `gen-icons.mjs` 的 `ICONS` 扩充到 **154 个**，全部在 Carbon 中存在（生成时硬拦通过） |
| 说明区高度不齐导致同排手机顶边错位 | `.shot-cap` 的 `min-height` 从 62px 提到 96px（覆盖 5 行说明） |
| 09 组「权限不足」整段文案被 `.empty.warning` 染成告警色 | 改用普通 `.empty`（中性文字 + 锁图标），告警色只留给真正的错误 / 离线 || `.menu-item` / `.check` 写成 `<button>` 时吃 UA 默认灰底与边框（05 组先发现） | `proto.css` 给这两个类补 `border: 0` / `background: none` / `font-family: inherit` 重置 |
| `.shot-cap b` 是 `display: block`，把图注 `<span>` 里的行内强调也拆成独立行（03 组先发现） | 选择器收窄为 `.shot-cap > b`：只有标题那一个 `<b>` 成块，图注里的强调保持行内 |
| 选择模式下是否保留行级 `⋯`：02 保留、05 隐藏 | 统一为**隐藏**（该模式只有「点主体 / 点选框」两种点击目标），并写进 `SPEC.md` §2 |
| 列表页头写法：02 / 05 用「标题 + `.ph-sub` 主机名」，与 SPEC 的「资源名 · 主机名」单行不一致 | 统一为单行 `.ph-title`（如「容器 · prod-nas-01」），不写 `.ph-sub`；06–08 直接按新规则出图 |
| 02 组命中数与画出的卡片数不自洽（命中 6 项却只画 3 张且紧跟分页器） | 改为命中 3 项（页长 20，全部落在第 1 页），`SPEC.md` §5 同步 |

### 2.5 已知限制（原型层面，非缺陷）

- **每张图只画首屏可见的 3–4 张卡片**：摘要里的命中数是服务端总数，不是画出的卡片数（命中 24 项只画 4 张）。
  这条已写进 `SPEC.md` §2，审核时不要当成「列表只有 4 条」。
- **版面容量**：v2 的列表页头已压到「筛选 + 一行摘要」，v1 的「头部开销 368px / 首屏 2 张卡片」结论**不再适用**；
  但「全部」模式的固定行高窗口（02 组取 96px = 88 + 8 间距）与首屏可见卡片数仍需在审核时拍板。
- **触控尺寸未在真机量过**：44px 触控区是按 CSS 推算（`padding` / 伪元素外扩），截图只能证明视觉正确。
- **横屏示例只画了一张**（概览）：容器列表在 844 × 390 下的实际可见卡片数没有单独出图。
- **菜单同时展开**：02 / 04 / 05 / 07 的部分图为了在同一张图里同时验证「页面菜单」与「卡片菜单」，
  把两个菜单都画开了（真实界面同一时刻只开一个），已在各自图注里说明。
- **图标**：`i-carbon-text-annotation`（重命名语义）在 Carbon 里不存在，重命名沿用产品现用的 `i-carbon-text-align-left`。

---

## 3. 实施阶段（历史记录；当前状态见文首）

| 批次 | 内容 | 前置 | 状态 |
|---|---|---|---|
| A | 导航与资源浏览（A1–A8） | 0.19.0 的五类列表 URL 查询、主机离线快照、列表状态文案、桌面长列表性能口径 | ✅ 已实现（部分前置与验收见遗留项） |
| B | 资源操作与编辑（B1–B8） | A8 + 0.19.0 的危险确认、批量结果、图标按钮可访问性 | ✅ 已实现（真机验收未完成） |
| C | 实时排障与真机验收（C1–C8） | A8、B8、可达的真实部署入口、两台必测设备 | 🚧 代码已实现；C7 真机 / C8 未完成 |

> ⚠️ 此表记录 A1 刚完成时的前置评估。0.19.0 已合入；其未闭环的前置（URL 查询、离线快照、状态文案、桌面性能基线）转到 0.22.0，见 roadmap。
> 按设计稿「实现顺序与交付检查」：缺少前置时可准备夹具与基线，依赖该前置的**验收记录为待验证**，
> 对应批次在通过前不能交接为已验收。
>
> **A1 当时逐项核实的四项前置可用性**（详见 [baseline/README.md](./baseline/README.md) §6）：
>
> | 前置 | 结论 |
> |---|---|
> | 列表查询进 URL | **部分存在**：只有容器页的 `q` / `status` / `tag` 三个参数进了 URL；页码、每页条数、排序、视图模式、分组展开、选区都不在；镜像 / 卷 / 网络 / Compose 四个列表页完全没有 `route.query` 读写 |
> | 主机离线快照 | **不存在**：没有任何「最后已知资源列表 + 观测时间」结构；`stores/host.ts` 明确刻意不做持久化 |
> | 列表状态文案 | **部分存在且带缺陷**：`EmptyState.vue` 没有 `title` prop，而多个页面传了 `:title` ⇒ 落成 HTML `title` 属性，标题文案不会渲染；权限不足无统一文案；请求失败各页各自实现 |
> | 桌面长列表性能阈值 | **不存在**：`virtual-rows.spec.ts` 只测纯数学，仓库无性能脚本、无帧率断言 |
>
> ⇒ 共享前置由 0.19.0 交付，0.20.0 先做独立界面并在集成后补齐联测。

---

## 3.1 A1 · 固定基线与准备数据（已完成）

产物：[`docs/v0.20.0/baseline/`](./baseline/README.md)（10 张基线图 + 记录文档）。

| 交付项 | 结果 |
|---|---|
| 390 / 1280 基线 | 4 个页面 × 2 视口 = 8 张，**重拍两次节点数逐张一致**，可复现 |
| 测试场景 | `scoped`（两台可见主机 + 一台不可见主机）与 `bulk`（正好 1000 行）两个新 mock 场景；只读账号用既有 `viewer`（6 个 `*.read`） |
| 实际列表查询 | 首屏唯一请求：`{"search":"","label":"","state":"all","pageIndex":0,"pageSize":20}`；「全部」下变成 `unpaged: true` 且**不带** `pageSize` 字段 |
| 桌面选区 / 分组 / 列设置 | 已实测记录：工具条六子节点三组结构、未选中时批量按钮 `disabled` 但常驻、选区由 EP `reserve-selection` 维护、分组**按当前页**计算（53 条 / 每页 20 → 23 行 3 个组行）、列设置 7 个可勾选列且名称列锁定 |
| 长列表表现 | `bulk` +「全部」+ 列表视图：`windowed: true`，`scrollHeight = 80000`（1000 × 固定行高 80px），渲染 11–17 行 / 表格节点 732–1090。**对照：同一场景在分组模式下 `windowed` 恒为 false，DOM 渲染 1004 行 / 58,903 个表格节点** |
| 0.19.0 前置 | 见上表 |

**A1 顺带修的**：`scripts/mobile-shot.mjs` 原本只支持手机视口（`mobile: true` 写死），
本轮补了 `--desktop` / `--coarse` / `--mock` / `--user` / `--wait-for` / `--eval` / `--probe` /
`--log-requests` / `--reset-storage`，并固定输出 `matchMedia` 实测值。

⚠️ 两个必须记住的坑（都已写进基线文档）：

1. **`mobile: true` 不会让 `(pointer: coarse)` 命中**（实测 `coarse: false`）——
   设计稿启用条件的上半段「粗指针且 < 1024」必须靠 `Emulation.setTouchEmulationEnabled` 才能走到。
2. **视图模式与每页条数是持久化偏好**，headless 浏览器共享 profile ⇒ 不 `--reset-storage`
   就会带着上一轮的选择跑。本轮实测踩过：长列表第一次量出「1000 行全渲染 / 5.9 万节点」，
   其实是分组模式。

---

## 3.2 逐页实施 · 2026-12-05（进行中）

按页面拆成 **14 个子代理 / 5 波**推进。**共享层**（路由表 / `AppLayout` / `MobileNavigation` /
`ContainerDetailLayout` / `locales/*.json` / `main.css` / `uno.config.ts` / `stores` / `composables` /
`utils` / `tests` / `docs`）由主会话独占；子代理只写自己那几页的 `.vue`，
跨代理需求走「跨代理请求」交主会话裁决。**i18n 统一收口**：代理只报告
「key → 中/英」清单，主会话用 `scripts/merge-locale.mjs` 深合并进两个语言包。

| 代理 | 范围 | 状态 |
|---|---|---|
| S1 | 通用卡层与反馈态（`MobileResourceList` / `MobileResourceCard` / `MobileResourceMenu` / 新建 `MobileStateBlock`；顺带修 `EmptyState` 没有 `title` prop 的既有缺陷） | ✅ 已交付 |
| S2 | 容器列表（卡片 / 筛选面板 / 选择模式 / Compose 分组三态 / 桌面分组有界化） | ✅ 已交付 |
| S3 | 容器详情壳与日志（`ContainerDetailLayout` 四标签 + 日志页） | ✅ 已交付 |
| S4 | 主机与总览（主机卡移动形态 / 总览页移动分支 / 观测时间五级回退） | ✅ 已交付 |
| S5 | 镜像列表与拉取 / 标签 / 清理 | ✅ 已交付 |
| S6 | 卷列表与卷文件浏览 | ✅ 已交付 |
| S7 | 网络列表 | ✅ 已交付 |
| S8 | Compose 列表与详情 | 🔄 进行中 |
| S9 | 终端与文件浏览 | ✅ 已交付 |
| S10 | 导航壳与入口页（`MobileNavigation` / `MobileResourcesView` / `MobileManageView` / `MobileRecentLogsView`） | 🔄 进行中 |
| S11 | 容器表单与生命周期（创建 / 编辑 / 重建 / 启停） | 🔄 进行中 |
| S12 | 危险确认与批量结果（共享组件） | 🔄 进行中 |
| S13 | 测试夹具与账号（B1 + C1 的 mock 侧） | ⬜ 待派 |
| S14 | 测试与浏览器验收收口（A8 + B8 + C8）+ 文档线 | ⬜ 主会话执行 |

### 3.2.0 主会话直接完成的共享层改动

| 改动 | 为什么 |
|---|---|
| **断点单一来源**（见 3.2.2） | 草稿的 JS 与 CSS 口径不一致 ⇒ 手机横屏套桌面 CSS ⇒ 横向溢出 |
| `MobileResourceCard` 加 `badge` 槽 | 镜像的「可更新」按设计稿在**标题行右侧**；塞进摘要行会破坏「摘要固定几样」 |
| `MobileResourceList` 加 `select-action-index` | 「批量选择」默认排末尾 ⇒ 排在**危险动作**后面，会被读成「清理的一部分」 |
| `LogViewport` 加 `ResizeObserver` + 锚点 API | 视口高度只在 `onMounted` 读一次 ⇒ **旋转后按旧高度渲染**，底部少几行滚到底也看不到 |
| `virtual-rows` 加 `offsetOf()` + 单测 | 「按行恢复阅读位置」需要任意一行的偏移（`window()` 只给窗口起点那一行） |
| `EmptyState` 的 `title` 变成真 prop | 之前 `:title` 落到根 `div` 的 HTML `title` 属性 ⇒ **页面上一个字都看不见** |
| `ComposeApplyDialog` 的 `errorMessage` 重名 | `<script setup>` 编译失败 ⇒ 整个对话框渲染成空 |
| `render-smoke.spec.ts` 补 3 条手机端冒烟 | jsdom 的 `matchMedia` 恒 false ⇒ 手机分支**一条用例都覆盖不到** |

**词条**：本轮共登记 **46 条**（`mobile.common.*` 16 + `mobile.containers.*` 17 + `mobile.hosts.*` 9 +
`mobile.volumes.*` 8 + `mobile.networks.*` 4 + `mobile.common.*` 2 + `mobile.images.*` 8 +
`mobile.containerDetail.*` 4 + `container.runCommand.*` 8 + `container.create.*` 2 +
`page.alerts.subtitle` 1 + `fileBrowser.reselectFile` 1）。
⚠️ 扫描脚本 `scripts/check-locale-keys.mjs`（主会话新增）会把「代码里用到但语言包里没有」的键列出来；
当前只剩 1 处真缺口（`container.col.status`，属 S8 的文件）与 1 处误报（注释里的 `el.pagination.pagesize`）。

### 3.2.1 已交付的实测结论

- **桌面分组模式「冻结 13 秒」已修**。分组视图 + 「全部」1000 行原本渲染 **1004 行 / 58,899 表格节点 /
  13,043–14,123 ms**（主线程冻结 13 秒）。根因是 `windowed = props.virtual && !props.grouped`
  ——**分组视图根本不走窗口化**。改为「页长回落」（`GROUPED_DESKTOP_MAX_PAGE_SIZE = 100`，
  `supportsUnpaged = viewMode !== 'group'`）后为 **104 行 / 6,103 节点 / 1,475 ms（−89.6%）**。
  ⚠️ 遗留：分组视图仍**不是**窗口化，只是被页长上限约束在 100 行；
  单个 Compose 项目若有上千容器，展开该组仍会渲染上千行。
  彻底解决要放弃 Element Plus 树形表、自绘展开箭头与三态，**风险高、不在本次范围**。
- **手机端 1000 行**只渲染窗口与缓冲行（390 实测 11 张卡片 + `.mobile-container-window`）。

### 3.2.2 断点单一来源（本次实施的关键修正）

草稿里 JS 与 CSS 的断点**不一致**：

| 侧 | 草稿实现 | 问题 |
|---|---|---|
| JS | `useMobileLayout` → `(width < 640px), (pointer: coarse) and (width < 1024px)` | 含粗指针 |
| CSS | UnoCSS `max-sm`（≤639px）与 `main.css` 的 `@media (max-width: 639px)` | **不含**粗指针 |

⇒ **手机横屏**（如 iPhone 横屏 932 CSS px、主指针为粗）会走**手机壳却套桌面 CSS**，
页头操作区因此拿到桌面那套「不许压缩」的规则 ⇒ **横向溢出**，
直接撞「零页面级横向溢出」这条硬验收项。

改为**一个字符串、三个引用点**：

| 位置 | 用法 |
|---|---|
| `src/utils/mobile-breakpoint.ts` | `MOBILE_MEDIA_QUERY` / `DESKTOP_MEDIA_QUERY`（**唯一出处**） |
| `src/composables/useMobileLayout.ts` | JS 侧：喂给 `window.matchMedia` |
| `uno.config.ts` | 新增 `mobile:` / `desktop:` 变体（CSS 侧） |
| `src/styles/main.css` | 全局窄屏块（手写媒体查询，逐字相同） |

⚠️ **UnoCSS 自带的 `sm:` / `max-sm:` 只知道宽度（640），不能用来表达「手机布局」**——
它们与 JS 口径不一致。src 里的 `max-sm:` 已全部换成 `mobile:`，
`desktop:` 则用在「只在桌面渲染」的组件上（桌面专属 chrome 在手机上根本不出现，
但若在同一元素上混写 `sm:` 与 `mobile:`，粗指针 640–1023px 区间会两边都命中）。

守卫测试 `tests/mobile-breakpoint.spec.ts` 做四件事：
① 断言 `useMobileLayout` 问 `matchMedia` 的就是 `MOBILE_MEDIA_QUERY`；
② 断言 `uno.config.ts` **引用常量**而不是抄一份字面量；
③ 断言 `main.css` 里逐字相同；
④ 断言 src 里不再出现 `max-sm:` 与旧的 `640px` 断点值。

> ⚠️ 踩过的坑：自定义变体必须用 `handle` + `parent`，**不能用 `selector`**——
> `selector` 拿到的是**未转义**的选择器，产物里会写成 `.mobile:order-2`，
> 冒号没转义 ⇒ PostCSS 报 `Unknown word .mobile`，**dev server 整页 500**。

实测（mock dev server + headless Edge，2026-12-05）：

| 视口 | 指针 | 布局 | 横向溢出 |
|---|---|---|---|
| 390 × 844 | 精细 | 手机壳（卡片 + 底栏） | 0（`scrollWidth == clientWidth == 390`） |
| 932 × 430 | **粗** | 手机壳（卡片 + 底栏） | 0（`scrollWidth == clientWidth == 932`） |

### 3.2.3 修掉的两个既存缺陷（不属于 0.20.0，但挡着验收）

| 缺陷 | 根因 | 处置 |
|---|---|---|
| `ComposeApplyDialog.vue` 的 `errorMessage` 与 `defineProps` 同名 | ESLint `vue/no-dupe-keys`；`<script setup>` 编译失败 ⇒ **整个对话框渲染成空** | 本地量改名 `validationError`，prop 仍叫 `errorMessage`（模板里 `validationError || props.errorMessage`） |
| `render-smoke.spec.ts` 三条失败 | ① 编排应用对话框：草稿给 `el-dialog` 加了 `append-to-body`，内容被传送到 body，`wrapper.text()` 看不到（仓库里早有同类写法，见「新建容器对话框」那条用例）<br>② 容器终端页：路由表里**没有终端路由**，`route.params.hostId` / `params.id` 都是空 ⇒ `load()` 直接 early-return ⇒ 卡片不渲染 | ① 断言改查 `document.body.textContent`<br>② 补终端路由 + 给 `api/container` 的 mock 补 `inspectContainer`（字段给全，用 `exited` 状态避免在 jsdom 里开 WebSocket） |

⇒ `render-smoke.spec.ts` 现 **31/31 全绿**；全仓 **56 个测试文件 / 1374 个用例全绿**。

### 3.3 危险确认的接线（设计稿 10-operations 第 7 / 8 张图）

S12 交付了两个共享组件（`MobileDangerConfirm.vue` / `MobileBatchResult.vue`），
但 **phrase 档没有任何页面在用**——设计稿上的「固定短语确认」那张屏是空的。
主会话把设计稿的两张屏接到了真实流程上：

| 设计稿 | 屏 | 接到哪 | 手机端行为 | 桌面端 |
|---|---|---|---|---|
| 第 7 张 | 资源名称确认 | `ContainersView.vue` 单条删除 | 输入**容器名**才放行「确认删除」；运行中的容器额外提示「需要强制删除」 | 保留 `ElMessageBox.confirm` |
| 第 8 张 | 固定短语确认 | `PruneDialog.vue` 全量清理（`all` / `volumes` 两档） | 输入**固定短语**才放行 | 保留原确认按钮 |

⚠️ **只在手机呈现生效**：本次改动的范围是移动端适配，桌面交互不动。
回归实测（1280 × 900）：桌面点「删除」仍是原 MessageBox（标题「删除容器」），
**不出现**新的危险确认对话框。

⚠️ 「清理悬空镜像」**不进**短语闸门：它的破坏面小一个数量级，
且设计稿只给「未使用镜像」配了短语确认。

⚠️ `prune.action` 已被占用为**对象**（scope → 完整标题），
因此动作词另开 `prune.verb`；范围短名词另开 `prune.scope.*` 三档。

实测（390 × 844，mock dev server + headless Edge，2026-12-05）：

| 屏 | 标题 | 副标题 | 提示 | 按钮 |
|---|---|---|---|---|
| 资源名称确认 | 删除web-frontend | 确认范围：local 上的 web-frontend（删除）。此操作不可撤销。 | 输入 web-frontend 以确认。 | 取消 / 确认删除（44px，**未匹配时禁用**） |
| 固定短语确认 | 清理未使用镜像 | 确认范围：local 上的 未使用镜像（清理）。此操作不可撤销。 | 输入 确认清理 以确认。 | 取消 / 确认清理（44px，**未匹配时禁用**） |

两屏均 `is-fullscreen`（390 × 844）、`scrollWidth == clientWidth == 390`（零横向溢出）。

词条：S12 报的 26 条（danger 16 + batch 10）+ 本次新增 4 条
（`prune.verb` 与 `prune.scope.*` 三档）已由主会话用 `scripts/merge-locale.mjs`
合并进两个语言包；合并后 S12 守卫里那 2 条「语言包对账」用例从 skip 变成实跑。

### 3.4 旋转：布局切换时的状态残留（顾问复核发现并已修）

0.20.0 的手机呈现是**结构性**的（`v-if="isMobile"` 换一整套渲染），
所以「手机 → 桌面 → 手机」这一圈里，**只有当前视口那一次是对的**。

**发现的缺陷**：手机端打开危险确认框 ⇒ 旋转到桌面 ⇒ 组件因 `v-if="isMobile"` 被卸载，
但 `dangerConfirmVisible` 仍是 `true` ⇒ 转回手机时组件重新挂载且**带着打开状态**，
用户刚转回来就看到一个陌生的确认框。

**处置**：`ContainersView.vue` 与 `PruneDialog.vue` 各加一条 watch，
离开手机布局时主动关掉确认框（同时清掉确认目标）。

⚠️ **这个缺陷在静态截图里看不出来**——它只在「转一圈」之后才暴露。
为此给 `scripts/mobile-shot.mjs` 加了 `--rotate <WxH>[,<WxH>…]`：
按顺序用 CDP 的 `Emulation.setDeviceMetricsOverride` 切换视口。
⚠️ 必须走 CDP：改 `window.innerWidth` **不会**触发 `matchMedia` 的 change 事件，
`useMobileLayout()` 也就不会更新。

实测（390 → 1280 × 900 → 390，2026-12-05）：

| 检查 | 结果 |
|---|---|
| 旋转前 | 确认框已打开（`opened: true`） |
| 转回 390 后 | **确认框不存在**（`afterRotateBack_dialogPresent: false`） |
| 转回后的呈现 | 仍是手机卡片（`tablePresent: false`），`scrollWidth == clientWidth == 390` |

### 3.5 一次中断事故与重派（过程记录）

四个在跑的子代理（S8 / S10 / S11 / S13）曾被**连带中止**：主会话的一次 shell 调用被中止后，
四个子会话同时收到 `[aborted]` 并退出。

**已落盘的成果没有丢**（中止只停掉了执行，不回滚文件）：
S11 的十个容器表单对话框已在盘上；S8 / S10 / S13 当时还在调研阶段，**零产出**。

**重派时改了什么**（这是本轮最有价值的一条经验）：

1. **把上一任的调研结论直接写进任务书**——例如「`hostId` 就是主机名不是 Guid」、
   「容器详情页在手机上有**双页头**缺陷」、「EP 的 `Dialog` 暴露 `footerClass` prop」、
   「kill 对话框没有 force 开关」、「操作对话框点不到是模板 ref 缺失」、
   「mock 架构与现有场景清单」。下一任不必重查，**直接写代码**。
2. **明确划出文件归属**：谁的代理不能碰哪些文件（含主会话正在改的
   `ContainersView.vue` / `PruneDialog.vue` / `views/ImagesView.vue` / `views/VolumesView.vue`）。
3. **把验收命令与基线数字写进任务书**（src 类型错误基线 32、vitest 基线 59 文件全绿），
   代理不需要重新建立基线。

⚠️ **教训**：子代理把预算花在调研上，等于零产出。
下一任拿到「结论 + 文件清单 + 验收命令」才能把时间花在**改代码**上。

### 3.6 Wave 3 / 4 交付与三个新挖出来的既存缺陷

#### 3.6.1 本轮新增的共享层守卫

| 守卫 | 守的是什么 | 为什么要有 |
|---|---|---|
| `tests/template-ref-integrity.spec.ts` | 脚本里 `const x = ref<InstanceType<…>>` 必须在模板里有同名的 `ref="x"` | 见下方缺陷 ①：漏写时**不报错、不告警、测试全绿**，只是界面上的按钮点了没反应 |
| `tests/mobile-danger-confirm.spec.ts` | 危险确认的两档标题 / 副标题 / 按钮文字 / 占位符**互不相同**，且副标题写清「主机 + 动作 + 对象/范围」 | AGENTS.md 陷阱 84 |
| `tests/mobile-breakpoint.spec.ts` | 断点只有一个出处（TS 常量 / UnoCSS 变体 / `main.css` 逐字相同） | 断点漂移的症状是「手机壳套桌面 CSS」，**静默** |

#### 3.6.2 三个既存缺陷（都不是本次适配引入的，但挡住了验收）

**① 七个操作对话框从界面点不开**（最严重）

`views/ContainersView.vue` 与 `views/ContainerInspectView.vue` 的 script 里都有
`const operationDialogs = ref<InstanceType<typeof ContainerOperationDialogs> | null>(null)`，
并调用 `operationDialogs.value?.openRename()` / `openEdit()` / `openRecreate()` /
`openDuplicate()` / `openAddVolumes()` / `openKill()`，
但**模板上的 `<ContainerOperationDialogs>` 没有 `ref="operationDialogs"`**。

⇒ `operationDialogs.value` 永远是 `null`，**可选链把调用整个吞掉**：
点「重命名 / 编辑并重建 / 复制 / 重建 / 追加挂载 / 终止」**什么都没发生**。
无报错、无告警、构建与类型检查全绿。

修法：模板上补 `ref="operationDialogs"`（两处各一个词）。
并新增守卫 `tests/template-ref-integrity.spec.ts` 把这一类漏写挡住
（实测全仓只此两处，补完后扫描结果为空）。

**② 「追加挂载」一条都加不上**

`ContainerAddVolumesDialog.vue` 调的是 `toVolumePayload(volumeEntries.value)`，
而 `toVolumePayload` 是**单条**映射器（入参是**一条**挂载，不是数组）
⇒ 请求体是 `{source: undefined, destination: undefined}`。
与 `ContainerConfigForm.vue:597` 的正确写法 `volumeEntries.value.map((mount) => toVolumePayload(mount))` 对照即可看出。

**③ 「离线快照」对普通主机没有字段可读**

`HostOverview` 里只有 **Agent 模式**主机的 `agentLastSeenAt`（前端 `types/api.ts` 的
`AgentHostFields` 与后端 `HostOverviewSummary.AgentLastSeenAt` 都有）；
socket / tcp 主机**没有**通用的「最后一次连上是什么时候」。
⇒ mock 侧按真实字段造了夹具（Agent 主机带 `agentLastSeenAt`），
但**普通主机的离线快照时间仍需后端加字段**才能落地。

#### 3.6.3 本轮其它共享层收口

- **手机全屏表单壳的 44px 字段规则**从 `components/business/mobile-form.css`
  收进 `styles/main.css` 的既有 `.mobile-form-dialog` 块，并删掉那 9 处
  `import '@/components/business/mobile-form.css'`。
  理由：那条规则是**全局 CSS**，靠 9 个对话框各自 import 才加载 ⇒
  新加一个手机全屏对话框**忘了 import**，字段就静默退回 32px（EP 默认），
  不报错不告警测试全绿，只是手机上难点。放进 `main.css` 才是「一处持有，漏不掉」。

### 3.7 检查点提交与全宽度矩阵（2026-12-06）

#### 3.7.1 检查点提交

`ca38584 feat(ui): 0.20.0 移动端适配实施（页面 + 共享层 + 危险确认接线）`
（分支 `feat/v0.20.0`，**未推送**；94 个改动文件，48 个新文件）。

验收（串行，`bash scripts/mobile-acceptance.sh`）：

| 检查 | 命令 | 结果 |
|---|---|---|
| lint | `pnpm lint`（`eslint . --max-warnings 0`） | ✅ **0 错 0 警告** |
| 类型 | `npx vue-tsc -p tsconfig.app.json --noEmit` | ✅ **21 条**（基线 32；21 条全在**别人**的文件里：`utils/container-input.ts` 7、`PushImageDialog.vue` 5、`mocks/**` 5、`utils/theme-mode|image-display|group-display` 3、`useShortcuts.ts` 1） |
| 单测 | `pnpm test` | ✅ **60 个文件 / 1412 个用例全绿**，0 失败 |
| 构建 | `pnpm build` | ✅ `built in 7.83s` |
| 图标产物 | 源码（剥注释后）用到的 98 个 `i-carbon-*` 类 | ✅ **产物里 0 缺失**（类名写错时 UnoCSS **静默跳过**，图标变空白） |

⚠️ **产物层为什么要单独查**：`uno.config.ts` 的 `assertIconsExist` 只校验 **safelist**，
模板里直接写的图标名不在校验范围内 ⇒ 只能靠扫产物兜底。
⚠️ 扫描时**必须先剥注释**：仓库里有几处注释**故意**写着不存在的图标名
（`i-carbon-tune` / `i-carbon-data-center-alt` 等，用���提醒「别再凭直觉写」），不剥会误判。

#### 3.7.2 全宽度截图矩阵（39 张）

`/tmp/wf-shots/`，每张都量 `scrollWidth` 与 `clientWidth`：

| 维度 | 取值 |
|---|---|
| 页面 × 视口 | 12 个页面（总览 / 主机 / 容器 / 镜像 / 卷 / 网络 / 编排 / 编排详情 / 资源 / 主机资源 / 管理 / 最近日志）× 390 + 1280 |
| 容器详情 | 四标签（概览 / 日志 / 终端 / 文件）× 390 |
| 宽度 × 指针 | 320 / 390 / 639 / 640（精细）/ 768（精细）/ 932（粗）/ 1023（粗）/ 1024（粗）/ 1280 |
| 长列表 | `bulk` 场景 1000 行 × 390 + 1280 |

⇒ **39 张全部 `scrollWidth == clientWidth`，页面级横向溢出 0。**

#### 3.7.3 顾问复核的逐条销项

顾问中途提的每一条，本轮都落到了实处：

| 顾问意见 | 处置 |
|---|---|
| 顾问复核时没带截图 | 已读图核对（容器删除的名称确认屏、清理的固定短语确认屏、Compose 详情页、用户管理页） |
| 全量状态未复验 | 已复验：lint / vue-tsc / vitest / build 四项全绿 |
| UnoCSS 产物层未验 | 已验：98 个图标类 0 缺失；`mobile:` / `desktop:` 变体规则确实存在且被媒体查询包住 |
| 旋转后确认框残留 | **已修**（`ContainersView` / `PruneDialog` 各加一条 watch）并用新增的 `--rotate` 实测：转一圈回来确认框不再弹出 |
| 运行中容器的强制删除提示未验 | 已验：截图里「该容器正在运行，需要强制删除（force）才能继续。」正常显示 |
| 只测了 390 与 1280 | 已补：39 张矩阵覆盖 320 / 639 / 640 / 768 / 932粗 / 1023粗 / 1024粗 |
| `container.col.status` 词条缺失 | 已由 Compose 线改成正确键 `container.col.state`；词条扫描现只剩 `el.pagination.pagesize` 一个**注释里的假阳性** |
| 词条扫描盲区（模板拼 key） | 已全仓核过：`t(\`…\`)` 只出现在**四个既存文件**（`AlertRulesView` / `NotificationsView` / `LoginView` / `ThemeSwitcher`），均为本次范围外 |
| spec 归位与代理在途冲突 | 两个新 spec 已归位到 `tests/`（设计稿要求），全仓 60 文件 1412 用例全绿 |
| 遗留探针文件 | `.wf-check/` 收口时清空 |


### 3.8 Wave 5：管理线与主机线（4 个代理并行）

Wave 5 由 4 个子代理并行覆盖 **11 个页面**，全部沿用「手机分支新写、桌面分支一行不动」的既定口径。

| 代理 | 页面 | 关键产出 |
|---|---|---|
| S14 | 用户 / 团队 / 角色 | 三页改卡片列表；表单对话框手机全屏单栏；权限矩阵**保留局部二维滚动**（设计稿 B7 原文）；删除走 `MobileDangerConfirm mode="name"` |
| S15 | 仓库 / 告警规则 / 全局设置 | 仓库与告警规则改卡片列表；告警用**带文字的分段按钮**切「规则 / 渠道」（`el-tabs` 标签条本身会横滚）；四个表单对话框手机全屏；全局设置把开关 / 单选抬到 44px |
| S16 | 通知 / 操作审计 / 事件流 | 三页改卡片列表 + 全屏详情；审计与事件补**时间范围筛选**（走服务端 `from` / `to`）；实时通道仍单点订阅（页内无 `subscribe`） |
| S17 | 主机状态 / 主机面板 | 离线走**横幅**而非整页替换（快照要看得见）；观测时刻有值显示时刻、无值显示「状态未知」（**不编造字段**）；磁盘类型筛选走服务端 |

#### 3.8.1 词条

Wave 5 只有 S16 需要新增词条，共 **8 条**，已用 `scripts/merge-locale.mjs` 深合并进两个语言包：

| key | 中文 | English |
|---|---|---|
| `mobile.activityHits` | 命中 {count} 项 | {count} results |
| `mobile.activityDetail` | 查看详情 | View details |
| `notification.markRead` | 标记已读 | Mark as read |
| `notification.severityAll` | 全部级别 | All levels |
| `notification.sourceAll` | 全部来源 | All sources |
| `audit.filter.timeRange` | 时间范围 | Time range |
| `audit.filter.from` | 开始日期 | Start date |
| `audit.filter.to` | 结束日期 | End date |

⚠️ `mobile.activity` 在词条里**已是字符串**（「动态」），不能再挂子键 ⇒ 改用平铺的
`mobile.activityHits` / `mobile.activityDetail`（与既有 `mobile.activityUnread` 同风格）。

S14 / S15 / S17 全部复用既有词条，**0 条新增**。

#### 3.8.2 验收（Wave 5 收口，串行）

| 检查 | 结果 |
|---|---|
| `pnpm lint` | ✅ **0 错 0 警告**（`LINT_EXIT=0`） |
| `npx vue-tsc -p tsconfig.app.json --noEmit` | ✅ **21 条**（= Wave 1–4 收口基线，未新增）；**Wave 5 的 20 个文件里 0 条** |
| `pnpm test` | ✅ **60 个文件 / 1412 个用例全绿**，0 失败 |
| `pnpm build` | ✅ `built in 7.74s` |

#### 3.8.3 Wave 5 截图矩阵（26 张）

`/tmp/wf-shots-w5/`。11 个页面 ×（390 手机 + 1280 桌面）+ 4 个窄屏 320 复核：

| 页面 | 390 | 1280 |
|---|---|---|
| 用户 / 团队 / 角色 | `sw=390 cw=390` | `sw=cw`（1270 / 1280 / 1270） |
| 仓库 / 告警 / 通知 / 设置 | `sw=390 cw=390` | `sw=cw`（1280 / 1280 / 1280 / 1270） |
| 主机面板 / 主机状态 / 主机事件 | `sw=390 cw=390` | `sw=1270 cw=1270` |
| 窄屏 320（用户 / 角色 / 通知 / 主机状态） | `sw=320 cw=320` | — |

⇒ **26 张全部 `scrollWidth == clientWidth`，页面级横向溢出 0。**

#### 3.8.4 Wave 5 的已知边界（不是缺陷，是缺后端能力）

- 用户列表**没有邮箱 / 最后登录**：`AdminUserSummary` 后端没这两个字段。
- 用户 / 团队 / 角色三页**没有筛选面板**：后端 `listUsers` / `listTeams` 只收 `pageIndex` / `pageSize`，
  `listRoles` 无分页 ⇒ 手机端不做前端过滤（只能筛到当前页，命中数会变成假数字）。
- 告警规则 / 渠道**没有服务端搜索**：`listAlertRules(host?)` 只支持按主机名过滤。
- 审计 / 事件的 `targetName` 是**名字快照不是外键** ⇒ §C3「动态日志跳转到对应容器」做不了，
  需要后端在 `AuditLogEntry` 上补 `targetId` 或提供按名解析。
- socket / tcp 主机**没有通用的最后连通时间字段**（只有 Agent 模式有 `agentLastSeenAt`）
  ⇒ 离线时显示「状态未知」而不是编一个时刻。


### 3.9 顾问终审的逐条销项（第二轮）

顾问在**终审**时提了 6 条，其中 4 条是**真实缺陷**，本轮全部修掉并复验。

#### 3.9.1 「用例数 1407 → 1412」是**记错了**，不是测试被跳过

顾问问：测试数从 1407 涨到 1412，而 `tests/` 目录没有改动，是不是跳过了或弱化了用例？

**结论：没有。** 逐个提交回退源码实测：

| 源码版本 | 用例总数 | 测试文件数 |
|---|---|---|
| `5c25dd9`（A1 基线） | **1412** | 60 |
| `084540e`（WIP 草稿） | **1412** | 60 |
| `ca38584`（Wave 1–4 检查点） | **1412** | 60 |
| `c80aeb6`（Wave 5 检查点） | **1412** | 60 |

用例数**只由 `tests/` 目录决定**（`row-action-consistency.spec.ts` 476 条、
`mock-contract.spec.ts` 218 条都是**按源码/夹具动态生成**的），
而 `tests/` 在这几个提交之间没有变化 ⇒ **1412 一直就是这个数**。
文档里此前写的「1407」是**记录错误**，已全部改成 1412。

（顺带查明：`row-action-consistency.spec.ts` 会为**新增的 `.vue` 文件**各生成一条用例，
`mock-contract.spec.ts` 会为**每个已登记错误码**各生成一条 ⇒ 源码变多时条数自然变多。
这也是为什么「条数变化」不能单独当成「测试被跳过」的证据。）

#### 3.9.2 测试里**真的**有请求打到了 `http://127.0.0.1:3000`

顾问看到验收输出里有一段 `ECONNREFUSED 127.0.0.1:3000` 的栈。查清了：

| 逃逸的请求 | 来源 | 状态 |
|---|---|---|
| `POST /api/v1/hosts/prod-01/images/update-policies/probe-containers` ×8 | `tests/containers-view.spec.ts` 没 mock `api/image-update`，而 `ContainersView` 挂载时会调 `probeContainerImageUpdates` | **已修**（补模块桩） |
| `POST /api/v1/notifications/list` ×2 | `tests/render-smoke.spec.ts` 没 mock `api/notification`（铃铛组件会拉） | **已修** |
| `POST /api/v1/hosts/prod-01/volumes/list` ×1 | 同上，没 mock `api/volume` | **已修** |
| `POST /api/v1/hosts/prod-01/networks/list` ×1 | 同上，没 mock `api/network` | **已修** |

⚠️ 这是**既存缺陷**（`api/image-update` 在 `8c58d72` 引入，spec 一直没补桩），
不是本轮引入。但它必须修：单测里发**真实网络请求**意味着
「本机 3000 端口上恰好有东西在跑时，用例拿到的数据就不可控」，
而且用例输出里永远挂着一段栈，掩盖真正的失败。

修完用 XHR 探针复扫：**0 个逃逸请求**。

#### 3.9.3 全局变量卡在手机上**根本没法编辑或删除**（真实功能缺陷）

顾问问：`/settings` 的变量表在手机上会不会溢出。实测发现比「溢出」更严重：

```
headerScrollW = 730   headerClientW = 324   bodyOverflowX = hidden
```

那张表有 5 列、列宽合计 730px，而手机容器只有 324px，Element Plus 的表头容器
是 `overflow-x: hidden` ⇒ **表头被裁掉、「描述」列与「操作」列整列在屏幕外**
⇒ 手机上读不到备注，**也根本点不到编辑与删除**。

这个洞一直没人发现，是因为 **mock 的权限目录只有 24 项、缺 `variable.read`**，
这张卡在 mock 下**根本不渲染**。

两处都修了：

1. **mock 权限目录补到 28 项**（后端 `Permission.Hosts` 12 + `Permission.Globals` 16）：
   补上 `platform.backup` / `platform.settings.write` / `variable.read` / `variable.write`，
   顺序与后端逐字一致；契约测试里钉住的条数（24 → 28）与末项名同步更新。
   ⚠️ 这也是 mock 文件自己的注释里点过名的坑（「这份列表曾经漏过」—— 这次是第三轮）。
2. **`GlobalVariablesCard.vue` 加手机分支**：一条变量一张小卡
   （名称 + 标记 / 值 + 唯一 `⋯` / 备注一行），做法与 `ComposeVariablesCard.vue` 一致；
   删除在手机上走 `MobileDangerConfirm`（输入变量名确认）；
   编辑对话框在手机上全屏单栏（`.mobile-form-dialog`）。

实测：`tables=0 / cards=2 / menus=2 / descs=2`、`sw == cw`，
编辑框 `fullscreen=true`、`inputs=[44,44,44]`、页脚按钮 `[44,44]`，
危险确认标题与提示为「输入 GLOBAL_TAG 以确认」。

#### 3.9.4 触控目标审计：24 个页面逐个量，发现 5 处不达标

设计稿口径是「**常用**触控目标至少 44 × 44 CSS px」。
本轮写了一个探针，对 24 个手机页面逐个量**有效触控目标**
（按钮 / 链接 / `label.el-radio` / `label.el-checkbox` / `.el-switch` /
`.el-input__wrapper` / `.el-select__wrapper`；**排除** EP 那些视觉隐藏的代理节点
——`el-radio__original`、`el-radio-button__original-radio`、`el-select__input`，
量它们只会得到 13×14 这种假阳性）。

结果：19 个页面 0 违规，5 处不达标全部修掉：

| 位置 | 改前 | 改后 |
|---|---|---|
| `/roles` 权限矩阵的 140 个复选框 | `14x32` | **`80x44`**（整格成为命中区；可见小方块仍 14×14 且精确居中，矩阵仍可横滚 `659 > 324`） |
| `/hosts/local/containers/:id/inspect` 角色分配区 | 输入框/下拉/两个按钮 `32` 高 | 全部 **`44`** |
| `/hosts/local/composes/shop` 复制按钮（独立出现的那个） | `24x24` | **`44x44`**（只放大命中区，图标不变） |
| `/manage` 两个文字按钮 | `32` 高 | **`44`** |
| `/settings` 保存按钮 / 单选行 / 开关 | `60x32` / `32` 高 / `40x44` | `44` / `44` / **布局盒 `44x44`** |

⚠️ 开关那一处值得单说：Element Plus 的 `.el-switch` **根节点没有固定宽度**
（宽度由内部轨道 `.el-switch__core` 的 `min-width` 决定：默认 40px、小尺寸 30px），
旋钮位移也是写死的 ⇒ 可见轨道宽度不能改。
**做法在第四轮改过一次**（见 §3.10.3）：先把根节点撑到 44px 并让轨道居中，
于是**布局盒本身就是 44×44**，而不是用伪元素向左右外扩。

另外把 `main.css` 里 `.mobile-form-dialog` 的 44px 规则从
「只管**页脚**按钮」放宽到「对话框里的**所有**按钮」——
否则对话框**正文**里的按钮（如角色分配对话框的「查询分配与角色」）仍是 32px。

#### 3.9.5 截图矩阵的探针有两个错，导致「桌面端没有表格」的假象

第一版 Wave 5 矩阵的探针 grep 从没匹配上（`mobile-shot.mjs` 把 probe 嵌在
metrics 的 `JSON.stringify({...})` 里 ⇒ 转义后的引号让正则失效），
所以只拿到了 `sw` / `cw`，`tables` / `cards` 全丢。

修完 grep 后又暴露第二个错：**Element Plus 的表格根节点是 `div.el-table`**，
里面的才是 `table.el-table__header` / `table.el-table__body`。
用 `table.el-table` 去数 ⇒ **恒为 0**，看起来像「桌面端也没有表格」。

修好后拿到的是**第一手证据**：

| 页面 | 390 | 1280 |
|---|---|---|
| 用户 / 团队 / 角色 / 仓库 / 审计 / 告警 / 通知 / 主机事件 | `tables=0`、`cards>0` | `tables≥1`、`cards=0` |
| 设置 / 主机面板 / 主机状态 | `tables=0`（本来就不是表格页） | `tables=0`（同左） |

⇒ 手机分支与桌面分支**互斥挂载**，不是「都渲染了但被 CSS 藏起来」。

#### 3.9.6 顺手修掉的工具缺陷：截图脚本不支持异步探针

`mobile-shot.mjs` 把 probe **嵌套**在 metrics 的 `JSON.stringify({...})` 里，
而 `Runtime.evaluate` 的 `awaitPromise` 只对**顶层**结果生效 ⇒
**任何自包 async 的探针都静默返回 `{}`**（看起来像「页面里什么都没量到」）。
本轮有两次因此白跑。已改成「探针单独求值一次（顶层 ⇒ 可 await），再内联进 metrics」。


#### 3.9.7 第三轮复核：复制按钮的命中区**会抢邻居的点击**（已修）

第三轮顾问问：S20 给复制按钮加的 44×44 命中区，**外扩 10px** 会不会抢走相邻元素的点击。
**会，而且是实测的**：

镜像详情页的「原始 JSON」树（`JsonTree.vue`）在 390 宽下有 10 个复制按钮，
它们的命中区**每一个**都和别的东西重叠：

```
copyBtns: 10      stolenByCount: 10
app-copy-btn => BUTTON.app-json-row.flex     ← JSON 行本身是按钮（展开/折叠）
app-copy-btn => BUTTON.app-copy-btn           ← 彼此重叠
```

后果有两个，都很糟：
- 点复制按钮**上下各 10px** 的那条带，触发的是**复制**而不是 JSON 行的展开/折叠；
- 相邻两行的复制按钮命中区互相覆盖，点 A 可能复制 B。

**根因**：S20 用**负 margin**（`margin: -10px`）把占位拉回 24px，
命中区因此**盖到了邻居身上**。命中区与布局位不一致，就一定会重叠。

**修法**：把「放大命中区」从「所有复制按钮」改成**显式选择**——
`CopyableText` 新增 `hit` 属性（默认 `'compact'` = 原样 24×24），
只有**独立出现**的复制按钮才传 `hit="comfortable"`：

| 档位 | 用在哪 | 命中区 | 布局 |
|---|---|---|---|
| `'compact'`（默认） | JSON 树里逐值复制（**行内**） | 24×24 | 不变，每行高度不变 |
| `'comfortable'` | 编排详情页的 YAML 复制（**独立**） | **44×44** | **占真实布局位**（`margin: 0`）⇒ 不可能重叠 |

⚠️ **命中区必须与布局位一致**：占真实布局位从根上不可能重叠
（代价是按钮所在处宽 20px——这正是「独立出现」的按钮该付的代价）。

**为什么 JSON 树里的不做大**：那里的复制按钮是**行内**的，
放大它要么抢邻居的点击（就是上面那个 bug）、要么让每一行都高 44px（JSON 树会明显变长）——
两者都比「这个按钮小一点」更糟。

复验（390 视口）：

| 页面 | 复制按钮 | 命中区尺寸 | 与邻居重叠 |
|---|---|---|---|
| 镜像详情 · 原始 JSON 树 | 10 | `24x24` | **0** |
| 编排详情 · YAML 头部 | 1 | `44x44` | **0** |

⚠️ **同时发现的既存问题（本轮不修，留给设计决定）**：
JSON 树里的复制按钮是 `opacity-0 hover:opacity-100` 的**悬停显现**按钮
⇒ **触屏上它根本看不见**，但仍然可以点到（`opacity: 0` 的元素照样参与命中测试）。
「看不见但点得到」在触屏上比「小一点」更糟。
修法是让它在手机端常显（`mobile:` 变体下 `opacity` 改常值），
但那会改变 JSON 树在手机上的视觉密度 ⇒ 属于设计决定，不在本轮范围。

## 3.10 第四轮：通用控件的触控目标收口（顾问复核后）

### 3.10.1 起点：镜像详情页的「跟踪此标签」按钮只有 100×24

第三轮销项后重跑 24 页审计，**唯一的红项**是镜像详情页的自动更新卡片：

```
button.el-button.el-button--primary[100x24] 「跟踪此标签」
```

根因不在这一张卡片，而在**卡片头动作区**：`size="small"` 的按钮在手机上都是 24px 高，
而 Element Plus 根本没有「触控目标」这个概念——它只管视觉密度。

### 3.10.2 审计口径的漏洞：单选**按钮组**整组没被量

修好镜像卡之后，顺手把触控探针的选择器补全，才发现自己一直在**漏测一类元素**：

```js
// 之前
"button, a[href], [role=button], label.el-radio, label.el-checkbox, .el-switch, ..."
// 之后
"button, a[href], [role=button], label.el-radio, label.el-radio-button, label.el-checkbox, .el-switch, ..."
```

`label.el-radio-button`（单选**按钮组**的命中区）与 `label.el-radio`（单选**行**）是两个不同的类名，
只写后者 ⇒ 整组单选按钮组从来没进过审计。

补上之后立刻暴露两处此前完全没看见的违规：

| 位置 | 元素 | 原尺寸 | 现尺寸 |
|---|---|---|---|
| `/settings` | 主题模式 / 每页条数（8 个按钮） | `36x44` – `70x44`（**宽不足 44**） | 全部 `44x44` 起 |
| 容器 inspect 页 | 「指标图」时间范围组（1m / 2m / 全部） | `40x22` / `40x22` / `46x22`（**高只有 22**） | `44` 高 |

### 3.10.3 修法：通用控件的触控目标归到**全局窄屏块**，各页面不再各改一份

三条通用规则进 `styles/main.css` 的窄屏块（与 `utils/mobile-breakpoint.ts` 同一个媒体查询）：

```css
.el-radio-button__inner { min-height: 44px; min-width: 44px; display: inline-flex; ... }
.el-radio              { min-height: 44px; align-items: center; }
.el-switch             { height: 44px; min-width: 44px; justify-content: center; }
```

同时**删掉**了 `SettingsView.vue` 与 `ImageAutoUpdateCard.vue` 里各自的局部副本
（通用控件只留一处规则，避免各页面各改一份而彼此漂移）。

⚠️ **开关的做法换过一次**：之前是「绝对定位伪元素向左右各扩 2px」
（把**命中区**外扩成 44×44，但**布局盒**仍是 40px）。这有两个问题：

1. 外扩出来的部分**不属于布局位** ⇒ 会盖到邻居身上——与 §3.9.7 记录的复制按钮是**同一类 bug**；
2. 「命中区 = 布局盒」这条审计口径就失效了（量布局盒会报 40px 宽）。

现在的做法是把**布局盒本身**做成 44×44：根节点 `min-width: 44px` + 轨道 `justify-content: center`。
可见轨道宽度不变（小尺寸仍是 30px、默认仍是 40px），旋钮几何完全不动，
而 EP 的点击处理器挂在**根节点**上（`@click` → `switchValue`）⇒ 根节点变宽，命中区就真的变宽。

**功能验证**（真实命中测试：在布局盒**最左侧 3px** 处取最上层元素再点击，
这一点在 30px 的小轨道之外、在 44px 命中盒之内）：

| 开关 | 布局盒 | 命中元素 | `aria-checked` |
|---|---|---|---|
| 设置页 · 实时更新（默认尺寸） | `44x44` | `div.el-switch` | `true → false → true` |
| 镜像自动更新卡（小尺寸，轨道 30px） | `44x44` | `div.el-switch` | `true → false → true` |

⚠️ 测的时候踩到一个坑：`document.elementFromPoint` 用的是**视口坐标**，
设置页的开关在首屏之外（`y=647`）⇒ 返回 `null`，看起来像「点不到」。
必须先 `scrollIntoView` 再取坐标。

### 3.10.4 对话框：主机表单 / Agent 表单在手机上还是 32px

顾问点名的「对话框从未量过」是真的：**触控审计只跑页面加载态**，而对话框要点开才出现。
补测两个对话框后：

| 对话框 | 手机上是什么 | 修之前的违规 |
|---|---|---|
| 主机表单（`HostFormDialog`） | **普通对话框**（不是 `mobile-form-dialog`） | 输入框 / 下拉 / 按钮全是 `32` 高（7 处） |
| Agent 主机（`AgentHostDialog`） | 同上 | 输入框 + 保存按钮（2 处） |

`mobile-form-dialog` 那一组规则只覆盖**手机全屏表单壳**（容器 / 镜像 / 卷 / 角色 / 团队 …），
这两个对话框不在其中 ⇒ 手机上仍是 EP 默认的 32px。

修法：全局窄屏块再补一条「**凡是手机上的对话框都算**」的通用规则：

```css
.el-dialog .el-button { min-height: 44px; }
.el-dialog .el-input__wrapper, .el-dialog .el-select__wrapper { min-height: 44px; }
```

⇒ 两个对话框复测 `bad=0`（输入框 `318x44`、按钮 `60x44` / `102x44`、单选按钮 `107x44`）。

⚠️ 这两个对话框在手机上**仍是普通对话框**（不是全屏单栏）——那是形态层面的设计决定，
本轮只保证触控目标达标，形态留给设计决定。

### 3.10.5 第四轮复验数字

| 检查 | 结果 |
|---|---|
| 触控目标审计（24 个手机页 + 3 个详情页 + 2 个对话框 + `/settings@320`） | 全部 **`bad=0`**；`sw == cw`（零横向溢出） |
| 桌面 1280 回归（**24 页逐页量过**） | 开关 `40x32`、单选按钮 `22` 高、单选行 `32` 高、按钮 `32` 高 —— 全部是 Element Plus 的**桌面默认值**，没有任何 `44` 泄漏到桌面（全局规则在窄屏块里，桌面不进） |
| 截图矩阵（11 页 × 390/1280 + 4 页 × 320） | 手机 `tables=0 / cards>0`、桌面 `tables≥1 / cards=0`；`sw==cw` |
| 开关功能 | 两处 `aria-checked` 均 `true → false → true` |
| 串行验收 | lint `0`；vue-tsc **21 条（= 基线，逐文件同基线）**；vitest **60 文件 / 1412 用例全绿**；build `✓ built in 7.81s`；三个守卫 spec `3 files / 16 tests` |

### 3.10.6 第五轮补测：对话框补第三个 + 桌面回归扩到 24 页

顾问复核指出两处证据不足，本轮补齐（**不改代码**，只补实测）：

| 补测项 | 做法 | 结果 |
|---|---|---|
| 构建镜像对话框（含 `el-switch`） | 镜像页 `⋯` → 「构建镜像」，再展开「高级选项」量里面的开关 | 对话框 `bad=0`；开关 `44x44`，最左 3px 处点击 `aria-checked` `false → true`（能切） |
| 桌面 1280 回归**扩到 24 页** | 逐页量 `.el-switch` / `.el-radio-button__inner` / `.el-radio` / `.el-button` | 开关 `40x32`、单选按钮 `22` 高、单选行 `32` 高、按钮 `32` 高；`sw == cw` —— **桌面端一个 44 都没多** |

⚠️ **口径说明**：本轮**实测过**的对话框是三个（主机表单 / Agent 主机 / 构建镜像），
其余对话框（容器创建 / 编辑 / 清理 / 拉取镜像 / 编排变量 等）走的是同一套全局规则
（`.el-dialog .el-button` / `.el-input__wrapper` / `.el-select__wrapper`），
但**没有逐个点开量过** —— 不做「所有对话框都已验证」的断言。

### 3.11 管理页入口列表按设计稿重排（真机走查后）

真机走查指出：**「管理」页的入口项，图标与文字分居卡片两端**（标题在最左、
图标在最右、中间一大片空白），视觉上是两个不相干的元素。

**根因**：实现时复用了通用资源卡 `MobileResourceCard`，并把图标塞进了它的
**徽标位**（`#badge`）——而那个徽标位是标题行里 `margin-inline-start: auto`
的右端槽位（原本放「可更新」这类状态徽标）。于是图标被顶到卡片对角。

**修法**：改用设计稿原型里本来就有的**入口列表**形态
（`docs/v0.20.0/prototype/assets/proto.css` 的 `.entrylist` / `.entry-row`，
原型 `01-shell.html` 的「8 · 管理入口」那张屏就是这个）：

| | 改前 | 改后 |
|---|---|---|
| 容器 | 7 张各自独立的卡 | **一张卡**，行间一条发丝线 |
| 行内顺序 | 标题（最左）· 图标（最右） | **图标（19px、弱化色）· 名称 · caret（16px、更淡）** |
| 行高 | 卡片内边距决定的 ~48px | 52px（原型 `min-height: 52px`） |
| 图标色 | 品牌蓝（看着像链接） | `--text-muted` |
| 尾部 | 无 | caret（`i-carbon-chevron-right`），说明这一行会「进去」 |

另外两处：

- **主题切换 / 账户菜单**从「正文第一行的一张空卡」挪到**页头右侧**
  （`MobileResourceList` 新增 `#header-extra` 插槽）——
  手机上没有桌面顶栏，这两个按钮的位置感此前靠一张空卡撑出来的，
  而空卡右边两个孤零零的图标更像「没画完」。
  ⚠️ 单独开插槽而不是塞进 `actions`：`actions` 是**进 `⋯` 菜单**的动作，
  这两个按钮是「点一下就执行」，不该再多点一次。
- 计数文案从「命中 N 项」（检索语汇）改成「**共 N 个入口**」
  （新增词条 `mobile.common.entries`，经 `scripts/merge-locale.mjs` 合并）。

实测（390 / 320 视口）：

| 检查 | 结果 |
|---|---|
| 触控审计 | `bad=0`；`sw == cw` |
| 入口行（390） | 行 `356x52`；图标 x=29 → 名称 x=62 → caret x=342（顺序正确） |
| 入口行（320） | 行 `286x52`；顺序同上；无横向溢出 |
| 颜色 | 图标 `rgb(100,116,139)`、caret `rgb(148,163,184)`（不再是品牌蓝） |
| 回归 | lint `0`；vue-tsc **21 条（= 基线）**；vitest **60 文件 / 1412 用例全绿**；4 个守卫 spec **492 通过** |

## 3.12 概览页补密度 + 主机详情页重组（真机走查后）

真机走查提了两条：**「概览」页除现有数据外，还要有机器性能与 Docker 情况，并且能点进去**；
点进去的详情页**上半是性能 + Docker 情况，下半是容器列表**。

### 3.12.1 「机器性能」的数据边界：只有静态规格，没有实时占用

Docker Engine API **没有宿主机级实时指标端点**：`/info` 只给 `NCPU` / `MemTotal`
这样的**静态上限**，`docker stats` 只针对容器（`HostStatusView.vue` 早已写明这条边界）。
因此「机器性能」= **CPU 核数 · 内存总量 · OS / 架构 / 内核**，外加容器聚合（运行/总数）——
**不编造百分比**。拿不到时（离线主机 / 详情还没回来）一律显示「—」，不写 0。

### 3.12.2 概览页：三列磁贴 + 主机卡两行新信息

- 顶部加**三列紧凑磁贴**（总量 / 在线 / 离线），与桌面 `StatCard` **同源词条**（`overview.stat.*`）；
- 每张主机卡加两行：**机器性能**（`24 核 · 62.5 GiB`）与 **Docker 情况**（`27.3.1 · 容器 34/54`）；
  标签列宽从 `w-16` 放宽到 `w-20`（放得下「机器性能」四字）；
- ⚠️ **没有数据就不画那一行**（`v-if="hasPerformance"` / `v-if="hasDocker"`）：
  主机管理页的卡片来自管理端摘要（`AdminHostSummary`），那里**没有** `daemon` / `counts`，
  三台主机各挂一行破折号 ⇒ 整页都是「—」，看着像功能坏了；
  离线主机同理（概览页那条「暂无可用快照」的提示已经说清楚了）；
- ⚠️ **磁贴图标必须放进有尺寸的盒子**（`grid h-6 w-6 place-items-center`）：
  图标类本身只是背景图，直接放在行内元素里宽高都是 0 ⇒ **图标不画出来**（第一版踩的就是这个坑）。

### 3.12.3 主机详情页：性能 + Docker 情况在上，容器列表在下

`HostDashboardView` 的**手机分支**重排（桌面分支一行不动）：

| 位置 | 内容 |
|---|---|
| 页头 | 主机名（`text-xl`，与其它手机页同字号）+ 状态药丸 + 连接方式 + `⋯` |
| 身份卡 | 端点 + 观测时刻 |
| 上半 | **机器性能**（OS / 架构 / 内核 / CPU 核数 / 内存总量） |
| 上半 | **Docker 情况**（四类资源磁贴 + 容器状态明细 + 镜像体积 + 引擎与安全分组） |
| 下半 | **容器列表**（名称 + 状态徽标 + 镜像；点进去是容器详情）+「查看全部容器」 |

- 容器列表只**预览前 20 个**：这一页回答「这台机器上跑着什么」，翻页与筛选属于容器列表页；
- ⚠️ **容器请求只在手机端发**（桌面分支不显示这个列表，多发一次就是白花一次往返），
  实测桌面视口打开主机概览的 `containers/list` 请求数 = **0**；
- 「命中 N 项」**只在拿到结果且 N > 0 时显示**：加载中与失败时都写「命中 0 项」会被读成
  「这台机器没有容器」，而真相是「还没查到 / 查不到」；
- 容器请求失败**不整页替换**（离线时上半部分的性能与 Docker 情况仍然要看）；
- 原先的「主机信息 / 引擎信息 / 仓库与安全」三卡 + chips 筛选**收成两张卡**：
  用户要的是「性能 + Docker 情况**同时**可见」，chips 恰恰会把其中一张藏起来；
- 概览页点主机卡现在进**主机详情页**（原先进「资源入口」页）；
  资源入口仍在详情页的「资源」链接与底栏「资源」里可达。

## 3.13 动态区顶部与其它页统一（真机走查后）

真机走查指出：**「动态」区的顶部和其它页不一样**。

### 3.13.1 差在哪：多了一条别人都没有的吸顶条

- 活动区（通知 / 审计 / 最近日志）的顶部是**全局吸顶条**：
  `text-lg` 的「动态」二字 + 一排标签（`MobileNavigation.vue`），
  它在滚动区**之外**，永远浮在顶部；
- 其它手机页（概览 / 管理 / 资源 / 容器）的标题是**内容区里的大标题**
  （`text-xl`，随页面一起滚走）。

于是动态区三个子页**同时有两条标题**（吸顶的「动态」+ 内容区的「通知中心」/「操作审计」/
「最近容器日志」），顶部看上去像另一个产品。

### 3.13.2 改法：标签行下沉到标题下方

- 删掉 `MobileNavigation.vue` 里活动区的整条吸顶页头（含 `.mobile-tabs` 样式）；
  活动区三个子页与概览 / 管理一样是「一级页」⇒ 只有底栏，没有多余的顶部；
- 新增共享组件 `components/common/MobileActivityTabs.vue`：
  三个子页标签（**按 `audit.read` 权限过滤**），横滑、每个 ≥ 44px 高、当前页带品牌色下划线；
- `MobileResourceList` 新增 `#below-heading` 插槽（标题行之后、工具条之前），
  三个活动子页把标签行插在**标题正下方**。

⚠️ 标签行**不用等分网格**：英文标签（Notifications / Audit Logs / Recent Logs）
在 320px 视口下等分会挤到换行 ⇒ 改成「不换行 + 横向滚动」。

实测（390 / 320 视口）：通知 / 审计 / 最近日志三页 `overflow=0`；
标签项高 **44px**（80 / 80 / 108 宽），页面上**没有低于 44px 的可点元素**。

### 3.13.3 顺带修掉：主机详情页的返回目标

主机详情页（手机端）是从**概览**点主机卡进来的，但上下文条的返回却指向「资源」页
（主机作用域的根）——「‹ 资源」把人送去一个他没去过的页面。
现在返回目标改为**概览**，文案也同步改成「‹ 概览」（文案必须与目标一致，否则是骗人的导航）。

### 3.13.4 新增守卫

`tests/mobile-top-consistency.spec.ts`（**6 条**）守住这轮的三条不变量：
① 全局页头不再出现活动区吸顶条；② 动态区三个子页**都**挂了活动标签（漏一个就进不去兄弟页）；
③ 手机端主机卡给出「机器性能 / Docker 情况」两行；④ 主机详情页给出性能 / Docker 情况 / 容器列表三段。
—— 这类退化**不会编译失败、也不会报错**，只有「看着不一样」，所以必须有守卫。

### 3.13.5 本轮复验数字（390 / 320 两个视口 × 5 页）

| 检查 | 结果 |
|---|---|
| 页面级横向溢出 | 通知 / 审计 / 最近日志 / 概览 / 主机详情 —— `overflow=0`（390 与 320 均是） |
| 触控目标 | 五页**没有**低于 44px 高的可点元素（`small=[]`）；活动标签项 **44px**；容器行 **50px** |
| lint | `0` |
| vue-tsc | **22 条 = 基线**（21 条在 `src`、1 条在 `node_modules`），**没有一条**落在本轮改动的文件里 |
| vitest | **61 文件 / 1418 用例全绿**（基线 60 / 1412，新增 1 个守卫文件 + 6 条用例） |
| build | `✓ built in 7.95s` |
| 词条 | zh-CN **1763** / en-US **1763**（中英键集合一致）；唯一报出的 `el.pagination.pagesize` 是**既存误报**（它在 `ListPagination.vue` 的注释里） |

## 3.14 第四阶段之二：rebase 到 0.19 后的移动端适配（本轮）

### 3.14.1 起点：先 rebase，再补做 0.19 新增面的移动适配

- `feat/v0.20.0` 从 `3cdec7b` rebase 到 `feat/v0.19.0` @ `1154826`，
  **16 个提交全部重放成功**（收尾提交 `b49aed9`）；备份分支 `backup/v020-before-rebase-v019` = `53672f3`。
  冲突 9 个文件（3 文档 + 6 代码），处理规则：**文档取并集**（以 0.19 为底稿补 0.20 内容）、
  **代码两侧机制并存**。
- 计划文档：[v0.20.0/mobile-plan-0.19-adaptation.md](./mobile-plan-0.19-adaptation.md)，
  经 **11 轮顾问审阅**后定稿（提交链 `27211e9` → `8286f81` → `60cc382` → `d4e7538` → `a9e950c` →
  `cf61de7` → `b39b9b0` → `ac9a2a6`）。
- 本节记录计划的实施结果、**实测数字**与偏离计划之处。

### 3.14.2 实施批次与落点

| 批次 | 落点 | 做了什么 |
|---|---|---|
| A0 | `HostCard.vue` | `enterOnActivate` 改用 `withDefaults(..., { enterOnActivate: true })` —— 修前点主机卡**恒跳 `/overview`**（prop 未传时被 Vue 转成 `false`），修后跳 `/hosts/<主机名>/dashboard`，`aria-label` = 「进入主机 prod-01」 |
| A1 | 新建 `MobileHostMetrics.vue` | 状态页手机分支的「实时指标 = 不支持」占位块，换成**一行一个指标**的列表（当前值 + `MetricSparkline` 迷你走势，不依赖 hover / 键盘；缺值一律破折号） |
| A2 / A2c | `HostDashboardView.vue` | 概览页手机分支挂 `HostPerformanceCards`（与桌面**同组件同数据**）；规格三行（OS / 架构 / 内核）**常驻**，容量两行（核数 / 内存总量）仅在**没有真实读数**时降级显示（避免同一台机器出现两个内存数字） |
| A5 | `HostStatusView.vue` + `uno.config.ts` | 页头字号统一到 **20px（`text-xl`）**：状态页 `h1` 由 `text-lg` 改 `text-xl`；`app-page-title` 由 `text-lg sm:text-xl` 改 `text-xl` —— **只影响 < 640px**，桌面（≥640px 本来就是 `sm:text-xl`）**零变化** |
| B | 新建 `MobileContainerUsage.vue` | 状态页手机分支新增「容器占用」区：名称 + 镜像 / 状态 + CPU% / 内存 / 网络收发；排序 chips 可横滑且 ≥ 44px；**只读**（另建组件，不动 `ContainerUsagePanel.vue`，避免与 0.19 在途改动冲突） |
| C1 | `HostMetricsHelpView.vue` | 目录锚点由 `block rounded px-2 py-1`（28px 高）改 `flex min-h-11 items-center rounded px-2 py-1` |
| C2 | 新建 `MetricsHelpLink.vue` | 指标异常时给出「打开配置帮助」入口：文案复用既有 `hostMetrics.help.open`（**不新增词条**）、**站内跳转**（不用 `target="_blank"`）、锚点 `#reasons`；判定与桌面 `AppStatusBar.needsHelp()` 同口径（`loading` 不算异常） |
| C3 | `ReverseProxyDialog.vue` + 两个视图 | 手机端可达性：触发按钮加 `!min-h-11`（EP 默认 32px < 44px）；入口**内联、与桌面同位置同组件**（容器详情概览区 / 编排详情概览页签） |
| D1 / D2 | 新建 `tests/mobile-host-metrics.spec.ts` | 5 条守卫：状态页挂 A1 组件且**无**「不支持」占位（比对前 stripComments，因本文件注释里含「不支持」三字）、概览页含 `HostPerformanceCards` 与 `hasRealMetrics`、两页都用 `useHostMetricsStatus` + `MetricsHelpLink`、`MetricsHelpLink` 的状态条件与路由、反代配置在两个视图都有引用 |
| D3a / D3d / D5 | 三个视图 | 计划点名的四项**都修**（不是「记录」）：320 概览 2 处卡片内溢出、「全部资源」链接 42×44、帮助页章节锚点 28px、设置页 `input[type=file]` 265×27 |

### 3.14.3 顺带修掉的三个既存问题

1. **词条里的假话**：`mobile.hosts.performanceHint` 原写「Docker API 不提供宿主机级实时占用」。
   0.19 之后平台本地采集与 Agent 都提供真实读数，这句话会让人以为**根本采不到** ⇒ 改为
   「CPU 核数与内存总量是静态规格，不随采样更新。」（中英同改）。
   ⚠️ **桌面端**的同类文案（「CPU 核数与内存总量是静态上限（Docker API 不提供宿主机级实时指标）」）
   **本轮不动**（桌面分支一律不动）：它陈述的是「Docker API 提供不了」这一事实，
   而手机端那句会被读成「整个系统都提供不了」。
2. **mock 会话保真度**（`mocks/handlers/auth.ts`）：身份改从令牌还原，refresh token 与账号偏好落
   `sessionStorage`，删掉 `accessAccounts` Map —— mock 的模块级状态在**整页跳转后归零**，
   依赖服务端会话的 handler 必须落 `sessionStorage`，否则整页跳转后被登出。
3. **单列 `grid` 的隐式轨道按 max-content 撑开** ⇒ 里面的 `truncate` 失效 ⇒ 内容溢出到卡片外
   （页面级溢出仍是 0，但读者看到的是「少了一截」）。真根因不是 `truncate` 写错，而是
   **必须显式 `grid-cols-1`**（= `minmax(0,1fr)`）+ 子项 `min-w-0`。
   同批还修掉：负外边距 `-mx-1` 让容器比父级宽；`el-radio` 的 `white-space: nowrap`
   让长文案在窄屏被 `overflow-hidden` 的卡片裁掉（手机端加 `mobile:whitespace-normal` + `mobile:max-w-full`）。

### 3.14.4 44px 尺子落进仓库（批次 D3c）

`scripts/mobile-touch-rules.mjs` 是**测量口径的唯一出处**，探针 `scripts/mobile-touch-probe.mjs` 从它读：

- `MIN_TOUCH_PX = 44`；
- `EP_HIDDEN_CONTROLS`：EP **视觉隐藏**的原生控件（`el-radio__original` / `el-radio-button__original-radio` /
  `el-checkbox__original` / `el-switch__input`）—— ⚠️ **不含 `el-switch__core`**：
  它是**可见**的药丸（实测 40×20）、也是真能点的目标，豁免它等于把它从尺子上抹掉 ⇒ 改量外层 `.el-switch`；
- `EP_FIELD_CAPTIONS`：`el-form-item__label`（表单项**标题**，不是控件；真正的控件是它下面那个输入框，
  输入框自己已按祖先口径量过）；
- `INTERACTIVE_ANCESTORS`：`el-select__input` → `.el-select__wrapper`、
  `el-input__inner` → `.el-input__wrapper`、`el-switch__core` → `.el-switch`；
- **只统计可见目标**：判定用 `checkVisibility()`。

⚠️ **可见性判定踩过的坑**：Chrome 对**收起的 `<details>` 折叠区**用 `content-visibility: hidden`，
被收起的元素**自身 computed style 全是正常的、`getBoundingClientRect()` 也非零**，
但用户根本看不到 ⇒ 只看元素自身样式，会量出一堆页面**根本不显示**的假缺陷。
改用 `checkVisibility()` 后，祖先的 `content-visibility:hidden` 才算得进来。

### 3.14.5 尺子的已知答案自检（改尺子必须自检）

| 场景 | 期望 | 实测 |
|---|---|---|
| 容器详情页（折叠区**收起**） | 折叠区里的东西**不算** | `smallVisibleCount = 0` |
| 同页，**展开**折叠区 | 表单项标题豁免、**按钮仍被报出** | 标题 45×22 / 28×22 豁免；两个 32px 按钮被报出 |
| 同页，**把按钮压回 32px** | 按钮**必须**被报出 | `smallVisibleCount = 2`（60×32 / 100×32） |
| 设置页单选组 | `.el-radio` **仍要量** | 两个单选 246×44 / 162×44，`hasCaptionCls = false`（豁免没碰到它们） |

### 3.14.6 本轮复验数字

390 / 320 两个视口 × 8 个页面（探针口径 = `scripts/mobile-touch-rules.mjs`）：

| 页面 | 视口 | overflowPx | smallVisible | overflowing | clipped | headerFont |
|---|---|---|---|---|---|---|
| `/hosts/agent-01/status` | 390 | 0 | 0 | 0 | 0 | 20px |
| `/hosts/agent-01/status` | 320 | 0 | 0 | 0 | 0 | 20px |
| `/hosts/agent-01`（概览） | 390 | 0 | 0 | 0 | 0 | 20px |
| `/hosts/agent-01`（概览） | 320 | 0 | 0 | 0 | 0 | 20px |
| `/help/host-metrics` | 390 | 0 | 0 | 0 | 0 | 20px |
| `/settings` | 390 | 0 | 0 | 0 | 0 | 20px |
| `/settings` | 320 | 0 | 0 | 0 | 0 | 20px |
| 容器详情 `/hosts/local/containers/<id>/inspect` | 390 | 0 | 0 | 0 | 0 | 16px ¹ |
| 同上 | 320 | 0 | 0 | 0 | 0 | 16px ¹ |
| 编排详情 `/hosts/local/composes/shop` | 390 | 0 | 0 | 0 | 0 | 20px |
| 同上 | 320 | 0 | 0 | 0 | 0 | 20px |
| `/hosts/prod-01/status`（needs-agent 态） | 390 | 0 | 0 | 0 | 0 | 20px |

¹ 容器详情页的 16px 是**布局壳页头**（`ContainerDetailLayout` 的 `.mobile-detail-title`，1rem），
与 A5 统一的**页面页头**不是同一族元素（本轮不动，见 §5）。

**两条采集路径同值**（D3b）：`agent-01`（Agent 上报）手机端读数与桌面**逐项相同** ——
CPU 19.1% / 内存 47.2%（30.2 / 64.0 GiB）/ 1 分钟负载 0.84（5 分钟 0.76 · 15 分钟 0.69）/
磁盘 40.7%（208.2 / 512.0 GiB）/ 网络 下行 64.7 KiB/s 上行 48.3 KiB/s。

**C3 可达性**：容器详情页手机端「生成反代配置」按钮实测 **116×44**（类名 `el-button !min-h-11`），
页面正常渲染（`main` 文本 520 字）。
⚠️ 上一轮记录过一次「容器详情页手机端只渲染出壳页头、`main` 为空」——**是 URL 写错了**：
真实路由是 `hosts/:hostId/containers/:id/**inspect**`，少了 `/inspect` 就会命中 layout 父路由
（壳页头与页签都在，子路由不匹配 ⇒ `main` 为空）。**不是 mock 缺陷，也不是本轮改动引入。**

**C2 帮助入口**：`prod-01`（needs-agent 态）两个页面都出现「打开配置帮助」，**90×44**，
href = `/help/host-metrics#reasons`；`agent-01`（状态 ok）按设计**不显示**。

**桌面回归（D4，1280）**：`/hosts/agent-01`、`/hosts/agent-01/status`、`/settings` 三页
`overflowPx = 0`；性能卡 / 趋势图 / 容器占用与 rebase 前一致（截图核对）。
⚠️ 桌面 `smallVisibleCount` 非零是**预期的**：44px 是**手机**口径，桌面指针目标本就小于 44。

**工程校验**：

| 检查 | 结果 |
|---|---|
| `pnpm lint` | **0 错误** |
| `npx vue-tsc -p tsconfig.app.json --noEmit` | **src 21 条 = 基线**（node_modules 1 条），**无一条**落在本轮改动文件 |
| `pnpm test` | **66 文件 / 1558 用例全绿**（基线 65 / 1543） |
| `pnpm build` | `✓ built in 8.58s`；产物里 `.mobile\:!min-h-11` 等**确实包在** `@media(max-width:639px),(pointer:coarse)and (max-width:1023px)` 内 —— UnoCSS 类名失效是**静默**的，必须验产物 |
| 词条 | 中英键集合一致（本轮只改了 1 个 key 的中英两句） |

### 3.14.7 范围偏离记录（顾问要求写进本文件）

计划 §D3 只覆盖 0.19 新增面；本轮**额外**动了两处更早阶段（0.20 手机端容器详情页）的代码，
原因是它们在本轮被 C3 触及、且实测存在 44px 违规：

| 位置 | 改动 | 依据 |
|---|---|---|
| `ContainerRoleAssignments.vue` | 「查询分配与角色」「分配角色」两个按钮加 `mobile:!min-h-11` | 展开折叠区后实测 130×44 / 88×44（修前 32px） |
| `ContainerRawInspect.vue` | 「刷新」「复制 JSON」两个按钮加 `mobile:!min-h-11` | 展开折叠区后实测 60×32 / 100×32（修后 44px） |

两处都用 `mobile:` 变体，**桌面端零变化**。

## 4. 基线（实施前采集）

| 检查 | 命令 | 基线值 |
|---|---|---|
| 前端类型错误（逐文件） | `npx vue-tsc -p tsconfig.app.json --noEmit` | **35 条**（`pnpm typecheck` 是空跑，必须带 `-p tsconfig.app.json`）。A1 改动前后逐条对比：**条数不变、无新增**，仅行号位移 |
| 前端单测 | `pnpm test`（`vitest run`） | **1321 用例全绿**；1 个套件失败：`tests/image-update.spec.ts` 报 `Failed to resolve import "@vue/server-renderer"`（`package.json` 未声明该依赖）。**在 HEAD `f4750c1` 上同样失败**，属既存缺陷 |
| 前端 lint | `pnpm lint`（`eslint . --max-warnings 0`） | ✅ 通过 |
| 前端生产构建 | `pnpm build` | ✅ 通过（`built in 6.92s`） |
| 后端 | 本版预计不动后端；如涉及则 `dotnet build -c Release --nologo` / `dotnet test -c Release` | 未跑（A1 只改前端 mock 与开发期脚本） |

---

## 5. 遗留问题与未决项

- v2 图册提交为 `f4750c1`，可从 Git 历史查看。
- A1 遗留（详见基线文档 §8）：只覆盖 4 个页面 × 2 视口；320 / 639 / 1023 / 1024 边界与粗指针横屏留到 A2；
  长列表**没有帧率 / 滚动性能度量手段**（仓库无 puppeteer / playwright、无性能脚本），A8 需先定口径。
- A1 发现的既存不一致：主机概览「运行 33」vs 列表「运行中 37」——概览只算 `state.status === 'running'`，
  列表分面把 `paused` / `restarting` 也算进「运行中」。A6 / A7 统一反馈态时需拍板。
- v1 的 46 张截图与 HTML 已被 v2 覆盖；如需回看 v1，只能从 git 历史或会话快照里找。

### 5.1 本轮（§3.14）留下的未决项

- **容器详情页的壳页头是 16px**（`ContainerDetailLayout` 的 `.mobile-detail-title`，1rem），
  与 A5 统一的**页面页头** 20px 不是同一族元素。它是「返回 + 容器名 + ⋯」的紧凑条，
  本轮**未动**（桌面分支一律不动 + 该布局不在本轮计划范围）——**是否统一到 20px 待用户拍板**。
- **桌面概览页 `h1` 是 24px**（桌面分支自己的 `text-xl sm:text-2xl`），桌面状态页 / 设置页是 20px。
  这是**既存**的桌面不一致（不是 A5 引入：桌面 ≥640px 本来就是 `sm:text-2xl`），本轮未动。
- **0.19 worktree 曾有未提交改动**（后已提交并合入 dev）：当时 rebase 的基线为 `1154826`，后续已解除该阻塞。
- **分支已合并到 dev**（`7c4e986`）；尚未推送远端，也未部署。
- **真机验收（C7）未做**：需要 iPhone Safari + Android Chrome 两台真机，
  记录模板 `docs/v0.20.0/m1-m10-record-template.md`，**必须由用户执行**。
- **后端集成测试**：本轮未改后端；合入后在主工作树跑过 Release 构建、单测与集成测试（见提交记录），本段只描述当时工作树环境。
