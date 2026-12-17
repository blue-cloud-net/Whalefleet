namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 指标类型。
/// </summary>
public enum MetricType
{
    /// <summary>
    /// 单调递增的事件计数（如 HTTP 请求数）。
    /// </summary>
    Counter,

    /// <summary>
    /// 可升可降的瞬时值（如内存用量、负载）。
    /// </summary>
    Gauge,

    /// <summary>
    /// 固定桶的分布（如请求耗时）。
    /// </summary>
    Histogram,
}

/// <summary>
/// 一条已聚合的指标样本。
/// </summary>
/// <param name="Name"><b>基础</b>指标名（直方图样本尚未带 <c>_bucket</c> / <c>_sum</c> / <c>_count</c> 后缀）。</param>
/// <param name="Type">指标类型。</param>
/// <param name="LabelNames">标签名（有序；直方图桶样本已含 <c>le</c>）。</param>
/// <param name="LabelValues">标签值（与 <paramref name="LabelNames"/> 一一对应）。</param>
/// <param name="Value">样本值。</param>
/// <param name="BucketUpperBound">直方图桶的上界；为 <see langword="null"/> 时<b>不是</b>桶样本。</param>
/// <param name="Suffix">导出时的后缀（<c>_bucket</c> / <c>_sum</c> / <c>_count</c>）；其余为 <see langword="null"/>。</param>
public sealed record MetricSample(
    string Name,
    MetricType Type,
    IReadOnlyList<string> LabelNames,
    IReadOnlyList<string> LabelValues,
    double Value,
    double? BucketUpperBound = null,
    string? Suffix = null);