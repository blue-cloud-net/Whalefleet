using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Metrics;

/// <summary>
/// 平台**本地**宿主机指标采集器：读本机的 <c>/proc</c> 与探针目录，产出一次采样。
/// </summary>
/// <remarks>
/// <para><b>采样实现与 Agent 共用同一份</b>（<see cref="HostMetricsSampler"/>）：
/// 平台自采与 Agent 上报若走两套实现，同一台机器的两条数据迟早对不上，
/// 而用户无从判断该信哪一个。</para>
/// <para>本类只负责<b>把选项翻译成采样器</b>：路径从哪来、要不要标记探针路径不匹配。</para>
/// </remarks>
public sealed class LocalHostMetricsCollector(LocalHostMetricsOptions options, TimeProvider time)
{
    private readonly HostMetricsSampler _sampler = new(
        time,
        options.DiskProbePath,
        options.NetworkDevicePath,
        options.NetworkInterfaces);

    /// <summary>
    /// 采集一次宿主机指标。
    /// </summary>
    /// <param name="diskPathMismatch">
    /// 探针目录与 Docker 数据根目录<b>不在同一个文件系统</b>。
    /// </param>
    /// <returns>本次采样。</returns>
    /// <exception cref="IOException">读取 <c>/proc</c> 失败。</exception>
    public HostMetricsSample Collect(bool diskPathMismatch = false) =>
        this._sampler.Collect(diskPathMismatch);
}
