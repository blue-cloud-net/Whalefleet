using FluentAssertions;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Infrastructure.Agents;
using Whalefleet.Infrastructure.Metrics;
using Whalefleet.IntegrationTests.Infrastructure;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// 宿主机指标存储的测试（0.19.0）。
/// </summary>
/// <remarks>
/// <para>守护的是三件容易「静默出错」的事：</para>
/// <list type="number">
/// <item><b>CPU 必须覆盖写</b>：累计量用累加会让 CPU 使用率一路涨到几千 %。</item>
/// <item><b>不合规的内存键不能拖垮整台主机</b>：内核决定 <c>/proc/meminfo</c> 的键名，
/// 一个多出来的怪键不该让这台机器的所有指标全丢。</item>
/// <item><b>主机改名与下线必须清掉旧序列</b>：否则面板上会一直挂着已经不存在的机器。</item>
/// </list>
/// </remarks>
public sealed class HostMetricsStoreTests
{
    private static HostMetricsSample Sample(string memoryKey = "MemTotal_bytes", double memoryValue = 1024) =>
        new(
            [
                new CpuTimeSample("0", "user", 12.5),
                new CpuTimeSample("0", "guest", 0.5, Guest: true),
            ],
            0.5,
            0.6,
            0.7,
            1700000000,
            1700000000.5,
            [new MemorySample(memoryKey, memoryValue)]);

    [Fact]
    public void Record_ShouldWriteCpuAsAbsoluteCounterWithHostCpuModeLabels()
    {
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record("node-a", Sample(), HostMetricSources.AgentDirect);

        var sample = registry.Snapshot()
            .Single(s => s.Name == MetricNames.NodeCpuSecondsTotal && s.LabelValues.Contains("user"));

        sample.Value.Should().Be(12.5);
        sample.LabelNames.Should().BeEquivalentTo(["host", "cpu", "mode"]);
        sample.LabelValues.Should().Contain("node-a");
    }

    [Fact]
    public void Record_ShouldWriteGuestFamilySeparately()
    {
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record("node-a", Sample(), HostMetricSources.AgentDirect);

        registry.Snapshot().Should().Contain(s => s.Name == MetricNames.NodeCpuGuestSecondsTotal);
    }

    [Fact]
    public void Record_ShouldWriteMemoryWithBytesSuffixKey()
    {
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record("node-a", Sample(), HostMetricSources.AgentDirect);

        registry.Snapshot().Should().Contain(s =>
            s.Name == "node_memory_MemTotal_bytes" && s.Value == 1024);
    }

    [Fact]
    public void Record_WhenMemoryKeyNotAValidMetricName_ShouldSkipItAndNotThrow()
    {
        // 内核多出一个带非法字符的键，不该让这台主机的其它指标全丢，
        // 更不该把异常抛到采集通道上去。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        var act = () => store.Record("node-a", Sample("1bad-key", 1), HostMetricSources.AgentDirect);

        act.Should().NotThrow();
        registry.Snapshot().Should().NotContain(s => s.Name.Contains("1bad"));
        registry.Snapshot().Should().Contain(s => s.Name == MetricNames.NodeLoad1);
    }

    [Fact]
    public void Prune_WhenHostRenamed_ShouldRemoveOldLabelledSeries()
    {
        // 改名后新名字产生新条目；旧名字的条目不再被更新，
        // 静默超过阈值后连同它的序列一起被清掉——
        // 否则面板上会一直挂着已经不存在的旧名字。
        var registry = new MetricsRegistry();
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new HostMetricsStore(registry, time);

        store.Record("old-name", Sample(), HostMetricSources.AgentDirect);
        time.Advance(TimeSpan.FromMinutes(10));
        store.Record("new-name", Sample(), HostMetricSources.AgentDirect);

        store.Prune(TimeSpan.FromMinutes(5));

        registry.Snapshot().Should().NotContain(s => s.LabelValues.Contains("old-name"));
        registry.Snapshot().Should().Contain(s => s.LabelValues.Contains("new-name"));
    }

    [Fact]
    public void Prune_WhenHostSilentTooLong_ShouldRemoveItsSeries()
    {
        var registry = new MetricsRegistry();
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new HostMetricsStore(registry, time);

        store.Record("node-a", Sample(), HostMetricSources.AgentDirect);
        registry.Snapshot().Should().NotBeEmpty();

        time.Advance(TimeSpan.FromMinutes(10));
        store.Prune(TimeSpan.FromMinutes(5));

        registry.Snapshot().Should().BeEmpty();
    }

    [Fact]
    public void History_ShouldKeepAtMostSixtySamples()
    {
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);
        var hostId = Guid.NewGuid();

        for (int i = 0; i < 75; i++)
        {
            store.Record("node-a", Sample(), HostMetricSources.AgentDirect);
        }

        store.History("node-a").Should().HaveCount(HostMetricsStore.HistoryLimit);
    }
}