/**
 * 与后端 docs/api-spec.md 的 ApiResult 契约对齐。
 * 后端返回 { success, code, message, data }；前端 axios 拦截器统一解包。
 */
export interface ApiResult<T = unknown> {
  success: boolean
  code: number
  message: string
  data: T | null
}

export interface ApiError {
  code: number
  message: string
  traceId?: string
  details?: Record<string, unknown>
}

/**
 * 业务错误码。
 *
 * **必须与后端 `Whalefleet.Application.Common.ErrorCodes` 及
 * `docs/api-spec.md` 的「当前已分配的错误码」表逐码一致**（含常量名）。
 *
 * 数值由后端定义，前端只做引用；新增错误码请先改 `api-spec.md`，再同步此处。
 * 禁止按数值分段自行推断含义——同一分段内 HTTP 语义并不统一。
 */
export const ErrorCode = {
  /** 成功 */
  Success: 0,

  // ===== 1000-1099 通用 =====
  /** 参数校验失败 */
  ValidationFailed: 1000,
  /** 资源不存在 */
  NotFound: 1001,
  /** 通用 Docker 操作失败（`DockerApiException`） */
  DockerOperationFailed: 1002,
  /** 操作超时（`TaskCanceledException`） */
  OperationTimeout: 1003,

  // ===== 1100-1199 鉴权与会话 =====
  /** 未认证：Token 缺失或无效 */
  Unauthenticated: 1100,
  /** Token 已过期 */
  TokenExpired: 1101,
  /** Refresh token 已撤销或无效 */
  RefreshTokenRevoked: 1102,
  /** 登录速率限制（5 次/分钟） */
  LoginRateLimited: 1103,
  /** Terminal token 无效或已过期（0.8.0） */
  TerminalTokenInvalid: 1104,
  /** 账号已停用（0.13.0） */
  AccountDisabled: 1108,

  // ===== 1200-1299 用户管理 =====
  /** 用户名已存在 */
  UsernameAlreadyExists: 1200,
  /** 用户不存在 */
  UserNotFound: 1201,
  /** 密码强度不满足要求 */
  WeakPassword: 1202,
  /** 团队名已占用（0.13.0） */
  TeamNameAlreadyExists: 1203,
  /** 团队不存在（0.13.0） */
  TeamNotFound: 1204,
  /** 必须先修改密码（0.13.0） */
  PasswordChangeRequired: 1205,

  // ===== 1300-1399 主机管理 =====
  /** 主机不存在 */
  HostNotFound: 1300,
  /** 主机连通性失败 */
  HostUnreachable: 1301,
  /** 主机已停用 */
  HostDisabled: 1302,
  /** 主机名已被占用 */
  HostNameAlreadyExists: 1303,
  /** 分组名已被占用 */
  GroupNameAlreadyExists: 1304,
  /** 分组不存在 */
  GroupNotFound: 1305,
  /** 主机标签不存在（0.6.0） */
  HostTagNotFound: 1306,
  /** 主机标签名已被占用（0.6.0） */
  HostTagNameAlreadyExists: 1307,

  // ===== 1400-1499 资源操作 =====
  /** Docker 资源（容器 / 镜像 / Volume / Network）不存在 */
  DockerResourceNotFound: 1401,
  /** Docker API 调用失败 */
  DockerApiFailed: 1402,
  /** Docker 操作超时 */
  DockerTimeout: 1403,
  /** 资源当前状态不允许该操作（如不带 force 删除运行中的容器） */
  DockerResourceConflict: 1404,

  // ===== 1500-1599 资源权限 =====
  /** 无权限访问此资源 */
  ResourceForbidden: 1500,
  /** 无权限访问此主机 */
  HostForbidden: 1501,
  /** 无权限执行此操作（缺少 write 权限） */
  OperationForbidden: 1502,
  /** 授权记录不存在 */
  PermissionNotFound: 1503,
  /** 角色不存在 */
  RoleNotFound: 1510,
  /** 角色名已存在 */
  RoleNameAlreadyExists: 1511,
  /** 角色仍有分配在使用，不能删除 */
  RoleInUse: 1512,
  /** 内置角色不可修改（权限集或名称） */
  RoleProtected: 1513,
  /** 权限名不在内置目录里 */
  PermissionUnknown: 1514,
  /** 角色分配不存在 */
  RoleAssignmentNotFound: 1515,
  /** 团队角色分配不存在（0.13.0） */
  TeamRoleAssignmentNotFound: 1516,

  // ===== 1800-1899 仓库与镜像构建 / 推送 =====
  /** 仓库配置不存在 */
  RepositoryNotFound: 1800,
  /** 仓库别名已被占用 */
  RepositoryNameAlreadyExists: 1801,
  /** 仓库服务地址已被占用 */
  RepositoryAddressAlreadyExists: 1802,
  /** 未登记该地址的仓库凭据 */
  RepositoryCredentialMissing: 1803,
  /** 仓库拒绝了该凭据 */
  RepositoryAuthFailed: 1804,
  /** 仓库不可达 */
  RepositoryUnreachable: 1805,
  /** 镜像构建失败 */
  ImageBuildFailed: 1806,
  /** 镜像推送失败 */
  ImagePushFailed: 1807,

  // ===== 1900-1999 Compose 项目 =====
  /** Compose 项目不存在 */
  ComposeNotFound: 1900,
  /** Compose 项目部署 / 更新失败 */
  ComposeDeployFailed: 1901,
  /** Compose 项目名称已被占用 */
  ComposeNameAlreadyExists: 1902,
  /** 该 Compose 项目不是本平台部署的，无法更新 */
  ComposeNotManaged: 1903,
  /** Compose 文件非法或含暂不支持的字段 */
  ComposeInvalid: 1904,
  /** 该 Compose 项目已有进行中的操作 */
  ComposeOperationInProgress: 1905,
  /** Webhook 令牌无效或已吊销 */
  ComposeWebhookTokenInvalid: 1906,
  /** Webhook 触发过于频繁 */
  ComposeWebhookRateLimited: 1907,

  // ===== 1700-1799 告警与通知 =====
  /** 告警规则不存在 */
  AlertRuleNotFound: 1700,
  /** 告警规则参数非法（阈值顺序 / 取值） */
  AlertRuleInvalid: 1701,
  /** 通知渠道不存在 */
  NotificationChannelNotFound: 1702,
  /** 通知渠道测试失败 */
  NotificationChannelTestFailed: 1703,
  /** 通知不存在 */
  NotificationNotFound: 1704,
  /** 通知渠道名已被占用 */
  NotificationChannelNameAlreadyExists: 1705,

  // ===== 1405-1410 文件传输（0.14.0）=====
  /** 文件路径非法（含 `..` 上跳、NUL 等） */
  InvalidFilePath: 1405,
  /** 文件或目录不存在 */
  FilePathNotFound: 1406,
  /** 上传体积超过上限 */
  UploadTooLarge: 1407,
  /** 下载票据无效或已过期 */
  DownloadTicketInvalid: 1408,
  /** 文件写入已被管理员禁用 */
  FileWriteDisabled: 1409,
  /** 导出任务不存在 */
  TransferJobNotFound: 1410,

  // ===== 1411-1412 镜像自动更新（0.15.0）=====
  /** 镜像自动更新策略不存在 */
  ImageUpdatePolicyNotFound: 1411,
  /** 同一主机上已有该镜像的更新策略 */
  ImageUpdatePolicyAlreadyExists: 1412,

  // ===== 9000-9999 服务器内部错误 =====
  /** 服务器内部错误（未捕获异常） */
  InternalError: 9999
} as const

export type ErrorCodeValue = (typeof ErrorCode)[keyof typeof ErrorCode]

export type AgentHostState = 'unpaired' | 'standby' | 'connecting' | 'connected' | 'offline'
  | 'connectionError' | 'disabled' | 'revocationPending'

export interface AgentHostFields {
  agentMode?: 'direct' | 'edge' | null
  agentState?: AgentHostState | null
  agentVersion?: string | null
  agentLastSeenAt?: string | null
}

/** 主机可见性字段（用于 HostStore） */
export interface HostInfo extends AgentHostFields {
  id: string
  name: string
  type: 'socket' | 'tcp' | 'agent'
  endpoint: string
  enabled: boolean
}

/** 主机连通状态（0.0.8 后端 /api/v1/host/list 返回前为本地占位） */
export type HostStatus = 'online' | 'offline' | 'unknown'

/** 单台主机的资源计数（列表端点不给；由 `getHostOverview()` 提供，未取到或主机离线时缺省） */
export interface HostCounts {
  /** 容器总数（含已停止） */
  containers: number
  /** 镜像总数 */
  images: number
  volumes: number
  networks: number
  /**
   * 运行中的容器数（后端 `/info` 的 `ContainersRunning`）。
   *
   * 与 `containers` 一起构成总览页的「运行 / 总数」——只给总数看不出这台机器是不是
   * 已经「挂了一半容器」。
   */
  containersRunning: number
  /** 已停止的容器数（后端 `/info` 的 `ContainersStopped`） */
  containersStopped: number
  /**
   * 健康检查通过的容器数。
   *
   * ⚠️ 与 `containersUnhealthy` 之和**通常小于** `containers`：绝大多数容器没配健康检查，
   * 「没配」既不是健康也不是不健康。
   */
  containersHealthy: number
  /** 健康检查失败的容器数 */
  containersUnhealthy: number
  /**
   * 镜像层占用的磁盘字节数（后端 `/system/df?type=image` 的 `TotalSize`）。
   *
   * `null` 表示**查不到**（守护进程不支持或调用失败），界面应显示占位符而不是「0」——
   * 0 字节会被读成「这台机器上没有镜像」。
   */
  imagesSizeBytes: number | null
}

/**
 * 主机分组。
 *
 * **是展示信息，不是权限边界**：「谁能操作哪台主机」由 0.1.0 落地的
 * 带作用域角色分配（`user_role_assignments`）回答。
 *
 * `name` 是管理员可改的数据（自定义分组直接展示）；三个内置分组由后端按英文标识种入
 * （`production` / `staging` / `local`），前端用 `host.group.<name>` 取 i18n 文案。
 * 映射见 `utils/group-display.ts`。
 */
export interface HostGroup {
  /** 分组主键（Guid 文本） */
  id: string
  /** 分组名（内置分组为英文标识，自定义分组为管理员输入） */
  name: string
  /** 描述；未填写时 null */
  description: string | null
  /** 排序权重（升序） */
  sortOrder: number
  /** 组内主机数（后端聚合，避免前端自己遍历） */
  hostCount: number
}

/**
 * 主机上的 Docker 版本信息。
 *
 * TODO(0.0.8)：由后端 `IDockerClient.GetVersionAsync()` 填充——
 * 对应 Version / ApiVersion / Os / Arch / GoVersion 五个字段。
 */
export interface HostVersion {
  /** Docker 引擎版本，如 `27.3.1` */
  version?: string
  /** Docker Engine API 版本，如 `1.47` */
  apiVersion?: string
  /** 操作系统，如 `linux` / `windows` */
  os?: string
  /** CPU 架构，如 `x86_64` / `aarch64` */
  arch?: string
  goVersion?: string
}

/**
 * 总览页用的主机视图：在 HostInfo 基础上补充连通状态、资源计数、版本、守护进程信息与标签。
 *
 * ⚠️ **列表端点只给 `status` 与 `tags`**：`counts` / `version` / `daemon` 要每台主机额外调守护进程，
 * 由 `POST /hosts/{hostId}/overview` 单独取（store 的 `loadHostDetails()`）。
 * 尚未取到、主机离线或该台请求失败时，这三个字段缺省（UI 显示「—」）。
 *
 * ⚠️ **没有 `startedAt`（0.6.0 移除）**：Docker Engine API 不提供守护进程启动时刻，
 * 也不提供宿主 boot time（`/info` 的 `SystemTime` 是**当前时间**），旧字段算出来恒为「已运行 0 秒」。
 */
export interface HostOverview extends HostInfo {
  status?: HostStatus
  counts?: HostCounts
  /** Docker 版本信息；离线主机取不到时为 undefined */
  version?: HostVersion
  /** 守护进程静态技术信息；离线或列表接口未取时为 undefined */
  daemon?: HostDaemon
  /** 挂在该主机上的标签（列表与概览都给；没有标签时为空数组） */
  tags?: HostTagRef[]
  /**
   * 预留：Agent 版本。
   *
   * Agent 模式计划于 0.17.0 接入（见 docs/v0.17.0-agent-design.md），当前后端不返回该字段，
   * 因此 UI 在无值时**不渲染任何 Agent 相关元素**。
   */
  /** 所属分组 id；undefined = 未分组 */
  groupId?: string
}

/**
 * 主页标签（管理页用）。
 *
 * **不参与授权**：授权边界只有带作用域的角色分配（分组与标签都不参与）。
 * 标签只用于总览过滤与打标 / 清标。
 */
export interface HostTag {
  /** 标签主键 */
  id: string
  /** 标签名（管理员输入，原样展示） */
  name: string
  /** 描述；未填写时 null */
  description: string | null
  /** 颜色（`#RRGGBB`）；未设置时 null（界面用默认色） */
  color: string | null
  /** 挂了该标签的主机数（后端聚合） */
  hostCount: number
}

/** 挂在某台主机上的标签（列表 / 概览用，不含描述与主机数） */
export interface HostTagRef {
  id: string
  name: string
  color: string | null
}

/** 守护进程已安装的插件（按类别分组） */
export interface HostDaemonPlugins {
  volume: string[]
  network: string[]
  log: string[]
  authorization: string[]
}

/**
 * 守护进程的静态技术信息（来自 `/info`）。
 *
 * ⚠️ `cpuCount` / `memoryBytes` 是**静态上限**，不是当前占用——
 * Docker Engine API 没有宿主机级实时指标端点，界面上不得标成「当前 CPU / 内存」。
 * ⚠️ `httpProxy` / `httpsProxy` 的 userinfo 已被服务端遮蔽。
 */
export interface HostDaemon {
  operatingSystem: string | null
  osVersion: string | null
  osType: string | null
  architecture: string | null
  kernelVersion: string | null
  cpuCount: number
  memoryBytes: number
  storageDriver: string | null
  storageDriverStatus: string[][]
  loggingDriver: string | null
  cgroupDriver: string | null
  cgroupVersion: string | null
  defaultRuntime: string | null
  runtimes: string[]
  initBinary: string | null
  containerdVersion: string | null
  runcVersion: string | null
  initVersion: string | null
  plugins: HostDaemonPlugins
  registryMirrors: string[]
  insecureRegistries: string[]
  indexServerAddress: string | null
  dockerRootDir: string | null
  securityOptions: string[]
  liveRestoreEnabled: boolean
  firewallBackend: string | null
  cdiSpecDirs: string[]
  httpProxy: string | null
  httpsProxy: string | null
  noProxy: string | null
  warnings: string[]
}

/**
 * 主机列表的过滤条件（服务端过滤）。
 *
 * ⚠️ **「未分组」用空串表达**：JSON 分不清「没给 groupId」与「给了 null」，
 * 因此约定「缺失 / null = 不过滤，空串 = 只看未分组」。
 */
export interface HostListFilter {
  /** 分组主键；空串 = 未分组；不传 = 不过滤 */
  groupId?: string
  /** 标签主键列表（任一命中）；空数组 = 不过滤 */
  tagIds?: string[]
  /** 连通状态：online / offline / unknown */
  status?: HostStatus
  /** 名称 / 端点模糊匹配（不区分大小写） */
  search?: string
}

/** 一类资源的磁盘用量汇总 */
export interface DiskUsageBucket {
  totalCount: number | null
  activeCount: number | null
  totalSize: number | null
  reclaimable: number | null
  items: DiskUsageItem[]
}

/** 一条磁盘用量明细 */
export interface DiskUsageItem {
  /** 镜像 ID / 容器 ID / 名 / 构建缓存记录 ID */
  id: string
  /** 可读名称；取不到时 null */
  name: string | null
  /** 占用字节数；守护进程未给出时 null */
  size: number | null
  /** 是否仍被引用；未知时 null */
  inUse: boolean | null
}

/**
 * 主机磁盘用量（`POST /hosts/{hostId}/system/df`）。
 *
 * **未查询的类为 null**：带 `type` 过滤时其余三类根本没统计，给 0 会被读成「确实没有」。
 */
export interface HostDiskUsage {
  images: DiskUsageBucket | null
  containers: DiskUsageBucket | null
  volumes: DiskUsageBucket | null
  buildCache: DiskUsageBucket | null
}

/**
 * 一次宿主机指标采样（`POST /hosts/{hostId}/metrics` 的 `current` / `history` 元素）。
 *
 * 与后端 `Whalefleet.Application.Abstractions.Metrics.HostMetricsSnapshot` 逐字对应。
 *
 * ⚠️ **累计量，不是瞬时值**：`cpu[].seconds` 是各 mode 的**累计**秒数，
 * `memory[].value` 是字段的当前值。用率必须由**相邻两个采样相减**得到
 * （见 `utils/host-metrics.ts`）——单份采样推不出使用率。
 */
export interface HostMetricsSnapshot {
  /** 1 分钟平均负载 */
  load1: number
  /** 5 分钟平均负载 */
  load5: number
  /** 15 分钟平均负载 */
  load15: number
  /** 启动时间（Unix 秒） */
  bootTimeSeconds: number
  /** 采样时刻（Unix 秒，带小数） */
  timeSeconds: number
  /** 各 CPU 核、各 mode 的累计时间 */
  cpu: HostCpuSample[]
  /** 内存字段（键名带 `_bytes` 后缀者单位为字节） */
  memory: HostMemorySample[]
  /** 被测文件系统的容量口径；采集不到时为 null */
  disk?: HostDiskSample | null
  /** 参与聚合的网卡累计收发字节；采集不到时为 null */
  network?: HostNetworkSample[] | null
  /** 逐项状态与原因码；旧采样没有这一项时为 null */
  items?: HostMetricItemStatus[] | null
  /** 采集来源（`platform-local` / `agent-direct` / `agent-edge`）；旧采样没有时为 null */
  source?: string | null
  /** 接收速率（字节/秒）；算不出来时为 null（不是 0） */
  networkRxBytesPerSecond?: number | null
  /** 发送速率（字节/秒）；算不出来时为 null（不是 0） */
  networkTxBytesPerSecond?: number | null
}

/** 单个 CPU 核、某个 mode 的累计时间（秒）。 */
export interface HostCpuSample {
  /** CPU 编号（`"0"`、`"1"`…） */
  cpu: string
  /** mode 名（`user` / `nice` / `system` / `idle` / `iowait` / `irq` / `softirq` / `steal`） */
  mode: string
  /** 累计秒数 */
  seconds: number
  /** 是否属于虚拟机时间那一族（那一族不可计入宿主机使用率） */
  guest: boolean
}

/** 一个内存字段。 */
export interface HostMemorySample {
  /** 字段名（带单位的已含 `_bytes` 后缀） */
  key: string
  /** 字段值 */
  value: number
}

/** 被测文件系统的容量口径。 */
export interface HostDiskSample {
  /** 被测路径（同一文件系统上的任意路径） */
  path: string
  /** 文件系统总容量（字节） */
  totalBytes: number
  /** 已用空间（字节） */
  usedBytes: number
  /** 非特权用户可用的剩余空间（字节），与 `df` 的 `Avail` 列同口径 */
  availableBytes: number
  /** 使用率（0–100），按 `已用 / (已用 + 可用)` 计算 */
  usedPercent: number
}

/** 一个网卡的累计收发字节。 */
export interface HostNetworkSample {
  /** 接口名 */
  name: string
  /** 累计接收字节 */
  rxBytes: number
  /** 累计发送字节 */
  txBytes: number
}

/**
 * 一项指标的状态与缺值原因。
 *
 * ⚠️ **这是「单个指标项」的状态，与整机状态是两个维度**：
 * 整机可能整体正常，而磁盘这一项因为没挂只读映射而缺值——
 * 压成一个布尔值的话，界面只能显示同一句「暂无数据」，
 * 用户既不知道该等还是该动手，也不知道该找谁。
 */
export interface HostMetricItemStatus {
  /** 指标项名（`cpu` / `memory` / `load` / `disk` / `network`） */
  item: string
  /** 状态（`ok` / `missing` / `unsupported` / `awaiting-sample` / `disabled` / `failed`） */
  state: string
  /** 缺值原因码；无原因时为 null */
  reason?: string | null
}

/**
 * 采集范围：这一批数据是「在哪儿、量的什么」。
 *
 * 磁盘使用率离开「测的是哪个文件系统」就没有意义（容器里的 `/` 和宿主机的 `/`
 * 完全是两回事）；网速离开「统计了哪几个网卡」也无法核对。
 */
export interface HostMetricsScope {
  /** 被测文件系统的路径；没有磁盘指标时为 null */
  diskPath?: string | null
  /** 参与聚合的网卡名 */
  networkInterfaces: string[]
}

/**
 * 单台主机的宿主机指标视图（`POST /hosts/{hostId}/metrics` 的 `data`）。
 *
 * 与后端 `Whalefleet.Application.Hosts.HostMetricsView` 逐字对应。
 *
 * ⚠️ **`available` 的口径是「现在有没有采到数据」**，不是「这台主机有没有采集能力」：
 * 平台判不出后者（`host_agents` 表不记录 Agent 版本）。因此
 * `available=false` 有两种成因——首帧还没到、静默被清理——两者都不该被渲染成
 * 「负载 0、内存 0」。「不知道」不是「确实是 0」。
 */
export interface HostMetricsView {
  /** 当前是否有可用的宿主机指标 */
  available: boolean
  /** 平台最近一次**收到**该主机采样的时刻（接收时刻，不是 Agent 的采样时刻） */
  lastSeenAt: string | null
  /** 最近一次采样；从未上报过时为 null */
  current: HostMetricsSnapshot | null
  /** 最近的采样序列（由旧到新，最多 60 条） */
  history: HostMetricsSnapshot[]
  /** 采集来源（`platform-local` / `agent-direct` / `agent-edge`）；旧采样没有时为 null */
  source?: string | null
  /** 采集范围；没有采样时为 null */
  scope?: HostMetricsScope | null
  /** 逐项状态与原因码；没有采样时为 null */
  items?: HostMetricItemStatus[] | null
}

/** 当前登录用户 */
export interface CurrentUser {
  id: string
  username: string
  /**
   * 角色名列表（后端 `roles` 表）。
   *
   * 是**数组而非单值**：0.1.0 起一个用户可以被分配多个角色。
   *
   * 角色名声明为 `string` 而非字面量联合：角色是**数据**不是枚举，
   * 新增角色不应该需要改前端类型（0.0.8 起支持自定义角色）。
   *
   * ⚠️ 判断管理员**不要看这个列表里有没有 `admin`**——那只是角色名，
   * 真正决定的是权限集合（`permissions`）。只有当某个角色的权限集包含全部
   * 权限时，它才等价于管理员。见 auth store 的 `isAdmin`。
   */
  roles: string[]
  /**
   * **全局**有效权限名（不含任何主机作用域的权限）。
   *
   * 「全局」指不受主机作用域限制的权限（user.*、role.*、host.manage、audit.read 等）；
   * 某台主机上到底有哪些权限是按需计算的，不能一次性全塞进来——
   * 那需要一个用户的所有主机权限联表。
   */
  permissions: string[]
  /**
   * 是否必须先修改密码才能继续使用（0.13.0）。
   *
   * 为 `true` 时服务端只放行白名单端点（`auth/me` / `auth/refresh` /
   * `auth/logout` / `users/update-password`），其余返回 `1205`。
   *
   * 前端据此**主动跳转**到改密页，而不是等某个请求失败才发现。
   */
  mustChangePassword: boolean
}

/**
 * 登录 / 刷新的返回体（对应后端 `LoginResponse`）。
 *
 * 刷新返回的结构与登录**完全一致**：后端每次刷新都会轮换刷新令牌，
 * 不存在"只返回 access token"的形态。因此调用方必须用返回值覆盖本地两个令牌，
 * 沿用旧刷新令牌会被服务端判定为重放（详见 docs/api-spec.md 的轮换语义表）。
 */
export interface LoginResult {
  accessToken: string
  refreshToken: string
  /** access token 剩余有效秒数，前端据此安排静默刷新 */
  expiresIn: number
  user: CurrentUser
}
/* ==================================================================
 * 容器（对应后端 `Whalefleet.Application.Containers`，0.0.9 已实现）
 *
 * 字段与后端投影**逐字对应**，不要在前端另起一套形状：
 * 后端已经把这些字段挑过一遍（而不是原样透传 SDK 对象），
 * 前端再改一次就等于凭空多出一层谁也说不清来源的转换。
 * ================================================================== */

/**
 * 容器状态（列表项用 `state` / `status` 两个文本字段，详情用这个结构体）。
 *
 * ⚠️ `state` 是 **Docker 的原始状态文本**，取值来自守护进程，**不在本项目控制范围内**。
 * 因此声明为 `string` 而不是字面量联合：新版本 Docker 加了新状态时不会让前端编译失败，
 * 未登记的状态由 `container-tone.ts` 统一落到「未知」色。
 */
export interface ContainerState {
  healthFailingStreak?: number | null
  healthLastCheckedAt?: string | null
  /** 状态文本，如 `running` / `exited` / `paused` */
  status: string
  running: boolean
  paused: boolean
  restarting: boolean
  /** 本次启动时间（ISO 8601）；从未启动过为 null */
  startedAt: string | null
  /** 本次结束时间（ISO 8601）；仍在运行或从未结束为 null */
  finishedAt: string | null
  /** 退出码；**运行中恒为 null**（后端会把运行中的固定 0 抹成 null，见其类型注释） */
  exitCode: number | null
  oomKilled: boolean
  /** 守护进程累计的重启次数 */
  restartCount: number
  /**
   * 健康检查状态。
   *
   * ⚠️ **未配健康检查是 `none`，不是 null**：「没配」永远不会变，「查不到」会变，
   * 混成一个值就没法在界面上分开表达。
   */
  healthStatus: ContainerHealthStatus
}

/**
 * 容器健康检查状态（后端 `ContainerHealthStatus` 的小驼峰序列化）。
 *
 * 仅用于封闭集合：Docker 只给这四种。
 */
export type ContainerHealthStatus = 'none' | 'starting' | 'healthy' | 'unhealthy'

/** 单个容器的健康与退出原因（`POST .../containers/health` 的条目） */
export interface ContainerHealthSummary {
  /** 完整容器 ID */
  containerId: string
  /** 容器名（无前导斜杠） */
  name: string
  healthStatus: ContainerHealthStatus
  restartCount: number
  /** 退出码；运行中为 null */
  exitCode: number | null
  oomKilled: boolean
  running: boolean
}

/** 批量健康查询结果；**查不到的容器直接缺席**（多半是被删掉了） */
export interface ContainerHealthResult {
  items: ContainerHealthSummary[]
}

/** 端口映射（`publicPort` / `ip` 为 null 表示「容器内端口已暴露但未映射到宿主」） */
export interface ContainerPort {
  privatePort: number
  publicPort: number | null
  type: string
  ip: string | null
}

/** 容器列表项 */
export interface ContainerSummary {
  effectivePermissions: string[]
  /** 完整容器 ID */
  id: string
  /** 容器名；后端已去掉 Docker 内部的前导斜杠 */
  name: string
  /** 镜像名，如 `nginx:latest` */
  image: string
  /** 镜像 ID（`sha256:…`） */
  imageId: string
  /** 启动命令 */
  command: string
  /** 创建时间（ISO 8601） */
  created: string
  /** Docker 原始状态文本，如 `running` / `exited` */
  state: string
  /** 人类可读状态，如 `Up 3 hours`（后端原样给出，不本地翻译——各语言版本的措辞不同） */
  status: string
  ports: ContainerPort[]
  /**
   * 所属的 Compose 服务名；不属于任何 Compose 项目时为 `null`。
   *
   * ⚠️ **不是容器名**：compose 建的容器叫 `shop-api-1`，而服务名叫 `api`。
   * 用户在 Compose 文件里写的是服务名，「哪个服务没起来」这个问题也要靠它才能问出口。
   */
  composeService: string | null
  /**
   * 所属的 Compose **项目名**；不属于任何 Compose 项目时为 `null`。
   *
   * ⚠️ 与 `composeService` 同源（守护进程写的 `com.docker.compose.*` 标签），
   * 但它回答的是另一个问题：容器**属于哪个项目**——「按项目分组」靠它。
   */
  composeProject: string | null
  /**
   * 退出码；仍在运行或从未启动时为 `null`。
   *
   * ⚠️ 这是**列表**上的退出码（由服务端从状态文本解析），
   * 与详情页那个来自 inspect 的 `exitCode` 是两个来源——列表页只用这一个。
   */
  exitCode: number | null
}

/**
 * 单个容器的占用条目（0.19.0 容器使用状态页）。
 *
 * ⚠️ **值可以是 `null`**：订阅刚建立时采样泵还没跑出第一帧 ⇒ 该容器确实在跑，
 * 只是「还没采到数」。界面要显示「采集中」，**不是 0**，也**不是**「—」
 * （「—」表示「不可采集」）。
 */
export interface ContainerUsageEntry {
  /** 容器完整 ID */
  containerId: string
  /** 容器名 */
  containerName: string
  /** 镜像名 */
  image: string
  /** Docker 原始状态文本 */
  state: string
  /**
   * CPU 占用百分比。
   *
   * ⚠️ **以单核 100% 计**，多核可超过 100 ⇒ 它**不是**宿主机的整机百分比，
   * 两者不可加总、不可相减。首帧为 0（缺前帧），0 **不代表**「没有占用」。
   */
  cpuPercent: number | null
  /** 内存占用字节数；未采到时为 `null` */
  memoryUsage: number | null
  /**
   * 内存上限字节数。
   *
   * ⚠️ 守护进程**未设限**时是 `0`（不是 `null`）⇒ 占比不可算，显示「未设限」；
   * 未采到时才是 `null`。
   */
  memoryLimit: number | null
  /** 接收速率（字节/秒）；首帧为 `null`（需要前后两帧） */
  networkRxBytesPerSecond: number | null
  /** 发送速率（字节/秒）；首帧为 `null` */
  networkTxBytesPerSecond: number | null
  /** 磁盘读取速率（字节/秒）；首帧或守护进程未给 blkio 时为 `null` */
  diskReadBytesPerSecond: number | null
  /** 磁盘写入速率（字节/秒）；首帧或守护进程未给 blkio 时为 `null` */
  diskWriteBytesPerSecond: number | null
  /** 采样时刻（ISO 8601）；未采到时为 `null` */
  sampleTimestamp: string | null
}

/**
 * 一台主机的容器占用快照（0.19.0 容器使用状态页）。
 */
export interface ContainerUsageResult {
  /**
   * 返回的容器条目——**已按筛选条件收敛**，且只含**订阅成功**的容器。
   */
  containers: ContainerUsageEntry[]
  /**
   * 实际建立采样订阅的容器数（**采样范围**口径，不受筛选影响）。
   *
   * ⚠️ 它**可能小于** `runningCount`（每主机有采样上限）⇒ 界面必须标注覆盖率，
   * 绝不把「采样了 N 个」说成「全机 N 个」。
   */
  sampledCount: number
  /** 当前用户**可见**的运行中容器数（**采样范围**口径，不受筛选影响） */
  runningCount: number
  /**
   * 可见运行中容器里**命中筛选条件**的数量。
   *
   * ⚠️ 界面用「响应行数」与它比较来表达筛选覆盖率：
   * 行数少于它 ⇒ 有匹配但**采样未覆盖**（两者的处置完全不同）。
   */
  matchedRunningCount: number
  /** 是否因为超过每主机采样上限而被截断 */
  truncated: boolean
  /**
   * 历史是否因为超过单次历史上限而被截断。
   *
   * ⚠️ 必须如实标注：客户端请求「全部容器」时若悄悄只给一部分，
   * 界面会把「前 N 个」画成「全部」——那是说谎。
   */
  historyTruncated: boolean
  /**
   * 短时采样历史（按容器分组，组内按采样时刻升序）。
   *
   * 只有请求带了 `historyContainerIds` 或 `historyAllContainers` 时才有内容。
   */
  history: ContainerUsageHistory[]
}

/**
 * 一个容器的短时采样历史。
 */
export interface ContainerUsageHistory {
  containerId: string
  /** 采样点，按采样时刻**升序**（旧 → 新） */
  samples: ContainerUsageSample[]
}

/**
 * 短时历史里的一个采样点。
 *
 * ⚠️ **字段口径与 `ContainerUsageEntry` 完全一致**——
 * 趋势图与当前对比必须能互相印证。
 */
export interface ContainerUsageSample {
  /** 采样时刻（ISO 8601） */
  timestamp: string
  /** CPU 占用百分比（单核 100%，多核可超过 100） */
  cpuPercent: number | null
  /** 内存占用字节数 */
  memoryUsage: number | null
  /** 内存上限字节数；守护进程未设限时为 0 */
  memoryLimit: number | null
  /** 接收速率（字节/秒）；首帧为 `null` */
  networkRxBytesPerSecond: number | null
  /** 发送速率（字节/秒）；首帧为 `null` */
  networkTxBytesPerSecond: number | null
  /** 磁盘读取速率（字节/秒）；首帧为 `null` */
  diskReadBytesPerSecond: number | null
  /** 磁盘写入速率（字节/秒）；首帧为 `null` */
  diskWriteBytesPerSecond: number | null
}

/**
 * 容器占用查询请求（**全部字段可选**）。
 *
 * ⚠️ 不带任何字段时与「不带请求体」等价——既有调用方式必须仍然可用。
 */
export interface ContainerUsageRequest {
  /** 关键字：按容器名 / 镜像名 / 容器 ID 模糊匹配（不区分大小写） */
  search?: string
  /** Docker 标签：键名或 `键=值`（区分大小写） */
  label?: string
  /** 要取短时历史的容器标识（点名优先于 `historyAllContainers`） */
  historyContainerIds?: string[]
  /**
   * 是否要取**当前结果里全部容器**的短时历史。
   *
   * ⚠️ 趋势图的默认口径是「画全部容器」——前端不该为了画一张图先拼出几十个容器 ID；
   * 而「不要历史」与「要全部历史」必须能区分开，所以不能用「列表为空」表达后者。
   */
  historyAllContainers?: boolean
}

/** 容器列表的分页结果 */
export interface ContainerListResult {
  items: ContainerSummary[]
  /** 分页前的总条数 */
  total: number
  /** 服务端实际使用的页码（从 0 开始） */
  pageIndex: number
  /** 服务端实际使用的每页条数（**已夹紧**：请求 5000 会回 100） */
  pageSize: number
  /** 分面计数：四个状态桶各自的数量（界面上的状态筛选条用它） */
  counts: ContainerListCounts
}

/**
 * 容器列表的**分面计数**：界面上状态筛选条上那四个数字。
 *
 * ⚠️ **四档互斥且可加**：`all === running + stopped + failed`。
 * 它们是同一批容器的四种切法；只要有一对不互斥，界面上的数字就互相矛盾。
 *
 * ⚠️ **口径是「搜索命中集合」，不是「当前筛选结果」**：服务端在状态筛选**之前**统计，
 * 因此无论当前选中哪一档，其余三档的数字都还在（否则点一下「运行中」，
 * 另外三个数字全变成 0，筛选条就失去了对照的意义）。
 */
export interface ContainerListCounts {
  /** 命中的全部容器数 */
  all: number
  /** 运行类容器数（运行中 / 已暂停 / 重启中） */
  running: number
  /** 已停止且**不是**失败的容器数 */
  stopped: number
  /** 失败容器数（Docker 状态为 dead） */
  failed: number
  /**
   * 按 Compose 项目统计的容器数量：**项目名 → 该项目的计数**。
   *
   * ⚠️ **空串键 = 不属于任何 Compose 项目**（手工 `docker run` 起的容器），
   * 界面把它们归到「未分组」一组。
   *
   * ⚠️ **口径与四档计数一致**（状态筛选之前统计）：选中「仅运行中」时，
   * 各项目的 `total` 仍是该项目的真实总数，而不是当前这一档的数量。
   *
   * ⚠️ **跨页真实**：分页在服务端、分组在前端，一个项目的容器可能跨页断开；
   * 组摘要若只按当前页子行统计，会得到「1 of 1」这种看着正常、实则误导的数字。
   */
  byProject: Record<string, ContainerProjectCount>
}

/**
 * 单个 Compose 项目的容器计数。
 *
 * ⚠️ 只给「总数」与「运行数」两档：组摘要回答的是「这个项目整体健不健康」，
 * 再多几档会让摘要挤成四个数字，而「失败」那一档在组行上没有配套动作。
 */
export interface ContainerProjectCount {
  /** 该项目的容器总数（状态筛选之前） */
  total: number
  /** 其中属于「运行类」的容器数（运行中 / 已暂停 / 重启中） */
  running: number
}

/** 容器启动配置（详情页用；列表项不带它——`env` 常含密码 / Token） */
export interface ContainerConfigDetail {
  image: string
  cmd: string[]
  entrypoint: string[]
  env: string[]
  labels: Record<string, string>
  workingDir: string
  hostname: string
  user: string
  tty: boolean
}

/** 容器宿主侧配置（详情页用） */
export interface ContainerHostConfigDetail {
  logDriver?: string | null
  readOnlyRootFilesystem?: boolean | null
  /** Docker 线上写法：`no` / `always` / `on-failure` / `unless-stopped` */
  restartPolicy: string
  autoRemove: boolean
  networkMode: string
  privileged: boolean
  /** 字节；未限制为 null（Docker 用 0 表示未限制，后端转成 null） */
  memoryLimitBytes: number | null
  /** 十亿分之一核；未限制为 null */
  nanoCpus: number | null
}

/** 容器挂载 */
export interface ContainerMountDetail {
  /** `bind` / `volume` / `tmpfs` */
  type: string
  source: string
  destination: string
  readWrite: boolean
}

/** 容器网络接入信息 */
export interface ContainerNetworkDetail {
  name: string
  ipAddress: string
  gateway: string
  macAddress: string
}

/** 容器详情（对应后端 inspect 的精选投影） */
export interface ContainerDetail {
  imageId?: string | null
  effectivePermissions: string[]
  id: string
  name: string
  created: string
  /** 镜像名（后端取 `Config.Image`，不是 inspect 顶层的镜像 ID） */
  image: string
  state: ContainerState
  config: ContainerConfigDetail
  hostConfig: ContainerHostConfigDetail
  mounts: ContainerMountDetail[]
  networks: ContainerNetworkDetail[]
  /**
   * 端口映射（已按确定性顺序排列，与列表端点同口径）。
   *
   * ⚠️ **详情接口也带它**是为了「编辑并重建」能回填端口编辑器：
   * 表单里空着而重建时又整份替换，用户会在「只改了个环境变量」的动作里丢掉全部端口映射。
   */
  ports: ContainerPort[]
}

/** 容器日志（**整段文本**，不是行数组——见后端类型注释） */
/**
 * 展示用的容器日志行。
 *
 * `seq` 是**展示序号**（从 1 起，等于它在列表里的位置），
 * 向上加载更早的日志后会重新编号。
 */
export interface ContainerLogLine {
  /** 展示序号（从 1 起） */
  seq: number
  /** 该行的时间戳（ISO 8601）；守护进程未提供时为 null */
  timestamp: string | null
  /** 日志正文（不含时间戳前缀） */
  line: string
}

/**
 * Hub 推送的容器日志行。
 *
 * ⚠️ `seq` 是**流内序号**（服务端那条订阅里的序号），**不是展示序号**。
 * 它的用途是**检测丢行**：服务端频道拥塞时会丢最旧的行，
 * 丢掉的行已经占用了序号 → 下一批的首行序号会跳号。
 */
export interface ContainerLogStreamLine {
  /** 流内序号（服务端分配） */
  seq: number
  /** 该行的时间戳（ISO 8601）；守护进程未提供时为 null */
  timestamp: string | null
  /** 日志正文（不含时间戳前缀） */
  line: string
}

/**
 * Hub 推送的一批日志行（SignalR `OnLog` 的载荷）。
 */
export interface ContainerLogPayload {
  containerId: string
  lines: ContainerLogStreamLine[]
}

/**
 * 容器日志（0.5.0 起结构化）。
 *
 * ⚠️ **破坏性变更**：0.5.0 之前是 `{ containerId, content }`（一整段文本），
 * 现在是行数组。理由见后端 `ContainerLogsResult` 的说明。
 */
export interface ContainerLogsResult {
  containerId: string
  /** 日志行（按时间顺序，序号从 1 起） */
  lines: ContainerLogLine[]
  /** 是否可能还有更早的日志未返回（前端据此决定要不要显示「向上加载更多」） */
  truncated: boolean
}

/**
 * 交互式终端的短时令牌（0.8.0）。
 *
 * ⚠️ **不是 access token**：它 5 分钟过期，只对一条 WebSocket
 * （`/ws/hosts/{hostId}/containers/exec`）有效，且**不被任何 HTTP 接口接受**——
 * 服务端给它签的是独立 audience，主鉴权在校验 audience 时就会拒绝它。
 */
export interface ContainerTerminalToken {
  /** 令牌原文，放进 WebSocket 的 `?token=` */
  terminalToken: string
  /** 过期时间（ISO 8601） */
  expiresAt: string
}

/**
 * 一次容器资源采样（SignalR `OnStats` 的载荷）。
 *
 * CPU 百分比由服务端算好（相邻两帧相减），因此所有客户端口径一致。
 */
export interface ContainerStatsSample {
  containerId: string
  /** CPU 占用百分比（0–100×核数） */
  cpuPercent: number
  /** 内存占用字节数 */
  memoryUsage: number
  /** 内存上限字节数；守护进程未设限时为 0 */
  memoryLimit: number
  /** 累计接收字节数 */
  networkRxBytes: number
  /** 累计发送字节数 */
  networkTxBytes: number
  /** 接收速率（字节/秒）；首帧为 null（速率要由相邻两帧相减得到） */
  networkRxBytesPerSecond: number | null
  /** 发送速率（字节/秒）；首帧为 null */
  networkTxBytesPerSecond: number | null
  /** 磁盘读取速率（字节/秒）；首帧或守护进程未给 blkio 时为 null */
  diskReadBytesPerSecond: number | null
  /** 磁盘写入速率（字节/秒）；首帧或守护进程未给 blkio 时为 null */
  diskWriteBytesPerSecond: number | null
  /** 采样时刻（ISO 8601） */
  timestamp: string
}

/**
 * 订阅时补发的一段历史采样（SignalR `OnStatsHistory`）。
 *
 * 顺序是**旧 → 新**：客户端直接追加即可，最新的一条同时就是「当前值」。
 */
export interface ContainerStatsHistoryPayload {
  containerId: string
  samples: ContainerStatsSample[]
}

/**
 * Hub 推送的一次资源采样（SignalR `OnStats` 的载荷）。
 */
export interface ContainerStatsPayload {
  containerId: string
  stats: ContainerStatsSample
}

/**
 * 容器异常退出通知（SignalR `OnContainerDied` 的载荷）。
 */
export interface ContainerDiedEvent {
  hostId: string
  containerId: string
  containerName: string
  exitCode: number
  /** 是否因内存不足被杀死（OOM） */
  outOfMemory: boolean
  occurredAt: string
}

/**
 * 后台操作进度（SignalR `OnOperationProgress` 的载荷）。
 *
 * 0.10.0 起从「镜像操作进度」泛化：Compose 项目的部署 / 更新也走这条通道。
 */
export interface OperationProgress {
  /** 进度令牌（与订阅时用的同一个） */
  token: string
  /** 操作类型：`pull` / `build` / `push` / `deploy` / `update` / `stop` / `remove` */
  operation: string
  /** 总体进度百分比（0–100）；**无法确定时为 null**（不是 0） */
  percent: number | null
  /** 最近一条状态原文 */
  status: string
  /** 操作是否已成功结束 */
  done: boolean
  /** 失败原因；成功时为 null */
  error: string | null
}

/**
 * 实时通道的错误通知（SignalR `OnStreamError` 的载荷）。
 */
export interface RealtimeError {
  /** 业务错误码 */
  code: number
  /** 可展示的消息 */
  message: string
}

/** 创建容器的结果 */
export interface ContainerCreatedResult {
  containerId: string
  /** 守护进程给的提示（如「端口未映射」）；无提示时为空数组。**不要当错误处理**。 */
  warnings: string[]
}

/* ==================================================================
 * 容器基础操作（0.3.0）
 * ================================================================== */

/** 重命名结果（回带新名，省掉一次 inspect）。 */
export interface ContainerRenamedResult {
  containerId: string
  name: string
}

/**
 * 热更新结果——**回带更新后实际生效的值**，不是请求里写的值。
 *
 * ⚠️ 后端在更新前先 inspect 一次、把未改的字段按当前值回填，再回带最终结果。
 * 因此这里永远可以拿它刷新界面，而不必自己猜「没传的字段是什么值」。
 *
 * `memoryLimitBytes` / `nanoCpus` 为 `null` 表示**未限制**（不是 0）。
 */
export interface ContainerUpdatedResult {
  containerId: string
  /** `no` / `always` / `on-failure` / `unless-stopped` */
  restartPolicy: string
  memoryLimitBytes: number | null
  nanoCpus: number | null
}

/**
 * 重建结果（复制与追加挂载共用）。
 *
 * ⚠️ **`recreated` 是界面必须看的字段**：
 * - `false`（复制）：原容器毫发无损，提示语应是「已复制出新容器」。
 * - `true`（追加挂载）：**容器被重建了**，ID 会变，旧容器被让位保留。
 *
 * `replacedContainerId` 非空时，界面上那个「来历不明的容器」就是它——
 * 应当显式提示用户「可以删除」，否则没人敢动它。
 */
export interface ContainerRecreatedResult {
  containerId: string
  name: string
  /** 被让位（改名保留）的旧容器 ID；复制场景为 null */
  replacedContainerId: string | null
  running: boolean
  warnings: string[]
  recreated: boolean
}

/* ==================================================================
 * 镜像（对应后端 `Whalefleet.Application.Images`，0.0.10 已实现）
 * ================================================================== */

/**
 * 镜像列表项。
 *
 * `repoTags` 为**空数组**表示悬空镜像（Docker 内部用 `<none>:<none>` 占位，
 * 后端已把它过滤掉）——界面要显示「`<none>`」而不是一行空白，
 * 并且仍允许按 ID 删除。
 */
export interface ImageSummary {
  /** 完整镜像 ID（`sha256:…`） */
  id: string
  repoTags: string[]
  repoDigests: string[]
  /** 创建时间（ISO 8601） */
  created: string
  /** 字节 */
  size: number
  /** 与其他镜像共享的字节数 */
  sharedSize: number
  /** 引用该镜像的容器数 */
  containerCount: number
}

export interface ImageListResult {
  items: ImageSummary[]
  total: number
  pageIndex: number
  pageSize: number
}

/**
 * 镜像详情（后端 inspect 的**精选投影**）。
 *
 * ⚠️ `env` 与 `labels` 可能含敏感值（有人把构建参数写进 `ENV` / `LABEL`），
 * 因此详情页要给出提示；列表项刻意不带这些字段。
 */
export interface ImageDetail {
  id: string
  repoTags: string[]
  repoDigests: string[]
  created: string
  size: number
  architecture: string
  os: string
  /** 仅 Windows 镜像有值 */
  osVersion: string
  author: string
  comment: string
  env: string[]
  cmd: string[]
  entrypoint: string[]
  /** 形如 `80/tcp`（后端已去重并去掉空对象） */
  exposedPorts: string[]
  /** 形如 `/var/cache/nginx` */
  volumes: string[]
  labels: Record<string, string>
  workingDir: string
  layerCount: number
}

/** 拉取镜像的结果（后端在拉取后额外 inspect 一次，因此直接带出大小与标签） */
export interface ImagePullResult {
  imageId: string
  /** 完整引用，如 `nginx:latest` */
  reference: string
  size: number
  repoTags: string[]
}

/**
 * 删除镜像的结果。
 *
 * `untagged` 非空是常态：一个镜像 ID 常挂多个标签，删掉其中一个时镜像本体仍在。
 * 界面必须把被解绑的标签告诉用户，否则会出现「我删了镜像，列表里另一个标签还在」的困惑。
 */
export interface ImageRemovedResult {
  untagged: string[]
  deleted: string[]
}

/**
 * 打标签的结果。
 *
 * ⚠️ **`imageId` 与源镜像是同一个 ID**——`docker tag` 不复制镜像，只是加一个引用。
 * 因此界面应把这一行更新成「同一镜像的另一个标签」，而**不是**新增一行镜像：
 * 后者会让用户以为副本可以随便删（删掉最后一个标签时镜像确实会消失）。
 */
export interface ImageTaggedResult {
  imageId: string
  /** 新建的完整引用，如 `registry.example.com/team/app:v1.2.3` */
  reference: string
  /** 该镜像 ID 上的全部标签（打标签后已变化） */
  repoTags: string[]
}

/**
 * 镜像构建的结果（0.4.0）。
 *
 * ⚠️ `buildLog` **必须展示**：构建失败时守护进程只给一行
 * `returned a non-zero code: 1`，真正的原因（`COPY failed: no such file`）
 * 在它上面几百行里。后端保留**最后** 500 行并随响应带回，排错的现场在用户手里。
 */
export interface ImageBuildResult {
  imageId: string
  /** 构建产物的完整引用，如 `myapp:v1` */
  reference: string
  size: number
  repoTags: string[]
  /** 构建输出（最多 500 行，失败时含 `ERROR:` 行） */
  buildLog: string[]
}

/**
 * 推送镜像的结果（0.4.0）。
 *
 * ⚠️ `authenticated` 是**关键信息**：匿名推送同样能成功（公开仓库）。
 * 只看「推送成功」无法区分「用的是我配的凭据」与「这个仓库压根不要凭据」——
 * 后者往往意味着地址配错了（推到了一个意外的公开仓库）。
 */
export interface ImagePushResult {
  imageId: string
  /** 推送时使用的完整引用 */
  reference: string
  /** 实际推到的仓库地址（`host` 或 `host:port`） */
  repositoryServerAddress: string
  /** 本次是否带了凭据 */
  authenticated: boolean
  /** 推送输出 */
  pushLog: string[]
}

/* ==================================================================
 * 私有仓库配置（对应后端 `Whalefleet.Application.Repositories`，0.4.0）
 * ================================================================== */

/**
 * 仓库配置的列表项。
 *
 * ⚠️ **响应里既没有口令，也没有口令密文**（连密文都能当钥匙用）。
 * 界面要改口令时只能重新输入——所以本版**没有「编辑」功能**，
 * 改口令 = 删掉重加（后端也只有 `add` / `remove` / `test`）。
 *
 * `hasCredentials` 回答的是「这条配置带不带账号」，不是「口令是什么」。
 */
export interface RepositorySummary {
  id: string
  /** 别名（管理员可读的名字），全表唯一 */
  name: string
  /** 规范化后的服务地址（`host` 或 `host:port`，无 scheme、无尾斜杠） */
  serverAddress: string
  /** 登录账号；匿名配置为空串 */
  username: string
  hasCredentials: boolean
  description: string | null
  createdAt: string
  lastModifiedAt: string | null
}

/**
 * 仓库连通性测试的结果。
 *
 * **`reachable` 与 `authenticated` 是两个独立的布尔值**，不能压成一个：
 * Registry 的三种常见状态「网络不通」「连得上但没给凭据」「连得上且凭据有效」
 * 需要三种不同的处置建议（查网络 / 补凭据 / 无需动作）。
 */
export interface RepositoryTestResult {
  reachable: boolean
  authenticated: boolean
  message: string
}

/* ==================================================================
 * 批量操作（0.1.0，容器与镜像共用同一形状）
 * ================================================================== */

/**
 * 批量操作里单个资源的失败详情。
 *
 * `code` 与单条端点抛出的错误码**完全一致**（如 `1404`），
 * 因此界面可以复用同一套文案映射，不必为批量场景另写一张错误码表。
 */
export interface BatchOperationFailure {
  /** 失败的资源标识（容器 ID / 镜像引用），与请求里给出的形式一致 */
  resourceId: string
  code: number
  message: string
}

/**
 * 批量操作的汇总结果。
 *
 * **部分成功也是 200**：`succeeded + failures.length` 恒等于 `requested`（服务端已去重），
 * 而 `requested` 是**去重后**的个数——传两次同一个容器不会显示成「成功 1、失败 1」。
 */
export interface BatchOperationResult {
  /** 去重后的资源个数 */
  requested: number
  succeeded: number
  failures: BatchOperationFailure[]
}

/* ==================================================================
 * 数据卷与网络（0.2.0）
 * ================================================================== */

/**
 * 数据卷列表项（对应后端 `VolumeSummary`）。
 *
 * ⚠️ **`size` / `refCount` 为 `null` 表示「不知道」，`0` 是一个确切的答案**。
 * 用量来自守护进程的 `GET /system/df`（**不是**列表接口——`GET /volumes` 的每一项里
 * 没有 `UsageData`）。查询失败或驱动不报用量时后端给 `null`，界面显示「—」；
 * 空卷 / 没人引用则是真正的 `0`，应当如实显示成「0 B」/「0」。
 */
export interface VolumeSummary {
  name: string
  driver: string
  /** 宿主机挂载路径；仅 `local` 驱动有值 */
  mountpoint: string
  scope: string
  /** ISO 8601；守护进程未提供时为 `null` */
  created: string | null
  /** 字节；`null` = 守护进程没给用量（含义不明），`0` = 确实是空的 */
  size: number | null
  /** 引用它的容器数；`null` = 守护进程没给，`0` = 确实没人引用 */
  refCount: number | null
  labels: Record<string, string>
}

/**
 * 数据卷列表结果（服务端内存分页，口径与容器 / 镜像一致）。
 *
 * ⚠️ **`warnings` 必须单独处理**：守护进程会在响应里给出「某卷的驱动没装」之类的告警。
 * 只看 `items` 会让这些告警静默丢失，用户看到的列表就是「少了几个卷」却不知道为什么。
 *
 * ⚠️ **`total` 不能用 `items.length` 代替**：那样只在「只有一页」时正确，
 * 翻页后页脚会显示成「共 20 个」。
 */
export interface VolumeListResult {
  items: VolumeSummary[]
  /** 分页前的总条数 */
  total: number
  /** 服务端实际使用的页码（从 0 开始） */
  pageIndex: number
  /** 服务端实际使用的每页条数（**已夹紧**：请求 5000 会回 100） */
  pageSize: number
  warnings: string[]
}

/**
 * 数据卷详情（对应后端 `VolumeDetail`）。
 *
 * ⚠️ **刻意没有 `size` / `refCount`**：inspect 响应里没有用量信息（那来自列表接口），
 * 后端不会塞两个恒为 0 的字段进来伪造精度。详情页要显示用量得回到列表数据。
 */
export interface VolumeDetail {
  name: string
  driver: string
  mountpoint: string
  scope: string
  created: string | null
  /** 驱动选项（如 `local` 的 `device` / `o=bind`）；详情页的主要价值所在 */
  options: Record<string, string>
  labels: Record<string, string>
}

/**
 * 网络列表项（对应后端 `NetworkSummary`）。
 *
 * ⚠️ **没有「容器数」字段，这是刻意的**：Docker 的列表接口不返回 `Containers`
 * （只有详情接口返回，已实测），补一个进去必然恒为 0，
 * 而界面上「0 个容器」会被读成「这个网络没在用」——可能正相反。
 * 真实的接入情况请打开详情看 `containers`。
 */
export interface NetworkSummary {
  /** 裸的 64 位十六进制，**不带 `sha256:` 前缀**（镜像 ID 才有前缀） */
  id: string
  name: string
  driver: string
  scope: string
  /** 是否可被 `docker run --network` 单独接入 */
  attachable: boolean
  /** 是否为内部网络（容器之间才能互通） */
  internal: boolean
  /** CIDR；自定义驱动（如 `macvlan`）可能为空数组 */
  subnets: string[]
  /** 与 `subnets` 一一对应；守护进程未分配时该位置为空串 */
  gateways: string[]
  labels: Record<string, string>
}

export interface NetworkListResult {
  items: NetworkSummary[]
  /** 分页前的总条数（不能用 `items.length` 代替，翻页后它会变成页大小） */
  total: number
  /** 服务端实际使用的页码（从 0 开始） */
  pageIndex: number
  /** 服务端实际使用的每页条数（**已夹紧**：请求 5000 会回 100） */
  pageSize: number
}

/** 网络详情（对应后端 `NetworkDetail`）。 */
export interface NetworkDetail {
  id: string
  name: string
  driver: string
  scope: string
  attachable: boolean
  internal: boolean
  enableIPv4: boolean
  enableIPv6: boolean
  ipam: NetworkIpam[]
  /** 已接入的容器端点（含各自 IP）——判断「谁在用这个网络」的唯一权威数据 */
  containers: NetworkContainerEndpoint[]
  options: Record<string, string>
  labels: Record<string, string>
}

/** 网络的单个 IPAM 地址池；三项都可能为空。 */
export interface NetworkIpam {
  subnet: string | null
  gateway: string | null
  /** 动态分配范围；未指定时为 `null`（不是空串） */
  ipRange: string | null
}

/** 已接入某网络的容器端点。 */
export interface NetworkContainerEndpoint {
  id: string
  name: string
  macAddress: string | null
  /** 含前缀长度，如 `172.18.0.2/16` */
  ipv4Address: string | null
  ipv6Address: string | null
}

/* ==================================================================
 * 角色与权限（0.1.0，对应后端 `Whalefleet.Application.Permissions`）
 * ================================================================== */

/**
 * 权限名（后端 `Whalefleet.Core.Permissions.Permission`）。
 *
 * 声明为 `string` 而非字面量联合：权限名是**数据**不是枚举，
 * 后端新增权限不应该让前端编译失败。判断是否具备某个权限请用
 * `permissions.includes(name)`，而不是相等比较。
 */
export type Permission = string

/**
 * 权限的作用域。
 *
 * 决定了「在哪个 hostId 上求值这个权限」：
 * - `global`：与主机无关，全局分配就生效
 * - `host`：随主机变化，同一个用户可以在 A 机是写、在 B 机只读
 * - `container`：0.12.0 落地，当前后端尚未启用
 */
export type PermissionScope = 'global' | 'host' | 'container'

/**
 * 一个可授予的权限项（对应后端 `PermissionDefinition`）。
 *
 * 后端自带全部权限的目录，界面**直接遍历它**渲染矩阵，
 * 不要在前端硬编码一份权限列表——那份副本必然与后端不同步。
 */
export interface PermissionDefinition {
  /** 权限名，如 `container.write` */
  name: Permission
  /** 资源域（`host` / `container` / `image` / `network` / `volume` / `user` / `role` / `audit`） */
  domain: string
  /** 档位（`read` / `write` / `admin` / `manage`） */
  level: string
  /** 作用域 */
  scope: PermissionScope
}

/**
 * 角色列表项（对应后端 `RoleSummary`，字段逐字对应）。
 *
 * ⚠️ 后端 `list` 端点返回的是**普通数组**而不是分页信封，因此这里没有
 * `items` / `total` / `pageIndex` / `pageSize`——角色是人工维护的个位数集合，
 * 分页只会给每个调用点多一层要拆的壳。
 */
export interface RoleSummary {
  id: string
  name: string
  /** 可读名称；为空时界面回退显示 `name` */
  displayName: string | null
  description: string | null
  /** 内置角色：不可删除，且权限集不可修改 */
  isBuiltIn: boolean
  /** 新建用户时的默认角色（全库至多一个） */
  isDefault: boolean
  /** 权限名列表（有序，由弱到强；顺序由后端权限目录决定） */
  permissions: Permission[]
  /** 当前**有效**分配数（全局 + 主机）；非 0 时不允许删除角色 */
  assignmentCount: number
}

/**
 * 一条角色分配（对应后端 `RoleAssignmentSummary`，字段逐字对应）。
 *
 * 带 `username` / `role` / `hostName` 而不只是主键：
 * 管理界面要回答的是「**谁**以**什么角色**管**哪台机器**」，
 * 三个名字比三个 GUID 有用得多。
 */
export interface RoleAssignmentSummary {
  containerPermissionMode: 'inheritHost' | 'requireAssignment'
  containerId: string | null
  id: string
  userId: string
  username: string
  roleId: string
  /** 角色标识（后端字段名就是 `role`，不是 `roleName`） */
  role: string
  /** 角色可读名称；未设置时为 null，界面回退显示 `role` */
  roleDisplayName: string | null
  /** `null` = 全局分配（对所有主机生效，但只贡献角色的全局权限） */
  hostId: string | null
  /** `hostId` 对应的主机名；全局分配为 null */
  hostName: string | null
  lastModificationTime: string | null
}

/**
 * 角色定位条件（对应后端 `RoleSelectorRequest`）。
 *
 * `roleId` 与 `role` **至少给一个**：给主键是「从列表里选中一行」的场景，
 * 给名字是「已知角色标识」的场景——后者不必先查一遍 GUID。
 */
export interface RoleSelectorRequest {
  roleId?: string
  role?: string
}

/**
 * 分配角色的请求体（对应后端 `AssignRoleRequest`）。
 *
 * `host` **省略或为 null 即全局分配**；它只在用户视角的端点里出现——
 * 主机视角的作用域固定在 URL 上，请求体里带 host 只会多一层可能写错的表达。
 */
export interface AssignRoleRequest extends RoleSelectorRequest {
  containerId?: string | null
  userId?: string
  host?: string | null
}

/** 撤销角色分配的请求体（对应后端 `RevokeRoleAssignmentRequest`）。 */
export interface RevokeRoleAssignmentRequest extends RoleSelectorRequest {
  containerId?: string | null
  userId?: string
  host?: string | null
}

/* ==================================================================
 * 主机管理（admin，对应后端 `Whalefleet.Application.Hosts`）
 * ================================================================== */

/** 主机认证方式（**只有方式，不含任何凭据内容**） */
export type HostAuthKind = 'none' | 'tls' | 'basic'

/**
 * 管理端点返回的主机对象。
 *
 * 与展示用的 `HostOverview` 有两处关键差别，不要互相替代：
 * - `id` 是**主键**（Guid，用于权限外键与审计）；`HostOverview.id` 是**主机名**（等于路径里的 hostId）
 * - `reachable` 是可空布尔：`null` = **未探测**（create / update 不探活，写操作不该被网络超时拖住）。
 *   把它当 `false` 会把「没测」显示成「离线」。
 */
export interface AdminHostSummary extends AgentHostFields {
  /** 主键（Guid） */
  id: string
  /** 主机名——对外标识，也是路径里的 hostId */
  name: string
  type: 'socket' | 'tcp' | 'agent'
  endpoint: string
  enabled: boolean
  reachable: boolean | null
  authKind: HostAuthKind
  /** 所属分组主键；null = 未分组 */
  groupId: string | null
}

/** TLS 凭据输入（三项路径均必填） */
export interface TlsConfigInput {
  caCertificatePath: string
  clientCertificatePath: string
  clientKeyPath: string
  /** 私钥加密口令；未加密时留空 */
  clientKeyPassword?: string
}

/** Basic 凭据输入 */
export interface BasicAuthInput {
  username: string
  password: string
}

/** 创建主机的请求体（`tlsConfig` 与 `basicAuth` 互斥，都省略即无认证） */
export interface CreateHostPayload {
  name: string
  type: 'socket' | 'tcp'
  endpoint: string
  tlsConfig?: TlsConfigInput
  basicAuth?: BasicAuthInput
}

/**
 * 更新主机的请求体。
 *
 * **不含 `name`**：主机名是对外标识（路径里的 hostId 就是它），改名会让已发放的深链失效。
 * `clearCredentials` 用于「改回无认证」——JSON 分不清「没给 tlsConfig」与「tlsConfig: null」，
 * 没有它就没有表达方式（详见 docs/api-spec.md）。
 */
export interface UpdateHostPayload {
  endpoint?: string
  tlsConfig?: TlsConfigInput
  basicAuth?: BasicAuthInput
  clearCredentials?: boolean
  enabled?: boolean
}

/** 测试未保存配置的请求体（刻意不带 hostId） */
export interface TestHostPayload {
  type: 'socket' | 'tcp'
  endpoint: string
  tlsConfig?: TlsConfigInput
  basicAuth?: BasicAuthInput
}

/* ==================================================================
 * 用户管理（admin，对应后端 `Whalefleet.Application.Users`）
 * ================================================================== */

/**
 * 用户列表项。
 *
 * `roles` 是**角色名数组**：0.1.0 起用户与角色是多对多，
 * 一个用户可以同时有多个角色。
 */
export interface AdminUserSummary {
  id: string
  username: string
  roles: string[]
  /** 创建时间（ISO 8601） */
  creationTime: string
  /** 账号是否已停用（0.13.0）：停用后该用户已签发的会话立即失效 */
  isDisabled: boolean
  /** 账号是否必须先改密（0.13.0） */
  mustChangePassword: boolean
}

/**
 * 一个活跃会话的摘要（0.13.0）。
 *
 * **不含任何可冒用会话的秘密**：令牌哈希不在这里。
 * 它只是给人看的「谁在哪登录」的清单。
 */
export interface UserSessionSummary {
  /** 会话 id（吊销时回传它） */
  sessionId: string
  /** 会话所属用户名 */
  username: string
  /** 会话创建时间（ISO 8601） */
  createdAt: string
  /** 会话过期时间（ISO 8601） */
  expiresAt: string
  /** 最近一次轮换时间（ISO 8601）；从未轮换为 null */
  rotatedAt: string | null
  /** 登录来源 IP */
  createdIp: string | null
  /** 登录时的 User-Agent */
  userAgent: string | null
  /** 设备指纹（**只记录、不校验**，仅供展示） */
  deviceFingerprint: string | null
}

/**
 * 实例级安全策略（0.13.0）。
 *
 * **只影响之后发生的动作**：已有账号的密码不会被追溯校验，
 * 已有账号的「必须改密」标记也不会被批量置位。
 */
export interface SecurityPolicyOptions {
  /** 密码最小长度 */
  minLength: number
  /** 是否要求包含字母 */
  requireLetter: boolean
  /** 是否要求包含数字或符号 */
  requireDigitOrSymbol: boolean
  /** 密码有效期（天）；0 = 永不过期 */
  passwordExpiryDays: number
  /** 新建用户首次登录是否强制改密 */
  mustChangeOnFirstLogin: boolean
}

export interface UserListResult {
  items: AdminUserSummary[]
  total: number
  pageIndex: number
  pageSize: number
}

/* ==================================================================
 * 主机分组（0.0.13）
 * ================================================================== */

/**
 * 主机分组。
 *
 * **是展示信息，不是权限边界**：「谁能操作哪台主机」由 0.1.0 落地的
 * 带作用域角色分配（`user_role_assignments`）回答。
 *
 * `name` 是管理员输入的数据（自定义分组直接展示）；内置的三个分组由后端种入固定名
 * （`production` / `staging` / `local`），前端用 `host.group.<name>` 取 i18n 文案，
 * 因此内置分组在中英文界面下都能正确显示，而自定义分组按用户输入原样展示
 * （用户数据不翻译——把管理员输入的「预发布」硬翻成英文只会更难懂）。
 */
export interface HostGroupSummary {
  id: string
  name: string
  description: string | null
  sortOrder: number
  /** 组内主机数（后端聚合，避免前端自己数） */
  hostCount: number
}

/* ==================================================================
 * 资源清理（0.7.0）
 * ================================================================== */

/**
 * 清理（prune）的结果。
 *
 * ⚠️ **它是「实际发生了什么」，不是「将要发生什么」**：
 * 预览（`POST /hosts/{hostId}/system/df`）是**策略级**的候选清单，
 * 而守护进程在真正删除时还会跳过带挂载选项的卷、按自己的引用计数判断——
 * 两者可能不一致。因此界面应当**展示这个清单**，而不是只显示一句「清理完成」。
 *
 * ⚠️ **`deleted` 里的标识形态按资源而异**：镜像是标签（`nginx:latest`），
 * 悬空镜像没有标签时退回镜像 ID；卷是卷名。
 */
export interface PruneResult {
  /** 被删除的资源标识（镜像标签 / 镜像 ID / 卷名） */
  deleted: string[]
  /** 实际回收的字节数；由守护进程给出，不是本地估算 */
  reclaimedBytes: number
}

// ==================== 操作审计（0.9.0） ====================

/**
 * 一次操作的结果。
 *
 * `denied` 与 `failure` 不是一回事：前者是**规则**挡住（权限不足、限流），
 * 资源没被碰过；后者是规则放行了但**执行**出错（守护进程不可达、容器已不存在）。
 * 现场处置的往往是不同的人。
 */
export type AuditOutcome = 'success' | 'denied' | 'failure'

/**
 * 一条审计记录。
 *
 * ⚠️ `actorName` / `targetName` / `hostName` 都是**写入时的快照**：
 * 用户与容器会被删除、主机名会被改，而审计要能在那之后仍然读得懂。
 * 因此它们**不随资源变化**，这正是「删了容器还能看到当时的容器名」的实现方式。
 */
export interface AuditLogEntry {
  id: string
  /** 发生时刻（ISO 8601，UTC） */
  occurredAt: string
  /** 动作标识（如 `container.start`）；界面按映射表翻译，未命中时原样显示 */
  action: string
  /** 操作者名（快照） */
  actorName: string
  /** 目标类型（`container` / `image` / …）；无目标为 null */
  targetType: string | null
  /** 目标名（快照） */
  targetName: string | null
  /** 主机名（快照） */
  hostName: string | null
  outcome: AuditOutcome
  /** 失败时的业务错误码 */
  errorCode: number | null
  clientIp: string | null
  detail: string | null
}

/** 审计日志分页结果。 */
export interface AuditLogListResult {
  items: AuditLogEntry[]
  /** 满足条件的总条数 */
  total: number
  /** 当前页码（从 0 开始） */
  pageIndex: number
  /** 每页条数（服务端夹紧后的实际值） */
  pageSize: number
}

/**
 * 审计日志查询条件。
 *
 * 时间省略时服务端取**最近 7 天**——审计表只增不减，不设窗口的查询会随运行时间变慢。
 */
export interface AuditLogQuery {
  /** 起始时刻（ISO 8601，含） */
  from?: string
  /** 结束时刻（ISO 8601，含） */
  to?: string
  /** 操作者名关键字 */
  actor?: string
  /** 动作标识（精确匹配） */
  action?: string
  /** 目标类型（精确匹配） */
  targetType?: string
  /** 结果筛选 */
  outcome?: AuditOutcome
  /** 自由文本（目标名 / 主机名 / 说明） */
  search?: string
  pageIndex?: number
  pageSize?: number
}

/* ==================================================================
 * Compose 项目（0.10.0）
 * ================================================================== */

/**
 * Compose 项目的整体状态。
 *
 * ⚠️ **`partial` 不能省**：「部分服务没起来」是编排最常见的问题，
 * 而只有 running / stopped 两档时它会被误报成 stopped——
 * 用户看到「已停止」会去点启动，而真正该做的是看哪个服务挂了。
 */
export type ComposeProjectStatus = 'running' | 'partial' | 'stopped' | 'unknown'

/** Compose 任务的状态。 */
export type ComposeTaskStatus = 'queued' | 'running' | 'succeeded' | 'failed'

/**
 * 编排列表项。
 *
 * ⚠️ **`managed` 是本列表最重要的字段**：它区分「这个项目是本平台部署的
 * （我们有它的 YAML，能更新）」与「这个项目是用户自己在命令行
 * `docker compose up` 的（没有 YAML，只能停 / 删）」。
 * 界面上必须把它显示出来——否则用户会对一个外部项目点「更新」，
 * 而那必然失败。
 */
export interface ComposeProjectSummary {
  /** Compose 项目名称（= Compose 项目名） */
  name: string
  /** 是否由本平台部署（决定能不能「更新」） */
  managed: boolean
  /** 整体状态 */
  status: ComposeProjectStatus
  /** 服务数 */
  serviceCount: number
  /** 容器数（含已停止的） */
  containerCount: number
  /** 在运行的容器数 */
  runningCount: number
  /** 网络数 */
  networkCount: number
  /** 具名卷数 */
  volumeCount: number
  /** 本平台是否保存着这个项目的 YAML */
  composeAvailable: boolean
  /** 是否启用了 Webhook */
  webhookEnabled: boolean
  /** Webhook 令牌提示（明文的前若干位） */
  webhookTokenHint: string | null
  /** Webhook 最近一次触发时间（ISO 8601） */
  webhookLastUsedAt: string | null
  /** 最后修改时间（ISO 8601） */
  updatedAt: string | null
}

/** Compose 项目里的一个服务。 */
export interface ComposeServiceSummary {
  /** 服务名 */
  name: string
  /** 镜像 */
  image: string
  /** 容器 ID；该服务还没有容器时为 null */
  containerId: string | null
  /** 容器名；该服务还没有容器时为 null */
  containerName: string | null
  /** 容器状态（running / exited / created …） */
  state: string | null
  /** 守护进程给的状态文本（如 `Up 3 minutes`） */
  status: string | null
  /** 健康状态（none / starting / healthy / unhealthy） */
  health: string | null
  /** 端口映射 */
  ports: ComposeServicePort[]
  /** 重启策略 */
  restartPolicy: string | null
}

/** 服务的一个端口映射。 */
export interface ComposeServicePort {
  /** 容器内端口 */
  containerPort: number
  /** 协议（tcp / udp） */
  protocol: string
  /** 宿主端口；未绑定时为 null */
  hostPort: number | null
  /** 绑定的宿主地址 */
  hostIp: string | null
}

/** 编排详情。 */
export interface ComposeProjectDetail {
  /** 列表项（同样的字段，便于前端复用） */
  summary: ComposeProjectSummary
  /** Compose 文件原文；本平台没保存时为 null */
  composeContent: string | null
  /** 服务列表 */
  services: ComposeServiceSummary[]
  /** 解析期的提示 */
  warnings: string[]
  /**
   * YAML 里声明的服务数；本平台没保存 YAML 时为 `0`。
   *
   * ⚠️ **与 `summary.serviceCount` 不是一回事**：后者是「有容器的服务数」
   * （从容器标签数出来的），而这里是「YAML 声明了几个」。
   * 两者不等 = 有服务还没起来。
   */
  declaredServiceCount: number
  /**
   * 声明了但当前还没有容器的服务名（按声明顺序）。
   *
   * ⚠️ **这是「哪个服务没起来」的直接答案**：详情页的主体是容器列表，
   * 而容器列表回答不了这个问题——**没有容器的服务在列表里根本不出现**。
   */
  missingServices: string[]
}

/** 编排列表结果（服务端内存分页）。 */
export interface ComposeProjectListResult {
  items: ComposeProjectSummary[]
  /** 分页前的总条数 */
  total: number
  /** 服务端实际使用的页码 */
  pageIndex: number
  /** 服务端实际使用的每页条数（已夹紧） */
  pageSize: number
}

/** 编排操作的结果摘要。 */
export interface ComposeOperationResult {
  /** 新建的服务数 */
  created: number
  /** 因配置变化而重建的服务数 */
  recreated: number
  /** 被清掉的孤儿服务数 */
  removed: number
  /** 被保留（用户选择不清）的孤儿服务数 */
  skippedOrphans: number
  /** 启动的容器数 */
  started: number
  /** 停止的容器数 */
  stopped: number
  /** 新建的网络数 */
  networksCreated: number
  /** 新建的卷数 */
  volumesCreated: number
  /** 删除的卷数（只有显式要求时才非零） */
  volumesRemoved: number
}

/**
 * 资源任务的快照（编排项目与容器重建共用同一套契约）。
 *
 * `resourceKind` 区分资源类型（compose / container），
 * `resourceName` 是资源名（编排项目名或容器名）。
 */
export interface ResourceTaskSnapshot {
  /** 任务标识（客户端生成的进度令牌） */
  taskId: string
  /** 所属主机名 */
  hostName: string
  /** 资源类型（compose / container） */
  resourceKind: string
  /** 资源名称（编排项目名或容器名） */
  resourceName: string
  /** 操作类型（deploy / update / stop / remove） */
  operation: string
  /** 状态 */
  status: ComposeTaskStatus
  /** 总体进度百分比（0–100）；无法确定时为 null（不是 0） */
  percent: number | null
  /** 当前步骤的简短描述 */
  step: string | null
  /** 失败时的业务错误码 */
  errorCode: number | null
  /** 失败原因 */
  errorMessage: string | null
  /** 警告 */
  warnings: string[]
  /** 成功时的结果摘要 */
  result: ComposeOperationResult | null
  /** 创建时刻（ISO 8601） */
  createdAt: string
  /** 最后更新时刻（ISO 8601） */
  updatedAt: string
}

/**
 * Compose 任务的受理结果。
 *
 * ⚠️ 部署类端点返回 **202**：部署可能要拉镜像（几分钟），
 * 而 HTTP 请求扛不住那么长——反代会把连接掐掉，
 * 客户端拿到的是「504 网关超时」而不是「部署失败」。
 */
export interface ResourceTaskAccepted {
  /** 任务标识 */
  taskId: string
  /** 任务当前状态 */
  status: string
  /** 队列中的位置；0 表示正在执行 */
  queuePosition: number
}

/**
 * Webhook 令牌信息。
 *
 * ⚠️ **`token` 只在生成 / 轮换的那一刻有值**，之后一律为 null——
 * 库里只存哈希，明文无法再看回来。界面上必须提示用户「请立刻保存」。
 */
export interface ComposeWebhookInfo {
  /** 是否已启用 */
  enabled: boolean
  /** 令牌提示（明文的前若干位） */
  tokenHint: string | null
  /** 令牌明文；只在生成 / 轮换的那一刻有值 */
  token: string | null
  /** 最近一次触发时间（ISO 8601） */
  lastUsedAt: string | null
}

/**
 * Compose 任务失败通知（SignalR `OnComposeProjectTaskFailed` 的载荷）。
 *
 * ⚠️ **只有失败才有通知**：成功时用户正盯着界面看着进度条走完，
 * 界面自己就会刷新；而失败可能发生在用户已经离开页面之后。
 */
export interface ComposeTaskFailureEvent {
  /** 所属主机名 */
  hostName: string
  /** Compose 项目名称 */
  composeName: string
  /** 操作类型（deploy / update / stop / remove） */
  operation: string
  /** 业务错误码 */
  errorCode: number
  /** 失败原因 */
  message: string
  /** 发生时刻（ISO 8601） */
  occurredAt: string
}

// ===== 告警与通知（0.11.0） =====

/** 告警类型（与后端 kebab-case 文本一致）。 */
export type AlertKind =
  | 'host-offline'
  | 'container-cpu'
  | 'container-memory'
  | 'container-network'
  | 'login-failure-surge'

/** 告警严重度。 */
export type AlertSeverity = 'info' | 'warning' | 'critical'

/** 通知渠道类型。 */
export type NotificationChannelKind = 'webhook' | 'email'

/** 站内通知来源。 */
export type NotificationSourceKind =
  | 'alert-fired'
  | 'container-died'
  | 'compose-task-failed'
  | 'image-update-available'
  | 'image-update-failed'

/** 告警规则。 */
export interface AlertRule {
  id: string
  hostId: string | null
  hostName: string | null
  kind: AlertKind
  enabled: boolean
  infoThreshold: number | null
  warningThreshold: number | null
  criticalThreshold: number | null
  severity: AlertSeverity
  consecutiveSamples: number
  windowSeconds: number | null
  cooldownSeconds: number
  channelIds: string[]
  createdAt: string
}

/** 新建 / 更新告警规则的请求。 */
export interface SaveAlertRuleRequest {
  id?: string
  host?: string | null
  kind: AlertKind
  enabled: boolean
  infoThreshold: number | null
  warningThreshold: number | null
  criticalThreshold: number | null
  severity: AlertSeverity
  consecutiveSamples: number
  windowSeconds: number | null
  cooldownSeconds: number
  channelIds: string[]
}

/** 通知渠道（**不含令牌 / 密码**）。 */
export interface NotificationChannel {
  id: string
  name: string
  kind: NotificationChannelKind
  enabled: boolean
  webhookUrl: string | null
  hasWebhookToken: boolean
  emailRecipients: string[] | null
}

/** 新建 / 更新通知渠道的请求。 */
export interface SaveNotificationChannelRequest {
  id?: string
  name: string
  kind: NotificationChannelKind
  enabled: boolean
  webhookUrl?: string | null
  webhookBearerToken?: string | null
  emailRecipients?: string[] | null
}

/** 站内通知。 */
export interface NotificationDto {
  id: string
  sourceKind: NotificationSourceKind
  severity: AlertSeverity
  messageKey: string
  params: Record<string, string | number | boolean | null>
  hostId: string | null
  hostName: string | null
  read: boolean
  readAt: string | null
  occurredAt: string
}

/** 通知分页结果。 */
export interface NotificationListResult {
  items: NotificationDto[]
  total: number
  unread: number
  pageIndex: number
  pageSize: number
}

/** 通知列表查询。 */
export interface NotificationQuery {
  unreadOnly?: boolean | null
  severity?: AlertSeverity | null
  sourceKind?: NotificationSourceKind | null
  search?: string | null
  pageIndex?: number
  pageSize?: number
}

/** SignalR `OnNotification` 的载荷。 */
export interface NotificationPayload {
  id: string
  sourceKind: NotificationSourceKind
  severity: AlertSeverity
  messageKey: string
  paramsJson: string
  hostId: string | null
  hostName: string | null
  occurredAt: string
}

/* ==================================================================
 * 团队（0.13.0）
 *
 * **团队只收窄、不扩权**：给团队授角色只是设定成员在已授权作用域内的权限上限；
 * 成员的个人授权仍写在用户侧的角色分配里（或由「同步到成员」显式写入）。
 * 加入团队**不会**自动获得权限。
 * ================================================================== */

/** 团队列表项。 */
export interface TeamSummary {
  id: string
  /** 团队标识（唯一，不区分大小写） */
  name: string
  /** 可读名称；可为空 */
  displayName: string | null
  /** 备注；可为空 */
  description: string | null
  /** 当前成员数 */
  memberCount: number
  /** 当前团队角色授权数（权限上限的条数） */
  roleAssignmentCount: number
  /** 创建时间（ISO 8601） */
  creationTime: string
}

/** 团队成员摘要。 */
export interface TeamMemberSummary {
  userId: string
  username: string
  /** 加入时间（ISO 8601） */
  joinedAt: string
  /** 账号是否已停用 */
  isDisabled: boolean
  /** 账号是否必须先改密 */
  mustChangePassword: boolean
}

/** 团队角色授权摘要（**权限上限**，不是授权来源）。 */
export interface TeamRoleAssignmentSummary {
  id: string
  roleId: string
  role: string
  roleDisplayName: string | null
  /** 作用域主机 id；null = 全局 */
  hostId: string | null
  /** 作用域主机名；null = 全局 */
  hostName: string | null
  /** 容器完整 id；null = 非容器级 */
  containerId: string | null
}

/** 团队详情（成员 + 角色授权）。 */
export interface TeamDetail {
  summary: TeamSummary
  members: TeamMemberSummary[]
  roleAssignments: TeamRoleAssignmentSummary[]
}

/** 团队分页结果。 */
export interface TeamListResult {
  items: TeamSummary[]
  total: number
  pageIndex: number
  pageSize: number
}

/** 团队权限同步到成员的结果。 */
export interface TeamSyncResult {
  /** 实际写入（新建）的分配条数 */
  assigned: number
  /** 已存在而跳过的分配条数 */
  skipped: number
  /** 被同步的成员数 */
  members: number
}

/** 传输任务状态取值（与后端字符串逐字一致）。 */
export type TransferJobStatusValue = 'queued' | 'running' | 'succeeded' | 'failed' | 'canceled'

/**
 * 导出任务的受理结果。
 *
 * `reused` 为 `true` 表示命中了**正在跑的同一个导出**——界面不该把它当成新任务提示。
 */
export interface TransferJobAccepted {
  jobId: string
  status: string
  reused: boolean
}

/**
 * 导出任务状态。
 *
 * ⚠️ **权威状态在这里，SignalR 只是提示**：连接断开时界面仍应能靠轮询 `status` 收敛。
 * `downloadUrl` 是**带一次性票据**的地址，不要把令牌抽出来自己拼。
 */
export interface TransferJobStatus {
  jobId: string
  /** `image.export` / `container.export` */
  operation: string
  status: TransferJobStatusValue
  /** 0–100；为 `null` 表示后端还说不准进度 */
  percent: number | null
  /** 当前阶段的可读说明 */
  step: string | null
  errorCode: number | null
  errorMessage: string | null
  /** 一次性下载地址；仅 `succeeded` 时有值 */
  downloadUrl: string | null
  fileName: string | null
  sizeBytes: number | null
  /** 产物与票据的过期时刻（UTC） */
  expiresAt: string
}

/** 镜像导入结果（`docker load`）。 */
export interface ImageImportResult {
  /** 导入（或已存在）的镜像引用 */
  images: string[]
  /** 守护进程返回的消息条数（用于诊断「什么都没导入」） */
  messageCount: number
}

/** 容器导入结果（`docker import`）。 */
export interface ContainerImportResult {
  imageId: string
  repository: string | null
  tag: string | null
  /** 守护进程的提示（不是错误） */
  warnings: string[]
}

/** 容器提交（commit 成镜像）的结果。 */
export interface CommitContainerResult {
  imageId: string
  repository: string
  tag: string
}

/**
 * 文件 / 目录条目（容器与卷共用同一形状）。
 *
 * `kind` 是契约值（`file` / `directory` / `symlink` / `other`），**不是**布尔——
 * 「符号链接」既不是普通文件也不是目录，用布尔表达会把它归错类。
 */
export interface FileEntry {
  name: string
  /** 规范化后的绝对路径（以 `/` 开头） */
  path: string
  kind: FileEntryKind
  sizeBytes: number
  /** 修改时间（UTC）；未知时为 `null` */
  modifiedAt: string | null
  /** 指向自身的符号链接目标；不是链接时为 `null` */
  linkTarget: string | null
  /** 权限位文本（如 `drwxr-xr-x`）；拿不到时为 `null` */
  mode: string | null
}

/** 文件条目类型。 */
export type FileEntryKind = 'file' | 'directory' | 'symlink' | 'other'

/**
 * 目录列举结果。
 *
 * `truncated` 为 `true` 表示条目数超过上限被截断——界面必须提示，
 * 否则用户会以为目录里就这么多东西。
 */
export interface FileListResult {
  path: string
  /** 父目录路径；根目录为 `null`（界面据此决定面包屑要不要给「上一级」） */
  parentPath: string | null
  entries: FileEntry[]
  truncated: boolean
}

/** 容器定义的输出格式。 */
export type ContainerRunSpecFormat = 'dockerRun' | 'composeYaml'

/** 容器定义生成结果。 */
export interface ContainerRunSpec {
  format: ContainerRunSpecFormat
  content: string
}

/** 编排项目原文导出结果。 */
export interface ComposeExportResult {
  name: string
  content: string
}

// ===== 环境变量与密钥（0.15.0） =====

/**
 * 变量作用域。
 *
 * **只有两档**：`global`（对所有 Compose 项目生效）与 `project`（只对一个项目生效）。
 * 后端用 CHECK 约束锁死了「有主机但没有项目名」这种半截作用域，前端也不提供它。
 */
export type EnvVariableScope = 'global' | 'project'

/**
 * 环境变量投影。
 *
 * ⚠️ **值永远不在响应里**：`hasValue` 表示「设过值」，`valueMasked` 是界面用的遮罩串。
 * 这不是「后端忘了返回」——变量里常存口令，而响应会进浏览器缓存与日志。
 */
export interface EnvVariableDto {
  name: string
  scope: EnvVariableScope
  /** 项目级变量的主机名；全局变量为 null */
  hostName: string | null
  /** 项目级变量的 Compose 项目名；全局变量为 null */
  composeName: string | null
  /** 密钥：界面遮罩显示，且**永不可被 Webhook 覆盖** */
  isSecret: boolean
  /** 是否允许被 Webhook 的查询串覆盖（密钥恒为 false） */
  webhookOverridable: boolean
  description: string | null
  hasValue: boolean
  /** 界面直接展示的遮罩串（后端给，前端不自己拼） */
  valueMasked: string | null
}

/** 某个 Compose 项目可见的变量集合。 */
export interface ComposeVariablesResponse {
  /** 项目自己的变量 */
  project: EnvVariableDto[]
  /** 从全局继承来的变量 */
  inherited: EnvVariableDto[]
  /**
   * Compose 文件引用了、但**没有定义**的变量名。
   *
   * 后端在部署时会直接报 `1908`（而不是替换成空串），所以这里必须在界面上
   * 提前告警——否则用户点「部署」才看到失败，而失败原因是「某处少了一个变量」。
   */
  undefined: string[]
}

/** 新增 / 修改变量的请求（`value` 省略表示「不改值」）。 */
export interface SaveEnvVariableRequest {
  name: string
  value?: string | null
  isSecret: boolean
  webhookOverridable: boolean
  description?: string | null
}

// ===== 镜像自动更新（0.15.0） =====

/** 执行模式：只通知 / 拉取并重建。 */
export type ImageUpdateMode = 'notify' | 'auto'

/** 检查结论。`unknown`（还没查过）与 `up-to-date`（查过确实最新）是两件事。 */
export type ImageUpdateState =
  | 'unknown'
  | 'up-to-date'
  | 'update-available'
  | 'applied'
  | 'failed'

/** 镜像自动更新策略。 */
export interface ImageUpdatePolicy {
  id: string
  imageReference: string
  mode: ImageUpdateMode
  enabled: boolean
  state: ImageUpdateState
  /** 上次确认过的远端摘要；null = 尚未建立基线 */
  baselineDigest: string | null
  /** 最近一次探测到的远端摘要 */
  remoteDigest: string | null
  /** 失败原因 / 已应用说明 */
  message: string | null
  lastCheckedAt: string | null
  lastAppliedAt: string | null
}

/**
 * 单个容器的镜像更新结论。
 *
 * `state` 有**四档**，`undeterminable` 必须与 `failed` 分开：
 * 前者是「查不到」（镜像固定在摘要上 / 本地镜像没有仓库摘要 / 仓库要认证或不可达），
 * 后者是「检查本身出错」。合成一档的后果是列表上出现一片红色，
 * 用户从此不再相信这一列——而它们需要的处置完全不同。
 */
export type ContainerImageUpdateState =
  | 'unchecked'
  | 'current'
  | 'available'
  | 'undeterminable'
  | 'failed'

/** 「查不到」与「检查出错」的具体原因（kebab-case）。 */
export type ContainerImageUpdateReason =
  | 'none'
  | 'digest-pinned'
  | 'no-repo-digest'
  | 'no-image-reference'
  | 'registry-not-found'
  | 'registry-unauthorized'
  | 'registry-rate-limited'
  | 'registry-unreachable'
  | 'probe-failed'

/** 立即检查的结果。 */
export interface ContainerImageUpdateResult {
  containerId: string
  state: ContainerImageUpdateState
  /** 容器用的镜像引用（仓库名 + 标签，或固定摘要）。 */
  imageReference: string | null
  /** 本地镜像的仓库摘要（`sha256:…`）。 */
  localDigest: string | null
  /** 仓库里该标签当前的摘要（`sha256:…`）。 */
  remoteDigest: string | null
  /** 查不到 / 出错的原因（`state` 为 `current` / `available` 时是 `none`）。 */
  reason: ContainerImageUpdateReason | null
  /** 本次检查的完成时刻（UTC）。 */
  checkedAt: string | null
  /** 容器名（后端已去掉 Docker 内部的前导斜杠）。 */
  containerName: string | null
  /**
   * 仓库里这个标签当前指向的版本的发布时间（UTC）；查不到时为空。
   *
   * ⚠️ 它是**附注**，不是结论：拿不到不影响「有没有更新」的判定，
   * 因此为空时界面不显示这一行，而不是显示成「未知」。
   */
  publishedAt: string | null
}

/** 单个容器的「拉取并重建」结果。 */
export interface ContainerImageUpdateApplyResult {
  containerId: string
  name: string
  /** `updated` = 已重建；`failed` = 失败；`skipped` = 跳过（原因见 `message`）。 */
  status: 'updated' | 'failed' | 'skipped'
  message: string | null
  /** 重建后的新容器 ID。 */
  newContainerId: string | null
  /** 让位保留的旧容器 ID（`whalefleet-replaced-…`）——回滚的后手。 */
  replacedContainerId: string | null
  running: boolean
}

export interface ImageUpdateCheckResult {
  policy: ImageUpdatePolicy
  recreatedContainers: number
}
