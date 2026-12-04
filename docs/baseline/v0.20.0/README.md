# 0.20.0 移动端适配 · A1 基线与测试数据

本目录是 **A1「固定基线与准备数据」** 的产物：实施前的界面基线、mock 测试场景、
实际列表查询口径，以及 0.19.0 四项前置的可用性结论。

设计稿见 [../../v0.20.0-mobile-design.md](../../v0.20.0-mobile-design.md)（A1 一节），
进度与决策见 [../../v0.20.0-mobile-progress.md](../../v0.20.0-mobile-progress.md)。

---

## 1. 采集环境

| 项 | 值 |
|---|---|
| 分支 / 提交 | `feat/v0.20.0` @ `f4750c1`（设计资产提交） |
| 前端 | `src/Whalefleet.UI/`，Vite 7.3.7，node v26.13.1，pnpm 12.11.2 |
| dev server | `pnpm dev:mock`（`VITE_ENABLE_MOCK=true`），**端口 30130**（30123 被已部署的 `whalefleet-direct-1` 占用，用 `VITE_DEV_PORT=30130` 覆盖） |
| 浏览器 | MyPC 上的 `microsoft-edge` 158.0.4370.45，`--headless=new --remote-debugging-port=9333` |
| 截图工具 | `scripts/mobile-shot.mjs`（CDP over Node 全局 `WebSocket`，零依赖） |
| 数据源 | **全部为 mock**（MSW service worker）。本版不动后端，基线也不依赖真实守护进程 |

### 1.1 复现方式

```bash
# MyPC 侧
cd /workspace/projects/Whalefleet/.worktrees/feat-v0.20.0/src/Whalefleet.UI
export PATH=$HOME/.nvm/versions/node/v26.13.1/bin:$PATH
VITE_DEV_PORT=30130 pnpm dev:mock            # 后台

# 另开一个 headless Edge
/usr/bin/microsoft-edge --headless=new --no-sandbox --disable-gpu \
  --remote-debugging-port=9333 --remote-allow-origins='*' \
  --user-data-dir=/tmp/wf-edge-profile about:blank

# 回到仓库根拍一张
cd /workspace/projects/Whalefleet/.worktrees/feat-v0.20.0
node scripts/mobile-shot.mjs http://127.0.0.1:30130/overview out.png \
  --width 390 --height 844 --mock default --user admin --reset-storage
```

⚠️ **`--reset-storage` 是基线可复现的前提**：视图模式（列表 / 分组）与每页条数都是
**持久化的用户偏好**，而 headless 浏览器用的是跨次运行共享的 profile。不清掉的话，
上一轮点过「分组」或「全部」，下一轮就悄悄带着它跑——本轮实测就踩过：
长列表第一次量出来「1000 行全渲染、5.9 万节点」，实际是分组模式（`windowed` 因 `grouped` 为真而恒为 false）。

### 1.2 `scripts/mobile-shot.mjs` 本轮扩展

脚本原本只支持手机视口（`mobile: true` 写死），A1 按设计稿的启用条件补齐：

| 新参数 | 作用 | 为什么需要 |
|---|---|---|
| `--desktop` | `mobile: false` + 精细指针 | 1280 基线；也用于验证「精细指针 639 ↔ 640」边界 |
| `--coarse` | `Emulation.setTouchEmulationEnabled` | **实测 `mobile: true` 不会让 `(pointer: coarse)` 命中**（metrics 里 `coarse: false`）。启用条件的上半段「粗指针且 < 1024」必须靠它才能走到 |
| `--mock <场景>` | 追加 `?mock=<场景>` 并等 `window.__MOCK__.ready` | service worker 首次注册后可能需要一次重载才真正接管 |
| `--user <用户名>` | 走 mock 登录（密码 `demo1234`）注入会话 | 伪造令牌的 `permissions` 是空集，而 `isAdmin` 判据是**权限集**不是角色名，会被守卫挡在门外 |
| `--wait-for <选择器>` / `--eval` / `--probe` | 等待、截图前执行、截图后度量 | 记录实际请求与 DOM 度量 |
| `--log-requests <子串>` | 记录匹配请求的方法 / URL / **请求体** | A1 要记「实际列表查询」；A4 要把页码与排序搬进 URL，搬之前得先知道现在到底发了什么 |
| `--reset-storage` | 导航前 `localStorage.clear()` | 见 §1.1 |

metrics 固定输出 `matchMedia` 的**实测**值（`narrow` / `coarse` / `hover` /
`coarseAndBelow1024`）、`window.__MOCK__` 状态、页面级横向溢出、节点数。

**已实测的媒体特性**（390 / 1023+coarse / 1280+desktop）：

| 视口 | `narrow` | `coarse` | `coarseAndBelow1024` |
|---|---|---|---|
| 390 × 844（`mobile: true`） | true | **false** | false |
| 1023 × 768 + `--coarse` | false | true | **true** |
| 1280 × 800 + `--desktop` | false | false | false |

⚠️ headless Edge 下 `(hover: hover)` 三种模式**都是 false**，因此 hover 相关样式
无法用截图验证，只能靠代码审查或真机。

---

## 2. 基线截图

`shots/` 下 10 张，全部 `default` 场景 + `admin` 账号 + `--reset-storage`。
**同一份数据重拍两次，节点数逐张一致**，基线可复现。

| 文件 | 页面 | 视口 | 节点数 | 页面级横向溢出 |
|---|---|---|---|---|
| `overview-390.png` | `/overview` | 390 × 844 | 560 | 0 |
| `overview-1280.png` | `/overview` | 1280 × 800 | 560 | 0 |
| `host-dashboard-390.png` | `/hosts/local/dashboard` | 390 × 844 | 484 | 0 |
| `host-dashboard-1280.png` | `/hosts/local/dashboard` | 1280 × 800 | 484 | 0 |
| `containers-390.png` | `/hosts/local/containers` | 390 × 844 | 1859 | 0 |
| `containers-1280.png` | `/hosts/local/containers` | 1280 × 800 | 1865 | 0 |
| `container-detail-390.png` | `/hosts/local/containers/a1b2…a1b2/inspect` | 390 × 844 | 566 | 0 |
| `container-detail-1280.png` | 同上 | 1280 × 800 | 566 | 0 |
| `containers-bulk-all-390.png` | 容器列表 · `bulk` · 1000 行「全部」 | 390 × 844 | — | 0 |
| `containers-bulk-all-1280.png` | 同上 | 1280 × 800 | — | 0 |

### 2.1 390 基线呈现的现状（实施前）

- 页面级 `overflow = 0`，但**表格在卡片内部横向被裁**（`el-table--scrollable-x`，
  390 下只露出「名称 / 镜像」两列，镜像列右侧被切掉）。这正是 A5 要换成卡片的原因。
- 顶栏仍是桌面三件套（汉堡 / 被截断的 Brand / MOCK 角标 / 主题 / 铃铛 / 用户）。
- 列表页头仍有：视图切换、状态 chips、「新建容器」、两个搜索框、**常驻批量按钮**
  （启动 / 停止 / 重启 / 删除 / 更多操作，未选中时 `disabled`）、刷新 / 自动刷新 / 显示列。
- `ListToolbar` 已有 `max-sm:` 的 order / basis 调整，但**结构仍是桌面三组**。

---

## 3. 测试场景（mock）

设计稿 A1 要求：两台可见主机、一个只有读取权限的账号、一台不可见主机、
普通容器 + Compose 组、1000 行「全部」结果。

| 要求 | 现状 | 本轮改动 |
|---|---|---|
| 两台可见主机 | `local`（socket，online）、`prod-01`（tcp，online） | 已有 |
| 一台不可见主机 | 无 | **新增 `scoped` 场景**：`hostsFor` 收窄为 `local` + `prod-01`，`staging-01` 不可见 |
| 只有读取权限的账号 | `viewer`（6 个 `*.read` 权限，无写权限） | 已有；截图脚本加 `--user viewer` |
| 普通容器 + Compose 组 | 53 条，含 `shop` / `blog` / `lab` / `external` 四个 Compose 项目 | 已有 |
| 1000 行「全部」结果 | 无 | **新增 `bulk` 场景**：总数正好 1000 |

### 3.1 `scoped`（授权收窄）

```bash
node scripts/mobile-shot.mjs http://127.0.0.1:30130/overview out.png \
  --mock scoped --user viewer
```

实测：`POST /api/v1/hosts/list` → `["local:online","prod-01:online"]`；
`viewer` 登录拿到 6 个权限。

**深链行为已验证**：直接打开 `/hosts/staging-01/containers` 会落到 `/overview`
（`router/index.ts` 的守卫在 `host.ensureLoaded()` 之后把不在列表里的 hostId 判为未知主机并回退）。

⚠️ **已知缺口**：只收窄了 `hostsFor`。主机作用域的**资源**端点（容器 / 镜像 / 卷 /
网络 / 编排）在 mock 下仍会为 `staging-01` 返回数据——mock 没有服务端中间件。
前端侧已由路由守卫兜住，所以 A2/A7 的「不可见主机」验收走的是守卫这条路径。

### 3.2 `bulk`（1000 行）

`src/mocks/data/containers.ts` 新增批量种子，**数量按运行期推导**
（`BULK_TOTAL_ROWS - (3 + CONTAINER_SEEDS.length)`），既有夹具增删时总数仍是 1000。

实测（`POST /hosts/local/containers/list`）：

| 请求 | 结果 |
|---|---|
| `{ pageIndex: 0, pageSize: 20, state: 'all' }` | `total: 1000`、`items: 20`、`pageSize: 20` |
| `{ pageIndex: 0, unpaged: true, state: 'all' }` | `total: 1000`、`items: 1000`、`pageSize: 1000` |

分面计数自洽：`all 1000 = running 748 + stopped 192 + failed 60`；
`byProject` 为 992 条无项目 + `blog 3` / `external 1` / `lab 1` / `shop 3`。

主机概览计数同步换成 1000 行那一份（`MOCK_HOST_COUNTS_BULK`），避免
「概览说 54、列表说 1000」这种会被当成前端 bug 报上来的幽灵问题。

**确定性**：批量种子的名字、端口、状态、退出码全部由 `index` 推导，无随机数。
批量行的创建时间落在既有夹具**之后**（30 天前起、每条再早 17 分钟），
因此列表首屏仍是那批语义夹具（含 Compose 分组），批量行往下滚才出现。

⚠️ 批量容器**不在** `MOCK_CONTAINER_DETAILS` 里（否则默认场景会从 53 条变成 1000 条，
所有既有走查与基线全部失效）。连带影响：
`resolveMockContainerId`（容器作用域的角色分配用）只认基础夹具，
对批量容器 ID 会返回 404——手机侧流程不涉及该端点，A1 记为已知限制。

---

## 4. 实际列表查询（`--log-requests` 实测）

容器列表页首屏发出的**唯一**请求：

```
POST /api/v1/hosts/local/containers/list
{"search":"","label":"","state":"all","pageIndex":0,"pageSize":20}
```

- 默认**不带** `sortBy` / `sortDir` / `unpaged` / `project`。
- 切到「全部」后变成 `{"search":"","label":"","state":"all","pageIndex":0,"unpaged":true}`
  （`pageSize` 字段整个不出现，不是 `pageSize: 0`）。
- ⚠️ **切换到「全部」会发出 2 次完全相同的 `unpaged` 请求**（纯净测量：1 次初始
  `pageSize: 20` + 2 次 `unpaged`）。带滚动的探针里还观察到第 3 次。
  A4 / A8 的「验证异步请求次数」必须处理它。

---

## 5. 桌面表现（1280，实测）

### 5.1 工具条（`ListToolbar`）

根节点 `div.flex.w-full.flex-wrap.items-center.justify-end.gap-x-4.gap-y-2`，六个子节点：

| 顺序 | 元素 | 说明 |
|---|---|---|
| 1 | `span.min-w-[4rem]` | 已选计数槽位（恒定占位，0 项时留空不删） |
| 2 | `div.app-list-toolbar__filters` | 筛选组（关键字 + Docker 标签） |
| 3 | `span.hidden.h-4.w-px.md:block` | 竖线 |
| 4 | `div.flex.flex-wrap.gap-1` | 批量组：启动 / 停止 / 重启 / 删除 / 更多操作 |
| 5 | `span.hidden.h-4.w-px.md:block` | 竖线 |
| 6 | `div.flex.items-center.gap-1` | 页面级：刷新 / 自动刷新设置 / 显示列（均为纯图标，`aria-label` 区分） |

批量按钮**未选中时 `disabled` 但仍渲染**（与 AGENTS.md 的桌面铁律一致）。
手机侧要取消常驻批量入口（改为从页面菜单进入），这条铁律在手机呈现下不适用。

### 5.2 桌面选区

点第一行复选框后：工具条出现「已选 1 项」，`checkedRows = 1`，批量按钮仍然渲染（4 个）。
再点一次取消，`checkedRows = 0`。选区机制由 EP 的 `type="selection"` + `reserve-selection`
维护（窗口化时改走自绘复选框 + `props.selectedRows`）。

### 5.3 分组

视图切换是两个 `<button>`，选中态用 **`aria-checked`**（不是 `aria-pressed`）。

切到「分组」后（默认 53 条 / 每页 20）：表格 23 行、**3 个组行**、`windowed: false`。

⚠️ **分组是按当前页算的**：`grouping = groupContainers(containers, viewMode, counts.byProject)`，
`containers` 是当前页结果。组摘要的 `total` / `running` 优先取服务端 `counts.byProject`
（跨页真实数），但**组行与子行只来自当前页**。A4 / A5 要把分组搬进路由页时必须注意这条。

### 5.4 列设置

触发器 `aria-label="显示列"`。popover 内 7 个可勾选列：**镜像 / 状态 / 端口 / 创建时间 /
CPU / 内存 / 网络**；「名称」列始终显示（它是进入详情的入口）；指标列默认关闭
（每开一列，每个可见容器多占一条到守护进程的连接）。

### 5.5 长列表（`bulk` + 「全部」+ 列表视图）

| 位置 | `windowed` | 渲染行数 | 表格节点 | 全页节点 | `scrollTop` |
|---|---|---|---|---|---|
| 顶部 | true | 14 | 920 | 1488 | 0 |
| 中段 | true | 17 | 1090 | 1658 | 40000 |
| 底部 | true | 11 | 732 | 1300 | 79449 |
| 回顶部 | true | 14 | 920 | 1488 | 0 |

- `scrollHeight = 80000` = 1000 行 × **固定行高 80px**（`ContainerListTable` 的 `ROW_HEIGHT`）。
- 滚动容器是 `.el-table__body-wrapper .el-scrollbar__wrap`，**不是** `.el-table__body-wrapper` 本身。
- 分页条在「全部」下消失，改为显示「共 1000 条」。
- 窗口按 `WINDOW_STEP = 4` 行取整移动，`OVERSCAN = 3`，`BODY_HEIGHT = 560`。
- 对照：同一场景在**分组**模式下 `windowed` 恒为 false，DOM 渲染 1004 行 /
  **58,903 个表格节点**（全页 59,466）。A5 的卡片呈现必须避免这种退化。

---

## 6. 0.19.0 四项前置的可用性结论

| 前置 | 结论 | 证据 |
|---|---|---|
| 列表查询进 URL | **部分存在**，只覆盖容器页 3 个参数 | `ContainersView.vue` 读 `route.query.status` / `.tag` / `.q`，`applyFilters()` 用 `router.push` 写回，并有 `watch` 触发重载。**未进 URL**：页码、每页条数、排序、视图模式、分组展开、选区。其他列表页（镜像 / 卷 / 网络 / Compose）**完全没有** `route.query` 读写 |
| 主机离线快照 | **不存在** | `HostOverview` 只有 `status?` / `counts?`；`agentLastSeenAt` 是 agent 连接字段不是资源快照；`stores/host.ts` 明确「刻意不做持久化…持久化快照必然陈旧」；`utils/host-status.ts` 无观测时间戳。**没有任何「最后已知容器列表 + 观测时间」结构** |
| 列表状态文案 | **部分存在，且带一个实际缺陷** | 空态 / 筛选无结果已区分（三套 icon / title / description）。但 `EmptyState.vue` **没有 `title` prop**，而 `ContainersView.vue` 等处传了 `:title` ⇒ 落成 HTML `title` 属性（原生 tooltip），**标题文案不会作为标题渲染**。**权限不足无统一文案**（locales 里没有 `noPermission` 类键）。请求失败各页各自实现 |
| 桌面长列表性能阈值 | **不存在** | `tests/virtual-rows.spec.ts` 只测纯数学（无计时、无帧率、无阈值）；`tests/containers-view.spec.ts` 只做结构性断言（class 存在、渲染行数 < 总条数）。仓库无性能脚本 |

**结论**：四项里只有「列表查询进 URL」有可复用的一半，其余三项都要在 0.20.0 内自行补齐或降级。
按设计稿，依赖这些前置的验收在 A8 记为**待验证**。

---

## 7. 基线期的既存问题（与本轮改动无关）

| 项 | 状态 |
|---|---|
| `pnpm lint` | ✅ 通过（`eslint . --max-warnings 0`） |
| `pnpm test` | 1321 用例全绿；**1 个套件失败**：`tests/image-update.spec.ts` 报 `Failed to resolve import "@vue/server-renderer"`——`package.json` 未声明该依赖，`node_modules/@vue/` 下也没有。**在 HEAD（`f4750c1`）上同样失败**，属既存缺陷 |
| `npx vue-tsc -p tsconfig.app.json --noEmit` | 35 条错误。**本轮改动前后逐条对比：条数不变、无新增**（仅行号位移）。`pnpm typecheck` 是空跑，必须带 `-p tsconfig.app.json` |
| `pnpm build` | ✅ 通过（`built in 6.92s`） |
| 主机概览「运行 33」vs 列表「运行中 37」 | 口径不同：概览只算 `state.status === 'running'`，列表分面把 `paused` / `restarting` 也算进「运行中」。**既存不一致**，A6 / A7 统一反馈态时需要拍板 |
| 默认场景容器数 | 53 条（3 条语义夹具 + 50 条长尾种子）。既有注释/估算里的「54」不准，以实测为准 |

---

## 8. 未做 / 留到后续

- **基线只覆盖 4 个页面 × 2 个视口**（设计稿 A1 的要求）。镜像 / 卷 / 网络 / Compose /
  主机列表的基线留到 A6 推广时采集。
- **320 / 639 / 1023 / 1024 CSS px 的边界**未在 A1 采集（A2 的验收项）。
- **粗指针横屏（844 × 390）**未出基线图。
- **真实后端**未参与基线：mock 与真实守护进程在端口、排序、分页夹紧上的差异
  仍需在 C 批真机验收时复核。
- **长列表的帧率 / 滚动性能阈值**没有度量手段（无 puppeteer / playwright，
  仓库也没有性能脚本）。A8 需要先决定用什么口径。
