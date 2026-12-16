# 0.20.0 移动端 Web 适配 · 真机验收记录（2026-12-14）

> 本文件记录 **v0.20.0 工作树（`feat/v0.20.0` @ `3bd2c92`，已 rebase `dev`）** 的移动端验收实测结果。
> 与此前几轮（mock + headless Edge）不同，本轮**全程打真实后端**：
> 工作树 `make docker-up-metrics` 起的 direct 部署（`http://192.168.199.169:30123`），
> 数据是 MyPC 上真实的 13 个容器 / 15 个网络 / 16 个编排 / 真实宿主机性能采样。

---

## 1. 部署与口径

| 项 | 值 |
|---|---|
| 分支 | `feat/v0.20.0` @ `3bd2c92`（`git merge-base --is-ancestor dev feat/v0.20.0` 通过 ⇒ rebase 到位） |
| 工作树 | `.worktrees/feat-v0.20.0`（Linux 侧登记） |
| 部署 | `make docker-up-metrics`（direct 模式 + 宿主机性能采集），容器 `whalefleet-direct-1` |
| 入口 | `http://192.168.199.169:30123` |
| 主机 | `local`（本地 Docker socket），真实数据 |
| 账号 | `admin`（28 项权限，走真实 `POST /api/v1/auth/login` 注入会话） |
| 视口 | 390 × 844 与 320 × 844 两档；`Emulation.setTouchEmulationEnabled` 开 ⇒ `(pointer: coarse)` 命中 |
| 触控目标尺子 | 仓库唯一出处 `scripts/mobile-touch-rules.mjs`（`MIN_TOUCH_PX = 44`），探针 `scripts/mobile-touch-probe.mjs` |

### 1.1 三条检查通路

| 通路 | 手段 | 用途 |
|---|---|---|
| **A · 批量截图 + 度量** | MyPC 上 headless Edge + CDP（`Emulation.setDeviceMetricsOverride`），390×844 31 个页面、320×844 30 个页面 | 留档 PNG、横向溢出、44px 触控目标、内容裁切、控制台报错 |
| **B · 交互核对** | **mcode-browser 扩展**驱动用户自己的 Edge | 逐个点按钮与功能、菜单展开、危险确认、筛选、批量模式 |
| **C · 按钮与功能扫测** | CDP **真鼠标事件**（`Input.dispatchMouseEvent`）+ 真键盘 Escape，12 个页面 | 页头 `⋯` 菜单 → 点菜单里的创建动作 → 验证对话框真的弹出 |

> ⚠️ **B 通路为什么需要一层代理**：应用的 `SecurityHeadersMiddleware` 硬设
> `X-Frame-Options: DENY`（防点击劫持，**这是正确的安全策略，不改**），
> 于是「用 iframe 套 390px 视口」会被浏览器直接拦掉（`ERR_BLOCKED_BY_RESPONSE`）。
> ⇒ 改用**同源反向代理** `http://192.168.199.169:30124`：**只剥掉
> `X-Frame-Options` 这一个头**，其余原样转发（含 WebSocket 升级）。
> 代理与被代理同源 ⇒ 扩展可读 iframe 内容；iframe 宽 390px ⇒
> **CSS 媒体查询按 iframe 自身盒子求值** ⇒ 应用真的走手机布局。
> 实测 `innerWidth = 390`、`matchMedia('(max-width: 639px)') = true`、
> `.mobile-shell` 存在 ⇒ **与 A / C 两条通路同一口径**。
>
> ⚠️ **代理只在验收期间存在**：它会剥掉一个安全响应头，因此**验收结束即停**
> （停法见 §8），生产部署本身从未经过它。

---

## 2. 结论

**移动端适配整体已成型，可用。** 390×844 31 个页面、320×844 30 个页面实测：

| 指标 | 390 × 844 | 320 × 844 |
|---|---|---|
| 走手机布局（`.mobile-shell`） | 31 / 31 | 31 / 31 |
| 页面级横向溢出（`scrollWidth − clientWidth`） | **全部 0** | **全部 0** |
| 内容被裁切（`overflow-x: hidden` 且非省略号） | **0** | **0** |
| 控制台报错 / 未捕获异常 | **0** | **0** |
| 触控目标 < 44px（**静态页面**，可见） | **7**（3 个页面） | **7**（同样 3 个页面） |
| 触控目标 < 44px（**对话框打开时**，额外） | **+10**（告警「新增规则」） | 同 |

⇒ 除下列触控目标外，**没有发现阻断性问题**。

> ⚠️ **两档数字要分开看**：静态页面扫测只覆盖「页面本身」。
> 本轮在**对话框打开状态下**另跑了一遍同一个探针，额外查出告警「新增规则」对话框里
> **10 处 32×42 的 `el-input-number` 增减键**（见 §3.3 位置 B）——
> 这 10处在页面扫测里是**看不见**的。⇒ **对话框必须单独量一遍**。

---

## 3. 发现的问题（3 处，均为触控目标）

三处的**定点证据图**已随本记录留档（见 §5）。

### 3.1 「跳转」按钮 48 × 24（容器文件浏览页）—— 最高优先

| 项 | 值 |
|---|---|
| 位置 | `src/Whalefleet.UI/src/views/ContainerFilesView.vue` |
| 实测 | **48 × 24**（`padding: 5px 11px`，`font-size: 12px`），位于路径输入框右侧 |
| 证据图 | `shots/mobile-2026-12-14/evidence-container-files-jump.png` |
| 同页其它控件 | 返回 44px、上传 44px、刷新 44px ⇒ **漏改**，不是设计取舍 |
| 附带 | 同页路径输入框的 `.el-input__wrapper` 只有 **24px** 高（`<input>` 22px），同样偏矮 |
| 影响 | 手机上「跳转」是个扁条，手指点不准 |

### 3.2 404 页「返回首页」按钮 107 × 32

| 项 | 值 |
|---|---|
| 位置 | `src/Whalefleet.UI/src/views/NotFoundView.vue` |
| 实测 | **107 × 32** |
| 证据图 | `shots/mobile-2026-12-14/evidence-not-found-button.png` |
| 影响 | 主按钮偏矮；对比同批空态页的「新增配置 / 新建团队」按钮已按 44px 处理 |

### 3.3 el-input-number 的增减键 32 × 42 —— **两处**，共 14 个目标

| 项 | 值 |
|---|---|
| 位置 A | `src/Whalefleet.UI/src/views/SettingsView.vue`（会话最长时长 / 空闲超时两个数字输入框） |
| 位置 B | `src/Whalefleet.UI/src/views/AlertRulesView.vue`（「新增规则」对话框里的 5 个阈值 / 次数 / 时长输入框） |
| 实测 | `.el-input-number__increase` / `__decrease` 各 **32 × 42**；A 处 4 个（页面内）、B 处 10 个（**对话框打开状态下**） |
| 证据图 | `shots/mobile-2026-12-14/evidence-settings-input-number.png`、`evidence-alerts-dialog-input-number.png` |
| 影响 | 上下微调是 32px 宽的窄条，紧贴输入框右缘；**对话框里那 10 个更难点**（表单已全屏，拇指要够到输入框右缘） |
| 判定 | 真缺陷，比 3.1 轻（42px 高只差 2px，宽度 32px 是 EP 默认） |

> ⚠️ 0.20.0 之前的 §3.9.4 触控目标审计修过 `/settings` 的**保存按钮 / 单选行 / 开关**，
> 但**没覆盖 `el-input-number` 的增减键** ⇒ 3.3 是那轮之后的**新漏项**。
>
> ⚠️ **位置 B 只有在「新增规则」对话框打开时量得到**：
> 静态页面扫测 `/alerts` 报 `small=0`（列表页没有数字输入框），
> 是本轮**在对话框打开状态下跑仓库探针**才暴露出来的。
> ⇒ 只扫页面会漏掉它，**对话框必须单独量一遍**。

### 3.4 两个对话框在手机上不是全屏（358px 而非 390px）—— 不算缺陷，但不一致

| 对话框 | `is-fullscreen` | `mobile-form-dialog` | 实测尺寸 |
|---|---|---|---|
| 新增规则（告警） | ✅ | ✅ | **390 × 844**（真全屏） |
| 创建网络 | ✅ | ❌ | 358 × 844 |
| 新建主机 | ❌ | ❌ | 358 × 641（居中对话框） |

- **根因**：`styles/main.css` 的 `.el-dialog.mobile-form-dialog { max-width: none; }` 才是「铺满」的真正来源；
  Element Plus 的 `.el-dialog` 默认 `max-width: calc(100% - 32px)` ⇒ 没加这个类的对话框最多 358px。
- **判定**：**不是缺陷**。两个对话框里**触控目标全部达标**（探针 `smallVisibleCount = 0`）、
  页脚按钮均 44px、正文无横向溢出、可用性没问题。
- **建议**：若要与全批统一为真全屏，给这两个对话框补 `mobile-form-dialog` 类（网络）/ `:fullscreen="mobile"` + 该类（主机）即可。
  属打磨项，**本轮不作为待修缺陷**。

---

## 4. 交互核对结果

### 4.1 扩展实点（B 通路）

| 交互 | 结果 |
|---|---|
| 底栏四入口（概览 / 资源 / 动态 / 管理） | ✅ 全部可点，路由正确；条目高 53px |
| 概览页主机卡 → 进主机 | ✅ 主机卡（`local`，在线 / 观测时间 / 机器性能 / Docker 版本 / 容器 12/13）可进 |
| 资源入口页切主机 | ✅ 顶部「local ⌄」可切，资源五类列表均可进 |
| 容器列表卡片 | ✅ 主体可点进详情；右侧 `⋯` 可展开 |
| 容器卡片 `⋯` 菜单 | ✅ **15 个动作项全部可见**（停止 / 重启 / 日志 / 终端 / 导出 / 暂停 / 继续 / 终止 / 重命名 / 热更新 / 复制 / 重建 / 编辑并重建 / 追加挂载 / 删除）⇒ el-dropdown 触发器是单根 el-button，**未踩陷阱 56** |
| 页头 `⋯`（容器列表操作） | ✅ 新建容器 / 刷新 / 分组 / 批量选择 / 镜像更新 |
| 危险确认（删除容器） | ✅ 全屏确认框；「确认删除」**默认禁用**，须输入容器名才放行；运行中容器另提示「需要强制删除（force）」 |
| 筛选面板 | ✅ 可展开，搜索框 44px；命中数由服务端返回（容器页「命中 13 项」= 真实 13 个容器） |
| 批量选择 | ✅ 从页头菜单进入，出现复选框 +「已选 0 项」+「退出选择」 |
| 容器详情四标签 | ✅ 概览 / 日志 / 终端 / 文件 均可切；日志页实时通道已连接；详情页**不显示底栏**（符合设计） |
| 日志视图 | ✅ 序号 / 时间 / 正文三列布局正常，`scrollWidth == clientWidth` |
| 宿主机性能 | ✅ 概览页与主机面板均出数：CPU 29.6%、内存 44.2%（27.2/61.5 GiB）、负载 7.42、磁盘 56.0% |
| 空态 / 权限 | ✅ 「暂无数据」+ 说明文案 + 引导按钮均正常 |
| 卷文件浏览报错 | ✅ 宿主机缺 `whalefleet/volfs-helper:0.14.0` 辅助镜像时，显示**可读的失败态 + 重试**，不是白屏 |

### 4.2 按钮与功能扫测（C 通路，真鼠标事件，12 个页面）

页头 `⋯` 菜单**全部能展开**，菜单项逐条读出：

| 页面 | 页头 `⋯` 菜单项 |
|---|---|
| 镜像 | 拉取镜像 · 构建镜像 · 导入 · 刷新 · 清理悬空镜像 · 清理所有未使用镜像 · 批量选择 |
| 卷 | 创建数据卷 · 刷新 · 清理未使用数据卷 · 批量选择 |
| 网络 | 创建网络 · 刷新 |
| 编排 | 部署编排项目 · 刷新 |
| 编排详情 | 停止编排项目 · 删除编排项目 · 刷新 |
| 用户 | 新建用户 · 刷新 |
| 团队 | 新建团队 · 刷新 |
| 角色 | 新建角色 · 刷新 |
| 仓库 | 新增配置 · 刷新 |
| 告警 | 新增规则 · 刷新 |
| 通知 | 刷新 · 全部标为已读 |
| 主机 | 新建主机 · 添加 Agent · 新建分组 · 管理标签 · 刷新 · 批量选择 |

**创建类动作点了之后，对话框确实弹出**（点开后记录标题 / 全屏与否 / 字段高 / 按钮高，
然后**取消关闭**，不提交、不改任何真实数据）：

| 页面 | 对话框 | 全屏 | 按钮高度 | 备注 |
|---|---|---|---|---|
| 镜像 | 拉取镜像 | ✅ 390×844 | 取消 44 / 拉取镜像 44 | |
| 卷 | 创建数据卷 | ✅ 390×844 | 取消 44 / 创建 44 | |
| 网络 | 创建网络 | 358×844 | 取消 44 / 创建 44 | 未加 `mobile-form-dialog` ⇒ 358px（见 §3.4，**不算缺陷**） |
| 编排 | 部署编排项目 | ✅ 390×844 | 取消 44 / 部署编排项目 44 | |
| 用户 | 新建用户 | ✅ 390×844 | 取消 44 / 创建 44 | |
| 团队 | 新建团队 | ✅ 390×844 | 取消 44 / 创建 44 | |
| 角色 | 新建角色 | ✅ 390×844 | 取消 44 / 创建 44 | |
| 仓库 | 新增仓库配置 | ✅ 390×844 | 测试连接 44 / 取消 44 / 保存 44 | 5 个字段 |
| 告警 | 新增规则 | ✅ 390×844 | 取消 44 / 保存 44 | **探针量出 10 处小目标（§3.3 位置 B）** |
| 主机 | 新建主机 | 358×641 | 取消 44 / 测试连通性 44 / 确认 44 | 未加 `mobile-form-dialog` ⇒ 358px（见 §3.4） |

- 所有对话框正文 `scrollWidth == clientWidth` ⇒ **无横向溢出**。
- 页脚按钮**全部 44px** ⇒ 对话框按钮的触控目标达标。
- ⚠️ 扫测最初记录的「字段 30px 高」是**输入框内层**的高度，不是命中区：
  仓库的尺子规定 `el-input__inner` 要**改量其可交互祖先** `.el-input__wrapper`。
  用同一把尺子（`scripts/mobile-touch-probe.mjs`）在**对话框打开状态下**重测：
  **10 个对话框里 9 个 `smallVisibleCount = 0`**（达标），
  只有告警「新增规则」是 10 ⇒ 见 §3.3 位置 B。

**卡片级 `⋯` 菜单**（逐页点开读菜单项）：

| 页面 | 卡片 `⋯` 菜单项 |
|---|---|
| 镜像 | 打标签 · 推送镜像 · 导出 · 删除 |
| 卷 | 查看详情 · 浏览文件 · 删除数据卷 |
| 网络 | 查看详情 · 删除网络 |
| 编排 | 停止编排项目 · 删除 |
| 告警 | 启用 · 编辑 · 删除 |
| 用户 | 角色分配 · 会话 · 停用账号 · 重置密码 · 删除 |
| 角色 | 设为默认 · 编辑 · 删除 |
| 容器（扩展实点） | 15 项：停止 / 重启 / 日志 / 终端 / 导出 / 暂停 / 继续 / 终止 / 重命名 / 热更新 / 复制 / 重建 / 编辑并重建 / 追加挂载 / 删除 |
| 团队 / 仓库 / 编排详情 | 无卡片（列表为空或本就是详情页） |

> ⚠️ **扫测脚本的选择器踩过坑**：卡片 `⋯` 的 aria-label 是「**名称 · 操作**」、
> 类名是 `resource-menu-button`，**不是**「更多操作」。
> 第一轮用 `button[aria-label*="更多操作"]` 查 ⇒ 12 个页面全报 `cardMenu=0`，
> 差点被当成「卡片菜单全都没有」。修正选择器后全部正常（见上表）。

---

## 5. 留档

| 目录 | 内容 |
|---|---|
| `shots/mobile-2026-12-14/` | 390 × 844 全部 31 个页面 PNG + `report.json` + 3 张定点证据图 + 9 张对话框图 |
| `shots/mobile-320-2026-12-14/` | 320 × 844 30 个页面 PNG + `report.json`（`/login` 被认证守卫重定向到 `/overview`，不重复留档） |

`report.json` 每页含：落地路径、`matchMedia` 实测值、横向溢出像素、可见小目标清单、
被裁切元素清单、控制台报错原文。

### 5.1 截图的已知拍摄条件（非缺陷，勿误判）

| 截图 | 现象 | 原因 |
|---|---|---|
| `volume-files.png` | 只有骨架屏 | 拍摄时机落在辅助容器创建期间（每次浏览要建/删一个辅助容器，比容器侧慢）；实测 4s 后转**失败态**（缺 `volfs-helper` 镜像），并带「重试」 |
| `container-logs.png` | 正文看起来偏右 | 是长行折行后的**续行**起始位置；实测三列布局正常 |
| `host-events.png` / `activity-logs.png` | 「命中 0 项 / 暂无数据」 | 真实数据就是 7 天内无记录 |
| `shots/mobile-2026-12-14/login.png` | **真正的登录页** | 首轮批量矩阵先注入会话，`/login` 被守卫重定向到 `/overview`；本轮已**清掉 localStorage 重拍**，现在留档的是登录页本身 |

---

## 6. 未验证 / 遗留

| 项 | 说明 |
|---|---|
| **真机** | iPhone Safari + Android Chrome **未测**（设计稿 C7）。本轮是「真视口 + 桌面内核」，不是真触摸设备 |
| **横屏 / 旋转** | 320 / 390 两档窄屏已过；**1023 / 1024 粗指针边界未在本轮复测**（0.20 之前的 39 张矩阵覆盖过） |
| **终端页交互** | 截图只证明终端壳渲染出来了；**WebSocket 双向会话未逐键验证** |
| **危险动作的落地** | 删除 / 清理的**确认框**已验；**真正执行删除**未验（会动真实容器） |
| **`volfs-helper` 缺失** | 卷文件浏览在本机因缺辅助镜像只能验到失败态；**成功路径未验** |
| **后端缺字段** | 用户列表无邮箱 / 最后登录；用户 / 团队 / 角色三页无服务端筛选（沿用 0.20 之前记录的边界，非本轮新发现） |
| **离线快照** | socket / tcp 主机仍无通用「最后连通时间」字段（需后端加） |

---

## 7. 建议的修复顺序

1. **3.1「跳转」按钮 48 × 24** —— 最高优先，唯一「按钮小到明显难点」的一处。
2. **3.4 → §3.3 定位 B 告警「新增规则」对话框的 10 个 32×42** —— 数量最多，且**只在对话框打开时可见**，
   页面扫测查不出来 ⇒ 复验时必须打开对话框再量。
3. **3.3 位置 A 全局设置页的 4 个 32×42** —— 与上一条同一种控件，可合并成同一条 CSS 规则。
4. **3.2 404 页主按钮 107 × 32** —— 一处样式，代价最小。

修完建议用同一条通路复验：`scripts/mobile-touch-probe.mjs` 的 `smallVisibleCount` 应归零
——**且要在对话框打开的状态下再跑一遍**（§3.3 位置 B 就是这么漏掉的）。

---

## 8. 验收期间的临时设施与副作用（如需复现）

| 项 | 说明 |
|---|---|
| 反向代理 | MyPC 上 `node /tmp/wf-proxy.mjs` 监听 `:30124`，**只剥 `X-Frame-Options`**；验收结束已停 |
| 容器内临时文件 | `/app/wwwroot/__wf-harness.html`（手机视口壳页）；验收结束已删 |
| headless Edge | MyPC 上 `--headless=new --remote-debugging-port=9333`；验收结束已停 |
| **部署副作用** | 本轮 `make docker-up-metrics` 把 `:30123` 上的 **0.19 容器替换成了 0.20 构建**（compose 项目名相同，容器 `whalefleet-direct-1` 被 recreate）。数据卷未动 |
| 驱动脚本 | `/tmp/wf-mobile-review.mjs`、`/tmp/wf-interaction-sweep{,2}.mjs`、`/tmp/wf-evidence-shots.mjs`、`/tmp/wf-login-shot.mjs`（**均在 `/tmp`，未入仓**） |

停 / 复现：

```bash
ssh MyPC 'pkill -f wf-proxy.mjs; pkill -f remote-debugging-port=9333; \
  docker exec whalefleet-direct-1 rm -f /app/wwwroot/__wf-harness.html'
```

---

## 9. 修复记录 —— §3.3 位置 B（告警「新增规则」对话框的 10 个 32×42）

> ⚠️ **本节先于本卡完成**（同一批修复里，`AlertRulesView.vue` 那一档），
> 本卡处理的是 §3.1「跳转」按钮、§3.2 404 页按钮、§3.3 **位置 A**（设置页 4 个），
> 记在 **§10**。

### 9.1 改法

| 项 | 值 |
|---|---|
| 文件 | `src/Whalefleet.UI/src/views/AlertRulesView.vue`（**组件 scoped 样式**，与同文件既有的 `.el-switch` 先例一致） |
| 规则 | `:deep(.el-dialog.mobile-form-dialog .el-input-number__increase)` / `__decrease` → `width: 44px; min-height: 44px; top: 0; bottom: 0;`；同时把 `.el-input-number .el-input__wrapper` 的 `padding-left/right` 由 42px 抬到 **46px** |
| 为什么宽高都要改 | EP 增减键是 `position:absolute; top:1px; bottom:1px; width:32px`（真源 `node_modules/element-plus/theme-chalk/src/input-number.scss`）⇒ 实测 42px 高是「控件高 44 − 上下各 1px」的副产物，**只改宽度会留下 42px 的高度缺口** |
| 为什么抬 wrapper padding | 键加宽 12px 后会压住数字（EP 默认 `padding: 0 42px`） |
| 桌面端为何不受影响 | 选择器带 `.mobile-form-dialog`，该类只在手机布局（`isMobile`）时加 ⇒ 桌面 1280 实测仍为 EP 默认 **32×30**、`padding 42px`，一行未动 |

### 9.2 复验结果（真实后端 `:30123`，尺子 = `scripts/mobile-touch-probe.mjs`，**在对话框打开状态下**）

| 视口 | `smallVisibleCount` | 增减键尺寸 | 正文横向溢出 | 文档横向溢出 |
|---|---|---|---|---|
| 390 × 844 | **0**（改动前 **10**） | 10 个全部 **44 × 44** | **0**（`scrollWidth == clientWidth == 358`） | **0**（390 == 390） |
| 320 × 844 | **0** | 10 个全部 **44 × 44** | **0**（288 == 288） | **0**（320 == 320） |
| 1280 × 800（桌面） | — | **32 × 30**（EP 默认，未变） | **0** | **0** |

- **A/B 对照（证明量法可信）**：同一页面用内联样式把键还原成 EP 默认（width 32 / top 1px / bottom 1px、wrapper padding 42px），
  探针立刻回到 **32 × 42、`smallVisibleCount = 10`** —— 与本记录 §3.3 的「改动前」数字完全一致。
- **隔离实验**：`styles/main.css` 里另有一条全局同款 media 规则（另一张卡所加，作用域覆盖全站 `el-input-number`）。
  在 CSSOM 里把那条规则 `deleteRule` 摘掉后重测，键**仍为 44 × 44、`smallVisibleCount = 0`**
  ⇒ 本次组件 scoped 那条规则**可独自成立**，不依赖那条全局规则。
- 桌面端探针仍会报若干小按钮（导航项、图标按钮等），**与本卡无关**（桌面无触控目标口径要求）；本卡只要求
  「桌面端 `el-input-number` 尺寸不变」，实测 32 × 30、padding 42px，**已满足**。

### 9.3 留档

| 文件 | 内容 |
|---|---|
| `shots/mobile-2026-12-14/evidence-alerts-input-number-final-verify.txt` | 复验脚本**原始 stdout**（登录 → 390 / 320 / 桌面 三档 + 隔离实验 + SUMMARY） |
| `shots/mobile-2026-12-14/evidence-alerts-dialog-input-number-final-390.png` | 真实后端部署下 390 视口、对话框打开态 |
| `shots/mobile-2026-12-14/evidence-alerts-dialog-input-number-final-320.png` | 同上，320 视口 |
| `shots/mobile-2026-12-14/evidence-alerts-dialog-input-number-desktop-1280.png` | 同上，桌面 1280 视口（键仍 32 × 30） |

### 9.4 状态

- **位置 B：已修**（本卡）。
- **位置 A（`SettingsView.vue` 全局设置页 4 个）、§3.1「跳转」按钮、§3.2 404 页按钮：不在本卡范围**，
  由另一张卡处理；`styles/main.css` 里的全局规则同时覆盖位置 A。
### 9.5 本次复验用的临时设施（仍在 MyPC 上，未入仓）

| 项 | 说明 |
|---|---|
| 驱动脚本 | `/tmp/wf-final-verify.mjs`（真实后端复验：登录 → 三档视口 → 隔离实验）；`/tmp/wf-ab-before.js`（A/B 对照用内联样式）；`/tmp/wf-open-rule-dialog.js`（打开对话框的 eval） |
| headless Edge | MyPC 上 `--headless=new --remote-debugging-port=9333`，CDP 驱动；**仍在运行**（复验需要，可复用） |
| vite dev server | MyPC 上 `:30133`（`VITE_DEV_PORT=30133`，代理指向 `http://127.0.0.1:30123`）；**仍在运行** |
| 真实后端 | 容器 `whalefleet-direct-1`（`:30123`，direct 模式），镜像 `whalefleet:local` 含本次改动（其 wwwroot CSS 命中 `[data-v-33bd4257] .el-dialog.mobile-form-dialog .el-input-number__increase{width:44px;...}`） |

---

## 10. 修复记录 —— §3.1「跳转」按钮、§3.2 404 页按钮、§3.3 位置 A（设置页 4 个）

### 10.1 改法

| 项 | 值 |
|---|---|
| 涉及文件 | `src/Whalefleet.UI/src/components/business/FileBrowser.vue`、`src/Whalefleet.UI/src/views/NotFoundView.vue`、`src/Whalefleet.UI/src/styles/main.css` |
| §3.1 跳转框 | `FileBrowser.vue` 的 `el-alert`（目录截断提示）块内：行容器加 `:class="{ 'is-mobile': mobile }"`，scoped 样式 `.file-jump.is-mobile :deep(.el-input__wrapper)` / `:deep(.el-button)` → `min-height: 44px` |
| §3.2 404 按钮 | `NotFoundView.vue` 主按钮加 `mobile:!min-h-11` |
| §3.3 位置 A | `styles/main.css` 的窄屏块内：`.el-input-number__increase/__decrease` → `width: 44px; min-height: 44px; top: 0; bottom: 0;`；`.el-input-number .el-input__wrapper` → `padding-left/right: 46px` |
| 为什么抬 wrapper 而不是 input | 仓库的尺子对 `el-input__inner` 要求改量其可交互祖先 `.el-input__wrapper`（§4.2 已记）⇒ 改 wrapper 才是命中区 |
| 为什么 `top/bottom` 也要动 | EP 增减键是 `position:absolute; top:1px; bottom:1px; height:auto` ⇒ 键高 = 控件本体高 − 2px。控件在手机上是 44px，键实测只有 42px ⇒ **只改宽度会留下 2px 高度缺口**（与 §9.1 位置 B 同一根因、同一写法） |
| 为什么 `.is-mobile` 而不是再写一份媒体查询 | 「是不是手机」已由 JS 用同一个媒体查询（`utils/mobile-breakpoint.ts` 的 `MOBILE_MEDIA_QUERY`）判过（组件里的 `mobile`）。再写一份媒体查询就多一处可能漂移的副本（该文件注释已逐字说明） |
| 为什么 §3.3 改全局而不是只改 SettingsView | `el-input-number` 是 EP 通用控件（设置页 4 个 + 告警对话框 10 个）；全局窄屏块改一次即可覆盖，桌面端不进该块 ⇒ 一行未动 |
| **未改触控尺子** | `scripts/mobile-touch-rules.mjs` / `mobile-touch-probe.mjs` **一行未动**。三处都是真缺陷，靠改真代码解决，**没有为让探针变绿而加任何豁免** |
| **桌面端呈现** | 三处改动全部落在手机分支：`.is-mobile` 类（桌面不挂）、`mobile:` 变体（编译产物里被包在 `@media(max-width:639px),(pointer:coarse)and (max-width:1023px)` 内）、`main.css` 窄屏块 ⇒ 桌面 1280 一行未动（实测见 §10.3） |

### 10.2 复验结果（真实后端 `:30123`，尺子 = `scripts/mobile-touch-probe.mjs`，31 页 × 2 视口）

| 指标 | 390 × 844 | 320 × 640 |
|---|---|---|
| `smallVisibleCount` **合计** | **0**（改动前 **7**） | **0**（改动前 **7**） |
| 三处目标页 | container-files **0**、settings **0**、not-found **0** | 同 |
| 其余 28 页 | 全部 **0** | 全部 **0** |
| 页面级横向溢出 | 全部 **0** | 全部 **0** |
| 内容被裁切 | **0** | **0** |
| 控制台报错 / 未捕获异常 | **0** | **0** |

定点尺寸（实测 `getBoundingClientRect`）：

| 目标 | 改动前 | 390 | 320 | 桌面 1280（应不变） |
|---|---|---|---|---|
| 「跳转」按钮 | 48 × **24** | 48 × **44** | 48 × **44** | 48 × **24** |
| 路径输入框 `.el-input__wrapper` | 286 × **24** | 286 × **44** | 216 × **44** | 624 × **24** |
| 404 页「返回首页」 | 107 × **32** | 107 × **44** | 107 × **44** | 107 × **32** |
| 设置页 `el-input-number` 增减键 | 32 × **42** | **44 × 44** | **44 × 44** | 24 × **22**（EP 默认，未变） |

### 10.3 桌面端「无变化」的证据

| 证据 | 结果 |
|---|---|
| 桌面 1280 下 `matchMedia(MOBILE_MEDIA_QUERY)` | **false** ⇒ `main.css` 窄屏块与 `mobile:` 变体都不生效 |
| 桌面 1280 下 `.file-jump.is-mobile` | **不存在** ⇒ 跳转框的 44px 规则不生效 |
| 桌面 1280 下 404 按钮 | 107 × **32**（与改动前逐字一致） |
| 桌面 1280 下 `el-input-number` 增减键 | 24 × **22**（EP 默认，未变） |
| 编译产物 | `.mobile\:!min-h-11{min-height:2.75rem!important}` 位于 `@media(max-width:639px),(pointer:coarse)and (max-width:1023px)` 内 |

**A/B 对照（把改动前的产物换进同一个容器实测，不是推理）**：
先 `git checkout` 还原四个文件 → `pnpm build` → 把改动前的 `dist/` 换进运行中的容器 → 用**同一个脚本、同一套选择器**量，
再换回改动后的产物重测。跳转框用 `.el-alert .el-input__wrapper` / `.el-alert .el-button` 量
（**不能**用 `.file-jump`——那个类是本次新加的，改动前的构建里根本不存在，用它测「改动前」会永远取到 null）：

| 视口 | 改动前 input / 按钮 | 改动后 input / 按钮 |
|---|---|---|
| 390 × 844 | 286 × **24** / 48 × **24** | 286 × **44** / 48 × **44** |
| 320 × 844 | 216 × **24** / 48 × **24** | 216 × **44** / 48 × **44** |
| **1280 × 900（桌面）** | 624 × **24** / 48 × **24** | **624 × 24 / 48 × 24（逐字相同，一行未动）** |

⇒ 桌面端尺寸**逐字未变**，手机端 24px → 44px。A/B 结束后已 `make docker-up-metrics` 重建部署，
容器内 `/app/wwwroot` 恢复为纯镜像产物（`index-CK1AGjHK.css`），A/B 期间的临时备份已删除。

### 10.4 复验过程中的两个坑（记录以免复现者误判）

1. **容器 ID 会随部署变**：`make docker-up-metrics` 每次都 **recreate** `whalefleet-direct-1`，
   容器 ID 随之改变（`b87ab497…` → `a5b02748…`）。
   ⇒ 复验脚本里**写死旧容器 ID** 会让容器文件 / inspect / logs 三页落进
   **「容器不存在」错误态**——错误态里的「重试」按钮是 **60 × 32**，
   会被探针算成小目标（首次复验时 `container-inspect` 报 `small=1` 即此因），
   而文件页则**根本没渲染跳转框** ⇒ `small=0` 反而是**空洞的胜利**。
   **正确做法**：每次复验先取当前容器 ID（`docker inspect -f '{{.Id}}' whalefleet-direct-1`），
   并**确认跳转框真的在 DOM 里**（`document.querySelector('.file-jump')` 非空、
   页面无 `.el-message--error`）。
2. **截断提示需要真有截断**：跳转框只在 `listing.truncated` 为真时渲染。
   实测当前 whalefleet 容器的 `/app` 目录 **59 项、`truncated=true`** ⇒ 跳转框必现，
   可用它当复验靶子。

### 10.5 状态

- **§3.1 / §3.2 / §3.3 位置 A：已修并复验通过**（本卡）。
- **§3.3 位置 B（告警对话框 10 个）：已修**，见 §9。
- **§3.4（两个对话框非全屏）：仍按「不算缺陷」处理**，本卡未动。

### 10.6 本卡用的临时设施（MyPC 上，未入仓）

| 项 | 说明 |
|---|---|
| 驱动脚本 | `/tmp/wf-mobile-review.mjs`（31 页 × 2 视口全量）、`/tmp/wf-touch-check.mjs`（三页定点）、`/tmp/wf-jump.mjs`（跳转框定点度量 + 桌面对照）、`/tmp/wf-desktop.mjs`（桌面 1280 截图与度量） |
| headless Edge | MyPC 上 `--headless=new --remote-debugging-port=9333`，CDP 驱动；**仍在运行** |
| 真实后端 | 容器 `whalefleet-direct-1`（`:30123`，direct 模式），镜像 `whalefleet:local` 已含本卡全部改动 |