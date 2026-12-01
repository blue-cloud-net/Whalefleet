using Docker.DotNet.Models;

using FluentAssertions;

using Whalefleet.Application.Containers;

using Xunit;

namespace Whalefleet.UnitTests.Containers;

/// <summary>
/// <see cref="ContainerSnapshotCache"/> 的契约。
/// </summary>
/// <remarks>
/// 缓存存在的唯一理由是「守护进程逐个生成并序列化容器摘要」很贵
/// （实测 514 个容器要 0.53~1.05 秒），因此这里守四件事：
/// <b>窗口内真的复用</b>（否则白做）、<b>过期后真的重新取</b>（否则状态会停在旧值上）、
/// <b>「全部」与「仅未运行」落在同一个桶</b>（切筛选才是秒回），
/// 以及 <b>写操作作废后立即失效</b>（否则用户点完「停止」还看着旧状态）。
/// </remarks>
public sealed class ContainerSnapshotCacheTests
{
    /// <summary>
    /// 可手动推进的时间源：缓存是按 <see cref="TimeProvider"/> 判过期的。
    /// </summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now += delta;
    }

    private static IReadOnlyList<ContainerListResponse> Containers(params string[] ids) =>
        [.. ids.Select(id => new ContainerListResponse { ID = id })];

    [Fact]
    public void 未写入时不命中()
    {
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());

        var hit = cache.TryGet("local", true, null, out var containers);

        hit.Should().BeFalse();
        containers.Should().BeEmpty();
    }

    [Fact]
    public void 窗口内命中同一份数据()
    {
        var time = new MutableTimeProvider();
        var cache = new ContainerSnapshotCache(time);
        var expected = Containers("a", "b");

        cache.Set("local", true, null, expected, time.GetUtcNow());
        time.Advance(TimeSpan.FromSeconds(4));

        cache.TryGet("local", true, null, out var containers).Should().BeTrue();
        containers.Should().BeSameAs(expected);
    }

    [Fact]
    public void 超过有效期后重新视为未命中()
    {
        var time = new MutableTimeProvider();
        var cache = new ContainerSnapshotCache(time);

        cache.Set("local", true, null, Containers("a"), time.GetUtcNow());
        time.Advance(TimeSpan.FromSeconds(5));

        // 到期即失效：容器在别处被停掉后，界面不该继续显示旧状态
        cache.TryGet("local", true, null, out _).Should().BeFalse();
    }

    [Fact]
    public void 主机名不区分大小写()
    {
        // hostId 就是主机名，而主机名比较在本项目里一律不区分大小写（见 AGENTS.md）。
        // 用 Ordinal 会让 Local / local 各缓存一份，等于缓存白做。
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());
        var expected = Containers("a");

        cache.Set("Local", true, null, expected, DateTimeOffset.UtcNow);

        cache.TryGet("local", true, null, out var containers).Should().BeTrue();
        containers.Should().BeSameAs(expected);
    }

    [Fact]
    public void 不同主机互不影响()
    {
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());

        cache.Set("local", true, null, Containers("a"), DateTimeOffset.UtcNow);

        cache.TryGet("prod-01", true, null, out _).Should().BeFalse();
    }

    [Fact]
    public async Task 命中时不再回守护进程拉取()
    {
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());
        var calls = 0;

        var first = await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("a"));
            },
            CancellationToken.None);

        var second = await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("b"));
            },
            CancellationToken.None);

        calls.Should().Be(1, "窗口内第二次必须复用快照，否则缓存一点用都没有");
        second.Should().BeSameAs(first);
    }

    [Fact]
    public async Task 全部与仅未运行落在同一个桶()
    {
        // 这是「切筛选秒回」的关键：两种口径要的都是 all=1 的那份列表，
        // 分成两个桶等于每切一次筛选就重拉一次全量。
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());
        var calls = 0;

        await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("a"));
            },
            CancellationToken.None);

        await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("b"));
            },
            CancellationToken.None);

        calls.Should().Be(1);
    }

    [Fact]
    public async Task 仅运行中是另一个桶()
    {
        // 「仅运行中」对应守护进程的 all=0，是一份不同的列表，必须分开缓存。
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());
        var calls = 0;

        await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("a"));
            },
            CancellationToken.None);

        await cache.GetOrFetchAsync(
            "local",
            false,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("b"));
            },
            CancellationToken.None);

        calls.Should().Be(2);
    }

    [Fact]
    public async Task 按项目过滤是另一个桶()
    {
        // 按项目过滤时过滤串要下推给守护进程（否则编排详情页每 5 秒轮询一次
        // 就会把全机容器拉一遍），因此带项目的请求拿到的不是同一份列表。
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());
        var calls = 0;

        await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("a"));
            },
            CancellationToken.None);

        await cache.GetOrFetchAsync(
            "local",
            true,
            "shop",
            _ =>
            {
                calls++;

                return Task.FromResult(Containers("b"));
            },
            CancellationToken.None);

        calls.Should().Be(2);
    }

    [Fact]
    public void 写操作作废后这台主机的全部桶同时失效()
    {
        // 用户点完「停止」要立刻看到新状态——全量 / 仅运行中 / 各项目都得重新拉。
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());

        cache.Set("local", true, null, Containers("a"), DateTimeOffset.UtcNow);
        cache.Set("local", false, null, Containers("a"), DateTimeOffset.UtcNow);
        cache.Set("local", true, "shop", Containers("a"), DateTimeOffset.UtcNow);

        cache.Invalidate("local");

        cache.TryGet("local", true, null, out _).Should().BeFalse();
        cache.TryGet("local", false, null, out _).Should().BeFalse();
        cache.TryGet("local", true, "shop", out _).Should().BeFalse();
    }

    [Fact]
    public void 作废一台主机不影响另一台()
    {
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());

        cache.Set("local", true, null, Containers("a"), DateTimeOffset.UtcNow);
        cache.Set("prod-01", true, null, Containers("b"), DateTimeOffset.UtcNow);

        cache.Invalidate("local");

        cache.TryGet("prod-01", true, null, out var containers).Should().BeTrue();
        containers.Should().HaveCount(1);
    }

    [Fact]
    public async Task 拉取耗时计入有效期()
    {
        // 有效期按「多久没问过守护进程」算：一次 0.6 秒的拉取不能被算成
        // 「快照很新」而把 5 秒的窗口白白延长。
        var time = new MutableTimeProvider();
        var cache = new ContainerSnapshotCache(time);

        await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            async _ =>
            {
                // 模拟一次耗时 3 秒的拉取
                time.Advance(TimeSpan.FromSeconds(3));

                return await Task.FromResult(Containers("a"));
            },
            CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(2));

        cache.TryGet("local", true, null, out _).Should().BeFalse("从发起拉取那一刻起算，5 秒窗口已经过去了");
    }

    [Fact]
    public async Task 拉取完成后写入快照()
    {
        var cache = new ContainerSnapshotCache(new MutableTimeProvider());

        var fetched = await cache.GetOrFetchAsync(
            "local",
            true,
            null,
            _ => Task.FromResult(Containers("a", "b")),
            CancellationToken.None);

        fetched.Should().HaveCount(2);
        cache.TryGet("local", true, null, out var cached).Should().BeTrue();
        cached.Should().BeSameAs(fetched);
    }
}
