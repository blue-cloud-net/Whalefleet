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
/// </remarks>
/// <param name="Available">当前是否有可用的宿主机指标（有采样即为真）。</param>
/// <param name="LastSeenAt">平台最近一次<b>收到</b>该主机采样的时刻（接收时刻，不是 Agent 的采样时刻）。</param>
/// <param name="Current">最近一次采样；从未上报过时为 <see langword="null"/>。</param>
/// <param name="History">最近的采样序列（由旧到新，最多 60 条）；从未上报过时为空。</param>
public sealed record HostMetricsView(
    bool Available,
    DateTimeOffset? LastSeenAt,
    HostMetricsSnapshot? Current,
    IReadOnlyList<HostMetricsSnapshot> History);