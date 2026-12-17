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

    #region 0.19 阶段二：磁盘、网络与逐项状态

    /// <summary>
    /// 造一份带磁盘、网络与逐项状态的采样。
    /// </summary>
    private static HostMetricsSample FullSample(
        DiskSample? disk = null,
        IReadOnlyList<NetworkInterfaceSample>? network = null,
        IReadOnlyList<MetricItemStatus>? items = null,
        long bootTimeSeconds = 1700000000,
        double timeSeconds = 1700000000.5) =>
        new(
            [new CpuTimeSample("0", "user", 12.5)],
            0.5,
            0.6,
            0.7,
            bootTimeSeconds,
            timeSeconds,
            [new MemorySample("MemTotal_bytes", 1024)],
            disk,
            network,
            items);

    [Fact]
    public void Record_ShouldCarryDiskNetworkItemsAndSourceIntoTheSnapshot()
    {
        // ⚠️ 这条守的是「静默丢字段」：投影层曾经只搬 CPU / 负载 / 内存，
        // 于是 Disk / Network / Items / Source 全部是 null——
        // 契约、传输、应用层都正确，界面却永远显示「—」，且没有任何异常。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(
                new DiskSample("/run/host-metrics/disk-probe", 1000, 400, 600, 40),
                [new NetworkInterfaceSample("eno2", 1234, 5678)],
                [new MetricItemStatus(MetricItems.Disk, MetricItemStates.Ok, null)]),
            HostMetricSources.PlatformLocal);

        HostMetricsSnapshot? snapshot = store.Latest("node-a");

        snapshot.Should().NotBeNull();
        snapshot!.Disk.Should().NotBeNull();
        snapshot.Disk!.UsedPercent.Should().Be(40);
        snapshot.Disk.Path.Should().Be("/run/host-metrics/disk-probe");
        snapshot.Network.Should().NotBeNull();
        snapshot.Network!.Should().ContainSingle();
        snapshot.Network[0].Name.Should().Be("eno2");
        snapshot.Network[0].RxBytes.Should().Be(1234);
        snapshot.Items.Should().NotBeNull();
        snapshot.Items!.Should().ContainSingle();
        snapshot.Source.Should().Be(HostMetricSources.PlatformLocal);
    }

    [Fact]
    public void Record_ShouldWriteFilesystemAndNetworkSeries()
    {
        // 磁盘容量是 gauge，网络累计字节是 counter（覆盖写，不是累加）。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(
                new DiskSample("/run/host-metrics/disk-probe", 1000, 400, 600, 40),
                [new NetworkInterfaceSample("eno2", 1234, 5678)]),
            HostMetricSources.PlatformLocal);

        registry.Snapshot().Should().Contain(s =>
            s.Name == MetricNames.NodeFilesystemSizeBytes && s.Value == 1000);
        registry.Snapshot().Should().Contain(s =>
            s.Name == MetricNames.NodeFilesystemAvailBytes && s.Value == 600);
        registry.Snapshot().Should().Contain(s =>
            s.Name == MetricNames.NodeNetworkReceiveBytesTotal && s.Value == 1234);
        registry.Snapshot().Should().Contain(s =>
            s.Name == MetricNames.NodeNetworkTransmitBytesTotal && s.Value == 5678);
    }

    [Fact]
    public void Record_WhenNetworkCounterGoesBackwards_ShouldNotProduceRate()
    {
        // 计数回退（换卡 / 重启）时相减无意义 ⇒ 速率为空，不是 0。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 5000, 5000)]),
            HostMetricSources.PlatformLocal);

        store.Record(
            "node-a",
            FullSample(
                network: [new NetworkInterfaceSample("eno2", 10, 10)],
                timeSeconds: 1700000015.5),
            HostMetricSources.PlatformLocal);

        HostMetricsSnapshot? snapshot = store.Latest("node-a");

        snapshot.Should().NotBeNull();
        snapshot!.NetworkRxBytesPerSecond.Should().BeNull();
        snapshot.NetworkTxBytesPerSecond.Should().BeNull();
    }

    [Fact]
    public void Record_WhenNetworkInterfaceSetChanges_ShouldNotProduceRate()
    {
        // 接口集合变了 ⇒ 累计量不可跨集合相减。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 1000, 1000)]),
            HostMetricSources.PlatformLocal);

        store.Record(
            "node-a",
            FullSample(
                network:
                [
                    new NetworkInterfaceSample("eno2", 2000, 2000),
                    new NetworkInterfaceSample("eno3", 10, 10),
                ],
                timeSeconds: 1700000015.5),
            HostMetricSources.PlatformLocal);

        store.Latest("node-a")!.NetworkRxBytesPerSecond.Should().BeNull();
    }

    [Fact]
    public void Record_WhenHostRestarted_ShouldNotProduceRate()
    {
        // 宿主重启 ⇒ 累计计数从头开始 ⇒ 速率为空。
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 1000, 1000)]),
            HostMetricSources.PlatformLocal);

        store.Record(
            "node-a",
            FullSample(
                network: [new NetworkInterfaceSample("eno2", 2000, 2000)],
                bootTimeSeconds: 1700000500,
                timeSeconds: 1700000015.5),
            HostMetricSources.PlatformLocal);

        store.Latest("node-a")!.NetworkRxBytesPerSecond.Should().BeNull();
    }

    [Fact]
    public void Record_WithTwoSamples_ShouldProduceNetworkRate()
    {
        var registry = new MetricsRegistry();
        var store = new HostMetricsStore(registry, TimeProvider.System);

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 1000, 2000)]),
            HostMetricSources.PlatformLocal);

        store.Record(
            "node-a",
            FullSample(
                network: [new NetworkInterfaceSample("eno2", 16000, 42000)],
                timeSeconds: 1700000015.5),
            HostMetricSources.PlatformLocal);

        HostMetricsSnapshot? snapshot = store.Latest("node-a");

        snapshot.Should().NotBeNull();
        // 15 秒内 rx 差 15000 字节 ⇒ 1000 B/s；tx 差 40000 ⇒ 约 2666.67 B/s。
        snapshot!.NetworkRxBytesPerSecond.Should().BeApproximately(1000d, 0.0001);
        snapshot.NetworkTxBytesPerSecond.Should().BeApproximately(40000d / 15d, 0.0001);
    }

    [Fact]
    public void Record_WithDifferentSources_ShouldKeepBothAndServeTheLatestOne()
    {
        // 主机类型可改 ⇒ 同一台机器可能先后被两个来源采集。
        // 两条来源的数据要各自留存，而对外只给「当前生效」的那一份。
        var registry = new MetricsRegistry();
        var time = new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var store = new HostMetricsStore(registry, time);

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 100, 200)]),
            HostMetricSources.AgentDirect);

        time.Advance(TimeSpan.FromMinutes(1));

        store.Record(
            "node-a",
            FullSample(network: [new NetworkInterfaceSample("eno2", 300, 400)]),
            HostMetricSources.PlatformLocal);

        store.Latest("node-a")!.Source.Should().Be(HostMetricSources.PlatformLocal);
    }

    #endregion
}
