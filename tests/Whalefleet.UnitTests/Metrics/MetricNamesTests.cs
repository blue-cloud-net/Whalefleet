using FluentAssertions;

using Whalefleet.Application.Abstractions.Metrics;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// 指标登记表（0.19.0）的单测。
/// </summary>
/// <remarks>
/// <para>守护的是<b>标签纪律</b>：只有登记过的指标名与白名单里的标签名才能写进指标仓储。
/// 这条纪律一旦破了，高基数标签（容器 ID、原始 URL）就会混进指标里，
/// 把采集端撑爆——而这种事故<b>不会</b>报任何错。</para>
/// </remarks>
public sealed class MetricNamesTests
{
    [Fact]
    public void Resolve_WhenNameRegistered_ShouldReturnDefinition()
    {
        MetricNames.Resolve(MetricNames.HttpRequestsTotal).Type.Should().Be(MetricType.Counter);
        MetricNames.Resolve(MetricNames.NodeLoad1).Type.Should().Be(MetricType.Gauge);
    }

    [Theory]
    [InlineData("node_foo_total")]
    [InlineData("node_memory_")]
    [InlineData("node_memory__bytes")]
    [InlineData("container_whatever")]
    [InlineData("whalefleet_node_unknown")]
    public void Resolve_WhenNameNotRegistered_ShouldThrow(string name)
    {
        var act = () => MetricNames.Resolve(name);

        act.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("node_memory_MemTotal_bytes")]
    [InlineData("node_memory_HugePages_Total")]
    public void Resolve_WhenNameMatchesMemoryPattern_ShouldReturnGauge(string name)
    {
        MetricNames.Resolve(name).Type.Should().Be(MetricType.Gauge);
    }

    [Fact]
    public void ValidateLabels_WhenLabelNotAllowedForMetric_ShouldThrow()
    {
        MetricLabels labels = MetricLabels.Create(
            (MetricNames.LabelHost, "node-a"),
            (MetricNames.LabelName, "web"));

        var act = () => MetricNames.ValidateLabels(MetricNames.NodeLoad1, labels);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void ValidateLabels_WhenLabelsAllowed_ShouldNotThrow()
    {
        MetricLabels labels = MetricLabels.Create(
            (MetricNames.LabelHost, "node-a"),
            (MetricNames.LabelCpu, "0"),
            (MetricNames.LabelMode, "user"));

        var act = () => MetricNames.ValidateLabels(MetricNames.NodeCpuSecondsTotal, labels);

        act.Should().NotThrow();
    }

    [Fact]
    public void ValidateLabels_WhenLabelValueEmpty_ShouldThrow()
    {
        MetricLabels labels = MetricLabels.Create((MetricNames.LabelHost, String.Empty));

        var act = () => MetricNames.ValidateLabels(MetricNames.NodeLoad1, labels);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void IsInKnownNamespace_ShouldAcceptOnlyThreeFamilies()
    {
        MetricNames.IsInKnownNamespace("node_cpu_seconds_total").Should().BeTrue();
        MetricNames.IsInKnownNamespace("container_cpu_usage_seconds_total").Should().BeTrue();
        MetricNames.IsInKnownNamespace("whalefleet_node_http_requests_total").Should().BeTrue();
        MetricNames.IsInKnownNamespace("http_requests_total").Should().BeFalse();
    }
}
