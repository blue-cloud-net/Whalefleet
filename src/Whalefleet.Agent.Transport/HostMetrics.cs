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
/// </remarks>
/// <param name="Cpu">各 CPU 核的累计时间。</param>
/// <param name="Load1">1 分钟平均负载。</param>
/// <param name="Load5">5 分钟平均负载。</param>
/// <param name="Load15">15 分钟平均负载。</param>
/// <param name="BootTimeSeconds">启动时间（Unix 秒）。</param>
/// <param name="TimeSeconds">采样时刻的 Unix 秒（带小数）。</param>
/// <param name="Memory">内存字段。</param>
public sealed record HostMetricsSample(
    IReadOnlyList<CpuTimeSample> Cpu,
    double Load1,
    double Load5,
    double Load15,
    long BootTimeSeconds,
    double TimeSeconds,
    IReadOnlyList<MemorySample> Memory);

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