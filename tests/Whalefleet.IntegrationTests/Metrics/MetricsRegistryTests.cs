using FluentAssertions;

using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Metrics;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// 指标仓储与 Prometheus 文本渲染的测试（0.19.0）。
/// </summary>
/// <remarks>
/// <para>守护的是<b>计数语义</b>：事件计数用累加、累计量用覆盖写，
/// 两者混用会把「CPU 累计 3600 秒」写成「3600、7200、10800…」——
/// 面板上的 CPU 使用率会一路涨到几千 %，而且<b>不会报任何错</b>。</para>
/// </remarks>
public sealed class MetricsRegistryTests
{
    [Fact]
    public void IncrementCounter_ShouldAccumulate()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Empty;

        registry.IncrementCounter(MetricNames.HttpRequestsTotal, labels);
        registry.IncrementCounter(MetricNames.HttpRequestsTotal, labels, 4);

        var sample = registry.Snapshot().Single(s => s.Name == MetricNames.HttpRequestsTotal);
        sample.Value.Should().Be(5);
    }

    [Fact]
    public void SetCounterAbsolute_ShouldOverwriteInsteadOfAccumulate()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Create(
            (MetricNames.LabelHost, "node-a"),
            (MetricNames.LabelCpu, "0"),
            (MetricNames.LabelMode, "user"));

        registry.SetCounterAbsolute(MetricNames.NodeCpuSecondsTotal, labels, 3600);
        registry.SetCounterAbsolute(MetricNames.NodeCpuSecondsTotal, labels, 3660);

        var sample = registry.Snapshot().Single(s => s.Name == MetricNames.NodeCpuSecondsTotal);
        sample.Value.Should().Be(3660);
    }

    [Fact]
    public void SetGauge_ShouldOverwrite()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Empty;

        registry.SetGauge(MetricNames.DockerClientsPoolSize, labels, 3);
        registry.SetGauge(MetricNames.DockerClientsPoolSize, labels, 1);

        registry.Snapshot().Single(s => s.Name == MetricNames.DockerClientsPoolSize).Value.Should().Be(1);
    }

    [Fact]
    public void RecordHistogram_ShouldEmitCumulativeBucketsSumAndCount()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Empty;

        registry.RecordHistogram(MetricNames.HttpRequestDurationSeconds, labels, 0.003);
        registry.RecordHistogram(MetricNames.HttpRequestDurationSeconds, labels, 0.02);

        var samples = registry.Snapshot().Where(s => s.Name == MetricNames.HttpRequestDurationSeconds).ToList();

        // +Inf 桶的累计数必须等于 _count（Prometheus 的硬要求）。
        var inf = samples.Single(s => s.Suffix == "_bucket" && s.BucketUpperBound is null);
        var count = samples.Single(s => s.Suffix == "_count");
        inf.Value.Should().Be(2);
        count.Value.Should().Be(2);

        var sum = samples.Single(s => s.Suffix == "_sum");
        sum.Value.Should().BeApproximately(0.023, 0.0001);

        // 桶是累计的：落在 0.01 桶里的样本，其 0.025 及以上的桶也要算进去。
        var le025 = samples.Single(s => s.Suffix == "_bucket" && s.BucketUpperBound == 0.025);
        le025.Value.Should().Be(2);
    }

    [Fact]
    public void RemoveSeries_ShouldRemoveOnlyThatSeries()
    {
        var registry = new MetricsRegistry();
        MetricLabels first = MetricLabels.Create((MetricNames.LabelHost, "node-a"));
        MetricLabels second = MetricLabels.Create((MetricNames.LabelHost, "node-b"));

        registry.SetGauge(MetricNames.NodeLoad1, first, 1);
        registry.SetGauge(MetricNames.NodeLoad1, second, 2);

        registry.RemoveSeries(MetricNames.NodeLoad1, first).Should().BeTrue();

        var remaining = registry.Snapshot().Where(s => s.Name == MetricNames.NodeLoad1).ToList();
        remaining.Should().ContainSingle();
        remaining[0].LabelValues.Should().Contain("node-b");
    }

    [Fact]
    public void Write_WhenMetricNameNotRegistered_ShouldThrow()
    {
        var registry = new MetricsRegistry();

        var act = () => registry.IncrementCounter("totally_unregistered", MetricLabels.Empty);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Write_WhenLabelNotAllowed_ShouldThrow()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Create((MetricNames.LabelName, "web"));

        var act = () => registry.SetGauge(MetricNames.NodeLoad1, labels, 1);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Format_ShouldRenderHelpTypeAndSamples()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Create((MetricNames.LabelHost, "node-a"));

        registry.SetGauge(MetricNames.NodeLoad1, labels, 0.5);

        var text = PrometheusTextFormatter.Format(registry.Snapshot());

        text.Should().Contain("# HELP node_load1");
        text.Should().Contain("# TYPE node_load1 gauge");
        text.Should().Contain("node_load1{host=\"node-a\"} 0.5");
    }

    [Fact]
    public void Format_WhenNoLabels_ShouldNotRenderEmptyBraces()
    {
        var registry = new MetricsRegistry();

        registry.SetGauge(MetricNames.DockerClientsPoolSize, MetricLabels.Empty, 2);

        var text = PrometheusTextFormatter.Format(registry.Snapshot());

        text.Should().Contain("whalefleet_node_docker_clients_pool_size 2");
        text.Should().NotContain("{}");
    }

    [Fact]
    public void Format_ShouldEscapeLabelValues()
    {
        var registry = new MetricsRegistry();
        MetricLabels labels = MetricLabels.Create((MetricNames.LabelHost, "a\"b\\c"));

        registry.SetGauge(MetricNames.NodeLoad1, labels, 1);

        var text = PrometheusTextFormatter.Format(registry.Snapshot());

        text.Should().Contain("host=\"a\\\"b\\\\c\"");
    }
}
