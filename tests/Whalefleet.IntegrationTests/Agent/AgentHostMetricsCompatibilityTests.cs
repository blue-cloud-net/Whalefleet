using FluentAssertions;

using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;

using Whalefleet.Agent.Transport;
using Whalefleet.Api.Agents;

using Xunit;

namespace Whalefleet.IntegrationTests.Agent;

/// <summary>
/// 直连 Agent 的<b>向后兼容</b>守卫（0.19.0）。
/// </summary>
/// <remarks>
/// <para><b>要防的事</b>：<c>GetHostMetrics</c> 是 0.19.0 才有的新方法，
/// 存量 Agent 上<b>根本不存在</b>——SignalR 会抛 <see cref="HubException"/>。
/// 若这个异常逃出心跳循环，连接会被拆掉，
/// <b>所有存量 Agent（哪怕是老版本、根本没这个方法）会一起被踢下线</b>。</para>
/// <para>一个「拿不到监控数据」的功能绝不该造成这个后果，因此这里逐条钉住：</para>
/// <list type="number">
/// <item>老版本 Agent 那种异常 → <b>吞掉</b>，返回空，继续心跳。</item>
/// <item>连接正在关闭的取消异常 → <b>必须抛出去</b>（否则循环停不下来）。</item>
/// </list>
/// </remarks>
public sealed class AgentHostMetricsCompatibilityTests
{
    [Fact]
    public async Task TryAsync_WhenAgentDoesNotImplementMethod_ShouldSwallowAndReturnNull()
    {
        var act = () => HostMetricsPull.TryAsync(
            () => throw new HubException("Failed to invoke 'GetHostMetrics' due to an error on the server."),
            NullLogger.Instance);

        var result = await act();

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryAsync_WhenPayloadIncompatible_ShouldSwallowAndReturnNull()
    {
        var act = () => HostMetricsPull.TryAsync(
            () => throw new System.Text.Json.JsonException("payload mismatch"),
            NullLogger.Instance);

        var result = await act();

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryAsync_WhenMetricNameInvalid_ShouldSwallowAndReturnNull()
    {
        // 采集来的数据不规整时，写指标会抛 ArgumentException。
        // 它同样不能逃出去——否则一台主机的怪数据能拖垮整条连接。
        var act = () => HostMetricsPull.TryAsync(
            () => throw new ArgumentException("指标未登记"),
            NullLogger.Instance);

        var result = await act();

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryAsync_WhenConnectionClosed_ShouldSwallowAndReturnNull()
    {
        var act = () => HostMetricsPull.TryAsync(
            () => throw new InvalidOperationException("connection closed"),
            NullLogger.Instance);

        var result = await act();

        result.Should().BeNull();
    }

    [Fact]
    public async Task TryAsync_WhenCancelled_ShouldPropagate()
    {
        // 取消意味着连接正在关闭，必须让心跳循环正常退出，
        // 而不是被当成「拿不到指标」继续空转。
        var act = () => HostMetricsPull.TryAsync(
            () => throw new OperationCanceledException(),
            NullLogger.Instance);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task TryAsync_WhenAgentAnswers_ShouldReturnSample()
    {
        var expected = new HostMetricsSample([], 1, 2, 3, 1700000000, 1700000000.5, []);

        var result = await HostMetricsPull.TryAsync(() => Task.FromResult(expected), NullLogger.Instance);

        result.Should().BeSameAs(expected);
    }
}
