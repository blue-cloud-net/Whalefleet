using Microsoft.Extensions.Logging;

using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Application.Metrics;

/// <summary>
/// 指标出口：给<b>静态</b>调用点用的进程级静态出口。
/// </summary>
/// <remarks>
/// <para><b>为什么需要它</b>：<c>DockerErrorTranslator</c> 是静态类（既有代码，改成实例方法要动上百个调用点），
/// 而它需要往指标仓储里写。<b>依赖注入进不去</b>，于是这里提供一个进程级的静态出口，
/// 由宿主在启动时 <see cref="Configure"/> 一次。</para>
/// <para><b>异常一律吞掉</b>：指标是旁路，绝不能因为它让业务请求失败。
/// 但吞掉之前会记 <b>Warning</b>——「指标名写错」在生产上唯一可见的症状就是这条日志，
/// 完全静默会让错误长期潜伏。</para>
/// </remarks>
public static class MetricsSink
{
    private static IMetricsRegistry? _registry;
    private static ILogger? _logger;

    /// <summary>
    /// 配置出口（宿主启动时调用一次）。
    /// </summary>
    /// <param name="registry">指标仓储。</param>
    /// <param name="logger">日志（用于记录被吞掉的异常）。</param>
    /// <exception cref="ArgumentNullException"><paramref name="registry"/> 为 <see langword="null"/>。</exception>
    public static void Configure(IMetricsRegistry registry, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(logger);

        _registry = registry;
        _logger = logger;
    }

    /// <summary>
    /// 事件计数加增量。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="delta">增量。</param>
    public static void IncrementCounter(string name, MetricLabels labels, double delta = 1)
    {
        IMetricsRegistry? registry = _registry;

        if (registry is null)
        {
            return;
        }

        try
        {
            registry.IncrementCounter(name, labels, delta);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "写入指标 {MetricName} 失败（已忽略）。", name);
        }
    }

    /// <summary>
    /// 覆盖写累计量 counter（CPU 累计秒、网络累计字节…）。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">绝对值。</param>
    /// <remarks>
    /// <b>绝不能用累加</b>：累加会把「本次累计 3600 秒」写成「3600、7200、10800…」，
    /// 面板上的 CPU 使用率会一路涨到几千 %。
    /// </remarks>
    public static void SetCounterAbsolute(string name, MetricLabels labels, double value)
    {
        IMetricsRegistry? registry = _registry;

        if (registry is null)
        {
            return;
        }

        try
        {
            registry.SetCounterAbsolute(name, labels, value);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "写入指标 {MetricName} 失败（已忽略）。", name);
        }
    }

    /// <summary>
    /// 写入仪表值。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">当前值。</param>
    public static void SetGauge(string name, MetricLabels labels, double value)
    {
        IMetricsRegistry? registry = _registry;

        if (registry is null)
        {
            return;
        }

        try
        {
            registry.SetGauge(name, labels, value);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "写入指标 {MetricName} 失败（已忽略）。", name);
        }
    }

    /// <summary>
    /// 删除一条序列（按指标名 + 标签集精确匹配）。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    public static void RemoveSeries(string name, MetricLabels labels)
    {
        IMetricsRegistry? registry = _registry;

        if (registry is null)
        {
            return;
        }

        try
        {
            registry.RemoveSeries(name, labels);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "删除指标序列 {MetricName} 失败（已忽略）。", name);
        }
    }

    /// <summary>
    /// 记录一次分布观测。
    /// </summary>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">观测值。</param>
    public static void RecordHistogram(string name, MetricLabels labels, double value)
    {
        IMetricsRegistry? registry = _registry;

        if (registry is null)
        {
            return;
        }

        try
        {
            registry.RecordHistogram(name, labels, value);
        }
        catch (Exception exception)
        {
            _logger?.LogWarning(exception, "写入指标 {MetricName} 失败（已忽略）。", name);
        }
    }
}