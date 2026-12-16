# 0.19.0 性能监控实施规划（细化）

> 本文记录 [0.19.0 性能监控交付方案](./host-performance-plan.md) 的实施基线、技术决策和落点。
> R0a–R12 已在 `feat/v0.19.0` 落地。M19 的后台切回轮询恢复**已修复**（自动验证通过，浏览器实机待复验），WSL2 独立 Engine 待实测。
> 容器占用增强 R13、R14 **已实现**（逐项结论见 M19–M25）。当前状态与实测证据以 [M01–M25 验收矩阵](./host-performance-plan.md#019-全版本验收矩阵)为准。

---

## 一、实施前基线

本节保留 2026-12-08 实施前的代码、环境和测试记录。文件位置与指标数量对应当时的代码。

| 事实 | 位置 | 含义 |
|------|------|------|
| 宿主机指标只有 CPU / 内存 / 负载三项 | `src/Whalefleet.Agent/HostMetricsCollector.cs:31-58` | 磁盘与网络是**全新字段**，不是接线 |
| 采集由 **Agent** 承担，平台只收 | `src/Whalefleet.Api/Agents/AgentConnectionWorker.cs:201-208`（直连，5 秒一次）、`EdgeAgentEndpoints.cs:108-118`（Edge，15 秒一次） | 「无需额外 Agent」这件事**不存在**，必须新建采集路径 |
| 指标仓储按**主机名**单键索引 | `src/Whalefleet.Infrastructure/Agents/HostMetricsStore.cs:28` | 本地采集与 Agent 采集写同一台主机时会互相覆盖 → **必须引入来源维度** |
| 宿主机指标 API 已存在 | `POST /api/v1/hosts/{hostId}/metrics`（`HostsController.cs:145-155`） | 契约可扩展，不必新开端点 |
| 传输契约**属性名即 JSON 名** | `src/Whalefleet.Agent.Transport/HostMetrics.cs:10-11` | 扩展 `HostMetricsSample` 会**直接改变线上协议** |
| `/proc` 解析器是零依赖纯函数 | `src/Whalefleet.Agent.Transport/ProcMetricsParser.cs`（被 Agent / Infrastructure / 单测共同引用） | 磁盘与网络的解析应落在这里，平台与 Agent 复用同一份 |
| 清理动作**被导出开关门控** | `src/Whalefleet.Api/Metrics/MetricsRefreshWorker.cs:66-70` | 与「M10 关闭导出仍能清理」**直接冲突**，必须改 |
| 主机类型互斥 | `DockerHostType { Socket, Tcp, Agent }`；Agent 绑定要求 `host.Type == Agent`（`AgentConnectionController.cs:21`） | **Socket 主机与 Agent 主机不会同时存在** → 来源维度只需在本地采集场景引入 |
| `hosts` 表**没有**「本机」标记 | `0017_agents.sql`、迁移至 `0020` | 「本机」只能由「端点是本机 Unix socket」隐含表达 |
| 默认种子主机是 `local` / `/var/run/docker.sock` | `DatabaseInitializer.cs:37,42` | 本地采集的默认目标 |
| 页脚磁盘与网络是**硬编码占位** | `src/Whalefleet.UI/src/layouts/AppStatusBar.vue:92,99` | 界面接线位已预留 |
| 前端已有 `formatByteRate` | `src/Whalefleet.UI/src/utils/host-metrics.ts:394-409` | 网速格式化**已就绪但零生产引用** |
| 前端「不知道 ≠ 0」铁律 | `utils/host-metrics.ts:12-14`；`formatPercent(null)` → `—` | 新增计算函数一律返回 `number \| null` |
| 前端 `pnpm typecheck` **空跑** | 根 `tsconfig.json` 是 solution 形态 | 真检查用 `npx vue-tsc -p tsconfig.app.json --noEmit`，与基线对比 |
| 指标必须先登记 | `MetricNames.cs`；未登记名写入时抛异常 | 新增磁盘/网络指标必须同步登记 + 标签白名单 |
| Grafana 面板守卫 | `MetricsExamplesGuardTests.RequiredMetrics`（12 个）+ 面板数 ≥ 12 | 新增面板要同步此表 |

### 1.1 实施前环境记录

| 事项 | 实测结果 | 影响 |
|------|----------|------|
| 容器内 `/proc/net/dev` | 只有 `lo` / `eth0`（容器自己的 netns） | **不能用容器自身 `/proc/net/dev`** |
| 从宿主网络命名空间读取 `/proc/1/net/dev` | 读到 `eno2` 的宿主累计计数 | 已落地的方式见阶段四。只读挂载 `/proc/1/net` 目录，再读 `dev` 文件 |
| **容器内 `/proc/stat` 与 `/proc/meminfo`** | 容器内 `MemTotal` = 宿主 `MemTotal`（64258052 kB 完全相同），cpu 累计值一致 | ⚠️ **CPU / 内存 / 负载本来就是宿主口径** ⇒ **不需要挂载**；网卡计数来自宿主 `/proc/1/net` 目录 |
| `statvfs` 口径 vs `df -P`（**C# 实跑**） | 把既有实现的 `LinuxFileSystem.cs` 原样放进 `dotnet/sdk:10.0` 容器实跑：`/tmp` ⇒ `pct=54.71`，与宿主 `df -P /var/lib/docker` 的 `55%` 一致 | **P/Invoke 结构体布局正确**，口径可直接与 `df` 对账 |
| 同上，容器内的 `/var/lib/docker` | 返回 `FAILED reason=not-mounted` | **印证 D4′**：容器里没有宿主路径，**必须**挂探针目录 |
| 同上，不存在的路径 | 返回 `FAILED reason=not-mounted` | 失败不抛异常、给出原因码，符合设计 |
| 本机 WSL 发行版 | `wsl --list --verbose` 报「未安装」 | **M06 无法在本机实测**，只能保留「待实测」 |
| 本机 Docker | 无 `docker` 命令 | 实机验收只能在 MyPC 做 |
| dotnet SDK | 仅 Windows 本机有（11.0.100） | 后端构建/测试在 Windows 侧 |
| 前端 `node_modules` | 缺失 | `pnpm install` 走 MyPC（Linux 侧） |

### 1.2 构建与测试基线（实测）

| 场景 | 结果 |
|------|------|
| `dotnet build -c Release`（带既有实现改动） | **0 错误**，55 个警告（均为测试项目既存 CA 分析器提示） |
| `dotnet test -c Release`（带既有实现改动） | 单测 **800/800 通过**；集成测试 **15 个失败用例**（836 通过 / 150 跳过） |
| `dotnet test -c Release`（**干净 HEAD 基线**，改动已 stash） | 单测 **800/800 通过**；集成测试 **15 个失败用例**（836 通过 / 150 跳过） |
| **两次失败集合逐名比对** | **完全一致，零差异**（`Compare-Object` 结果为空） |

这两次运行的失败集合相同。后续轮次观察到 15、18、19 条失败，比较时需按用例名核对，并记录 Docker 可用性和其他环境差异。M15 的历史整轮回归见交付方案。

⚠️ **NFS 映射盘的一个坑**：`git stash` 切回干净 HEAD 后，`dotnet build` 会因 `obj/Release/**/ref/*.dll` 残留而报 `UnauthorizedAccessException`（NFS 上复制 ref 程序集被拒）。**处置**：`find src tests -type d -path "*/obj/Release*" -exec rm -rf {} +` 后重建。**并发会话同时构建时也会触发**（两个进程抢同一个 `obj`）。

---

## 二、实施起点与技术决策

### 2.0 实施前分支快照（2026-12-08）

`093b4e8` 记录交付方案，`ee9850a` 扩展采样契约，`52ba85e` 记录当时的实施规划。下文的前置实现和缺口均以该阶段为参照。

### 2.1 进入实施阶段时已有的契约和解析器

| 文件 | 内容 |
|------|------|
| `src/Whalefleet.Agent.Transport/HostMetrics.cs` | `HostMetricsSample` 扩展：`Disk` / `Network` / `Items` / `Source`，**全部可选且追加在末尾**；新增 `DiskSample` / `NetworkInterfaceSample` / `MetricItemStatus` 与常量类 `MetricItems` / `MetricItemStates` / `MetricItemReasons` |
| `src/Whalefleet.Agent.Transport/LinuxFileSystem.cs` | `statvfs` P/Invoke（Linux only），口径与 `df -P` 一致；非 Linux 返回「不支持」；失败不抛异常，返回原因码 |
| `src/Whalefleet.Agent.Transport/ProcMetricsParser.cs` | 新增 `ParseNetDev`（解析 `/proc/net/dev` 累计收发字节）与 `SelectNetworkInterfaces`（默认排除回环与虚拟网卡，避免重复计数） |
| `src/Whalefleet.Application/Abstractions/Metrics/HostMetricsSnapshot.cs` | 投影扩展：`HostDiskSnapshot` / `HostNetworkSnapshot`，可选成员追加在末尾 |
| `src/Whalefleet.Application/Abstractions/Metrics/HostMetricsItemStatus.cs` | **新文件**：应用层逐项状态 + `HostMetricItems` / `HostMetricStates` / `HostMetricReasons` / `HostMetricSources`（**字符串常量**，不用枚举） |
| `src/Whalefleet.Application/Hosts/HostMetricsView.cs` | 视图扩展：`Source` / `Scope`（`HostMetricsScope`：磁盘路径 + 网卡名）/ `Items`，可选成员追加在末尾 |
| `src/Whalefleet.Application/Hosts/HostMetricsService.cs` | `GetView` 填入来源、范围、逐项状态；**旧采样没有 `Items` 时按来源推断**（Agent 来源 ⇒ `agent-too-old`；平台本地来源 ⇒ `not-mounted`） |

**既有实现已经回答了原 D2 / D4 / D7 三个决策**，且答案比我原提案更周全：

| 原决策 | 既有实现的答案 | 评价 |
|--------|----------------|------|
| **D2** Agent 是否也采磁盘/网络 | **是**：`HostMetricsSample` 加了可选 `Disk` / `Network`，旧 Agent 不带 ⇒ `null` ⇒ 按 `agent-too-old` 处理 | 与推荐方案 A 一致 |
| **D4** 磁盘怎么测 | **`statvfs` P/Invoke 已写好**，口径 `已用 / (已用 + f_bavail×frsize)`，与 `df -P` 同口径；非 Linux 返回 `unsupported-platform` | 与推荐方案 A 一致，且**不需要装任何工具**（规避陷阱 16） |
| **D7** 逐项原因放哪 | **DTO 内的字符串常量**（`HostMetricStates` / `HostMetricReasons`），**不进 `ErrorCodes`** | 与推荐方案 A 一致，且**用字符串而非枚举**——SignalR JSON 里枚举按数字传输，版本漂移会全错 |

**两个既有实现的关键设计取舍（后续必须沿用）**：

1. **状态与原因码用字符串，不用枚举**。理由已写在代码注释里：SignalR 的 JSON 协议中枚举默认按数字传输，两端版本不一致时数字含义会漂；字符串可以「不认识就当未知」。
2. **新成员一律可选且追加在末尾**，且**绝不能插在中间**——插在中间会改变位置参数的含义，让旧数据被解读成另一种意思。

### 2.2 原缺口与已落地任务

R0a–R0c 补齐契约之后的存储和导出链路。R1–R12 记录其余实现落点。

| 编号 | 已落地内容 | 落点 |
|------|----------|------|
| **R0a** | 存储投影保留磁盘、网络、逐项状态与采集来源，由业务 API 返回 | `Infrastructure/Agents/HostMetricsStore.cs` |
| **R0b** | `Agent.Transport` 定义共享的指标名、状态、原因与 Agent 来源常量，应用层引用对应值，并定义平台本地来源 | `Agent.Transport/HostMetrics.cs` + `Application/Abstractions/Metrics/HostMetricsItemStatus.cs` |
| **R0c** | 存储写入磁盘容量与网络累计字节的 Prometheus 序列，按已登记的指标名和标签写入 | `Infrastructure/Agents/HostMetricsStore.cs` + `MetricNames.cs` |
| **R1** | **平台本地采集服务**：读 `/proc`、解析网卡、查磁盘，写入**原 Socket 主机条目** | `Api/`（`LocalHostMetricsOptions` + 后台服务）+ `Infrastructure/`（采集实现） |
| **R2** | **采集来源落到存储层**：`HostMetricsStore.Record` 要能带上 `Source` | `Infrastructure/Agents/HostMetricsStore.cs` |
| **R3** | **`Prune` 与 `Metrics:Enabled` 解耦** | `Api/Metrics/MetricsRefreshWorker.cs` |
| **R4** | **Agent 侧采集扩展**：读 `/proc/net/dev` + 磁盘，填 `Disk`/`Network`/`Items`/`Source` | `Agent/HostMetricsCollector.cs` + `Agent` 配置项 |
| **R5** | **Agent 侧传输兼容测试**：旧 JSON 反序列化 ⇒ `null` 而非异常 | `tests/Whalefleet.UnitTests/Metrics/` |
| **R6** | **前端契约同步** + 逐项缺值原因渲染 + 磁盘/网速接入 | `src/Whalefleet.UI/` |
| **R7** | **只读挂载 Compose 配置** + `.env.example` | `deployments/` |
| **R8** | **Prometheus 序列登记 + Grafana 新面板** + 守卫测试同步 | `MetricNames.cs` / `examples/metrics/` |
| **R9** | **本地采集服务的目标主机校验**（经主机仓储，不能只信配置字符串） | `Api/` |
| **R10** | **文档同步**：`api-spec.md` 契约段、`roadmap.md` 0.19 节 | `docs/` |
| **R11** ✅ | **服务端容器占用聚合器 + 端点**：按主机懒加载建立并持有容器采样订阅（复用共享采样器，首次订阅时按需启动 Docker 流），按可见容器（`container.read` 过滤**先于计数**）聚合成占用快照；**每个订阅配一个后台消费任务维护「最近一帧」缓存**（首次订阅的历史可能为空）；周期性清理释放空闲主机的订阅；上限走**独立**配置节 `Usage:MaxContainersPerHost`（默认 100） | `Application/Containers/ContainerUsageAggregator.cs` + `Api/Controllers/ContainersController.cs` |
| **R12** ✅ | **前端容器占用页签**：主机「状态」页改为两个 `el-tabs` 页签（默认「主机指标」），新增「容器占用」面板（排序 / `—` 处理 / 覆盖率提示 / 空态）+ 轮询 store + i18n + mock。**不新增路由、不新增侧边栏项** | `src/Whalefleet.UI/` |

存储投影漏字段时，契约与传输仍可正常运行。M03、M04 以五类指标从采集端实际到达 API 为判据。

### 2.3 实施决策

#### D1′. 采集来源怎么落到存储层

**实施前问题**：存储只按主机名索引，即使采样已经携带 `Source`，切换来源时仍会共用历史。

**事实**：
- `hosts` 表里 Socket 主机与 Agent 主机**类型互斥**（`DockerHostType` 三值；Agent 绑定要求 `host.Type == Agent`，见 `AgentConnectionController.cs:21`）⇒ **同一主机不会同时是 socket 与 agent**。
- 但**主机类型可改**：`HostService.UpdateAsync` 走 `host.UpdateConnection(type, ...)`（`HostService.cs:167-174`），`type` 可与原值不同 ⇒ 「先接 Agent、后改成本地 socket 接管」在数据上是可能的。
- 迁移 `0002_hosts.sql:33` 的 `ux_hosts_name` 只保证**主机名唯一**，不约束来源。

**候选**：

| 方案 | 做法 | 代价 |
|------|------|------|
| **A（推荐）** | 存储键升级为**主机名 + 来源**；`Record` 带 `Source`；查询取「该主机当前生效的来源」 | 改 `HostMetricsStore` 内部键与 `Prune` 逻辑；`IHostMetricsStore` 的只读签名**不动**（对外仍是「按主机名取」） |
| B | 存储不分键，仅在采样里带 `Source`（既有实现已备好该字段） | 切换来源时曲线阶梯跳变；`Prune` 会把旧来源的序列一起清掉或留下，取决于实现 |
| C | 不引入来源，规定二者互斥并在采集侧拒绝 | 界面仍说不清「数据从哪来」 |

**已采用 A**。存储内部按主机名和来源分键，按主机名查询时读取当前来源的采样与历史。

#### D3′. 帮助页与「反代子路径」（已核实，结论见 §2.4）

#### D4′. 本地采集的磁盘探针路径怎么定

**问题**：`statvfs` 已就绪，但**被测哪个路径**仍要定：方案要求「磁盘口径是 Docker 数据根目录所在的文件系统」。

**事实**：容器内 `/var/lib/docker` 不是宿主路径 ⇒ 必须**只读挂载一个宿主目录**进容器，对该挂载点 `statvfs`。

**决策**：
- 部署时挂一个**探针目录**（宿主侧，须与 DockerRootDir 同文件系统），容器内路径固定为 `/run/host-metrics/disk-probe`。
- 启动时用引擎 `/info` 的 `DockerRootDir` 与配置的 `DockerRootDir` **核对**；不一致 ⇒ 磁盘项标 `path-mismatch`（既有实现的 `HostMetricReasons.PathMismatch` 正是这个语义）。
- **不挂宿主 `/var/lib/docker` 本身**（暴露面更大，且各发行版路径不同）。

#### D5′. 站内网速由平台计算

Agent 传输累计收发字节。平台的 `HostMetricsStore` 以同一主机、同一来源、同一网卡集合的相邻样本差分，除以实际经过时间，将结果写入 `HostMetricsSnapshot.NetworkRxBytesPerSecond` 和 `NetworkTxBytesPerSecond`。前端读取速率并格式化。整机 CPU 使用率仍由前端用相邻样本计算。

宿主重启、计数回退、时间间隔无效或接口集合变更时，该区间的速率为 `null`，界面显示 `—`。有效区间没有流量时显示 `0 B/s`。

方案评估时也考虑过由前端差分或新增速率端点。最终沿用宿主指标快照，由平台用已经按来源分开的历史统一计算。

Grafana 按网卡对导出的累计量应用 `rate(...[5m])`。M12 用各自的采样窗口和公式核对，详见 [整版验收](./host-performance-plan.md#019-全版本验收矩阵)。

### 2.4 D3′ 的核实结论（已定稿）

**已核实（2026-12-08）**：全仓 `docs/*.md` 与 `README*` 中，「反代子路径」**只出现在本轮未提交的交付方案自身**；`examples/reverse-proxy/` 的 nginx / traefik 配置**全部是 `location /`（根路径）**，无任何子路径先例。⇒ **仓库现状并不支持子路径部署**——这不是帮助页的缺口，是**整站**的缺口（`vite.config.ts` 无 `base`、`createWebHistory()` 裸写）。

**决策（2026-12-08 已定稿，用户已确认「修订措辞，并如实记为现状限制」）**：
- 帮助页做成**站内 SPA 路由**，新标签页打开（`target="_blank"`），章节定位用 **URL hash**（不进路由参数，避免与 `hostId` 混淆）。
- **不在 0.19 内补 `base` 支持**——那是独立的「整站支持子路径部署」能力（要动 vite 构建参数、router base、反代模板、静态资源路径），**超出 0.19 范围**；半做（只改前端不改反代模板）反而更危险。
- **交付方案文档的措辞已同步修订**（§界面那条 + M14 那行都加了「现有支持的部署形态」并注明子路径为现状限制）。

**连带修订**：交付方案 §界面原写「在反代子路径等现有部署形态下可打开」——「反代子路径」并**不是**现有部署形态（现状只有根路径反代）。该措辞已按本节结论修订，避免验收时拿一个不存在的部署形态当通过条件。

---

## 三、五个实施阶段

以下为已落地的任务和实现顺序，阶段验收以交付方案矩阵为准。

### 阶段一：本地 Socket 采集（R1 / R2 / R3 / R9）

**目标**：Linux 本地 Socket 主机在**没有 Agent** 的情况下拿到五项指标，写入**原主机条目**。

| 步骤 | 任务 | 落点 | 说明 |
|------|--------|------|------|
| 1.1 | R9 | `Api/` 本地采集服务 | 经**主机仓储**按配置的名字查主机，校验它是 `socket` 类型且端点与部署挂载一致；**只写这一台**，不碰其他 Socket 条目或远程主机 |
| 1.2 | R1 | `Api/`（`LocalHostMetricsOptions` + 后台服务） | 默认关闭；15 秒一次；**独立于 `Metrics:Enabled`**（M10） |
| 1.3 | R1 | `Infrastructure/` | 采集实现：读容器内 `/proc` 与只读映射后的 `/run/host-metrics/net/dev`，用 `LinuxFileSystem.TryGetDiskUsage` 查磁盘容量 |
| 1.4 | R2 | `Infrastructure/Agents/HostMetricsStore.cs` | `Record` 带 `Source`；存储按主机名和来源分键（D1′）；**对外 `IHostMetricsStore` 签名不动** |
| 1.5 | R3 | `Api/Metrics/MetricsRefreshWorker.cs` | `WritePoolSize` 受 `Enabled` 约束；**`PruneHostMetrics` 始终执行** |
| 1.6 | — | `MetricNames.cs` | 登记磁盘容量与网络累计字节序列及其**允许的标签名**（标签基数受控） |

**关键约束**：
- 采集服务是 `BackgroundService`，**不在请求作用域里** ⇒ 需要主机仓储时**自建作用域**（陷阱 72）。
- 写指标**绝不能抛异常**（`HostMetricsStore.Write` 已有兜底，新增路径同样要 `try/catch`）——异常逃出去会拆掉直连连接，**所有存量 Agent 一起下线**。
- **不新增 `hosts` 表列** ⇒ **不需要迁移**（编号停在 0020）。
- 配置读取**惰性**（`ConfigurationReader` 模式，`Program.cs:81-85` 注释：提前读会拿到「还没生效」的值）。

**阶段一验收**：按交付方案中的平台本地 Socket override 启动 `direct`，`POST /api/v1/hosts/local/metrics` 返回五项；`/metrics` 抓到新序列；`Enabled=false` 时 UI 仍能采样与清理。

### 阶段二：Agent 直连 / Edge 对齐 + 旧 Agent 兼容（R4 / R5）

| 步骤 | 任务 | 落点 |
|------|--------|------|
| 2.1 | R4 | `Agent/HostMetricsCollector.cs`：容器化 Agent 读取由宿主 `/proc/1/net` 映射得到的 `/run/host-metrics/net/dev`，并采集磁盘探针路径，填 `Disk`/`Network`/`Items`/`Source` |
| 2.2 | R4 | `Agent` 配置项（网卡列表、磁盘探测路径）；只读挂载放在**可选 override** `docker-compose.agent.host-metrics.example.yml`（基础编排 `docker-compose.agent.yml` 不无条件挂载，避免既有 Agent 部署在 compose 阶段直接失败） |
| 2.3 | R5 | 单测：旧 JSON 反序列化 ⇒ `Disk`/`Network`/`Items`/`Source` 为 `null`，**不抛异常**；新 JSON ⇒ 旧平台忽略未知成员 |
| 2.4 | R5 | 兼容守卫：旧 Agent 连接**不断**、原有管理操作照常；缺能力项显示 `agent-too-old` |

**阶段二验收**：旧 Agent + 新平台混跑 ⇒ Agent 主机 CPU/内存/负载有值，磁盘/网络显示缺值原因；Docker 管理操作回归。

### 阶段三：前端接线（R6）

| 步骤 | 落点 |
|------|------|
| 3.1 类型同步 | `types/api.ts` 逐字对应后端新投影（`Source` / `Scope` / `Items` / `Disk` / `Network`） |
| 3.2 计算函数 | `utils/host-metrics.ts`：读取服务端的磁盘使用率与网速，格式化并构建相应序列 |
| 3.3 store | `stores/host-metrics.ts` 暴露磁盘与网速及 series |
| 3.4 页脚 | `layouts/AppStatusBar.vue`：磁盘/网络接真实值；`title` → 浮层承载逐项原因 + 「打开配置帮助 ↗」；**reference 必须是单一元素**（陷阱 49）；保持 `grid-cols-[1fr_auto_1fr]`（中列居中不漂移） |
| 3.5 概览 | `components/business/HostPerformanceCards.vue`：展示 CPU、内存、负载、磁盘、网络五张摘要卡 |
| 3.6 状态页 | `views/HostStatusView.vue` + `components/business/HostMetricsTrends.vue`：加磁盘与双向网速趋势，**沿用自绘 SVG + `segmentSeries` 断线**（不引 ECharts） |
| 3.7 帮助页 | 新路由 + 页面组件（见 D3′）；`target="_blank"` + hash 定位 |
| 3.8 i18n | `zh-CN.json` + `en-US.json` **同步**；字面花括号转义（陷阱 33）；**逐项原因用显式 `Record` 映射**，不在模板里拼 key（陷阱 85） |
| 3.9 mock | `mocks/data/host-metrics.ts` 复刻新语义与各缺值原因 |

**阶段三验收**：`npx vue-tsc -p tsconfig.app.json --noEmit` **与基线逐文件对比**（`pnpm typecheck` 是空跑，陷阱 39）；`pnpm lint` / `pnpm test` / `pnpm build` 全绿；`pnpm build` 后**验产物**（UnoCSS 类名静默失效，陷阱 11）。

### 阶段四：部署与外部消费工件（R7 / R8 / R10）

| 步骤 | 任务 | 落点 |
|------|--------|------|
| 4.1 | R7 | [平台 override](../../deployments/docker-compose.host-metrics.example.yml) 用于 `direct`，[Agent override](../../deployments/docker-compose.agent.host-metrics.example.yml) 用于 Agent `direct` 和 `edge`。均只读挂载宿主 `/proc/1/net` 目录与同文件系统的磁盘探针目录 |
| 4.2 | R7 | [部署环境变量](../../deployments/.env.example) 分别提供平台本地采集和 Agent 采集配置，启动命令见 [交付方案](./host-performance-plan.md#linux--wsl2-的-docker-compose-配置) |
| 4.3 | R8 | 新增磁盘容量与网络累计字节的 Prometheus 序列，走 `MetricNames` 登记与标签白名单 |
| 4.4 | R8 | Grafana 新增磁盘使用率与双向网速面板；同步 `MetricsExamplesGuardTests.RequiredMetrics` |
| 4.5 | R10 | `docs/api-spec.md` 契约段、`docs/roadmap.md` 0.19 节勾选 |

**关于「可选 Compose override」的形式**：`docker compose` 会**自动加载同目录的 `docker-compose.override.yml`** ⇒ 若入库该文件，**所有用户 `docker compose up` 的默认行为都会变**（而 bind mount 源路径不存在时 Compose 直接起不来）⇒ 与「可选」矛盾。

**决策**：override 文件**不入库**为 `docker-compose.override.yml`，而是作为**示例文件**放在 `deployments/`（如 `docker-compose.host-metrics.example.yml`）＋ 文档说明，由用户显式 `-f` 组合。

### 阶段五：容器占用页签（R11 / R12）✅ 已实现

> 采样成本、配置默认值和页面行为见 [容器使用状态页专项规划](./container-usage-plan.md)。

| 步骤 | 任务 | 落点 | 说明 |
|------|--------|------|------|
| 5.1 | R11 | `Application/Containers/ContainerUsageAggregator.cs` | Singleton；按主机维护「容器 → 订阅 + 最近一帧缓存」集合；查询时枚举**可见**运行中容器 → 授权过滤 → 增删订阅 → 读缓存里的**最近一帧** → 组装快照与计数。⚠️ **首次订阅时 `History` 可能为空**（泵还没出第一帧）⇒ 每个订阅要起**后台消费任务**读 `ReadAllAsync()` 持续更新缓存，端点只读缓存、不阻塞等帧；此时该行显示「采集中」 |
| 5.1b | R11 | `Application/Containers/ContainerUsageReleaseWorker.cs` | 以 `Usage:ReleaseSweepSeconds` 为间隔释放空闲主机的订阅和消费任务，避免主机长期无查询时持续占用 Docker 流 |
| 5.2 | R11 | `Api/Controllers/ContainersController.cs` | `POST /api/v1/hosts/{hostId}/containers/usage`（无 Body）；主机 `host.read` + 容器级 `container.read` 过滤；**不新增错误码**（复用 `1100` / `1300` / `1301` / `1501`） |
| 5.3 | R11 | `Api/DependencyInjection/UsageServiceCollectionExtensions.cs` | 绑定独立配置节 `Usage` 并在启动时校验，默认值见 [专项文档](./container-usage-plan.md#31-服务端聚合) |
| 5.4 | R12 | `views/HostStatusView.vue` + `components/business/ContainerUsagePanel.vue` | 两个 `el-tabs` 页签（**组件本地 state**，刷新回默认页签、不支持 URL 深链）；表格列：容器名 / 镜像 / 状态 / CPU % / 内存（用量 + 上限）/ 网络收 / 网络发 / 采样时刻；默认按 CPU % 降序，可切按内存降序 |
| 5.5 | R12 | `stores/container-usage.ts` + `api/container.ts` + `types/api.ts` | 前台每 15 秒轮询，后台暂停，使用请求代次校验来丢弃换主机后的迟到响应。切回浏览器标签后先重建定时器再取数，持续轮询已修复并验证（M19） |
| 5.6 | R12 | i18n + mock + 测试 | `zh-CN.json` 与 `en-US.json` **同步**（字面花括号转义、**不在模板里拼 key**）；mock 复刻易忽略语义（`truncated`、`memoryLimit = 0`、网络首帧 `null`、CPU% 首帧为 0）；新增 `tests/container-usage.spec.ts`；`tests/routes.spec.ts` **不动**（无新路由） |

**基础页签验收**见 M16–M19。

### 容器占用增强（R13／R14，已实现）

| 编号 | 落点 | 验收 |
|------|------|------|
| R13 | 容器占用面板和轮询 store。补轮询恢复、可调刷新、表头排序、视图图标、图表和共享选区。 | M19、M20–M23 |
| R14 | 聚合查询、共享采样器和对应 mock。服务端匹配关键字与 Docker 标签，从既有缓冲读取已授权且选中的容器短历史。 | M22–M23 |

交互和取数契约见 [容器占用专项规划](./container-usage-plan.md#页面交互已实现)。

---

## 四、验收记录

[全版本验收矩阵](./host-performance-plan.md#019-全版本验收矩阵)维护每项的通过条件、实测证据、代码版本和待复验内容。历史证据包括 Windows 上的宿主指标回归，以及原生 Linux Docker 与浏览器上的容器占用专项，详见交付方案的验收批次。

容器占用已实测页签切换、表格、排序和前台轮询。浏览器从后台切回时只刷新一次的问题记入 M19。容器级撤权、超限与订阅失败仍按 M16、M18 的条件核验。WSL2 独立 Engine 的平台支持状态见 M06。

---

## 五、风险与已知坑（实施时对照）

| # | 风险 / 坑 | 处置 |
|---|-----------|------|
| 1 | `Prune` 被 `Metrics:Enabled` 门控 | 阶段一 1.5 已解耦 |
| 2 | 存储单键 ⇒ 本地采集与 Agent 采集互相覆盖 | 阶段一 1.4 引入来源维度 |
| 3 | `HostMetricsSample` 是**线上协议**，加字段影响兼容 | 新增字段**全部可选**；阶段二 2.4 实测反序列化 |
| 4 | 容器内 `/proc/net/dev` 是**容器自己的** netns | 只读挂宿主 `/proc/1/net` 目录，采集器读挂载点下的 `dev` |
| 5 | 后台服务不在请求作用域 | 自建作用域取主机仓储（陷阱 72） |
| 6 | 写指标抛异常 ⇒ 直连 Agent 全员下线 | `try/catch` 兜底（`HostMetricsStore.Write` 既有约定） |
| 7 | `el-popover` reference 放组件 ⇒ 菜单永远点不开 | reference 放**单一元素**（陷阱 49）；`tests/popover-reference.spec.ts` 有守卫 |
| 8 | `pnpm typecheck` 空跑 | 用 `npx vue-tsc -p tsconfig.app.json --noEmit` + 基线对比 |
| 9 | UnoCSS 类名写在 `.ts` 不被扫 ⇒ 静默失效 | 走 `uno.config.ts` safelist |
| 10 | i18n 词条里的 `{` 被当占位符 | 转义成 `{'{'}`（五个字符） |
| 11 | compose override 入库 ⇒ 改变所有用户默认行为 | 示例文件形式，不入库为 `override.yml` |
| 12 | runtime 镜像只有 `curl` + `sqlite3` | `statvfs` 走 P/Invoke，**不需**装工具 |
| 13 | WSL2 无法实测 | 保留「待实测」，记环境受限 |
| 14 | `.gitignore` / `.dockerignore` 的 `**/data` 吃掉 mock 夹具 | 新增夹具后 `git check-ignore -v` 复核 |
| 15 | 容器占用聚合器**长期持有订阅** ⇒ `container_*` 序列在聚合期间持续存在，且占用 Docker 流 | 文档写明副作用；「按主机懒加载 + 空闲释放」控制占用面；每主机上限 100（与告警评估器同一机制） |
| 16 | 容器 CPU% 与宿主 CPU% 口径不同，被误读成「容器占了宿主多少」 | 两者**分页签**呈现 + 口径纪律写进专项规划与 api-spec；验收 M17 |
| 17 | 采样覆盖率不足被读成「全机只有这些容器在跑」 | 覆盖率提示 + `sampledCount` / `runningCount` / `truncated` 三字段；验收 M18 |

---

## 六、集成

- 开发在 **`feat/v0.19.0`** 完成，已于 2026-12-14 合入 `dev`（合并提交 `d4a93c8`）；本段为历史开发约定。
- 提交按 AGENTS「提交规范」拆分：`feat(infra)` / `feat(api)` / `feat(ui)` / `feat(docker)` / `test(...)` / `docs(...)` 分开，**一次提交只做一件事**。
- 0.x 期间**不打 release tag、不推 release 镜像**；分支快照/预览见 [发布约束](../constraints.md#镜像发布)。

---

## 七、决策清单（已确认）

> 2026-12-08：七项技术决策经顾问审核，并经用户确认三项范围决定（并发边界 / 本文档去留 / 子路径措辞）。

**技术决策（顾问审核已通过）**：

| # | 决策项 | 定稿 | 理由摘要 |
|---|--------|------|----------|
| **1** | **D1′** 采集来源怎么落到存储层 | **方案 A**：存储键按「主机名 + 来源」分键，**对外 `IHostMetricsStore` 签名不动** | 主机**类型可改**（`HostService.cs:167-174`），「先接 Agent、后改成本地 socket 接管」在数据上可能发生；不分键会让曲线阶梯跳变 |
| **2** | **D3′** 帮助页与「反代子路径」 | **站内 SPA 路由 + hash 定位 + `target="_blank"`；不在 0.19 内补 `base`**，M14 子路径子项记为现状限制 | 已核实：全仓只有本轮文档提到「反代子路径」，`examples/reverse-proxy/` 全是 `location /` ⇒ **整站都不支持子路径**，不是帮助页的缺口 |
| **3** | **D4′** 磁盘探针路径 | 挂宿主探针目录到 `/run/host-metrics/disk-probe`，启动时用 `/info` 的 `DockerRootDir` 核对，不一致标 `path-mismatch` | 不挂宿主 `/var/lib/docker` 本身（暴露面大、路径随发行版变）；既有实现已有 `PathMismatch` 原因码可复用 |
| **4** | **D5′** 网速算在哪 + 契约形状 | **方案 A**：快照加 `NetworkRx/TxBytesPerSecond`（`double?`），由 `HostMetricsStore` 用上一份采样差分 | 与既有实现的注释（「由平台在拥有完整序列的一侧做差分」）一致；差分只发生在唯一持有序列的一处 ⇒ 口径唯一 |
| **5** | **R3** `Prune` 解耦 | `WritePoolSize` 受 `Enabled` 约束，**`PruneHostMetrics` 始终执行** | M10 明写「关闭 Prometheus 导出时 UI 仍能采样、查询和清理」；实施前由 `!Enabled` 提前返回，已解耦 |
| **6** | **阶段四 4.1** override 形式 | 以**示例文件**入库（`docker-compose.host-metrics.example.yml`），**不**入 `docker-compose.override.yml` | compose 会**自动加载**同目录 `docker-compose.override.yml` ⇒ 入库即改变所有用户的默认启动行为，且源路径不存在时直接起不来 ⇒ 与「可选」矛盾 |
| **7** | **并发会话的边界** | **接着既有实现往下做**（保留 `ee9850a` / `52ba85e`，只补 R0a–R10） | 既有实现已提交且构建通过、测试逐名零差异；重复实现只会制造冲突 |

**用户已确认的范围决定**：

| 事项 | 决定 |
|------|------|
| 并发会话怎么走 | **接着它的实现往下做** |
| 本文档去留 | **保留为独立文档**（不并回交付方案） |
| 交付方案「反代子路径」措辞 | **修订措辞，并如实记为现状限制**（已落地，见 §2.4） |
