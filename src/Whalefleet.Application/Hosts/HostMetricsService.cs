using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Application.Hosts;

/// <summary>
/// 单主机宿主机指标的查询用例（0.19.0）。
/// </summary>
/// <remarks>
/// <para><b>权限不在这里判</b>：<c>CurrentHostMiddleware</c> 已经对带 <c>{hostId}</c> 的路由
/// 统一做了「主机存在吗（1300/404）」「这个人有权用它吗（1501/403）」，
/// 控制器可以直接信任路径里的主机名。</para>
/// </remarks>
public sealed class HostMetricsService(IHostMetricsStore store)
{
    private readonly IHostMetricsStore _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>
    /// 取某主机的宿主机指标视图。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <returns>指标视图；该主机从未上报过时，视图里没有任何指标值。</returns>
    /// <exception cref="ArgumentException"><paramref name="hostId"/> 为空。</exception>
    /// <remarks>
    /// <b>可用性按「有没有数据」判定</b>：平台判不出「这台主机是否具备采集能力」——
    /// <c>host_agents</c> 表不记录 Agent 版本，平台也不知道某台 Agent 有没有实现采集方法
    /// （直连拉取时旧 Agent 的调用失败会被静默吞掉）。因此
    /// <c>available</c> 只回答一个可验证的问题：<b>现在有没有可用的宿主机指标</b>。
    /// </remarks>
    public HostMetricsView GetView(string hostId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);

        HostMetricsSnapshot? current = this._store.Latest(hostId);
        DateTimeOffset? lastSeen = this._store.LastSeen(hostId);
        IReadOnlyList<HostMetricsSnapshot> history = this._store.History(hostId);

        return new HostMetricsView(current is not null, lastSeen, current, history);
    }
}