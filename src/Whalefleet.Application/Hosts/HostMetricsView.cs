using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Application.Hosts;

/// <summary>
/// 单主机宿主机指标的查询视图（0.19.0）。
/// </summary>
/// <remarks>
/// <para><b>为什么不直接返回采样</b>：调用方要回答三个问题——
/// 「这台主机现在有没有指标」「数据有多旧」「有没有历史可以画曲线」，
/// 而采样本身只回答了第二个的一半。把这三个答案合成一个视图，
/// 调用方就不必先请求一次、再靠「字段是不是空」去推断。</para>
/// <para><b>不可采集时不给 0 值指标</b>：<see cref="Current"/> 为 <see langword="null"/>、
/// <see cref="History"/> 为空，而不是给一套全 0 的负载与内存——
/// 「不知道」不是「确实是 0」。</para>
/// <para><b>0.19 阶段二新增的三项都是可选成员</b>：来源、采集范围与逐项状态。
/// 它们的缺席表示「这一版采集器还不提供」，而不是「没有来源 / 没有范围 / 全部正常」。</para>
/// </remarks>
/// <param name="Available">当前是否有可用的宿主机指标（有采样即为真）。</param>
/// <param name="LastSeenAt">平台最近一次<b>收到</b>该主机采样的时刻（接收时刻，不是 Agent 的采样时刻）。</param>
/// <param name="Current">最近一次采样；从未上报过时为 <see langword="null"/>。</param>
/// <param name="History">最近的采样序列（由旧到新，最多 60 条）；从未上报过时为空。</param>
/// <param name="Source">采集来源（见 <see cref="HostMetricSources"/>）；旧采样没有这一项时为 <see langword="null"/>。</param>
/// <param name="Scope">采集范围（被测磁盘路径与参与聚合的网卡）；旧采样没有这一项时为 <see langword="null"/>。</param>
/// <param name="Items">逐项状态与原因码；旧采样没有这一项时为 <see langword="null"/>。</param>
public sealed record HostMetricsView(
    bool Available,
    DateTimeOffset? LastSeenAt,
    HostMetricsSnapshot? Current,
    IReadOnlyList<HostMetricsSnapshot> History,
    string? Source = null,
    HostMetricsScope? Scope = null,
    IReadOnlyList<HostMetricsItemStatus>? Items = null);

/// <summary>
/// 采集范围：这一批数据是「在哪儿、量的什么」。
/// </summary>
/// <param name="DiskPath">被测文件系统的路径；没有磁盘指标时为 <see langword="null"/>。</param>
/// <param name="NetworkInterfaces">参与聚合的网卡名；没有网络指标时为空。</param>
/// <remarks>
/// <b>为什么要有它</b>：磁盘使用率离开「测的是哪个文件系统」就没有意义
/// （容器里的 <c>/</c> 和宿主机的 <c>/</c> 完全是两回事）；
/// 网卡速率离开「统计了哪几个网卡」也无法核对。
/// </remarks>
public sealed record HostMetricsScope(string? DiskPath, IReadOnlyList<string> NetworkInterfaces);
