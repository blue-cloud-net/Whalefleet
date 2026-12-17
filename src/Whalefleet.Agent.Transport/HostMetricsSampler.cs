using System.Linq;

namespace Whalefleet.Agent.Transport;

/// <summary>
/// 宿主机指标的**采样器**：读 <c>/proc</c> 与探针目录，产出一次带逐项状态的采样。
/// </summary>
/// <remarks>
/// <para><b>为什么放在传输层</b>：Agent 与平台本地采集要做的是<b>同一件事</b>，
/// 口径必须逐字一致（否则同台机器经两条路报上来的数不一样，用户无从判断）。
/// 传输层是两边唯一都能引用的地方，所以实现放这里，两边各自只做「路径从哪来」的适配。</para>
/// <para><b>只做 IO，解析全在 <see cref="ProcMetricsParser"/></b>：采集路径没有分支，
/// 规则全在可单测的纯函数里。</para>
/// <para><b>容器内的口径提醒</b>：<c>/proc/stat</c> 与 <c>/proc/meminfo</c> 呈现的是
/// <b>宿主机</b>的 CPU 与内存（除非用 lxcfs 之类虚拟化），这与 node_exporter 跑在容器里的行为一致；
/// 但 <c>/proc/net/dev</c> 是<b>容器自己</b>的 netns 视图，
/// 所以网卡数据必须来自只读挂载进来的宿主 <c>/proc/1/net/dev</c>。</para>
/// </remarks>
public sealed class HostMetricsSampler
{
    private const string _statPath = "/proc/stat";
    private const string _meminfoPath = "/proc/meminfo";
    private const string _loadAveragePath = "/proc/loadavg";

    private readonly TimeProvider _time;
    private readonly string _diskProbePath;
    private readonly string _networkDevicePath;
    private readonly IReadOnlyList<string> _networkInterfaces;

    /// <summary>
    /// 初始化采样器。
    /// </summary>
    /// <param name="time">时间源。</param>
    /// <param name="diskProbePath">磁盘探针目录（容器内路径）。</param>
    /// <param name="networkDevicePath">网卡累计字节文件（容器内路径；应为宿主 <c>/proc/1/net/dev</c> 的映射）。</param>
    /// <param name="networkInterfaces">参与聚合的网卡名；为空则按默认排除规则。</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> 为 <see langword="null"/>。</exception>
    public HostMetricsSampler(
        TimeProvider time,
        string diskProbePath,
        string networkDevicePath,
        IReadOnlyList<string>? networkInterfaces = null)
    {
        ArgumentNullException.ThrowIfNull(time);

        _time = time;
        _diskProbePath = diskProbePath ?? String.Empty;
        _networkDevicePath = networkDevicePath ?? String.Empty;

        _networkInterfaces = NormalizeNetworkInterfaces(networkInterfaces);
    }

    /// <summary>
    /// 归一化「参与聚合的网卡名」列表。
    /// </summary>
    /// <param name="networkInterfaces">配置里读到的网卡名；可为 <see langword="null"/>。</param>
    /// <returns>去掉空白项并去首尾空格后的列表。</returns>
    /// <remarks>
    /// <para><b>为什么必须过滤空白项</b>：环境变量留空时，配置绑定出来的是
    /// <b>长度 1 的空串数组</b>（<c>FOO__0=""</c> ⇒ <c>[""]</c>），<b>不是空数组</b>。
    /// 而「点名了空串」在网卡匹配里等价于「点名了一个叫空串的网卡」——
    /// 它当然找不到，于是整个网络项报 <c>interface-missing</c>，
    /// 而部署者<b>明明什么都没配</b>。</para>
    /// <para>症状因此极其费解：compose 里 <c>NIC: "${HOST_METRICS_NIC:-}"</c> 留空，
    /// 界面却报「找不到目标网卡」，而查配置的人怎么也想不明白
    /// 「没配」怎么会变成「配了个不存在的网卡」。</para>
    /// <para>放在这里（而不是平台侧或 Agent 侧各自过滤）是因为<b>两边共用这一份采样器</b>——
    /// 过滤规则只有一处，才不会出现「平台不滤、Agent 滤」这种漂移。</para>
    /// </remarks>
    public static IReadOnlyList<string> NormalizeNetworkInterfaces(
        IReadOnlyList<string>? networkInterfaces)
    {
        if (networkInterfaces is null || networkInterfaces.Count == 0)
        {
            return [];
        }

        return networkInterfaces
            .Where(name => !String.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToArray();
    }

    /// <summary>
    /// 采集一次宿主机指标。
    /// </summary>
    /// <param name="diskPathMismatch">探针目录与 Docker 数据根目录不在同一个文件系统。</param>
    /// <returns>本次采样。</returns>
    /// <exception cref="IOException">读取 <c>/proc</c> 失败。</exception>
    /// <remarks>
    /// <b>磁盘与网络读不到时不抛异常</b>：它们只是五项指标里的两项，
    /// 缺了就带着原因码上报，其余三项照常。
    /// </remarks>
    public HostMetricsSample Collect(bool diskPathMismatch = false)
    {
        string stat = File.ReadAllText(_statPath);
        string meminfo = File.ReadAllText(_meminfoPath);
        string loadAverage = File.ReadAllText(_loadAveragePath);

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
            _time.GetUtcNow().ToUnixTimeMilliseconds() / 1000.0,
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
            _diskProbePath, out DiskSample? sample, out string? reason);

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
            netDev = File.ReadAllText(_networkDevicePath);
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
            all, _networkInterfaces, out IReadOnlyList<string> missing);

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
