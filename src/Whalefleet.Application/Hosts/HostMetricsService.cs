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

        return new HostMetricsView(
            current is not null,
            lastSeen,
            current,
            history,
            current?.Source,
            ScopeOf(current),
            ItemsOf(current));
    }

    /// <summary>
    /// 采集范围：被测磁盘路径与参与聚合的网卡。
    /// </summary>
    /// <param name="snapshot">最近一次采样。</param>
    /// <returns>采集范围；没有采样时为 <see langword="null"/>。</returns>
    private static HostMetricsScope? ScopeOf(HostMetricsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        IReadOnlyList<string> interfaces = snapshot.Network is null
            ? Array.Empty<string>()
            : snapshot.Network.Select(item => item.Name).ToList();

        return new HostMetricsScope(snapshot.Disk?.Path, interfaces);
    }

    /// <summary>
    /// 逐项状态：优先用采集端上报的状态，缺失时按来源推断。
    /// </summary>
    /// <param name="snapshot">最近一次采样。</param>
    /// <returns>五项指标各自的状态；没有采样时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para><b>为什么要推断</b>：旧 Agent 与平台此前的采样里没有逐项状态，
    /// 而「旧 Agent 不支持磁盘与网络」这件事必须有个说法——
    /// 否则界面只能显示「—」，用户分不清是「没采到」还是「这台主机压根不支持」。</para>
    /// <para><b>推断依据只有来源</b>：Agent 来源 ⇒ 缺的多半是<b>旧 Agent 缺能力</b>；
    /// 平台本地来源 ⇒ 缺的多半是<b>没挂上只读映射</b>。</para>
    /// </remarks>
    private static IReadOnlyList<HostMetricsItemStatus>? ItemsOf(HostMetricsSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return null;
        }

        if (snapshot.Items is not null)
        {
            return snapshot.Items;
        }

        string missingReason = snapshot.Source switch
        {
            HostMetricSources.AgentDirect or HostMetricSources.AgentEdge => HostMetricReasons.AgentTooOld,
            HostMetricSources.PlatformLocal => HostMetricReasons.NotMounted,
            _ => HostMetricReasons.AgentTooOld
        };

        bool hasCpu = snapshot.Cpu.Count > 0;
        bool hasMemory = snapshot.Memory.Any(item => item.Key == "MemTotal_bytes");

        return new List<HostMetricsItemStatus>
        {
            new(
                HostMetricItems.Cpu,
                hasCpu ? HostMetricStates.Ok : HostMetricStates.Missing,
                hasCpu ? null : HostMetricReasons.ParseFailed),
            new(
                HostMetricItems.Memory,
                hasMemory ? HostMetricStates.Ok : HostMetricStates.Missing,
                hasMemory ? null : HostMetricReasons.ParseFailed),
            new(
                HostMetricItems.Load,
                HostMetricStates.Ok,
                null),
            new(
                HostMetricItems.Disk,
                snapshot.Disk is null ? HostMetricStates.Missing : HostMetricStates.Ok,
                snapshot.Disk is null ? missingReason : null),
            new(
                HostMetricItems.Network,
                snapshot.Network is null || snapshot.Network.Count == 0
                    ? HostMetricStates.Missing
                    : HostMetricStates.Ok,
                snapshot.Network is null || snapshot.Network.Count == 0 ? missingReason : null)
        };
    }
}
