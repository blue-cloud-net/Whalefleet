namespace Whalefleet.Application.Containers;

/// <summary>
/// 单个容器的占用条目。
/// </summary>
/// <param name="ContainerId">容器标识。</param>
/// <param name="ContainerName">容器名。</param>
/// <param name="Image">镜像名。</param>
/// <param name="State">容器状态（如 <c>running</c>）。</param>
/// <param name="CpuPercent">
/// CPU 占用百分比（<b>单核 100%</b>，多核可超过 100）。
/// 首帧尚未到达时为 <see langword="null"/>。
/// </param>
/// <param name="MemoryUsage">内存占用字节数；未采到时为 <see langword="null"/>。</param>
/// <param name="MemoryLimit">
/// 内存上限字节数；守护进程未设限时为 <b>0</b>（不是 <see langword="null"/>），
/// 未采到时为 <see langword="null"/>。
/// </param>
/// <param name="NetworkRxBytesPerSecond">
/// 接收速率（字节/秒）。需要前后两帧才能算出，因此**首帧为 <see langword="null"/>**。
/// </param>
/// <param name="NetworkTxBytesPerSecond">发送速率（字节/秒）；首帧同样为 <see langword="null"/>。</param>
/// <param name="SampleTimestamp">采样时刻（UTC）；未采到时为 <see langword="null"/>。</param>
/// <remarks>
/// <para><b>为什么值可以是 null</b>：订阅刚建立时采样泵可能还没跑出第一帧，
/// 此时容器**确实存在且正在运行**，只是「还没采到数」。
/// 这与「采不到」是两件事——界面要显示「采集中」而不是 0，也不是「—」。</para>
/// <para><b>为什么 CPU 是百分比而 Prometheus 侧是累计秒</b>：两者口径不同、不可换算。
/// 本条目是站内口径（可直接显示），Prometheus 的 <c>container_*</c> 序列是 cAdvisor 累计量口径。</para>
/// </remarks>
public sealed record ContainerUsageEntry(
    string ContainerId,
    string ContainerName,
    string Image,
    string State,
    double? CpuPercent,
    long? MemoryUsage,
    long? MemoryLimit,
    double? NetworkRxBytesPerSecond,
    double? NetworkTxBytesPerSecond,
    DateTimeOffset? SampleTimestamp);

/// <summary>
/// 一台主机的容器占用快照。
/// </summary>
/// <param name="Containers">参与统计的容器条目。</param>
/// <param name="SampledCount">实际建立采样订阅的容器数。</param>
/// <param name="RunningCount">当前用户**可见**的运行中容器数。</param>
/// <param name="Truncated">
/// 是否因为**超过每主机采样上限**而被截断。
/// ⚠️ **订阅失败不算截断**：那种情况只体现为「<paramref name="SampledCount"/> 小于
/// <paramref name="RunningCount"/>」——否则界面会在上限远未达到时也提示「已达采样上限」。
/// </param>
/// <remarks>
/// <para><b>为什么两个计数要分开</b>：<paramref name="RunningCount"/> 是可见的运行中容器总数，
/// <paramref name="SampledCount"/> 是实际在采样的那部分。两者不等说明<b>采样覆盖率不足</b>，
/// 界面必须如实标注——把「采样了 100 个」说成「全机 100 个」是失实。</para>
/// <para><b>为什么不可见的容器不计入任何计数</b>：容器级权限过滤先于计数，
/// 否则「不可见容器有多少个」本身就是信息泄露。</para>
/// </remarks>
public sealed record ContainerUsageResult(
    IReadOnlyList<ContainerUsageEntry> Containers,
    int SampledCount,
    int RunningCount,
    bool Truncated);
