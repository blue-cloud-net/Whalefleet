namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器占用查询用例（0.19.0 容器使用状态页）。
/// </summary>
/// <remarks>
/// <para><b>为什么授权在这里做</b>：容器级权限（<c>container.read</c>）依赖当前请求的用户身份，
/// 过滤**先于计数**——不可见的容器既不出现在结果里，也不计入运行中容器数，
/// 否则「这台机器上有几个看不见的容器」本身就是信息泄露。</para>
/// <para><b>为什么只列运行中的容器</b>：占用排名问的是「谁在占资源」，
/// 已停止的容器不占资源，混进来只会稀释排名。</para>
/// </remarks>
public sealed class ContainerUsageService(
    ContainerService containers,
    ContainerUsageAggregator aggregator)
{
    /// <summary>
    /// 查询一台主机的容器占用快照。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="request">查询请求（筛选条件与短历史）；可为空。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>占用快照。</returns>
    public async Task<ContainerUsageResult> GetAsync(
        string hostId,
        ContainerUsageRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);

        // 复用列表用例的可见口径：它已经在**分页之前**逐容器过滤了 container.read。
        // Unpaged 取全量（列表用例的分页上限是 100，这里要的是整台机器的排名，不是某一页）。
        var scope = await containers.ListUsageScopeAsync(
            hostId,
            request?.Search,
            request?.Label,
            cancellationToken).ConfigureAwait(false);

        var historyIds = NormalizeHistoryIds(request?.HistoryContainerIds);
        var historyAll = request?.HistoryAllContainers ?? false;

        return await aggregator
            .BuildAsync(hostId, scope, historyIds, historyAll, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// 规整请求里的历史容器标识。
    /// </summary>
    /// <param name="ids">原始标识。</param>
    /// <returns>去空、去重、截断后的标识。</returns>
    /// <remarks>
    /// <para><b>这里只去重，不截断</b>：截断交给聚合器按配置执行，
    /// 因为上限是<b>可配置</b>的（<see cref="UsageOptions.MaxHistoryContainers"/>），
    /// 而应用服务拿不到配置。</para>
    /// </remarks>
    private static List<string>? NormalizeHistoryIds(IReadOnlyList<string>? ids)
    {
        if (ids is null || ids.Count == 0)
        {
            return null;
        }

        var normalized = new List<string>(ids.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var id in ids)
        {
            if (String.IsNullOrWhiteSpace(id) || !seen.Add(id))
            {
                continue;
            }

            normalized.Add(id);
        }

        return normalized.Count == 0 ? null : normalized;
    }
}
