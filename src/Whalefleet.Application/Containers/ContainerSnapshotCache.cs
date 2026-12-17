using Docker.DotNet.Models;

namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器列表快照缓存（**单例**）。
/// </summary>
/// <remarks>
/// <para><b>为什么缓存</b>：守护进程的 <c>GET /containers/json?all=1</c> 会
/// <b>逐个生成并序列化</b>容器摘要——实测 514 个容器要 0.53~1.05 秒、响应体 744 KB
/// （约 1.7 ms/容器）。而「扫描」几乎免费：加一个匹配 0 个的过滤条件只要 1 毫秒，
/// 说明开销全在序列化上。于是每换一次筛选就重拉一次全量，代价与「容器总数」成正比，
/// 而不是与「这一页要显示几条」成正比——500 个容器时一次筛选就要等将近一秒。</para>
/// <para><b>按（主机, 是否含已停止容器, 项目）分桶</b>：</para>
/// <list type="bullet">
/// <item><b>是否含已停止容器</b>只有两个取值（守护进程的 <c>all</c> 参数），
/// 关键在于<b>「全部」与「仅未运行」落在同一个桶</b>——两者要的都是 <c>all=1</c>
/// 的那份列表，于是「切筛选」不再付一次全量拉取。</item>
/// <item><b>项目</b>：按项目过滤时过滤串要下推给守护进程（否则编排详情页每 5 秒
/// 轮询一次就会把全机容器拉一遍），因此带项目的请求是<b>另一个桶</b>。</item>
/// </list>
/// <para><b>为什么可以在几秒内是陈旧的</b>：窗口取 5 秒，恰好等于前端轮询间隔，
/// 因此「最多陈旧一个轮询周期」与今天的观感一致；而本应用自己做的写操作
/// （启停 / 删除 / 创建）会<b>立即作废</b>对应主机的快照，用户点完「停止」就能看到新状态。</para>
/// <para><b>缓存的是原始列表，不是投影</b>：筛选、排序、权限判定都还在内存里做，
/// 口径与缓存之前完全一致——缓存只省掉「再问一次守护进程」，不改变任何判定。</para>
/// </remarks>
public sealed class ContainerSnapshotCache
{
    /// <summary>
    /// 缓存有效期。
    /// </summary>
    /// <remarks>
    /// 5 秒 = 前端的轮询间隔（<c>POLL_INTERVAL = 5000</c>）。比它更短会让切筛选
    /// 重新变得值不回票价，更长则会让「容器在别处被停掉」迟迟反映不出来。
    /// </remarks>
    private static readonly TimeSpan _timeToLive = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly Dictionary<BucketKey, Entry> _entries = [];

    /// <summary>
    /// 初始化容器列表快照缓存。
    /// </summary>
    /// <param name="timeProvider">时间源（便于测试）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> 为 <see langword="null"/>。</exception>
    public ContainerSnapshotCache(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);

        _timeProvider = timeProvider;
    }

    /// <summary>
    /// 取某台主机的容器列表快照；没有可用快照时向守护进程拉一次。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="includeStopped">是否包含已停止的容器（对应守护进程的 <c>all</c> 参数）。</param>
    /// <param name="project">Compose 项目名；未指定时为 <see langword="null"/>（取全机列表）。</param>
    /// <param name="fetch">拉取回调；仅在快照缺失或过期时被调用。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>容器列表快照。</returns>
    /// <exception cref="ArgumentException"><paramref name="hostId"/> 为空。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="fetch"/> 为 <see langword="null"/>。</exception>
    public async Task<IReadOnlyList<ContainerListResponse>> GetOrFetchAsync(
        string hostId,
        bool includeStopped,
        string? project,
        Func<CancellationToken, Task<IReadOnlyList<ContainerListResponse>>> fetch,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(fetch);

        if (this.TryGet(hostId, includeStopped, project, out var cached))
        {
            return cached;
        }

        // 记录的是**发起拉取**的时刻，而不是拿到结果的时刻：
        // 快照的新鲜度按「多久没问过守护进程」算，TTL 因此覆盖的是整个拉取过程。
        // 否则一次 0.6 秒的拉取会被算成「快照很新」，把 TTL 白白延长了。
        var fetchedAt = _timeProvider.GetUtcNow();

        var containers = await fetch(cancellationToken).ConfigureAwait(false);

        this.Set(hostId, includeStopped, project, containers, fetchedAt);

        return containers;
    }

    /// <summary>
    /// 尝试取某台主机的容器列表快照。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="includeStopped">是否包含已停止的容器。</param>
    /// <param name="project">Compose 项目名；未指定时为 <see langword="null"/>。</param>
    /// <param name="containers">命中的快照；未命中时为空列表。</param>
    /// <returns>命中且未过期返回 <see langword="true"/>。</returns>
    public bool TryGet(
        string hostId,
        bool includeStopped,
        string? project,
        out IReadOnlyList<ContainerListResponse> containers)
    {
        var key = KeyOf(hostId, includeStopped, project);
        var now = _timeProvider.GetUtcNow();

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var entry)
                && now - entry.FetchedAt < _timeToLive)
            {
                containers = entry.Containers;

                return true;
            }

            // 过期条目顺手删掉：键的数量上限是「主机数 × 2 × 项目数」，不做后台清理也不会无限增长
            _entries.Remove(key);
        }

        containers = [];

        return false;
    }

    /// <summary>
    /// 写入某台主机的容器列表快照。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="includeStopped">是否包含已停止的容器。</param>
    /// <param name="project">Compose 项目名；未指定时为 <see langword="null"/>。</param>
    /// <param name="containers">容器列表。</param>
    /// <param name="fetchedAt">发起拉取的时刻（UTC）。</param>
    public void Set(
        string hostId,
        bool includeStopped,
        string? project,
        IReadOnlyList<ContainerListResponse> containers,
        DateTimeOffset fetchedAt)
    {
        ArgumentNullException.ThrowIfNull(containers);

        var key = KeyOf(hostId, includeStopped, project);

        lock (_gate)
        {
            _entries[key] = new Entry(containers, fetchedAt);
        }
    }

    /// <summary>
    /// 作废某台主机的全部快照。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <remarks>
    /// 本应用自己改了容器状态（启停 / 删除 / 创建）后必须调用它：
    /// 否则用户点完「停止」，接下来的几秒钟里界面还显示着旧状态——
    /// 而这恰恰是用户会立刻盯着看的那一处。
    /// </remarks>
    public void Invalidate(string hostId)
    {
        var normalized = Normalize(hostId);

        lock (_gate)
        {
            // 同一台主机有多个桶（全量 / 仅运行中 / 各项目），一次性全清掉
            foreach (var key in _entries.Keys.Where(key => key.HostId == normalized).ToArray())
            {
                _entries.Remove(key);
            }
        }
    }

    /// <summary>
    /// 主机名不区分大小写（<c>hostId</c> 就是主机名），因此键里统一小写——
    /// 否则 <c>Local</c> 与 <c>local</c> 会各缓存一份，等于缓存失效。
    /// </summary>
    private static string Normalize(string hostId) => hostId.Trim().ToLowerInvariant();

    private static BucketKey KeyOf(string hostId, bool includeStopped, string? project) =>
        new(Normalize(hostId), includeStopped, project?.Trim().ToLowerInvariant() ?? String.Empty);

    /// <summary>
    /// 一个缓存桶：某台主机的某一种「是否含已停止容器 × 项目」口径。
    /// </summary>
    /// <param name="HostId">小写主机名。</param>
    /// <param name="IncludeStopped">是否包含已停止的容器。</param>
    /// <param name="Project">小写项目名；空串表示「全机」。</param>
    private readonly record struct BucketKey(string HostId, bool IncludeStopped, string Project);

    /// <summary>
    /// 一条缓存项。
    /// </summary>
    /// <param name="Containers">容器列表。</param>
    /// <param name="FetchedAt">发起拉取的时刻（UTC）。</param>
    private readonly record struct Entry(IReadOnlyList<ContainerListResponse> Containers, DateTimeOffset FetchedAt);
}
