using System.Collections.Concurrent;
using System.Globalization;

using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Metrics;

/// <summary>
/// 进程内指标仓储（单例）。
/// </summary>
/// <remarks>
/// <para><b>零依赖</b>：不引入 <c>prometheus-net</c>，也不用 <c>System.Diagnostics.Metrics</c>——
/// 后者的聚合模型撑不住本版三条硬需求（未登记名要报错、按序列删除、counter 写绝对值）。</para>
/// <para><b>并发</b>：序列键是「指标名 + 标签集」，每条序列<b>自带一把锁</b>，
/// 因此不同序列之间互不 contend；读取快照时逐序列短暂加锁。</para>
/// </remarks>
public sealed class MetricsRegistry : IMetricsRegistry
{
    /// <summary>
    /// 耗时直方图的桶边界（秒）+ 隐含的 <c>+Inf</c> 桶。
    /// </summary>
    public static readonly double[] DurationBuckets = [0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0];

    /// <summary>
    /// 进程级共享实例。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么是进程级而不是 DI 作用域级</b>：指标仓储本身就是<b>进程状态</b>——
    /// 它累计的是「这个进程观测到的次数与耗时」，不是某个请求作用域的状态。</para>
    /// <para><b>为什么必须是同一个实例</b>：<c>DockerErrorTranslator</c> 是静态类，拿不到 DI，
    /// 只能通过进程级出口 <c>MetricsSink</c> 写指标。若 DI 解析到的注册表与
    /// <c>MetricsSink</c> 指向<b>不同</b>实例，同一进程的指标就会被劈成两半，
    /// 而这种分裂在功能上完全看不出来——指标只是「少了一部分」。</para>
    /// </remarks>
    public static MetricsRegistry Shared { get; } = new();

    private readonly ConcurrentDictionary<string, Series> _series = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public void IncrementCounter(string name, MetricLabels labels, double delta = 1)
    {
        Series series = this.GetOrCreate(name, labels, MetricType.Counter);

        lock (series.Gate)
        {
            series.Value += delta;
        }
    }

    /// <inheritdoc />
    public void SetCounterAbsolute(string name, MetricLabels labels, double value)
    {
        Series series = this.GetOrCreate(name, labels, MetricType.Counter);

        lock (series.Gate)
        {
            series.Value = value;
        }
    }

    /// <inheritdoc />
    public void SetGauge(string name, MetricLabels labels, double value)
    {
        Series series = this.GetOrCreate(name, labels, MetricType.Gauge);

        lock (series.Gate)
        {
            series.Value = value;
        }
    }

    /// <inheritdoc />
    public void RecordHistogram(string name, MetricLabels labels, double value)
    {
        Series series = this.GetOrCreate(name, labels, MetricType.Histogram);

        lock (series.Gate)
        {
            series.Sum += value;
            series.Count++;

            for (int i = 0; i < DurationBuckets.Length; i++)
            {
                if (value <= DurationBuckets[i])
                {
                    series.BucketCounts[i]++;
                    break;
                }
            }
        }
    }

    /// <inheritdoc />
    public bool RemoveSeries(string name, MetricLabels labels)
    {
        ArgumentNullException.ThrowIfNull(labels);

        string key = BuildKey(name, labels);
        return _series.TryRemove(key, out _);
    }

    /// <inheritdoc />
    public IReadOnlyList<MetricSample> Snapshot()
    {
        List<MetricSample> samples = [];

        foreach (Series series in _series.Values)
        {
            lock (series.Gate)
            {
                switch (series.Type)
                {
                    case MetricType.Counter:
                    case MetricType.Gauge:
                        samples.Add(new MetricSample(
                            series.Name,
                            series.Type,
                            series.Labels.Names,
                            series.Labels.Values,
                            series.Value));
                        break;

                    case MetricType.Histogram:
                        AppendHistogramSamples(series, samples);
                        break;
                }
            }
        }

        // 稳定排序（LINQ 的 OrderBy 是稳定的）：同名指标的样本必须连续，
        // 否则渲染器无法在名字切换处正确输出一次 HELP / TYPE。
        return samples.OrderBy(static sample => sample.Name, StringComparer.Ordinal).ToList();
    }

    private static void AppendHistogramSamples(Series series, List<MetricSample> samples)
    {
        IReadOnlyList<string> names = series.Labels.Names;
        IReadOnlyList<string> values = series.Labels.Values;

        long cumulative = 0;

        for (int i = 0; i < DurationBuckets.Length; i++)
        {
            cumulative += series.BucketCounts[i];

            samples.Add(new MetricSample(
                series.Name,
                MetricType.Histogram,
                Append(names, "le"),
                Append(values, FormatBoundary(DurationBuckets[i])),
                cumulative,
                DurationBuckets[i],
                "_bucket"));
        }

        // +Inf 桶：累计总数（Prometheus 要求它与 _count 相等）。
        samples.Add(new MetricSample(
            series.Name,
            MetricType.Histogram,
            Append(names, "le"),
            Append(values, "+Inf"),
            series.Count,
            null,
            "_bucket"));

        samples.Add(new MetricSample(
            series.Name,
            MetricType.Histogram,
            names,
            values,
            series.Sum,
            null,
            "_sum"));

        samples.Add(new MetricSample(
            series.Name,
            MetricType.Histogram,
            names,
            values,
            series.Count,
            null,
            "_count"));
    }

    private static string[] Append(IReadOnlyList<string> source, string value)
    {
        string[] result = new string[source.Count + 1];
        for (int i = 0; i < source.Count; i++)
        {
            result[i] = source[i];
        }

        result[^1] = value;
        return result;
    }

    private static string FormatBoundary(double boundary) =>
        boundary.ToString("R", CultureInfo.InvariantCulture);

    private Series GetOrCreate(string name, MetricLabels labels, MetricType expectedType)
    {
        MetricNames.ValidateLabels(name, labels);

        MetricDefinition definition = MetricNames.Resolve(name);

        if (definition.Type != expectedType)
        {
            throw new ArgumentException(
                $"指标 {name} 的类型是 {definition.Type}，不能按 {expectedType} 写入。",
                nameof(name));
        }

        return _series.GetOrAdd(
            BuildKey(name, labels),
            _ => new Series(name, definition.Type, labels));
    }

    private static string BuildKey(string name, MetricLabels labels) =>
        String.Concat(name, "\u0000", labels.ToKey());

    private sealed class Series(string name, MetricType type, MetricLabels labels)
    {
        public object Gate { get; } = new();

        public string Name { get; } = name;

        public MetricType Type { get; } = type;

        public MetricLabels Labels { get; } = labels;

        public double Value { get; set; }

        public double Sum { get; set; }

        public long Count { get; set; }

        public long[] BucketCounts { get; } = new long[DurationBuckets.Length];
    }
}
