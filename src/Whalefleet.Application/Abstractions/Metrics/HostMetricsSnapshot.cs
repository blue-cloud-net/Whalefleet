namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 一次宿主机指标采样的<b>对外投影</b>。
/// </summary>
/// <remarks>
/// <para><b>为什么不直接用 Agent 的传输结构</b>：那是进程间传输契约，
/// 属于 <c>Agent.Transport</c>；应用层不该依赖它。对外投影放在应用层，
/// 传输结构到投影的转换落在基础设施层——依赖方向保持单向。</para>
/// </remarks>
/// <param name="Load1">1 分钟平均负载。</param>
/// <param name="Load5">5 分钟平均负载。</param>
/// <param name="Load15">15 分钟平均负载。</param>
/// <param name="BootTimeSeconds">启动时间（Unix 秒）。</param>
/// <param name="TimeSeconds">采样时刻（Unix 秒，带小数）。</param>
/// <param name="Cpu">各 CPU 核的累计时间。</param>
/// <param name="Memory">内存字段。</param>
public sealed record HostMetricsSnapshot(
    double Load1,
    double Load5,
    double Load15,
    long BootTimeSeconds,
    double TimeSeconds,
    IReadOnlyList<HostCpuSnapshot> Cpu,
    IReadOnlyList<HostMemorySnapshot> Memory);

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