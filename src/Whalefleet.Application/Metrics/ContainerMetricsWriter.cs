using Docker.DotNet.Models;

using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Application.Metrics;

/// <summary>
/// 容器指标写入器：把 Docker 的采样帧翻译成 cAdvisor 兼容的 <c>container_*</c> 指标。
/// </summary>
/// <remarks>
/// <para><b>为什么名字照抄 cAdvisor</b>：现成的 Grafana 面板与告警规则是按 cAdvisor 的指标名写的，
/// 改名等于让所有外部资产全部作废。因此这里<b>逐字对齐</b> cAdvisor 的指标名与标签语义，
/// 只把 cAdvisor 的 <c>container</c> 标签（容器 ID，高基数）换成我们的 <c>host</c> 标签。</para>
/// <para><b>标签只有三个</b>：<c>host</c>（主机名）、<c>name</c>（容器名）、<c>image</c>（镜像名）。
/// 容器 ID 绝不进标签——它是高基数的，一台机器上跑几百个容器就会造出几百条序列。</para>
/// <para><b>累计量一律覆盖写</b>：CPU 时间与网络字节都是单调累计的，
/// 用累加会把「本次累计 3600 秒」写成「3600、7200、10800…」。</para>
/// <para><b>指标是旁路</b>：写入失败一律吞掉（由 <see cref="MetricsSink"/> 统一处理），
/// 绝不能让监控把采样流带崩。</para>
/// </remarks>
public sealed class ContainerMetricsWriter
{
    /// <summary>
    /// CPU 标签值：cAdvisor 的 CPU 累计时间只出「全部核合计」这一档。
    /// </summary>
    private const string _cpuTotal = "total";

    /// <summary>
    /// 写入一帧容器采样。
    /// </summary>
    /// <param name="hostName">主机名（<c>host</c> 标签）。</param>
    /// <param name="containerName">容器名（<c>name</c> 标签）。</param>
    /// <param name="image">镜像名（<c>image</c> 标签）。</param>
    /// <param name="createdSeconds">容器创建时间（Unix 秒）。</param>
    /// <param name="stats">采样帧。</param>
    /// <exception cref="ArgumentException">任一字符串参数为空。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="stats"/> 为 <see langword="null"/>。</exception>
    public static void Write(
        string hostName, string containerName, string image, long createdSeconds, ContainerStatsResponse stats)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(image);
        ArgumentNullException.ThrowIfNull(stats);

        MetricLabels identity = MetricLabels.Create(
            (MetricNames.LabelHost, hostName),
            (MetricNames.LabelName, containerName),
            (MetricNames.LabelImage, image));

        if (stats.CPUStats?.CPUUsage?.TotalUsage is { } totalUsage)
        {
            // Docker 给的是纳秒，cAdvisor 给的是秒。
            MetricsSink.SetCounterAbsolute(
                MetricNames.ContainerCpuUsageSecondsTotal,
                MetricLabels.Create(
                    (MetricNames.LabelHost, hostName),
                    (MetricNames.LabelName, containerName),
                    (MetricNames.LabelImage, image),
                    (MetricNames.LabelCpu, _cpuTotal)),
                totalUsage / 1_000_000_000.0);
        }

        if (stats.MemoryStats is { } memory)
        {
            double usage = memory.Usage ?? 0;

            MetricsSink.SetGauge(MetricNames.ContainerMemoryUsageBytes, identity, usage);
            MetricsSink.SetGauge(MetricNames.ContainerMemoryWorkingSetBytes, identity, WorkingSet(memory, usage));
            MetricsSink.SetGauge(MetricNames.ContainerSpecMemoryLimitBytes, identity, memory.Limit ?? 0);
        }

        if (stats.Networks is { Count: > 0 })
        {
            ulong received = 0;
            ulong transmitted = 0;

            foreach (NetworkStats network in stats.Networks.Values)
            {
                received += network.RxBytes;
                transmitted += network.TxBytes;
            }

            MetricsSink.SetCounterAbsolute(MetricNames.ContainerNetworkReceiveBytesTotal, identity, received);
            MetricsSink.SetCounterAbsolute(MetricNames.ContainerNetworkTransmitBytesTotal, identity, transmitted);
        }

        if (createdSeconds > 0)
        {
            MetricsSink.SetGauge(MetricNames.ContainerStartTimeSeconds, identity, createdSeconds);
        }
    }

    /// <summary>
    /// 移除某个容器的全部序列。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="containerName">容器名。</param>
    /// <param name="image">镜像名。</param>
    /// <remarks>
    /// <b>为什么必须删</b>：容器停止后若留着旧序列，Prometheus 永远收不到 stale marker，
    /// 面板上会一直显示一个已经不在的容器。
    /// </remarks>
    public static void Remove(string hostName, string containerName, string image)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(image);

        MetricLabels identity = MetricLabels.Create(
            (MetricNames.LabelHost, hostName),
            (MetricNames.LabelName, containerName),
            (MetricNames.LabelImage, image));

        MetricsSink.RemoveSeries(MetricNames.ContainerCpuUsageSecondsTotal, MetricLabels.Create(
            (MetricNames.LabelHost, hostName),
            (MetricNames.LabelName, containerName),
            (MetricNames.LabelImage, image),
            (MetricNames.LabelCpu, _cpuTotal)));

        MetricsSink.RemoveSeries(MetricNames.ContainerMemoryUsageBytes, identity);
        MetricsSink.RemoveSeries(MetricNames.ContainerMemoryWorkingSetBytes, identity);
        MetricsSink.RemoveSeries(MetricNames.ContainerSpecMemoryLimitBytes, identity);
        MetricsSink.RemoveSeries(MetricNames.ContainerNetworkReceiveBytesTotal, identity);
        MetricsSink.RemoveSeries(MetricNames.ContainerNetworkTransmitBytesTotal, identity);
        MetricsSink.RemoveSeries(MetricNames.ContainerStartTimeSeconds, identity);
    }

    /// <summary>
    /// 工作集 = 使用量 − 不活跃文件页。
    /// </summary>
    /// <param name="memory">内存采样。</param>
    /// <param name="usage">使用量（字节）。</param>
    /// <returns>工作集（字节）。</returns>
    /// <remarks>
    /// cAdvisor 的 <c>container_memory_working_set_bytes</c> 口径：扣掉可回收的文件页缓存，
    /// 剩下的才是真正占着的内存。拿不到 <c>inactive_file</c> 时退回使用量。
    /// </remarks>
    private static double WorkingSet(MemoryStats memory, double usage)
    {
        if (memory.Stats is { } stats && stats.TryGetValue("inactive_file", out ulong inactiveFile))
        {
            double workingSet = usage - inactiveFile;
            return workingSet > 0 ? workingSet : 0;
        }

        return usage;
    }
}