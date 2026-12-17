using System.Collections.Concurrent;

using Whalefleet.Agent.Transport;
using Whalefleet.Application.Abstractions.Metrics;

namespace Whalefleet.Infrastructure.Agents;

/// <summary>
/// 宿主机指标的进程内存储：保留「最近一次采样 + 最近 60 次」，
/// 并把每次采样写进指标仓储（供 <c>/metrics</c> 渲染）。
/// </summary>
/// <remarks>
/// <para><b>为什么放在 Infrastructure</b>：它要同时写指标仓储（Infrastructure 的实现）
/// 与持有传输契约（Agent.Transport），而 Application 层两者都不该看见。</para>
/// <para><b>为什么按主机名索引</b>：接口层的 <c>hostId</c> 就是主机名，
/// 按它索引可以免掉「名字 → 主键」的一次解析。</para>
/// <para><b>为什么内部还要按来源分键</b>（0.19 阶段二）：主机类型<b>可改</b>，
/// 「先接 Agent、后改成本地 socket 接管」在数据上真实存在。
/// 不分键时两种来源的采样会互相覆盖，曲线会出现无法解释的阶梯跳变。
/// 对外的 <see cref="IHostMetricsStore"/> 签名<b>不动</b>——调用方仍然只按主机名问，
/// 存储层自己决定「当前生效的来源」是哪一份。</para>
/// <para><b>改名怎么办</b>：改名后新名字产生新条目，旧名字的条目不再被更新，
/// 静默超过阈值后由 <see cref="Prune"/> 连同它的序列一起清掉——
/// 面板上最多短暂出现两台同名不同名的机器，随后自动收敛。</para>
/// <para><b>主机标签用主机名</b>：与容器指标的 <c>host</c> 标签同源
/// （都是 <c>hosts.name</c>），这样 Prometheus 里能按主机名把两族指标关联起来。</para>
/// </remarks>
public sealed class HostMetricsStore(IMetricsRegistry registry, TimeProvider time) : IHostMetricsStore
{
    /// <summary>
    /// 环形缓冲保留的采样点数。
    /// </summary>
    public const int HistoryLimit = 60;

    private readonly ConcurrentDictionary<EntryKey, Entry> _entries = new();

    /// <summary>
    /// 记录一次采样（Agent 上报、平台拉取或平台本地采集）。
    /// </summary>
    /// <param name="hostName">主机名（<c>host</c> 标签的值）。</param>
    /// <param name="sample">采样（Agent 传输契约）。</param>
    /// <param name="source">
    /// 采集来源（<c>platform-local</c> / <c>agent-direct</c> / <c>agent-edge</c>）。
    /// </param>
    /// <exception cref="ArgumentException"><paramref name="hostName"/> 或 <paramref name="source"/> 为空。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="sample"/> 为 <see langword="null"/>。</exception>
    /// <remarks>
    /// <b>来源以平台传入的为准</b>：采样自带的 <c>Source</c> 只是采集端自己的视角，
    /// 平台知道自己这条通道是什么 ⇒ 平台判定的值覆盖它。
    /// </remarks>
    public void Record(string hostName, HostMetricsSample sample, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostName);
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        var key = new EntryKey(hostName, source);
        Entry entry = this._entries.GetOrAdd(key, static k => new Entry(k.HostName, k.Source));

        // 上一份采样（同一主机、同一来源）——网速差分要用。
        HostMetricsSnapshot? previous = entry.Latest;

        HostMetricsSnapshot snapshot = Project(sample, source, previous);

        entry.Push(snapshot, time.GetUtcNow());

        this.Write(hostName, snapshot, entry);
    }

    /// <inheritdoc />
    public HostMetricsSnapshot? Latest(string hostName) => this.ActiveEntry(hostName)?.Latest;

    /// <inheritdoc />
    public HostMetricsSnapshot[] History(string hostName) =>
        this.ActiveEntry(hostName)?.History() ?? [];

    /// <inheritdoc />
    public DateTimeOffset? LastSeen(string hostName)
    {
        Entry? entry = this.ActiveEntry(hostName);
        return entry is null ? null : entry.LastSeen;
    }

    /// <summary>
    /// 清理长时间没有上报的主机，并从指标仓储里移除它们的序列。
    /// </summary>
    /// <param name="maxAge">允许的最长静默时长。</param>
    /// <returns>被清理掉的主机名。</returns>
    /// <remarks>
    /// <b>为什么必须清理</b>：Prometheus 靠「序列消失」判断目标已下线。
    /// 主机不再上报却留着旧序列，面板上就会一直显示一台已经关机的机器。
    /// </remarks>
    public IReadOnlyList<string> Prune(TimeSpan maxAge)
    {
        var removed = new List<string>();
        DateTimeOffset now = time.GetUtcNow();

        foreach (EntryKey key in this._entries.Keys)
        {
            if (!this._entries.TryGetValue(key, out Entry? entry) || now - entry.LastSeen < maxAge)
            {
                continue;
            }

            if (!this._entries.TryRemove(key, out Entry? removedEntry))
            {
                continue;
            }

            // ⚠️ 同一主机的多个来源写的是**同名同标签**的序列（host 标签只按主机名区分）：
            // 直接删会把「当前生效来源」刚写进去的序列一起删掉 ⇒ 面板上凭空少一段数据。
            // 所以只删「没有任何其他来源还持有」的序列。
            HashSet<(string Name, MetricLabels Labels)> ownedElsewhere =
                this.SeriesOwnedByOtherSources(removedEntry.HostName, key);

            foreach ((string name, MetricLabels labels) in removedEntry.Series)
            {
                if (ownedElsewhere.Contains((name, labels)))
                {
                    continue;
                }

                registry.RemoveSeries(name, labels);
            }

            if (!removed.Contains(removedEntry.HostName))
            {
                removed.Add(removedEntry.HostName);
            }
        }

        return removed;
    }

    /// <summary>
    /// 取某主机「当前生效」的条目：最近一次收到采样时间最新的那一个。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <returns>条目；该主机从未上报过时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// <b>为什么按「最近一次收到」判定</b>：主机类型可改，切换来源时旧来源会先静默一段时间。
    /// 旧来源的条目在这段时间里还在，但它显然不是「当前生效」的那一个——
    /// 否则界面会在两套数据之间反复横跳。
    /// </remarks>
    private Entry? ActiveEntry(string hostName)
    {
        if (String.IsNullOrWhiteSpace(hostName))
        {
            return null;
        }

        Entry? active = null;

        foreach (Entry entry in this._entries.Values)
        {
            if (!String.Equals(entry.HostName, hostName, StringComparison.Ordinal))
            {
                continue;
            }

            if (active is null || entry.LastSeen > active.LastSeen)
            {
                active = entry;
            }
        }

        return active;
    }

    /// <summary>
    /// 同一主机的其他来源仍然持有的序列。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="excluded">要排除的条目键（正在被清理的那个）。</param>
    /// <returns>序列集合。</returns>
    private HashSet<(string Name, MetricLabels Labels)> SeriesOwnedByOtherSources(
        string hostName, EntryKey excluded)
    {
        var owned = new HashSet<(string Name, MetricLabels Labels)>();

        foreach ((EntryKey key, Entry entry) in this._entries)
        {
            if (key == excluded || !String.Equals(entry.HostName, hostName, StringComparison.Ordinal))
            {
                continue;
            }

            foreach ((string name, MetricLabels labels) in entry.Series)
            {
                owned.Add((name, labels));
            }
        }

        return owned;
    }

    /// <summary>
    /// 把传输结构投影成对外结构。
    /// </summary>
    /// <param name="sample">采样。</param>
    /// <param name="source">平台判定的采集来源。</param>
    /// <param name="previous">同一主机、同一来源的上一份采样；没有时为 <see langword="null"/>。</param>
    /// <returns>投影。</returns>
    private static HostMetricsSnapshot Project(
        HostMetricsSample sample, string source, HostMetricsSnapshot? previous)
    {
        var cpu = new List<HostCpuSnapshot>(sample.Cpu.Count);

        foreach (CpuTimeSample item in sample.Cpu)
        {
            cpu.Add(new HostCpuSnapshot(item.Cpu, item.Mode, item.Seconds, item.Guest));
        }

        var memory = new List<HostMemorySnapshot>(sample.Memory.Count);

        foreach (MemorySample item in sample.Memory)
        {
            memory.Add(new HostMemorySnapshot(item.Key, item.Value));
        }

        HostDiskSnapshot? disk = sample.Disk is null
            ? null
            : new HostDiskSnapshot(
                sample.Disk.Path,
                sample.Disk.TotalBytes,
                sample.Disk.UsedBytes,
                sample.Disk.AvailableBytes,
                sample.Disk.UsedPercent);

        IReadOnlyList<HostNetworkSnapshot>? network = null;

        if (sample.Network is not null)
        {
            var interfaces = new List<HostNetworkSnapshot>(sample.Network.Count);

            foreach (NetworkInterfaceSample item in sample.Network)
            {
                interfaces.Add(new HostNetworkSnapshot(item.Name, item.RxBytes, item.TxBytes));
            }

            network = interfaces;
        }

        IReadOnlyList<HostMetricsItemStatus>? items = null;

        if (sample.Items is not null)
        {
            var statuses = new List<HostMetricsItemStatus>(sample.Items.Count);

            foreach (MetricItemStatus item in sample.Items)
            {
                statuses.Add(new HostMetricsItemStatus(item.Item, item.State, item.Reason));
            }

            items = statuses;
        }

        (double? rxPerSecond, double? txPerSecond) = ComputeNetworkRate(previous, sample, network);

        return new HostMetricsSnapshot(
            sample.Load1,
            sample.Load5,
            sample.Load15,
            sample.BootTimeSeconds,
            sample.TimeSeconds,
            cpu,
            memory,
            disk,
            network,
            items,
            source,
            rxPerSecond,
            txPerSecond);
    }

    /// <summary>
    /// 由相邻两份采样算出网络速率。
    /// </summary>
    /// <param name="previous">上一份采样（同一主机、同一来源）。</param>
    /// <param name="sample">本次采样。</param>
    /// <param name="network">本次采样参与的网卡。</param>
    /// <returns>接收速率与发送速率；算不出来时都是 <see langword="null"/>。</returns>
    /// <remarks>
    /// <para><b>拒绝规则与 CPU 使用率逐条对齐</b>（前端 <c>cpuUsagePercent</c>）：
    /// 重启（boot time 变了）、计数回退（差值为负）、无有效时间间隔。
    /// 外加本项特有的一条：<b>接口集合变化</b>（累计量不可跨集合相减）。</para>
    /// <para><b>算不出来就是 <see langword="null"/></b>，不是 0：
    /// 「还没采到第二份样本」与「确实没有流量」是两件事，界面必须能分开。</para>
    /// </remarks>
    private static (double? Rx, double? Tx) ComputeNetworkRate(
        HostMetricsSnapshot? previous,
        HostMetricsSample sample,
        IReadOnlyList<HostNetworkSnapshot>? network)
    {
        if (network is null || network.Count == 0)
        {
            return (null, null);
        }

        if (previous is null || previous.Network is null || previous.Network.Count == 0)
        {
            return (null, null);
        }

        // 重启：累计计数从头开始，相减无意义。
        if (previous.BootTimeSeconds != sample.BootTimeSeconds)
        {
            return (null, null);
        }

        double elapsed = sample.TimeSeconds - previous.TimeSeconds;

        // 无有效时间间隔。
        if (!Double.IsFinite(elapsed) || elapsed <= 0)
        {
            return (null, null);
        }

        // 接口集合变化：累计量不可跨集合相减。
        if (previous.Network.Count != network.Count)
        {
            return (null, null);
        }

        var before = new Dictionary<string, HostNetworkSnapshot>(StringComparer.Ordinal);

        foreach (HostNetworkSnapshot item in previous.Network)
        {
            before[item.Name] = item;
        }

        double rxDelta = 0;
        double txDelta = 0;

        foreach (HostNetworkSnapshot item in network)
        {
            if (!before.TryGetValue(item.Name, out HostNetworkSnapshot? previousItem))
            {
                return (null, null);
            }

            double rx = item.RxBytes - previousItem.RxBytes;
            double tx = item.TxBytes - previousItem.TxBytes;

            // 计数回退：计数器被重置过（换卡、重启、Agent 重连）。
            if (!Double.IsFinite(rx) || !Double.IsFinite(tx) || rx < 0 || tx < 0)
            {
                return (null, null);
            }

            rxDelta += rx;
            txDelta += tx;
        }

        return (rxDelta / elapsed, txDelta / elapsed);
    }

    /// <summary>
    /// 把一次采样写进指标仓储。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="snapshot">采样投影。</param>
    /// <param name="entry">条目。</param>
    /// <remarks>
    /// <para><b>这里绝不能抛异常</b>：调用链的终点是心跳循环——
    /// 一旦异常逃出去，直连连接会被拆掉，<b>所有存量 Agent 一起下线</b>。
    /// 而抛出的最可能原因恰恰是采集来的数据本身不规整
    /// （某个内核的 <c>/proc/meminfo</c> 键名不符合指标命名规则）。</para>
    /// <para><b>双保险</b>：未登记的指标名先被跳过，剩下的写入再整体兜一层 try/catch。</para>
    /// </remarks>
    private void Write(string hostName, HostMetricsSnapshot snapshot, Entry entry)
    {
        var series = new List<(string Name, MetricLabels Labels)>();

        try
        {
            foreach (HostCpuSnapshot cpu in snapshot.Cpu)
            {
                string name = cpu.Guest ? MetricNames.NodeCpuGuestSecondsTotal : MetricNames.NodeCpuSecondsTotal;
                MetricLabels labels = MetricLabels.Create(
                    (MetricNames.LabelHost, hostName),
                    (MetricNames.LabelCpu, cpu.Cpu),
                    (MetricNames.LabelMode, cpu.Mode));

                // CPU 是**累计量**：必须覆盖写绝对值，不能用累加——
                // 累加会把「本次累计 3600 秒」写成「3600、7200、10800…」。
                registry.SetCounterAbsolute(name, labels, cpu.Seconds);
                series.Add((name, labels));
            }

            MetricLabels hostLabels = MetricLabels.Create((MetricNames.LabelHost, hostName));

            this.SetGauge(MetricNames.NodeLoad1, hostLabels, snapshot.Load1, series);
            this.SetGauge(MetricNames.NodeLoad5, hostLabels, snapshot.Load5, series);
            this.SetGauge(MetricNames.NodeLoad15, hostLabels, snapshot.Load15, series);
            this.SetGauge(MetricNames.NodeBootTimeSeconds, hostLabels, snapshot.BootTimeSeconds, series);
            this.SetGauge(MetricNames.NodeTimeSeconds, hostLabels, snapshot.TimeSeconds, series);

            foreach (HostMemorySnapshot memory in snapshot.Memory)
            {
                this.SetGauge(MetricNames.NodeMemoryPrefix + memory.Key, hostLabels, memory.Value, series);
            }

            this.WriteDisk(hostName, snapshot, series);
            this.WriteNetwork(hostName, snapshot, series);
        }
        catch (Exception)
        {
            // 指标是旁路：写不进去也不能影响采集通道。
        }

        entry.ReplaceSeries(series);
    }

    /// <summary>
    /// 写磁盘容量的两条序列。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="snapshot">采样投影。</param>
    /// <param name="series">已写入的序列（供清理时逐条删除）。</param>
    private void WriteDisk(
        string hostName, HostMetricsSnapshot snapshot, List<(string Name, MetricLabels Labels)> series)
    {
        HostDiskSnapshot? disk = snapshot.Disk;

        // 路径为空 ⇒ 没有可用的 device 标签值（标签值不能为空串）⇒ 不写。
        if (disk is null || String.IsNullOrEmpty(disk.Path))
        {
            return;
        }

        MetricLabels labels = MetricLabels.Create(
            (MetricNames.LabelHost, hostName),
            (MetricNames.LabelDevice, disk.Path));

        this.SetGauge(MetricNames.NodeFilesystemSizeBytes, labels, disk.TotalBytes, series);
        this.SetGauge(MetricNames.NodeFilesystemAvailBytes, labels, disk.AvailableBytes, series);
    }

    /// <summary>
    /// 写网卡累计收发字节的两条序列。
    /// </summary>
    /// <param name="hostName">主机名。</param>
    /// <param name="snapshot">采样投影。</param>
    /// <param name="series">已写入的序列（供清理时逐条删除）。</param>
    private void WriteNetwork(
        string hostName, HostMetricsSnapshot snapshot, List<(string Name, MetricLabels Labels)> series)
    {
        if (snapshot.Network is null)
        {
            return;
        }

        foreach (HostNetworkSnapshot nic in snapshot.Network)
        {
            if (String.IsNullOrEmpty(nic.Name))
            {
                continue;
            }

            MetricLabels labels = MetricLabels.Create(
                (MetricNames.LabelHost, hostName),
                (MetricNames.LabelDevice, nic.Name));

            // 网络字节是**累计量**：覆盖写绝对值，累加会写出一串垃圾值。
            registry.SetCounterAbsolute(MetricNames.NodeNetworkReceiveBytesTotal, labels, nic.RxBytes);
            series.Add((MetricNames.NodeNetworkReceiveBytesTotal, labels));

            registry.SetCounterAbsolute(MetricNames.NodeNetworkTransmitBytesTotal, labels, nic.TxBytes);
            series.Add((MetricNames.NodeNetworkTransmitBytesTotal, labels));
        }
    }

    private void SetGauge(
        string name, MetricLabels labels, double value, List<(string Name, MetricLabels Labels)> series)
    {
        // 未登记的指标名直接跳过：/proc/meminfo 的键名由内核决定，
        // 某个内核多出一个不合规的键，不该让整台主机的指标全丢。
        if (!MetricNames.IsKnownName(name))
        {
            return;
        }

        registry.SetGauge(name, labels, value);
        series.Add((name, labels));
    }

    /// <summary>
    /// 条目键：主机名 + 采集来源。
    /// </summary>
    /// <param name="HostName">主机名。</param>
    /// <param name="Source">采集来源。</param>
    private readonly record struct EntryKey(string HostName, string Source);

    private sealed class Entry
    {
        private readonly Lock _gate = new();
        private readonly Queue<HostMetricsSnapshot> _history = new();
        private List<(string Name, MetricLabels Labels)> _series = [];
        private HostMetricsSnapshot? _latest;
        private DateTimeOffset _lastSeen;

        public Entry(string hostName, string source)
        {
            this.HostName = hostName;
            this.Source = source;
        }

        /// <summary>
        /// 主机名。
        /// </summary>
        public string HostName { get; }

        /// <summary>
        /// 采集来源。
        /// </summary>
        public string Source { get; }

        public HostMetricsSnapshot? Latest
        {
            get
            {
                lock (this._gate)
                {
                    return this._latest;
                }
            }
        }

        public DateTimeOffset LastSeen
        {
            get
            {
                lock (this._gate)
                {
                    return this._lastSeen;
                }
            }
        }

        public void Push(HostMetricsSnapshot snapshot, DateTimeOffset now)
        {
            lock (this._gate)
            {
                this._latest = snapshot;
                this._lastSeen = now;
                this._history.Enqueue(snapshot);

                while (this._history.Count > HistoryLimit)
                {
                    this._history.Dequeue();
                }
            }
        }

        public HostMetricsSnapshot[] History()
        {
            lock (this._gate)
            {
                return this._history.ToArray();
            }
        }

        /// <summary>
        /// 本主机已写入指标仓储的序列（清理时按它们逐条删除）。
        /// </summary>
        public IReadOnlyList<(string Name, MetricLabels Labels)> Series
        {
            get
            {
                lock (this._gate)
                {
                    return this._series;
                }
            }
        }

        public void ReplaceSeries(List<(string Name, MetricLabels Labels)> series)
        {
            lock (this._gate)
            {
                this._series = series;
            }
        }
    }
}
