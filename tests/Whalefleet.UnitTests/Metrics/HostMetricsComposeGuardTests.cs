using FluentAssertions;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// 宿主指标挂载编排（<c>deployments/</c>）的守卫测试。
/// </summary>
/// <remarks>
/// <para>守护的是<b>「挂载进了基础编排」</b>这件事：
/// 宿主指标的只读挂载依赖<b>别人机器上通常不存在</b>的源路径
/// （磁盘探针目录因发行版而异，网卡计数器在 procfs 里），
/// 一旦写进基础编排，<c>docker compose up</c> 就会在 compose 阶段直接失败——
/// 所有既有部署一个容器都起不来，而报错说的是「源路径不是目录」，
/// 与「指标功能」毫无关系，极难定位。</para>
/// <para>所以口径是：<b>基础编排里不挂</b>，挂在<b>可选 override</b> 里
/// （平台侧 <c>docker-compose.host-metrics.example.yml</c>、
/// Agent 侧 <c>docker-compose.agent.host-metrics.example.yml</c>），
/// 要的人显式叠加；文件名<b>刻意不叫</b> <c>docker-compose.override.yml</c>
/// ——那个名字会被 compose 自动加载，等于把「可选」变成「默认」。</para>
/// </remarks>
public sealed class HostMetricsComposeGuardTests
{
    private static readonly string _repositoryRoot = FindRepositoryRoot();

    /// <summary>
    /// 部署编排目录。
    /// </summary>
    private static string DeploymentsDirectory => Path.Combine(_repositoryRoot, "deployments");

    /// <summary>
    /// 两份「宿主指标只读挂载」的可选 override。
    /// </summary>
    public static TheoryData<string> OverrideFiles => new()
    {
        "docker-compose.host-metrics.example.yml",
        "docker-compose.agent.host-metrics.example.yml",
    };

    /// <summary>
    /// 两份 override 各自需要挂载的 service 数。
    /// </summary>
    /// <remarks>
    /// 平台侧只有 <c>direct</c>（proxy 模式下平台不在那台宿主机上，口径对不上，不支持）；
    /// Agent 侧有 <c>edge</c> 与 <c>direct</c> 两个。
    /// </remarks>
    public static TheoryData<string, int> OverrideServiceCounts => new()
    {
        { "docker-compose.host-metrics.example.yml", 1 },
        { "docker-compose.agent.host-metrics.example.yml", 2 },
    };

    /// <summary>
    /// 基础编排：默认启动路径上**不许**出现宿主指标挂载。
    /// </summary>
    public static TheoryData<string> BaseComposeFiles => new()
    {
        "docker-compose.yml",
        "docker-compose.dev.yml",
        "docker-compose.agent.yml",
    };

    [Theory]
    [MemberData(nameof(OverrideFiles))]
    public void Override_ShouldMountHostProbesReadOnly(string fileName)
    {
        string content = ReadDeployments(fileName);

        content.Should().Contain("source: /proc/1/net",
            "网卡计数器必须挂宿主 PID 1 所在 netns 的那份");
        content.Should().Contain("target: /run/host-metrics/net");
        content.Should().Contain("target: /run/host-metrics/disk-probe");
        content.Should().Contain("read_only: true",
            "宿主挂载必须是只读的");
        content.Should().Contain("create_host_path: false",
            "源路径不存在时要报错，而不是让 Docker 悄悄建一个空目录挂进去");
    }

    [Theory]
    [MemberData(nameof(OverrideServiceCounts))]
    public void Override_ShouldMountEveryServiceOfTheFile(string fileName, int expectedServices)
    {
        string content = ReadDeployments(fileName);

        CountOccurrences(content, "source: /proc/1/net").Should().Be(expectedServices,
            "每个需要采宿主指标的 service 都要挂上，否则有一种模式拿不到网卡计数");
        CountOccurrences(content, "target: /run/host-metrics/disk-probe").Should().Be(expectedServices,
            "每个需要采宿主指标的 service 都要挂上，否则有一种模式拿不到磁盘使用率");
    }

    [Theory]
    [MemberData(nameof(OverrideFiles))]
    public void Override_ShouldRequireDiskProbePathExplicitly(string fileName)
    {
        string content = ReadDeployments(fileName);

        content.Should().Contain(":?",
            "磁盘探针目录必须显式指定：没配就直接报错，而不是默默挂错一个盘");
    }

    [Theory]
    [MemberData(nameof(BaseComposeFiles))]
    public void BaseCompose_ShouldNotMountHostProbes(string fileName)
    {
        string content = ReadDeployments(fileName);

        content.Should().NotContain(":/run/host-metrics/net",
            "基础编排里的宿主挂载会让既有部署在 compose 阶段直接失败");
        content.Should().NotContain(":/run/host-metrics/disk-probe",
            "基础编排里的宿主挂载会让既有部署在 compose 阶段直接失败");
        content.Should().NotContain("target: /run/host-metrics",
            "基础编排里的宿主挂载会让既有部署在 compose 阶段直接失败");
    }

    [Fact]
    public void Deployments_ShouldNotShipAutoLoadedOverrideFile()
    {
        File.Exists(Path.Combine(DeploymentsDirectory, "docker-compose.override.yml"))
            .Should().BeFalse(
                "compose 会自动加载 docker-compose.override.yml，宿主指标的挂载必须由部署者显式叠加");
    }

    private static string ReadDeployments(string fileName)
    {
        string path = Path.Combine(DeploymentsDirectory, fileName);

        File.Exists(path).Should().BeTrue($"缺少部署编排文件：deployments/{fileName}");

        return File.ReadAllText(path);
    }

    private static int CountOccurrences(string content, string needle)
    {
        int count = 0;
        int index = content.IndexOf(needle, StringComparison.Ordinal);

        while (index >= 0)
        {
            count++;
            index = content.IndexOf(needle, index + needle.Length, StringComparison.Ordinal);
        }

        return count;
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Whalefleet.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("找不到仓库根（Whalefleet.slnx），无法定位 deployments。");
    }
}
