using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Metrics;

/// <summary>
/// 平台**本地**宿主机指标采集器：读本机的 <c>/proc</c> 与探针目录，产出一次采样。
/// </summary>
/// <remarks>
/// <para><b>只做 IO，解析全在 <see cref="ProcMetricsParser"/></b>：
/// 与 Agent 侧的口径完全一致（同一份解析代码），平台与 Agent 报出来的数才对得上。</para>
/// <para><b>容器内的口径提醒</b>：<c>/proc/stat</c> 与 <c>/proc/meminfo</c> 呈现的是
/// <b>宿主</b>的 CPU 与内存（除非用 lxcfs 之类虚拟化），这与 node_exporter 跑在容器里的行为一致；
/// 但 <c>/proc/net/dev</c> 是<b>容器自己</b>的 netns 视图，所以网卡数据必须来自
/// 只读挂载进来的宿主 <c>/proc/1/net/dev</c>。</para>
/// <para><b>逐项给状态</b>：五项指标的采集条件完全不同，缺哪项就给出哪个原因码，
/// 而不是让界面显示同一句「暂无数据」。</para>
/// </remarks>
public sealed class LocalHostMetricsCollector(LocalHostMetricsOptions options, TimeProvider time)
{
    private const string StatPath = "/proc/stat";
    private const string MeminfoPath = "/proc/meminfo";
    private const string LoadAveragePath = "/proc/loadavg";

    /// <summary>
    /// 采集一次宿主机指标。
    /// </summary>
    /// <param name="diskPathMismatch">
    /// 探针目录与 Docker 数据根目录<b>不在同一个文件系统</b>。
    /// </param>
    /// <returns>本次采样。</returns>
    /// <exception cref="IOException">读取 <c>/proc</c> 失败。</exception>
    /// <remarks>
    /// <b>磁盘与网络读不到时不抛异常</b>：它们只是五项指标里的两项，
    /// 缺了就带着原因码上报，其余三项照常。
    /// </remarks>
    public HostMetricsSample Collect(bool diskPathMismatch = false)
    {
        string stat = File.ReadAllText(StatPath);
        string meminfo = File.ReadAllText(MeminfoPath);
        string loadAverage = File.ReadAllText(LoadAveragePath);

        IReadOnlyList<CpuTimeSample> cpu = ProcMetricsParser.ParseCpuTimes(stat);
        IReadOnlyList<MemorySample> memory = ProcMetricsParser.ParseMeminfo(meminfo);

        bool loadParsed = ProcMetricsParser.TryParseLoadAverage(
            loadAverage, out double load1, out double load5, out double load15);

        if (!loadParsed)
        {
            // 解析失败：负载记 0，而不是留下不确定的值——
            // 一个假的负载数字比「没有负载数据」更难被察觉。
            // 逐项状态里会标成 missing + parse-failed，界面据此说明原因。
            load1 = 0;
            load5 = 0;
            load15 = 0;
        }

        (DiskSample? disk, string? diskReason) = this.CollectDisk(diskPathMismatch);
        (IReadOnlyList<NetworkInterfaceSample>? network, string? networkReason) = this.CollectNetwork();

        IReadOnlyList<MetricItemStatus> items = BuildItems(
            cpu, memory, loadParsed, disk is not null, diskReason, network is not null, networkReason);

        return new HostMetricsSample(
            cpu,
            load1,
            load5,
            load15,
            ProcMetricsParser.ParseBootTimeSeconds(stat),
            time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0,
            memory,
            disk,
            network,
            items);
    }

    /// <summary>
    /// 采集磁盘容量。
    /// </summary>
    /// <param name="diskPathMismatch">探针与 Docker 数据根目录不在同一文件系统。</param>
    /// <returns>容量口径与失败原因码（成功时原因码为 <see langword="null"/>）。</returns>
    private (DiskSample? Sample, string? Reason) CollectDisk(bool diskPathMismatch)
    {
        if (diskPathMismatch)
        {
            // 探针量的是别的文件系统：给百分比只会让人以为量对了。
            return (null, MetricItemReasons.PathMismatch);
        }

        bool ok = LinuxFileSystem.TryGetDiskUsage(
            options.DiskProbePath, out DiskSample? sample, out string? reason);

        return ok ? (sample, null) : (null, reason);
    }

    /// <summary>
    /// 采集网卡累计收发字节。
    /// </summary>
    /// <returns>网卡列表与失败原因码（成功时原因码为 <see langword="null"/>）。</returns>
    private (IReadOnlyList<NetworkInterfaceSample>? Samples, string? Reason) CollectNetwork()
    {
        string netDev;

        try
        {
            netDev = File.ReadAllText(options.NetworkDevicePath);
        }
        catch (FileNotFoundException)
        {
            return (null, MetricItemReasons.NotMounted);
        }
        catch (DirectoryNotFoundException)
        {
            return (null, MetricItemReasons.NotMounted);
        }
        catch (UnauthorizedAccessException)
        {
            return (null, MetricItemReasons.PermissionDenied);
        }
        catch (IOException)
        {
            return (null, MetricItemReasons.NotMounted);
        }

        IReadOnlyList<NetworkInterfaceSample> all = ProcMetricsParser.ParseNetDev(netDev);

        IReadOnlyList<NetworkInterfaceSample> selected = ProcMetricsParser.SelectNetworkInterfaces(
            all, options.NetworkInterfaces, out IReadOnlyList<string> missing);

        if (missing.Count > 0)
        {
            // 点名的网卡不存在 ⇒ 采集范围与配置不符，不能拿剩下的网卡凑数。
            return (null, MetricItemReasons.InterfaceMissing);
        }

        if (selected.Count == 0)
        {
            return (null, MetricItemReasons.ParseFailed);
        }

        return (selected, null);
    }

    /// <summary>
    /// 组装五项指标的逐项状态。
    /// </summary>
    /// <param name="cpu">CPU 采样。</param>
    /// <param name="memory">内存采样。</param>
    /// <param name="loadParsed">负载是否解析成功。</param>
    /// <param name="hasDisk">是否采到磁盘。</param>
    /// <param name="diskReason">磁盘缺值原因。</param>
    /// <param name="hasNetwork">是否采到网络。</param>
    /// <param name="networkReason">网络缺值原因。</param>
    /// <returns>逐项状态。</returns>
    private static IReadOnlyList<MetricItemStatus> BuildItems(
        IReadOnlyList<CpuTimeSample> cpu,
        IReadOnlyList<MemorySample> memory,
        bool loadParsed,
        bool hasDisk,
        string? diskReason,
        bool hasNetwork,
        string? networkReason)
    {
        bool hasMemory = false;

        foreach (MemorySample item in memory)
        {
            if (item.Key == "MemTotal_bytes")
            {
                hasMemory = true;
                break;
            }
        }

        return
        [
            new MetricItemStatus(
                MetricItems.Cpu,
                cpu.Count > 0 ? MetricItemStates.Ok : MetricItemStates.Missing,
                cpu.Count > 0 ? null : MetricItemReasons.ParseFailed),
            new MetricItemStatus(
                MetricItems.Memory,
                hasMemory ? MetricItemStates.Ok : MetricItemStates.Missing,
                hasMemory ? null : MetricItemReasons.ParseFailed),
            new MetricItemStatus(
                MetricItems.Load,
                loadParsed ? MetricItemStates.Ok : MetricItemStates.Missing,
                loadParsed ? null : MetricItemReasons.ParseFailed),
            new MetricItemStatus(
                MetricItems.Disk,
                hasDisk ? MetricItemStates.Ok : MetricItemStates.Missing,
                hasDisk ? null : diskReason),
            new MetricItemStatus(
                MetricItems.Network,
                hasNetwork ? MetricItemStates.Ok : MetricItemStates.Missing,
                hasNetwork ? null : networkReason)
        ];
    }
}
