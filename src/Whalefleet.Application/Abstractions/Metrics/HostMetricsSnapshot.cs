namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 一次宿主机指标采样的<b>对外投影</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么不直接用 Agent 的传输结构</b>：那是进程间传输契约，
/// 属于 <c>Agent.Transport</c>；应用层不该依赖它。对外投影放在应用层，
/// 传输结构到投影的转换落在基础设施层——依赖方向保持单向。</para>
/// <para><b>新增字段一律是可选成员，且追加在末尾</b>（0.19 阶段二）：
/// 旧数据（历史序列里已经存下来的旧采样）反序列化时这些成员为 <see langword="null"/>，
/// 界面按「旧采样没有这项能力」处理，而不是把它当成 0。</para>
/// </remarks>
/// <param name="Load1">1 分钟平均负载。</param>
/// <param name="Load5">5 分钟平均负载。</param>
/// <param name="Load15">15 分钟平均负载。</param>
/// <param name="BootTimeSeconds">启动时间（Unix 秒）。</param>
/// <param name="TimeSeconds">采样时刻（Unix 秒，带小数）。</param>
/// <param name="Cpu">各 CPU 核的累计时间。</param>
/// <param name="Memory">内存字段。</param>
/// <param name="Disk">被测文件系统的容量口径；采集不到时为 <see langword="null"/>。</param>
/// <param name="Network">参与聚合的网卡累计收发字节；采集不到时为 <see langword="null"/>。</param>
/// <param name="Items">逐项状态与原因码；旧采样没有这一项时为 <see langword="null"/>。</param>
/// <param name="Source">采集来源（<c>platform-local</c> / <c>agent-direct</c> / <c>agent-edge</c>）。</param>
/// <param name="NetworkRxBytesPerSecond">
/// 参与聚合的网卡<b>累计接收速率</b>（字节/秒）；无法计算时为 <see langword="null"/>。
/// </param>
/// <param name="NetworkTxBytesPerSecond">
/// 参与聚合的网卡<b>累计发送速率</b>（字节/秒）；无法计算时为 <see langword="null"/>。
/// </param>
/// <remarks>
/// <para><b>为什么速率在平台侧算</b>：速率必须由<b>相邻两份同来源、同接口集合</b>的采样相减得到，
/// 而「同来源、同接口集合」这个前提只有持有完整序列的平台知道。
/// 平台在这里算 ⇒ 全站只有一处口径，前端只读不算。</para>
/// <para><b>拒绝规则与 CPU 使用率逐条对齐</b>（重启 / 计数回退 / 无有效时间间隔），
/// 外加「接口集合变化」一条；任一条命中就是 <see langword="null"/>——
/// <b>不是 0</b>：「算不出来」与「确实没有流量」是两件事。</para>
/// </remarks>
public sealed record HostMetricsSnapshot(
    double Load1,
    double Load5,
    double Load15,
    long BootTimeSeconds,
    double TimeSeconds,
    IReadOnlyList<HostCpuSnapshot> Cpu,
    IReadOnlyList<HostMemorySnapshot> Memory,
    HostDiskSnapshot? Disk = null,
    IReadOnlyList<HostNetworkSnapshot>? Network = null,
    IReadOnlyList<HostMetricsItemStatus>? Items = null,
    string? Source = null,
    double? NetworkRxBytesPerSecond = null,
    double? NetworkTxBytesPerSecond = null);

/// <summary>
/// 单个 CPU 核、某个 mode 的累计时间（秒）。
/// </summary>
/// <param name="Cpu">CPU 编号。</param>
/// <param name="Mode">mode 名。</param>
/// <param name="Seconds">累计秒数。</param>
/// <param name="Guest">是否属于虚拟机时间那一族。</param>
public sealed record HostCpuSnapshot(string Cpu, string Mode, double Seconds, bool Guest);

/// <summary>
/// 一个内存字段。
/// </summary>
/// <param name="Key">字段名（带单位的已含 <c>_bytes</c> 后缀）。</param>
/// <param name="Value">字段值。</param>
public sealed record HostMemorySnapshot(string Key, double Value);

/// <summary>
/// 被测文件系统的容量口径。
/// </summary>
/// <param name="Path">被测路径（同一文件系统上的任意路径）。</param>
/// <param name="TotalBytes">文件系统总容量。</param>
/// <param name="UsedBytes">已用空间。</param>
/// <param name="AvailableBytes">非特权用户可用的剩余空间（与 <c>df</c> 的 <c>Avail</c> 列同口径）。</param>
/// <param name="UsedPercent">使用率（0–100）。</param>
public sealed record HostDiskSnapshot(
    string Path,
    double TotalBytes,
    double UsedBytes,
    double AvailableBytes,
    double UsedPercent);

/// <summary>
/// 一个网卡的累计收发字节。
/// </summary>
/// <param name="Name">接口名。</param>
/// <param name="RxBytes">累计接收字节。</param>
/// <param name="TxBytes">累计发送字节。</param>
public sealed record HostNetworkSnapshot(string Name, double RxBytes, double TxBytes);
