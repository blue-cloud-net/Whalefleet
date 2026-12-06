namespace Whalefleet.Application.Abstractions.Metrics;

/// <summary>
/// 指标仓储：埋点的<b>唯一入口</b>。
/// </summary>
/// <remarks>
/// <para><b>两类 counter，两种写法</b>：事件计数用 <see cref="IncrementCounter"/>（加增量），
/// 而「累计量」（CPU 累计秒、网络累计字节）用 <see cref="SetCounterAbsolute"/>（<b>覆盖写绝对值</b>）。
/// 两者混用会把累计量写成一串累加垃圾值——症状是面板上的 CPU 使用率一路涨到几千 %。</para>
/// <para><b>异常语义</b>：指标名未登记、标签名不被允许 ⇒ 抛 <see cref="ArgumentException"/>；
/// 调用方（埋点处）负责吞掉异常——<b>指标是旁路，绝不能因为它让业务请求失败</b>。</para>
/// </remarks>
public interface IMetricsRegistry
{
    /// <summary>
    /// 事件计数<b>加增量</b>。
    /// </summary>
    /// <param name="name">指标名（须已登记）。</param>
    /// <param name="labels">标签集（须是该指标允许的标签）。</param>
    /// <param name="delta">增量。</param>
    /// <exception cref="ArgumentException">指标名或标签名不合法。</exception>
    void IncrementCounter(string name, MetricLabels labels, double delta = 1);

    /// <summary>
    /// 累计量 counter <b>覆盖写绝对值</b>。
    /// </summary>
    /// <param name="name">指标名（须已登记且为 counter）。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">绝对值（累计秒、累计字节…）。</param>
    /// <exception cref="ArgumentException">指标名或标签名不合法。</exception>
    void SetCounterAbsolute(string name, MetricLabels labels, double value);

    /// <summary>
    /// 写入仪表值（<b>覆盖</b>，不是累加）。
    /// </summary>
    /// <param name="name">指标名（须已登记且为 gauge）。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">当前值。</param>
    /// <exception cref="ArgumentException">指标名或标签名不合法。</exception>
    void SetGauge(string name, MetricLabels labels, double value);

    /// <summary>
    /// 记录一次分布观测（落入固定桶）。
    /// </summary>
    /// <param name="name">指标名（须已登记且为 histogram）。</param>
    /// <param name="labels">标签集。</param>
    /// <param name="value">观测值（秒）。</param>
    /// <exception cref="ArgumentException">指标名或标签名不合法。</exception>
    void RecordHistogram(string name, MetricLabels labels, double value);

    /// <summary>
    /// 删除一条序列（按指标名 + 标签集精确匹配）。
    /// </summary>
    /// <remarks>
    /// 用于「容器停止后其 <c>container_*</c> 序列必须消失」——
    /// 否则 Prometheus 永远收不到 stale marker，面板会一直显示一个已停容器的最后一条数据。
    /// </remarks>
    /// <param name="name">指标名。</param>
    /// <param name="labels">标签集。</param>
    /// <returns>确实删掉了返回 <see langword="true"/>。</returns>
    bool RemoveSeries(string name, MetricLabels labels);

    /// <summary>
    /// 取当前所有样本的<b>快照</b>（读时拷贝，渲染期间不阻塞埋点写入）。
    /// </summary>
    /// <returns>样本列表。</returns>
    IReadOnlyList<MetricSample> Snapshot();
}