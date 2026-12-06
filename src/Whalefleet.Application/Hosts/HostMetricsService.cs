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
    /// 取某主机的最近一次宿主机指标采样。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <returns>最近一次采样；该主机从未上报过返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException"><paramref name="hostId"/> 为空。</exception>
    public HostMetricsSnapshot? GetLatest(string hostId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);

        return this._store.Latest(hostId);
    }

    /// <summary>
    /// 取某主机最近的宿主机指标采样历史。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <returns>历史采样（由旧到新）；从未上报过返回空数组。</returns>
    /// <exception cref="ArgumentException"><paramref name="hostId"/> 为空。</exception>
    public HostMetricsSnapshot[] GetHistory(string hostId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);

        return this._store.History(hostId);
    }
}