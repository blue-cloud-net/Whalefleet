# 0.19.0 性能监控交付方案

> Linux 本地 Socket、Agent 直连／Edge、站内性能展示、配置帮助和容器占用页签已在 `feat/v0.19.0` 实现。
> **已合入 `dev`（2026-12-14，合并提交 `d4a93c8`）。** 容器占用页的后台切回轮询已修复，自动与浏览器实机验证见 [M19](#019-全版本验收矩阵)。
> 仍有部分场景未实测：WSL2 独立 Engine（M06）、Windows/macOS（M07），以及矩阵中标注「部分通过」的条目；这些限制不因合入而消失。
> 版本位置见 [开发路线图](../roadmap.md#0190---性能监控)，实现细节见 [指标实施记录](./metrics-implementation-plan.md)，
> 当前验收结论与容器占用增强验收条件见 [M01–M23](#019-全版本验收矩阵)。

## 范围与当前交付

0.19 包含平台、宿主机和容器三类指标，交付站内查看、Prometheus 导出，以及 Prometheus / Grafana 部署示例。宿主机采集平台限于 **原生 Linux Docker Engine** 和 **WSL2 发行版内独立运行的 Docker Engine（待实测）**。Windows Docker Desktop（包括 WSL2 后端和 WSL 集成）、Windows 原生宿主机及 macOS 的性能采集均不纳入 0.19。这里的范围约束适用于**性能采集**，现有 Docker 管理连接与权限沿用各自的契约。

| 能力 | 分支交付 |
|------|----------|
| 平台指标 | `/metrics` 导出 HTTP、Docker 调用、SQLite 和 Docker 客户端池指标，默认关闭，开启后使用独立令牌 |
| 宿主机指标 | 原生 Linux 本地 Socket 与 Agent 直连／Edge 支持 CPU、内存、负载、磁盘容量和网速，API 返回来源、逐项状态及最多 60 点内存历史 |
| 容器指标 | 共享采样器按订阅采集 CPU 时间、内存用量／工作集／上限、网络累计收发与创建时刻 |
| 站内界面 | 固定页脚、主机概览和状态页展示五类主机指标，缺值提供逐项说明，状态页另有「容器占用」页签 |
| 外部消费 | Prometheus 示例、Grafana 数据源及 14 面板仪表盘，含主机磁盘容量和双向网速 |

宿主机历史只保留短时内存窗口。磁盘本版交付文件系统**容量使用率**。长期历史、宿主机磁盘读写吞吐、新增告警类型和平台指标的站内仪表盘留待后续。

**站内展示在 0.19.0 新增一项**：主机「状态」页内新增「**容器占用**」页签，给出该主机上容器的占用排名（服务端聚合 + 前端轮询）。它与上面的宿主侧读数**并列但口径不同**——容器 CPU% 以单核 100% 计，与宿主整机百分比**不可加总或相减**。交付方案见 [容器使用状态页专项规划](./container-usage-plan.md)，基础验收见 M16–M19。可调刷新、列名排序、表格与图表、筛选及勾选已实现并纳入 M20–M25。

## 采集平台和部署方式

| 部署方式 | 采集位置 | 支持口径 |
|----------|----------|----------|
| Linux Docker Engine，本地 Socket | 现有 Whalefleet 容器内的采集服务 | 采集本机五类指标，归入原 Socket 主机条目，无需 Agent |
| Linux Docker Engine，Agent 直连 / Edge | 运行在被管主机上的 Agent | 两种模式共用采样契约。直连由平台拉取，Edge 由 Agent 上报 |
| WSL2 发行版内独立安装 Docker Engine | 在同一发行版运行 Engine 和采集服务，复用 Linux 采集方法 | **待实测**。通过后标明「WSL2 Linux 环境」，指标口径限于该 Linux 环境 |
| 远程 TCP、Windows Docker Desktop、Windows 原生宿主机、macOS | 无本版宿主机采集路径 | 显示对应的缺值原因。已有 Docker 管理及可用的容器指标沿用原能力 |

WSL2 实测须确认 Docker CLI 当前上下文连接的是**该发行版自行运行的 dockerd**。从 WSL 终端连接 Docker Desktop Engine 属于 Docker Desktop 部署。Windows 路径、Docker Desktop 虚拟机和 WSL 发行版的 Linux 文件系统各自有独立口径，0.19 的帮助页只提供原生 Linux 与独立 WSL2 Engine 的配置步骤。 [Docker Desktop WSL 后端](https://docs.docker.com/desktop/features/wsl/) · [Docker bind mount](https://docs.docker.com/engine/storage/bind-mounts/)

### 代码与数据契约

- 平台新增默认关闭的本地采集后台服务。配置显式指定现有主机名与挂载的本机 Unix socket，只为经主机仓储校验的条目写入数据。主机名称或端点变更时重新核验，失去绑定后停止写入并清理旧状态。远程主机请求只读取自己的数据。
- 平台和 Linux Agent 复用纯解析逻辑，按指标隔离读取与解析失败。采样立即开始，平台本地采样建议每 15 秒一次，Agent 沿用现有调度。沿用共享的主机指标仓储和按主机授权的业务 API。短历史、过期判定和清理独立于 Prometheus 导出开关 `Metrics:Enabled`。
- 业务 API 保留 `available`、`lastSeenAt`、`current`、`history` 的兼容语义，新增采集来源、采集范围及逐项状态。可选字段表示部分采集或旧 Agent 能力。直连与 Edge 共用契约，升级前后的 Agent 和平台按兼容矩阵验证。返回原因码和渲染所需的有限信息，内部错误和部署细节留在服务端日志。
- Prometheus 继续按已登记的 `whalefleet_node_*`、`node_*`、`container_*` 分族。新增文件系统容量与网络累计计数接入指标登记和标签白名单，Grafana 通过累计量计算网速。验证主机断采、解绑和接口变化后的序列清理。继续控制标签基数，限制接口、文件系统标签的取值范围。

### 性能字段与口径

| 指标 | 数据源与计算 | 展示 |
|------|------------|------|
| CPU | 宿主 Linux 的 `/proc/stat`。相邻样本按 CPU 累计时间求整机使用率；guest 单独一族且不从 user/nice 扣减（与 node_exporter 口径一致） | 页脚、概览、状态页趋势 |
| 内存 | `/proc/meminfo` 的 `MemTotal` 与 `MemAvailable`，已用量为两者之差 | 页脚百分比，概览与状态页提供已用量 / 总量 |
| 负载 | `/proc/loadavg` 的 1 / 5 / 15 分钟负载。解析失败返回缺值 | 页脚突出 1 分钟，概览显示摘要，状态页保留三条曲线 |
| 磁盘使用率 | 测量 Docker 数据根目录所在的文件系统。使用可用空间与已用空间计算占比，对照宿主机 `df -P`。Docker 数据根目录以引擎 `/info` 核对 | 页脚百分比，状态页显示趋势及采集文件系统。现有 Docker 镜像、容器、卷和构建缓存用量区单独保留 |
| 网络下行 / 上行 | 读取宿主机网络命名空间的网卡累计收发字节。按配置选接口，对相邻同来源、同接口集合的样本求差，再除以实际时间间隔 | 页脚显示 `↓` 和 `↑`，状态页显示双向趋势与接口范围，单位为字节每秒 |

首次采样、计数回退、宿主重启、采集来源或接口集合变化时，区间型指标等待下一对有效样本，历史曲线在缺样区间断开。无流量显示 `0 B/s`。概览提供 CPU、内存、负载、磁盘和网络五张摘要卡。

### Linux / WSL2 的 Docker Compose 配置

先在实际运行 Docker Engine 的 Linux 宿主机或 WSL2 发行版执行：

```bash
docker info --format '{{.DockerRootDir}}'
ip route show default
ip -br link
stat -c '%g' /var/run/docker.sock
```

#### 两种采集方式共用的只读挂载

两份可选 override 都将宿主 `/proc/1/net` **目录**只读挂到 `/run/host-metrics/net`，采集器读取其中的 `dev`。单独绑定 `/proc/1/net/dev` 在原生 Linux 实测中失败。CPU、内存、负载使用容器内的 `/proc/stat`、`/proc/meminfo` 和 `/proc/loadavg`。另一处只读挂载为磁盘探针目录，容器路径为 `/run/host-metrics/disk-probe`。

部署前用 `findmnt -T` 或 `df -P` 核对探针目录和 Docker 数据根目录位于同一文件系统。网卡填写宿主上的实际接口名。bond 环境只选聚合接口，以免重复统计。示例要求挂载源目录已经存在，可先运行 `docker compose config` 核对合并后的编排和环境变量。

#### 平台本地 Socket

在 `deployments/.env` 设置 `HOST_METRICS_DISK_PROBE`，并填入实际的 `HOST_METRICS_DOCKER_ROOT` 以便与引擎 `/info` 核对。目标主机名和容器内 Socket 路径分别用 `HOST_METRICS_HOST_NAME`、`HOST_METRICS_SOCKET` 配置，默认是 `local` 和 `/var/run/docker.sock`。需要指定网卡时设置 `HOST_METRICS_NIC`。变量示例见 [部署环境变量](../../deployments/.env.example)。

平台 override 只适用于 `direct` 服务，采集器会校验条目类型与期望的本地 Unix Socket 端点。`proxy` 服务通过 TCP 连接 Socket Proxy，宿主指标使用下文的 Agent 方式。Rootless 环境要使用实际的 Socket 路径和数据目录，并单独核对挂载权限与网卡可见性。

在 `deployments/` 执行：

```bash
docker compose -f docker-compose.yml -f docker-compose.host-metrics.example.yml up -d direct
```

[平台本地采集 override](../../deployments/docker-compose.host-metrics.example.yml)

#### 通过 Makefile 启动本地采集

仓库根的 `Makefile` 提供了 `make docker-up-metrics`，把上述步骤收敛成一条命令：叠加同一份 override、构建镜像、启动 `direct` 服务并等待健康检查。

```bash
make docker-up-metrics
```

它比手动组合 compose 多做三件事：

- **推导并校验磁盘探针目录**：未配置 `HOST_METRICS_DISK_PROBE` 时自动选取一个与 Docker 数据根目录同一文件系统、且当前用户可写的目录；已配置但目录不存在或跨文件系统时直接报错退出，不让容器带着错误口径起来。探针目录必须与 Docker 数据根目录同文件系统——磁盘使用率走 `statvfs`，跨文件系统时界面给出的是另一个盘的数字。
- **把采集参数注入 compose**：预检与 compose 在同一个 shell 内执行，预检导出的 `HOST_METRICS_*` 直接被 compose 插值使用，避免「预检通过但实际挂载的是另一个目录」。
- **只支持 direct 模式**：proxy 模式下平台不在那台宿主机上，采到的「宿主视角」实际来自代理容器所在的宿主机，口径对不上；该场景改用 Agent。

`make host-metrics-check` 只跑预检、不启动容器，用于确认当前机器能否采集。采集参数仍可在 `deployments/.env` 的 `HOST_METRICS_*` 中配置，优先级为命令行／进程环境变量 > `deployments/.env` > 自动推导。

> ⚠️ `make docker-up`（不带 `metrics`）起的是**不采集**的本地模式。采集的开关与只读挂载都在那份**可选 override** 里，基础编排不含它——这是刻意的：compose 会自动加载同目录的 `docker-compose.override.yml`，入库即改变所有用户的默认启动行为，且其中的 bind mount 源路径在别人机器上通常不存在，会导致 compose 直接报错、一个容器都起不来。

#### Agent 直连与 Edge

在 Agent 所在的 Docker 宿主机设置 `AGENT_DISK_PROBE`，需要指定网卡时设置 `AGENT_NIC`。基础 Agent 编排提供 CPU、内存和负载。显式叠加 override 后提供磁盘和网络采集所需的只读挂载。直连准备凭据和 TLS 证书，Edge 准备配对码，并使用 Agent 信任证书的 HTTPS 平台地址。沿用 [Agent 部署与验收](../v0.17.0-agent-design.md#部署与验收) 中的配对流程。

在 `deployments/` 选择当前连接方式启动：

```bash
# 直连
docker compose -f docker-compose.agent.yml -f docker-compose.agent.host-metrics.example.yml up -d direct

# Edge
docker compose -f docker-compose.agent.yml -f docker-compose.agent.host-metrics.example.yml up -d edge
```

启动后回主机「状态」页核对数据。Edge 主机可通过「连接」唤醒，待首次采样后查看。缺值时按页面原因排查挂载、探针权限和网卡配置。

[Agent 指标采集 override](../../deployments/docker-compose.agent.host-metrics.example.yml)

[Compose 挂载语法](https://docs.docker.com/reference/compose-file/services/#volumes) · [Docker Rootless 路径](https://docs.docker.com/engine/security/rootless/tips/)

## 界面、缺值和配置帮助

- 页脚把连接图标、主机名、Docker 版本和五类性能读数保持在视口中央，右侧保留更新时间和趋势入口。三处界面复用当前主机的同一条查询链，切主机后丢弃迟到响应。桌面继续显示固定页脚，窄屏从概览及状态页查看。
- 缺值位置显示 `—`。鼠标悬停、键盘聚焦或触屏点按可查看逐项说明。有配置动作时，使用可交互浮层承载「打开配置帮助 ↗」，允许用户移入浮层点击链接。链接在新标签页打开站内帮助，定位到平台、模式和指标章节。状态页同时提供可见的配置入口。帮助随应用部署，在**现有支持的部署形态**（根路径部署、根路径反代）下可打开。
  > ⚠️ **「反代子路径」不是现有部署形态**（2026-12-08 核实）：全仓只有本句提到子路径，`examples/reverse-proxy/` 的 nginx / traefik 配置**全部是 `location /`**（根路径），且前端 `vite.config.ts` **没有 `base` 配置**、`router/index.ts` 用裸的 `createWebHistory()` ⇒ **子路径下整站深链都打不开**，不是帮助页独有的缺口。补 `base` 支持是独立的「整站支持子路径部署」能力，**超出 0.19 范围**（半做——只改前端不改反代模板——反而更危险）。因此 M14 的子路径子项按**现状限制**如实记录，**不假装支持**。
- 帮助页覆盖前置核对、只读 Compose 映射、重建目标服务、回到状态页核对数据，以及无权限或挂错采集对象的排查步骤。Windows Docker Desktop 的章节说明 0.19 支持边界，提示原生 Linux 或独立 WSL2 Engine 路径，并标注 WSL2 实测状态。
- 每项缺值区分关闭采集、缺映射、权限不足、网卡或磁盘路径配置不匹配、旧 Agent 缺能力、平台不支持、等待下一样本、更新中断及请求失败。配置类原因提供帮助链接，等待下一样本只说明等待。更新中断时旧值附最后有效时间，历史显示已有数据与缺失区间。

## 0.19 全版本验收矩阵

下表定义验收条件，已执行的检查与尚缺的证据见 [逐项结论](#逐项结论)。本轮收口优先核对：

- **M19**：轮询恢复已修复，自动测试与浏览器实机均通过（覆盖后台暂停、切回立即刷新及之后两个自动轮询周期）。可调刷新一并按 M20 检查。
- **M16 / M18**：补端点级容器可见性与撤权用例，复核采样上限和订阅失败。截断路径可用较小的配置上限构造，再记录默认 100 的验证范围。
- **M12 / M13 / M14 / M15**：按各自公式完成 Grafana 口径对账，补窄屏与键盘 Tab 覆盖，并记录合入候选提交的回归结果。
- **M06 / M07**：WSL2 独立 Engine 仍待实测。合入评估时确认是否继续保留此兼容性待验项，实机通过后才更新支持声明。Windows Docker Desktop、Windows 原生及 macOS 按本版范围声明记录。

| 编号 | 范围 / 场景 | 通过条件 |
|------|-------------|----------|
| M01 | 平台指标与导出鉴权 | 默认访问 `/metrics` 为 404；开关开启后，缺失或错误令牌返回 401，正确独立 Bearer 令牌返回 Prometheus 文本。开启但未配置令牌时启动失败；SPA 不接管此路径 |
| M02 | 平台指标与标签 | HTTP、Docker 调用、SQLite、客户端池序列可观察；直方图桶、和、计数正确；路由使用模板、404 收口为 `unmatched`，抓取请求自身排除，标签白名单生效 |
| M03 | Linux 本地 Socket，单容器 | 现有主机条目在无 Agent 时收到 CPU、内存、负载、磁盘和双向网速；按宿主机基准校验。禁止把采样写入其他 Socket 条目或远程主机 |
| M04 | Linux Agent 直连 / Edge | 两种模式实际各采一台或分别运行，五类指标通过同一接口且口径相同。断连与恢复后状态正确，Docker 管理行为可回归 |
| M05 | 旧 Agent 与版本兼容 | 旧 Agent 可连接和执行原有管理操作。可用旧字段继续出值，新增字段缺失时有说明，混合版本不因附加字段断开 |
| M06 | WSL2 发行版独立 Docker Engine（待实测） | 记录发行版、WSL 和 Engine 版本；确认使用发行版内 dockerd；复验只读映射、五类指标和界面口径。实测通过后才标为已支持 |
| M07 | Windows Docker Desktop 与其他不支持路径 | Windows Docker Desktop（含 WSL 集成）、macOS、Windows 原生及仅远程 TCP 连接无宿主机数据时给出正确原因。当前 Docker 管理行为按既有契约验证 |
| M08 | 缺映射、权限和采样异常 | 单项禁用、缺挂载、权限拒绝、接口不存在、负载解析失败时其余可用指标继续更新。首样本、真实零、计数回退、时钟异常、重启及接口变化分别得到正确结果 |
| M09 | 按主机授权与生命周期 | 主机指标 API 要求认证及对应主机权限；不存在的主机返回既有错误。采样解绑、改名、删除、断连及过期后按口径清理，平台重启重新积累，历史最多 60 点 |
| M10 | 导出开关与新增主机指标 | 关闭 Prometheus 导出时 UI 仍能采样、查询和清理。开启后新增磁盘容量、网络累计计数可抓取，无伪造零值；解绑、接口变化后的旧序列正确过期 |
| M11 | 容器指标及订阅 | CPU 时间、内存用量/工作集/上限、网络收发总字节、创建时刻均可采；有订阅时出现，停止订阅后清理；标签无容器 ID |
| M12 | Prometheus / Grafana 工件 | 示例 Compose 可启动、target 为 up、数据源与仪表盘自动 provision。基线面板正常，磁盘面板按主机和文件系统展示，网络面板按主机和网卡展示。分别按站内与 Grafana 的公式核对同一来源的原始数据 |
| M13 | 页脚、概览、状态页 | 同一主机取同一批数据。页脚居中、切资源页持续可见，终端和列表末行可见。切主机无串值，趋势缺值断线，桌面亮暗主题与窄屏表现符合设计 |
| M14 | 缺值提示与帮助入口 | 桌面悬停、键盘聚焦、手机点按可读原因。缺 CPU 映射、磁盘或网卡配置可打开新标签页并定位帮助章节；**现有支持的部署形态**（根路径 / 根路径反代）下有效，原页面保留。⚠️ **子路径部署按现状限制记录**——整站当前都不支持子路径（无 `base` 配置），非本项缺口 |
| M15 | 交付回归 | 执行 Release 构建与指标/Agent/权限相关测试、前端 lint/测试/构建、前端类型基线对比；记录实测环境及尚未通过的场景 |
| **M16** | 容器占用聚合端点与授权过滤 | `POST /api/v1/hosts/{hostId}/containers/usage` 返回 `ApiResult` 信封；**无 `container.read` 的容器既不出现在 `containers` 里，也不计入 `runningCount`**；撤权后下一次调用即不再返回。验证未认证、主机不存在、主机不可达和无主机权限所用的 `1100` / `1300` / `1301` / `1501` |
| **M17** | 容器占用口径纪律 | 容器 CPU% 单核 100% 可 >100；`memoryLimit = 0` ⇒ 占比 `null` ⇒ 界面显示 `—`；网络首帧 `null` ⇒ `—`；**不出现**「容器 CPU% 与宿主 CPU% 相减 / 加总」的展示 |
| **M18** | 容器占用覆盖率与截断 | 订阅成功数小于可见运行中容器数时显示覆盖率提示。超过 `Usage:MaxContainersPerHost` 才置 `truncated = true`，`sampledCount` 统计订阅成功的容器 |
| **M19** | 容器占用前端接线 | 状态页两个页签可切换。后台暂停请求，切回时立即刷新，随后至少两个轮询周期自动更新。前端 lint / 测试 / 构建通过，类型基线对比无新增错误 |
| **M20** | 可调刷新 | 默认 15 秒，可切换刷新间隔或暂停，手动刷新可用。切回浏览器标签后按当前档位恢复。 |
| **M21** | 列名排序 | 表头可切升序、降序和默认排序，方向可辨认。有效数值按原始值排序，缺值靠后，排序保留勾选。 |
| **M22** | 表格与图表视图 | 两枚图标可切表格与图表。**6 个指标各画一张图、6 张图同时显示**（宽屏 2 列 × 3 行、窄屏 1 列），**不再有指标切换器**。短时趋势**默认画全部容器**，显示实际历史点并保留缺样断点。 |
| **M23** | 筛选与勾选 | 关键字和标签支持组合筛选，能区分无匹配与采样未覆盖。表格与图表共享勾选，换筛选或主机时清空。权限过滤覆盖快照、趋势及相关计数。 |

## 验收记录（2026-12-09 留档，2026-12-10 文档核对）

### 实测环境

| 项 | 值 |
|----|-----|
| 平台 | MyPC（192.168.199.169），Ubuntu 26.04.1 LTS，x86_64，内核 7.0.0-48-generic |
| Docker | Engine 29.9.3，API 1.56，存储驱动 overlayfs，根目录 `/var/lib/docker` |
| 验收实例 | `wf-v019-verify`（端口 18084，独立数据卷 `wf-v019-data-3`）；Agent 验收编排项目 `wf-agent-test`（端口 8446）；主实例 `whalefleet-direct-1`（端口 30123） |
| 网卡 | `eno2`（宿主口径，容器内名不同） |
| 磁盘口径 | 宿主 `df -P /var/lib/docker` = 55%；采集得 54.57%–54.69%（同一文件系统） |
| Agent | 自签证书（IP SAN）+ 直连凭据；旧 Agent 镜像由 `81369f0` 构建 |
| Prometheus / Grafana | `prom/prometheus:v3.5.0` + `grafana/grafana:12.1.0`（示例编排，端口改 19090 / 13000 避让占用） |

### 验收批次与代码版本

| 范围 | 版本和环境 |
|------|------------|
| M15 宿主指标整轮回归 | `eadd02f` 留档，紧随该轮的代码提交 `ca91e62`，对照基线为 `1ff92bd`。后端测试在 Windows 侧运行，当时无可用 Docker 守护进程。前端结果为该轮宿主指标回归，记录未附产物 SHA |
| M16–M19 容器占用专项 | `f22821e` 留档自动化及前端专项结果，`e20d249` 调整截断契约并补相应测试，`1154826` 留档原生 Linux Docker 及浏览器结果。浏览器使用含新页签的部署，原记录未附镜像或产物 SHA |

以上是两批历史证据。合入候选的全量回归需记录实际被测提交、运行环境及失败集合。

### 逐项结论

| 编号 | 结论 | 证据 |
|------|------|------|
| M01 | **通过** | `METRICS__ENABLED=false` 时 `/metrics` = 404；开启后无令牌 401、错误令牌 401、正确 Bearer 令牌 200；**用户 JWT 401**（采集端点不认用户令牌）；开启但未配 `Metrics__Token` 时进程启动即失败并抛出明确异常 |
| M02 | **部分通过** | 导出文本含 `whalefleet_node_docker_calls_total`（触发 Docker 调用后计数 6）、`whalefleet_node_http_requests_total` 等；标签为 `host` / `device` / `method` / `route` / `status` / `operation` / `name` / `mode` / `le`，共 10 个（`MetricNames` 已登记）。⚠️ 直方图桶与和、404 收口为 `unmatched`、抓取请求自身排除三项由单元测试覆盖，未在实机逐项抓取比对 |
| M03 | **通过** | `POST /api/v1/hosts/local/metrics` 返回 `available:true`、`source:platform-local`、`scope:{diskPath:/run/host-metrics/disk-probe, networkInterfaces:[eno2]}`，五项 `items` 全 `ok`；`disk.usedPercent=54.76` 与宿主 `df` 55% 同口径；`network:[{name:eno2,…}]` 且 rx/tx 速率算出。采样只写入 `local` 条目，未触及其他主机。2026-12-09 复验（statvfs 改用 `IntPtr` 手动 UTF-8 封送后重建镜像）：`source=platform-local`、五项仍全 `ok`、`disk.usedPercent=54.58`、网卡 `eno2` 计数正常 |
| M04 | **通过** | **直连**（`source:agent-direct`）与 **Edge**（`source:agent-edge`）分别各跑一台，五项 `items` 全 `ok`，磁盘口径同为 54.65% / 54.69%，与 M03 同源同值。⚠️ **编排口径变更后（2026-12-09）复验**：Agent 的宿主指标挂载改为**可选 override** `deployments/docker-compose.agent.host-metrics.example.yml`（基础编排 `docker-compose.agent.yml` 不再无条件挂载——否则既有 Agent 部署会因源路径不存在而在 compose 阶段直接失败），按 `docker compose -f docker-compose.agent.yml -f docker-compose.agent.host-metrics.example.yml --profile direct up -d` 起直连 Agent ⇒ `source=agent-direct`、五项全 `ok`、磁盘 54.57%、挂载实测 `rw=false`（只读）、未点名网卡时按默认规则自动选出 `eno2/wlo1/vir-br01/vnet0`（不再误报「找不到目标网卡」）。**Edge 同样用这套编排复验**：`--profile edge` 起 ⇒ `source=agent-edge`、五项全 `ok`、磁盘 54.59%（与平台侧 54.58% 同一文件系统同口径）、网卡同上、挂载实测 `rw=false`。⚠️ Edge 额外需要平台有 **HTTPS 入口**，且 Agent 需信任平台证书（镜像不内置任何自签 CA）：本次用**测试专用**的临时 override 挂合并信任库（`/etc/ssl/certs/ca-certificates.crt`），**不进仓库编排**。Edge 经 `POST /api/v1/agent/enroll`（204）与 `check-in`（200）配对，需 `POST /api/v1/hosts/{id}/agent/connect` 唤醒后才有采样 |
| M05 | **通过** | 旧 Agent（`81369f0` 构建）连接**不断**：CPU / 内存 / 负载三项 `ok`，磁盘与网络标 `missing` + 原因 `agent-too-old`；旧 Agent 的容器列表仍正常返回（total 19） |
| M06 | **环境受限 · 待实测** | 本机 `wsl --list --verbose` 报未安装发行版 ⇒ **无法实测**。方案与帮助页已按「待实测」标注，实测通过前不宣称支持 |
| M07 | **环境受限** | 无 Windows Docker Desktop / macOS / Windows 原生环境 ⇒ 无法实机验证。仅验证了「给出正确缺值原因」这一半：TCP 主机在 mock 与前端逻辑中恒为不可用，界面给 `unsupported-platform` |
| M08 | **部分通过** | ✅ 缺映射 → `not-mounted`；✅ 接口不存在（配 `nosuch0`）→ `interface-missing`，且**其余四项照常更新**（页脚 CPU/内存/负载/磁盘持续刷新）；✅ 权限拒绝 → `permission-denied`（探针目录 `chmod 000`）；✅ 计数回退 / 时钟异常 / 首样本 → `null` 并显示「—」而非 0（`utils/host-metrics.ts` 单测覆盖）。⚠️ 负载解析失败（`parse-failed`）与「单项禁用」未构造实机场景 |
| M09 | **部分通过** | ✅ 无令牌访问 `POST /api/v1/hosts/{id}/metrics` → 401；✅ 不存在的主机 → `code:1001`；✅ 主机删除后采样随之消失（`agent-v019b` 删除后再查 → `1300 Docker 主机不存在`）。⚠️ 「改名」「过期清理」「重启后重新积累」「历史最多 60 点」未逐项实机核对（存储层有对应单测） |
| M10 | **通过** | 主实例 `METRICS__ENABLED=false` 时页脚与概览页**照常有值**（CPU 2.6% / 内存 38.9% / 负载 3.76 / 磁盘 54.6% / 网络 ↓ 57 KiB/s ↑ 1.1 MiB/s）；`MetricsRefreshWorker.PruneHostMetrics` **不受** `Metrics:Enabled` 门控（`WritePoolSize` 才受门控）。开启后 `/metrics` 出现 `node_filesystem_avail_bytes` / `node_filesystem_size_bytes` / `node_network_receive_bytes_total` / `node_network_transmit_bytes_total`，无伪造零值 |
| M11 | **部分通过** | 既有能力未回归（本次未改容器采集链路）；`MetricsExamplesGuardTests` 与既有集成测试通过。⚠️ 订阅期间 / 停订后的导出行为未在本次实机逐项复验 |
| M12 | **部分通过，示例栈已验证** | 示例 Compose 在 `/tmp` 副本配置端口、抓取地址和临时令牌后启动。Prometheus target `whalefleet` 为 **up**，Grafana 12.1.0 自动加载 `whalefleet-overview`，面板数 12 → **14**。Prometheus 查询中磁盘为 56.96%，网卡下行 1189 B/s、上行 10126 B/s。站内磁盘使用 `已用 / (已用 + 可用)`，Grafana 使用 `1 − 可用 / 总量`，文件系统保留块会产生差异。站内网速由同来源、同接口集合的相邻样本差分，Grafana 按网卡用 `rate(...[5m])`。待记录对同一主机的原始采样和导出序列按各自公式复算的结果。 |
| M13 | **部分通过** | ✅ 页脚居中（`grid-cols-[1fr_auto_1fr]`）、切资源页持续可见、末行可见；✅ 概览页五张卡片（CPU / 内存 / 负载 / 磁盘 / 网络）与页脚**同一批数据**；✅ 状态页五张趋势图全部渲染（磁盘 54.7%、网络图例「下行 / 上行」+ 纵轴 `659.2K`）；✅ 切资源页不串值。✅ **亮暗主题已实测**（浏览器实机）：暗色下页脚底色 `rgb(20,26,33)`、亮色下同一页脚与概览五张卡片全部正常渲染（页脚文案 `local · Docker 29.9.3 · CPU 使用率 9.1% · 内存 37.1% · 1 分钟负载 5.17 · 磁盘 53.8% · 网络 ↓2.5 MiB/s ↑747.1 KiB/s`），切回暗色后 `<html class="dark theme-blue">` 恢复正常。⚠️ 窄屏表现仍未核对（内置浏览器面板的视口宽度不可控，无法真正收窄） |
| M14 | **部分通过（修掉一个真缺陷）** | ✅ 缺值项浮层给出原因（「缺值 / 找不到目标网卡」）+「打开配置帮助 ↗」，链接 `href="/help/host-metrics#network" target="_blank" rel="noopener"`；✅ 帮助页 `#network` 锚点定位成功（章节内容、目录、原因对照表齐全）；✅ **「浮层能打开」已在浏览器里复验**（判定口径：`.el-popper` 的 `aria-hidden="false"` 且 `offsetParent !== null`）：**悬停** ✅ 真实鼠标移入页脚「磁盘 53.8%」⇒ `aria-hidden=false`（同批其余四个浮层仍为 `true`），移开鼠标即关闭；**聚焦** ✅ 触发链路成立——真实 focus 事件下浮层打开（document 捕获阶段记到 `WINDOW-FOCUS` + `FOCUS:磁盘 53.8%` 那一帧 `aria-hidden=false`），合成 focus 事件同样能打开（证明 EP 的 focus 监听器确实挂在按钮上、且 `isTriggerType(trigger,'focus')` 命中）；**点按** ✅ 点按能打开（点按 = 悬停 + 聚焦），随后约 150ms 自动关闭，根因是**自动化窗口随即丢失 OS 焦点**⇒ Chromium 对按钮派发 `BLUR` ⇒ EP 的 focus 触发把它关掉，属**环境现象**而非应用缺陷。⚠️ **纯键盘 Tab 路径在本环境无法观测**：内置浏览器面板拿不到 OS 焦点时（`document.hasFocus()===false`）Chromium **不派发 focus 事件**——29 次真实 Tab 只改变 `activeElement`（确实落到了「磁盘 53.8%」按钮），document 捕获阶段一条 focus/blur 都没收到 ⇒ 这一条需在**有焦点的普通浏览器窗口**里复核。✅ 另核对线上产物：服务端 chunk 里确实是 `f=["hover","focus"]` 且以 `trigger:f` 传给 `el-popover`，排除「部署的是修复前的旧产物」这一可能。✅ 原因文案与「打开配置帮助 ↗」链接的存在与取值已确认（`href="/help/host-metrics#network" target="_blank" rel="noopener"`）。⚠️ **发现并修复了一个此前一直被误判为「已验证」的真缺陷**：`trigger="['hover', 'focus']"` 写成静态属性时 Vue **不求值**，EP 拿到的是字符串 `"['hover', 'focus']"`，`isTriggerType` 判定「既非 hover 也非 focus」⇒ **浮层永远打不开**（DOM 里内容齐全但 `display:none`，鼠标悬停 / 键盘聚焦 / 点按全都无反应）。已改为 `:trigger="popoverTriggers"` 并加守卫测试 `tests/status-bar-popover-trigger.spec.ts`（反向验证：改回静态写法即失败）。参考元素是原生 `<button>`（可聚焦 ⇒ 键盘 Tab 与触屏点按都能触发 `focus`） |
| M15 | **部分通过** | 宿主指标回归的 Release 全量构建 0 错误，54 个分析器警告（基线 55，消除了新增文件的 CA2101）。单测 824 通过，指标示例守卫 24/24 通过。Windows 集成测试按「通过／失败／跳过」为 847/19/150、848/18/150、848/18/150，基线两轮为 844/18/150、843/19/150。稳定失败集合逐名相同，主要受缺少 Docker 守护进程影响。Healthz 测试已增加带上限的删除重试以处理文件锁争用，平台备份偶发项也在基线出现。该轮前端 lint、构建通过，57 文件／1437 用例通过，类型错误与基线同为 36 项且集合相同。合入候选需重新记录整轮结果。 |
| **M16** | **部分通过** | 端点集成测试覆盖认证（401）、主机不存在（`1300`）、无主机权限（`1501`）及快照形状。代码通过 `ContainerService.ListAsync` 先过滤容器权限，再将可见运行中容器交给聚合器。实机管理员查询返回 14 个可见运行中容器。**待补端点用例和实机复验**：用具备主机读权限、仅能查看部分容器的账号核对 `containers` 与 `runningCount`，撤权后立即重查。订阅失败的计数覆盖见 M18。 |
| **M17** | **部分通过** | ✅ 单测覆盖「首帧未到 ⇒ 各项为 `null`」「内存未设限（上限 0）⇒ 占比不可算」；✅ 渲染冒烟覆盖「采集中」文案与「—」的区分；✅ **实机**：订阅后第一次调用各项全为 `null`（首帧未到），随后返回真实值；浏览器里容器侧只显示容器自身的 CPU% / 内存 / 网络速率与口径提示，**没有**与宿主 CPU% 相减或加总的展示。⚠️ 「内存未设限（上限 0）」的实机容器未构造（实机容器均设了上限） |
| **M18** | **部分通过** | ✅ 单测覆盖上限截断（`truncated=true` 且 `sampledCount` 正确）与覆盖率提示的计算；✅ mock 复刻了「只采样一部分」的场景；✅ **实机**：14 个容器全部采样成功（`sampledCount = runningCount = 14`、`truncated = false`），界面**不出现**覆盖率不足提示；✅ 「截断」口径已与上限对齐（订阅失败不算截断，由单测钉死）。⚠️ 「超过 100 上限」与「订阅失败导致覆盖不足」两种场景**未实机复验**（实机仅 14 个容器） |
| **M19** | **已修复，自动验证 + 浏览器实机均通过** | 根因：`stores/container-usage.ts` 的 `onVisibilityChange` 在标签隐藏时清掉定时器，切回前台**只补一次请求**而不重建定时器 ⇒ 轮询永不恢复。修复：切回前台时先 `startTimer()` 重建定时器再立即取数。自动验证：`tests/container-usage-store.spec.ts` 用假定时器 + 真实 `visibilitychange` 事件覆盖「隐藏期间 0 请求 → 切回立即 1 次 → 随后两个周期各 1 次」。该轮前端 eslint 通过、**60 文件／1494 用例**通过，类型错误与基线**同为 36 项且逐文件集合完全相同**（归一化路径后 `diff` 0 行差异）。浏览器实机复验已由用户本人已登录会话完成：切回后轮询恢复、连续取数正常；详见「已知限制与后续」。 |
| **M19 同源** | **已修复，自动验证 + 浏览器实机均通过** | ⚠️ **宿主侧有同一处缺陷，M19 只修了容器占用那一侧**：`stores/host-metrics.ts` 的 `onVisibilityChange` 同样「隐藏时清定时器、切回只补一次请求」，而 `start()` 里的 `if (timer === null)` **只在进入主机作用域时**才建链 ⇒ 切回前台后轮询永不恢复。症状即页脚那句「更新中断 · 最后收到 N 秒前」——`now` 时钟仍每 5 秒推进 ⇒ **N 无上限地往上涨**，用户看到「明明刚切回来，却说 150 秒前收到的数据」。修复：抽出幂等的 `startTimer()` / `stopTimer()`，切回前台**先重建定时器再取数**（`startTimer()` 必须幂等，否则 `visibilitychange` 与路由进入各触发一次会变成两条轮询链）。自动验证：新增 `tests/host-metrics-store.spec.ts`（6 条），并**反向验证过**：临时去掉 `startTimer()` 调用即 2 条失败。浏览器实机（原生 Linux Docker，`whalefleet:local`，direct + 采集模式）：实测「可见期 34 秒内 2 次轮询 → 隐藏 → 切回 → 再 34 秒内 2 次轮询」，修复前该数字为 **0**；容器日志中 `POST /api/v1/hosts/local/metrics` 保持 15 秒连续节奏。该轮前端 **66 文件／1575 用例**通过，类型错误与基线**同为 36 项且逐文件集合完全相同**（`diff` 0 行差异）。 |
| **M20** | **已实现，自动验证通过；浏览器实机待复验** | 档位 5／15／30／60 秒 + 暂停，默认 15 秒；档位按用户偏好持久化（`preferences.containerUsageRefreshSeconds`，**`null` = 暂停**，与「非法值回落」严格区分）。自动验证覆盖：默认 15 秒轮询；改档后**立即取数一次**并按新间隔轮询；暂停后 0 自动请求而**手动刷新仍可用**；离开页签停止轮询；档位只影响本页取数节奏，不改共享采样器的采样间隔。 |
| **M21** | **已实现，自动验证通过** | **自绘三态表头**（不用 EP 内建 `sortable="custom"`：它的第三态是「无排序」，与本页的「恢复默认 = CPU 降序」错位，且箭头会与实际顺序对不上）。三态为升序 → 降序 → 恢复默认，箭头 **↑／↓／⇅** 与实际顺序一致。缺值在**升序与降序下都排在有效值之后**；并列按容器名 → 容器 ID 稳定排序；容器名／镜像／状态／采样时刻也参与排序（时间按原始时刻而非显示字符串）。DOM 测试 `tests/container-usage-panel.spec.ts` 覆盖三态循环与箭头一致性，纯函数测试覆盖缺值靠后与稳定并列。 |
| **M22** | **已实现，自动验证通过；canvas 渲染未进单测** | 两枚常驻图标切换表格／图表（默认表格），图表内切「当前／趋势」；**指标切换器已取消**——指标共 6 个（CPU／内存／网络收／网络发／**磁盘写／磁盘读**），**每个指标各画一张图、6 张图同时显示**（宽屏 **2 列 × 3 行** `lg:grid-cols-2`、窄屏 **1 列** `grid-cols-1`，见 M24）。当前对比：有勾选时比勾选对象（**保留缺值容器并标注状态**），未勾选时取该指标**有值的前 10**（6 张图各取各的前 10）并显示可比较总数。趋势：**未勾选时默认画全部容器**（服务端按 `Usage:MaxHistoryContainers` 兜底，默认 100，被截断时如实标注），**已勾选时以选区为准**（点名优先）；单点画点、**缺样断线**（`connectNulls: false`），横轴为实际采样时刻。图表组件**懒加载**：ECharts 的 canvas 渲染器是 515 KB，静态引入会让**打开主机状态页就下载这 515 KB** ⇒ 已用 `defineAsyncComponent` 拆出，状态页主 chunk 由 54.8 KB 降到 30.2 KB。⚠️ jsdom **没有 canvas**，ECharts 在单元测试里会在 zrender 抛未处理的 Promise 拒绝 ⇒ 图表 canvas 本身**不在单测覆盖内**（测试中桩掉 ECharts），画面效果待浏览器实机复验。 |
| **M23** | **已实现，实机契约验证通过** | 关键字 + Docker 标签**组合筛选走服务端**，与容器列表**同一套匹配语义**（复用 `ContainerService.ApplySearch`）；**筛选只收敛展示范围**，采样范围不变 ⇒ 换筛选不会让共享采样名额来回分配。区分「无匹配」与「采样未覆盖」：界面用**响应行数**与 `matchedRunningCount` 比较。行勾选、表头全选（含半选）与图表多选**共享同一份选区**；换主机或换筛选清空；短暂请求失败保留选区。**实机**（真实 Docker 主机，13 个运行中容器）：`search` 命中 1 个 ⇒ `containers=1 / matchedRunningCount=1 / runningCount=13 / sampledCount=13`；无匹配 ⇒ `matchedRunningCount=0` 而 `runningCount=13`；不存在的标签 ⇒ 同样 0；请求**不在当前结果里**的容器短历史 ⇒ `history` 为 **0 组**（授权边界）。DOM 测试覆盖表格勾选写入共享选区、切换视图后选区仍在。 |

| **M24** | **已实现，自动验证通过；宽屏与窄屏均已实机复验（新布局见 M25）** | **① 刷新时图表抖动**：三个来源逐个消除——趋势图由类目轴改**时间轴**（每个点按自己的时刻定位，不再随「采样时刻并集」整体位移）；条形图**记住上次的次序**（同一批容器不再因数值微动而换位，新出现的容器接在后面）；`setOption` 改**合并更新**（`replaceMerge` 整组组件，只在切换图表模式时整体重建）；轮询时**不再闪加载遮罩**（只在「还没有数据」时显示）。另加**客户端累积历史**（`mergeUsageHistory`，上限 300 点）——服务端环形缓冲只有 60 点而默认刷新档位是 15 秒，不累积的话每次刷新窗口的四分之一就换了，曲线每 15 秒整体滑一截。**② 趋势图默认画全部容器**：未勾选时发 `historyAllContainers: true`（服务端按 `Usage:MaxHistoryContainers` 兜底，默认 100，可配置），**不再提示「需选择容器」**；已勾选时以选区为准（**点名优先**）。**③ 6 个指标各一张图、6 张图同时显示**：CPU／内存／网络收／网络发／**磁盘写／磁盘读**，宽屏 **2 列 × 3 行**（`lg:grid-cols-2`）、窄屏 **1 列**（`grid-cols-1`），**指标切换器取消**（原来的 4 个文字按钮与 6 枚图标网格一并去掉）；每张图有自己的标题与单位，图例改 `type: 'scroll'`（十几个容器名会把图例区撑成好几行）；磁盘指标由 Docker 的 `blkio_stats.io_service_bytes_recursive`（`Read`/`Write` 方向，**op 大小写不敏感**）相邻两帧相减得到，首帧与守护进程未给 blkio 时为 `null`（**不可采集 ≠ 0**）。**实机**（真实 Docker 主机，13 个运行中容器）：趋势图默认画出 **13 条曲线**、图例 13 项、横轴为真实时刻（14:43:40 → 14:44:20）；条形图跨一次 15 秒刷新后**次序完全不变**（wf-usage-check-019 由 0.2%→0.6%、portainer 由 0.0%→0.1%，均未引起换位）；轮询期间**无加载遮罩**（`.el-loading-mask` 计数 0）；响应体含 `diskReadBytesPerSecond`／`diskWriteBytesPerSecond` 与 `historyTruncated`，`history` 分组数 13（= 全部容器），客户端累积后单容器样本数 46。窄屏表现已由 headless Chrome CDP 按 390×844 视口复验，见 M25。 |
| **M25** | **已实现，自动验证通过；宽屏与窄屏均已实机复验** | **呈现层重设计**（纯前端，取数契约未变）。**① 卡片外壳**：6 张图各自成卡——卡头是指标名与**峰值**（该指标在比较对象里的**最大值**，不是总和：容器 CPU% 单核 100% 可 >100%，求和出来的数没人能解释），卡底是逐卡说明（「前 10／共 37」）。**② 坐标轴按单位格式化**：内存轴给 `0 B / 47.7 MiB / 95.4 MiB`，网络与磁盘给 `KiB/s`／`MiB/s`（改造前是原始字节数 `50,000,000`，窄屏上刻度互相压字糊成一团）；CPU 轴取整（刻度是尺子，不是一位小数）；刻度用 `hideOverlap` 让 ECharts 自己丢掉放不下的那些。**③ 配色**：新增 `utils/chart-palette.ts`，14 色分类色板（明暗两套），**按容器 ID 首次出现顺序占槽位、槽位不回收** ⇒ 同一容器在任何一张图、任何一次刷新里颜色不变，13 个容器不重色；线型（实线／虚线／点线）是第二通道。⚠️ 改造前的 6 组色**取自 CSS 变量的 RGB 通道三元组**（`64 158 255`）——那不是合法的 CSS 颜色 ⇒ zrender 解析失败，趋势图所有曲线被画成同一种浅灰（基线截图可见），本轮一并修掉。**④ 刷新动画**：两处 `animation: false` 改为开启（首次 300ms／更新 600ms／`cubicOut`），**前提是每个 series 带稳定 `id`（容器 ID）并走合并更新**——ECharts 的数据过渡动画是在同一个 series 模型上做的（`echarts/lib/model/Global.js` 的 `mappingById` 会把带相同 `id` 的 series 映射回原模型），series 一被重建就没有「旧值 → 新值」可插值。重建只发生在「形状变了」（模式切换／容器启停／数据点变短），其余一律合并 ⇒ 值变了走插值、容器变了才整体重建（避免旧 series 残留）。DOM 层另有概览数字 rAF 滚动与「值变了」的卡片高亮脉冲；`prefers-reduced-motion: reduce` 时全部关闭。**⑤ 头部两行**：行 1 是图标 + 标题 + 口径 tooltip + 三个读数芯片（运行中／已采样／覆盖率，**覆盖率 < 100% 时告警态**）+ 最近更新（呼吸圆点）+ 视图切换；行 2 是筛选 + 刷新档位 + 手动刷新。**删掉「刷新频率」文字标签**（它被 flex 压成竖排单字「刷／新／频／率」），改用 `i-carbon-time` 图标 + tooltip；读数从正文里的灰字升格成芯片。**实机复核**（mock 模式 + headless Chrome CDP 截图）：宽屏 1440×900 与窄屏 390×844 两套画面均已复验——窄屏 **1 列 × 6 行**、内存轴刻度为 `95.4 MiB / 190.7 MiB` 不再压字；头部 1440px 下**无竖排文字**、两个筛选框与刷新控件同处一行（实测 224px／192px／96px，同一 y 坐标）。⚠️ `el-input` / `el-select` 的宽度工具类必须写 `!w-*`：Element Plus 把它们的宽度写死成 `var(--el-input-width)`（`100%`），同特异度下 EP 赢，工具类会被吃掉（与 `ContainersView.vue` 里 `!w-40` 的坑同源）。 |

### 已知限制与后续

- **WSL2（M06）未实测**：本机无 WSL 发行版。帮助页与文档均标注「待实测」，实测前不宣称支持。
- **Windows / macOS（M07）未实测**：仅验证了原因码正确性。
- **M02 / M08 / M09 / M11 / M13 为部分通过**：未逐项实机复验的场景已在上表逐条标注，不以单元测试代替实机结论。
- **M14 的纯键盘 Tab 路径未能在内置浏览器里观测**：内置面板拿不到 OS 焦点时 Chromium 不派发 focus 事件（29 次真实 Tab 只改变 `activeElement`），该条需在有焦点的普通浏览器窗口复核。悬停与聚焦（含点按）的触发链路本身已实测成立，且已确认线上产物带的是修复后的 `["hover","focus"]` 数组。
- **M12 的示例栈跑的是 `/tmp` 副本**（改端口与抓取地址以避让本机占用），仓库中的示例本身是占位配置。
- **主实例会话被平台自身的令牌重放保护撤销**（审计 `auth.refresh.replayed`，2026-12-08 18:38 撤销 4 条会话）：多标签页并发刷新触发重放检测，与本次改动无关。
- **容器占用增强（M19–M25）的浏览器实机复验已完成**（沿用用户本人已登录的会话，Agent 未代填密码）：
  趋势图默认 13 条曲线、条形次序跨刷新不变、轮询不闪遮罩、六图并排与窄屏布局均已复验通过（详见 M24、M25）。
- **图表 canvas 不在单元测试覆盖内**：jsdom 没有 canvas，ECharts 会在 zrender 抛
  `Cannot set properties of null (setting 'dpr')`（**未处理的 Promise 拒绝**），
  会把整个测试文件判为「有错误」。因此图表相关用例一律桩掉 `echarts/core`，
  只验接线不验画面。

## 集成

实现顺序与技术决策见 [指标实施记录](./metrics-implementation-plan.md)。
本页记录 `feat/v0.19.0` 的修订与验收结论。已合入 `dev`（`d4a93c8`）；合入评估以实际被测提交、验收矩阵及平台支持口径为依据。
