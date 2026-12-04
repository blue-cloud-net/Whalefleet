# 0.20.0 移动端原型 · 出图规范（v2）

本文件是**并行出图的唯一共同依据**。设计依据是
[docs/v0.20.0-mobile-design.md](../../v0.20.0-mobile-design.md) 的「一、导航与资源浏览」（A2–A7），
以及同批更新的 `docs/ui-guidelines.md`、`docs/roadmap.md`。
第一组 `01-shell.html` 是**参考实现**：结构、类名、说明写法都照它来。

> **v2 相对 v1 的方案改版**（2026-12-04）：顶栏三件套、导航抽屉、主机 pill（作为页头元素）、
> 常驻批量按钮**全部取消**；一级导航改为**底栏四个带文字入口**；列表页头只剩**一个筛选入口 + 一个页面级 `⋯`**；
> 卡片右侧**只有一个行级 `⋯`**；批量选择**从页面菜单进入**；容器详情改为**共用页头 + 四标签**。
> 旧 v1 的截图与 HTML 全部作废，本轮按 v2 重出。

## 1. 页面骨架（每组一个 HTML，结构必须一致）

```html
<body>
  <div class="stage">
    <header class="stage-head">
      <h1>NN · 组标题</h1>
      <p>对应设计稿任务编号 + 这一组要满足的约束（2–3 句）</p>
    </header>
    <section class="shots">
      <figure class="shot">
        <figcaption class="shot-cap">
          <b>序号 · 界面标题</b>
          <span>一句设计意图。<em>待确认：……</em></span>
        </figcaption>
        <div class="phone"><!-- 亮色；暗色校验用 class="phone dark" -->
          <div class="statusbar"><span>9:41</span><span class="sb-notch"></span><span class="sb-right">5G · 86%</span></div>
          <div class="screen">
            <header class="pagehead">…</header>
            <!-- 需要时：<nav class="tabs">…</nav>（动态三标签 / 详情四标签） -->
            <div class="page">…</div>
            <!-- 需要时：<div class="bottombar">…</div>（选择模式） -->
            <!-- 需要时：<div class="scrim"></div> + <div class="sheet">…</div> / <div class="menu-anchor …"><div class="menu">…</div></div> -->
            <!-- 底栏：一级页 / 资源列表 / 动态各标签 必须有；详情 / 全屏面板 / 管理子页 必须没有 -->
            <div class="tabbar-wrap"><nav class="tabbar">…</nav></div>
          </div>
          <div class="homebar"></div>
        </div>
      </figure>
    </section>
  </div>
</body>
```

`head` 里固定三行 CSS：`assets/tokens.css` → `assets/proto.css` → `assets/icons.css`（顺序不能变）。

底栏四入口的固定写法（选中项加 `.active`；动态有未读时加 `.has-unread`）：

```html
<div class="tabbar-wrap">
  <nav class="tabbar">
    <button class="tabbar-item"><span class="ico i-carbon-dashboard"></span>概览</button>
    <button class="tabbar-item active"><span class="ico i-carbon-cube"></span>资源</button>
    <button class="tabbar-item has-unread"><span class="ico i-carbon-notification"></span>动态</button>
    <button class="tabbar-item"><span class="ico i-carbon-settings"></span>管理</button>
  </nav>
</div>
```

## 2. 硬约束（每张图都要满足）

| 项 | 规则 |
|------|------|
| 视口 | 390 × 844 CSS px；状态栏 44px、底部安全区 24px 由 `.statusbar` / `.homebar` 画出。横屏示例用 `.shot.wide` + `.phone.land`（844 × 390，不画状态栏与 Home 条，安全区在左右） |
| 底栏 | 四个**带文字**入口：概览 · 资源 · 动态 · 管理。**不写**顶栏、导航抽屉、铃铛 |
| 底栏显示规则 | 四个入口页、资源列表、动态各标签 → **有**；资源详情（容器详情四标签、卷 / 网络 / Compose 详情全屏）、管理子页、全屏表单 → **无**（页头保留返回与当前任务） |
| 未读标记 | 底栏未读标记**只对应通知**，只加在「动态」上 |
| 页头 | `.pagehead`：`.ph-back`（‹ + 上级名）+ `.ph-main`（`.ph-title` + 可选 `.ph-sub`）+ **一个** `.ph-more`（⋯）。一级入口页用 `.pagehead.plain`（只有标题，无返回无 ⋯） |
| 页头标题写法 | **资源列表页**：.ph-title = 「资源名 · 主机名」，例如「容器 · prod-nas-01」，**不写** .ph-sub。**容器详情页**：.ph-title = 容器名，.ph-sub = 「主机名 · 状态」，例如「prod-nas-01 · 运行中」。**一律用真实主机名**（prod-nas-01 / 	est-docker-01 / prod-nas-02），不要写「主机 A」这种代号 —— §5 的「主机 A / B / C」只是本文件里的指代 |
| 列表页头 | 只有一个「筛选」`.entry-btn` + **一行** `.summary`（已启用条件 + 服务端命中数）。新建 / 刷新 / 列表↔分组切换 / 批量选择**全部在页面 `⋯` 菜单里** |
| 卡片 | `.rcard` = `.rcard-body`（主体，**进详情**）+ 右侧**一个** `.rowmore`（⋯，带文字行菜单）。**没有**常驻行内动作按钮，没有「卡片背景可点」 |
| 批量选择 | 从页面菜单进入；进入后才出现 `.check`、已选数与批量动作；该模式下点主体或选框都切换选中，**并隐藏行级 `⋯`**（该模式只有两种点击目标）；页头菜单提供「退出选择」，退出后恢复卡片导航与行菜单 |
| 触控目标 | ≥ 44 × 44 CSS px。`.chip` / `.btn.sm` 视觉小、触控区由伪元素外扩 |
| 列表查询 | 搜索、状态、标签、排序全部在筛选面板里，**应用**才更新共用查询，**取消**保留原条件 |
| 分页 | 「‹ 第 N 页 ›」（`.pager` + `.pager-btn`），不写每页条数与总页数 |
| 卡片数量 | 每张图只画**首屏可见的 3–4 张卡片**，其余靠滚动；摘要里的命中数是**服务端总数**，不是画出的卡片数（例：命中 24 项只画 4 张）。分页器按真实页长绘制 |
| 图标 | `<span class="ico i-carbon-xxx"></span>`，**只能用 `assets/icons.css` 里已有的图标**（154 个，以该文件为准） |
| 暗色校验 | 每组**最后一张**是第一张的同构暗色版：整段 markup 复制，只把 `class="phone"` 改成 `class="phone dark"` |
| 文案 | 中文；数字与名称用真实感数据（见 §5），不要 Lorem ipsum |
| 无脚本 | 原型是静态的：**不写 `<script>`**，不引外部资源（CDN / 字体 / 图片） |

## 3. 列表页统一结构（自上而下，顺序固定）

```
pagehead          ‹ 资源 | 容器 · 主机 A | ⋯        （.pagehead，非 .plain）
listhead          [筛选 .entry-btn] + .summary 一行摘要
card-list         资源卡片（.card > .rcard）
pager             ‹ 第 N 页 ›
tabbar-wrap       概览 · 资源 · 动态 · 管理（资源页选中「资源」）
```

容器列表在**选择模式**下额外有：卡片左侧 `.check`、`.bottombar`（已选数 + 批量动作），
且页头 `⋯` 菜单里是「退出选择」。

## 4. 类名词汇表（`assets/proto.css` 已提供，**不要新增 class**）

- **壳层**：`.phone`（`.land`）`.statusbar`（`.sb-right` `.sb-notch`）`.screen` `.homebar` `.page`（`.flush` `.tight`）
- **页头**：`.pagehead`（`.plain`）`.ph-back` `.ph-main` `.ph-title` `.ph-sub` `.ph-more`
- **底栏**：`.tabbar-wrap` `.tabbar` `.tabbar-item`（`.active` `.has-unread`）
- **列表头**：`.listhead` `.summary` `.entry-btn`（`.on`，内含 `.count`）`.link-btn`
- **卡片**：`.card` `.card-pad` `.card-list` `.rcard`（`.sel`）`.rcard-body` `.rcard-top` `.rcard-name`
  `.rcard-meta`（`.row` `.k` `.v`）`.rowmore` `.badge`（`.ok/.down/.warn/.idle`）`.check`（`.on` `.half`，内含 `<i>`）`.spacer`
- **主机**：`.hostcard`（`.hostcard-body` `.hostcard-name` `.hostcard-meta` `.go`）`.host-pill`（`.hp-name` `.hp-meta` `.hp-caret`）`.dot`（`.ok/.down/.warn/.idle`）
- **入口列表**：`.entrylist` `.entry-row`（`.er-name` `.er-tail` `.er-caret`）
- **动态**：`.notif-row`（`.read`，内含 `.n-dot` `.n-body` `.n-title` `.n-meta`）`.recent-row`（`.r-body` `.r-name` `.r-host` `.r-caret`）
- **标签**：`.tabs`（`.fill`）`.tab`（`.active`）
- **分组**：`.group-head`（`.g-name` `.g-count` `.caret`）`.group-members`
- **按钮**：`.btn`（`.primary` `.danger` `.disabled` `.block` `.sm`）`.icon-btn`（`.danger` `.disabled` `.grow`）
- **分页**：`.pager` `.pager-btn`（`.disabled`）
- **底部条 / 全屏面板**：`.bottombar` `.bottombar-row` `.sel-count` `.fullpanel` `.fp-body` `.fp-foot`
- **浮层**：`.scrim` `.sheet`（`.sheet-grip` `.sheet-head` `.sheet-title` `.sheet-body` `.sheet-foot`）
  `.menu-anchor`（`.top-right` `.card-right`）`.menu`（`.menu-item` `.danger` `.disabled` `.menu-sep`）
- **表单**：`.field` `.field-label` `.field-note` `.option-row` `.search`（`.filled`）`.select-row` `.chips` `.chip`（`.active`，内含 `.n`）
- **反馈**：`.banner`（`.warn/.down/.idle`，内含 `.banner-body`）`.empty`（`.error` `.warning`，内含 `.ring`）`.skeleton`
- **详情**：`.facts`（`> div > dt + dd`）`.section-title`
- **日志 / 终端 / 文件**：`.logbar`（`.lb-spacer`）`.logbox`（`.ln` `.ts` `.hit`）`.log-foot`
  `.term` `.term-status` `.term-screen`（`.prompt` `.cursor`）`.term-keys` `.key`
  `.pathbar`（`.pb-up` `.pb-path`）`.file-row`（`.f-name` `.f-size` `.f-caret`）
- **杂项**：`.note` `.mono` `.muted` `.faint` `.nowrap` `.ico`

一次性的小排版用 `style="…"` 内联，**不要**改 `proto.css`。
缺图标时**只把图标名记在交付说明里**，不要改 `gen-icons.mjs`（共享文件）。

## 5. 统一测试数据

**主机**（普通用户可见 A、B；管理员可见 A、B、C）

| 代号 | 名称 | 连接方式 | 分组 | 状态 |
|------|------|----------|------|------|
| 主机 A | `prod-nas-01` | 本地 Docker socket | 生产 | 在线 |
| 主机 B | `test-docker-01` | Agent 接入 | 测试 | **离线**，最后观测 14:32 |
| 主机 C | `prod-nas-02` | TCP `10.0.0.21:2376` | 生产 | 在线（仅管理员可见） |

**主机 A 的资源规模**（各组数字必须对得上）

- 容器 **24** 个：运行中 18 / 已停止 5 / 失败 1；默认页长 20 → 共 2 页
- 镜像 **4** 个；卷 **9** 个（其中 **2 个用量未知**，写「—」，不写 0）；网络 **3** 个
- Compose 项目 **3** 个：`blog`（3/4 运行）、`web-stack`（4/4 运行）、`monitoring`（0/2 运行）
- 主机 B 离线，只有快照：容器 6 个，观测时间 14:32

**容器**（主机 A）

`web-api`（运行中 · `ghcr.io/acme/web-api:1.8.2` · `8080→8080/tcp`）、
`web-worker`（运行中 · 无映射端口）、`postgres`（运行中 · `5432→5432/tcp` · 镜像可更新）、
`redis`（已停止 · 退出码 0）、`nginx-proxy`（运行中 · `80→80/tcp`、`443→443/tcp`）、
`blog-db`（运行中）、`backup-runner`（失败 · 退出码 137）

**镜像**：`ghcr.io/acme/web-api:1.8.2`（128 MB · 可更新）、`postgres:16`（431 MB · 可更新）、
`redis:7-alpine`（41 MB）、`nginx:1.27-alpine`（52 MB）

**卷**：`pgdata`（local · 2.1 GB · 被 postgres 引用）、`redis-data`（local · 12 MB）、
`backup-target`（local · 用量未知 → 「—」）

**网络**：`bridge`（bridge · local · 内置）、`host`（host · local · 内置）、`app-net`（bridge · local）

**筛选命中数**（用到时照抄，不要各组各算）
「运行中」命中 18 项；「运行中 + 标签 prod + 搜索 api」命中 3 项；无筛选命中 24 项。

## 6. 各组界面清单

### 01 · 手机壳层与底栏（A2）—— **参考实现，主会话自写**
1. 概览（主机卡片 + 底栏选中「概览」，动态带未读标记）
2. 资源入口（当前主机行 + 容器 / Compose / 镜像 / 卷 / 网络 五个入口）
3. 资源入口 · 无有效当前主机 → 主机选择（授权列表，`.sheet` 或整页选择）
4. 动态 · 通知（默认标签）
5. 动态 · 审计（有 `audit.read` 的账号）
6. 动态 · 日志（最近容器日志，按最近访问排序，主机名 + 容器 ID 去重）
7. 动态 · 日志空态（「去资源选择容器」）
8. 管理入口（设置始终可达 + 主机 / 用户 / 团队 / 角色 / 仓库 / 告警规则）
9. 横屏示例（`.shot.wide` + `.phone.land`，844 × 390，底栏仍在）
10. 暗色校验（= 第 1 张同构）

### 02 · 容器列表与筛选（A4 / A5）
1. **常态**：`.pagehead` + `.listhead`（筛选 + 摘要「全部 · 命中 24 项」）+ 4 张卡片（含运行中 / 已停止 / 失败各一）+ `.pager` + 底栏。
2. **筛选面板**：`.sheet`。字段 = 搜索、状态（`.chips`）、标签、排序；底部「取消」「应用」；
   一句 `.field-note` 说明「应用后才更新列表，取消保留原条件」。
3. **已应用筛选**：摘要单行「运行中 · 标签 prod · 搜索 api · 命中 6 项」（超出省略，完整条件在面板里），
   筛选入口 `.entry-btn.on` 带 `.count` 角标。
4. **页面 `⋯` 菜单**：`.menu-anchor.top-right` + `.menu`（新建容器 / 刷新 / 切换为分组 / 批量选择）。
5. **卡片 `⋯` 菜单**：`.menu-anchor.card-right` + `.menu`，按容器状态给动作（运行中：停止 / 重启 / 编辑 / 删除；
   已停止：启动 / 编辑 / 删除），删除用 `.menu-item.danger`。
6. **批量选择模式**：卡片出现 `.check`，`.bottombar` 显示「已选 N 项」+ 批量动作（启动 / 停止 / 删除，
   未选中项 `.btn.disabled`）；页头菜单里是「退出选择」。
7. **Compose 分组**：`.group-head`（项目名 + `3/4 运行` + 折叠箭头）+ `.group-members`；未归组容器保留独立行。
8. **「全部」模式**：1000 行结果；卡片用**固定行高**窗口排布，`.note` 标注「行高常量含卡片间距，
   窗口只渲染可见行 + 缓冲行」；底部标注窗口报告的可见容器数。
9. 暗色校验（= 第 1 张同构）。

### 03 · 容器详情四标签（A3）
1. **概览标签**：`.pagehead`（‹ 容器 + 名称 + ⋯，`.ph-sub` = 「主机 A · 运行中」）+ `.tabs`（概览 / 日志 / 终端 / 文件）+
   状态 / 镜像 / 端口 / 主要配置（`.facts`）。**底栏隐藏**。
2. **日志标签**：`.logbar`（暂停 / 恢复、关键字、跟随、折行、下载）+ `.logbox`（局部滚动）+ `.log-foot`（回到底部）。
3. **终端标签**：`.term-status`（主机 / 容器 / 连接状态）+ `.term-screen` + `.term-keys`（Esc、Tab、方向键、Ctrl+C、Ctrl+D）。
4. **文件标签**：`.pathbar`（上级目录入口 + 路径区局部横向滚动）+ `.file-row` 列表。
5. **页头 `⋯` 菜单**：`.menu`（启动 / 停止、重启、编辑、删除等，带文字）。
6. **返回 · 站内来源**：从列表进详情再返回——列表查询、页码与锚点保持，`.banner.idle` 说明「已回到第 2 页，筛选与排序保持」。
7. **返回 · 深链 / 从动态进入**：无来源记录 → 回到当前主机的容器列表，`.banner.idle` 说明「无来源记录，回到容器列表」。
8. **切换主机落点**：详情切主机 → 新主机的容器列表，`.banner.idle` 说明「已切换到 prod-nas-02」，旧容器 ID 不出现。
9. 暗色校验（= 第 1 张同构）。

### 04 · 主机与总览（A6-1）
1. **概览（普通用户）**：主机卡片（名称、连接状态、连接方式、所属分组、观测时间）+ 分组（生产 / 测试）；底栏选中「概览」。
2. **概览（管理员）**：同上 + 主机 C + 「主机管理」入口。
3. **主机管理页**：卡片 + 管理入口（编辑 / 状态 / 标签）；批量标签在页面 `⋯` 菜单里。
4. **离线两态**：有快照——最后已知状态 + 实际观测时间 + 「刷新」；无快照——显示「状态未知」，不写 0、不留空白。
5. 暗色校验（= 第 1 张同构）。

### 05 · 镜像（A6-2）
1. **镜像列表**：卡片摘要 = 仓库与标签、大小、可更新提示；主体进现有 inspect 路由；`.listhead` + `.pager` + 底栏。
2. **页面 `⋯` 菜单 + 卡片 `⋯` 菜单**（拉取 / 添加标签 / 删除 / 清理）。
3. **批量选择模式**：选中若干 + `.bottombar`；并展示批量部分成功的结果（成功数 / 失败数 + 逐项原因）。
4. 暗色校验（= 第 1 张同构）。

### 06 · 卷（A6-3）
1. **卷列表**：卡片摘要 = 名称、驱动、已知使用量（未知写「—」，保持「不知道」语义）+ `.listhead` + `.pager` + 底栏。
2. **卷详情（全屏）**：`.fullpanel` 复用抽屉内容——驱动、挂载点、标签、被哪些容器引用；**底栏隐藏**。
3. **卷文件浏览**：`.pathbar`（长路径只在路径区横向滚动）+ 目录列表 + 上传 / 下载；返回回卷列表。
4. 暗色校验（= 第 1 张同构）。

### 07 · 网络（A6-4）
1. **网络列表**：卡片摘要 = 名称、驱动、范围；**没有批量入口**（设计稿明确不为网络新增批量）。
2. **网络详情（全屏）**：内置网络保护提示 + 已连接容器 + 连接 / 断开操作；**底栏隐藏**。
3. 暗色校验（= 第 1 张同构）。

### 08 · Compose（A6-5）
1. **项目列表**：卡片摘要 = 项目名、汇总状态、已运行 / 总服务数；搜索与分页沿用本页契约。
2. **项目详情**：`.pagehead` + 项目名 + 汇总 + 项目级操作（在页头 `⋯` 菜单里）+ 服务容器卡片（复用容器卡片）；**底栏隐藏**。
3. **服务卡片的 `⋯` 菜单**（带文字，按状态给动作）。
4. 暗色校验（= 第 1 张同构）。

### 09 · 统一浏览反馈（A7）
1. **加载中**：骨架屏，骨架形状与真实卡片布局一致（`.skeleton`），**不出文案**。
2. **空清单**：`.empty` + 该资源已有的下一步操作（如「创建容器」）。
3. **筛选无结果**：`.empty` + 「清除筛选」。
4. **权限不足**：沿用现有权限说明 + 返回入口。
5. **请求失败**：`.empty.error` + 「重试」。
6. **主机离线（有快照）**：`.banner.warn` 显示最后已知状态与**实际观测时间** + 「刷新」。
7. **主机离线（无快照）**：显示「状态未知」，不写 0、不留空白。

## 7. 自检（出图后必须自己看一遍）

```powershell
& 'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe' `
  --headless=new --disable-gpu --hide-scrollbars --force-device-scale-factor=2 `
  --window-size=1290,3600 `
  --user-data-dir="$env:TEMP\edge-wip-<页面名>-<随机串>" `
  --virtual-time-budget=3000 `
  --screenshot='<绝对路径>\shots\_wip\<页面名>.png' `
  'file:///Z:/projects/Whalefleet/.worktrees/feat-v0.20.0/docs/design/v0.20.0/<页面名>.html'
```

（`--screenshot` 必须**绝对路径**；每张图要**独立** `--user-data-dir`。）

然后用 `read` 打开这张 PNG 检查：**图标有没有缺**（缺图标会显示成空白方块）、**文字有没有被裁**、
**有没有横向溢出**、**底栏该有没有**、**暗色那张是否真的暗**。发现问题就改 HTML 再截一次。

## 8. 边界

- 只写自己负责的 HTML 文件；**不要**改 `proto.css` / `tokens.css` / `icons.css` / `gen-icons.mjs` /
  `shots.ps1` / `index.html` / `README.md` / `SPEC.md` / `01-shell.html`（并发改同一文件必然互相覆盖）。
- 不要删除任何文件；`_wip/` 里的临时截图由主会话统一清理。
- 不引外部资源（CDN、字体、图片）；不写 `<script>`（原型是静态的）。
