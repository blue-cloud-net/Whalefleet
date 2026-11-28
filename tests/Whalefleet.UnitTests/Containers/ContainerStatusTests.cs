using FluentAssertions;

using Whalefleet.Application.Containers;

using Xunit;

namespace Whalefleet.UnitTests.Containers;

/// <summary>
/// 容器状态文本的解析语义：退出码与「失败」判定。
/// </summary>
/// <remarks>
/// <para><b>为什么退出码要从状态文本里解析</b>：容器<b>列表</b>接口拿不到结构化的退出码——
/// <c>/containers/json</c> 只给一个 <c>Status</c> 文本。而分面计数要覆盖整台主机的容器，
/// 为此给每个容器发一次 inspect 是 N 次守护进程往返，不可行。</para>
///
/// <para><b>解析不出来必须当「没有退出码」</b>：猜一个退出码会把「正常退出」误判成「失败」，
/// 而谎报失败比漏报失败危险得多——用户会照着「失败」去排查一个其实正常的容器。</para>
/// </remarks>
public class ContainerStatusTests
{
    [Theory]
    [InlineData("Exited (0) 3 minutes ago", 0)]
    [InlineData("Exited (137) 2 hours ago", 137)]
    [InlineData("Exited (1) Less than a second ago", 1)]
    [InlineData("Dead (137) 2 hours ago", 137)]
    public void 退出码_从已退出的状态文本里解析出来(string status, int expected)
    {
        ContainerStatus.ParseExitCode(status).Should().Be(expected);
    }

    [Theory]
    [InlineData("Up 3 hours")]
    [InlineData("Up 2 hours (healthy)")]
    [InlineData("Created")]
    [InlineData("")]
    public void 退出码_仍在运行或从未启动时为空(string status)
    {
        ContainerStatus.ParseExitCode(status).Should().BeNull();
    }

    [Fact]
    public void 退出码_状态文本为空时为空()
    {
        ContainerStatus.ParseExitCode(null).Should().BeNull();
    }

    [Fact]
    public void 退出码_右括号缺失时为空()
    {
        // 文本格式变了就解析不出来——这时宁可不算失败，也不猜一个退出码。
        ContainerStatus.ParseExitCode("Exited (137").Should().BeNull();
    }

    [Fact]
    public void 退出码_括号里不是数字时为空()
    {
        ContainerStatus.ParseExitCode("Exited (unknown) 3 minutes ago").Should().BeNull();
    }

    [Theory]
    [InlineData("running", 0, false)]
    [InlineData("exited", 0, false)]
    [InlineData("exited", 137, true)]
    [InlineData("dead", 1, true)]
    public void 失败判定_未运行且退出码非零才算失败(string state, int exitCode, bool expected)
    {
        ContainerStatus.IsFailed(state, exitCode).Should().Be(expected);
    }

    [Fact]
    public void 失败判定_退出码未知时不算失败()
    {
        // 保守：退出码读不出来时按「已停止」处理，绝不谎报失败。
        ContainerStatus.IsFailed("exited", null).Should().BeFalse();
    }

    [Fact]
    public void 失败判定_退出码143_正常停止不算失败()
    {
        // 143 = 128 + SIGTERM：`docker stop` 发的信号，进程照着退了。
        // 把它算成失败会让「失败」这一档收进每一个正常停过的容器。
        ContainerStatus.IsFailed("exited", 143).Should().BeFalse();
    }

    [Fact]
    public void 失败判定_运行中的容器即便带着退出码也不算失败()
    {
        ContainerStatus.IsFailed("running", 137).Should().BeFalse();
    }

    [Theory]
    [InlineData("running", true)]
    [InlineData("paused", true)]
    [InlineData("restarting", true)]
    [InlineData("exited", false)]
    [InlineData("created", false)]
    [InlineData("dead", false)]
    public void 运行类判定_已暂停与重启中都算活着(string state, bool expected)
    {
        ContainerStatus.IsRunning(state).Should().Be(expected);
    }
}
