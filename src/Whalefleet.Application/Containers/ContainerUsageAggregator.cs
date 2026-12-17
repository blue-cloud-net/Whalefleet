using System.Collections.Concurrent;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Whalefleet.Application.Abstractions.Realtime;

namespace Whalefleet.Application.Containers;

/// <summary>
/// 容器占用聚合器（0.19.0 容器使用状态页的服务端一侧）。
/// </summary>
/// <remarks>
/// <para><b>它解决什么</b>：站内的「容器占用排名」需要**同时**知道几十个容器的实时占用，
/// 而实时通路上每连接最多只能订阅 20 个容器（<c>Realtime:MaxStatsSubscriptionsPerConnection</c>）。
/// 前端逐个订阅撑不起一张跨容器的表 ⇒ 聚合必须发生在服务端。</para>
/// <para><b>它不新开 Docker 流</b>：采样器（<see cref="IContainerStatsSampler"/>）是进程内共享单例，
/// 一个容器只占一条到守护进程的流。已被列表页或告警评估器订阅的容器，在这里再订阅也**不增加**流。</para>
/// <para><b>为什么长期持有订阅</b>：采样器在最后一个订阅者离开后有空闲宽限期
/// （<c>Realtime:StatsSamplerIdleGraceSeconds</c>）才停泵，并**清空环形缓冲**。
/// 「每次请求订阅→读一帧→释放」会让流反复开关，而且每次都要从零开始攒采样，
/// 容器 CPU% 永远拿不到有效前帧 ⇒ 页面上的数字要么是空的，要么一直是首帧的 0。</para>
/// <para><b>为什么每个订阅还要配一个后台消费任务</b>：订阅句柄的 <c>History</c> 是
/// <b>订阅时刻</b>的环形缓冲快照，**首次订阅时可能是空的**（泵还没跑出第一帧）。
/// 而实时帧只从订阅的频道里出来，不消费就拿不到 ⇒ 必须有人持续读它并把最新一帧存下来。</para>
/// </remarks>
public sealed class ContainerUsageAggregator
{
    private readonly ConcurrentDictionary<string, HostState> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly IContainerStatsSampler _sampler;
    private readonly IOptions<UsageOptions> _options;
    private readonly ILogger<ContainerUsageAggregator> _logger;

    /// <summary>
    /// 初始化聚合器。
    /// </summary>
    /// <param name="sampler">共享采样器。</param>
    /// <param name="options">聚合选项。</param>
    /// <param name="logger">日志。</param>
    /// <exception cref="ArgumentNullException">任一依赖为 <see langword="null"/>。</exception>
    public ContainerUsageAggregator(
        IContainerStatsSampler sampler,
        IOptions<UsageOptions> options,
        ILogger<ContainerUsageAggregator> logger)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _sampler = sampler;
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// 按可见容器列表同步订阅并组装占用快照。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="scope">
    /// 取数范围：<see cref="ContainerUsageScope.Running"/> 是采样范围（可见运行中全集），
    /// <see cref="ContainerUsageScope.Matched"/> 是展示范围（命中筛选的子集）。
    /// </param>
    /// <param name="historyContainerIds">
    /// 要取短时历史的容器标识；为空表示不取。
    /// </param>
    /// <param name="historyAllContainers">
    /// 是否要取**当前结果里全部容器**的历史（与 <paramref name="historyContainerIds"/> 二选一）。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>占用快照。</returns>
    /// <remarks>
    /// <b>为什么授权不在这里做</b>：容器级权限依赖当前请求的用户身份，
    /// 而本类是单例、没有请求上下文 ⇒ 可见列表由请求作用域内的用例算好后传进来。
    /// </remarks>
    public async Task<ContainerUsageResult> BuildAsync(
        string hostId,
        ContainerUsageScope scope,
        IReadOnlyList<string>? historyContainerIds = null,
        bool historyAllContainers = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostId);
        ArgumentNullException.ThrowIfNull(scope);

        cancellationToken.ThrowIfCancellationRequested();

        var options = _options.Value;
        var state = _hosts.GetOrAdd(hostId, static _ => new HostState());
        List<ContainerSubscription> stale = [];

        ContainerUsageResult result;
        lock (state.Gate)
        {
            state.LastQueryAt = DateTimeOffset.UtcNow;

            // ⚠️ **采样范围永远是「可见运行中全集」**，与筛选无关：
            // 筛选只收敛「返回哪些行」，不改变「谁在被采样」。
            // 否则换个关键字就会让另一批容器接管 Docker 流，
            // 正在看的数字会突然变成另一批容器的数字。
            var selected = SelectContainers(scope.Running, state, options.MaxContainersPerHost);

            // 释放不再需要的订阅：容器已不可见、已停止，或本轮被上限挤出去了
            foreach (var pair in state.Containers.ToArray())
            {
                if (selected.Exists(item => String.Equals(item.Id, pair.Key, StringComparison.Ordinal)))
                {
                    continue;
                }

                stale.Add(pair.Value);
                state.Containers.Remove(pair.Key);
            }

            // 补齐本轮要采样的容器
            foreach (var item in selected)
            {
                if (state.Containers.ContainsKey(item.Id))
                {
                    continue;
                }

                var subscription = this.Subscribe(hostId, item.Id);
                if (subscription is not null)
                {
                    state.Containers[item.Id] = subscription;
                }
            }

            var matchedIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in scope.Matched)
            {
                matchedIds.Add(item.Id);
            }

            var entries = new List<ContainerUsageEntry>(scope.Matched.Count);
            var sampledCount = 0;
            foreach (var item in selected)
            {
                if (!state.Containers.TryGetValue(item.Id, out var subscription))
                {
                    // 订阅没建起来（容器刚好消失等）⇒ 该容器本轮**不参与统计**，
                    // 也不计入 sampledCount——否则「在采样的容器数」会说得比实际多。
                    continue;
                }

                // sampledCount 是**采样范围**口径：与筛选无关，
                // 这样「采样覆盖率」不会随筛选条件漂移。
                sampledCount++;

                if (!matchedIds.Contains(item.Id))
                {
                    continue;
                }

                var latest = Volatile.Read(ref subscription.Latest);
                entries.Add(BuildEntry(item, latest));
            }

            // ⚠️ **截断只表示「被每主机采样上限挤掉了」**：上限之外的容器压根没进 selected。
            // 订阅失败（容器刚好消失等）**不是**截断——那是「覆盖率不足」，
            // 由 sampledCount < runningCount 表达。两者混为一谈的话，
            // 界面会在上限远未达到时也提示「已达每主机采样上限」，那是**说谎**。
            var truncated = scope.Running.Count > selected.Count;

            var (history, historyTruncated) = this.BuildHistory(
                hostId,
                historyContainerIds,
                historyAllContainers,
                entries);

            result = new ContainerUsageResult(
                entries,
                sampledCount,
                scope.RunningCount,
                scope.MatchedCount,
                truncated,
                historyTruncated,
                history);
        }

        // 释放放在锁外：退订会回调采样器，而采样器有自己的一把锁
        foreach (var subscription in stale)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 释放长时间没有查询的主机的采样订阅。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>释放的订阅数。</returns>
    /// <remarks>
    /// <b>为什么必须周期执行</b>：只在查询时判断空闲的话，「查过一次就走」的主机会永久占着
    /// Docker 流——没人再问它，也没人释放它。
    /// </remarks>
    public async Task<int> ReleaseIdleHostsAsync(CancellationToken cancellationToken = default)
    {
        var options = _options.Value;
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-options.HostIdleReleaseMinutes);
        var released = new List<ContainerSubscription>();

        foreach (var pair in _hosts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = pair.Value;

            lock (state.Gate)
            {
                if (state.LastQueryAt > cutoff)
                {
                    continue;
                }

                released.AddRange(state.Containers.Values);
                state.Containers.Clear();
            }
        }

        foreach (var subscription in released)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }

        if (released.Count > 0)
        {
            _logger.LogInformation("已释放 {Count} 个空闲容器的占用采样订阅", released.Count);
        }

        return released.Count;
    }

    /// <summary>
    /// 释放全部主机上的采样订阅（进程停止时调用）。
    /// </summary>
    /// <returns>释放的订阅数。</returns>
    /// <remarks>
    /// <b>为什么要有它</b>：后台任务停止时若不释放，订阅会一直挂着，
    /// 直到采样器自己的空闲宽限期到期——宽限期是按「最后一个订阅者离开」算的，
    /// 而这些订阅并没有离开，只是没人再读它们。
    /// </remarks>
    public async Task<int> ReleaseAllAsync()
    {
        var released = new List<ContainerSubscription>();

        foreach (var pair in _hosts)
        {
            var state = pair.Value;
            lock (state.Gate)
            {
                released.AddRange(state.Containers.Values);
                state.Containers.Clear();
            }
        }

        foreach (var subscription in released)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }

        if (released.Count > 0)
        {
            _logger.LogInformation("进程停止前释放了 {Count} 个容器占用采样订阅", released.Count);
        }

        return released.Count;
    }

    /// <summary>
    /// 取出指定容器的短时历史。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="requestedIds">请求的容器标识。</param>
    /// <param name="allContainers">是否取当前结果里的全部容器。</param>
    /// <param name="entries">本次返回的容器条目。</param>
    /// <returns>短时历史（按容器分组）与是否被上限截断。</returns>
    /// <remarks>
    /// <para><b>三重过滤，缺一不可</b>：
    /// ① 只认**本次返回的**容器（<paramref name="entries"/>）——
    /// 它们已经过了授权与筛选；
    /// ② 历史来自共享采样器的**已有缓冲**，读取本身**不新建订阅**；
    /// ③ 请求里没点名的一律不返回（不能因为「换个字段」就多给数据）。</para>
    /// <para><b>截断发生在「已授权」之后</b>：上限防的是**载荷大小**，
    /// 不是授权——被授权但排在上限外的容器拿不到历史，
    /// 必须用 <see cref="ContainerUsageResult.HistoryTruncated"/> 如实说出来。</para>
    /// </remarks>
    private (List<ContainerUsageHistory> Histories, bool Truncated) BuildHistory(
        string hostId,
        IReadOnlyList<string>? requestedIds,
        bool allContainers,
        IReadOnlyList<ContainerUsageEntry> entries)
    {
        if (!allContainers && (requestedIds is null || requestedIds.Count == 0))
        {
            return ([], false);
        }

        var allowed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            allowed.Add(entry.ContainerId);
        }

        // 候选顺序：**全部容器**时按结果顺序（稳定 ⇒ 同一批容器每次的次序一样），
        // 点名时按请求顺序。
        // ⚠️ **点名优先**：两者都给了也以点名为准——
        // 「我要看的就是这几个」比「给我全部」更具体，具体的那个赢。
        var candidates = new List<string>();
        var named = requestedIds is not null && requestedIds.Count > 0;
        if (allContainers && !named)
        {
            foreach (var entry in entries)
            {
                candidates.Add(entry.ContainerId);
            }
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var containerId in requestedIds ?? [])
            {
                if (String.IsNullOrWhiteSpace(containerId) || !seen.Add(containerId))
                {
                    continue;
                }

                candidates.Add(containerId);
            }
        }

        // 先过授权与筛选，再过上限——顺序不能反：
        // 反过来的话，被授权但排在上限外的容器会把「被截断」这件事算错。
        var authorized = new List<string>();
        foreach (var containerId in candidates)
        {
            if (!allowed.Contains(containerId))
            {
                // 不在本次结果里 ⇒ 没通过授权 / 没命中筛选 / 没被采样 ⇒ 不给历史
                continue;
            }

            authorized.Add(containerId);
        }

        var limit = _options.Value.MaxHistoryContainers;
        var truncated = authorized.Count > limit;
        var taken = truncated ? authorized.GetRange(0, limit) : authorized;

        var histories = new List<ContainerUsageHistory>(taken.Count);
        foreach (var containerId in taken)
        {
            var samples = _sampler.PeekHistory(hostId, containerId);
            histories.Add(new ContainerUsageHistory(containerId, [.. samples.Select(MapSample)]));
        }

        return (histories, truncated);
    }

    /// <summary>
    /// 把采样帧投影成对外的采样点。
    /// </summary>
    /// <param name="sample">采样帧。</param>
    /// <returns>采样点。</returns>
    private static ContainerUsageSample MapSample(ContainerStatsSample sample) =>
        new(
            sample.Timestamp,
            sample.CpuPercent,
            sample.MemoryUsage,
            sample.MemoryLimit,
            sample.NetworkRxBytesPerSecond,
            sample.NetworkTxBytesPerSecond,
            sample.DiskReadBytesPerSecond,
            sample.DiskWriteBytesPerSecond);

    /// <summary>
    /// 选出本轮要采样的容器。
    /// </summary>
    /// <param name="visible">可见容器列表。</param>
    /// <param name="state">主机状态。</param>
    /// <param name="max">上限。</param>
    /// <returns>选中的容器（数量不超过 <paramref name="max"/>）。</returns>
    /// <remarks>
    /// <b>为什么「已有订阅的优先」</b>：上限截断时如果每次都按列表顺序取前 N 个，
    /// 列表顺序一变（容器重启、创建顺序变化）就会换掉一批容器 ⇒ 页面上正在看的数字突然变成另一批容器的。
    /// 保持已订阅的容器优先 ⇒ 采样对象稳定，只有真正超出上限时才会轮换。
    /// </remarks>
    private static List<ContainerSummary> SelectContainers(
        IReadOnlyList<ContainerSummary> visible,
        HostState state,
        int max)
    {
        var selected = new List<ContainerSummary>(Math.Min(visible.Count, max));
        if (max <= 0)
        {
            return selected;
        }

        foreach (var item in visible)
        {
            if (selected.Count >= max)
            {
                break;
            }

            if (state.Containers.ContainsKey(item.Id))
            {
                selected.Add(item);
            }
        }

        foreach (var item in visible)
        {
            if (selected.Count >= max)
            {
                break;
            }

            if (state.Containers.ContainsKey(item.Id))
            {
                continue;
            }

            selected.Add(item);
        }

        return selected;
    }

    /// <summary>
    /// 建立一个容器的订阅并启动它的帧消费任务。
    /// </summary>
    /// <param name="hostId">主机标识（主机名）。</param>
    /// <param name="containerId">容器标识。</param>
    /// <returns>订阅；失败时返回 <see langword="null"/>（该容器本轮不参与统计）。</returns>
    private ContainerSubscription? Subscribe(string hostId, string containerId)
    {
        try
        {
            var subscription = _sampler.Subscribe(hostId, containerId);
            var entry = new ContainerSubscription(containerId, subscription, _logger);

            // 历史缓冲里已经有帧 ⇒ 直接取最新的一帧，不必等实时流推过来
            if (subscription.History.Count > 0)
            {
                Volatile.Write(ref entry.Latest, subscription.History[^1]);
            }

            entry.Consumer = this.ConsumeAsync(entry);
            return entry;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "容器 {ContainerId} 的占用采样订阅建立失败", containerId);
            return null;
        }
    }

    /// <summary>
    /// 持续消费订阅的实时帧，把最新一帧存进缓存。
    /// </summary>
    /// <param name="entry">订阅条目。</param>
    /// <returns>任务。</returns>
    private async Task ConsumeAsync(ContainerSubscription entry)
    {
        try
        {
            await foreach (var sample in entry.Subscription.ReadAllAsync(entry.Cts.Token).ConfigureAwait(false))
            {
                Volatile.Write(ref entry.Latest, sample);
            }
        }
        catch (OperationCanceledException)
        {
            // 释放订阅时的正常取消
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "容器 {ContainerId} 的占用帧消费中断", entry.ContainerId);
        }
    }

    /// <summary>
    /// 组装单个容器的条目。
    /// </summary>
    /// <param name="item">容器列表项。</param>
    /// <param name="sample">最近一帧；尚未到达时为 <see langword="null"/>。</param>
    /// <returns>占用条目。</returns>
    private static ContainerUsageEntry BuildEntry(ContainerSummary item, ContainerStatsSample? sample)
    {
        if (sample is null)
        {
            return new ContainerUsageEntry(
                item.Id,
                item.Name,
                item.Image,
                item.State,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null);
        }

        return new ContainerUsageEntry(
            item.Id,
            item.Name,
            item.Image,
            item.State,
            sample.CpuPercent,
            sample.MemoryUsage,
            sample.MemoryLimit,
            sample.NetworkRxBytesPerSecond,
            sample.NetworkTxBytesPerSecond,
            sample.DiskReadBytesPerSecond,
            sample.DiskWriteBytesPerSecond,
            sample.Timestamp);
    }

    /// <summary>
    /// 一台主机的聚合状态。
    /// </summary>
    /// <remarks>
    /// <para><b>这些状态对象不会自动消失</b>：空闲清理只清空它的订阅，不删这个对象本身。
    /// 它们的数量上界是「曾经查询过的主机数」，每个对象只有一个空字典，代价可忽略；
    /// 而删掉它反而会引入竞态（查询线程可能正拿着它往里加订阅）。</para>
    /// </remarks>
    private sealed class HostState
    {
        /// <summary>
        /// 主机级锁：状态变更都是短临界区。
        /// </summary>
        public object Gate { get; } = new();

        /// <summary>
        /// 容器标识 → 订阅。
        /// </summary>
        public Dictionary<string, ContainerSubscription> Containers { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// 最近一次查询的时刻；用于空闲释放。
        /// </summary>
        public DateTimeOffset LastQueryAt { get; set; }
    }

    /// <summary>
    /// 一个容器的订阅条目。
    /// </summary>
    private sealed class ContainerSubscription : IAsyncDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private int _disposed;

        /// <summary>
        /// 初始化订阅条目。
        /// </summary>
        /// <param name="containerId">容器标识。</param>
        /// <param name="subscription">采样器返回的订阅句柄。</param>
        /// <param name="logger">日志。</param>
        public ContainerSubscription(string containerId, ContainerStatsSubscription subscription, ILogger logger)
        {
            this.ContainerId = containerId;
            this.Subscription = subscription;
            _logger = logger;
        }

        /// <summary>
        /// 日志（由外层注入——嵌套类没有外层实例引用）。
        /// </summary>
        private readonly ILogger _logger;

        /// <summary>
        /// 容器标识（写日志用）。
        /// </summary>
        public string ContainerId { get; }

        /// <summary>
        /// 采样器返回的订阅句柄。
        /// </summary>
        public ContainerStatsSubscription Subscription { get; }

        /// <summary>
        /// 帧消费任务的取消源。
        /// </summary>
        public CancellationTokenSource Cts => _cts;

        /// <summary>
        /// 帧消费任务。
        /// </summary>
        public Task? Consumer { get; set; }

        /// <summary>
        /// 最近一帧；尚未到达时为 <see langword="null"/>。
        /// </summary>
        public ContainerStatsSample? Latest;

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                await _cts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // 已经释放过了
            }

            try
            {
                await this.Subscription.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // 退订失败不影响其它容器
                _logger.LogWarning(ex, "容器 {ContainerId} 的占用采样订阅释放失败", this.ContainerId);
            }

            var consumer = this.Consumer;
            if (consumer is not null)
            {
                try
                {
                    await consumer.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "容器 {ContainerId} 的占用帧消费任务结束异常", this.ContainerId);
                }
            }

            _cts.Dispose();
        }
    }
}
