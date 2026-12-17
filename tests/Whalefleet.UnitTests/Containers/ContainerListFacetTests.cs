using FluentAssertions;

using Microsoft.Extensions.Logging.Abstractions;

using Whalefleet.Application.Containers;

using Xunit;

namespace Whalefleet.UnitTests.Containers;

/// <summary>
/// 容器列表的<b>分面计数</b>与四档状态筛选。
/// </summary>
/// <remarks>
/// <para><b>这组语义对应一个真实缺陷</b>：界面上的四个状态筛选项是并排显示的，
/// 用户默认它们是同一批容器的四种切法。只要有一对不互斥，
/// 「全部」的数字就加不到一起，界面会被读成「算错了」。</para>
///
/// <para><b>为什么用假守护进程</b>：理由同 <see cref="ContainerListQueryTests"/>——
/// HTTP 往返 + JSON 反序列化才是最接近真实使用的一段，
/// 而退出码恰恰是在反序列化之后才从状态文本里解析出来的。</para>
/// </remarks>
public class ContainerListFacetTests
{
    /// <summary>
    /// 造一个指向假守护进程的服务。
    /// </summary>
    /// <param name="daemon">假守护进程。</param>
    /// <returns>容器查询用例。</returns>
    private static ContainerService ServiceFor(FakeDockerDaemon daemon) =>
        new(
            new StubDockerHostAccessor(daemon.Endpoint),
            new NoopAuditLogger(),
            NullLogger<ContainerService>.Instance,
            TestContainerAuthorization.Create(new StubDockerHostAccessor(daemon.Endpoint)),
            new ContainerAssignmentCoordinator(), new TestContainerAuthorization(),
            new ContainerSnapshotCache(TimeProvider.System));

    /// <summary>
    /// 五个容器：两个运行类、两个已退出、一个 dead。
    /// </summary>
    /// <returns>列表响应 JSON。</returns>
    private const string _mixedContainers = """
        [{"Id":"a1","Names":["/run"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"running","Status":"Up 3 hours","Ports":[]},
         {"Id":"a2","Names":["/paused"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"paused","Status":"Up (Paused)","Ports":[]},
         {"Id":"a3","Names":["/clean"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"exited","Status":"Exited (0) 3 minutes ago","Ports":[]},
         {"Id":"a4","Names":["/crashed"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"dead","Status":"Dead","Ports":[]},
         {"Id":"a5","Names":["/exit-two"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"exited","Status":"Exited (2) 2 hours ago","Ports":[]}]
        """;

    /// <summary>
    /// 四个带项目标签的容器：<c>shop</c> 两个（一个运行、一个正常退出）、
    /// <c>blog</c> 一个（运行）、以及一个<b>没有项目标签</b>的独立容器。
    /// </summary>
    /// <returns>列表响应 JSON。</returns>
    private const string _composedContainers = """
        [{"Id":"b1","Names":["/shop-api-1"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"running","Status":"Up 3 hours","Ports":[],
          "Labels":{"com.docker.compose.project":"shop","com.docker.compose.service":"api"}},
         {"Id":"b2","Names":["/shop-web-1"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"exited","Status":"Exited (0) 3 minutes ago","Ports":[],
          "Labels":{"com.docker.compose.project":"shop","com.docker.compose.service":"web"}},
         {"Id":"b3","Names":["/blog-1"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"running","Status":"Up 5 minutes","Ports":[],
          "Labels":{"com.docker.compose.project":"blog","com.docker.compose.service":"db"}},
         {"Id":"b4","Names":["/standalone"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
          "Created":1735689600,"State":"running","Status":"Up 1 hour","Ports":[]}]
        """;

    [Fact]
    public async Task 分面计数_四档互斥且加起来等于全部()
    {
        await using var daemon = new FakeDockerDaemon(_mixedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync("h", new ListContainersRequest { All = true });

        result.Counts.All.Should().Be(5);
        result.Counts.Running.Should().Be(2);
        result.Counts.Stopped.Should().Be(2);
        result.Counts.Failed.Should().Be(1);

        // 四档必须互斥可加，否则界面上的数字互相矛盾
        (result.Counts.Running + result.Counts.Stopped + result.Counts.Failed)
            .Should().Be(result.Counts.All);
    }

    [Fact]
    public async Task 分面计数_不受当前状态筛选影响()
    {
        // 计数是「搜索命中集合」的分面，不是「当前这一档」的数量：
        // 否则用户点一下「运行中」，另外三个数字全变成 0，筛选条失去对照意义。
        await using var daemon = new FakeDockerDaemon(_mixedContainers);
        var service = ServiceFor(daemon);

        var running = await service.ListAsync(
            "h", new ListContainersRequest { State = ContainerStateFilter.Running });

        running.Items.Should().HaveCount(2);
        running.Total.Should().Be(2);
        running.Counts.All.Should().Be(5);
        running.Counts.Running.Should().Be(2);
        running.Counts.Stopped.Should().Be(2);
        running.Counts.Failed.Should().Be(1);
    }

    [Fact]
    public async Task 分面计数_按搜索关键字收敛()
    {
        await using var daemon = new FakeDockerDaemon(_mixedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync(
            "h", new ListContainersRequest { All = true, Search = "crash" });

        result.Counts.All.Should().Be(1);
        result.Counts.Failed.Should().Be(1);
        result.Counts.Running.Should().Be(0);
        result.Counts.Stopped.Should().Be(0);
    }

    [Fact]
    public async Task 失败筛选_只返回dead容器()
    {
        await using var daemon = new FakeDockerDaemon(_mixedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync(
            "h", new ListContainersRequest { State = ContainerStateFilter.Failed });

        result.Items.Select(c => c.Id).Should().Equal("a4");
        result.Total.Should().Be(1);
    }

    [Fact]
    public async Task 已停止筛选_不含失败容器()
    {
        await using var daemon = new FakeDockerDaemon(_mixedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync(
            "h", new ListContainersRequest { State = ContainerStateFilter.Stopped });

        result.Items.Select(c => c.Id).Should().BeEquivalentTo(["a3", "a5"]);
        result.Total.Should().Be(2);
    }

    [Fact]
    public async Task 列表项_带出compose项目名与退出码()
    {
        var body = """
            [{"Id":"c1","Names":["/shop-api-1"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
              "Created":1735689600,"State":"exited","Status":"Exited (137) 2 hours ago","Ports":[],
              "Labels":{"com.docker.compose.project":"shop","com.docker.compose.service":"api"}},
             {"Id":"c2","Names":["/standalone"],"Image":"nginx","ImageID":"sha256:a","Command":"nginx",
              "Created":1735689600,"State":"running","Status":"Up 3 hours","Ports":[],
              "Labels":{"com.docker.compose.project":"  "}}]
            """;

        await using var daemon = new FakeDockerDaemon(body);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync("h", new ListContainersRequest { All = true });

        var composed = result.Items.Single(c => c.Id == "c1");
        composed.ComposeProject.Should().Be("shop");
        composed.ComposeService.Should().Be("api");
        composed.ExitCode.Should().Be(137);

        // 标签值为空白 → 退化成 null，界面上显示「—」而不是一段空白
        var standalone = result.Items.Single(c => c.Id == "c2");
        standalone.ComposeProject.Should().BeNull();
        standalone.ExitCode.Should().BeNull();
    }

    [Fact]
    public async Task 按项目计数_按compose项目分桶且无标签归到未分组()
    {
        await using var daemon = new FakeDockerDaemon(_composedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync("h", new ListContainersRequest { All = true });

        result.Counts.ByProject.Should().HaveCount(3);

        result.Counts.ByProject["shop"].Total.Should().Be(2);
        result.Counts.ByProject["shop"].Running.Should().Be(1);

        result.Counts.ByProject["blog"].Total.Should().Be(1);
        result.Counts.ByProject["blog"].Running.Should().Be(1);

        // 不属于任何 Compose 项目的容器归到空串键（界面显示「未分组」）
        result.Counts.ByProject[String.Empty].Total.Should().Be(1);
        result.Counts.ByProject[String.Empty].Running.Should().Be(1);
    }

    [Fact]
    public async Task 按项目计数_各项目总数加起来等于全部()
    {
        await using var daemon = new FakeDockerDaemon(_composedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync("h", new ListContainersRequest { All = true });

        // 组摘要是「这个项目整体」的读数：各组总数必须与四档计数的「全部」对得上，
        // 否则界面上的组行数字与顶部筛选条的数字会互相矛盾。
        result.Counts.ByProject.Values.Sum(count => count.Total)
            .Should().Be(result.Counts.All);

        result.Counts.ByProject.Values.Sum(count => count.Running)
            .Should().Be(result.Counts.Running);
    }

    [Fact]
    public async Task 按项目计数_不受当前状态筛选影响()
    {
        // ⚠️ 这是「跨页真实」的前提：组摘要统计的是**筛选之前**的集合，
        // 否则用户点一下「运行中」，所有项目的总数都缩成运行中那部分——
        // 组行上的数字会随筛选档跳变，看起来像「容器被删了」。
        await using var daemon = new FakeDockerDaemon(_composedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync(
            "h", new ListContainersRequest { State = ContainerStateFilter.Running });

        // 夹具里运行类的是 b1 / b3 / b4 三个（b2 已正常退出）
        result.Items.Should().HaveCount(3);
        result.Counts.ByProject["shop"].Total.Should().Be(2);
        result.Counts.ByProject["shop"].Running.Should().Be(1);
    }

    [Fact]
    public async Task 标签筛选_列表和项目计数使用同一批容器()
    {
        await using var daemon = new FakeDockerDaemon(_composedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync("h", new ListContainersRequest
        {
            Label = "com.docker.compose.project=shop",
            State = ContainerStateFilter.Running
        });

        result.Items.Should().ContainSingle().Which.Id.Should().Be("b1");
        result.Counts.All.Should().Be(2);
        result.Counts.Running.Should().Be(1);
        result.Counts.ByProject.Should().ContainSingle().Which.Key.Should().Be("shop");
    }

    [Fact]
    public async Task 按项目计数_按搜索关键字收敛()
    {
        await using var daemon = new FakeDockerDaemon(_composedContainers);
        var service = ServiceFor(daemon);

        var result = await service.ListAsync(
            "h", new ListContainersRequest { All = true, Search = "shop" });

        result.Counts.ByProject.Should().HaveCount(1);
        result.Counts.ByProject["shop"].Total.Should().Be(2);
    }
}
