using Whalefleet.Agent.Transport;

namespace Whalefleet.Agent;

/// <summary>
/// 宿主机指标采集器：产出一次采样。
/// </summary>
/// <remarks>
/// <para><b>采样实现与平台本地采集共用同一份</b>（<see cref="HostMetricsSampler"/>）：
/// 两条路报上来的数必须逐字一致，否则用户没法判断哪条可信。</para>
/// <para><b>容器内的口径提醒</b>：Agent 跑在容器里时，<c>/proc/stat</c> 与
/// <c>/proc/meminfo</c> 默认呈现的是<b>宿主机</b>的 CPU 与内存（除非用了 lxcfs 之类的
/// 虚拟化文件系统）。这与 node_exporter 跑在容器里的行为一致，
/// 因此面板上「主机视角」是准的，「容器视角」不是。</para>
/// </remarks>
internal sealed class HostMetricsCollector(
    TimeProvider time,
    string diskProbePath,
    string networkDevicePath,
    IReadOnlyList<string>? networkInterfaces = null)
{
    private readonly HostMetricsSampler _sampler = new(
        time,
        diskProbePath,
        networkDevicePath,
        networkInterfaces);

    /// <summary>
    /// 采集一次宿主机指标。
    /// </summary>
    /// <returns>本次采样。</returns>
    /// <exception cref="IOException">读取 <c>/proc</c> 失败。</exception>
    /// <remarks>
    /// <b>失败要抛出去</b>：调用方（直连拉取 / 边缘上报）据此判定「本次没有指标」，
    /// 而不是把一份半截数据当成真的送上去。
    /// </remarks>
    public HostMetricsSample Collect() => this._sampler.Collect();
}
