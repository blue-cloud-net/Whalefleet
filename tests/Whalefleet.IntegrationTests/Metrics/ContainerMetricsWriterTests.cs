using Docker.DotNet.Models;

using FluentAssertions;

using Whalefleet.Application.Abstractions.Metrics;
using Whalefleet.Application.Metrics;
using Whalefleet.Infrastructure.Metrics;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// 容器指标写入器（<c>ContainerMetricsWriter</c>）的测试（0.19.0）。
/// </summary>
/// <remarks>
/// <para>守护的是<b>「累计量必须覆盖写」</b>这条铁律：容器 CPU 时间与网络字节都是单调累计的，
/// 用累加会把「本次累计 3600 秒」写成「3600、7200、10800…」，
/// 面板上的 CPU 使用率会一路涨到几千 %——<b>而且不会报任何错</b>。</para>
/// <para>写入口是进程级的 <see cref="MetricsSink"/>（静态类拿不到 DI），
/// 因此这里借宿主启动时配置好的共享注册表来断言。</para>
/// </remarks>
#pragma warning disable CA1001
public sealed class ContainerMetricsWriterTests : IAsyncLifetime
#pragma warning restore CA1001
{
    private const string _host = "writer-test-host";
    private const string _container = "writer-test-container";
    private const string _image = "alpine:latest";

    private ApiFactory _factory = null!;

    /// <inheritdoc />
    public Task InitializeAsync()
    {
        _factory = new ApiFactory();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task DisposeAsync() => await _factory.DisposeAsync();

    [Fact]
    public async Task 写入_产出cAdvisor兼容的容器指标()
    {
        using var client = _factory.CreateClient();

        ContainerMetricsWriter.Write(_host, _container, _image, 1_700_000_000, BuildStats(2_000_000_000));

        IReadOnlyList<MetricSample> snapshot = MetricsRegistry.Shared.Snapshot();

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerCpuUsageSecondsTotal
            && sample.Value == 2
            && Label(sample, MetricNames.LabelCpu) == "total");

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerMemoryUsageBytes && sample.Value == 1_000_000);

        // 工作集 = 使用量 − 不活跃文件页（1_000_000 − 200_000）
        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerMemoryWorkingSetBytes && sample.Value == 800_000);

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerSpecMemoryLimitBytes && sample.Value == 4_000_000);

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerNetworkReceiveBytesTotal && sample.Value == 100);

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerNetworkTransmitBytesTotal && sample.Value == 200);

        snapshot.Should().Contain(sample =>
            sample.Name == MetricNames.ContainerStartTimeSeconds && sample.Value == 1_700_000_000);
    }

    [Fact]
    public async Task 累计量_重复写入是覆盖而不是累加()
    {
        using var client = _factory.CreateClient();

        ContainerMetricsWriter.Write(_host, _container, _image, 1_700_000_000, BuildStats(2_000_000_000));
        ContainerMetricsWriter.Write(_host, _container, _image, 1_700_000_000, BuildStats(3_000_000_000));

        IReadOnlyList<MetricSample> snapshot = MetricsRegistry.Shared.Snapshot();

        snapshot.Should().ContainSingle(sample =>
            sample.Name == MetricNames.ContainerCpuUsageSecondsTotal
            && sample.Value == 3,
            "CPU 累计秒是绝对值，累加会写成 2 + 3 = 5");
    }

    [Fact]
    public async Task 移除_容器停掉后不再有序列()
    {
        using var client = _factory.CreateClient();

        ContainerMetricsWriter.Write(_host, _container, _image, 1_700_000_000, BuildStats(2_000_000_000));
        ContainerMetricsWriter.Remove(_host, _container, _image);

        IReadOnlyList<MetricSample> snapshot = MetricsRegistry.Shared.Snapshot();

        // 序列留着的话，Prometheus 永远收不到 stale marker，面板上会一直显示一个已经不在的容器。
        snapshot.Should().NotContain(sample =>
            sample.Name == MetricNames.ContainerMemoryWorkingSetBytes
            && Label(sample, MetricNames.LabelName) == _container);
    }

    private static string? Label(MetricSample sample, string labelName)
    {
        for (int i = 0; i < sample.LabelNames.Count; i++)
        {
            if (sample.LabelNames[i] == labelName)
            {
                return sample.LabelValues[i];
            }
        }

        return null;
    }

    private static ContainerStatsResponse BuildStats(ulong totalCpuNanoseconds) =>
        new()
        {
            CPUStats = new CPUStats
            {
                CPUUsage = new CPUUsage { TotalUsage = totalCpuNanoseconds },
            },
            MemoryStats = new MemoryStats
            {
                Usage = 1_000_000,
                Limit = 4_000_000,
                Stats = new Dictionary<string, ulong> { ["inactive_file"] = 200_000 },
            },
            Networks = new Dictionary<string, NetworkStats>
            {
                ["eth0"] = new NetworkStats { RxBytes = 100, TxBytes = 200 },
            },
        };
}
