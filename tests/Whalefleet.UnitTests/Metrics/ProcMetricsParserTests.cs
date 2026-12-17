using FluentAssertions;

using Whalefleet.Agent.Transport;

using Xunit;

namespace Whalefleet.UnitTests.Metrics;

/// <summary>
/// <c>/proc</c> 解析器的单测（0.19.0）。
/// </summary>
/// <remarks>
/// <para>守护的是<b>指标口径</b>：Prometheus 侧会直接拿这些值算 CPU 使用率、
/// 内存占用率。口径错了不会报错，只会让面板上的数字一直不对——
/// 这类错误只能靠断言钉住。</para>
/// <para>样本取自真实 <c>/proc</c> 的形态（含聚合行、含 guest 时间、含带括号与无单位的内存键）。</para>
/// </remarks>
public sealed class ProcMetricsParserTests
{
    private const string _statWithGuest = """
        cpu  1000 200 300 4000 50 10 20 30 40 20
        cpu0 500 100 150 2000 25 5 10 15 40 20
        cpu1 500 100 150 2000 25 5 10 15 0 0
        intr 12345 0 0
        ctxt 6789
        btime 1700000000
        processes 4242
        """;

    private const string _meminfo = """
        MemTotal:       16316196 kB
        MemFree:         1234567 kB
        Active(anon):    1234567 kB
        HugePages_Total:       0
        SwapTotal:       2097148 kB
        """;

    [Fact]
    public void ParseCpuTimes_WhenAggregateLinePresent_ShouldSkipItAndKeepPerCpuOnly()
    {
        var samples = ProcMetricsParser.ParseCpuTimes(_statWithGuest, clockTicks: 100);

        samples.Should().OnlyContain(sample => sample.Cpu == "0" || sample.Cpu == "1");
        samples.Should().NotContain(sample => sample.Cpu == String.Empty);
    }

    [Fact]
    public void ParseCpuTimes_WhenGuestTimePresent_ShouldNotDeductItFromUserAndNice()
    {
        var samples = ProcMetricsParser.ParseCpuTimes(_statWithGuest, clockTicks: 100);

        // cpu0：user = 500 / 100 = 5.0；nice = 100 / 100 = 1.0。
        // /proc/stat 的 user 字段本来就「含 guest」，与 node_exporter 口径一致：
        // node_cpu_seconds_total 用原始 user / nice，guest 另出一族。
        //
        // ⚠️ 曾经扣减过 guest（user−guest / nice−guest_nice），但内核的 guest
        // 记账有 ±1 tick 抖动，扣减出来的值**不是单调累计量**（实测 60 秒内回退
        // 146 次），下游会把它当成「计数器重置」⇒ CPU 曲线断成几段。
        var user = samples.Single(s => s.Cpu == "0" && s.Mode == "user" && !s.Guest);
        var nice = samples.Single(s => s.Cpu == "0" && s.Mode == "nice" && !s.Guest);

        user.Seconds.Should().Be(5.0);
        nice.Seconds.Should().Be(1.0);
    }

    [Fact]
    public void ParseCpuTimes_WhenGuestJittersBackward_ShouldKeepUserMonotonic()
    {
        // 内核的 guest 记账有 ±1 tick 抖动：guest 涨得比 user 快时，
        // 扣减出来的 user−guest 会**回退**（实测同一台机器 60 秒内回退 146 次），
        // 下游按「计数回退 ⇒ 计数器重置」处理，CPU 曲线因此断成几段。
        const string before = """
            cpu0 500 100 150 2000 25 5 10 15 40 20
            """;

        const string after = """
            cpu0 501 100 150 2000 25 5 10 15 42 20
            """;

        var beforeSamples = ProcMetricsParser.ParseCpuTimes(before, clockTicks: 100);
        var afterSamples = ProcMetricsParser.ParseCpuTimes(after, clockTicks: 100);

        double beforeUser = beforeSamples.Single(s => s.Cpu == "0" && s.Mode == "user" && !s.Guest).Seconds;
        double afterUser = afterSamples.Single(s => s.Cpu == "0" && s.Mode == "user" && !s.Guest).Seconds;

        // 原始 user 是单调的（500 → 501），因此对外暴露的累计值也必须单调。
        beforeUser.Should().Be(5.0);
        afterUser.Should().Be(5.01);
        afterUser.Should().BeGreaterThan(beforeUser);
    }

    [Fact]
    public void ParseCpuTimes_ShouldEmitGuestFamilyWithUserAndNiceModes()
    {
        var samples = ProcMetricsParser.ParseCpuTimes(_statWithGuest, clockTicks: 100);

        // node_exporter 的 guest 族沿用 user / nice 两个 mode。
        var guest = samples.Single(s => s.Cpu == "0" && s.Guest && s.Mode == "user");
        var guestNice = samples.Single(s => s.Cpu == "0" && s.Guest && s.Mode == "nice");

        guest.Seconds.Should().Be(0.4);
        guestNice.Seconds.Should().Be(0.2);
    }

    [Fact]
    public void ParseCpuTimes_ShouldEmitEightStandardModesPerCpu()
    {
        var samples = ProcMetricsParser.ParseCpuTimes(_statWithGuest, clockTicks: 100);

        string[] expected = ["user", "nice", "system", "idle", "iowait", "irq", "softirq", "steal"];

        samples.Where(s => s.Cpu == "1" && !s.Guest).Select(s => s.Mode)
            .Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void ParseCpuTimes_WhenClockTicksInvalid_ShouldFallBackToDefault()
    {
        var samples = ProcMetricsParser.ParseCpuTimes(_statWithGuest, clockTicks: 0);

        var user = samples.Single(s => s.Cpu == "1" && s.Mode == "user" && !s.Guest);
        user.Seconds.Should().Be(5);
    }

    [Fact]
    public void ParseBootTimeSeconds_ShouldReadBtimeLine()
    {
        ProcMetricsParser.ParseBootTimeSeconds(_statWithGuest).Should().Be(1700000000);
    }

    [Fact]
    public void ParseMeminfo_ShouldConvertKilobytesToBytesAndAppendSuffix()
    {
        var samples = ProcMetricsParser.ParseMeminfo(_meminfo);

        var total = samples.Single(s => s.Key == "MemTotal_bytes");
        total.Value.Should().Be(16316196d * 1024);
    }

    [Fact]
    public void ParseMeminfo_WhenKeyHasParentheses_ShouldNormalizeToUnderscore()
    {
        var samples = ProcMetricsParser.ParseMeminfo(_meminfo);

        // node_exporter 的口径："Active(anon)" → "Active_anon"。
        // 不规范化的话，括号会让指标名变成非法的 Prometheus 名字。
        samples.Should().Contain(s => s.Key == "Active_anon_bytes");
        samples.Should().NotContain(s => s.Key.Contains('('));
    }

    [Fact]
    public void ParseMeminfo_WhenKeyHasNoUnit_ShouldNotAppendBytesSuffix()
    {
        var samples = ProcMetricsParser.ParseMeminfo(_meminfo);

        // 无单位的计数键原样保留——node_exporter 也是这样。
        samples.Should().Contain(s => s.Key == "HugePages_Total");
        samples.Should().NotContain(s => s.Key == "HugePages_Total_bytes");
    }

    [Fact]
    public void ParseMeminfo_WhenUnitUnknown_ShouldSkipThatLine()
    {
        var samples = ProcMetricsParser.ParseMeminfo("Weird:  12 MB\n");

        samples.Should().BeEmpty();
    }

    [Fact]
    public void TryParseLoadAverage_ShouldReadFirstThreeFields()
    {
        var ok = ProcMetricsParser.TryParseLoadAverage(
            "0.52 0.58 0.59 1/234 5678",
            out double l1,
            out double l5,
            out double l15);

        ok.Should().BeTrue();
        l1.Should().Be(0.52);
        l5.Should().Be(0.58);
        l15.Should().Be(0.59);
    }

    [Fact]
    public void TryParseLoadAverage_WhenTextTooShort_ShouldFail()
    {
        ProcMetricsParser.TryParseLoadAverage("0.52 0.58", out _, out _, out _).Should().BeFalse();
    }
}
