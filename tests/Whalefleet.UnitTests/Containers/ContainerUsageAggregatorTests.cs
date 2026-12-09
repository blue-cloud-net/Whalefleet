using System.Threading.Channels;

using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Whalefleet.Application.Abstractions.Realtime;
using Whalefleet.Application.Containers;

using Xunit;

namespace Whalefleet.UnitTests.Containers;

/// <summary>
/// 容器占用聚合器（<see cref="ContainerUsageAggregator"/>）的单元测试。
/// </summary>
/// <remarks>
/// <para><b>为什么这组用例必须存在</b>：聚合器负责三件「错了也不会报错」的事——
/// 选哪些容器去采样、覆盖率怎么报、首帧没到时显示什么。
/// 它们的失败形态都是**界面上的沉默失真**：采样了 3 个却写成「全机 3 个」、
/// 没采到数却显示成 0%、超上限被截断却不告诉用户。</para>
/// <para><b>为什么用假采样器</b>：这里要验的是聚合器的编排（选样 / 计数 / 释放），
/// 而采样器本身的泵与节流已由 <see cref="ContainerStatsSamplerTests"/> 单独钉住。</para>
/// </remarks>
public sealed class ContainerUsageAggregatorTests
{
    /// <summary>
    /// 等待条件成立的超时（假采样器一推就到，这个值只是防挂死的保险）。
    /// </summary>
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task 容器数不超过上限时_不标记截断且计数完整()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10);

        var result = await aggregator.BuildAsync("local", [Container("a"), Container("b")]);

        result.Containers.Should().HaveCount(2);
        result.SampledCount.Should().Be(2, "两个容器都建立了订阅");
        result.RunningCount.Should().Be(2, "可见的运行中容器数");
        result.Truncated.Should().BeFalse("没有超出上限，不该出现截断提示");
    }

    [Fact]
    public async Task 容器数超过上限时_按上限截断并如实标记()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 2);

        var result = await aggregator.BuildAsync("local", [Container("a"), Container("b"), Container("c")]);

        result.Containers.Should().HaveCount(2, "上限是 2，超出的那个不进结果");
        result.SampledCount.Should().Be(2);
        result.RunningCount.Should().Be(3, "运行中容器数是 3——覆盖率不足必须看得见");
        result.Truncated.Should().BeTrue("被上限截断时必须标记，否则界面会把「采样了 2 个」说成「全机 3 个」");
    }

    [Fact]
    public async Task 订阅失败的容器_不计入采样数也不出现在结果里()
    {
        var sampler = new FakeStatsSampler { Failing = ["b"] };
        var aggregator = CreateAggregator(sampler, max: 10);

        var result = await aggregator.BuildAsync("local", [Container("a"), Container("b")]);

        result.Containers.Should().ContainSingle().Which.ContainerId.Should().Be("a");
        result.SampledCount.Should().Be(1, "没建起订阅的容器不算「在采样」");
        result.RunningCount.Should().Be(2);
        result.Truncated.Should().BeFalse("上限是 10、失败的只有 1 个 ⇒ 不是被上限截断，不能说「已达采样上限」");
        result.SampledCount.Should().BeLessThan(result.RunningCount, "覆盖率不足由「采样数 < 运行中容器数」表达");
    }

    [Fact]
    public async Task 超过上限且其中有订阅失败时_仍标记截断但采样数只算成功的()
    {
        var sampler = new FakeStatsSampler { Failing = ["b"] };
        var aggregator = CreateAggregator(sampler, max: 2);

        var result = await aggregator.BuildAsync("local", [Container("a"), Container("b"), Container("c")]);

        result.SampledCount.Should().Be(1, "上限内的 b 订阅失败 ⇒ 只有 a 算采样成功");
        result.RunningCount.Should().Be(3, "可见的运行中容器数是 3");
        result.Truncated.Should().BeTrue("可见 3 个 > 上限 2 ⇒ 被上限截断");
    }

    [Fact]
    public async Task 首帧未到时_各项值为空而不是零()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10);

        var result = await aggregator.BuildAsync("local", [Container("a")]);

        var entry = result.Containers.Should().ContainSingle().Subject;
        entry.CpuPercent.Should().BeNull("首帧还没到，显示 0 会被读成「没有占用」");
        entry.MemoryUsage.Should().BeNull();
        entry.NetworkRxBytesPerSecond.Should().BeNull();
        entry.NetworkTxBytesPerSecond.Should().BeNull();
        entry.SampleTimestamp.Should().BeNull();
    }

    [Fact]
    public async Task 首帧到达后_各项有值且未设上限的内存上限是零()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10);

        await aggregator.BuildAsync("local", [Container("a")]);
        sampler.Push("a", new ContainerStatsSample("a", 12.5, 1024, 0, 10, 20, 1.5, 2.5, DateTimeOffset.UtcNow));

        // 后台消费任务是异步的 ⇒ 轮询到帧进缓存为止，而不是假设它已经跑完
        ContainerUsageEntry? entry = null;
        var deadline = DateTime.UtcNow + _timeout;
        while (DateTime.UtcNow < deadline)
        {
            var snapshot = await aggregator.BuildAsync("local", [Container("a")]);
            entry = snapshot.Containers.SingleOrDefault();
            if (entry?.CpuPercent is not null)
            {
                break;
            }

            await Task.Delay(10);
        }

        entry.Should().NotBeNull();
        entry!.CpuPercent.Should().Be(12.5);
        entry.MemoryUsage.Should().Be(1024);
        entry.MemoryLimit.Should().Be(0, "守护进程未设限时上限是 0，不是 null");
        entry.NetworkRxBytesPerSecond.Should().Be(1.5);
        entry.NetworkTxBytesPerSecond.Should().Be(2.5);
        entry.SampleTimestamp.Should().NotBeNull();
    }

    [Fact]
    public async Task 列表顺序变化时_已订阅的容器保持被采样()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 2);

        var first = await aggregator.BuildAsync("local", [Container("a"), Container("b"), Container("c")]);
        first.Containers.Select(item => item.ContainerId).Should().BeEquivalentTo(["a", "b"]);

        // 守护进程返回顺序变了（容器重启就会变）——正在看的那两个不该被换掉
        var second = await aggregator.BuildAsync("local", [Container("c"), Container("a"), Container("b")]);

        second.Containers.Select(item => item.ContainerId).Should().BeEquivalentTo(["a", "b"], "已有订阅的容器优先，采样对象保持稳定");
        second.Truncated.Should().BeTrue();
    }

    [Fact]
    public async Task 容器不再可见时_它的订阅被释放()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10);

        await aggregator.BuildAsync("local", [Container("a"), Container("b")]);
        sampler.ActiveSubscriptions.Should().Be(2);

        var result = await aggregator.BuildAsync("local", [Container("a")]);

        result.Containers.Should().ContainSingle().Which.ContainerId.Should().Be("a");
        sampler.Released.Should().Be(1, "不可见的容器不能继续占着 Docker 流");
        sampler.ActiveSubscriptions.Should().Be(1);
    }

    [Fact]
    public async Task 主机长时间无查询时_空闲清理释放其订阅()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10, idleMinutes: 0);

        await aggregator.BuildAsync("local", [Container("a")]);
        sampler.ActiveSubscriptions.Should().Be(1);

        var released = await aggregator.ReleaseIdleHostsAsync();

        released.Should().Be(1);
        sampler.ActiveSubscriptions.Should().Be(0, "没人再查的主机不能永久占着 Docker 流");
    }

    [Fact]
    public async Task 刚刚查询过的主机_不会被空闲清理误伤()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10, idleMinutes: 5);

        await aggregator.BuildAsync("local", [Container("a")]);

        var released = await aggregator.ReleaseIdleHostsAsync();

        released.Should().Be(0);
        sampler.ActiveSubscriptions.Should().Be(1);
    }

    [Fact]
    public async Task 停止时_全部订阅被释放()
    {
        var sampler = new FakeStatsSampler();
        var aggregator = CreateAggregator(sampler, max: 10);

        await aggregator.BuildAsync("local", [Container("a"), Container("b")]);

        var released = await aggregator.ReleaseAllAsync();

        released.Should().Be(2, "进程停止时不释放，订阅会一直挂着");
        sampler.ActiveSubscriptions.Should().Be(0);
    }

    [Fact]
    public void 配置非法时_校验不通过()
    {
        new UsageOptions { MaxContainersPerHost = 0 }.IsValid().Should().BeFalse("每主机采样上限必须是正值");
        new UsageOptions { HostIdleReleaseMinutes = 0 }.IsValid().Should().BeFalse();
        new UsageOptions { ReleaseSweepSeconds = 0 }.IsValid().Should().BeFalse();
        new UsageOptions().IsValid().Should().BeTrue();
    }

    /// <summary>
    /// 造一个聚合器。
    /// </summary>
    /// <param name="sampler">假采样器。</param>
    /// <param name="max">每主机采样上限。</param>
    /// <param name="idleMinutes">空闲释放分钟数。</param>
    /// <returns>聚合器。</returns>
    private static ContainerUsageAggregator CreateAggregator(
        FakeStatsSampler sampler,
        int max = 100,
        int idleMinutes = 5)
    {
        var options = Options.Create(new UsageOptions
        {
            MaxContainersPerHost = max,
            HostIdleReleaseMinutes = idleMinutes,
            ReleaseSweepSeconds = 60,
        });

        return new ContainerUsageAggregator(sampler, options, NullLogger<ContainerUsageAggregator>.Instance);
    }

    /// <summary>
    /// 造一个容器列表项。
    /// </summary>
    /// <param name="id">容器标识。</param>
    /// <returns>容器列表项。</returns>
    private static ContainerSummary Container(string id) =>
        new(id, $"name-{id}", "nginx:latest", "sha256:img", "nginx", DateTimeOffset.UnixEpoch, "running", "Up 1 hour", [], null, null, null);

    /// <summary>
    /// 假的采样器：只提供「订阅」这一件事，帧由测试自己推。
    /// </summary>
    private sealed class FakeStatsSampler : IContainerStatsSampler
    {
        private readonly Dictionary<string, Channel<ContainerStatsSample>> _channels = new(StringComparer.Ordinal);

        /// <summary>订阅过的容器标识（按顺序）。</summary>
        public List<string> Subscribed { get; } = [];

        /// <summary>已释放的订阅数。</summary>
        public int Released { get; private set; }

        /// <summary>订阅时抛异常的容器标识。</summary>
        public HashSet<string> Failing { get; init; } = new(StringComparer.Ordinal);

        /// <summary>当前仍然有效的订阅数。</summary>
        public int ActiveSubscriptions => this._channels.Count;

        /// <inheritdoc />
        public ContainerStatsSubscription Subscribe(string hostId, string containerId)
        {
            if (this.Failing.Contains(containerId))
            {
                throw new InvalidOperationException("订阅失败");
            }

            this.Subscribed.Add(containerId);

            var channel = Channel.CreateUnbounded<ContainerStatsSample>();
            this._channels[containerId] = channel;

            return new ContainerStatsSubscription(
                () =>
                {
                    this.Released++;
                    this._channels.Remove(containerId);
                    return ValueTask.CompletedTask;
                },
                channel,
                []);
        }

        /// <summary>
        /// 推一帧给某个容器。
        /// </summary>
        /// <param name="containerId">容器标识。</param>
        /// <param name="sample">采样帧。</param>
        public void Push(string containerId, ContainerStatsSample sample) =>
            this._channels[containerId].Writer.TryWrite(sample);
    }
}
