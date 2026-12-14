using FluentAssertions;

using Whalefleet.Agent.Transport;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// 宿主机采样器的归一化规则（0.19.0）。
/// </summary>
/// <remarks>
/// <para>目前只守网卡名归一化这一条——它是<b>真实踩过的坑</b>：
/// 环境变量留空时配置绑定出来的是<b>长度 1 的空串数组</b>（<c>FOO__0=""</c> ⇒ <c>[""]</c>），
/// 而「点名了空串」在网卡匹配里等价于「点名了一个叫空串的网卡」——
/// 它当然找不到，于是整个网络项报 <c>interface-missing</c>，
/// 而部署者<b>明明什么都没配</b>。</para>
/// <para>症状因此极其费解：compose 里 <c>NIC: "${HOST_METRICS_NIC:-}"</c> 留空，
/// 界面却报「找不到目标网卡」，查配置的人怎么也想不明白
/// 「没配」怎么会变成「配了个不存在的网卡」。</para>
/// <para>过滤放在传输层的共享采样器里（平台本地采集与 Agent 共用那一处），
/// 才不会出现「平台不滤、Agent 滤」这种漂移。</para>
/// </remarks>
public sealed class HostMetricsSamplerTests
{
    [Fact]
    public void NormalizeNetworkInterfaces_WhenNull_ShouldReturnEmpty()
    {
        HostMetricsSampler.NormalizeNetworkInterfaces(null).Should().BeEmpty();
    }

    [Fact]
    public void NormalizeNetworkInterfaces_WhenEmpty_ShouldReturnEmpty()
    {
        HostMetricsSampler.NormalizeNetworkInterfaces([]).Should().BeEmpty();
    }

    [Fact]
    public void NormalizeNetworkInterfaces_WhenSingleEmptyString_ShouldReturnEmpty()
    {
        // ⚠️ 这一条就是那个坑本身：`FOO__0=""` 绑定出来的是 `[""]`。
        HostMetricsSampler.NormalizeNetworkInterfaces([""]).Should().BeEmpty();
    }

    [Fact]
    public void NormalizeNetworkInterfaces_WhenWhitespaceOnly_ShouldReturnEmpty()
    {
        HostMetricsSampler.NormalizeNetworkInterfaces(["  ", "\t"]).Should().BeEmpty();
    }

    [Fact]
    public void NormalizeNetworkInterfaces_WhenMixed_ShouldDropBlanksAndKeepNames()
    {
        IReadOnlyList<string> result = HostMetricsSampler.NormalizeNetworkInterfaces(
            ["eno2", "", "  ", "bond0"]);

        result.Should().HaveCount(2);
        result[0].Should().Be("eno2");
        result[1].Should().Be("bond0");
    }

    [Fact]
    public void NormalizeNetworkInterfaces_ShouldTrimSurroundingWhitespace()
    {
        // 配置里手抖多打一个空格不该让网卡「找不到」。
        HostMetricsSampler.NormalizeNetworkInterfaces([" eno2 "]).Should().ContainSingle()
            .Which.Should().Be("eno2");
    }
}
