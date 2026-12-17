namespace Whalefleet.Agent.Transport;

/// <summary>
/// 一次宿主机指标采样（Agent → 平台的传输契约）。
/// </summary>
/// <remarks>
/// <para><b>刻意不落库</b>：采样只在内存里保留「最近一次 + 最近 60 次」，
/// 平台重启后由 Agent 重新上报即可——监控数据没有审计价值，
/// 而把它写进 SQLite 只会给数据库凭空添一张高频写入的表。</para>
/// <para><b>字段名即 JSON 名</b>：本记录经 SignalR 的 JSON 协议传输，
/// 属性名直接决定线上协议，两端必须同时升级。</para>
/// <para><b>新增字段一律是可选成员，且追加在末尾</b>（0.19 阶段二）：
/// 旧 Agent 发出的 JSON 没有这些成员 ⇒ 反序列化得到 <see langword="null"/> ⇒
/// 平台按「旧 Agent 缺能力」处理；新 Agent 发出的 JSON 多出这些成员 ⇒
/// 旧平台反序列化时忽略它们（System.Text.Json 默认忽略未知成员）⇒ 混合版本不因附加字段断开。
/// <b>绝不能把新字段插在中间</b>：那会改变位置参数的含义，让旧数据被解读成另一种含义。</para>
/// </remarks>
/// <param name="Cpu">各 CPU 核的累计时间。</param>
/// <param name="Load1">1 分钟平均负载。</param>
/// <param name="Load5">5 分钟平均负载。</param>
/// <param name="Load15">15 分钟平均负载。</param>
/// <param name="BootTimeSeconds">启动时间（Unix 秒）。</param>
/// <param name="TimeSeconds">采样时刻的 Unix 秒（带小数）。</param>
/// <param name="Memory">内存字段。</param>
/// <param name="Disk">被测文件系统的容量口径；采集不到时为 <see langword="null"/>。</param>
/// <param name="Network">参与聚合的网卡累计收发字节；采集不到时为 <see langword="null"/>。</param>
/// <param name="Items">逐项状态与原因码；旧 Agent 不提供。</param>
/// <param name="Source">采集来源（<c>agent-direct</c> / <c>agent-edge</c>）。</param>
public sealed record HostMetricsSample(
    IReadOnlyList<CpuTimeSample> Cpu,
    double Load1,
    double Load5,
    double Load15,
    long BootTimeSeconds,
    double TimeSeconds,
    IReadOnlyList<MemorySample> Memory,
    DiskSample? Disk = null,
    IReadOnlyList<NetworkInterfaceSample>? Network = null,
    IReadOnlyList<MetricItemStatus>? Items = null,
    string? Source = null);

/// <summary>
/// 单个 CPU 核、某个 mode 的累计时间（秒）。
/// </summary>
/// <param name="Cpu">CPU 编号（<c>"0"</c>、<c>"1"</c>…）。</param>
/// <param name="Mode">
/// mode 名。普通累计时间是 <c>user</c> / <c>nice</c> / <c>system</c> / <c>idle</c> /
/// <c>iowait</c> / <c>irq</c> / <c>softirq</c> / <c>steal</c>；
/// 虚拟机时间那一族沿用 node_exporter 的口径，mode 是 <c>user</c> 与 <c>nice</c>。
/// </param>
/// <param name="Seconds">累计秒数（单调递增的累计量，不是瞬时值）。</param>
/// <param name="Guest">
/// 是否属于虚拟机时间那一族（对应 <c>node_cpu_guest_seconds_total</c>）。
/// </param>
/// <remarks>
/// <b>为什么要单独一个标志位</b>：两族的 mode 名有重叠（都是 user / nice），
/// 只靠 mode 无法区分族——而它们对应的是<b>两个不同的指标名</b>。
/// </remarks>
public sealed record CpuTimeSample(string Cpu, string Mode, double Seconds, bool Guest = false);

/// <summary>
/// 一个内存字段。
/// </summary>
/// <param name="Key">
/// 字段名。<b>带单位的键已带 <c>_bytes</c> 后缀</b>（如 <c>MemTotal_bytes</c>），
/// 无单位的计数键保持原样（如 <c>HugePages_Total</c>）——与 node_exporter 一致。
/// </param>
/// <param name="Value">字段值（带单位的已换算成字节）。</param>
public sealed record MemorySample(string Key, double Value);

/// <summary>
/// 被测文件系统的容量口径（0.19 阶段二）。
/// </summary>
/// <param name="Path">被测路径（同一文件系统上的任意路径，通常是 Docker 数据根目录的探测点）。</param>
/// <param name="TotalBytes">文件系统总容量（<c>f_blocks × f_frsize</c>）。</param>
/// <param name="UsedBytes">已用空间（<c>(f_blocks − f_bfree) × f_frsize</c>）。</param>
/// <param name="AvailableBytes">
/// 非特权用户可用的剩余空间（<c>f_bavail × f_frsize</c>）——
/// 与 Linux <c>df</c> 的「Avail」列同口径，因此使用率可以直接对照 <c>df -P</c>。
/// </param>
/// <param name="UsedPercent">使用率（0–100），按 <c>已用 / (已用 + 可用)</c> 计算。</param>
public sealed record DiskSample(
    string Path,
    double TotalBytes,
    double UsedBytes,
    double AvailableBytes,
    double UsedPercent);

/// <summary>
/// 一个网卡的累计收发字节（0.19 阶段二）。
/// </summary>
/// <param name="Name">接口名。</param>
/// <param name="RxBytes">累计接收字节。</param>
/// <param name="TxBytes">累计发送字节。</param>
/// <remarks>
/// <b>给累计量而不是速率</b>：速率必须由<b>相邻两份同来源、同接口集合</b>的采样相减得到，
/// 而「同来源、同接口集合」这个前提只有采集端知道。累计量原样上报，
/// 由平台在拥有完整序列的一侧做差分。
/// </remarks>
public sealed record NetworkInterfaceSample(string Name, double RxBytes, double TxBytes);

/// <summary>
/// 一项指标的状态（0.19 阶段二）。
/// </summary>
/// <param name="Item">指标名（<c>cpu</c> / <c>memory</c> / <c>load</c> / <c>disk</c> / <c>network</c>）。</param>
/// <param name="State">
/// 状态（<c>ok</c> / <c>missing</c> / <c>unsupported</c> / <c>awaiting-sample</c> /
/// <c>disabled</c> / <c>failed</c>）。
/// </param>
/// <param name="Reason">
/// 原因码（见 <see cref="MetricItemReasons"/>）；无原因时为 <see langword="null"/>。
/// </param>
/// <remarks>
/// <b>状态与原因码都用字符串</b>：枚举在 SignalR 的 JSON 协议里默认按数字传输，
/// 两端版本不一致时数字的含义会漂（新增一个枚举值插在中间就全错）。
/// 字符串则可以「不认识就当未知」——老平台读到新原因码时原样透传给界面即可。
/// </remarks>
public sealed record MetricItemStatus(string Item, string State, string? Reason = null);

/// <summary>
/// 指标项名（传输层常量）。
/// </summary>
public static class MetricItems
{
    /// <summary>
    /// CPU 使用率指标项名。
    /// </summary>
    public const string Cpu = "cpu";

    /// <summary>
    /// 内存使用量指标项名。
    /// </summary>
    public const string Memory = "memory";

    /// <summary>
    /// 负载指标项名。
    /// </summary>
    public const string Load = "load";

    /// <summary>
    /// 磁盘使用量指标项名。
    /// </summary>
    public const string Disk = "disk";

    /// <summary>
    /// 网络流量指标项名。
    /// </summary>
    public const string Network = "network";
}

/// <summary>
/// 指标状态（传输层常量）。
/// </summary>
public static class MetricItemStates
{
    /// <summary>
    /// 采样成功且数值有效。
    /// </summary>
    public const string Ok = "ok";

    /// <summary>
    /// 数据源缺失（例如未挂载只读映射）。
    /// </summary>
    public const string Missing = "missing";

    /// <summary>
    /// 当前平台不支持该指标。
    /// </summary>
    public const string Unsupported = "unsupported";

    /// <summary>
    /// 尚未收到第一份采样。
    /// </summary>
    public const string AwaitingSample = "awaiting-sample";

    /// <summary>
    /// 该指标已被显式关闭。
    /// </summary>
    public const string Disabled = "disabled";

    /// <summary>
    /// 采样过程失败。
    /// </summary>
    public const string Failed = "failed";
}

/// <summary>
/// 缺值原因码（传输层常量）。
/// </summary>
/// <remarks>
/// 这些码是**给界面看的**：界面据此给出一句人话（「没挂载只读映射」「网卡名对不上」）
/// 或一个配置帮助入口，而不是把「不知道」统统显示成同一句「暂无数据」。
/// </remarks>
public static class MetricItemReasons
{
    /// <summary>
    /// 采集未开启（配置里 <c>Enabled=false</c>）。
    /// </summary>
    public const string CollectionDisabled = "collection-disabled";

    /// <summary>
    /// 缺少只读映射（容器里那个路径根本不存在）。
    /// </summary>
    public const string NotMounted = "not-mounted";

    /// <summary>
    /// 权限不足（映射存在但读不了）。
    /// </summary>
    public const string PermissionDenied = "permission-denied";

    /// <summary>
    /// 路径配置与实际不符（挂的目录不是 Docker 数据根目录所在的文件系统）。
    /// </summary>
    public const string PathMismatch = "path-mismatch";

    /// <summary>
    /// 配置的网卡不存在。
    /// </summary>
    public const string InterfaceMissing = "interface-missing";

    /// <summary>
    /// 旧 Agent 不具备该能力。
    /// </summary>
    public const string AgentTooOld = "agent-too-old";

    /// <summary>
    /// 当前平台 / 部署方式不支持该采集。
    /// </summary>
    public const string UnsupportedPlatform = "unsupported-platform";

    /// <summary>
    /// 还需要下一份样本才能算出（区间型指标的第一帧）。
    /// </summary>
    public const string AwaitingSample = "awaiting-sample";

    /// <summary>
    /// 内容解析失败。
    /// </summary>
    public const string ParseFailed = "parse-failed";
}

/// <summary>
/// 采集来源（传输层常量）。
/// </summary>
/// <remarks>
/// <para>Agent 只能上报<b>自己这一种</b>来源（直连或 Edge）；
/// 「平台本地采集」是平台自己的事，不进传输契约。</para>
/// <para><b>但最终生效的来源由平台判定</b>：同一条通道在平台看来是什么，
/// 只有平台知道——Agent 自报的来源只是它自己的视角。</para>
/// </remarks>
public static class MetricSources
{
    /// <summary>
    /// Agent 直连（平台主动拉取）。
    /// </summary>
    public const string AgentDirect = "agent-direct";

    /// <summary>
    /// Agent Edge（Agent 主动上报）。
    /// </summary>
    public const string AgentEdge = "agent-edge";
}
