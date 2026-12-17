using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Agents;
using Whalefleet.Infrastructure.Docker;

namespace Whalefleet.Api.Metrics;

/// <summary>
/// 指标刷新后台工作器：周期性写入<b>进程内</b>的瞬时值（当前只有 Docker 客户端池水位）。
/// </summary>
/// <remarks>
/// <para><b>为什么不放在每次请求时顺带写</b>：池水位与请求无关，
/// 而「无请求 ⇒ 无采集端点可看」时这条指标本就没有读者。</para>
/// <para><b>写入失败只记 Debug</b>：指标是旁路，不能让后台工作器因它退出。</para>
/// </remarks>
internal sealed class MetricsRefreshWorker : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(15);

    /// <summary>
    /// 主机指标允许的最长静默时长：超过它就认为这台机器已经下线。
    /// </summary>
    /// <remarks>
    /// 直连模式每 5 秒拉一次、边缘模式每 15 秒推一次，
    /// 因此 5 分钟的静默足以区分「暂时抖动」与「真的没了」。
    /// </remarks>
    private static readonly TimeSpan _hostMetricsMaxAge = TimeSpan.FromMinutes(5);

    private readonly IMetricsRegistry _registry;
    private readonly IDockerClientPool _clientPool;
    private readonly HostMetricsStore _hostMetrics;
    private readonly MetricsOptions _options;
    private readonly ILogger<MetricsRefreshWorker> _logger;

    /// <summary>
    /// 初始化工作器。
    /// </summary>
    /// <param name="registry">指标仓储。</param>
    /// <param name="clientPool">Docker 客户端池。</param>
    /// <param name="hostMetrics">宿主机指标存储。</param>
    /// <param name="options">指标端点选项。</param>
    /// <param name="logger">日志。</param>
    /// <exception cref="ArgumentNullException">任一参数为 <see langword="null"/>。</exception>
    public MetricsRefreshWorker(
        IMetricsRegistry registry,
        IDockerClientPool clientPool,
        HostMetricsStore hostMetrics,
        MetricsOptions options,
        ILogger<MetricsRefreshWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(clientPool);
        ArgumentNullException.ThrowIfNull(hostMetrics);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        _registry = registry;
        _clientPool = clientPool;
        _hostMetrics = hostMetrics;
        _options = options;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // ⚠️ 清理**不**受 Metrics:Enabled 门控（0.19 阶段二）：
        // 关掉 Prometheus 导出 ≠ 停止采集。主机指标照样要采、界面照样要看，
        // 已经下线的机器也照样要从序列里清掉——
        // 否则 Prometheus 会一直看到一个已经不存在的机器。
        if (_options.Enabled)
        {
            this.WritePoolSize();
        }

        using PeriodicTimer timer = new(_interval);

        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            if (_options.Enabled)
            {
                this.WritePoolSize();
            }

            this.PruneHostMetrics();
        }
    }

    /// <summary>
    /// 清理长时间没有上报的主机指标序列。
    /// </summary>
    /// <remarks>
    /// <b>不做这件事会怎样</b>：主机下线后它的一整族 <c>node_*</c> 序列仍留在仓储里，
    /// Prometheus 永远收不到 stale marker，面板上会一直显示一台已经不存在的机器。
    /// </remarks>
    private void PruneHostMetrics()
    {
        try
        {
            _hostMetrics.Prune(_hostMetricsMaxAge);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "清理失效的宿主机指标失败（指标是旁路）。");
        }
    }

    private void WritePoolSize()
    {
        try
        {
            _registry.SetGauge(MetricNames.DockerClientsPoolSize, MetricLabels.Empty, _clientPool.Count);
        }
        catch (Exception exception)
        {
            _logger.LogDebug(exception, "写入 Docker 客户端池水位失败（指标是旁路）。");
        }
    }
}
