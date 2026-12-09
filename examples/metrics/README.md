# ============================================================================
# Whalefleet —— 性能监控示例（Prometheus + Grafana）
# ============================================================================
#
# 本目录给出**可直接跑起来**的一套监控链路，以及仪表盘定义。
#
#   prometheus.yml                 采集配置（抓 Whalefleet 的 /metrics）
#   docker-compose.yml             Prometheus + Grafana 一键起
#   grafana/provisioning/**         Grafana 的数据源、仪表盘自动装载与仪表盘 JSON（14 个面板）
#
# ## 采集端点默认是关闭的
#
# `/metrics` **默认不注册**——访问得到 404，而不是「一个永远返回空数据的端点」。
#
# 为什么要默认关闭：指标端点会暴露**主机名、容器名、镜像名**。
# 这不是秘密，但它是一张「你这台机器上跑了什么」的地图。
# 默认打开等于让任何能访问到端口的人（而不只是管理员）都能拿到这张地图。
#
# 开启方式（两个都要）：
#
#   Metrics__Enabled=true
#   Metrics__Token=<一串足够长的随机字符>
#
# 开启却没配令牌 ⇒ **启动直接失败**。
# 这不是较真：一个没有令牌的公开端点，等于把所有主机名与容器名公开在互联网上；
# 而「悄悄返回一个永远 401 的端点」会让人以为是自己配错了令牌，反复排查很久。
#
# ## 令牌为什么独立于用户 JWT
#
# 采集器不是用户。它不需要登录、不需要角色、不需要读任何业务数据。
# 让 Prometheus 持有一个管理员账号的 JWT，等于把「最高权限」发给了采集端，
# 而且这个 JWT 还会过期——过期后监控悄悄失灵，通常要等到有人看面板才发现。
#
# 指标令牌是**无状态、可轮换、只读**的：拿到它只能读指标文本，
# 碰不到任何业务接口。
#
# ## 三族指标，别把名字记混
#
# | 指标族 | 谁产生的 | 用途 |
# |--------|----------|------|
# | `whalefleet_node_*` | 平台自身 | 请求量、Docker 调用、数据库延迟 |
# | `node_*` | 被管主机 | CPU、负载、内存、**磁盘容量**、**网卡收发字节**（node_exporter 原名） |
# | `container_*` | 被管主机上的容器 | 内存、CPU、网络（cAdvisor 原名） |
#
# `node_*` 与 `container_*` **刻意照抄** node_exporter 与 cAdvisor 的原名：
# 现成的 Grafana 面板与告警规则是按这些名字写的，改名等于让外部资产全部作废。
#
# 平台自己采集宿主机指标并以 `node_*` 暴露，所以**不必**在被管主机上装 node_exporter。
# 装了也不冲突——那只是多一路来源，`prometheus.yml` 里给了可选的 `node` job。
#
# ## 被管主机指标是怎么来的（为什么心跳协议没变）
#
# 宿主机指标走**既有的 Agent 通道**，没有新增协议、没有改心跳结构：
#
#   * Edge 模式：Agent 每 15 秒主动 `ReportHostMetrics` 推一份采样；
#   * Direct 模式：平台在心跳循环里调 `GetHostMetrics` 拉一份。
#
# 为什么不让 Agent 每 15 秒**新建**一条连接：Agent 的连接是长连接，
# 心跳协议里已经有「还活着」这个语义，再叠一条平行连接只会让连接数翻倍、
# 让「掉线」这件事出现两个互相矛盾的信号。
#
# 老版本 Agent 没有 `GetHostMetrics` 这个方法。平台调用它时拿到的是
# HubException——**这必须被单独吞掉**：异常一旦逃出心跳循环，
# 直连连接会被拆掉，**所有存量 Agent 会一起下线**。
# 症状是「升级平台之后，全部 Agent 同时掉线」，而不是「新 Agent 连不上」。
#
# ## 容器指标只统计「有人看着」的容器
#
# `container_*` 来自既有的订阅式采样通道：**有订阅才有序列**。
# 没人在看的容器不会出现在指标里。
#
# 这是有意的取舍：全量采集要平台主动去问守护进程，成本随容器数线性增长；
# 而「指标量与真正被观察的容器成正比」让指标既能覆盖现场，又不会随时间无限膨胀。
#
# 容器停止后序列会被**移除**——留着旧序列的话，Prometheus 永远收不到 stale marker，
# 面板上会一直显示一个已经不在的容器。
#
# ## 宿主机磁盘与网络指标（0.19 新增）
#
# 平台自己采集并以 `node_*` 原名暴露的四条新指标：
#
# | 指标 | 类型 | 含义 |
# |------|------|------|
# | `node_filesystem_size_bytes` | Gauge | 被测文件系统的总容量 |
# | `node_filesystem_avail_bytes` | Gauge | 被测文件系统的**非特权用户可用**空间 |
# | `node_network_receive_bytes_total` | Counter | 网卡累计接收字节 |
# | `node_network_transmit_bytes_total` | Counter | 网卡累计发送字节 |
#
# 这四条与 `whalefleet_node_*`（平台自身）**不是一回事**，来源也不同：
#
#   * `whalefleet_node_*` 是平台**自己**的埋点（HTTP 请求、Docker 调用、数据库延迟）；
#   * `node_filesystem_*` / `node_network_*` 是**被管主机**的资源数据，
#     由平台从 Agent 上报或从平台本地采集拿到，再以 node_exporter 原名暴露。
#
# 因此平台侧**不必**在被管主机上装 node_exporter 就能看到磁盘与网速。
#
# ### `device` 标签的含义
#
# 四条指标都带 `device` 标签，但它的值有两种含义，**看指标族区分**：
#
#   * `node_filesystem_*` 的 `device` = **被测文件系统的探测路径**
#     （配置里的磁盘探针目录，默认 `/run/host-metrics/disk-probe`）——
#     它标识的是「量的是哪个文件系统」，同一文件系统上的任意路径都能拿来探测；
#   * `node_network_*` 的 `device` = **网卡名**（如 `eth0` / `bond0`）。
#
# 沿用 node_exporter 的原名与语义，是为了现成的 Grafana 面板与告警规则能直接复用。
# 标签值的基数由「一台主机上被采集的网卡与文件系统个数」决定，是有界的——
# **不要**把它换成容器 ID 或原始路径这类高基数标签。
#
# ### 这四条指标与 `Metrics__Enabled` 无关
#
# ⚠️ **站内采集、查询、过期清理始终执行**：`Metrics__Enabled` 只决定
# `GET /metrics` **端点是否对外暴露**（关闭时该端点根本不注册 ⇒ 404）。
#
#   * 被管主机的采样照常上报、平台本地的采集照常进行；
#   * `POST /api/v1/hosts/{hostId}/metrics` 照常返回磁盘与网络数据；
#   * 长时间没上报的主机，其序列照常被清理（否则 Prometheus 会一直看到一个已下线的机器）。
#
# 换句话说：关掉导出只是「不给采集器看」，**不会**让站内界面跟着没数据。
# 但 Prometheus 要抓这四条指标，`/metrics` 端点就得开着——
# 端点 404 时抓不到的不是「这四条指标」，是**整个平台指标**。
#
# 平台**本地**采集（无 Agent 的本地 Socket 主机）另有一个独立开关：
#
#   LocalHostMetrics__Enabled=true
#
# 它默认关闭，且与 `Metrics__Enabled` 无关：要的是「平台自己去读宿主视角的 `/proc`」，
# 部署时要挂上宿主 `/proc/1/net/dev` 与磁盘探针目录的只读映射。
# 走 Agent 的主机不需要它——Agent 自己会采集并上报。
#
# ### 使用率口径的一点差异
#
# 仪表盘的磁盘使用率算的是 `100 × (1 − avail / size)`，而接口返回的 `usedPercent`
# 算的是 `已用 / (已用 + 可用)`（与 `df` 同口径）。两者相差一个「保留块」，
# 所以两个数字不会完全相等——这是口径差异，不是 bug。
#
# ## 快速起一套
#
#   docker compose -f examples/metrics/docker-compose.yml up -d
#
# 打开 http://localhost:3000 （Grafana，默认 admin / admin，登录后请改密码）。
# 仪表盘会由 provisioning 自动装载到 `Whalefleet` 文件夹。
#
# ⚠️ 这是一套**示例**编排，面向验证链路：Prometheus 与 Grafana 都没有持久化卷的加固，
# Grafana 默认口令是 admin/admin，采集目标写的是占位地址。
# 生产环境请改成真实地址、配好 TLS 与令牌，并加上持久化。
#
# ## 手动导入仪表盘
#
# Grafana → Dashboards → New → Import → Upload JSON file → 选
# `grafana/provisioning/dashboards/grafana-dashboard.json`。导入时会让你选 Prometheus 数据源。
#
# ⚠️ 仪表盘 JSON **就放在 Grafana 的装载目录里**（`grafana/provisioning/dashboards/`），
# 所以用上面的 compose 起栈时它会被自动装载，不需要手动导入。
# 不要改成把 JSON 单独挂到 `/etc/grafana/provisioning/dashboards/` 下面——
# 那个目录来自只读挂载，OCI 运行时没法在只读文件系统里创建挂载点，容器会直接起不来。
#
# 仪表盘用了三个模板变量：
#
# | 变量 | 取值来源 | 作用 |
# |------|----------|------|
# | `DS_PROMETHEUS` | Grafana 数据源类型 | 选数据源 |
# | `host` | `label_values(node_load1, host)` | 按主机过滤 |
# | `container` | `label_values(container_memory_working_set_bytes, name)` | 按容器过滤 |
#
# ## 令牌怎么写进 Prometheus 配置
#
#   authorization:
#     type: Bearer
#     credentials: <与 Metrics__Token 完全一致的值>
#
# ⚠️ 这份文件会被 Prometheus 明文读取。**不要把真实令牌提交进版本库**——
# 生产环境请用 `credentials_file`，或在部署时用环境变量注入
# （`credentials` 支持 `${METRICS_TOKEN}` 之类的插值）。
#
# ## 令牌只走 HTTPS
#
# 指标令牌是明文 Bearer。走明文 HTTP 时，令牌等同于「谁能连到端口，谁就能读全部指标」。
# 反代终止 TLS 的部署方式见 `examples/reverse-proxy/`。
#
# ## 验证清单
#
#   1. `curl -s -H "Authorization: Bearer $TOKEN" https://你的地址/metrics | head`
#      能看到 `# HELP whalefleet_node_http_requests_total ...`
#   2. 不带令牌再访问一次 ⇒ 401（且响应是 `text/plain`，不是 JSON）
#   3. Prometheus Targets 页面里 whalefleet 这个 job 是 **UP**
#   4. Grafana 面板「HTTP 请求速率」在有请求时**不为空**
#   5. 触发一次失败请求（如访问不存在的接口）⇒ 「HTTP 错误率」面板能反映出来
#
# ## 面板与指标对照
#
# | 面板 | 指标 |
# |------|------|
# | HTTP 请求速率 | `whalefleet_node_http_requests_total` |
# | HTTP 错误率（5xx） | 同上（按 `status` 标签筛 `5..`） |
# | HTTP 延迟 P95 | `whalefleet_node_http_request_duration_seconds_bucket` |
# | Docker 调用速率 / 失败率 | `whalefleet_node_docker_calls_total` / `whalefleet_node_docker_call_failures_total` |
# | 数据库查询延迟 P95 | `whalefleet_node_db_query_duration_seconds_bucket` |
# | 主机 CPU 使用率 | `node_cpu_seconds_total`（`mode="idle"`） |
# | 主机内存使用率 | `node_memory_MemAvailable_bytes` / `node_memory_MemTotal_bytes` |
# | 主机平均负载 | `node_load1` |
# | 主机磁盘使用率 | `node_filesystem_size_bytes` / `node_filesystem_avail_bytes`（按 `device` 分组） |
# | 主机网络速率（双向） | `node_network_receive_bytes_total` / `node_network_transmit_bytes_total`（`rate()` 求速率） |
# | 容器内存工作集 | `container_memory_working_set_bytes` |
# | 容器 CPU 使用（核） | `container_cpu_usage_seconds_total` |
# | 容器网络吞吐 | `container_network_receive_bytes_total` / `container_network_transmit_bytes_total` |
#
# ## 症状 → 原因
#
# | 症状 | 原因 |
# |------|------|
# | `/metrics` 返回 404 | 端点默认关闭，或 `Metrics__Enabled` 没生效 |
# | `/metrics` 返回 401 | 令牌不对；令牌走**定长比较**，大小写与首尾空格都算错 |
# | 启动直接失败并提示令牌缺失 | 开了 `Metrics__Enabled` 却没给 `Metrics__Token` |
# | 面板全是空，但 Targets 是 UP | 平台刚启动还没被访问过（HTTP 指标要等第一个请求） |
# | 主机面板始终为空 | 被管主机还没上报（Agent 未连接，或不是 Linux 主机） |
# | 容器面板始终为空 | 没有容器被订阅采样（要在详情页开着统计） |
# | 主机 CPU 面板是负数 | `node_cpu_seconds_total` 是**累计量**，必须用 `rate()`，直接取值会得到累计秒 |
# | 主机磁盘 / 网速面板始终为空 | 磁盘探针目录或宿主 `/proc/1/net/dev` 的只读映射没挂（容器里的 `/proc/net/dev` 是容器 netns 的视图，量不到宿主）；Agent 侧则是探针路径配错 |
# | 主机网速面板是 0 而不是空 | 采集端只报了累计值、还没拿到第二份样本⇒平台算不出速率，此时速率是 `null`（不是 0） |
# | 面板全部 No data，但 Prometheus 里查得到数据 | Grafana 访问 Prometheus 被**代理**拦了（容器名 `prometheus` 解析不到）⇒ Grafana 日志里有 `logger=tsdb.prometheus status=502`。compose 里已把 `prometheus` 与 `host.docker.internal` 加进 `NO_PROXY`；自定义编排时别漏 |
#