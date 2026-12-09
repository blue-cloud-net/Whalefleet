using FluentAssertions;

using Microsoft.Extensions.Configuration;

using Whalefleet.Api.Configuration;
using Whalefleet.Application.Abstractions.Metrics;

using Xunit;

namespace Whalefleet.IntegrationTests.Metrics;

/// <summary>
/// 本地宿主机指标采集的配置绑定（0.19.0）。
/// </summary>
/// <remarks>
/// <para><b>为什么要守这个</b>：配置项名写错、或者属性类型让绑定器无法赋值，
/// 症状都是**静默**的——采集器拿不到网卡名，于是按默认规则排除虚拟网卡，
/// 界面上「网卡」这一项永远是缺值，而日志里什么线索都没有。</para>
/// <para><b>尤其要守数组下标绑定</b>：网卡列表在环境变量里是
/// <c>LOCALHOSTMETRICS__NETWORKINTERFACES__0</c>，
/// 而属性声明成了 <c>init</c>——绑定器对 <c>init</c> 属性能不能赋值，
/// 不实测就不知道。</para>
/// <para>放在集成测试项目：<c>ConfigurationReader</c> 在 Api 层（internal），
/// 而**单测项目不得引用 Api**（见 <c>AGENTS.md</c>）。</para>
/// </remarks>
public sealed class LocalHostMetricsOptionsTests
{
    private static IConfiguration Build(params (string Key, string Value)[] entries) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(entries.ToDictionary(e => e.Key, e => (string?)e.Value))
            .Build();

    [Fact]
    public void ReadLocalHostMetrics_WhenSectionAbsent_ShouldReturnDisabledDefaults()
    {
        // 默认必须是**关闭**：本地采集要读宿主视角的 /proc，
        // 没挂只读映射时它只会给出「没挂载」的缺值原因。
        LocalHostMetricsOptions options = ConfigurationReader.ReadLocalHostMetrics(Build());

        options.Enabled.Should().BeFalse();
        options.HostName.Should().Be("local");
        options.IntervalSeconds.Should().Be(15);
        options.DiskProbePath.Should().Be("/run/host-metrics/disk-probe");
        options.NetworkDevicePath.Should().Be("/run/host-metrics/net/dev");
        options.NetworkInterfaces.Should().BeEmpty();
    }

    [Fact]
    public void ReadLocalHostMetrics_ShouldBindScalarValues()
    {
        LocalHostMetricsOptions options = ConfigurationReader.ReadLocalHostMetrics(Build(
            ("LocalHostMetrics:Enabled", "true"),
            ("LocalHostMetrics:HostName", "node-a"),
            ("LocalHostMetrics:ExpectedEndpoint", "/var/run/docker.sock"),
            ("LocalHostMetrics:IntervalSeconds", "30"),
            ("LocalHostMetrics:DockerRootDir", "/var/lib/docker")));

        options.Enabled.Should().BeTrue();
        options.HostName.Should().Be("node-a");
        options.ExpectedEndpoint.Should().Be("/var/run/docker.sock");
        options.IntervalSeconds.Should().Be(30);
        options.DockerRootDir.Should().Be("/var/lib/docker");
    }

    [Fact]
    public void ReadLocalHostMetrics_ShouldBindNetworkInterfacesByIndex()
    {
        // ⚠️ 这条守的是**数组下标绑定**：
        // 环境变量形式是 LOCALHOSTMETRICS__NETWORKINTERFACES__0，
        // 而属性声明成了 init——绑定器若不能给 init 赋值，
        // 网卡名就永远拿不到，界面上「网卡」永远是缺值。
        LocalHostMetricsOptions options = ConfigurationReader.ReadLocalHostMetrics(Build(
            ("LocalHostMetrics:NetworkInterfaces:0", "eno2"),
            ("LocalHostMetrics:NetworkInterfaces:1", "bond0")));

        options.NetworkInterfaces.Should().HaveCount(2);
        options.NetworkInterfaces[0].Should().Be("eno2");
        options.NetworkInterfaces[1].Should().Be("bond0");
    }

    [Fact]
    public void ReadLocalHostMetrics_WhenNetworkInterfaceEntryIsEmpty_ShouldBindEmptyString()
    {
        // ⚠️ 这条守的是一个**真实踩过的坑**：环境变量留空时
        // （compose 里 `NIC: "${HOST_METRICS_NIC:-}"`），绑定出来的是
        // **长度 1 的空串数组**，不是空数组。
        // 配置层如实反映绑定结果（这是它该做的事），
        // 但「空串」必须在采集侧被过滤掉——否则它等价于
        // 「点名了一个叫空串的网卡」，界面上就报「找不到目标网卡」，
        // 而部署者明明什么都没配。
        // 过滤发生在 HostMetricsSampler 的构造里（平台与 Agent 共用那一处）。
        LocalHostMetricsOptions options = ConfigurationReader.ReadLocalHostMetrics(Build(
            ("LocalHostMetrics:NetworkInterfaces:0", "")));

        options.NetworkInterfaces.Should().HaveCount(1);
        options.NetworkInterfaces[0].Should().BeEmpty();
    }
}
